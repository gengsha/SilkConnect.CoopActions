// Independent network coordinator running over SilkConnectApi.Transport ("SilkConnectExt").
// Handles capability negotiation, unilateral-install hibernation, and all Phase 1-3 co-op traffic.
//
// Design reference: JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later) & SilkConnect 0.2.5+.

using System;
using System.Collections.Generic;
using SilkConnect.Api;
using SilkConnect.CoopActions.Runtime;
using UnityEngine;

namespace SilkConnect.CoopActions;

internal sealed class RemotePeerActionState
{
    internal CoopPeerPulseMessage Pulse;
    internal float ReceivedAt;

    internal bool IsFresh(float now, float maxAge = 1.1f) => now - ReceivedAt <= maxAge;
}

internal sealed class CoopActionsNetwork : IDisposable
{
    private readonly Func<CoopActionHostRules> readConfiguredHostRules;
    private readonly Action<string> log;
    private readonly Action onStateChanged;

    private readonly CoopHostCapabilityLedger hostLedger = new(CoopActionsMetadata.ProtocolVersion);
    private readonly CoopClientCapabilityState clientState = new(CoopActionsMetadata.ProtocolVersion);
    private readonly Dictionary<ushort, RemotePeerActionState> peerStates = new();
    private readonly List<ushort> stalePeerIds = new(8);
    private readonly PerfectParryMatcher serverParryMatcher = new();
    private readonly TwinCocoonHostCoordinator serverTwinCoordinator = new();
    private readonly Queue<(float DeliverAt, ushort SenderId, byte[] Payload)> delayedServerPayloads = new();
    private readonly Queue<(float DeliverAt, byte[] Payload)> delayedClientPayloads = new();
    private readonly System.Random simLatencyRng = new(20261225);

    private Func<ushort, ushort, bool>? serverPairCanParry;
    private Func<ushort, ushort, bool>? serverPairCanTwin;
    private ISilkRoomContext? room;
    private ISilkExtensionTransport? transport;
    private bool attached;
    private bool wasConnected;
    private CoopSessionCapabilityState lastLoggedState = CoopSessionCapabilityState.Offline;
    private int simOneWayDelayMs;
    private int simJitterMs;
    private float lastServerDeliverAt;
    private float lastClientDeliverAt;

    internal CoopSessionCapabilityState ClientState => clientState.State;
    internal CoopActionHostRules EffectiveRules => clientState.EffectiveRules;
    internal int ReadyPeerCount => clientState.ReadyPeerCount;
    internal bool IsActive => clientState.State == CoopSessionCapabilityState.Active && clientState.EffectiveRules.MasterEnabled;
    internal bool IsServerRunning => transport?.IsServerRunning == true;
    internal int SimulatedOneWayDelayMs => simOneWayDelayMs;
    internal int SimulatedJitterMs => simJitterMs;

    internal void SetSimulatedLatency(int oneWayMs, int jitterMs)
    {
        if (!CoopTestProbe.IsIsolatedRoomTest) return;
        simOneWayDelayMs = Math.Clamp(oneWayMs, 0, 500);
        simJitterMs = Math.Clamp(jitterMs, 0, Math.Min(150, simOneWayDelayMs));
        if (simOneWayDelayMs == 0)
        {
            DrainSimulatedPayloads(forceAll: true);
            lastServerDeliverAt = 0f;
            lastClientDeliverAt = 0f;
        }
    }

    private float NextDeliveryTime(ref float lastDeliverAt)
    {
        int offset = simJitterMs > 0 ? simLatencyRng.Next(-simJitterMs, simJitterMs + 1) : 0;
        float delaySec = Math.Max(0, simOneWayDelayMs + offset) / 1000f;
        float target = Time.unscaledTime + delaySec;
        if (target < lastDeliverAt) target = lastDeliverAt;
        lastDeliverAt = target;
        return target;
    }

    private void DrainSimulatedPayloads(bool forceAll)
    {
        float now = Time.unscaledTime;
        while (delayedServerPayloads.Count > 0 && (forceAll || delayedServerPayloads.Peek().DeliverAt <= now))
        {
            var item = delayedServerPayloads.Dequeue();
            DispatchServerPayload(item.SenderId, item.Payload);
        }
        while (delayedClientPayloads.Count > 0 && (forceAll || delayedClientPayloads.Peek().DeliverAt <= now))
        {
            var item = delayedClientPayloads.Dequeue();
            DispatchClientPayload(item.Payload);
        }
    }

    internal event Action<CoopBounceImpactMessage>? BounceImpactReceived;
    internal event Action<CoopAidRequestMessage>? AidRequestReceived;
    internal event Action<CoopAidReplyMessage>? AidReplyReceived;
    internal event Action<CoopDartDeclinedMessage>? DartDeclinedReceived;
    internal event Action<CoopCocoonNudgeMessage>? CocoonNudgeReceived;
    internal event Action<CoopFriendlyClashMessage>? FriendlyClashReceived;
    internal event Action<CoopCrossSilkHitMessage>? CrossSilkHitReceived;
    internal event Action<CoopSilkSnareMessage>? SilkSnareReceived;
    internal event Action<CoopGuardPacketMessage>? GuardPacketReceived;
    internal event Action<CoopPerfectParryRewardMessage>? PerfectParryRewardReceived;
    internal event Action<TwinCocoonSnapshot>? TwinCocoonStateReceived;
    internal event Action<CoopComboInputMessage>? ServerComboInputReceived;
    internal event Action<CoopStormGuardReportMessage>? ServerStormGuardReportReceived;
    internal event Action<CoopRuneBlastReportMessage>? ServerRuneBlastReportReceived;
    internal event Action<CoopPaleNailContactMessage>? ServerPaleNailContactReceived;
    internal event Action<ushort>? ServerPeerLeft;
    internal event Action<ComboShowData>? ComboShowReceived;
    internal event Action<CoopStormEchoNoticeMessage>? StormEchoNoticeReceived;
    internal event Action<CoopStormContactMessage>? StormContactReceived;
    internal event Action<CoopStormGuardReportMessage>? ClientStormGuardDeniedReceived;
    internal event Action? SessionReset;

    internal void SetServerPairValidators(Func<ushort, ushort, bool> canParry, Func<ushort, ushort, bool> canTwin)
    {
        serverPairCanParry = canParry;
        serverPairCanTwin = canTwin;
    }

    internal CoopActionsNetwork(
        Func<CoopActionHostRules> readConfiguredHostRules,
        Action<string> log,
        Action onStateChanged)
    {
        this.readConfiguredHostRules = readConfiguredHostRules;
        this.log = log;
        this.onStateChanged = onStateChanged;
    }

    internal void Attach(ISilkRoomContext roomContext, ISilkExtensionTransport extTransport)
    {
        if (attached) return;
        room = roomContext;
        transport = extTransport;
        attached = true;

        transport.RegisterClientHandler(CoopActionsMetadata.ExtensionChannelId, OnClientPayload);
        transport.RegisterServerHandler(CoopActionsMetadata.ExtensionChannelId, OnServerPayload);
        transport.ServerStarted += OnServerStarted;
        transport.ServerStopped += OnServerStopped;
        transport.ServerClientConnected += OnServerClientConnected;
        transport.ServerClientDisconnected += OnServerClientDisconnected;
        room.ConnectionChanged += OnConnectionChanged;

        if (transport.IsServerRunning) OnServerStarted();
        if (room.IsConnected) OnConnectionChanged(true);
    }

    internal void Tick()
    {
        if (!attached || room == null || transport == null) return;

        if (delayedServerPayloads.Count > 0 || delayedClientPayloads.Count > 0)
            DrainSimulatedPayloads(forceAll: false);

        bool connected = room.IsConnected;
        if (connected != wasConnected) OnConnectionChanged(connected);

        if (connected && room.TryGetLocalPlayerId(out ushort localId) &&
            clientState.ReevaluateLocalAcknowledgement(localId))
        {
            log($"[coop-actions] client.snapshot state={clientState.State} hostProto=v{clientState.HostProtocolVersion} readyPeers={clientState.ReadyPeerCount} ack={clientState.IsLocalAcknowledged} rules=0x{(ushort)clientState.EffectiveRules.Flags:X4}");
            onStateChanged();
        }

        if (connected && clientState.TickShouldSendHello(Time.unscaledTimeAsDouble))
        {
            var hello = CoopWireCodec.EncodeClientHello(CoopActionsMetadata.ProtocolVersion);
            transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, hello, reliable: true);
        }

        if (transport.IsServerRunning && serverTwinCoordinator.ActiveSessionCount > 0)
        {
            var emissions = serverTwinCoordinator.Tick(Time.unscaledTime, ValidateTwinPair);
            for (int i = 0; i < emissions.Count; i++)
                BroadcastTwinSnapshot(emissions[i]);
        }

        if (clientState.State != lastLoggedState)
        {
            lastLoggedState = clientState.State;
            log($"[coop-actions] client.state state={clientState.State} hostProto={clientState.HostProtocolVersion} readyPeers={clientState.ReadyPeerCount} rules=0x{(ushort)clientState.EffectiveRules.Flags:X4}");
            if (!IsActive) ResetPeerStates();
            onStateChanged();
        }
    }

    internal bool IsPeerInteractive(ushort peerId) =>
        room != null && room.TryGetLocalPlayerId(out ushort localId) &&
        clientState.IsInteractionActiveWith(localId, peerId);

    internal bool TryGetPeerState(ushort peerId, float now, out RemotePeerActionState state, float maxAge = 1.1f)
    {
        if (peerStates.TryGetValue(peerId, out state!) && state.IsFresh(now, maxAge) && IsPeerInteractive(peerId))
            return true;
        state = null!;
        return false;
    }

    internal void ResetPeerStates()
    {
        peerStates.Clear();
        delayedServerPayloads.Clear();
        delayedClientPayloads.Clear();
        lastServerDeliverAt = 0f;
        lastClientDeliverAt = 0f;
        SessionReset?.Invoke();
    }

    internal string FormatStatusBanner() =>
        clientState.FormatStatusBanner(room?.IsHost == true);

    internal void SendPeerPulse(CoopPeerPulseMessage pulse, bool reliable = false)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodePeerPulse(pulse), reliable);
    }

    internal void SendBounceImpact(CoopBounceImpactMessage impact)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeBounceImpact(impact), reliable: true);
    }

    internal void SendAidRequest(CoopAidRequestMessage request)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeAidRequest(request), reliable: true);
    }

    internal void SendAidReply(CoopAidReplyMessage reply)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeAidReply(reply), reliable: true);
    }

    internal void SendDartDeclined(CoopDartDeclinedMessage declined)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeDartDeclined(declined), reliable: true);
    }

    internal void SendCocoonNudge(CoopCocoonNudgeMessage nudge)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeCocoonNudge(nudge), reliable: false);
    }

    internal void SendFriendlyClash(CoopFriendlyClashMessage clash)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeFriendlyClash(clash), reliable: false);
    }

    internal void SendCrossSilkHit(CoopCrossSilkHitMessage hit)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeCrossSilkHit(hit), reliable: false);
    }

    internal void SendSilkSnare(CoopSilkSnareMessage snare)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeSilkSnare(snare), reliable: true);
    }

    internal void SendGuardPacket(CoopGuardPacketMessage packet)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeGuardPacket(packet), reliable: true);
    }

    internal void SendPerfectParryReport(CoopPerfectParryReportMessage report)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodePerfectParryReport(report), reliable: true);
    }

    internal void SendTwinBind(CoopTwinBindMessage bind)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeTwinBind(bind), reliable: true);
    }

    internal void SendComboInput(CoopComboInputMessage input)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeComboInput(input), reliable: true);
    }

    internal void SendStormGuardReportToServer(CoopStormGuardReportMessage report)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeStormGuardReport(report), reliable: true);
    }

    internal void SendRuneBlastReportToServer(CoopRuneBlastReportMessage report)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodeRuneBlastReport(report), reliable: true);
    }

    internal void SendPaleNailContactToServer(CoopPaleNailContactMessage contact)
    {
        if (!IsActive || transport == null) return;
        transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, CoopWireCodec.EncodePaleNailContact(contact), reliable: true);
    }

    internal void ServerBroadcastComboShow(ComboShowData show)
    {
        if (transport == null || !transport.IsServerRunning) return;
        var bytes = CoopWireCodec.EncodeComboShow(show);
        ushort anchor = hostLedger.IsPeerReady(show.FirstPeer) ? show.FirstPeer : show.SecondPeer;
        if (hostLedger.IsPeerReady(anchor))
            transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, anchor, bytes, reliable: true, includeSender: true);
        else
            transport.BroadcastToClients(CoopActionsMetadata.ExtensionChannelId, bytes, reliable: true);
    }

    internal void ServerBroadcastStormEcho(CoopStormEchoNoticeMessage notice)
    {
        if (transport == null || !transport.IsServerRunning || !hostLedger.IsPeerReady(notice.OwnerId)) return;
        transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, notice.OwnerId,
            CoopWireCodec.EncodeStormEchoNotice(notice), reliable: true, includeSender: true);
    }

    internal void ServerBroadcastStormContact(ushort anchorPeer, CoopStormContactMessage contact)
    {
        if (transport == null || !transport.IsServerRunning || !hostLedger.IsPeerReady(anchorPeer)) return;
        transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, anchorPeer,
            CoopWireCodec.EncodeStormContact(contact), reliable: false, includeSender: false);
    }

    internal void ServerSendStormGuardDenied(ushort targetPeer, CoopStormGuardReportMessage denied)
    {
        if (transport == null || !transport.IsServerRunning || !hostLedger.IsPeerReady(targetPeer)) return;
        transport.SendToClient(CoopActionsMetadata.ExtensionChannelId, targetPeer,
            CoopWireCodec.EncodeStormGuardReport(denied), reliable: true);
    }

    /// <summary>
    /// Host-local zero-frame synchronous shared-shield claim for Twin Cocoon.
    /// Returns true iff Host approved the claim for localPlayerId.
    /// </summary>
    internal bool TryHostClaimTwinShield(ushort localPlayerId, uint serial, uint token, string scene, float x, float y)
    {
        if (transport == null || !transport.IsServerRunning || !hostLedger.ActiveRules.CoopSilkCombos)
            return false;
        var emissions = serverTwinCoordinator.OnBindEvent(
            localPlayerId, TwinBindAction.ClaimShield, serial, token, scene, x, y, Time.unscaledTime, ValidateTwinPair);
        bool granted = false;
        for (int i = 0; i < emissions.Count; i++)
        {
            var snap = emissions[i];
            if (snap.Token == token && snap.Phase == TwinCocoonPhase.Live)
            {
                byte side = snap.FirstPeer == localPlayerId ? (byte)1 : snap.SecondPeer == localPlayerId ? (byte)2 : (byte)0;
                if (side != 0 && snap.Mask == side) granted = true;
            }
            BroadcastTwinSnapshot(snap);
        }
        return granted;
    }

    private void OnConnectionChanged(bool connected)
    {
        wasConnected = connected;
        peerStates.Clear();
        if (connected)
        {
            double now = Time.unscaledTimeAsDouble;
            clientState.OnConnected(now);
            lastLoggedState = clientState.State;
            log($"[coop-actions] client.connected awaiting-handshake proto=v{CoopActionsMetadata.ProtocolVersion}");
            if (transport != null && transport.IsClientConnected && clientState.TickShouldSendHello(now))
            {
                var hello = CoopWireCodec.EncodeClientHello(CoopActionsMetadata.ProtocolVersion);
                transport.SendToServer(CoopActionsMetadata.ExtensionChannelId, hello, reliable: true);
            }
        }
        else
        {
            clientState.OnDisconnected();
            lastLoggedState = clientState.State;
            SessionReset?.Invoke();
            log("[coop-actions] client.disconnected");
        }
        onStateChanged();
    }

    internal bool RefreshHostRules()
    {
        if (transport == null || !transport.IsServerRunning) return false;
        var next = readConfiguredHostRules();
        if (!hostLedger.UpdateRules(next)) return false;
        if (!next.MasterEnabled)
        {
            serverParryMatcher.Clear();
            serverTwinCoordinator.Clear();
        }
        log($"[coop-actions] server.rulesUpdated rules=0x{(ushort)next.Flags:X4}");
        BroadcastHostSnapshot();
        return true;
    }

    private void OnServerStarted()
    {
        var rules = readConfiguredHostRules();
        hostLedger.StartSession(rules);
        serverParryMatcher.Clear();
        serverTwinCoordinator.Clear();
        log($"[coop-actions] server.started proto=v{CoopActionsMetadata.ProtocolVersion} rules=0x{(ushort)rules.Flags:X4}");
        BroadcastHostSnapshot();
    }

    private void OnServerStopped()
    {
        hostLedger.StopSession();
        serverParryMatcher.Clear();
        serverTwinCoordinator.Clear();
        if (room?.IsConnected != true) ResetPeerStates();
        log("[coop-actions] server.stopped");
    }

    private void OnServerClientConnected(ushort playerId)
    {
        if (transport == null || !transport.IsServerRunning) return;
        var payload = CoopWireCodec.EncodeHostSnapshot(hostLedger.BuildSnapshot());
        transport.SendToClient(CoopActionsMetadata.ExtensionChannelId, playerId, payload, reliable: true);
    }

    private void OnServerClientDisconnected(ushort playerId)
    {
        peerStates.Remove(playerId);
        serverParryMatcher.Forget(playerId);
        var stops = serverTwinCoordinator.ForgetPeer(playerId);
        for (int i = 0; i < stops.Count; i++)
            BroadcastTwinSnapshot(stops[i]);
        ServerPeerLeft?.Invoke(playerId);

        if (hostLedger.RemovePeer(playerId))
        {
            log($"[coop-actions] server.peerLeft player={playerId} readyPeers={hostLedger.ReadyPeerCount}");
            BroadcastHostSnapshot();
        }
    }

    private void OnServerPayload(ushort senderId, byte[] payload)
    {
        if (transport == null || !transport.IsServerRunning || payload == null || payload.Length == 0) return;
        if (simOneWayDelayMs > 0 && CoopTestProbe.IsIsolatedRoomTest)
        {
            var copy = new byte[payload.Length];
            Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);
            delayedServerPayloads.Enqueue((NextDeliveryTime(ref lastServerDeliverAt), senderId, copy));
            return;
        }
        DispatchServerPayload(senderId, payload);
    }

    private void DispatchServerPayload(ushort senderId, byte[] payload)
    {
        if (transport == null || !transport.IsServerRunning || payload == null || payload.Length == 0) return;
        var kind = (CoopWireMessageKind)payload[0];

        if (kind == CoopWireMessageKind.ClientHello)
        {
            if (!CoopWireCodec.TryDecodeClientHello(payload, out ushort clientProto)) return;
            bool changed = hostLedger.RecordClientHello(senderId, clientProto, out bool matched);
            if (!matched)
                log($"[coop-actions] server.peerMismatch player={senderId} clientProto=v{clientProto} hostProto=v{CoopActionsMetadata.ProtocolVersion}");
            else if (changed)
                log($"[coop-actions] server.peerReady player={senderId} readyPeers={hostLedger.ReadyPeerCount}");

            var snapshotBytes = CoopWireCodec.EncodeHostSnapshot(hostLedger.BuildSnapshot());
            if (changed) transport.BroadcastToClients(CoopActionsMetadata.ExtensionChannelId, snapshotBytes, reliable: true);
            else transport.SendToClient(CoopActionsMetadata.ExtensionChannelId, senderId, snapshotBytes, reliable: true);
            return;
        }

        // Only relay gameplay payloads from validated v-matched peers when host master switch is enabled.
        if (!hostLedger.ActiveRules.MasterEnabled || !hostLedger.IsPeerReady(senderId)) return;

        switch (kind)
        {
            case CoopWireMessageKind.PeerActionPulse:
                if (CoopWireCodec.TryDecodePeerPulse(payload, out var pulse))
                    transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, senderId,
                        CoopWireCodec.EncodePeerPulse(pulse.WithSender(senderId)), reliable: false, includeSender: false);
                break;

            case CoopWireMessageKind.BounceImpact:
                if (hostLedger.ActiveRules.CoopBounce && CoopWireCodec.TryDecodeBounceImpact(payload, out var impact))
                    transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, senderId,
                        CoopWireCodec.EncodeBounceImpact(impact.WithJumper(senderId)), reliable: true, includeSender: false);
                break;

            case CoopWireMessageKind.AidRequest:
                if (hostLedger.ActiveRules.CoopAid && CoopWireCodec.TryDecodeAidRequest(payload, out var aidReq) &&
                    hostLedger.IsPeerReady(aidReq.TargetId))
                    transport.SendToClient(CoopActionsMetadata.ExtensionChannelId, aidReq.TargetId,
                        CoopWireCodec.EncodeAidRequest(aidReq.WithSender(senderId)), reliable: true);
                break;

            case CoopWireMessageKind.AidReply:
                if (hostLedger.ActiveRules.CoopAid && CoopWireCodec.TryDecodeAidReply(payload, out var aidRep) &&
                    hostLedger.IsPeerReady(aidRep.RequesterId))
                    transport.SendToClient(CoopActionsMetadata.ExtensionChannelId, aidRep.RequesterId,
                        CoopWireCodec.EncodeAidReply(aidRep.WithResponder(senderId)), reliable: true);
                break;

            case CoopWireMessageKind.DartDeclined:
                if (hostLedger.ActiveRules.CoopCarry && CoopWireCodec.TryDecodeDartDeclined(payload, out var decl) &&
                    hostLedger.IsPeerReady(decl.CarrierId))
                    transport.SendToClient(CoopActionsMetadata.ExtensionChannelId, decl.CarrierId,
                        CoopWireCodec.EncodeDartDeclined(decl.WithRider(senderId)), reliable: true);
                break;

            case CoopWireMessageKind.CocoonNudge:
                if (hostLedger.ActiveRules.CoopCocoonCrawl && CoopWireCodec.TryDecodeCocoonNudge(payload, out var nudge))
                    transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, senderId,
                        CoopWireCodec.EncodeCocoonNudge(nudge.WithPlayer(senderId)), reliable: false, includeSender: false);
                break;

            case CoopWireMessageKind.FriendlyClashFx:
                if (hostLedger.ActiveRules.CoopClash && CoopWireCodec.TryDecodeFriendlyClash(payload, out var clash))
                    transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, senderId,
                        CoopWireCodec.EncodeFriendlyClash(clash.WithSender(senderId)), reliable: false, includeSender: false);
                break;

            case CoopWireMessageKind.CrossSilkHitFx:
                if (hostLedger.ActiveRules.CoopCrossSilk && CoopWireCodec.TryDecodeCrossSilkHit(payload, out var silkHit))
                    transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, senderId,
                        CoopWireCodec.EncodeCrossSilkHit(silkHit.WithSender(senderId)), reliable: false, includeSender: false);
                break;

            case CoopWireMessageKind.SilkSnareEvent:
                if (hostLedger.ActiveRules.CoopCrossSilk && CoopWireCodec.TryDecodeSilkSnare(payload, out var snare))
                    transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, senderId,
                        CoopWireCodec.EncodeSilkSnare(snare.WithSender(senderId)), reliable: true, includeSender: false);
                break;

            case CoopWireMessageKind.GuardPacket:
                if (hostLedger.ActiveRules.CoopGuard && CoopWireCodec.TryDecodeGuardPacket(payload, out var guard) &&
                    hostLedger.IsPeerReady(guard.TargetId))
                    transport.SendToClient(CoopActionsMetadata.ExtensionChannelId, guard.TargetId,
                        CoopWireCodec.EncodeGuardPacket(guard.WithSender(senderId)), reliable: true);
                break;

            case CoopWireMessageKind.PerfectParryReport:
                if (hostLedger.ActiveRules.CoopGuard && CoopWireCodec.TryDecodePerfectParryReport(payload, out var report))
                {
                    float now = Time.unscaledTime;
                    var contact = new PerfectParryContact(senderId, report.Serial, $"{report.Scene}|{report.EnemyPath}",
                        report.X, report.Y, now);
                    if (serverParryMatcher.TryMatch(contact, now, ValidateParryPair) is { } matched)
                    {
                        var reward = new CoopPerfectParryRewardMessage(
                            matched.First.PeerId, matched.Second.PeerId,
                            matched.First.Serial, matched.Second.Serial,
                            report.X, report.Y, report.EnemyPath);
                        transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, senderId,
                            CoopWireCodec.EncodePerfectParryReward(reward), reliable: true, includeSender: true);
                    }
                }
                break;

            case CoopWireMessageKind.TwinBindEvent:
                if (hostLedger.ActiveRules.CoopSilkCombos && CoopWireCodec.TryDecodeTwinBind(payload, out var twin))
                {
                    var emissions = serverTwinCoordinator.OnBindEvent(
                        senderId, twin.Action, twin.Serial, twin.Token, twin.Scene, twin.X, twin.Y,
                        Time.unscaledTime, ValidateTwinPair);
                    for (int i = 0; i < emissions.Count; i++)
                        BroadcastTwinSnapshot(emissions[i]);
                }
                break;

            case CoopWireMessageKind.ComboInput:
                if (hostLedger.ActiveRules.CoopSilkCombos && CoopWireCodec.TryDecodeComboInput(payload, out var comboIn))
                    ServerComboInputReceived?.Invoke(comboIn.WithSender(senderId));
                break;

            case CoopWireMessageKind.StormGuardReport:
                if (hostLedger.ActiveRules.CoopSilkCombos && CoopWireCodec.TryDecodeStormGuardReport(payload, out var guardRep))
                    ServerStormGuardReportReceived?.Invoke(guardRep.WithSender(senderId));
                break;

            case CoopWireMessageKind.RuneBlastReport:
                if (hostLedger.ActiveRules.CoopSilkCombos && CoopWireCodec.TryDecodeRuneBlastReport(payload, out var runeRep))
                    ServerRuneBlastReportReceived?.Invoke(runeRep.WithSender(senderId));
                break;

            case CoopWireMessageKind.PaleNailContact:
                if (hostLedger.ActiveRules.CoopSilkCombos && CoopWireCodec.TryDecodePaleNailContact(payload, out var nailRep))
                    ServerPaleNailContactReceived?.Invoke(nailRep.WithSender(senderId));
                break;
        }
    }

    private bool ValidateParryPair(ushort a, ushort b) =>
        hostLedger.IsPeerReady(a) && hostLedger.IsPeerReady(b) &&
        (serverPairCanParry == null || serverPairCanParry(a, b));

    private bool ValidateTwinPair(ushort a, ushort b) =>
        hostLedger.IsPeerReady(a) && hostLedger.IsPeerReady(b) &&
        (serverPairCanTwin == null || serverPairCanTwin(a, b));

    private void BroadcastTwinSnapshot(TwinCocoonSnapshot snap)
    {
        if (transport == null || !transport.IsServerRunning) return;
        var bytes = CoopWireCodec.EncodeTwinCocoon(snap);
        ushort anchor = hostLedger.IsPeerReady(snap.FirstPeer) ? snap.FirstPeer : snap.SecondPeer;
        if (hostLedger.IsPeerReady(anchor))
            transport.BroadcastToSameScene(CoopActionsMetadata.ExtensionChannelId, anchor, bytes, reliable: true, includeSender: true);
        else
            transport.BroadcastToClients(CoopActionsMetadata.ExtensionChannelId, bytes, reliable: true);
    }

    private void OnClientPayload(byte[] payload)
    {
        if (payload == null || payload.Length == 0) return;
        if (simOneWayDelayMs > 0 && CoopTestProbe.IsIsolatedRoomTest)
        {
            var copy = new byte[payload.Length];
            Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);
            delayedClientPayloads.Enqueue((NextDeliveryTime(ref lastClientDeliverAt), copy));
            return;
        }
        DispatchClientPayload(payload);
    }

    private void DispatchClientPayload(byte[] payload)
    {
        if (payload == null || payload.Length == 0) return;
        var kind = (CoopWireMessageKind)payload[0];

        if (kind == CoopWireMessageKind.HostStateSnapshot)
        {
            if (!CoopWireCodec.TryDecodeHostSnapshot(payload, out var snapshot)) return;
            var before = clientState.State;
            var beforeRules = clientState.EffectiveRules;
            int beforeCount = clientState.ReadyPeerCount;
            bool beforeAck = clientState.IsLocalAcknowledged;
            bool wasActive = IsActive;
            ushort? localId = room != null && room.TryGetLocalPlayerId(out ushort lid) ? lid : null;
            if (!clientState.OnHostSnapshot(snapshot, localId)) return;
            if (!IsActive)
            {
                peerStates.Clear();
                if (wasActive) SessionReset?.Invoke();
            }
            else if (peerStates.Count > 0)
            {
                stalePeerIds.Clear();
                foreach (var peerId in peerStates.Keys)
                    if (!IsPeerInteractive(peerId)) stalePeerIds.Add(peerId);
                for (int i = 0; i < stalePeerIds.Count; i++)
                    peerStates.Remove(stalePeerIds[i]);
            }
            if (before != clientState.State || beforeRules != clientState.EffectiveRules ||
                beforeCount != clientState.ReadyPeerCount || beforeAck != clientState.IsLocalAcknowledged)
            {
                lastLoggedState = clientState.State;
                log($"[coop-actions] client.snapshot state={clientState.State} hostProto=v{snapshot.HostProtocolVersion} readyPeers={clientState.ReadyPeerCount} ack={clientState.IsLocalAcknowledged} rules=0x{(ushort)clientState.EffectiveRules.Flags:X4}");
                onStateChanged();
            }
            return;
        }

        if (!IsActive) return;

        switch (kind)
        {
            case CoopWireMessageKind.PeerActionPulse:
                if (CoopWireCodec.TryDecodePeerPulse(payload, out var pulse) && IsPeerInteractive(pulse.SenderId))
                {
                    if (!peerStates.TryGetValue(pulse.SenderId, out var slot))
                        peerStates[pulse.SenderId] = slot = new RemotePeerActionState();
                    slot.Pulse = pulse;
                    slot.ReceivedAt = Time.unscaledTime;
                }
                break;

            case CoopWireMessageKind.BounceImpact:
                if (CoopWireCodec.TryDecodeBounceImpact(payload, out var impact) && IsPeerInteractive(impact.JumperId))
                    BounceImpactReceived?.Invoke(impact);
                break;

            case CoopWireMessageKind.AidRequest:
                if (CoopWireCodec.TryDecodeAidRequest(payload, out var aidReq) && IsPeerInteractive(aidReq.SenderId))
                    AidRequestReceived?.Invoke(aidReq);
                break;

            case CoopWireMessageKind.AidReply:
                if (CoopWireCodec.TryDecodeAidReply(payload, out var aidRep) && IsPeerInteractive(aidRep.ResponderId))
                    AidReplyReceived?.Invoke(aidRep);
                break;

            case CoopWireMessageKind.DartDeclined:
                if (CoopWireCodec.TryDecodeDartDeclined(payload, out var decl) && IsPeerInteractive(decl.RiderId))
                    DartDeclinedReceived?.Invoke(decl);
                break;

            case CoopWireMessageKind.CocoonNudge:
                if (CoopWireCodec.TryDecodeCocoonNudge(payload, out var nudge) && IsPeerInteractive(nudge.PlayerId))
                    CocoonNudgeReceived?.Invoke(nudge);
                break;

            case CoopWireMessageKind.FriendlyClashFx:
                if (CoopWireCodec.TryDecodeFriendlyClash(payload, out var clash) && IsPeerInteractive(clash.SenderId))
                    FriendlyClashReceived?.Invoke(clash);
                break;

            case CoopWireMessageKind.CrossSilkHitFx:
                if (CoopWireCodec.TryDecodeCrossSilkHit(payload, out var silkHit) && IsPeerInteractive(silkHit.SenderId))
                    CrossSilkHitReceived?.Invoke(silkHit);
                break;

            case CoopWireMessageKind.SilkSnareEvent:
                if (CoopWireCodec.TryDecodeSilkSnare(payload, out var snare) && IsPeerInteractive(snare.SenderId))
                    SilkSnareReceived?.Invoke(snare);
                break;

            case CoopWireMessageKind.GuardPacket:
                if (CoopWireCodec.TryDecodeGuardPacket(payload, out var guard) && IsPeerInteractive(guard.SenderId))
                    GuardPacketReceived?.Invoke(guard);
                break;

            case CoopWireMessageKind.PerfectParryReward:
                if (CoopWireCodec.TryDecodePerfectParryReward(payload, out var reward))
                    PerfectParryRewardReceived?.Invoke(reward);
                break;

            case CoopWireMessageKind.TwinCocoonState:
                if (CoopWireCodec.TryDecodeTwinCocoon(payload, out var twinSnap))
                    TwinCocoonStateReceived?.Invoke(twinSnap);
                break;

            case CoopWireMessageKind.ComboShow:
                if (CoopWireCodec.TryDecodeComboShow(payload, out var comboShow))
                    ComboShowReceived?.Invoke(comboShow);
                break;

            case CoopWireMessageKind.StormEchoNotice:
                if (CoopWireCodec.TryDecodeStormEchoNotice(payload, out var echoNotice))
                    StormEchoNoticeReceived?.Invoke(echoNotice);
                break;

            case CoopWireMessageKind.StormContactFx:
                if (CoopWireCodec.TryDecodeStormContact(payload, out var stormContact))
                    StormContactReceived?.Invoke(stormContact);
                break;

            case CoopWireMessageKind.StormGuardReport:
                if (CoopWireCodec.TryDecodeStormGuardReport(payload, out var denied) &&
                    denied.Signal == StormGuardSignal.Denied)
                    ClientStormGuardDeniedReceived?.Invoke(denied);
                break;
        }
    }

    private void BroadcastHostSnapshot()
    {
        if (transport == null || !transport.IsServerRunning) return;
        var payload = CoopWireCodec.EncodeHostSnapshot(hostLedger.BuildSnapshot());
        transport.BroadcastToClients(CoopActionsMetadata.ExtensionChannelId, payload, reliable: true);
    }

    public void Dispose()
    {
        if (!attached) return;
        attached = false;
        peerStates.Clear();
        delayedServerPayloads.Clear();
        delayedClientPayloads.Clear();
        simOneWayDelayMs = 0;
        simJitterMs = 0;
        if (transport != null)
        {
            transport.UnregisterClientHandler(CoopActionsMetadata.ExtensionChannelId);
            transport.UnregisterServerHandler(CoopActionsMetadata.ExtensionChannelId);
            transport.ServerStarted -= OnServerStarted;
            transport.ServerStopped -= OnServerStopped;
            transport.ServerClientConnected -= OnServerClientConnected;
            transport.ServerClientDisconnected -= OnServerClientDisconnected;
        }
        if (room != null) room.ConnectionChanged -= OnConnectionChanged;
        room = null;
        transport = null;
    }
}

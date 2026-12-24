// Phase 1 #4: Assist Heal (援助回血).
// Hold Coop key facing an injured interactive teammate (<= 5u) and press Bind to spend your own silk
// and restore up to 2 masks to them (works even when caster is at full health; refunds silk on cancel/decline).
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.AssistBind.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilkConnect.Api;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class AssistHealController : IDisposable
{
    private static readonly string[] NormalBindFlags =
    {
        "Is Witch Equipped", "Is Warrior Equipped", "Is Shaman Equipped",
        "Is Seafarer Equipped", "Is Seafarer V2 Equipped", "Is Any Seafarer Equipped"
    };

    private static AssistHealController? active;

    private sealed class AidCast
    {
        internal readonly Fsm Bind;
        internal readonly ushort TargetId;
        internal readonly uint TargetAidToken;
        internal readonly PlayerData Owner;
        internal readonly uint Sequence;
        internal readonly AidPaymentTracker Payment = new();
        internal string Scene = "";
        internal float SentAt;
        internal int Retries;

        internal AidCast(Fsm bind, ushort targetId, uint token, PlayerData owner, uint sequence)
        {
            Bind = bind;
            TargetId = targetId;
            TargetAidToken = token;
            Owner = owner;
            Sequence = sequence;
        }
    }

    private readonly CoopActionsNetwork network;
    private readonly CoopActionsSettings settings;
    private readonly Action<string> log;
    private readonly Func<bool> isPairActionBusy;
    private readonly Harmony harmony = new("org.silkconnect.coopactions.aid");
    private readonly Dictionary<ushort, AidReceiptTracker> receipts = new();

    private AidCast? activeCast;
    private AidCast? sentCast;
    private uint localAidToken;
    private uint nextSequence;
    private bool localCanBeAided;

    internal uint LocalAidToken => localAidToken;
    internal bool LocalCanBeAided => localCanBeAided;
    internal bool IsCastingAid => activeCast != null;

    internal event Action<FsmState>? BindStateBefore;
    internal event Action<FsmState>? BindStateAfter;
    internal event Action<FsmState>? SilkSpecialStateAfter;

    internal AssistHealController(
        CoopActionsNetwork network,
        CoopActionsSettings settings,
        Func<bool> isPairActionBusy,
        Action<string> log)
    {
        this.network = network;
        this.settings = settings;
        this.isPairActionBusy = isPairActionBusy;
        this.log = log;
        active = this;

        network.AidRequestReceived += OnAidRequest;
        network.AidReplyReceived += OnAidReply;

        var onEnter = AccessTools.Method(typeof(FsmState), nameof(FsmState.OnEnter));
        if (onEnter != null)
        {
            harmony.Patch(onEnter,
                prefix: new HarmonyMethod(typeof(AssistHealController), nameof(BeforeStateEnter)),
                postfix: new HarmonyMethod(typeof(AssistHealController), nameof(AfterStateEnter)));
        }
    }

    internal void Tick(HeroController? hero, IReadOnlyList<SilkPeerSnapshot> peers, bool enabled, float now)
    {
        var data = PlayerData.instance;
        bool canReceive = enabled && hero != null && data != null &&
            SilkConnectApi.Players?.IsLocalGameplayActionable() == true &&
            !data.IsAnyCursed &&
            AidReceiptTracker.RecoveryAmount(data.health, data.CurrentMaxHealth) > 0;

        if (canReceive)
        {
            if (localAidToken == 0) localAidToken = NextNonZeroToken();
            localCanBeAided = true;
        }
        else
        {
            localAidToken = 0;
            localCanBeAided = false;
        }

        if (activeCast is { } cast)
        {
            if (hero == null || cast.Bind.GameObject != hero.gameObject || cast.Bind.ActiveStateName == "Idle")
            {
                activeCast = null;
            }
            else if (!cast.Payment.Cancelled && (!enabled || !IsAidCandidate(cast.TargetId, hero, now, out uint token) || token != cast.TargetAidToken))
            {
                RefundCast(cast);
            }
        }

        if (sentCast is { } sent && now - sent.SentAt >= 2.5f)
        {
            if (!enabled || sent.Retries >= 2)
            {
                RefundCast(sent);
                sentCast = null;
            }
            else
            {
                sent.Retries++;
                SendCast(sent, now);
            }
        }
    }

    private bool IsAidCandidate(ushort peerId, HeroController hero, float now, out uint aidToken)
    {
        aidToken = 0;
        var room = SilkConnectApi.Room;
        if (room == null || !network.TryGetPeerState(peerId, now, out var state)) return false;
        if ((state.Pulse.Flags & CoopPeerStateFlags.CanBeAided) == 0 || state.Pulse.AidToken == 0) return false;
        if (SilkConnectApi.Rescue?.IsPeerDown(peerId) == true) return false;
        var avatar = room.GetRemotePlayerAvatar(peerId);
        if (avatar == null) return false;
        if (SilkConnectApi.Players != null &&
            SilkConnectApi.Players.TryGetPeerVitals(peerId, out var vitals) &&
            vitals.AgeSeconds <= 3f &&
            AidReceiptTracker.RecoveryAmount(vitals.Health, vitals.MaxHealth) == 0)
            return false;

        Vector2 delta = (Vector2)(avatar.transform.position - hero.transform.position);
        if (delta.sqrMagnitude > CoopTargetSelector.DefaultReach * CoopTargetSelector.DefaultReach) return false;
        aidToken = state.Pulse.AidToken;
        return true;
    }

    private ushort? FindAidTarget(HeroController hero, float now, out uint token)
    {
        token = 0;
        var room = SilkConnectApi.Room;
        if (room == null) return null;
        var peers = new List<SilkPeerSnapshot>();
        room.GetSameScenePeers(peers);

        var selector = new CoopTargetSelector();
        var tokens = new Dictionary<ushort, uint>();
        for (int i = 0; i < peers.Count; i++)
        {
            ushort id = peers[i].PlayerId;
            if (!IsAidCandidate(id, hero, now, out uint peerToken)) continue;
            var avatar = room.GetRemotePlayerAvatar(id);
            if (avatar == null) continue;
            Vector2 delta = (Vector2)(avatar.transform.position - hero.transform.position);
            selector.Consider(id, delta.x, delta.y, hero.cState.facingRight);
            tokens[id] = peerToken;
        }
        if (selector.Id is { } chosen && tokens.TryGetValue(chosen, out token))
            return chosen;
        return null;
    }

    private sealed class StateEnterContext
    {
        internal AidCast? Cast;
        internal int SilkBefore;
        internal bool RecordedStart;
        internal bool RestoringSkipHeal;
        internal bool PriorSkipHeal;
    }

    private static void BeforeStateEnter(FsmState __instance, out StateEnterContext? __state)
    {
        __state = null;
        if (__instance == null || active is not { } self) return;
        var fsm = __instance.Fsm;
        if (fsm == null || fsm.Name != "Bind") return;
        var hero = HeroController.UnsafeInstance;
        if (hero == null || fsm.GameObject != hero.gameObject) return;

        // Detect Coop + Bind start before Bind Start consumes silk.
        if (self.activeCast == null &&
            __instance.Name is "Can Quick Craft?" or "Bind Start" &&
            self.network.IsActive && self.network.EffectiveRules.CoopAid &&
            self.sentCast == null && !self.isPairActionBusy() &&
            CoopInputHelper.IsCoopHeld(self.settings) &&
            SilkConnectApi.Players?.IsLocalGameplayActionable() == true &&
            PlayerData.instance is { disableSilkAbilities: false, IsAnyCursed: false } data &&
            !hero.cState.isMaggoted &&
            data.silk >= SilkSpool.BindCost &&
            fsm.Variables.FindFsmBool("Skip Heal") != null &&
            fsm.Variables.FindFsmInt("Heal Amount") != null)
        {
            if (self.FindAidTarget(hero, Time.unscaledTime, out uint token) is { } targetId)
            {
                self.activeCast = new AidCast(fsm, targetId, token, data, ++self.nextSequence);
                self.log($"[coop-actions] aid.begin target={targetId} seq={self.activeCast.Sequence}");
            }
        }

        if (self.activeCast is not { } cast || !ReferenceEquals(cast.Bind, fsm))
        {
            self.BindStateBefore?.Invoke(__instance);
            return;
        }
        var vars = fsm.Variables;

        switch (__instance.Name)
        {
            case "Can Quick Craft?":
                foreach (string flagName in NormalBindFlags)
                    if (vars.FindFsmBool(flagName) is { } flag) flag.Value = false;
                break;

            case "Quick Craft?":
                if (vars.FindFsmBool("Was Up Pressed") is { } up) up.Value = false;
                break;

            case "Bind Start":
                if (vars.FindFsmInt("Bind Amount") is { } amount) amount.Value = 1;
                if (vars.FindFsmInt("Heal Amount") is { } healAmt) healAmt.Value = 0;
                __state = new StateEnterContext { Cast = cast, SilkBefore = cast.Owner.silk, RecordedStart = true };
                break;

            case "Heal":
                var skip = vars.FindFsmBool("Skip Heal");
                if (vars.FindFsmInt("Heal Amount") is { } hAmt) hAmt.Value = 0;
                bool priorSkip = skip != null && skip.Value;
                if (skip != null) skip.Value = true;
                self.activeCast = null;
                __state = new StateEnterContext { Cast = cast, RestoringSkipHeal = true, PriorSkipHeal = priorSkip };
                break;

            case "Leave Scene Bind?":
                if (vars.FindFsmInt("Heal Amount") is { } leaveHeal) leaveHeal.Value = 0;
                RefundCast(cast);
                self.activeCast = null;
                break;

            default:
                bool starting = __instance.Name == "Cancel All" && vars.FindFsmBool("Do Bind") is { Value: true };
                if (AidPaymentTracker.EndsCast(__instance.Name, starting))
                    self.activeCast = null;
                break;
        }
    }

    private static void AfterStateEnter(FsmState __instance, StateEnterContext? __state)
    {
        if (active is not { } self) return;
        if (__state == null || __state.Cast == null)
        {
            var hero = HeroController.UnsafeInstance;
            if (hero != null && __instance?.Fsm != null)
            {
                if (__instance.Fsm.Name == "Bind" && __instance.Fsm.GameObject == hero.gameObject)
                {
                    self.BindStateAfter?.Invoke(__instance);
                }
                else if (hero.silkSpecialFSM != null &&
                         ReferenceEquals(__instance.Fsm, hero.silkSpecialFSM.Fsm) &&
                         __instance.Name is "Extend" or "BossNeedle Cast" or "Build Enemy Array" or "Parry Clash")
                {
                    self.SilkSpecialStateAfter?.Invoke(__instance);
                }
            }
            return;
        }
        if (__state.RecordedStart)
        {
            __state.Cast.Payment.Record(__state.SilkBefore, __state.Cast.Owner.silk);
            if (__state.Cast.Payment.Cancelled) RefundCast(__state.Cast);
        }
        else if (__state.RestoringSkipHeal)
        {
            var skip = __instance.Fsm?.Variables.FindFsmBool("Skip Heal");
            if (skip != null) skip.Value = __state.PriorSkipHeal;
            if (!__state.PriorSkipHeal) self.FinishAid(__state.Cast);
        }
    }

    private void FinishAid(AidCast cast)
    {
        var hero = HeroController.UnsafeInstance;
        float now = Time.unscaledTime;
        if (!network.IsActive || !network.EffectiveRules.CoopAid || hero == null ||
            cast.Payment.Cancelled || cast.Payment.Paid <= 0 ||
            !IsAidCandidate(cast.TargetId, hero, now, out uint token) || token != cast.TargetAidToken)
        {
            RefundCast(cast);
            return;
        }

        cast.Scene = SilkConnectApi.Room?.CurrentScene ?? "";
        sentCast = cast;
        SendCast(cast, now);
    }

    private void SendCast(AidCast cast, float now)
    {
        cast.SentAt = now;
        network.SendAidRequest(new CoopAidRequestMessage(0, cast.TargetId, cast.Sequence, cast.TargetAidToken, cast.Scene));
        log($"[coop-actions] aid.send target={cast.TargetId} seq={cast.Sequence} paid={cast.Payment.Paid}");
    }

    private void OnAidRequest(CoopAidRequestMessage req)
    {
        if (!network.EffectiveRules.CoopAid) return;
        if (!receipts.TryGetValue(req.SenderId, out var tracker))
            receipts[req.SenderId] = tracker = new AidReceiptTracker();

        var result = tracker.Answer(req.Sequence, () => ApplyAidLocally(req));
        network.SendAidReply(new CoopAidReplyMessage(0, req.SenderId, req.Sequence, req.AidToken, result));
        log($"[coop-actions] aid.answer sender={req.SenderId} seq={req.Sequence} result={result}");
    }

    private bool ApplyAidLocally(CoopAidRequestMessage req)
    {
        var hero = HeroController.UnsafeInstance;
        var data = PlayerData.instance;
        var room = SilkConnectApi.Room;
        if (hero == null || data == null || room == null || !localCanBeAided) return false;
        if (!AidReceiptTracker.IsFresh(room.CurrentScene, req.Scene, localAidToken, req.AidToken)) return false;
        if (SilkConnectApi.Players?.IsLocalGameplayActionable() != true || data.IsAnyCursed) return false;
        var senderAvatar = room.GetRemotePlayerAvatar(req.SenderId);
        if (senderAvatar == null) return false;
        if (((Vector2)(senderAvatar.transform.position - hero.transform.position)).sqrMagnitude >
            CoopTargetSelector.DefaultReach * CoopTargetSelector.DefaultReach)
            return false;

        int recovery = AidReceiptTracker.RecoveryAmount(data.health, data.CurrentMaxHealth);
        if (recovery <= 0) return false;
        int before = data.health;
        hero.AddHealth(recovery);
        if (data.health <= before) return false;

        hero.transform.Find("Bind Effects/Pt Heal")?.GetComponent<ParticleSystem>()?.Play();
        CoopInputHelper.SpawnSmallSilkBurst(hero.transform.position);
        return true;
    }

    private void OnAidReply(CoopAidReplyMessage reply)
    {
        if (sentCast is not { } sent || sent.TargetId != reply.ResponderId ||
            sent.Sequence != reply.Sequence || sent.TargetAidToken != reply.AidToken)
            return;
        sentCast = null;
        if (reply.Result == AidResult.Declined)
        {
            RefundCast(sent);
            log($"[coop-actions] aid.refunded target={reply.ResponderId} seq={reply.Sequence}");
        }
        else
        {
            log($"[coop-actions] aid.applied target={reply.ResponderId} seq={reply.Sequence}");
        }
    }

    private static void RefundCast(AidCast cast)
    {
        int refund = cast.Payment.Cancel();
        if (refund > 0 && ReferenceEquals(cast.Owner, PlayerData.instance) &&
            HeroController.UnsafeInstance is { } hero && !hero.cState.dead)
        {
            hero.AddSilk(refund, true);
        }
    }

    private static uint NextNonZeroToken()
    {
        uint v = (uint)Guid.NewGuid().GetHashCode();
        return v == 0 ? 1u : v;
    }

    internal void Clear()
    {
        if (activeCast != null) RefundCast(activeCast);
        if (sentCast != null) RefundCast(sentCast);
        activeCast = null;
        sentCast = null;
        localAidToken = 0;
        localCanBeAided = false;
        receipts.Clear();
    }

    public void Dispose()
    {
        Clear();
        harmony.UnpatchSelf();
        if (ReferenceEquals(active, this)) active = null;
    }
}

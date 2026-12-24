// Pure C# host rule configuration, capability negotiation, unilateral-install degradation state machine,
// keybind presets, and attribution constants for SilkConnect.CoopActions.
//
// Gameplay design & rule reference: JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Settings/ServerSettings.cs & SSMP/Game/Client/Save/CoopActionRules.cs.
// Copyright (c) JadeWithinInk & SSMP contributors. Adapted for SilkConnect's independent expansion architecture.

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace SilkConnect.CoopActions;

public static class CoopActionsMetadata
{
    public const string PluginGuid = "org.silkconnect.coopactions";
    public const string PluginName = "SilkConnect CoopActions";
    public const string PluginVersion = "0.1.0";
    public const string ExtensionChannelId = "org.silkconnect.coopactions";
    public const ushort ProtocolVersion = 4;
    public const int RequiredSilkConnectApiVersion = 1;
    public const string MinimumSilkConnectVersion = "0.2.5";
    public const string TestedGameVersion = "1.1.33502";
    public const string TestedSteamBuild = "27590378";
    public const string UpstreamSourceRepo = "https://github.com/JadeWithinInk/SSMP";
    public const string UpstreamReferenceCommit = "24335cf";

    // Permanent non-hideable attribution text shown at top of the in-game F8 extension sub-page.
    public const string InGameAttributionBanner =
        "玩法创意与参考实现源自 JadeWithinInk/SSMP（LGPL-2.1）· SilkConnect 非官方独立拓展包 · 问题请报本包勿扰原作者";
}

[Flags]
public enum CoopActionRuleFlags : ushort
{
    None = 0,
    MasterEnabled = 1 << 0,
    CoopBounce = 1 << 1,
    CoopTether = 1 << 2,
    CoopAid = 1 << 3,
    CoopCarry = 1 << 4,
    CoopCocoonCrawl = 1 << 5,
    CoopClash = 1 << 6,
    CoopGuard = 1 << 7,
    CoopCrossSilk = 1 << 8,
    CoopDuet = 1 << 9,
    CoopSilkCombos = 1 << 10,

    All = MasterEnabled | CoopBounce | CoopTether | CoopAid | CoopCarry |
          CoopCocoonCrawl | CoopClash | CoopGuard | CoopCrossSilk | CoopDuet | CoopSilkCombos
}

public readonly struct CoopActionHostRules : IEquatable<CoopActionHostRules>
{
    public CoopActionRuleFlags Flags { get; }

    public static CoopActionHostRules Default => new(CoopActionRuleFlags.All);
    public static CoopActionHostRules Disabled => new(CoopActionRuleFlags.None);

    public CoopActionHostRules(CoopActionRuleFlags flags)
    {
        Flags = flags & CoopActionRuleFlags.All;
    }

    public bool MasterEnabled => HasRaw(CoopActionRuleFlags.MasterEnabled);
    public bool CoopBounce => IsEffective(CoopActionRuleFlags.CoopBounce);
    public bool CoopTether => IsEffective(CoopActionRuleFlags.CoopTether);
    public bool CoopAid => IsEffective(CoopActionRuleFlags.CoopAid);
    public bool CoopCarry => IsEffective(CoopActionRuleFlags.CoopCarry);
    public bool CoopCocoonCrawl => IsEffective(CoopActionRuleFlags.CoopCocoonCrawl);
    public bool CoopClash => IsEffective(CoopActionRuleFlags.CoopClash);
    public bool CoopGuard => IsEffective(CoopActionRuleFlags.CoopGuard);
    public bool CoopCrossSilk => IsEffective(CoopActionRuleFlags.CoopCrossSilk);
    public bool CoopDuet => IsEffective(CoopActionRuleFlags.CoopDuet);
    public bool CoopSilkCombos => IsEffective(CoopActionRuleFlags.CoopSilkCombos);

    public bool HasRaw(CoopActionRuleFlags flag) => (Flags & flag) == flag;
    public bool IsEffective(CoopActionRuleFlags flag) => MasterEnabled && (Flags & flag) == flag;

    public CoopActionHostRules WithFlag(CoopActionRuleFlags flag, bool enabled)
    {
        var updated = enabled ? (Flags | flag) : (Flags & ~flag);
        return new CoopActionHostRules(updated);
    }

    public bool Equals(CoopActionHostRules other) => Flags == other.Flags;
    public override bool Equals(object? obj) => obj is CoopActionHostRules other && Equals(other);
    public override int GetHashCode() => (int)Flags;
    public static bool operator ==(CoopActionHostRules left, CoopActionHostRules right) => left.Equals(right);
    public static bool operator !=(CoopActionHostRules left, CoopActionHostRules right) => !left.Equals(right);
}

public enum CoopKeyPreset : byte
{
    G = 0,
    H = 1,
    V = 2,
    X = 3,
    Tab = 4,
    None = 5
}

public static class CoopKeyPresets
{
    public static readonly string[] Labels = { "G（默认）", "H", "V", "X", "Tab", "禁用键盘（仅手柄）" };

    public static CoopKeyPreset Normalize(int index) =>
        index is >= 0 and <= (int)CoopKeyPreset.None ? (CoopKeyPreset)index : CoopKeyPreset.G;
}

public enum CoopSessionCapabilityState : byte
{
    Offline = 0,
    AwaitingHostHandshake = 1,
    HostMissingOrHibernating = 2,
    ProtocolMismatch = 3,
    Active = 4
}

public enum CoopWireMessageKind : byte
{
    ClientHello = 1,
    HostStateSnapshot = 2,
    PeerActionPulse = 10,
    BounceImpact = 11,
    AidRequest = 12,
    AidReply = 13,
    DartDeclined = 14,
    CocoonNudge = 15,
    FriendlyClashFx = 16,
    CrossSilkHitFx = 20,
    SilkSnareEvent = 21,
    GuardPacket = 22,
    PerfectParryReport = 23,
    PerfectParryReward = 24,
    TwinBindEvent = 25,
    TwinCocoonState = 26,
    ComboInput = 30,
    ComboShow = 31,
    StormEchoNotice = 32,
    StormContactFx = 33,
    StormGuardReport = 34,
    RuneBlastReport = 35,
    PaleNailContact = 36
}

[Flags]
public enum CoopPeerStateFlags : ushort
{
    None = 0,
    NeedolinPerforming = 1 << 0,
    CarryReady = 1 << 1,
    CanBeAided = 1 << 2,
    CanSharpDart = 1 << 3
}

public readonly struct CoopPeerPulseMessage
{
    public ushort SenderId { get; }
    public CoopPeerStateFlags Flags { get; }
    public BraceStance Brace { get; }
    public uint BraceToken { get; }
    public uint AidToken { get; }
    public TetherSignal Tether { get; }
    public CarrySignal Carry { get; }
    public CrossSilkSignal CrossSilk { get; }

    public CoopPeerPulseMessage(
        ushort senderId,
        CoopPeerStateFlags flags,
        BraceStance brace,
        uint braceToken,
        uint aidToken,
        TetherSignal tether,
        CarrySignal carry,
        CrossSilkSignal crossSilk = default)
    {
        SenderId = senderId;
        Flags = flags;
        Brace = brace;
        BraceToken = braceToken;
        AidToken = aidToken;
        Tether = tether;
        Carry = carry;
        CrossSilk = crossSilk;
    }

    public CoopPeerPulseMessage WithSender(ushort senderId) =>
        new(senderId, Flags, Brace, BraceToken, AidToken, Tether, Carry, CrossSilk);
}

public readonly struct CoopBounceImpactMessage
{
    public ushort JumperId { get; }
    public ushort SupportId { get; }
    public uint BraceToken { get; }
    public float X { get; }
    public float Y { get; }

    public CoopBounceImpactMessage(ushort jumperId, ushort supportId, uint braceToken, float x, float y)
    {
        JumperId = jumperId;
        SupportId = supportId;
        BraceToken = braceToken;
        X = x;
        Y = y;
    }

    public CoopBounceImpactMessage WithJumper(ushort jumperId) =>
        new(jumperId, SupportId, BraceToken, X, Y);
}

public readonly struct CoopAidRequestMessage
{
    public ushort SenderId { get; }
    public ushort TargetId { get; }
    public uint Sequence { get; }
    public uint AidToken { get; }
    public string Scene { get; }

    public CoopAidRequestMessage(ushort senderId, ushort targetId, uint sequence, uint aidToken, string scene)
    {
        SenderId = senderId;
        TargetId = targetId;
        Sequence = sequence;
        AidToken = aidToken;
        Scene = scene ?? "";
    }

    public CoopAidRequestMessage WithSender(ushort senderId) =>
        new(senderId, TargetId, Sequence, AidToken, Scene);
}

public readonly struct CoopAidReplyMessage
{
    public ushort ResponderId { get; }
    public ushort RequesterId { get; }
    public uint Sequence { get; }
    public uint AidToken { get; }
    public AidResult Result { get; }

    public CoopAidReplyMessage(ushort responderId, ushort requesterId, uint sequence, uint aidToken, AidResult result)
    {
        ResponderId = responderId;
        RequesterId = requesterId;
        Sequence = sequence;
        AidToken = aidToken;
        Result = result;
    }

    public CoopAidReplyMessage WithResponder(ushort responderId) =>
        new(responderId, RequesterId, Sequence, AidToken, Result);
}

public readonly struct CoopDartDeclinedMessage
{
    public ushort RiderId { get; }
    public ushort CarrierId { get; }
    public uint PairToken { get; }

    public CoopDartDeclinedMessage(ushort riderId, ushort carrierId, uint pairToken)
    {
        RiderId = riderId;
        CarrierId = carrierId;
        PairToken = pairToken;
    }

    public CoopDartDeclinedMessage WithRider(ushort riderId) =>
        new(riderId, CarrierId, PairToken);
}

public enum CocoonNudgeKind : byte
{
    Hop = 1,
    Wiggle = 2
}

public readonly struct CoopCocoonNudgeMessage
{
    public ushort PlayerId { get; }
    public CocoonNudgeKind Kind { get; }

    public CoopCocoonNudgeMessage(ushort playerId, CocoonNudgeKind kind)
    {
        PlayerId = playerId;
        Kind = kind;
    }

    public CoopCocoonNudgeMessage WithPlayer(ushort playerId) => new(playerId, Kind);
}

public readonly struct CoopFriendlyClashMessage
{
    public ushort SenderId { get; }
    public float X { get; }
    public float Y { get; }
    public bool Precise { get; }
    public byte Streak { get; }

    public CoopFriendlyClashMessage(ushort senderId, float x, float y, bool precise, byte streak)
    {
        SenderId = senderId;
        X = x;
        Y = y;
        Precise = precise;
        Streak = streak;
    }

    public CoopFriendlyClashMessage WithSender(ushort senderId) => new(senderId, X, Y, Precise, Streak);
}

public readonly struct CoopCrossSilkHitMessage
{
    public ushort SenderId { get; }
    public uint LinkToken { get; }
    public float X { get; }
    public float Y { get; }

    public CoopCrossSilkHitMessage(ushort senderId, uint linkToken, float x, float y)
    {
        SenderId = senderId;
        LinkToken = linkToken;
        X = x;
        Y = y;
    }

    public CoopCrossSilkHitMessage WithSender(ushort senderId) => new(senderId, LinkToken, X, Y);
}

public readonly struct CoopSilkSnareMessage
{
    public SilkSnareAction Action { get; }
    public ushort SenderId { get; }
    public uint SnareId { get; }
    public uint LinkToken { get; }
    public float LeftX { get; }
    public float LeftY { get; }
    public float RightX { get; }
    public float RightY { get; }
    public float StartX { get; }
    public float StartY { get; }
    public float LandingY { get; }
    public float Depth { get; }
    public float Timing { get; }
    public bool Plunge { get; }
    public string EnemyPath { get; }

    public CoopSilkSnareMessage(
        SilkSnareAction action,
        ushort senderId,
        uint snareId,
        uint linkToken,
        float leftX,
        float leftY,
        float rightX,
        float rightY,
        float startX,
        float startY,
        float landingY,
        float depth,
        float timing,
        bool plunge,
        string enemyPath)
    {
        Action = action;
        SenderId = senderId;
        SnareId = snareId;
        LinkToken = linkToken;
        LeftX = leftX;
        LeftY = leftY;
        RightX = rightX;
        RightY = rightY;
        StartX = startX;
        StartY = startY;
        LandingY = landingY;
        Depth = depth;
        Timing = timing;
        Plunge = plunge;
        EnemyPath = enemyPath ?? "";
    }

    public CoopSilkSnareMessage WithSender(ushort senderId) =>
        new(Action, senderId, SnareId, LinkToken, LeftX, LeftY, RightX, RightY, StartX, StartY, LandingY, Depth, Timing, Plunge, EnemyPath);
}

public readonly struct CoopGuardPacketMessage
{
    public CoopGuardKind Kind { get; }
    public ushort SenderId { get; }
    public ushort TargetId { get; }
    public uint Serial { get; }
    public uint LinkToken { get; }
    public byte HitSide { get; }

    public CoopGuardPacketMessage(CoopGuardKind kind, ushort senderId, ushort targetId, uint serial, uint linkToken, byte hitSide = 0)
    {
        Kind = kind;
        SenderId = senderId;
        TargetId = targetId;
        Serial = serial;
        LinkToken = linkToken;
        HitSide = hitSide;
    }

    public CoopGuardPacketMessage WithSender(ushort senderId) =>
        new(Kind, senderId, TargetId, Serial, LinkToken, HitSide);
}

public readonly struct CoopPerfectParryReportMessage
{
    public ushort SenderId { get; }
    public uint Serial { get; }
    public float X { get; }
    public float Y { get; }
    public string Scene { get; }
    public string EnemyPath { get; }

    public CoopPerfectParryReportMessage(ushort senderId, uint serial, float x, float y, string scene, string enemyPath)
    {
        SenderId = senderId;
        Serial = serial;
        X = x;
        Y = y;
        Scene = scene ?? "";
        EnemyPath = enemyPath ?? "";
    }

    public CoopPerfectParryReportMessage WithSender(ushort senderId) =>
        new(senderId, Serial, X, Y, Scene, EnemyPath);
}

public readonly struct CoopPerfectParryRewardMessage
{
    public ushort FirstPeer { get; }
    public ushort SecondPeer { get; }
    public uint FirstSerial { get; }
    public uint SecondSerial { get; }
    public float X { get; }
    public float Y { get; }
    public string EnemyPath { get; }

    public CoopPerfectParryRewardMessage(
        ushort firstPeer,
        ushort secondPeer,
        uint firstSerial,
        uint secondSerial,
        float x,
        float y,
        string enemyPath)
    {
        FirstPeer = firstPeer;
        SecondPeer = secondPeer;
        FirstSerial = firstSerial;
        SecondSerial = secondSerial;
        X = x;
        Y = y;
        EnemyPath = enemyPath ?? "";
    }
}

public readonly struct CoopTwinBindMessage
{
    public TwinBindAction Action { get; }
    public ushort SenderId { get; }
    public uint Serial { get; }
    public uint Token { get; }
    public float X { get; }
    public float Y { get; }
    public string Scene { get; }

    public CoopTwinBindMessage(TwinBindAction action, ushort senderId, uint serial, uint token, float x, float y, string scene)
    {
        Action = action;
        SenderId = senderId;
        Serial = serial;
        Token = token;
        X = x;
        Y = y;
        Scene = scene ?? "";
    }

    public CoopTwinBindMessage WithSender(ushort senderId) =>
        new(Action, senderId, Serial, Token, X, Y, Scene);
}

public readonly struct CoopComboInputMessage
{
    public ushort SenderId { get; }
    public string Scene { get; }
    public ComboInputData Input { get; }

    public CoopComboInputMessage(ushort senderId, string scene, ComboInputData input)
    {
        SenderId = senderId;
        Scene = scene ?? "";
        Input = input;
    }

    public CoopComboInputMessage WithSender(ushort senderId) => new(senderId, Scene, Input);
}

public readonly struct CoopStormEchoNoticeMessage
{
    public ushort OwnerId { get; }
    public uint Serial { get; }
    public bool Opening { get; }
    public float X { get; }
    public float Y { get; }

    public CoopStormEchoNoticeMessage(ushort ownerId, uint serial, bool opening, float x, float y)
    {
        OwnerId = ownerId;
        Serial = serial;
        Opening = opening;
        X = x;
        Y = y;
    }
}

public readonly struct CoopStormContactMessage
{
    public uint Token { get; }
    public uint Revision { get; }
    public float X { get; }
    public float Y { get; }

    public CoopStormContactMessage(uint token, uint revision, float x, float y)
    {
        Token = token;
        Revision = revision;
        X = x;
        Y = y;
    }
}

public readonly struct CoopStormGuardReportMessage
{
    public ushort SenderId { get; }
    public uint Token { get; }
    public uint Serial { get; }
    public StormGuardSignal Signal { get; }
    public float X { get; }
    public float Y { get; }
    public string EnemyPath { get; }

    public CoopStormGuardReportMessage(
        ushort senderId, uint token, uint serial, StormGuardSignal signal, float x, float y, string enemyPath)
    {
        SenderId = senderId;
        Token = token;
        Serial = serial;
        Signal = signal;
        X = x;
        Y = y;
        EnemyPath = enemyPath ?? "";
    }

    public CoopStormGuardReportMessage WithSender(ushort senderId) =>
        new(senderId, Token, Serial, Signal, X, Y, EnemyPath);
}

public readonly struct CoopRuneBlastReportMessage
{
    public ushort SenderId { get; }
    public uint Token { get; }
    public uint Serial { get; }
    public RunePointData[] Points { get; }

    public CoopRuneBlastReportMessage(ushort senderId, uint token, uint serial, RunePointData[] points)
    {
        SenderId = senderId;
        Token = token;
        Serial = serial;
        Points = points ?? Array.Empty<RunePointData>();
    }

    public CoopRuneBlastReportMessage WithSender(ushort senderId) =>
        new(senderId, Token, Serial, Points);
}

public readonly struct CoopPaleNailContactMessage
{
    public ushort SenderId { get; }
    public string Scene { get; }
    public NailContactData Contact { get; }

    public CoopPaleNailContactMessage(ushort senderId, string scene, NailContactData contact)
    {
        SenderId = senderId;
        Scene = scene ?? "";
        Contact = contact;
    }

    public CoopPaleNailContactMessage WithSender(ushort senderId) => new(senderId, Scene, Contact);
}

public readonly struct CoopHostSnapshotMessage
{
    public ushort HostProtocolVersion { get; }
    public CoopActionHostRules Rules { get; }
    public ushort[] ReadyPeerIds { get; }
    public uint Revision { get; }

    public CoopHostSnapshotMessage(ushort hostProtocolVersion, CoopActionHostRules rules, ushort[] readyPeerIds, uint revision = 0)
    {
        HostProtocolVersion = hostProtocolVersion;
        Rules = rules;
        ReadyPeerIds = readyPeerIds ?? Array.Empty<ushort>();
        Revision = revision;
    }
}

public static class CoopWireCodec
{
    public const int MaxPeerList = 64;

    public static byte[] EncodeClientHello(ushort clientProtocolVersion)
    {
        using var ms = new MemoryStream(8);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.ClientHello);
        bw.Write(clientProtocolVersion);
        return ms.ToArray();
    }

    public static bool TryDecodeClientHello(byte[]? payload, out ushort clientProtocolVersion)
    {
        clientProtocolVersion = 0;
        if (payload == null || payload.Length < 3 || payload[0] != (byte)CoopWireMessageKind.ClientHello)
            return false;
        clientProtocolVersion = (ushort)(payload[1] | (payload[2] << 8));
        return clientProtocolVersion != 0;
    }

    public static byte[] EncodeHostSnapshot(CoopHostSnapshotMessage message)
    {
        int count = Math.Min(message.ReadyPeerIds.Length, MaxPeerList);
        using var ms = new MemoryStream(10 + count * 2);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.HostStateSnapshot);
        bw.Write(message.HostProtocolVersion);
        bw.Write((ushort)message.Rules.Flags);
        bw.Write((byte)count);
        for (int i = 0; i < count; i++) bw.Write(message.ReadyPeerIds[i]);
        bw.Write(message.Revision);
        return ms.ToArray();
    }

    public static bool TryDecodeHostSnapshot(byte[]? payload, out CoopHostSnapshotMessage message)
    {
        message = default;
        if (payload == null || payload.Length < 6 || payload[0] != (byte)CoopWireMessageKind.HostStateSnapshot)
            return false;
        ushort version = (ushort)(payload[1] | (payload[2] << 8));
        ushort rawFlags = (ushort)(payload[3] | (payload[4] << 8));
        byte count = payload[5];
        int peerEnd = 6 + count * 2;
        if (count > MaxPeerList || payload.Length < peerEnd) return false;
        var peers = count == 0 ? Array.Empty<ushort>() : new ushort[count];
        for (int i = 0; i < count; i++)
        {
            int offset = 6 + i * 2;
            peers[i] = (ushort)(payload[offset] | (payload[offset + 1] << 8));
        }
        uint revision = 0;
        if (payload.Length >= peerEnd + 4)
        {
            revision = (uint)(payload[peerEnd] |
                              (payload[peerEnd + 1] << 8) |
                              (payload[peerEnd + 2] << 16) |
                              (payload[peerEnd + 3] << 24));
        }
        message = new CoopHostSnapshotMessage(version, new CoopActionHostRules((CoopActionRuleFlags)rawFlags), peers, revision);
        return true;
    }

    public static byte[] EncodePeerPulse(CoopPeerPulseMessage m)
    {
        using var ms = new MemoryStream(52);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.PeerActionPulse);
        bw.Write(m.SenderId);
        bw.Write((ushort)m.Flags);
        bw.Write((byte)m.Brace);
        bw.Write(m.BraceToken);
        bw.Write(m.AidToken);
        bw.Write((byte)m.Tether.Mode);
        bw.Write(m.Tether.PartnerId);
        bw.Write(m.Tether.OfferToken);
        bw.Write(m.Tether.PairToken);
        bw.Write((byte)m.Carry.Mode);
        bw.Write(m.Carry.PartnerId);
        bw.Write(m.Carry.OfferToken);
        bw.Write(m.Carry.PairToken);
        bw.Write(m.Carry.SharpDart);
        bw.Write((byte)m.CrossSilk.Mode);
        bw.Write(m.CrossSilk.PartnerId);
        bw.Write(m.CrossSilk.OfferToken);
        bw.Write(m.CrossSilk.EchoToken);
        return ms.ToArray();
    }

    public static bool TryDecodePeerPulse(byte[]? payload, out CoopPeerPulseMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 48 || payload[0] != (byte)CoopWireMessageKind.PeerActionPulse)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        ushort sender = br.ReadUInt16();
        var flags = (CoopPeerStateFlags)br.ReadUInt16();
        byte rawBrace = br.ReadByte();
        if (rawBrace > (byte)BraceStance.Air) return false;
        uint braceToken = br.ReadUInt32();
        uint aidToken = br.ReadUInt32();
        byte rawTether = br.ReadByte();
        if (rawTether > (byte)TetherMode.Pull) return false;
        ushort tetherPartner = br.ReadUInt16();
        uint tetherOffer = br.ReadUInt32();
        uint tetherPair = br.ReadUInt32();
        byte rawCarry = br.ReadByte();
        if (rawCarry > (byte)CarryMode.ThrowRight) return false;
        ushort carryPartner = br.ReadUInt16();
        uint carryOffer = br.ReadUInt32();
        uint carryPair = br.ReadUInt32();
        bool sharpDart = br.ReadBoolean();
        byte rawSilk = br.ReadByte();
        if (rawSilk > (byte)CrossSilkMode.Live) return false;
        ushort silkPartner = br.ReadUInt16();
        uint silkOffer = br.ReadUInt32();
        uint silkEcho = br.ReadUInt32();
        m = new CoopPeerPulseMessage(
            sender,
            flags,
            (BraceStance)rawBrace,
            braceToken,
            aidToken,
            new TetherSignal((TetherMode)rawTether, tetherPartner, tetherOffer, tetherPair),
            new CarrySignal((CarryMode)rawCarry, carryPartner, carryOffer, carryPair, sharpDart),
            new CrossSilkSignal((CrossSilkMode)rawSilk, silkPartner, silkOffer, silkEcho));
        return true;
    }

    public static byte[] EncodeBounceImpact(CoopBounceImpactMessage m)
    {
        using var ms = new MemoryStream(17);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.BounceImpact);
        bw.Write(m.JumperId);
        bw.Write(m.SupportId);
        bw.Write(m.BraceToken);
        bw.Write(m.X);
        bw.Write(m.Y);
        return ms.ToArray();
    }

    public static bool TryDecodeBounceImpact(byte[]? payload, out CoopBounceImpactMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 17 || payload[0] != (byte)CoopWireMessageKind.BounceImpact)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        ushort jumper = br.ReadUInt16();
        ushort support = br.ReadUInt16();
        uint token = br.ReadUInt32();
        float x = br.ReadSingle();
        float y = br.ReadSingle();
        if (!CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y)) return false;
        m = new CoopBounceImpactMessage(jumper, support, token, x, y);
        return true;
    }

    public static byte[] EncodeAidRequest(CoopAidRequestMessage m)
    {
        using var ms = new MemoryStream(64);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.AidRequest);
        bw.Write(m.SenderId);
        bw.Write(m.TargetId);
        bw.Write(m.Sequence);
        bw.Write(m.AidToken);
        bw.Write(m.Scene.Length <= 128 ? m.Scene : m.Scene.Substring(0, 128));
        return ms.ToArray();
    }

    public static bool TryDecodeAidRequest(byte[]? payload, out CoopAidRequestMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 14 || payload[0] != (byte)CoopWireMessageKind.AidRequest)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            ushort sender = br.ReadUInt16();
            ushort target = br.ReadUInt16();
            uint seq = br.ReadUInt32();
            uint token = br.ReadUInt32();
            string scene = br.ReadString();
            if (seq == 0 || token == 0 || scene.Length > 128) return false;
            m = new CoopAidRequestMessage(sender, target, seq, token, scene);
            return true;
        }
        catch { return false; }
    }

    public static byte[] EncodeAidReply(CoopAidReplyMessage m)
    {
        using var ms = new MemoryStream(16);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.AidReply);
        bw.Write(m.ResponderId);
        bw.Write(m.RequesterId);
        bw.Write(m.Sequence);
        bw.Write(m.AidToken);
        bw.Write((byte)m.Result);
        return ms.ToArray();
    }

    public static bool TryDecodeAidReply(byte[]? payload, out CoopAidReplyMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 14 || payload[0] != (byte)CoopWireMessageKind.AidReply)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        ushort responder = br.ReadUInt16();
        ushort requester = br.ReadUInt16();
        uint seq = br.ReadUInt32();
        uint token = br.ReadUInt32();
        byte res = br.ReadByte();
        if (seq == 0 || res > (byte)AidResult.Applied) return false;
        m = new CoopAidReplyMessage(responder, requester, seq, token, (AidResult)res);
        return true;
    }

    public static byte[] EncodeDartDeclined(CoopDartDeclinedMessage m)
    {
        using var ms = new MemoryStream(12);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.DartDeclined);
        bw.Write(m.RiderId);
        bw.Write(m.CarrierId);
        bw.Write(m.PairToken);
        return ms.ToArray();
    }

    public static bool TryDecodeDartDeclined(byte[]? payload, out CoopDartDeclinedMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 9 || payload[0] != (byte)CoopWireMessageKind.DartDeclined)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        ushort rider = br.ReadUInt16();
        ushort carrier = br.ReadUInt16();
        uint token = br.ReadUInt32();
        if (token == 0) return false;
        m = new CoopDartDeclinedMessage(rider, carrier, token);
        return true;
    }

    public static byte[] EncodeCocoonNudge(CoopCocoonNudgeMessage m) =>
        new byte[] { (byte)CoopWireMessageKind.CocoonNudge, (byte)(m.PlayerId & 0xFF), (byte)(m.PlayerId >> 8), (byte)m.Kind };

    public static bool TryDecodeCocoonNudge(byte[]? payload, out CoopCocoonNudgeMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 4 || payload[0] != (byte)CoopWireMessageKind.CocoonNudge)
            return false;
        ushort id = (ushort)(payload[1] | (payload[2] << 8));
        byte kind = payload[3];
        if (kind is not ((byte)CocoonNudgeKind.Hop or (byte)CocoonNudgeKind.Wiggle)) return false;
        m = new CoopCocoonNudgeMessage(id, (CocoonNudgeKind)kind);
        return true;
    }

    public static byte[] EncodeFriendlyClash(CoopFriendlyClashMessage m)
    {
        using var ms = new MemoryStream(14);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.FriendlyClashFx);
        bw.Write(m.SenderId);
        bw.Write(m.X);
        bw.Write(m.Y);
        bw.Write(m.Precise);
        bw.Write(m.Streak);
        return ms.ToArray();
    }

    public static bool TryDecodeFriendlyClash(byte[]? payload, out CoopFriendlyClashMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 13 || payload[0] != (byte)CoopWireMessageKind.FriendlyClashFx)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        ushort sender = br.ReadUInt16();
        float x = br.ReadSingle();
        float y = br.ReadSingle();
        bool precise = br.ReadBoolean();
        byte streak = br.ReadByte();
        if (!CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y)) return false;
        m = new CoopFriendlyClashMessage(sender, x, y, precise, streak);
        return true;
    }

    public static byte[] EncodeCrossSilkHit(CoopCrossSilkHitMessage m)
    {
        using var ms = new MemoryStream(16);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.CrossSilkHitFx);
        bw.Write(m.SenderId);
        bw.Write(m.LinkToken);
        bw.Write(m.X);
        bw.Write(m.Y);
        return ms.ToArray();
    }

    public static bool TryDecodeCrossSilkHit(byte[]? payload, out CoopCrossSilkHitMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 15 || payload[0] != (byte)CoopWireMessageKind.CrossSilkHitFx)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        ushort sender = br.ReadUInt16();
        uint linkToken = br.ReadUInt32();
        float x = br.ReadSingle();
        float y = br.ReadSingle();
        if (linkToken == 0 || !CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y)) return false;
        m = new CoopCrossSilkHitMessage(sender, linkToken, x, y);
        return true;
    }

    public static byte[] EncodeSilkSnare(CoopSilkSnareMessage m)
    {
        using var ms = new MemoryStream(80);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.SilkSnareEvent);
        bw.Write((byte)m.Action);
        bw.Write(m.SenderId);
        bw.Write(m.SnareId);
        bw.Write(m.LinkToken);
        bw.Write(m.LeftX);
        bw.Write(m.LeftY);
        bw.Write(m.RightX);
        bw.Write(m.RightY);
        bw.Write(m.StartX);
        bw.Write(m.StartY);
        bw.Write(m.LandingY);
        bw.Write(m.Depth);
        bw.Write(m.Timing);
        bw.Write(m.Plunge);
        string path = m.EnemyPath.Length <= 512 ? m.EnemyPath : m.EnemyPath.Substring(0, 512);
        bw.Write(path);
        return ms.ToArray();
    }

    public static bool TryDecodeSilkSnare(byte[]? payload, out CoopSilkSnareMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 50 || payload[0] != (byte)CoopWireMessageKind.SilkSnareEvent)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            byte rawAction = br.ReadByte();
            if (rawAction is < (byte)SilkSnareAction.Capture or > (byte)SilkSnareAction.WebCapture) return false;
            ushort sender = br.ReadUInt16();
            uint snareId = br.ReadUInt32();
            uint linkToken = br.ReadUInt32();
            float lx = br.ReadSingle();
            float ly = br.ReadSingle();
            float rx = br.ReadSingle();
            float ry = br.ReadSingle();
            float sx = br.ReadSingle();
            float sy = br.ReadSingle();
            float landingY = br.ReadSingle();
            float depth = br.ReadSingle();
            float timing = br.ReadSingle();
            bool plunge = br.ReadBoolean();
            string path = br.ReadString();
            if (snareId == 0 || path.Length > 512 ||
                !CoopTargetSelector.IsFinite(lx) || !CoopTargetSelector.IsFinite(ly) ||
                !CoopTargetSelector.IsFinite(rx) || !CoopTargetSelector.IsFinite(ry) ||
                !CoopTargetSelector.IsFinite(sx) || !CoopTargetSelector.IsFinite(sy) ||
                !CoopTargetSelector.IsFinite(landingY) || !CoopTargetSelector.IsFinite(depth) ||
                !CoopTargetSelector.IsFinite(timing))
                return false;
            m = new CoopSilkSnareMessage((SilkSnareAction)rawAction, sender, snareId, linkToken,
                lx, ly, rx, ry, sx, sy, landingY, depth, timing, plunge, path);
            return true;
        }
        catch { return false; }
    }

    public static byte[] EncodeGuardPacket(CoopGuardPacketMessage m)
    {
        using var ms = new MemoryStream(16);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.GuardPacket);
        bw.Write((byte)m.Kind);
        bw.Write(m.SenderId);
        bw.Write(m.TargetId);
        bw.Write(m.Serial);
        bw.Write(m.LinkToken);
        bw.Write(m.HitSide);
        return ms.ToArray();
    }

    public static bool TryDecodeGuardPacket(byte[]? payload, out CoopGuardPacketMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 15 || payload[0] != (byte)CoopWireMessageKind.GuardPacket)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        byte kind = br.ReadByte();
        if (kind > (byte)CoopGuardKind.SelfBlocked) return false;
        ushort sender = br.ReadUInt16();
        ushort target = br.ReadUInt16();
        uint serial = br.ReadUInt32();
        uint linkToken = br.ReadUInt32();
        byte hitSide = br.ReadByte();
        if (serial == 0 || hitSide > 4) return false;
        if (kind is ((byte)CoopGuardKind.SelfGuard or (byte)CoopGuardKind.SelfBlocked) && linkToken == 0) return false;
        m = new CoopGuardPacketMessage((CoopGuardKind)kind, sender, target, serial, linkToken, hitSide);
        return true;
    }

    public static byte[] EncodePerfectParryReport(CoopPerfectParryReportMessage m)
    {
        using var ms = new MemoryStream(80);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.PerfectParryReport);
        bw.Write(m.SenderId);
        bw.Write(m.Serial);
        bw.Write(m.X);
        bw.Write(m.Y);
        string scene = m.Scene.Length <= 128 ? m.Scene : m.Scene.Substring(0, 128);
        string path = m.EnemyPath.Length <= 512 ? m.EnemyPath : m.EnemyPath.Substring(0, 512);
        bw.Write(scene);
        bw.Write(path);
        return ms.ToArray();
    }

    public static bool TryDecodePerfectParryReport(byte[]? payload, out CoopPerfectParryReportMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 17 || payload[0] != (byte)CoopWireMessageKind.PerfectParryReport)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            ushort sender = br.ReadUInt16();
            uint serial = br.ReadUInt32();
            float x = br.ReadSingle();
            float y = br.ReadSingle();
            string scene = br.ReadString();
            string path = br.ReadString();
            if (serial == 0 || scene.Length == 0 || scene.Length > 128 || path.Length == 0 || path.Length > 512 ||
                !CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y))
                return false;
            m = new CoopPerfectParryReportMessage(sender, serial, x, y, scene, path);
            return true;
        }
        catch { return false; }
    }

    public static byte[] EncodePerfectParryReward(CoopPerfectParryRewardMessage m)
    {
        using var ms = new MemoryStream(64);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.PerfectParryReward);
        bw.Write(m.FirstPeer);
        bw.Write(m.SecondPeer);
        bw.Write(m.FirstSerial);
        bw.Write(m.SecondSerial);
        bw.Write(m.X);
        bw.Write(m.Y);
        string path = m.EnemyPath.Length <= 512 ? m.EnemyPath : m.EnemyPath.Substring(0, 512);
        bw.Write(path);
        return ms.ToArray();
    }

    public static bool TryDecodePerfectParryReward(byte[]? payload, out CoopPerfectParryRewardMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 22 || payload[0] != (byte)CoopWireMessageKind.PerfectParryReward)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            ushort first = br.ReadUInt16();
            ushort second = br.ReadUInt16();
            uint firstSerial = br.ReadUInt32();
            uint secondSerial = br.ReadUInt32();
            float x = br.ReadSingle();
            float y = br.ReadSingle();
            string path = br.ReadString();
            if (first == second || firstSerial == 0 || secondSerial == 0 || path.Length == 0 || path.Length > 512 ||
                !CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y))
                return false;
            m = new CoopPerfectParryRewardMessage(first, second, firstSerial, secondSerial, x, y, path);
            return true;
        }
        catch { return false; }
    }

    public static byte[] EncodeTwinBind(CoopTwinBindMessage m)
    {
        using var ms = new MemoryStream(48);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.TwinBindEvent);
        bw.Write((byte)m.Action);
        bw.Write(m.SenderId);
        bw.Write(m.Serial);
        bw.Write(m.Token);
        bw.Write(m.X);
        bw.Write(m.Y);
        string scene = m.Scene.Length <= 128 ? m.Scene : m.Scene.Substring(0, 128);
        bw.Write(scene);
        return ms.ToArray();
    }

    public static bool TryDecodeTwinBind(byte[]? payload, out CoopTwinBindMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 21 || payload[0] != (byte)CoopWireMessageKind.TwinBindEvent)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            byte rawAction = br.ReadByte();
            if (rawAction is < (byte)TwinBindAction.Start or > (byte)TwinBindAction.ClaimShield) return false;
            ushort sender = br.ReadUInt16();
            uint serial = br.ReadUInt32();
            uint token = br.ReadUInt32();
            float x = br.ReadSingle();
            float y = br.ReadSingle();
            string scene = br.ReadString();
            if (serial == 0 || scene.Length == 0 || scene.Length > 128 ||
                !CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y)) return false;
            if (rawAction == (byte)TwinBindAction.ClaimShield && token == 0) return false;
            m = new CoopTwinBindMessage((TwinBindAction)rawAction, sender, serial, token, x, y, scene);
            return true;
        }
        catch { return false; }
    }

    public static byte[] EncodeTwinCocoon(TwinCocoonSnapshot s)
    {
        using var ms = new MemoryStream(36);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.TwinCocoonState);
        bw.Write((byte)s.Phase);
        bw.Write(s.Token);
        bw.Write(s.FirstPeer);
        bw.Write(s.SecondPeer);
        bw.Write(s.FirstSerial);
        bw.Write(s.SecondSerial);
        bw.Write(s.Mask);
        bw.Write(s.BrokenSide);
        bw.Write(s.FirstX);
        bw.Write(s.FirstY);
        bw.Write(s.SecondX);
        bw.Write(s.SecondY);
        return ms.ToArray();
    }

    public static bool TryDecodeTwinCocoon(byte[]? payload, out TwinCocoonSnapshot s)
    {
        s = default;
        if (payload == null || payload.Length < 36 || payload[0] != (byte)CoopWireMessageKind.TwinCocoonState)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        byte rawPhase = br.ReadByte();
        if (rawPhase is < (byte)TwinCocoonPhase.Live or > (byte)TwinCocoonPhase.Stop) return false;
        uint token = br.ReadUInt32();
        ushort firstPeer = br.ReadUInt16();
        ushort secondPeer = br.ReadUInt16();
        uint firstSerial = br.ReadUInt32();
        uint secondSerial = br.ReadUInt32();
        byte mask = br.ReadByte();
        byte brokenSide = br.ReadByte();
        float fx = br.ReadSingle();
        float fy = br.ReadSingle();
        float sx = br.ReadSingle();
        float sy = br.ReadSingle();
        if (token == 0 || firstPeer == secondPeer || firstSerial == 0 || secondSerial == 0 || brokenSide > 2 ||
            !CoopTargetSelector.IsFinite(fx) || !CoopTargetSelector.IsFinite(fy) ||
            !CoopTargetSelector.IsFinite(sx) || !CoopTargetSelector.IsFinite(sy))
            return false;
        s = new TwinCocoonSnapshot((TwinCocoonPhase)rawPhase, token, firstPeer, secondPeer,
            firstSerial, secondSerial, mask, brokenSide, fx, fy, sx, sy);
        return true;
    }

    public static byte[] EncodeComboInput(CoopComboInputMessage m)
    {
        using var ms = new MemoryStream(128);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.ComboInput);
        bw.Write(m.SenderId);
        string scene = m.Scene.Length <= 128 ? m.Scene : m.Scene.Substring(0, 128);
        bw.Write(scene);
        bw.Write((byte)m.Input.Action);
        bw.Write(m.Input.Serial);
        bw.Write(m.Input.Position.X);
        bw.Write(m.Input.Position.Y);
        bw.Write(m.Input.FacingRight);
        bw.Write((byte)m.Input.Flavor);
        bw.Write(m.Input.LinkToken);
        bw.Write(m.Input.EchoDelay.HasValue);
        if (m.Input.EchoDelay.HasValue) bw.Write(m.Input.EchoDelay.Value);
        int spearCount = m.Input.SpearSamples?.Length ?? 0;
        bw.Write((byte)Math.Min(spearCount, SpearFlightRules.MaxSamples + 1));
        for (int i = 0; i < spearCount && i <= SpearFlightRules.MaxSamples; i++)
            bw.Write(m.Input.SpearSamples![i]);
        return ms.ToArray();
    }

    public static bool TryDecodeComboInput(byte[]? payload, out CoopComboInputMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 24 || payload[0] != (byte)CoopWireMessageKind.ComboInput)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            ushort sender = br.ReadUInt16();
            string scene = br.ReadString();
            byte rawAction = br.ReadByte();
            if (rawAction > (byte)ComboAction.Cancel || scene.Length == 0 || scene.Length > 128) return false;
            uint serial = br.ReadUInt32();
            float x = br.ReadSingle();
            float y = br.ReadSingle();
            bool right = br.ReadBoolean();
            var flavor = (ComboSkillFlavor)br.ReadByte();
            uint linkToken = br.ReadUInt32();
            bool hasEcho = br.ReadBoolean();
            float? echoDelay = hasEcho ? br.ReadSingle() : null;
            byte spearCount = br.ReadByte();
            if (serial == 0 || !CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y) ||
                spearCount > SpearFlightRules.MaxSamples + 1)
                return false;
            if (echoDelay.HasValue && (!CoopTargetSelector.IsFinite(echoDelay.Value) ||
                echoDelay.Value < 0f || echoDelay.Value > SilkComboEngine.EchoGrace))
                return false;
            int[]? spear = null;
            if (spearCount > 0)
            {
                spear = new int[spearCount];
                for (int i = 0; i < spearCount; i++) spear[i] = br.ReadInt32();
                if (!SpearFlightRules.IsValid(spear)) return false;
            }
            m = new CoopComboInputMessage(sender, scene,
                new ComboInputData((ComboAction)rawAction, serial, 0f, new Vector2(x, y), right, flavor, linkToken, echoDelay, spear));
            return true;
        }
        catch { return false; }
    }

    public static byte[] EncodeComboShow(ComboShowData s)
    {
        using var ms = new MemoryStream(160);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.ComboShow);
        bw.Write(s.Token);
        bw.Write(s.Revision);
        bw.Write((byte)s.Form);
        bw.Write((byte)s.Phase);
        bw.Write(s.Mask);
        bw.Write(s.FirstPeer);
        bw.Write(s.SecondPeer);
        bw.Write(s.FirstCast);
        bw.Write(s.SecondCast);
        bw.Write(s.A.X); bw.Write(s.A.Y);
        bw.Write(s.B.X); bw.Write(s.B.Y);
        bw.Write(s.C.X); bw.Write(s.C.Y);
        bw.Write(s.D.X); bw.Write(s.D.Y);
        bw.Write(s.Radius);
        bw.Write(s.Duration);
        byte flags = (byte)((s.FromEcho ? 1 : 0) | (s.EchoBeat ? 2 : 0));
        bw.Write(flags);

        if (s.Form == ComboForm.Lance)
        {
            var l = s.Lance;
            bw.Write(l.Span);
            bw.Write((byte)((l.Locked ? 1 : 0) | (l.Solid ? 2 : 0) | (l.HasPass ? 4 : 0)));
            bw.Write(l.Age);
            bw.Write(l.Inserted);
            bw.Write(l.Pin);
            bw.Write(l.Pulse);
            bw.Write((byte)l.Steps);
            bw.Write(l.Released);
            if (l.HasPass) { bw.Write(l.Pass.X); bw.Write(l.Pass.Y); }
        }
        else if (s.Form == ComboForm.StormGuard)
        {
            bw.Write(s.GuardBeat);
        }
        else if (s.Form == ComboForm.RuneSurge)
        {
            int count = s.Runes?.Length ?? 0;
            bw.Write((byte)Math.Min(count, RuneSurgeRules.MaxPoints));
            for (int i = 0; i < count && i < RuneSurgeRules.MaxPoints; i++)
            {
                bw.Write(s.Runes![i].Point.X);
                bw.Write(s.Runes![i].Point.Y);
                bw.Write(s.Runes![i].At);
            }
        }
        else if (s.Form == ComboForm.DoubleStitch)
        {
            bw.Write(s.StitchIndex);
            bw.Write(s.StitchTarget);
        }
        return ms.ToArray();
    }

    public static bool TryDecodeComboShow(byte[]? payload, out ComboShowData s)
    {
        s = default;
        if (payload == null || payload.Length < 65 || payload[0] != (byte)CoopWireMessageKind.ComboShow)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            uint token = br.ReadUInt32();
            uint revision = br.ReadUInt32();
            byte rawForm = br.ReadByte();
            byte rawPhase = br.ReadByte();
            byte mask = br.ReadByte();
            ushort first = br.ReadUInt16();
            ushort second = br.ReadUInt16();
            uint firstCast = br.ReadUInt32();
            uint secondCast = br.ReadUInt32();
            float ax = br.ReadSingle(), ay = br.ReadSingle();
            float bx = br.ReadSingle(), by = br.ReadSingle();
            float cx = br.ReadSingle(), cy = br.ReadSingle();
            float dx = br.ReadSingle(), dy = br.ReadSingle();
            float radius = br.ReadSingle();
            float duration = br.ReadSingle();
            byte flags = br.ReadByte();

            if (token == 0 || revision == 0 || rawForm > (byte)ComboForm.DoubleStitch ||
                rawPhase > (byte)ComboPhase.Stop || first == second || firstCast == 0 || secondCast == 0 ||
                !CoopTargetSelector.IsFinite(ax) || !CoopTargetSelector.IsFinite(ay) ||
                !CoopTargetSelector.IsFinite(bx) || !CoopTargetSelector.IsFinite(by) ||
                !CoopTargetSelector.IsFinite(cx) || !CoopTargetSelector.IsFinite(cy) ||
                !CoopTargetSelector.IsFinite(dx) || !CoopTargetSelector.IsFinite(dy) ||
                !CoopTargetSelector.IsFinite(radius) || radius <= 0f || radius > 16f ||
                !CoopTargetSelector.IsFinite(duration) || duration <= 0f || duration > 8f)
                return false;

            var form = (ComboForm)rawForm;
            var phase = (ComboPhase)rawPhase;
            bool fromEcho = (flags & 1) != 0;
            bool echoBeat = (flags & 2) != 0;

            LanceStateData lance = default;
            byte guardBeat = 0;
            RunePointData[]? runes = null;
            byte stitchIdx = 0;
            int stitchTarget = 0;

            if (form == ComboForm.Lance)
            {
                float span = br.ReadSingle();
                byte lf = br.ReadByte();
                float age = br.ReadSingle();
                float ins = br.ReadSingle();
                float pin = br.ReadSingle();
                float pulse = br.ReadSingle();
                byte steps = br.ReadByte();
                float rel = br.ReadSingle();
                bool hasPass = (lf & 4) != 0;
                Vector2 pass = hasPass ? new Vector2(br.ReadSingle(), br.ReadSingle()) : default;
                if (!CoopTargetSelector.IsFinite(span) || !CoopTargetSelector.IsFinite(age) || steps > 4 ||
                    !CoopTargetSelector.IsFinite(pass.X) || !CoopTargetSelector.IsFinite(pass.Y))
                    return false;
                lance = new LanceStateData(span, (lf & 1) != 0, (lf & 2) != 0, age, ins, pin, pulse, steps, rel, hasPass, pass);
            }
            else if (form == ComboForm.StormGuard)
            {
                guardBeat = br.ReadByte();
                if (guardBeat > StormGuardRules.Final) return false;
            }
            else if (form == ComboForm.RuneSurge)
            {
                byte count = br.ReadByte();
                if (count > RuneSurgeRules.MaxPoints) return false;
                if (count > 0)
                {
                    runes = new RunePointData[count];
                    for (int i = 0; i < count; i++)
                    {
                        float rx = br.ReadSingle(), ry = br.ReadSingle(), at = br.ReadSingle();
                        if (!CoopTargetSelector.IsFinite(rx) || !CoopTargetSelector.IsFinite(ry) ||
                            !CoopTargetSelector.IsFinite(at) || at < 0f || at > RuneSurgeRules.Wait)
                            return false;
                        runes[i] = new RunePointData(new Vector2(rx, ry), at);
                    }
                }
            }
            else if (form == ComboForm.DoubleStitch)
            {
                stitchIdx = br.ReadByte();
                stitchTarget = br.ReadInt32();
                if (stitchIdx is < 1 or > 3) return false;
            }

            s = new ComboShowData(token, revision, form, phase, mask, first, second, firstCast, secondCast,
                new Vector2(ax, ay), new Vector2(bx, by), new Vector2(cx, cy), new Vector2(dx, dy),
                radius, duration, fromEcho, echoBeat, lance, guardBeat, runes, stitchIdx, stitchTarget);
            return true;
        }
        catch { return false; }
    }

    public static byte[] EncodeStormEchoNotice(CoopStormEchoNoticeMessage m)
    {
        using var ms = new MemoryStream(16);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.StormEchoNotice);
        bw.Write(m.OwnerId);
        bw.Write(m.Serial);
        bw.Write(m.Opening);
        bw.Write(m.X);
        bw.Write(m.Y);
        return ms.ToArray();
    }

    public static bool TryDecodeStormEchoNotice(byte[]? payload, out CoopStormEchoNoticeMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 16 || payload[0] != (byte)CoopWireMessageKind.StormEchoNotice)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        ushort owner = br.ReadUInt16();
        uint serial = br.ReadUInt32();
        bool opening = br.ReadBoolean();
        float x = br.ReadSingle();
        float y = br.ReadSingle();
        if (serial == 0 || !CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y)) return false;
        m = new CoopStormEchoNoticeMessage(owner, serial, opening, x, y);
        return true;
    }

    public static byte[] EncodeStormContact(CoopStormContactMessage m)
    {
        using var ms = new MemoryStream(17);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.StormContactFx);
        bw.Write(m.Token);
        bw.Write(m.Revision);
        bw.Write(m.X);
        bw.Write(m.Y);
        return ms.ToArray();
    }

    public static bool TryDecodeStormContact(byte[]? payload, out CoopStormContactMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 17 || payload[0] != (byte)CoopWireMessageKind.StormContactFx)
            return false;
        using var ms = new MemoryStream(payload);
        using var br = new BinaryReader(ms);
        br.ReadByte();
        uint token = br.ReadUInt32();
        uint rev = br.ReadUInt32();
        float x = br.ReadSingle();
        float y = br.ReadSingle();
        if (token == 0 || rev == 0 || !CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y)) return false;
        m = new CoopStormContactMessage(token, rev, x, y);
        return true;
    }

    public static byte[] EncodeStormGuardReport(CoopStormGuardReportMessage m)
    {
        using var ms = new MemoryStream(64);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.StormGuardReport);
        bw.Write(m.SenderId);
        bw.Write(m.Token);
        bw.Write(m.Serial);
        bw.Write((byte)m.Signal);
        bw.Write(m.X);
        bw.Write(m.Y);
        string path = m.EnemyPath.Length <= 512 ? m.EnemyPath : m.EnemyPath.Substring(0, 512);
        bw.Write(path);
        return ms.ToArray();
    }

    public static bool TryDecodeStormGuardReport(byte[]? payload, out CoopStormGuardReportMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 21 || payload[0] != (byte)CoopWireMessageKind.StormGuardReport)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            ushort sender = br.ReadUInt16();
            uint token = br.ReadUInt32();
            uint serial = br.ReadUInt32();
            byte sig = br.ReadByte();
            float x = br.ReadSingle();
            float y = br.ReadSingle();
            string path = br.ReadString();
            if (token == 0 || serial == 0 || sig > (byte)StormGuardSignal.Denied || path.Length > 512 ||
                !CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y))
                return false;
            m = new CoopStormGuardReportMessage(sender, token, serial, (StormGuardSignal)sig, x, y, path);
            return true;
        }
        catch { return false; }
    }

    public static byte[] EncodeRuneBlastReport(CoopRuneBlastReportMessage m)
    {
        int count = Math.Min(m.Points.Length, RuneSurgeRules.MaxPoints);
        using var ms = new MemoryStream(16 + count * 12);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.RuneBlastReport);
        bw.Write(m.SenderId);
        bw.Write(m.Token);
        bw.Write(m.Serial);
        bw.Write((byte)count);
        for (int i = 0; i < count; i++)
        {
            bw.Write(m.Points[i].Point.X);
            bw.Write(m.Points[i].Point.Y);
            bw.Write(m.Points[i].At);
        }
        return ms.ToArray();
    }

    public static bool TryDecodeRuneBlastReport(byte[]? payload, out CoopRuneBlastReportMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 12 || payload[0] != (byte)CoopWireMessageKind.RuneBlastReport)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            ushort sender = br.ReadUInt16();
            uint token = br.ReadUInt32();
            uint serial = br.ReadUInt32();
            byte count = br.ReadByte();
            if (token == 0 || serial == 0 || count == 0 || count > RuneSurgeRules.MaxPoints) return false;
            var pts = new RunePointData[count];
            for (int i = 0; i < count; i++)
            {
                float x = br.ReadSingle(), y = br.ReadSingle(), at = br.ReadSingle();
                if (!CoopTargetSelector.IsFinite(x) || !CoopTargetSelector.IsFinite(y) ||
                    !CoopTargetSelector.IsFinite(at) || at < 0f || at > RuneSurgeRules.Wait)
                    return false;
                pts[i] = new RunePointData(new Vector2(x, y), at);
            }
            m = new CoopRuneBlastReportMessage(sender, token, serial, pts);
            return true;
        }
        catch { return false; }
    }

    public static byte[] EncodePaleNailContact(CoopPaleNailContactMessage m)
    {
        using var ms = new MemoryStream(80);
        using var bw = new BinaryWriter(ms);
        bw.Write((byte)CoopWireMessageKind.PaleNailContact);
        bw.Write(m.SenderId);
        string scene = m.Scene.Length <= 128 ? m.Scene : m.Scene.Substring(0, 128);
        bw.Write(scene);
        bw.Write(m.Contact.Serial);
        bw.Write(m.Contact.Index);
        bw.Write(m.Contact.Point.X);
        bw.Write(m.Contact.Point.Y);
        bw.Write(m.Contact.Direction.X);
        bw.Write(m.Contact.Direction.Y);
        string path = m.Contact.EnemyPath.Length <= 512 ? m.Contact.EnemyPath : m.Contact.EnemyPath.Substring(0, 512);
        bw.Write(path);
        return ms.ToArray();
    }

    public static bool TryDecodePaleNailContact(byte[]? payload, out CoopPaleNailContactMessage m)
    {
        m = default;
        if (payload == null || payload.Length < 28 || payload[0] != (byte)CoopWireMessageKind.PaleNailContact)
            return false;
        try
        {
            using var ms = new MemoryStream(payload);
            using var br = new BinaryReader(ms);
            br.ReadByte();
            ushort sender = br.ReadUInt16();
            string scene = br.ReadString();
            uint serial = br.ReadUInt32();
            byte index = br.ReadByte();
            float px = br.ReadSingle(), py = br.ReadSingle();
            float dx = br.ReadSingle(), dy = br.ReadSingle();
            string path = br.ReadString();
            float lenSq = dx * dx + dy * dy;
            if (serial == 0 || index is < 1 or > 3 || scene.Length == 0 || scene.Length > 128 ||
                path.Length == 0 || path.Length > 512 ||
                !CoopTargetSelector.IsFinite(px) || !CoopTargetSelector.IsFinite(py) ||
                !CoopTargetSelector.IsFinite(lenSq) || lenSq < 0.9f || lenSq > 1.1f)
                return false;
            m = new CoopPaleNailContactMessage(sender, scene,
                new NailContactData(serial, index, new Vector2(px, py), new Vector2(dx, dy), path));
            return true;
        }
        catch { return false; }
    }
}

/// <summary>
/// Tracks host-side capability negotiation: only peers who announced a matching protocol version
/// become eligible co-op interaction partners. Vanilla SilkConnect guests without this expansion
/// remain completely unaffected in the room.
/// </summary>
public sealed class CoopHostCapabilityLedger
{
    private readonly ushort protocolVersion;
    private readonly HashSet<ushort> readyPeers = new();
    private readonly Dictionary<ushort, ushort> mismatchedPeers = new();
    private uint snapshotRevision;

    public CoopActionHostRules ActiveRules { get; private set; } = CoopActionHostRules.Default;
    public int ReadyPeerCount => readyPeers.Count;
    public uint SnapshotRevision => snapshotRevision;

    public CoopHostCapabilityLedger(ushort protocolVersion = CoopActionsMetadata.ProtocolVersion)
    {
        this.protocolVersion = protocolVersion;
    }

    public void StartSession(CoopActionHostRules hostRules)
    {
        readyPeers.Clear();
        mismatchedPeers.Clear();
        ActiveRules = hostRules;
        snapshotRevision = 1;
    }

    public void StopSession()
    {
        readyPeers.Clear();
        mismatchedPeers.Clear();
        ActiveRules = CoopActionHostRules.Default;
        snapshotRevision = 0;
    }

    public bool UpdateRules(CoopActionHostRules hostRules)
    {
        if (ActiveRules == hostRules) return false;
        ActiveRules = hostRules;
        snapshotRevision++;
        return true;
    }

    public bool RecordClientHello(ushort playerId, ushort clientProtocolVersion, out bool protocolMatched)
    {
        protocolMatched = clientProtocolVersion == protocolVersion;
        if (playerId == ushort.MaxValue) return false;
        if (protocolMatched)
        {
            mismatchedPeers.Remove(playerId);
            if (readyPeers.Add(playerId))
            {
                snapshotRevision++;
                return true;
            }
            return false;
        }
        bool removed = readyPeers.Remove(playerId);
        mismatchedPeers[playerId] = clientProtocolVersion;
        if (removed) snapshotRevision++;
        return removed;
    }

    public bool RemovePeer(ushort playerId)
    {
        mismatchedPeers.Remove(playerId);
        if (readyPeers.Remove(playerId))
        {
            snapshotRevision++;
            return true;
        }
        return false;
    }

    public bool IsPeerReady(ushort playerId) => readyPeers.Contains(playerId);

    public ushort[] SnapshotReadyPeers()
    {
        if (readyPeers.Count == 0) return Array.Empty<ushort>();
        var list = new ushort[readyPeers.Count];
        readyPeers.CopyTo(list);
        Array.Sort(list);
        return list;
    }

    public CoopHostSnapshotMessage BuildSnapshot() =>
        new(protocolVersion, ActiveRules, SnapshotReadyPeers(), snapshotRevision);
}

/// <summary>
/// Tracks client-side capability negotiation and graceful unilateral-install hibernation.
/// If the host never responds within HandshakeTimeoutSeconds, the client hibernates silently.
/// </summary>
public sealed class CoopClientCapabilityState
{
    public const double HandshakeTimeoutSeconds = 4.0;
    public const double HelloRetryIntervalSeconds = 1.0;

    private readonly ushort localProtocolVersion;
    private readonly HashSet<ushort> readyPeers = new();
    private double connectedAt = -1.0;
    private double nextHelloAt = -1.0;
    private ushort hostProtocolVersion;
    private bool localAcknowledged;
    private uint lastAppliedRevision;

    public CoopSessionCapabilityState State { get; private set; } = CoopSessionCapabilityState.Offline;
    public CoopActionHostRules EffectiveRules { get; private set; } = CoopActionHostRules.Disabled;
    public ushort HostProtocolVersion => hostProtocolVersion;
    public int ReadyPeerCount => readyPeers.Count;
    public bool IsLocalAcknowledged => localAcknowledged;
    public uint LastAppliedRevision => lastAppliedRevision;

    public CoopClientCapabilityState(ushort localProtocolVersion = CoopActionsMetadata.ProtocolVersion)
    {
        this.localProtocolVersion = localProtocolVersion;
    }

    public void OnConnected(double now)
    {
        readyPeers.Clear();
        hostProtocolVersion = 0;
        localAcknowledged = false;
        lastAppliedRevision = 0;
        EffectiveRules = CoopActionHostRules.Disabled;
        State = CoopSessionCapabilityState.AwaitingHostHandshake;
        connectedAt = now;
        nextHelloAt = now;
    }

    public void OnDisconnected()
    {
        readyPeers.Clear();
        hostProtocolVersion = 0;
        localAcknowledged = false;
        lastAppliedRevision = 0;
        EffectiveRules = CoopActionHostRules.Disabled;
        State = CoopSessionCapabilityState.Offline;
        connectedAt = -1.0;
        nextHelloAt = -1.0;
    }

    public bool ReevaluateLocalAcknowledgement(ushort localPlayerId)
    {
        if (State != CoopSessionCapabilityState.Active || localPlayerId == ushort.MaxValue) return false;
        bool ackNow = readyPeers.Contains(localPlayerId);
        if (ackNow == localAcknowledged) return false;
        localAcknowledged = ackNow;
        return true;
    }

    public bool TickShouldSendHello(double now)
    {
        if (State == CoopSessionCapabilityState.AwaitingHostHandshake)
        {
            if (connectedAt >= 0.0 && now - connectedAt >= HandshakeTimeoutSeconds)
            {
                State = CoopSessionCapabilityState.HostMissingOrHibernating;
                EffectiveRules = CoopActionHostRules.Disabled;
                readyPeers.Clear();
                return false;
            }
            if (now >= nextHelloAt)
            {
                nextHelloAt = now + HelloRetryIntervalSeconds;
                return true;
            }
            return false;
        }

        // If the host pushed an eager HostStateSnapshot on PlayerConnectEvent before our first
        // ClientHello arrived, keep sending ClientHello until the host acknowledges our playerId.
        if (State == CoopSessionCapabilityState.Active && !localAcknowledged && now >= nextHelloAt)
        {
            nextHelloAt = now + HelloRetryIntervalSeconds;
            return true;
        }
        return false;
    }

    public bool OnHostSnapshot(CoopHostSnapshotMessage snapshot, ushort? localPlayerId = null)
    {
        if (State == CoopSessionCapabilityState.Offline) return false;
        // Drop stale out-of-order snapshots (e.g. eager connect snapshot arriving after post-Hello broadcast).
        if (snapshot.Revision != 0 && snapshot.Revision < lastAppliedRevision) return false;
        if (snapshot.Revision != 0) lastAppliedRevision = snapshot.Revision;

        hostProtocolVersion = snapshot.HostProtocolVersion;
        readyPeers.Clear();
        if (snapshot.HostProtocolVersion != localProtocolVersion)
        {
            localAcknowledged = false;
            State = CoopSessionCapabilityState.ProtocolMismatch;
            EffectiveRules = CoopActionHostRules.Disabled;
            return true;
        }
        State = CoopSessionCapabilityState.Active;
        EffectiveRules = snapshot.Rules;
        for (int i = 0; i < snapshot.ReadyPeerIds.Length; i++)
            if (snapshot.ReadyPeerIds[i] != ushort.MaxValue) readyPeers.Add(snapshot.ReadyPeerIds[i]);
        localAcknowledged = localPlayerId.HasValue && readyPeers.Contains(localPlayerId.Value);
        return true;
    }

    public bool IsInteractionActiveWith(ushort localPlayerId, ushort peerPlayerId) =>
        State == CoopSessionCapabilityState.Active &&
        EffectiveRules.MasterEnabled &&
        peerPlayerId != ushort.MaxValue &&
        peerPlayerId != localPlayerId &&
        readyPeers.Contains(peerPlayerId);

    public string FormatStatusBanner(bool isHost) => State switch
    {
        CoopSessionCapabilityState.Offline => "离线状态 · 可自由调整房主规则（开房后自动同步并锁定）",
        CoopSessionCapabilityState.AwaitingHostHandshake => "正在与房主协商合作玩法拓展包…",
        CoopSessionCapabilityState.HostMissingOrHibernating => "当前房主未安装合作玩法拓展包 · 本局已自动休眠（不影响正常联机）",
        CoopSessionCapabilityState.ProtocolMismatch =>
            $"拓展包协议不一致（本机 v{localProtocolVersion} / 房主 v{hostProtocolVersion}）· 本局已自动休眠",
        CoopSessionCapabilityState.Active => EffectiveRules.MasterEnabled
            ? (isHost
                ? $"房主已启用合作玩法拓展包 · 已就绪成员：{readyPeers.Count} 人"
                : $"已同步房主合作玩法规则 · 已就绪成员：{readyPeers.Count} 人")
            : "当前房主已关闭合作玩法总开关",
        _ => ""
    };
}

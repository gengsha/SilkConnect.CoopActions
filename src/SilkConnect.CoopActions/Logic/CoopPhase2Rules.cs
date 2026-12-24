// Pure C# Phase 2 co-op defense & silk collaboration rules (zero Unity/SSMP dependencies for standalone unit testing):
// - Cross Silk link handshake, cut detection, and touch cooldown
// - Wing-Bind Slam (SilkSnare) sweep limits, fall/plunge timeline, damage & shockwave tiers
// - Co-op Guard (base & cross-silk linked) + upstream Unreleased invuln-move EnemyHitCheck
// - Dual Perfect Parry 0.30s matching window
// - Twin Cocoon overlapping self-Bind pairing, host-authoritative single-use shield claim, and blue-health overflow
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CrossSilk.cs, SilkSnareRules.cs, SharedGuard.cs, PerfectParry.cs, TwinCocoon.cs, SilkCombo.cs
// Copyright (c) JadeWithinInk & SSMP contributors. Adapted for SilkConnect's authoritative expansion architecture.

using System;
using System.Collections.Generic;

namespace SilkConnect.CoopActions;

public enum CrossSilkMode : byte
{
    Idle = 0,
    Offer = 1,
    Live = 2
}

public readonly struct CrossSilkSignal : IEquatable<CrossSilkSignal>
{
    public CrossSilkMode Mode { get; }
    public ushort PartnerId { get; }
    public uint OfferToken { get; }
    public uint EchoToken { get; }

    public static CrossSilkSignal Idle => default;

    public CrossSilkSignal(CrossSilkMode mode, ushort partnerId, uint offerToken, uint echoToken)
    {
        if (mode == CrossSilkMode.Idle || offerToken == 0 || partnerId == ushort.MaxValue)
        {
            Mode = CrossSilkMode.Idle;
            PartnerId = ushort.MaxValue;
            OfferToken = 0;
            EchoToken = 0;
            return;
        }

        if (mode == CrossSilkMode.Live && (echoToken == 0 || echoToken == offerToken))
        {
            Mode = CrossSilkMode.Idle;
            PartnerId = ushort.MaxValue;
            OfferToken = 0;
            EchoToken = 0;
            return;
        }

        Mode = mode;
        PartnerId = partnerId;
        OfferToken = offerToken;
        EchoToken = mode == CrossSilkMode.Live ? echoToken : 0u;
    }

    public bool IsIdle => Mode == CrossSilkMode.Idle;
    public bool IsOffer => Mode == CrossSilkMode.Offer && OfferToken != 0 && EchoToken == 0;
    public bool IsLive => Mode == CrossSilkMode.Live && OfferToken != 0 && EchoToken != 0 && OfferToken != EchoToken;
    public bool IsLeader => IsLive && OfferToken < EchoToken;
    public uint CanonicalLinkToken => IsLive ? (OfferToken < EchoToken ? OfferToken : EchoToken) : 0u;

    public bool MatchesRemoteLive(ushort localId, ushort peerId, CrossSilkSignal remote) =>
        IsLive && remote.IsLive &&
        PartnerId == peerId && remote.PartnerId == localId &&
        OfferToken == remote.EchoToken && EchoToken == remote.OfferToken;

    public bool Equals(CrossSilkSignal other) =>
        Mode == other.Mode &&
        PartnerId == other.PartnerId &&
        OfferToken == other.OfferToken &&
        EchoToken == other.EchoToken;

    public override bool Equals(object? obj) => obj is CrossSilkSignal other && Equals(other);
    public override int GetHashCode() => HashCode.Combine((byte)Mode, PartnerId, OfferToken, EchoToken);
    public static bool operator ==(CrossSilkSignal a, CrossSilkSignal b) => a.Equals(b);
    public static bool operator !=(CrossSilkSignal a, CrossSilkSignal b) => !a.Equals(b);
}

public struct CrossSilkTargetSelector
{
    public ushort? PeerId { get; private set; }
    private float bestDistSq;

    public void Consider(ushort peerId, float distanceSquared)
    {
        if (peerId == ushort.MaxValue || !CoopTargetSelector.IsFinite(distanceSquared) || distanceSquared < 0f)
            return;
        if (PeerId is { } cur && (distanceSquared > bestDistSq || (distanceSquared == bestDistSq && peerId >= cur)))
            return;
        PeerId = peerId;
        bestDistSq = distanceSquared;
    }
}

public sealed class CrossSilkSessionState
{
    public const float LeaseSeconds = 0.75f;
    public const float PulseInterval = 0.15f;

    private bool cancelReady;

    public ushort? PeerId { get; private set; }
    public CrossSilkSignal Signal { get; private set; }
    public bool Joined { get; private set; }
    public bool Suspended { get; private set; }
    public bool Answering { get; private set; }

    public uint GuardLinkToken(ushort peerId) =>
        Joined && !Suspended && PeerId == peerId ? Signal.CanonicalLinkToken : 0u;

    public void Offer(ushort peerId, uint offerToken, bool answering = false)
    {
        if (PeerId.HasValue || peerId == ushort.MaxValue || offerToken == 0) return;
        PeerId = peerId;
        Signal = new CrossSilkSignal(CrossSilkMode.Offer, peerId, offerToken, 0);
        Joined = false;
        Suspended = false;
        Answering = answering;
        cancelReady = false;
    }

    public bool CutPressed(bool acceptsInput, bool held, bool pressed)
    {
        if (!acceptsInput || !held)
        {
            cancelReady = acceptsInput;
            return false;
        }
        return cancelReady && pressed;
    }

    public bool Advance(ushort localPlayerId, ushort peerId, CrossSilkSignal remote, float sampleAge, Func<uint> nextToken)
    {
        if (!CoopTargetSelector.IsFinite(sampleAge) || sampleAge < 0f || peerId == ushort.MaxValue)
            return false;

        if (!PeerId.HasValue)
        {
            if (!remote.IsOffer || remote.PartnerId != localPlayerId || sampleAge >= LeaseSeconds)
                return false;
            uint token = nextToken();
            if (token == 0 || token == remote.OfferToken) token = remote.OfferToken == uint.MaxValue ? 1u : remote.OfferToken + 1u;
            Offer(peerId, token, answering: true);
        }

        if (PeerId != peerId) return false;
        if (remote.IsIdle) return Signal.IsOffer && sampleAge < LeaseSeconds;
        if (remote.PartnerId != localPlayerId) return false;
        if (remote.OfferToken == Signal.OfferToken) return false;
        if (Signal.IsLive && remote.OfferToken != Signal.EchoToken) return false;
        if (remote.IsLive && remote.EchoToken != Signal.OfferToken) return false;
        if (Joined && !remote.IsLive) return false;

        Suspended = sampleAge >= LeaseSeconds;
        if (Suspended) return true;

        Signal = new CrossSilkSignal(CrossSilkMode.Live, peerId, Signal.OfferToken, remote.OfferToken);
        Joined = remote.IsLive;
        return true;
    }

    public void Clear()
    {
        PeerId = null;
        Signal = CrossSilkSignal.Idle;
        Joined = false;
        Suspended = false;
        Answering = false;
        cancelReady = false;
    }
}

public sealed class SilkContactCooldown
{
    public const float CooldownSeconds = 0.65f;

    private HashSet<int> inside = new();
    private HashSet<int> touching = new();
    private readonly Dictionary<int, float> nextAllowed = new();

    public bool Enter(int enemyId, float now, bool suppress = false)
    {
        if (!touching.Add(enemyId) || suppress || inside.Contains(enemyId))
            return false;
        if (nextAllowed.TryGetValue(enemyId, out float until) && now < until)
            return false;
        nextAllowed[enemyId] = now + CooldownSeconds;
        return true;
    }

    public void EndFrame()
    {
        var swap = inside;
        inside = touching;
        touching = swap;
        touching.Clear();
    }

    public void Clear()
    {
        inside.Clear();
        touching.Clear();
        nextAllowed.Clear();
    }
}

public readonly struct SilkLinkPhase
{
    public float Elapsed { get; }
    public float Age { get; }
    public bool Chime { get; }

    public SilkLinkPhase(float elapsed, float age, bool chime)
    {
        Elapsed = elapsed;
        Age = age;
        Chime = chime;
    }

    private static float Ease(float x)
    {
        float t = Math.Clamp(x, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    public bool Linked => Age >= 0f;
    public float Growth => Ease(MathF.Max(Elapsed * 6f, Age / 9f));
    public float Catch => Ease((Age + 1f) / 6f);
    public float Join => Ease(Age / 9f);
    public float Tension => Ease((Age - 7f) / 11f);
    public float Warmth => Ease((Age - 3f) / 7f) * (1f - Ease((Age - 21f) / 18f));
    public float Knot => Ease((Age - 6f) / 6f) * (1f - Ease((Age - 22f) / 15f));
    public float Flash => Age < 6f ? 0f : MathF.Exp(-MathF.Abs(Age - 10f) * 0.21f);
    public float Return => Math.Clamp((Age - 9f) / 19f, 0f, 1f);
    public float Beam => 0.21f + 0.79f * Ease((Age - 3f) / 6f);
    public float Recoil => Age < 8f ? 0f : MathF.Sin((Age - 8f) * 0.55f) * MathF.Exp(-(Age - 8f) * 0.13f);
}

public struct SilkLinkTiming
{
    private bool hasKey;
    private ushort keyPeer;
    private uint keyLink;
    private float start;
    private float? joined;
    private bool sounded;

    public SilkLinkPhase Sample(ushort peer, uint linkToken, bool isJoined, float now)
    {
        if (!hasKey || keyPeer != peer || keyLink != linkToken || (!isJoined && joined.HasValue))
        {
            hasKey = true;
            keyPeer = peer;
            keyLink = linkToken;
            start = now;
            joined = null;
            sounded = false;
        }
        if (isJoined && !joined.HasValue) joined = now;
        float age = joined is { } at ? (now - at) * 60f : -1f;
        bool chime = !sounded && age >= 8f && age < 18f;
        if (age >= 8f) sounded = true;
        return new SilkLinkPhase(now - start, age, chime);
    }

    public void Reset()
    {
        hasKey = false;
        keyPeer = ushort.MaxValue;
        keyLink = 0;
        start = 0f;
        joined = null;
        sounded = false;
    }
}

public enum SilkSnareAction : byte
{
    Capture = 1,
    Plunge = 2,
    Impact = 3,
    Cut = 4,
    PlungeRequest = 5,
    WebCapture = 6
}

public static class SilkSnareRules
{
    public const int Limit = 3;
    public const int WebLimit = 5;
    public const float SweepWindow = 0.2f;
    public const float Windup = 0.4f;
    public const float Hold = 1.2f;
    public const float PlungeHold = 2.0f;
    public const float Immunity = 3.0f;
    public const float MaxDepth = 10.0f;
    public const float MinDepth = 0.3f;

    public static bool CanBind(int beforeHp, int afterHp, bool live, bool struck) =>
        struck && live && afterHp > 0 && afterHp < beforeHp;

    public static int Damage(float depth, bool plunge) =>
        (depth < 3f ? 5 : depth < 6f ? 10 : 20) * (plunge ? 2 : 1);

    public static int ShockwaveDamage(float depth, bool plunge) =>
        Damage(depth, plunge) / 2;

    public static float ShockwaveRadius(float depth, bool plunge) =>
        plunge ? 4f : depth >= 6f ? 3f : depth >= 3f ? 2f : 0f;

    public static bool NearSegment(float ax, float ay, float bx, float by, float px, float py, float radius)
    {
        if (!CoopTargetSelector.IsFinite(ax) || !CoopTargetSelector.IsFinite(ay) ||
            !CoopTargetSelector.IsFinite(bx) || !CoopTargetSelector.IsFinite(by) ||
            !CoopTargetSelector.IsFinite(px) || !CoopTargetSelector.IsFinite(py) ||
            !CoopTargetSelector.IsFinite(radius) || radius < 0f)
            return false;

        float dx = bx - ax;
        float dy = by - ay;
        float lenSq = dx * dx + dy * dy;
        if (lenSq <= 0f || !CoopTargetSelector.IsFinite(lenSq)) return false;
        float t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0f, 1f);
        float rx = px - (ax + dx * t);
        float ry = py - (ay + dy * t);
        return rx * rx + ry * ry <= radius * radius;
    }
}

public sealed class SilkFallTimeline
{
    public float Depth { get; }
    public float Touchdown { get; private set; }
    public float? PlungedAt { get; private set; }
    public bool Plunging => PlungedAt.HasValue;
    public bool Landed { get; private set; }
    public float Hold => Plunging ? SilkSnareRules.PlungeHold : SilkSnareRules.Hold;
    public float ImmuneUntil => Touchdown + Hold + SilkSnareRules.Immunity;

    public SilkFallTimeline(float depth)
    {
        Depth = Math.Clamp(depth, 0.05f, SilkSnareRules.MaxDepth);
        Touchdown = SilkSnareRules.Windup + MathF.Sqrt(Depth / 18f);
    }

    public bool CanStrike(float age, bool remote) =>
        !Plunging && !Landed && age >= 0f &&
        age < Touchdown && age <= SilkSnareRules.Windup + (remote ? 0.1f : 0f);

    public bool Plunge(float age)
    {
        if (Plunging || Landed || age < 0f || age > SilkSnareRules.Windup) return false;
        PlungedAt = age;
        Touchdown = age + 0.04f + Depth / 40f;
        return true;
    }

    public bool Land(float age)
    {
        if (Landed || age < Touchdown) return false;
        Landed = true;
        return true;
    }

    public float Drop(float age)
    {
        float since = age - Touchdown;
        if (since >= 0f)
            return Depth - (since < 0.2f ? 0.12f * MathF.Sin(since * MathF.PI * 5f) : 0f);
        if (PlungedAt is { } at)
        {
            float denom = MathF.Max(0.001f, Touchdown - at);
            float fraction = Math.Clamp((age - at) / denom, 0f, 1f);
            return Depth * fraction * (0.75f + 0.25f * fraction);
        }
        float falling = MathF.Max(0f, age - SilkSnareRules.Windup);
        return MathF.Min(Depth, 18f * falling * falling);
    }
}

public sealed class SilkSnareSweepLedger
{
    private sealed class Sweep
    {
        public readonly uint LinkToken;
        public readonly float EndTime;
        public readonly int Limit;
        public readonly HashSet<int> Targets = new();

        public Sweep(uint linkToken, float endTime, bool web)
        {
            LinkToken = linkToken;
            EndTime = endTime;
            Limit = web ? SilkSnareRules.WebLimit : SilkSnareRules.Limit;
        }
    }

    private readonly List<Sweep> sweeps = new();

    private Sweep? FindActive(uint linkToken, float now)
    {
        for (int i = sweeps.Count - 1; i >= 0; i--)
        {
            if (sweeps[i].LinkToken == linkToken)
                return now < sweeps[i].EndTime ? sweeps[i] : null;
        }
        return null;
    }

    public float Remaining(uint linkToken, float now) =>
        FindActive(linkToken, now) is { } s
            ? Math.Clamp(s.EndTime - now, 0f, SilkSnareRules.SweepWindow)
            : SilkSnareRules.SweepWindow;

    public bool CanCapture(uint linkToken, int enemyId, float now) =>
        FindActive(linkToken, now) is not { } s ||
        (s.Targets.Count < s.Limit && !s.Targets.Contains(enemyId));

    public bool TryCapture(uint linkToken, int enemyId, float now, bool web, out float sweepEnd)
    {
        sweepEnd = 0f;
        var sweep = FindActive(linkToken, now);
        if (sweep == null)
        {
            for (int i = sweeps.Count - 1; i >= 0; i--)
                if (sweeps[i].EndTime + 6f <= now) sweeps.RemoveAt(i);
            sweep = new Sweep(linkToken, now + SilkSnareRules.SweepWindow, web);
            sweeps.Add(sweep);
        }
        if (sweep.Targets.Count >= sweep.Limit || !sweep.Targets.Add(enemyId))
            return false;
        sweepEnd = sweep.EndTime;
        return true;
    }

    public void Clear() => sweeps.Clear();
}

// Upstream Unreleased fix (JadeWithinInk/SSMP commit 24335cf):
// Attacks already avoided by player invulnerable moves (shadow dash, scuttle evade, whip-lash, pogo invuln)
// must NEVER consume a Co-op Guard or Twin Cocoon shared shield.
public readonly struct EnemyHitCheck
{
    public object Source { get; }
    public bool Body { get; }
    public bool ShadowDashing { get; }
    public bool Evading { get; }
    public bool WhipLashing { get; }
    public int DownspikeSteps { get; }
    public bool NoBounceCooldown { get; }

    public EnemyHitCheck(
        object source,
        bool body = false,
        bool shadowDashing = false,
        bool evading = false,
        bool whipLashing = false,
        int downspikeSteps = 0,
        bool noBounceCooldown = false)
    {
        Source = source;
        Body = body;
        ShadowDashing = shadowDashing;
        Evading = evading;
        WhipLashing = whipLashing;
        DownspikeSteps = downspikeSteps;
        NoBounceCooldown = noBounceCooldown;
    }

    public bool Avoided =>
        ShadowDashing ||
        (Evading && !Body) ||
        (WhipLashing && Body) ||
        (DownspikeSteps > 0 && !NoBounceCooldown);
}

public enum CoopGuardKind : byte
{
    Offer = 0,
    Accepted = 1,
    Blocked = 2,
    SelfGuard = 3,
    SelfBlocked = 4
}

public readonly struct GuardOfferData : IEquatable<GuardOfferData>
{
    public ushort PeerId { get; }
    public uint Serial { get; }
    public float SentAt { get; }
    public uint LinkToken { get; }

    public bool Linked => LinkToken != 0;
    public float Duration => Linked ? 1.0f : 0.8f;

    public GuardOfferData(ushort peerId, uint serial, float sentAt, uint linkToken)
    {
        PeerId = peerId;
        Serial = serial;
        SentAt = sentAt;
        LinkToken = linkToken;
    }

    public bool Equals(GuardOfferData other) =>
        PeerId == other.PeerId && Serial == other.Serial && LinkToken == other.LinkToken;

    public override bool Equals(object? obj) => obj is GuardOfferData other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(PeerId, Serial, LinkToken);
    public static bool operator ==(GuardOfferData a, GuardOfferData b) => a.Equals(b);
    public static bool operator !=(GuardOfferData a, GuardOfferData b) => !a.Equals(b);
}

public readonly struct GuardLeaseState : IEquatable<GuardLeaseState>
{
    public GuardOfferData Offer { get; }
    public float Until { get; }
    public bool Self { get; }

    public GuardLeaseState(GuardOfferData offer, float until, bool self = false)
    {
        Offer = offer;
        Until = until;
        Self = self;
    }

    public bool Equals(GuardLeaseState other) =>
        Offer.Equals(other.Offer) && Self == other.Self && MathF.Abs(Until - other.Until) < 0.0001f;

    public override bool Equals(object? obj) => obj is GuardLeaseState other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Offer, Self);
    public static bool operator ==(GuardLeaseState a, GuardLeaseState b) => a.Equals(b);
    public static bool operator !=(GuardLeaseState a, GuardLeaseState b) => !a.Equals(b);
}

public struct GuardTargetSelector
{
    public ushort? PeerId { get; private set; }
    private float bestDistSq;

    public static bool PreferSelf(int myHealth, int myBlue, int partnerHealth, int partnerBlue) =>
        myHealth + myBlue < partnerHealth + partnerBlue;

    public void Consider(ushort peerId, float distanceSquared)
    {
        if (peerId == ushort.MaxValue || !CoopTargetSelector.IsFinite(distanceSquared) ||
            distanceSquared < 0f || distanceSquared > SharedGuardLedger.Radius * SharedGuardLedger.Radius)
            return;
        if (PeerId is { } cur && (distanceSquared > bestDistSq || (distanceSquared == bestDistSq && peerId >= cur)))
            return;
        PeerId = peerId;
        bestDistSq = distanceSquared;
    }
}

public sealed class SharedGuardLedger
{
    public const float Radius = 6.0f;
    public const float LinkedCooldown = 2.0f;
    private const float ReplyGrace = 1.5f;

    private readonly struct SentEntry
    {
        public readonly GuardOfferData Offer;
        public readonly bool Accepted;

        public SentEntry(GuardOfferData offer, bool accepted)
        {
            Offer = offer;
            Accepted = accepted;
        }
    }

    private readonly List<SentEntry> sent = new();
    private readonly Dictionary<ushort, uint> lastSerial = new();
    private float linkedReadyAt;

    public GuardLeaseState? Active { get; private set; }
    public GuardLeaseState? PartnerSelfGuard { get; private set; }

    public void Clear(bool resetCooldown = true)
    {
        Active = null;
        PartnerSelfGuard = null;
        sent.Clear();
        lastSerial.Clear();
        if (resetCooldown) linkedReadyAt = 0f;
    }

    public void Forget(ushort peerId)
    {
        if (Active?.Offer.PeerId == peerId) Active = null;
        if (PartnerSelfGuard?.Offer.PeerId == peerId) PartnerSelfGuard = null;
        lastSerial.Remove(peerId);
        sent.RemoveAll(e => e.Offer.PeerId == peerId);
    }

    public void Expire(float now)
    {
        if (Active is { } lease && now >= lease.Until) Active = null;
        if (PartnerSelfGuard is { } partner && now >= partner.Until) PartnerSelfGuard = null;
        for (int i = sent.Count - 1; i >= 0; i--)
        {
            var o = sent[i].Offer;
            if (now >= o.SentAt + o.Duration + ReplyGrace) sent.RemoveAt(i);
        }
    }

    public void Cancel() => Active = null;

    public bool ReceiveOffer(GuardOfferData offer, float now)
    {
        if (offer.Serial == 0) return false;
        if (lastSerial.TryGetValue(offer.PeerId, out uint prev) && offer.Serial <= prev) return false;
        lastSerial[offer.PeerId] = offer.Serial;
        return Protect(offer, now, self: false);
    }

    public bool ProtectSelf(GuardOfferData offer, float now) =>
        offer.Linked && Protect(offer, now, self: true);

    private bool Protect(GuardOfferData offer, float now, bool self)
    {
        Expire(now);
        if (Active.HasValue || (offer.Linked && now < linkedReadyAt)) return false;
        Active = new GuardLeaseState(offer, now + offer.Duration, self);
        if (offer.Linked) linkedReadyAt = now + LinkedCooldown;
        return true;
    }

    public bool ObservePartnerSelfGuard(GuardOfferData offer, float now, out GuardLeaseState lease)
    {
        lease = default;
        if (!offer.Linked || offer.Serial == 0) return false;
        if (PartnerSelfGuard is { Offer: var prev } && prev.PeerId == offer.PeerId && offer.Serial <= prev.Serial)
            return false;
        lease = new GuardLeaseState(offer, now + offer.Duration, self: true);
        PartnerSelfGuard = lease;
        return true;
    }

    public bool ObservePartnerSelfBlocked(GuardOfferData offer)
    {
        if (PartnerSelfGuard is not { Offer: var active } || active != offer) return false;
        PartnerSelfGuard = null;
        return true;
    }

    public bool Consume(float now, out GuardOfferData offer)
    {
        offer = default;
        if (Active is not { } lease) return false;
        Active = null;
        if (now >= lease.Until) return false;
        offer = lease.Offer;
        return true;
    }

    public bool TrackSent(GuardOfferData offer, float now)
    {
        Expire(now);
        if (sent.Count >= 64) return false;
        sent.Add(new SentEntry(offer, false));
        return true;
    }

    public bool ReceiveReply(GuardOfferData offer, CoopGuardKind kind, float now)
    {
        Expire(now);
        for (int i = 0; i < sent.Count; i++)
        {
            var entry = sent[i];
            if (entry.Offer != offer) continue;
            if (kind == CoopGuardKind.Accepted && !entry.Accepted && now < entry.Offer.SentAt + entry.Offer.Duration)
            {
                sent[i] = new SentEntry(entry.Offer, true);
                return true;
            }
            if (kind != CoopGuardKind.Blocked) return false;
            sent.RemoveAt(i);
            return true;
        }
        return false;
    }
}

public readonly struct PerfectParryContact
{
    public ushort PeerId { get; }
    public uint Serial { get; }
    public string EnemyKey { get; }
    public float X { get; }
    public float Y { get; }
    public float At { get; }

    public PerfectParryContact(ushort peerId, uint serial, string enemyKey, float x, float y, float at)
    {
        PeerId = peerId;
        Serial = serial;
        EnemyKey = enemyKey ?? "";
        X = x;
        Y = y;
        At = at;
    }
}

public readonly struct PerfectParryMatchResult
{
    public PerfectParryContact First { get; }
    public PerfectParryContact Second { get; }

    public PerfectParryMatchResult(PerfectParryContact first, PerfectParryContact second)
    {
        First = first;
        Second = second;
    }
}

public sealed class PerfectParryMatcher
{
    public const float WindowSeconds = 0.30f;
    private const float RetentionSeconds = 1.5f;

    private readonly List<PerfectParryContact> waiting = new();
    private readonly List<PerfectParryContact> used = new();

    public void Clear()
    {
        waiting.Clear();
        used.Clear();
    }

    public void Forget(ushort peerId)
    {
        waiting.RemoveAll(c => c.PeerId == peerId);
        used.RemoveAll(c => c.PeerId == peerId);
    }

    public void Expire(float now)
    {
        float cutoff = now - RetentionSeconds;
        waiting.RemoveAll(c => c.At < cutoff);
        used.RemoveAll(c => c.At < cutoff);
    }

    public PerfectParryMatchResult? TryMatch(
        PerfectParryContact incoming,
        float now,
        Func<ushort, ushort, bool> canPair)
    {
        if (incoming.PeerId == ushort.MaxValue || incoming.Serial == 0 || incoming.EnemyKey.Length == 0)
            return null;

        Expire(now);
        if (waiting.Count + used.Count >= 128) return null;

        for (int i = 0; i < used.Count; i++)
            if (used[i].PeerId == incoming.PeerId && used[i].Serial == incoming.Serial) return null;

        int closest = -1;
        float bestGap = float.PositiveInfinity;
        for (int i = 0; i < waiting.Count; i++)
        {
            var candidate = waiting[i];
            if (candidate.PeerId == incoming.PeerId && candidate.Serial == incoming.Serial) return null;
            if (candidate.PeerId == incoming.PeerId || candidate.EnemyKey != incoming.EnemyKey) continue;
            float gap = MathF.Abs(candidate.At - incoming.At);
            if (gap > WindowSeconds || gap >= bestGap) continue;
            if (!canPair(candidate.PeerId, incoming.PeerId)) continue;
            bestGap = gap;
            closest = i;
        }

        if (closest < 0)
        {
            waiting.Add(incoming);
            return null;
        }

        var other = waiting[closest];
        waiting.RemoveAt(closest);
        used.Add(other);
        used.Add(incoming);
        return other.At <= incoming.At
            ? new PerfectParryMatchResult(other, incoming)
            : new PerfectParryMatchResult(incoming, other);
    }
}

public enum TwinBindAction : byte
{
    Start = 1,
    Heal = 2,
    HealFull = 3,
    Cancel = 4,
    ClaimShield = 5
}

public enum TwinCocoonPhase : byte
{
    Live = 1,
    Burst = 2,
    Stop = 3
}

public readonly struct TwinCocoonBonus
{
    public bool ExtraMask { get; }
    public bool BlueHealth { get; }

    public TwinCocoonBonus(bool extraMask, bool blueHealth)
    {
        ExtraMask = extraMask;
        BlueHealth = blueHealth;
    }
}

public sealed class TwinCocoonClientState
{
    private struct Receipt
    {
        public uint Serial;
        public bool Paired;
        public bool Full;
        public float Until;
    }

    private readonly List<Receipt> finished = new();
    private bool paired;
    private object? contact;
    private float contactUntil;

    public uint Serial { get; private set; }
    public bool Binding => Serial != 0;
    public uint ShieldSerial { get; private set; }
    public bool HasProtection => ShieldSerial != 0 || contact != null;

    public void Start(uint serial)
    {
        Serial = serial;
        paired = false;
        ShieldSerial = 0;
        contact = null;
        contactUntil = 0f;
    }

    public void Clear()
    {
        Start(0);
        finished.Clear();
    }

    public void Expire(float now)
    {
        if (now >= contactUntil) contact = null;
        while (finished.Count > 0 && finished[0].Until <= now)
        {
            if (ShieldSerial == finished[0].Serial) ShieldSerial = 0;
            finished.RemoveAt(0);
        }
    }

    public void Arm(uint serial, bool protectedHere)
    {
        if (!protectedHere && ShieldSerial == serial) ShieldSerial = 0;
        if (serial == Serial)
        {
            if (Binding)
            {
                if (protectedHere && !paired) ShieldSerial = serial;
                paired = true;
            }
            return;
        }
        for (int i = 0; i < finished.Count; i++)
        {
            if (finished[i].Serial == serial)
            {
                var r = finished[i];
                r.Paired = true;
                finished[i] = r;
            }
        }
    }

    public void OnContactReactivated(object source)
    {
        if (ReferenceEquals(contact, source)) contact = null;
    }

    public bool SameContact(object source) => ReferenceEquals(contact, source);

    public bool Block(EnemyHitCheck hit, float now, bool trackContact, out bool spent)
    {
        spent = false;
        if (hit.Avoided) return false;
        if (SameContact(hit.Source) && now < contactUntil) return true;
        if (ShieldSerial == 0) return false;
        ShieldSerial = 0;
        spent = true;
        if (trackContact)
        {
            contact = hit.Source;
            contactUntil = now + 0.12f;
        }
        return true;
    }

    public TwinBindAction? Finish(bool skipped, int healthBefore, int healthAfter, int maxHealth, float now)
    {
        if (!Binding) return null;
        bool valid = !skipped && healthBefore > 0 && maxHealth > 0 &&
            (healthAfter > healthBefore || (healthAfter == healthBefore && healthBefore >= maxHealth));
        bool full = healthAfter >= maxHealth;
        if (!valid)
        {
            Start(0);
            return TwinBindAction.Cancel;
        }
        finished.Add(new Receipt { Serial = Serial, Paired = paired, Full = full, Until = now + 6f });
        Serial = 0;
        paired = false;
        return full ? TwinBindAction.HealFull : TwinBindAction.Heal;
    }

    public TwinCocoonBonus End(uint serial, bool success, bool receiveBlue, int health, int maxHealth, float now)
    {
        if (serial == ShieldSerial) ShieldSerial = 0;
        if (serial == Serial) Start(0);
        for (int i = 0; i < finished.Count; i++)
        {
            var r = finished[i];
            if (r.Serial != serial) continue;
            finished.RemoveAt(i);
            if (success && r.Paired && r.Until > now && health > 0 && maxHealth > 0)
                return new TwinCocoonBonus(!r.Full && health < maxHealth, receiveBlue);
            break;
        }
        return default;
    }
}

public readonly struct TwinCocoonSnapshot
{
    public TwinCocoonPhase Phase { get; }
    public uint Token { get; }
    public ushort FirstPeer { get; }
    public ushort SecondPeer { get; }
    public uint FirstSerial { get; }
    public uint SecondSerial { get; }
    public byte Mask { get; }
    public byte BrokenSide { get; }
    public float FirstX { get; }
    public float FirstY { get; }
    public float SecondX { get; }
    public float SecondY { get; }

    public TwinCocoonSnapshot(
        TwinCocoonPhase phase,
        uint token,
        ushort firstPeer,
        ushort secondPeer,
        uint firstSerial,
        uint secondSerial,
        byte mask,
        byte brokenSide,
        float firstX,
        float firstY,
        float secondX,
        float secondY)
    {
        Phase = phase;
        Token = token;
        FirstPeer = firstPeer;
        SecondPeer = secondPeer;
        FirstSerial = firstSerial;
        SecondSerial = secondSerial;
        Mask = mask;
        BrokenSide = brokenSide;
        FirstX = firstX;
        FirstY = firstY;
        SecondX = secondX;
        SecondY = secondY;
    }

    public bool Includes(ushort peerId) => FirstPeer == peerId || SecondPeer == peerId;

    public bool? ResolveClaimResult(uint token, uint serial, byte side)
    {
        if (Token != token) return null;
        if ((side == 1 ? FirstSerial : SecondSerial) != serial) return null;
        if (Phase == TwinCocoonPhase.Live && Mask == 0) return null;
        byte winner = Phase == TwinCocoonPhase.Burst ? BrokenSide : Mask;
        return winner == side;
    }
}

/// <summary>
/// Host-authoritative coordinator for Twin Cocoon: matches overlapping self-Bind windows within 6u,
/// guarantees strictly at most ONE shared-shield claim across concurrent hits from both teammates,
/// and settles +1 mask + full-HP blue-health overflow on dual completion.
/// </summary>
public sealed class TwinCocoonHostCoordinator
{
    public const float MaxPairDistance = 6.0f;
    public const float MaxBindLifetime = 4.5f;

    private sealed class CastEntry
    {
        public readonly ushort PeerId;
        public readonly uint Serial;
        public readonly string Scene;
        public readonly float StartedAt;
        public float X;
        public float Y;
        public TwinBindAction State;
        public float ChangedAt;
        public bool Paired;

        public CastEntry(ushort peerId, uint serial, string scene, float x, float y, float now)
        {
            PeerId = peerId;
            Serial = serial;
            Scene = scene ?? "";
            X = x;
            Y = y;
            StartedAt = now;
            ChangedAt = now;
            State = TwinBindAction.Start;
        }

        public bool IsBinding => State == TwinBindAction.Start;
        public bool IsHealed => State is TwinBindAction.Heal or TwinBindAction.HealFull;

        public bool Overlaps(CastEntry other) =>
            (IsBinding || (IsHealed && ChangedAt > other.StartedAt)) &&
            (other.IsBinding || (other.IsHealed && other.ChangedAt > StartedAt));
    }

    private sealed class LiveSession
    {
        public readonly uint Token;
        public readonly CastEntry First;
        public readonly CastEntry Second;
        public byte ShieldClaimedSide;

        public LiveSession(uint token, CastEntry first, CastEntry second)
        {
            Token = token;
            First = first;
            Second = second;
        }

        public bool Cancelled =>
            First.State == TwinBindAction.Cancel ||
            Second.State == TwinBindAction.Cancel ||
            !First.Overlaps(Second);

        public bool BothHealed => First.IsHealed && Second.IsHealed;

        public byte BlueMask =>
            (byte)((First.State == TwinBindAction.HealFull ? 2 : 0) |
                   (Second.State == TwinBindAction.HealFull ? 1 : 0));

        public TwinCocoonSnapshot Snapshot(TwinCocoonPhase phase) => new(
            phase,
            Token,
            First.PeerId,
            Second.PeerId,
            First.Serial,
            Second.Serial,
            phase == TwinCocoonPhase.Burst ? BlueMask : ShieldClaimedSide,
            ShieldClaimedSide,
            First.X,
            First.Y,
            Second.X,
            Second.Y);
    }

    private readonly List<CastEntry> casts = new();
    private readonly List<LiveSession> sessions = new();
    private uint nextToken;

    public int ActiveSessionCount => sessions.Count;

    public void Clear()
    {
        casts.Clear();
        sessions.Clear();
    }

    public List<TwinCocoonSnapshot> ForgetPeer(ushort peerId)
    {
        var stops = new List<TwinCocoonSnapshot>();
        casts.RemoveAll(c => c.PeerId == peerId);
        for (int i = sessions.Count - 1; i >= 0; i--)
        {
            var s = sessions[i];
            if (s.First.PeerId == peerId || s.Second.PeerId == peerId)
            {
                stops.Add(s.Snapshot(TwinCocoonPhase.Stop));
                sessions.RemoveAt(i);
            }
        }
        return stops;
    }

    public List<TwinCocoonSnapshot> OnBindEvent(
        ushort peerId,
        TwinBindAction action,
        uint serial,
        uint claimToken,
        string scene,
        float x,
        float y,
        float now,
        Func<ushort, ushort, bool> canPair)
    {
        var emissions = new List<TwinCocoonSnapshot>();
        if (peerId == ushort.MaxValue || serial == 0 || string.IsNullOrEmpty(scene)) return emissions;

        if (action == TwinBindAction.ClaimShield)
        {
            for (int i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                if (s.Token != claimToken || s.Cancelled || s.BothHealed) continue;
                byte side = 0;
                if (s.First.PeerId == peerId && s.First.Serial == serial) side = 1;
                else if (s.Second.PeerId == peerId && s.Second.Serial == serial) side = 2;
                if (side == 0) continue;

                if (s.ShieldClaimedSide == 0)
                {
                    if (!canPair(s.First.PeerId, s.Second.PeerId))
                    {
                        emissions.Add(s.Snapshot(TwinCocoonPhase.Stop));
                        sessions.RemoveAt(i);
                        return emissions;
                    }
                    s.ShieldClaimedSide = side;
                }
                // Always reply with the authoritative Live snapshot showing which side won the single shield.
                emissions.Add(s.Snapshot(TwinCocoonPhase.Live));
                return emissions;
            }
            return emissions;
        }

        if (action == TwinBindAction.Start)
        {
            // Cancel any stale active cast from the same peer before registering a new Bind.
            for (int i = casts.Count - 1; i >= 0; i--)
            {
                if (casts[i].PeerId == peerId && casts[i].Serial != serial && casts[i].IsBinding)
                {
                    casts[i].State = TwinBindAction.Cancel;
                    casts[i].ChangedAt = now;
                }
            }
            if (FindCast(peerId, serial) == null)
                casts.Add(new CastEntry(peerId, serial, scene, x, y, now));
        }
        else
        {
            var entry = FindCast(peerId, serial);
            if (entry != null && entry.State == TwinBindAction.Start)
            {
                entry.State = action;
                entry.ChangedAt = now;
                entry.X = x;
                entry.Y = y;
            }
        }

        EvaluateSessions(now, canPair, emissions);
        TryPairNewSessions(now, canPair, emissions);
        PruneOldCasts(now);
        return emissions;
    }

    public List<TwinCocoonSnapshot> Tick(float now, Func<ushort, ushort, bool> stillValid)
    {
        var emissions = new List<TwinCocoonSnapshot>();
        EvaluateSessions(now, stillValid, emissions);
        PruneOldCasts(now);
        return emissions;
    }

    private CastEntry? FindCast(ushort peerId, uint serial)
    {
        for (int i = casts.Count - 1; i >= 0; i--)
            if (casts[i].PeerId == peerId && casts[i].Serial == serial) return casts[i];
        return null;
    }

    private void EvaluateSessions(float now, Func<ushort, ushort, bool> stillValid, List<TwinCocoonSnapshot> emissions)
    {
        for (int i = sessions.Count - 1; i >= 0; i--)
        {
            var s = sessions[i];
            if (s.BothHealed)
            {
                emissions.Add(s.Snapshot(TwinCocoonPhase.Burst));
                sessions.RemoveAt(i);
                continue;
            }
            bool expired = (now - s.First.StartedAt > MaxBindLifetime && s.First.IsBinding) ||
                           (now - s.Second.StartedAt > MaxBindLifetime && s.Second.IsBinding);
            if (s.Cancelled || expired || !stillValid(s.First.PeerId, s.Second.PeerId))
            {
                emissions.Add(s.Snapshot(TwinCocoonPhase.Stop));
                sessions.RemoveAt(i);
            }
        }
    }

    private void TryPairNewSessions(float now, Func<ushort, ushort, bool> canPair, List<TwinCocoonSnapshot> emissions)
    {
        for (int i = 0; i < casts.Count; i++)
        {
            var a = casts[i];
            if (a.Paired || a.State == TwinBindAction.Cancel) continue;
            if (!a.IsBinding && now - a.ChangedAt > 1.5f) continue;

            for (int j = i + 1; j < casts.Count; j++)
            {
                var b = casts[j];
                if (b.Paired || b.PeerId == a.PeerId || b.Scene != a.Scene || b.State == TwinBindAction.Cancel) continue;
                if (!a.Overlaps(b)) continue;
                float dx = a.X - b.X;
                float dy = a.Y - b.Y;
                if (dx * dx + dy * dy > MaxPairDistance * MaxPairDistance) continue;
                if (!canPair(a.PeerId, b.PeerId)) continue;

                a.Paired = true;
                b.Paired = true;
                uint token = ++nextToken;
                if (token == 0) token = ++nextToken;
                var session = a.StartedAt <= b.StartedAt
                    ? new LiveSession(token, a, b)
                    : new LiveSession(token, b, a);
                sessions.Add(session);
                emissions.Add(session.Snapshot(TwinCocoonPhase.Live));
                if (session.BothHealed)
                {
                    emissions.Add(session.Snapshot(TwinCocoonPhase.Burst));
                    sessions.Remove(session);
                }
                break;
            }
        }
    }

    private void PruneOldCasts(float now)
    {
        casts.RemoveAll(c =>
            (!c.Paired && !c.IsBinding && now - c.ChangedAt > 2.0f) ||
            (now - c.StartedAt > 8.0f));
    }
}

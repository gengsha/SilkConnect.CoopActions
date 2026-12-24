// Pure C# Phase 1 co-op action rules, physics curves, and state machines (zero Unity/SSMP deps).
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// - SSMP/Game/Client/Save/CoopActionRules.cs (CoopTarget, DuetLink, AidPayment, AidReceipt)
// - SSMP/Game/Client/Save/BraceRules.cs & BraceTiming.cs (BraceInput, CoopBounceWindow, BraceTarget)
// - SSMP/Game/Client/Save/TetherSession.cs, TetherMotion.cs, TetherRoute.cs
// - SSMP/Game/Client/Save/CarrySession.cs
// - SSMP/Game/Client/Save/CocoonCrawl.cs & CocoonRebirth.cs
// - SSMP/Game/Client/Save/CoopSave.Clash.cs (NeedleClash)
// Copyright (c) JadeWithinInk & SSMP contributors. Adapted for SilkConnect's independent expansion architecture.

using System;
using System.Collections.Generic;
using System.Numerics;

namespace SilkConnect.CoopActions;

public struct CoopTargetSelector
{
    public const float DefaultReach = 5f;
    private ushort? player;
    private float distanceSq;
    private bool ahead;
    private bool tied;

    public readonly bool HasCandidate => player.HasValue;
    public readonly ushort? Id => tied ? null : player;

    public void Consider(ushort id, float dx, float dy, bool facingRight, float reach = DefaultReach)
    {
        if (id == ushort.MaxValue) return;
        float sq = dx * dx + dy * dy;
        if (!IsFinite(sq) || sq > reach * reach) return;
        bool isAhead = MathF.Abs(dx) < 0.15f || (dx > 0f) == facingRight;
        if (player.HasValue)
        {
            if (isAhead == ahead)
            {
                if (MathF.Abs(sq - distanceSq) < 0.05f)
                {
                    tied = true;
                    distanceSq = MathF.Min(sq, distanceSq);
                    return;
                }
                if (sq > distanceSq) return;
            }
            else if (!isAhead) return;
        }
        player = id;
        distanceSq = sq;
        ahead = isAhead;
        tied = false;
    }

    internal static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
}

public struct DuetLinkSelector
{
    public const float Range = 5f;
    public int? Nearest { get; private set; }
    private float bestSq;

    public void Consider(int index, float squaredDistance)
    {
        if (CoopTargetSelector.IsFinite(squaredDistance) &&
            squaredDistance <= Range * Range &&
            (!Nearest.HasValue || squaredDistance < bestSq))
        {
            Nearest = index;
            bestSq = squaredDistance;
        }
    }
}

public enum AidResult : byte
{
    Declined = 0,
    Applied = 1
}

public sealed class AidPaymentTracker
{
    public bool Cancelled { get; private set; }
    public int Paid { get; private set; }

    public void Record(int silkBefore, int silkAfter) => Paid = Math.Max(0, silkBefore - silkAfter);

    public int Cancel()
    {
        Cancelled = true;
        int refund = Paid;
        Paid = 0;
        return refund;
    }

    public static bool EndsCast(string? stateName, bool starting) => stateName switch
    {
        "Cancel All" => !starting,
        "Cancel Frame" or "End Bind" or "Idle" => true,
        _ => false
    };
}

public sealed class AidReceiptTracker
{
    private uint lastSequence;
    private AidResult lastResult;

    public AidResult Answer(uint sequence, Func<bool> apply)
    {
        if (sequence == 0 || sequence < lastSequence) return AidResult.Declined;
        if (sequence == lastSequence) return lastResult;
        lastSequence = sequence;
        lastResult = apply() ? AidResult.Applied : AidResult.Declined;
        return lastResult;
    }

    public static int RecoveryAmount(int health, int maxHealth) =>
        health > 0 && health < maxHealth ? Math.Min(2, maxHealth - health) : 0;

    public static bool IsFresh(string currentScene, string requestedScene, uint expectedToken, uint requestToken) =>
        !string.IsNullOrEmpty(currentScene) &&
        string.Equals(currentScene, requestedScene, StringComparison.Ordinal) &&
        expectedToken != 0 && expectedToken == requestToken;
}

public enum BraceStance : byte
{
    None = 0,
    Ground = 1,
    Air = 2
}

public struct BraceInputReader
{
    public const float AirHoldSeconds = 0.14f;
    private float? pressedAt;
    private bool reserved;

    public BraceStance Read(float now, bool held, bool isReserved, bool ready, bool grounded, bool downPressed)
    {
        if (!held)
        {
            this = default;
            return BraceStance.None;
        }
        reserved |= isReserved;
        if (reserved || !ready)
        {
            pressedAt = null;
            return BraceStance.None;
        }
        pressedAt ??= now;
        if (!grounded) return now >= pressedAt.Value + AirHoldSeconds ? BraceStance.Air : BraceStance.None;
        if (!downPressed) return BraceStance.None;
        pressedAt = now - AirHoldSeconds;
        return BraceStance.Ground;
    }
}

public struct CoopBounceCooldown
{
    public const float CooldownSeconds = 0.30f;
    private float readyAt;
    private bool spent;

    public readonly bool Ready(float now) => !spent && now >= readyAt;
    public void EndStrike() => spent = false;

    public bool TryUse(float now, bool alreadyHitEnemy)
    {
        if (spent) return false;
        spent = true;
        if (alreadyHitEnemy || now < readyAt) return false;
        readyAt = now + CooldownSeconds;
        return true;
    }
}

public struct BraceTargetSelector
{
    public ushort? Id { get; private set; }
    private float weightedSq;
    private bool ahead;

    public bool Consider(ushort id, float dx, float dy, bool facingRight)
    {
        if (id == ushort.MaxValue) return false;
        float sq = dx * dx + dy * dy;
        if (!CoopTargetSelector.IsFinite(sq) || sq > CoopTargetSelector.DefaultReach * CoopTargetSelector.DefaultReach)
            return false;
        float weighted = 2f * dx * dx + dy * dy;
        bool isAhead = (dx >= 0f) == facingRight;
        if (Id is { } current)
        {
            if (weighted > weightedSq) return false;
            if (weighted == weightedSq && (isAhead == ahead ? id >= current : !isAhead)) return false;
        }
        Id = id;
        weightedSq = weighted;
        ahead = isAhead;
        return true;
    }
}

public enum TetherMode : byte
{
    Idle = 0,
    Offer = 1,
    Request = 2,
    Anchor = 3,
    Pull = 4
}

public readonly struct TetherSignal : IEquatable<TetherSignal>
{
    public TetherMode Mode { get; }
    public ushort PartnerId { get; }
    public uint OfferToken { get; }
    public uint PairToken { get; }

    public bool IsIdle => Mode == TetherMode.Idle || OfferToken == 0;

    public TetherSignal(TetherMode mode, ushort partnerId, uint offerToken, uint pairToken = 0)
    {
        Mode = mode;
        PartnerId = partnerId;
        OfferToken = offerToken;
        PairToken = pairToken;
    }

    public bool Equals(TetherSignal other) =>
        Mode == other.Mode && PartnerId == other.PartnerId &&
        OfferToken == other.OfferToken && PairToken == other.PairToken;
    public override bool Equals(object? obj) => obj is TetherSignal other && Equals(other);
    public override int GetHashCode() => HashCode.Combine((byte)Mode, PartnerId, OfferToken, PairToken);
    public static bool operator ==(TetherSignal a, TetherSignal b) => a.Equals(b);
    public static bool operator !=(TetherSignal a, TetherSignal b) => !a.Equals(b);
}

public struct TetherTargetSelector
{
    public ushort? Id { get; private set; }
    private float distanceSq;
    private bool ahead;

    public void Consider(ushort id, float dx, float dy, bool facingRight)
    {
        if (id == ushort.MaxValue) return;
        float sq = dx * dx + dy * dy;
        if (!CoopTargetSelector.IsFinite(sq)) return;
        bool isAhead = MathF.Abs(dx) < 0.15f || (dx > 0f) == facingRight;
        if (Id is { } current)
        {
            if (!isAhead && ahead) return;
            if (isAhead == ahead && (sq > distanceSq || (sq == distanceSq && id >= current))) return;
        }
        Id = id;
        distanceSq = sq;
        ahead = isAhead;
    }
}

public sealed class TetherSessionState
{
    public const float PulseInterval = 0.15f;
    public const float LeaseSeconds = 0.85f;
    private bool pullConfirmed;

    public TetherSignal Signal { get; private set; }
    public TetherMode Mode => Signal.Mode;
    public ushort? Peer => Signal.IsIdle ? null : Signal.PartnerId;

    public void Offer(ushort targetId, uint offerToken)
    {
        if (Mode != TetherMode.Idle || targetId == ushort.MaxValue || offerToken == 0) return;
        pullConfirmed = false;
        Signal = new TetherSignal(TetherMode.Offer, targetId, offerToken, 0);
    }

    public bool Accept(ushort anchorId, TetherSignal offer, uint pairToken)
    {
        if (Mode != TetherMode.Idle || offer.Mode != TetherMode.Offer ||
            anchorId == ushort.MaxValue || offer.OfferToken == 0 || pairToken == 0)
            return false;
        pullConfirmed = false;
        Signal = new TetherSignal(TetherMode.Request, anchorId, offer.OfferToken, pairToken);
        return true;
    }

    public bool Grant(ushort targetId, TetherSignal request)
    {
        if (Mode != TetherMode.Offer || Peer != targetId || request.Mode != TetherMode.Request ||
            request.OfferToken != Signal.OfferToken || request.PairToken == 0)
            return false;
        Signal = new TetherSignal(TetherMode.Anchor, targetId, request.OfferToken, request.PairToken);
        return true;
    }

    public bool Matches(ushort peerId, TetherSignal other)
    {
        if (Peer != peerId || other.IsIdle || other.OfferToken != Signal.OfferToken) return false;
        if (Mode == TetherMode.Request && other.Mode == TetherMode.Offer) return true;
        if (Signal.PairToken == 0 || other.PairToken != Signal.PairToken) return false;
        if (Mode == TetherMode.Anchor)
        {
            if (other.Mode == TetherMode.Pull) pullConfirmed = true;
            return other.Mode == TetherMode.Pull || (!pullConfirmed && other.Mode == TetherMode.Request);
        }
        return Mode is TetherMode.Request or TetherMode.Pull && other.Mode == TetherMode.Anchor;
    }

    public bool BeginPull(ushort anchorId, TetherSignal anchor)
    {
        if (Mode != TetherMode.Request || Peer != anchorId || anchor.Mode != TetherMode.Anchor ||
            anchor.OfferToken != Signal.OfferToken || anchor.PairToken != Signal.PairToken)
            return false;
        Signal = new TetherSignal(TetherMode.Pull, anchorId, Signal.OfferToken, Signal.PairToken);
        return true;
    }

    public bool CanCatchIntoCarry(ushort peerId, CarrySignal rider) =>
        Mode == TetherMode.Anchor && Peer == peerId &&
        rider.Mode == CarryMode.Riding &&
        rider.OfferToken == Signal.OfferToken && rider.PairToken == Signal.PairToken;

    public void Clear()
    {
        pullConfirmed = false;
        Signal = default;
    }
}

public static class TetherMotionCurve
{
    public const float Fps = 60f;
    public const float ThrowFrame = 4f;
    public const float HitFrame = 13f;
    public const float LaunchFrame = 21f;
    public const float WindupSeconds = LaunchFrame / Fps;

    private static float Smooth(float f)
    {
        if (f <= 0f) return 0f;
        if (f >= 1f) return 1f;
        return f * f * (3f - 2f * f);
    }

    public static float PullSpeed(float age, float remaining) =>
        (6.4f + 16.4f * Smooth(age / 0.19f)) * (0.35f + 0.65f * Smooth(remaining / 2.8f));

    public static float ArrivalProgress(float remaining, bool intoGrab) =>
        Smooth(1f - remaining / (intoGrab ? 3.2f : 2.25f));
}

public enum PullStep : byte
{
    Moving = 0,
    Arrived = 1,
    Blocked = 2
}

public struct TetherRouteStepper
{
    private readonly Vector2 anchor;
    private readonly float gap;
    private float bestRemaining;
    private float stalledTravel;

    public TetherRouteStepper(Vector2 from, Vector2 anchorPoint)
    {
        anchor = anchorPoint;
        float dist = Vector2.Distance(from, anchorPoint);
        gap = MathF.Abs(from.Y - anchorPoint.Y) < 0.1f ? MathF.Min(1.2f, dist * 0.5f) : 0f;
        bestRemaining = dist - gap;
        stalledTravel = 0f;
    }

    public readonly float Remaining(Vector2 position) => Vector2.Distance(position, anchor) - gap;

    public PullStep Step(Vector2 position, float age, float dt, out Vector2 next)
    {
        next = position;
        float rem = Remaining(position);
        if (!CoopTargetSelector.IsFinite(rem)) return PullStep.Blocked;
        if (rem <= 0.075f) return PullStep.Arrived;
        if (bestRemaining - rem >= 0.025f)
        {
            bestRemaining = rem;
            stalledTravel = 0f;
        }
        if (stalledTravel >= 1.0f) return PullStep.Blocked;
        float travel = MathF.Min(rem, MathF.Min(0.46f, TetherMotionCurve.PullSpeed(age, rem) * dt));
        stalledTravel += travel;
        float denom = rem + gap;
        if (denom > 0.0001f) next += (anchor - position) * (travel / denom);
        return PullStep.Moving;
    }
}

public enum CarryMode : byte
{
    Idle = 0,
    Grab = 1,
    Riding = 2,
    Carrying = 3,
    ThrowLeft = 4,
    ThrowRight = 5
}

public readonly struct CarrySignal : IEquatable<CarrySignal>
{
    public CarryMode Mode { get; }
    public ushort PartnerId { get; }
    public uint OfferToken { get; }
    public uint PairToken { get; }
    public bool SharpDart { get; }

    public bool IsIdle => Mode == CarryMode.Idle || OfferToken == 0;
    public int ThrowDirection => Mode == CarryMode.ThrowRight ? 1 : Mode == CarryMode.ThrowLeft ? -1 : 0;

    public CarrySignal(CarryMode mode, ushort partnerId, uint offerToken, uint pairToken = 0, bool sharpDart = false)
    {
        Mode = mode;
        PartnerId = partnerId;
        OfferToken = offerToken;
        PairToken = pairToken;
        SharpDart = sharpDart;
    }

    public CarrySignal WithMode(CarryMode mode, bool? sharpDart = null) =>
        new(mode, PartnerId, OfferToken, PairToken, sharpDart ?? SharpDart);

    public bool Equals(CarrySignal other) =>
        Mode == other.Mode && PartnerId == other.PartnerId &&
        OfferToken == other.OfferToken && PairToken == other.PairToken && SharpDart == other.SharpDart;
    public override bool Equals(object? obj) => obj is CarrySignal other && Equals(other);
    public override int GetHashCode() => HashCode.Combine((byte)Mode, PartnerId, OfferToken, PairToken, SharpDart);
    public static bool operator ==(CarrySignal a, CarrySignal b) => a.Equals(b);
    public static bool operator !=(CarrySignal a, CarrySignal b) => !a.Equals(b);
}

public sealed class CarrySessionState
{
    public const float Reach = 3f;
    public const float BreakDistance = 10f;
    public const float LeaseSeconds = 0.8f;

    private float leaseUntil;
    private int queuedThrow;
    private int paidDartSilk;

    public CarrySignal Signal { get; private set; }
    public CarryMode Mode => Signal.Mode;
    public ushort? Peer => Signal.IsIdle ? null : Signal.PartnerId;
    public bool Linked => Mode is CarryMode.Riding or CarryMode.Carrying;
    public bool Throwing => Signal.ThrowDirection != 0;

    public bool Grab(ushort targetId, uint offerToken, float now)
    {
        if (Peer.HasValue || targetId == ushort.MaxValue || offerToken == 0) return false;
        Signal = new CarrySignal(CarryMode.Grab, targetId, offerToken, 0, false);
        leaseUntil = now + LeaseSeconds;
        queuedThrow = 0;
        paidDartSilk = 0;
        return true;
    }

    public bool Ride(ushort carrierId, CarrySignal grab, uint pairToken, float now, bool canSharpDart)
    {
        if (Peer.HasValue || grab.Mode != CarryMode.Grab || carrierId == ushort.MaxValue ||
            grab.OfferToken == 0 || pairToken == 0)
            return false;
        Signal = new CarrySignal(CarryMode.Riding, carrierId, grab.OfferToken, pairToken, canSharpDart);
        leaseUntil = now + LeaseSeconds;
        return true;
    }

    public bool RideFromPull(TetherSessionState tether, ushort anchorId, TetherSignal anchor, float now, bool canSharpDart)
    {
        if (Peer.HasValue || tether.Mode != TetherMode.Pull || !tether.Matches(anchorId, anchor))
            return false;
        Signal = new CarrySignal(CarryMode.Riding, anchorId, anchor.OfferToken, anchor.PairToken, canSharpDart);
        leaseUntil = now + LeaseSeconds;
        return true;
    }

    public bool CatchFromPull(TetherSessionState tether, ushort riderId, CarrySignal rider)
    {
        if (Peer.HasValue || !tether.CanCatchIntoCarry(riderId, rider)) return false;
        Signal = new CarrySignal(CarryMode.Carrying, riderId, rider.OfferToken, rider.PairToken, false);
        leaseUntil = 0f;
        return true;
    }

    public bool AwaitingCatch(ushort anchorId, TetherSignal anchor, float now) =>
        Mode == CarryMode.Riding && Peer == anchorId && now < leaseUntil &&
        anchor.Mode == TetherMode.Anchor &&
        Signal.OfferToken == anchor.OfferToken && Signal.PairToken == anchor.PairToken;

    public void RequestThrow(bool facingRight, float now)
    {
        if (Mode == CarryMode.Grab)
        {
            queuedThrow = facingRight ? 1 : -1;
        }
        else if (Mode == CarryMode.Carrying)
        {
            Signal = Signal.WithMode(facingRight ? CarryMode.ThrowRight : CarryMode.ThrowLeft, sharpDart: false);
            leaseUntil = now + LeaseSeconds;
        }
    }

    public void FundSharpDartThrow(ushort riderId, CarrySignal rider, Func<int> spendSilk)
    {
        if (!Throwing || Signal.SharpDart || Peer != riderId || rider.Mode != CarryMode.Riding ||
            !rider.SharpDart || Signal.OfferToken != rider.OfferToken || Signal.PairToken != rider.PairToken)
            return;
        paidDartSilk = spendSilk();
        if (paidDartSilk > 0) Signal = Signal.WithMode(Mode, sharpDart: true);
    }

    public int ConsumeDeclinedDartRefund(ushort riderId, uint pairToken)
    {
        if (Peer != riderId || !Throwing || Signal.PairToken != pairToken) return 0;
        int refund = paidDartSilk;
        paidDartSilk = 0;
        return refund;
    }

    public int TakeThrowDirection(ushort carrierId, CarrySignal other)
    {
        if (Mode != CarryMode.Riding || Peer != carrierId || other.ThrowDirection == 0 ||
            other.OfferToken != Signal.OfferToken || other.PairToken != Signal.PairToken)
            return 0;
        return other.ThrowDirection;
    }

    public bool Advance(ushort peerId, CarrySignal other, float now)
    {
        if (Peer != peerId || (leaseUntil != 0f && now >= leaseUntil)) return false;
        if (Mode == CarryMode.Grab && other.IsIdle) return true;
        if (other.IsIdle || other.OfferToken != Signal.OfferToken) return false;

        if (Mode == CarryMode.Grab)
        {
            if (other.Mode != CarryMode.Riding || other.PairToken == 0) return false;
            Signal = new CarrySignal(CarryMode.Carrying, peerId, other.OfferToken, other.PairToken, false);
            leaseUntil = 0f;
            if (queuedThrow != 0)
            {
                bool right = queuedThrow > 0;
                queuedThrow = 0;
                RequestThrow(right, now);
            }
            return true;
        }

        if (Mode == CarryMode.Riding)
        {
            if (other.Mode == CarryMode.Grab) return leaseUntil != 0f && now < leaseUntil;
            if (other.PairToken != Signal.PairToken) return false;
            if (other.Mode == CarryMode.Carrying)
            {
                leaseUntil = 0f;
                return true;
            }
            return false;
        }
        if (other.PairToken != Signal.PairToken) return false;
        if (Mode == CarryMode.Carrying) return other.Mode == CarryMode.Riding;
        if (Throwing) return other.Mode == CarryMode.Riding;
        return false;
    }

    public void Clear()
    {
        Signal = default;
        leaseUntil = 0f;
        queuedThrow = 0;
        paidDartSilk = 0;
    }
}

public static class CocoonCrawlRules
{
    public const float MaxHorizontalOffset = 5.0f;
    public const float CrawlSpeed = 2.6f;
    public const float ProposalIntervalSeconds = 0.16f;
    public const float HopDuration = 0.24f;
    public const float HopHeight = 0.36f;
    public const float WiggleDuration = 0.22f;

    public static float ClampOffsetX(float originX, float candidateX) =>
        Math.Clamp(candidateX, originX - MaxHorizontalOffset, originX + MaxHorizontalOffset);

    public static float EvaluateHopY(float elapsed)
    {
        if (elapsed <= 0f || elapsed >= HopDuration) return 0f;
        float t = elapsed / HopDuration;
        return HopHeight * 4f * t * (1f - t);
    }

    public static float EvaluateWiggleAngle(float elapsed)
    {
        if (elapsed <= 0f || elapsed >= WiggleDuration) return 0f;
        float t = elapsed / WiggleDuration;
        return MathF.Sin(t * MathF.PI * 3f) * 14f * (1f - t);
    }
}

public static class CocoonRebirthCurve
{
    public const float Duration = 1.25f;
    public const float Landing = 0.42f;

    public static bool CanPose(string? clipName, float fromCocoonSq, float movementSq) =>
        clipName is "Idle" or "Idle Windy" or "Idle Hurt" or "Land" &&
        fromCocoonSq <= 1.8f * 1.8f &&
        movementSq <= 0.12f * 0.12f;

    public static (string Clip, float Seconds, float Height)? Pose(float age)
    {
        if (age < 0f || age >= Landing + 0.12f) return null;
        if (age >= Landing) return ("Land", age - Landing, 0f);
        float t = age / Landing;
        float height = 1.14f * 4f * t * (1f - t);
        return age < 0.26f ? ("Airborne", age, height) : ("Fall", age - 0.26f, height);
    }
}

public sealed class FriendlyClashTracker
{
    public const float PreciseWindowSeconds = 0.12f;
    public const float StreakWindowSeconds = 1.2f;

    public readonly struct Swing
    {
        public readonly int OwnerId;
        public readonly int BladeId;
        public readonly bool FacingRight;
        public readonly float StartedAt;

        public Swing(int ownerId, int bladeId, bool facingRight, float startedAt)
        {
            OwnerId = ownerId;
            BladeId = bladeId;
            FacingRight = facingRight;
            StartedAt = startedAt;
        }
    }

    public readonly struct Beat
    {
        public readonly bool Precise;
        public readonly int Streak;
        public Beat(bool precise, int streak) => (Precise, Streak) = (precise, streak);
    }

    private readonly struct Contact
    {
        public readonly Swing A;
        public readonly Swing B;
        public readonly float At;
        public readonly int Streak;
        public Contact(Swing a, Swing b, float at, int streak) => (A, B, At, Streak) = (a, b, at, streak);
    }

    private Dictionary<int, Swing> previous = new();
    private Dictionary<int, Swing> active = new();
    private readonly List<Contact> contacts = new();

    public void Clear()
    {
        active.Clear();
        previous.Clear();
        contacts.Clear();
    }

    public void BeginFrame(float now)
    {
        (previous, active) = (active, previous);
        active.Clear();
        for (int i = contacts.Count - 1; i >= 0; i--)
        {
            var c = contacts[i];
            if (now - c.At > StreakWindowSeconds &&
                (!previous.ContainsKey(c.A.BladeId) || !previous.ContainsKey(c.B.BladeId)))
                contacts.RemoveAt(i);
        }
    }

    public Swing Track(int ownerId, int bladeId, bool facingRight, float now)
    {
        if (!previous.TryGetValue(bladeId, out var swing) || swing.OwnerId != ownerId)
            swing = new Swing(ownerId, bladeId, facingRight, now);
        return active[bladeId] = swing;
    }

    public static bool AreFacing(Swing a, Swing b, float dx) =>
        a.OwnerId != b.OwnerId && a.FacingRight != b.FacingRight && (a.FacingRight ? dx > 0f : dx < 0f);

    public Beat? Touch(Swing a, Swing b, float now)
    {
        if (a.OwnerId > b.OwnerId) (a, b) = (b, a);
        int streak = 1;
        for (int i = 0; i < contacts.Count; i++)
        {
            var prior = contacts[i];
            if (prior.A.OwnerId != a.OwnerId || prior.B.OwnerId != b.OwnerId) continue;
            if (prior.A.BladeId == a.BladeId && prior.B.BladeId == b.BladeId &&
                MathF.Abs(prior.A.StartedAt - a.StartedAt) < 0.001f &&
                MathF.Abs(prior.B.StartedAt - b.StartedAt) < 0.001f)
                return null;
            if (now - prior.At <= StreakWindowSeconds)
                streak = Math.Min(8, prior.Streak + 1);
            contacts.RemoveAt(i);
            break;
        }
        bool precise = MathF.Abs(a.StartedAt - b.StartedAt) <= PreciseWindowSeconds;
        contacts.Add(new Contact(a, b, now, streak));
        return new Beat(precise, streak);
    }
}

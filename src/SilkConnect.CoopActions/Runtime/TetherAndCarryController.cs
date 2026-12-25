// Phase 1 #6 & #7: Silk Tether (v0.7.6 room-wide straight-line pull) + Carry & Throw Teammate (incl. Sharp Dart).
// Kept together so mutual exclusions and seamless Tether-arrival -> Carry catch handoffs are atomic.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.Tether.cs & CoopSave.Carry.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using HutongGames.PlayMaker.Actions;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;
using NumVec2 = System.Numerics.Vector2;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class TetherAndCarryController
{
    private readonly CoopActionsNetwork network;
    private readonly CoopActionsSettings settings;
    private readonly Action<string> log;
    private readonly Action requestImmediatePulse;

    private readonly TetherSessionState tether = new();
    private readonly TetherSilkVisual tetherVisual = new();
    private TetherRouteStepper tetherRoute;
    private HeroController? tetherHero;
    private int tetherStartHealth;
    private Vector2 tetherOrigin;
    private Vector2 tetherVelocity;
    private float tetherAnchorStartedAt;
    private float tetherPullStartedAt;
    private bool waitForCoopRelease;

    private readonly CarrySessionState carry = new();
    private readonly CarryVisual carryVisual = new();
    private HeroController? carryHero;
    private int carryStartHealth;
    private Vector2 carryVelocity;
    private float grabbableAfter;
    private (ushort TargetId, float PressedAt)? carryTap;

    internal TetherSignal LocalTetherSignal => tether.Signal;
    internal CarrySignal LocalCarrySignal => carry.Signal;
    internal bool LocalCarryReady { get; private set; }
    internal bool LocalCanSharpDart { get; private set; }
    internal bool IsBusy => tether.Mode != TetherMode.Idle || carry.Peer.HasValue;

    internal TetherAndCarryController(
        CoopActionsNetwork network,
        CoopActionsSettings settings,
        Action requestImmediatePulse,
        Action<string> log)
    {
        this.network = network;
        this.settings = settings;
        this.requestImmediatePulse = requestImmediatePulse;
        this.log = log;
        network.DartDeclinedReceived += OnDartDeclined;
    }

    internal void Tick(
        HeroController? hero,
        IReadOnlyList<SilkPeerSnapshot> peers,
        bool tetherEnabled,
        bool carryEnabled,
        bool bracing,
        float now)
    {
        if (hero == null)
        {
            Clear();
            return;
        }

        LocalCanSharpDart = FindDartSilkAction(hero) != null;
        if (bracing && CoopInputHelper.IsCoopHeld(settings))
            waitForCoopRelease = true;
        TickTether(hero, peers, tetherEnabled, carryEnabled, now);
        TickCarry(hero, peers, carryEnabled, bracing, now);
        DrawVisuals(hero, tetherEnabled, carryEnabled);
    }

    internal void FixedTick(HeroController? hero, bool tetherEnabled, bool carryEnabled)
    {
        if (hero == null) return;

        // 1. Step active Tether Pull.
        if (tether.Mode == TetherMode.Pull)
        {
            if (!tetherEnabled || tetherHero != hero || !CanKeepTether(hero) ||
                CoopInputHelper.IsJumpPressed() || CoopInputHelper.WasCoopPressed(settings) ||
                CoopInputHelper.IsAttackPressed() || tether.Peer is not { } anchorId ||
                !TryGetLiveTetherPeer(anchorId, Time.unscaledTime, out var anchorObj, out var anchorSignal) ||
                anchorSignal.Mode != TetherMode.Anchor)
            {
                StopTether(reason: "fixed-cancel");
            }
            else
            {
                var rb = CoopInputHelper.GetHeroBody(hero);
                if (rb == null) { StopTether(reason: "no-rb"); return; }
                Vector2 start = rb.position;
                var step = tetherRoute.Step(new NumVec2(start.x, start.y), Time.time - tetherPullStartedAt, Time.fixedDeltaTime, out var nextPt);
                if (step == PullStep.Blocked)
                {
                    StopTether(reason: "blocked");
                }
                else if (step == PullStep.Arrived)
                {
                    float now = Time.unscaledTime;
                    Vector2 offset = (Vector2)anchorObj.transform.position - start;
                    if (carryEnabled && now >= grabbableAfter && CanKeepCarry(hero) &&
                        offset.sqrMagnitude <= CarrySessionState.Reach * CarrySessionState.Reach &&
                        CoopInputHelper.HasClearLineOfSight(hero.transform, anchorObj.transform.position, anchorObj.transform) &&
                        carry.RideFromPull(tether, anchorId, anchorSignal, now, FindDartSilkAction(hero) != null))
                    {
                        StopTether(stopMotion: true, reason: "arrived-catch");
                        BeginRide(hero);
                        requestImmediatePulse();
                        log($"[coop-actions] carry.catchFromTether carrier={anchorId}");
                    }
                    else
                    {
                        StopTether(stopMotion: true, reason: "arrived");
                    }
                }
                else
                {
                    Vector2 next = new(nextPt.X, nextPt.Y);
                    tetherVelocity = (next - start) / Mathf.Max(0.0001f, Time.fixedDeltaTime);
                    rb.MovePosition(next);
                }
            }
        }

        // 2. Step active Carry Riding position follow.
        if (carry.Mode == CarryMode.Riding && carryHero == hero && carry.Peer is { } carrierId)
        {
            var carrierObj = CoopInputHelper.GetRemotePlayerBody(carrierId);
            var rb = CoopInputHelper.GetHeroBody(hero);
            if (!carryEnabled || carrierObj == null || rb == null)
            {
                EndCarry("fixed-unavailable");
                return;
            }
            float facing = -Mathf.Sign(carrierObj.transform.lossyScale.x);
            if (facing == 0f) facing = 1f;
            Vector2 targetPos = (Vector2)carrierObj.transform.position + new Vector2(-facing * 0.40f, -0.10f);
            Vector2 current = rb.position;
            if ((targetPos - current).sqrMagnitude > CarrySessionState.BreakDistance * CarrySessionState.BreakDistance)
            {
                EndCarry("fixed-breakDist");
                return;
            }
            carryVelocity = (targetPos - current) / Mathf.Max(0.0001f, Time.fixedDeltaTime);
            rb.MovePosition(targetPos);
        }
    }

    // --- TETHER ---

    private void TickTether(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, bool enabled, bool carryEnabled, float now)
    {
        bool coopHeld = CoopInputHelper.IsCoopHeld(settings);
        if (!coopHeld) waitForCoopRelease = false;

        ushort? incomingOfferFrom = enabled && tether.Mode == TetherMode.Idle && !carry.Peer.HasValue
            ? FindIncomingTetherOffer(hero, peers, now)
            : null;

        if (!enabled || (tether.Mode == TetherMode.Idle && !coopHeld && !incomingOfferFrom.HasValue) || !CanKeepTether(hero))
        {
            if (tether.Mode != TetherMode.Idle) StopTether(reason: "not-keepable");
            return;
        }

        // Active tether session maintenance.
        if (tether.Peer is { } partnerId)
        {
            if (CoopInputHelper.IsJumpPressed() || CoopInputHelper.WasCoopPressed(settings) || CoopInputHelper.IsAttackPressed())
            {
                StopTether(reason: "input-cancel");
                return;
            }

            if (tether.Mode is TetherMode.Offer or TetherMode.Anchor)
            {
                var anchorRb = CoopInputHelper.GetHeroBody(hero);
                if (anchorRb == null || !hero.cState.onGround || !hero.CheckTouchingGround() ||
                    (anchorRb.position - tetherOrigin).sqrMagnitude > 0.12f ||
                    !TryGetLiveTetherPeer(partnerId, now, out var targetObj, out var reply))
                {
                    StopTether(reason: "anchor-moved-or-lost");
                    return;
                }

                if (tether.Mode == TetherMode.Offer)
                {
                    if (!tether.Grant(partnerId, reply))
                    {
                        if (!reply.IsIdle && reply.PartnerId != partnerId) StopTether(reason: "offer-conflict");
                        else if (Time.time - tetherAnchorStartedAt > 1.8f) StopTether(reason: "offer-timeout");
                        return;
                    }
                    tetherAnchorStartedAt = Time.time;
                    requestImmediatePulse();
                    log($"[coop-actions] tether.anchor target={partnerId}");
                }

                // Check seamless catch into carry on arrival.
                if (reply.IsIdle && carryEnabled && CanKeepCarry(hero) &&
                    network.TryGetPeerState(partnerId, now, out var peerState) &&
                    tether.CanCatchIntoCarry(partnerId, peerState.Pulse.Carry))
                {
                    Vector2 offset = (Vector2)targetObj.transform.position - anchorRb.position;
                    if (offset.sqrMagnitude <= CarrySessionState.Reach * CarrySessionState.Reach &&
                        CoopInputHelper.HasClearLineOfSight(hero.transform, targetObj.transform.position, targetObj.transform) &&
                        carry.CatchFromPull(tether, partnerId, peerState.Pulse.Carry))
                    {
                        StopTether(stopMotion: true, reason: "caught-into-carry");
                        BeginCarryOwner(hero);
                        requestImmediatePulse();
                        log($"[coop-actions] carry.caughtFromTether rider={partnerId}");
                        return;
                    }
                }

                if (!tether.Matches(partnerId, reply))
                {
                    StopTether(reason: "peer-ended");
                }
                return;
            }

            // Rider side: Request -> wait WindupSeconds -> Pull.
            if (!TryGetLiveTetherPeer(partnerId, now, out var anchorObj, out var anchorSignal))
            {
                StopTether(reason: "anchor-lost");
                return;
            }
            if (tether.Mode == TetherMode.Request && anchorSignal.Mode == TetherMode.Anchor &&
                Time.time - tetherAnchorStartedAt >= TetherMotionCurve.WindupSeconds)
            {
                if (!tether.BeginPull(partnerId, anchorSignal))
                {
                    StopTether(reason: "beginPull-fail");
                    return;
                }
                tetherPullStartedAt = Time.time;
                tetherOrigin = anchorObj.transform.position;
                var riderRb = CoopInputHelper.GetHeroBody(hero);
                Vector2 riderStart = riderRb != null ? riderRb.position : (Vector2)hero.transform.position;
                tetherRoute = new TetherRouteStepper(
                    new NumVec2(riderStart.x, riderStart.y),
                    new NumVec2(tetherOrigin.x, tetherOrigin.y));
                requestImmediatePulse();
                log($"[coop-actions] tether.pull anchor={partnerId}");
            }
            return;
        }

        // Idle: initiate Offer on Coop + Up (stationary grounded), OR auto-accept incoming Offer (v0.7.6 single-initiator!).
        if (waitForCoopRelease || CoopInputHelper.IsCastHeld() || CoopInputHelper.IsAttackHeld() || CoopInputHelper.IsJumpPressed())
            return;

        var idleRb = CoopInputHelper.GetHeroBody(hero);
        if (coopHeld && idleRb != null && hero.cState.onGround && hero.CheckTouchingGround() &&
            Mathf.Abs(idleRb.linearVelocity.x) < 0.25f &&
            CoopInputHelper.IsUpHeld() && !CoopInputHelper.IsDownHeld())
        {
            waitForCoopRelease = true;
            if (FindTetherTarget(hero, peers, now) is not { } targetId) return;
            tetherOrigin = idleRb.position;
            tetherAnchorStartedAt = Time.time;
            tether.Offer(targetId, NextNonZeroToken());
            TrackTetherHero(hero);
            requestImmediatePulse();
            log($"[coop-actions] tether.offer target={targetId}");
            return;
        }

        if (incomingOfferFrom is { } anchorId &&
            TryGetLiveTetherPeer(anchorId, now, out _, out var offerSignal) &&
            tether.Accept(anchorId, offerSignal, NextNonZeroToken()))
        {
            tetherAnchorStartedAt = Time.time;
            TrackTetherHero(hero);
            requestImmediatePulse();
            log($"[coop-actions] tether.accept anchor={anchorId}");
        }
    }

    private ushort? FindTetherTarget(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, float now)
    {
        var room = SilkConnectApi.Room;
        if (room == null) return null;
        var selector = new TetherTargetSelector();
        for (int i = 0; i < peers.Count; i++)
        {
            ushort id = peers[i].PlayerId;
            if (!network.IsPeerInteractive(id) || SilkConnectApi.Rescue?.IsPeerDown(id) == true) continue;
            if (network.TryGetPeerState(id, now, out var state) &&
                (!state.Pulse.Tether.IsIdle || !state.Pulse.Carry.IsIdle))
                continue;
            var avatar = CoopInputHelper.GetRemotePlayerBody(id);
            if (avatar == null) continue;
            var rb = CoopInputHelper.GetHeroBody(hero);
            Vector2 heroPos = rb != null ? rb.position : (Vector2)hero.transform.position;
            Vector2 delta = (Vector2)avatar.transform.position - heroPos;
            selector.Consider(id, delta.x, delta.y, hero.cState.facingRight);
        }
        return selector.Id;
    }

    private ushort? FindIncomingTetherOffer(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, float now)
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return null;
        var selector = new TetherTargetSelector();
        for (int i = 0; i < peers.Count; i++)
        {
            ushort id = peers[i].PlayerId;
            if (!network.TryGetPeerState(id, now, out var state)) continue;
            if (state.Pulse.Tether.Mode != TetherMode.Offer || state.Pulse.Tether.PartnerId != localId) continue;
            var avatar = CoopInputHelper.GetRemotePlayerBody(id);
            if (avatar == null) continue;
            Vector2 delta = (Vector2)(avatar.transform.position - hero.transform.position);
            selector.Consider(id, delta.x, delta.y, hero.cState.facingRight);
        }
        return selector.Id;
    }

    private bool TryGetLiveTetherPeer(ushort peerId, float now, out GameObject avatar, out TetherSignal signal)
    {
        signal = default;
        avatar = null!;
        var room = SilkConnectApi.Room;
        if (room == null || !network.IsPeerInteractive(peerId) || SilkConnectApi.Rescue?.IsPeerDown(peerId) == true)
            return false;
        var obj = CoopInputHelper.GetRemotePlayerBody(peerId);
        if (obj == null) return false;
        avatar = obj;
        if (network.TryGetPeerState(peerId, now, out var state, TetherSessionState.LeaseSeconds))
            signal = state.Pulse.Tether;
        return true;
    }

    private bool CanKeepTether(HeroController hero) =>
        CoopInputHelper.IsFreeForPairAction(hero) &&
        (tetherHero == null || (tetherHero == hero && PlayerData.instance != null &&
            tetherStartHealth == PlayerData.instance.health + PlayerData.instance.healthBlue));

    private void TrackTetherHero(HeroController hero)
    {
        if (tetherHero != null) tetherHero.OnTakenDamage -= OnTetherHeroDamaged;
        tetherHero = hero;
        tetherStartHealth = PlayerData.instance != null ? PlayerData.instance.health + PlayerData.instance.healthBlue : 0;
        hero.OnTakenDamage += OnTetherHeroDamaged;
    }

    private void OnTetherHeroDamaged() => StopTether(stopMotion: false);

    private void StopTether(bool stopMotion = true, string reason = "")
    {
        if (tether.Mode == TetherMode.Idle && tetherHero == null) return;
        var prevMode = tether.Mode;
        if (tetherHero != null)
        {
            tetherHero.OnTakenDamage -= OnTetherHeroDamaged;
            var rb = CoopInputHelper.GetHeroBody(tetherHero);
            if (stopMotion && tetherVelocity != Vector2.zero && rb != null &&
                !tetherHero.controlReqlinquished && !tetherHero.cState.recoiling &&
                (rb.linearVelocity - tetherVelocity).sqrMagnitude < 0.35f)
            {
                rb.linearVelocity = Vector2.zero;
            }
            tetherHero = null;
        }
        tetherVelocity = Vector2.zero;
        tetherRoute = default;
        tether.Clear();
        tetherVisual.Clear();
        waitForCoopRelease = true;
        requestImmediatePulse();
        if (prevMode != TetherMode.Idle)
            log($"[coop-actions] tether.stop prev={prevMode} reason={reason}");
    }

    // --- CARRY ---

    private void TickCarry(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, bool enabled, bool bracing, float now)
    {
        if (carry.Throwing)
        {
            carryVisual.TickThrow();
            if (!enabled || carryHero != hero || carry.Peer is not { } thrownId ||
                !TryGetCarryPeer(hero, thrownId, now, out _, out var thrownSignal, out _))
            {
                EndCarry("throw-peerLost");
                return;
            }
            if (!carry.Advance(thrownId, thrownSignal, now))
                EndCarry("throw-done");
            return;
        }

        if (carryVisual.IsThrowing) carryVisual.TickThrow();

        bool safe = enabled && tether.Mode == TetherMode.Idle && CanKeepCarry(hero);
        bool ready = safe && !carry.Peer.HasValue && !bracing &&
            hero.cState.onGround && !hero.cState.jumping && !hero.cState.dashing && !hero.cState.mantling &&
            !CoopInputHelper.IsJumpPressed();
        bool grabbable = ready && now >= grabbableAfter;
        if (LocalCarryReady != grabbable)
        {
            LocalCarryReady = grabbable;
            requestImmediatePulse();
        }

        if (!safe || (!carry.Peer.HasValue && !ready))
        {
            if (carry.Peer.HasValue) EndCarry("unsafe");
            carryTap = null;
            return;
        }

        if (carry.Peer is { } activePeer)
        {
            TickCarryPair(hero, activePeer, now);
            return;
        }

        // Check incoming grab directed at us.
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return;

        var incomingGrabs = new CoopTargetSelector();
        var nearbyTargets = new CoopTargetSelector();
        for (int i = 0; i < peers.Count; i++)
        {
            ushort id = peers[i].PlayerId;
            if (!TryGetCarryPeer(hero, id, now, out var body, out var sig, out bool peerGrabbable)) continue;
            Vector2 delta = (Vector2)(body.transform.position - hero.transform.position);
            if (sig.Mode == CarryMode.Grab && sig.PartnerId == localId && grabbable)
                incomingGrabs.Consider(id, delta.x, delta.y, hero.cState.facingRight, CarrySessionState.Reach);
            else if (sig.IsIdle && peerGrabbable)
                nearbyTargets.Consider(id, delta.x, delta.y, hero.cState.facingRight, CarrySessionState.Reach);
        }

        if (incomingGrabs.Id is { } carrierId && !EscapePressed() &&
            !CoopInputHelper.IsAttackHeld() && !CoopInputHelper.IsCastHeld() &&
            TryGetCarryPeer(hero, carrierId, now, out _, out var grabSig, out _) &&
            carry.Ride(carrierId, grabSig, NextNonZeroToken(), now, FindDartSilkAction(hero) != null))
        {
            BeginRide(hero);
            requestImmediatePulse();
            log($"[coop-actions] carry.riding carrier={carrierId}");
            return;
        }

        if (CoopInputHelper.IsDownHeld() || CoopInputHelper.IsUpHeld() ||
            CoopInputHelper.IsCastHeld() || CoopInputHelper.IsAttackHeld() ||
            waitForCoopRelease || nearbyTargets.Id is not { } grabTarget)
        {
            carryTap = null;
            return;
        }

        if (CoopInputHelper.WasCoopPressed(settings)) carryTap = (grabTarget, now);
        if (carryTap is not { } tap) return;
        if (now - tap.PressedAt > 0.35f || tap.TargetId != grabTarget)
        {
            carryTap = null;
            return;
        }
        if (!CoopInputHelper.IsCoopHeld(settings) && carry.Grab(grabTarget, NextNonZeroToken(), now))
        {
            carryTap = null;
            BeginCarryOwner(hero);
            requestImmediatePulse();
            log($"[coop-actions] carry.grab target={grabTarget}");
        }
    }

    private void TickCarryPair(HeroController hero, ushort peerId, float now)
    {
        if (carryHero != hero || PlayerData.instance == null ||
            carryStartHealth != PlayerData.instance.health + PlayerData.instance.healthBlue)
        {
            EndCarry("hero-or-hp");
            return;
        }

        if (carry.Mode == CarryMode.Riding && EscapePressed())
        {
            EndCarry("escape");
            return;
        }

        if (network.TryGetPeerState(peerId, now, out var peerState) &&
            carry.AwaitingCatch(peerId, peerState.Pulse.Tether, now))
            return;

        if (!TryGetCarryPeer(hero, peerId, now, out _, out var partnerSig, out _))
        {
            EndCarry("peer-lost");
            return;
        }

        int throwDir = carry.TakeThrowDirection(peerId, partnerSig);
        if (throwDir != 0)
        {
            LaunchRider(hero, peerId, partnerSig, throwDir, now);
            return;
        }

        var prevMode = carry.Mode;
        if (!carry.Advance(peerId, partnerSig, now))
        {
            EndCarry($"advance-fail:{prevMode}/{partnerSig.Mode}");
            return;
        }

        if (prevMode != CarryMode.Riding && CoopInputHelper.WasCoopPressed(settings))
            carry.RequestThrow(hero.cState.facingRight, now);

        if (carry.Mode != prevMode) requestImmediatePulse();

        if (carry.Throwing)
        {
            carry.FundSharpDartThrow(peerId, partnerSig, SpendThrowSilk);
            carryVisual.BeginThrow(hero.gameObject, carry.Signal.ThrowDirection);
            CoopInputHelper.SpawnSmallSilkBurst(hero.transform.position + Vector3.down * 0.55f);
            requestImmediatePulse();
            log($"[coop-actions] carry.throw rider={peerId} dir={carry.Signal.ThrowDirection} dart={carry.Signal.SharpDart}");
        }
    }

    private void LaunchRider(HeroController hero, ushort carrierId, CarrySignal sig, int dir, float now)
    {
        EndCarry();
        grabbableAfter = now + CarrySessionState.LeaseSeconds;
        if (dir > 0) hero.FaceRight();
        else hero.FaceLeft();
        CoopInputHelper.SpawnSmallSilkBurst(hero.transform.position + Vector3.down * 0.55f);

        if (sig.SharpDart)
        {
            if (TryCastFreeSharpDart(hero))
            {
                log($"[coop-actions] carry.launchedSharpDart carrier={carrierId} dir={dir}");
                return;
            }
            network.SendDartDeclined(new CoopDartDeclinedMessage(0, carrierId, sig.PairToken));
        }

        float speed = 18f * dir;
        var launchRb = CoopInputHelper.GetHeroBody(hero);
        if (launchRb != null) launchRb.linearVelocity = new Vector2(speed, 15.5f);
        hero.AddExtraAirMoveVelocity(new HeroController.DecayingVelocity
        {
            Velocity = new Vector2(speed, 0f),
            Decay = 4f,
            SkipBehaviour = HeroController.DecayingVelocity.SkipBehaviours.WhileMovingBackward,
            CancelOnTurn = true
        });
        log($"[coop-actions] carry.launched carrier={carrierId} dir={dir}");
    }

    private void BeginCarryOwner(HeroController hero)
    {
        if (carryHero != null) carryHero.OnTakenDamage -= OnCarryHeroDamaged;
        carryHero = hero;
        carryStartHealth = PlayerData.instance != null ? PlayerData.instance.health + PlayerData.instance.healthBlue : 0;
        hero.OnTakenDamage += OnCarryHeroDamaged;
    }

    private void BeginRide(HeroController hero)
    {
        BeginCarryOwner(hero);
        hero.ResetInputQueues();
        hero.AddInputBlocker(carry);
    }

    private void OnCarryHeroDamaged() => EndCarry("damaged");

    private void EndCarry(string reason = "")
    {
        carryTap = null;
        var prevMode = carry.Mode;
        bool wasRiding = prevMode == CarryMode.Riding;
        if (carryHero != null)
        {
            carryHero.OnTakenDamage -= OnCarryHeroDamaged;
            carryHero.RemoveInputBlocker(carry);
            var rb = CoopInputHelper.GetHeroBody(carryHero);
            if (carryVelocity != Vector2.zero && rb != null &&
                !carryHero.controlReqlinquished && !carryHero.cState.recoiling &&
                (rb.linearVelocity - carryVelocity).sqrMagnitude < 0.35f)
            {
                rb.linearVelocity = Vector2.zero;
            }
            carryHero = null;
        }
        carryVelocity = Vector2.zero;
        if (wasRiding) grabbableAfter = Time.unscaledTime + CarrySessionState.LeaseSeconds;
        carry.Clear();
        if (!carryVisual.IsThrowing) carryVisual.Clear();
        requestImmediatePulse();
        if (prevMode != CarryMode.Idle)
            log($"[coop-actions] carry.end prev={prevMode} reason={reason}");
    }

    private bool TryGetCarryPeer(HeroController hero, ushort peerId, float now, out GameObject body, out CarrySignal signal, out bool peerGrabbable)
    {
        body = null!;
        signal = default;
        peerGrabbable = false;
        var room = SilkConnectApi.Room;
        if (room == null || !network.TryGetPeerState(peerId, now, out var state, 1.0f)) return false;
        if (SilkConnectApi.Rescue?.IsPeerDown(peerId) == true) return false;
        var obj = CoopInputHelper.GetRemotePlayerBody(peerId);
        if (obj == null) return false;
        body = obj;
        signal = state.Pulse.Carry;
        peerGrabbable = (state.Pulse.Flags & CoopPeerStateFlags.CarryReady) != 0;
        if (signal.IsIdle && !peerGrabbable) return false;

        bool linked = carry.Linked || (carry.Mode == CarryMode.Grab && signal.Mode == CarryMode.Riding);
        float maxDist = linked ? CarrySessionState.BreakDistance : CarrySessionState.Reach;
        Vector2 delta = (Vector2)(body.transform.position - hero.transform.position);
        if (delta.sqrMagnitude > maxDist * maxDist) return false;
        return linked || CoopInputHelper.HasClearLineOfSight(hero.transform, body.transform.position, body.transform);
    }

    private bool CanKeepCarry(HeroController hero)
    {
        bool riding = carry.Mode == CarryMode.Riding;
        if (riding) hero.RemoveInputBlocker(carry);
        try
        {
            return CoopInputHelper.IsFreeForPairAction(hero, allowRunning: true) &&
                   !CoopInputHelper.IsAttackPressed();
        }
        finally
        {
            if (riding) hero.AddInputBlocker(carry);
        }
    }

    private bool EscapePressed() => CoopInputHelper.WasCoopPressed(settings) || CoopInputHelper.IsJumpPressed();

    private int SpendThrowSilk()
    {
        var data = PlayerData.instance;
        if (carryHero == null || data == null || data.disableSilkAbilities || data.IsAnyCursed || carryHero.cState.isMaggoted)
            return 0;
        int cost = data.SilkSkillCost;
        int before = data.silk;
        if (cost <= 0 || before < cost) return 0;
        carryHero.TakeSilk(cost, SilkSpool.SilkTakeSource.ActiveUse);
        return Math.Max(0, before - data.silk);
    }

    private void OnDartDeclined(CoopDartDeclinedMessage msg)
    {
        int refund = carry.ConsumeDeclinedDartRefund(msg.RiderId, msg.PairToken);
        if (refund > 0 && HeroController.UnsafeInstance is { } hero && !hero.cState.dead)
        {
            hero.AddSilk(refund, true);
            log($"[coop-actions] carry.dartRefunded rider={msg.RiderId} silk={refund}");
        }
    }

    private static TakeSilk? FindDartSilkAction(HeroController hero)
    {
        var fsm = hero.silkSpecialFSM;
        if (fsm == null || !fsm.isActiveAndEnabled) return null;
        var begin = fsm.Fsm?.GetState("Silk Charge Begin");
        if (begin == null || fsm.Fsm?.GetState("Silk Charge Start") == null || fsm.Fsm?.GetState("Silk Charge") == null)
            return null;
        TakeSilk? payment = null;
        foreach (var action in begin.Actions)
        {
            if (!action.Enabled || action is not TakeSilk take) continue;
            if (payment != null) return null;
            payment = take;
        }
        return payment;
    }

    private static bool TryCastFreeSharpDart(HeroController hero)
    {
        var payment = FindDartSilkAction(hero);
        if (payment == null || hero.silkSpecialFSM == null || hero.silkSpecialFSM.ActiveStateName != "Idle" ||
            !hero.CanDoSpecial() || hero.cState.isMaggoted || hero.cState.wallSliding || hero.cState.wallScrambling ||
            PlayerData.instance is not { disableSilkAbilities: false, IsAnyCursed: false })
            return false;
        if (hero.silkSpecialFSM.FsmVariables.FindFsmFloat("Silk Charge Cooldown") is { } cd && cd.Value > Time.time)
            return false;

        payment.Enabled = false;
        try
        {
            hero.silkSpecialFSM.SendEvent("SILK CHARGE");
            return hero.cState.GetState("isUsingSilkSkill");
        }
        finally
        {
            payment.Enabled = true;
        }
    }

    private void DrawVisuals(HeroController hero, bool tetherEnabled, bool carryEnabled)
    {
        var room = SilkConnectApi.Room;
        if (tetherEnabled && tether.Peer is { } tetherPeer && CoopInputHelper.GetRemotePlayerBody(tetherPeer) is { } peerObj)
        {
            bool isAnchor = tether.Mode is TetherMode.Offer or TetherMode.Anchor;
            GameObject anchor = isAnchor ? hero.gameObject : peerObj;
            GameObject rider = isAnchor ? peerObj : hero.gameObject;
            bool pulling = tether.Mode == TetherMode.Pull ||
                (tether.Mode == TetherMode.Anchor &&
                 network.TryGetPeerState(tetherPeer, Time.unscaledTime, out var st) &&
                 st.Pulse.Tether.Mode == TetherMode.Pull);
            tetherVisual.Draw(anchor, rider, pulling, Time.time - tetherAnchorStartedAt);
        }
        else
        {
            tetherVisual.Clear();
        }

        if (carryEnabled && carry.Linked && carry.Peer is { } carryPeer && CoopInputHelper.GetRemotePlayerBody(carryPeer) is { } other)
        {
            if (carry.Mode == CarryMode.Carrying) carryVisual.DrawCarrying(hero.gameObject, other);
            else if (carry.Mode == CarryMode.Riding) carryVisual.DrawCarrying(other, hero.gameObject);
        }
        else if (!carryVisual.IsThrowing)
        {
            carryVisual.Clear();
        }
    }

    private static uint NextNonZeroToken()
    {
        uint v = (uint)Guid.NewGuid().GetHashCode();
        return v == 0 ? 1u : v;
    }

    internal void Clear()
    {
        StopTether(stopMotion: true);
        EndCarry();
        carryVisual.Clear();
        LocalCarryReady = false;
        LocalCanSharpDart = false;
        waitForCoopRelease = false;
    }
}

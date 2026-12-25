// Phase 2 #1: Cross Silk (交叉丝线) + Wing-Bind Slam & Aerial Pogo Follow-up (缠翅坠地 & 下劈追击).
// - Press Coop + Attack to link automatically with the nearest interactive same-scene peer; press Coop again to cut.
// - Combat-authority-only touch damage (5 dmg, 0.65s cooldown) via SilkConnectApi.Combat.TryApplyCoopDamage.
// - Eligible non-boss flying enemies are snared (max 3 per 0.2s sweep), hovered 0.4s, slammed to safe solid ground
//   (5 / 10 / 20 dmg + 2u / 3u 50% non-boss shockwave), and held 1.2s before 3.0s immunity.
// - Downstriking a hovered flyer triggers Pogo Follow-up: BounceHigh() + instant plunge (2x dmg, 4u shockwave, 2.0s hold).
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.CrossSilk.cs, CoopSave.SilkSnare.cs, CoopSave.SilkImpact.cs
// Copyright (c) JadeWithinInk & SSMP contributors. Adapted for SilkConnect's combat authority.

using System;
using System.Collections.Generic;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class CrossSilkController : IDisposable
{
    private static CrossSilkController? active;

    private sealed class ActiveTrap
    {
        internal readonly uint SnareId;
        internal readonly uint LinkToken;
        internal readonly HealthManager? Victim;
        internal readonly SilkFlyerPrisoner? Prisoner;
        internal readonly string EnemyName;
        internal readonly string EnemyPath;
        internal readonly Vector2 Start;
        internal readonly Vector2 Landing;
        internal readonly Vector2 Left;
        internal readonly Vector2 Right;
        internal readonly float Started;
        internal readonly SilkFallTimeline Fall;
        internal readonly Vector2 Foot;
        internal readonly float Radius;
        internal readonly SilkSnareVisual View = new();
        internal readonly bool IsAuthorityOwned;
        internal bool Released;
        internal bool Ended;

        internal float Age => Time.time - Started;

        internal ActiveTrap(
            uint snareId,
            uint linkToken,
            HealthManager? victim,
            SilkFlyerPrisoner? prisoner,
            string enemyPath,
            Vector2 start,
            Vector2 landing,
            Vector2 left,
            Vector2 right,
            float started,
            bool isAuthorityOwned)
        {
            SnareId = snareId;
            LinkToken = linkToken;
            Victim = victim;
            Prisoner = prisoner;
            EnemyName = victim != null ? victim.name : "?";
            EnemyPath = enemyPath;
            Start = start;
            Landing = landing;
            Left = left;
            Right = right;
            Started = started;
            IsAuthorityOwned = isAuthorityOwned;
            Fall = new SilkFallTimeline(Mathf.Max(0.05f, start.y - landing.y));
            Foot = prisoner != null ? prisoner.Foot : landing;
            float r = 0.65f;
            if (victim != null && victim.TryGetComponent<Collider2D>(out var col))
                r = Mathf.Max(col.bounds.extents.x, col.bounds.extents.y);
            Radius = r;
        }

        internal bool Step(Action<ActiveTrap, string>? onReleased)
        {
            float age = Age;
            float floor = age - Fall.Touchdown;
            if (Ended) return false;
            if (IsAuthorityOwned)
            {
                if (Victim == null || !Victim.isActiveAndEnabled || Victim.isDead || Victim.hp <= 0)
                {
                    if (!Released) { Release(); onReleased?.Invoke(this, "dead"); }
                    return false;
                }
                if (floor >= Fall.Hold && !Released)
                {
                    Release();
                    onReleased?.Invoke(this, "hold");
                }
            }

            Vector2 pos = Start;
            pos.x += 0.045f * Mathf.Sin(age * 30.6f);
            pos.y -= Fall.Drop(age);
            float tilt = (16f + 9f * Mathf.Sin(age * 22.8f)) *
                Mathf.SmoothStep(0f, 1f, (age + SilkSnareRules.SweepWindow) / SilkSnareRules.Windup);

            if (IsAuthorityOwned && !Released && Prisoner != null && !Prisoner.Move(pos, tilt))
                return false;
            if (floor >= Fall.Hold + 0.35f)
                return false;

            float z = Victim != null ? Victim.transform.position.z : 0f;
            try
            {
                View.Draw(new Vector3(pos.x, pos.y, z), Left, Right, age, Fall, Radius);
            }
            catch { }
            return true;
        }

        internal void Release()
        {
            if (Released) return;
            Released = true;
            Prisoner?.Release();
        }

        internal void Clear()
        {
            Ended = true;
            Release();
            View.Clear();
        }
    }

    private readonly CoopActionsNetwork network;
    private readonly CoopActionsSettings settings;
    private readonly Action markPulseDirty;
    private readonly Action<string> log;
    private readonly Harmony harmony = new("org.silkconnect.coopactions.crosssilk");

    private readonly CrossSilkSessionState session = new();
    private readonly Dictionary<uint, SilkContactCooldown> contactsByLink = new();
    private readonly SilkSnareSweepLedger sweepLedger = new();
    private readonly CrossSilkVisual ownVisual = new();
    private readonly Dictionary<uint, CrossSilkVisual> observedVisuals = new();
    private readonly List<uint> staleObservedKeys = new(8);
    private readonly List<Collider2D> overlapEnemies = new(24);
    private readonly List<RaycastHit2D> waveHits = new(16);
    private readonly HashSet<HealthManager> waveTargets = new();

    private readonly List<ActiveTrap> traps = new(8);
    private readonly Dictionary<int, float> snareImmunityByInstance = new();
    private readonly List<int> expiredImmunity = new(8);
    private readonly List<SilkImpactVisual> impacts = new(8);

    private uint nextSnareId;
    private float silkBounceUntil;
    private float nextImpactShake;

    internal CrossSilkSignal LocalSignal => session.Signal;
    internal ushort? LinkedPeerId => session.PeerId;
    internal bool IsActiveOrOffering => session.PeerId.HasValue;
    internal bool IsJoined => session.Joined && !session.Suspended;
    internal int ActiveSnareCount => traps.Count;
    internal Func<ushort, ushort, bool>? IsSuppressedByWeb;

    internal uint GuardLinkToken(ushort peerId) => session.GuardLinkToken(peerId);

    internal bool TryGetLiveLinkPartner(ushort peerId, float now, out ushort partnerId, out uint linkToken)
    {
        partnerId = ushort.MaxValue;
        linkToken = 0;
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return false;

        if (peerId == localId)
        {
            if (session.Joined && !session.Suspended && session.PeerId is { } ownPartner)
            {
                uint tok = session.Signal.CanonicalLinkToken;
                if (tok != 0)
                {
                    partnerId = ownPartner;
                    linkToken = tok;
                    return true;
                }
            }
            return false;
        }

        if (!network.TryGetPeerState(peerId, now, out var stateA, CrossSilkSessionState.LeaseSeconds))
            return false;
        var sigA = stateA.Pulse.CrossSilk;
        if (!sigA.IsLive) return false;

        ushort other = sigA.PartnerId;
        uint canonical = sigA.CanonicalLinkToken;
        if (canonical == 0) return false;

        if (other == localId)
        {
            if (session.Joined && !session.Suspended && session.PeerId == peerId &&
                sigA.MatchesRemoteLive(peerId, localId, session.Signal))
            {
                partnerId = localId;
                linkToken = canonical;
                return true;
            }
            return false;
        }

        if (network.TryGetPeerState(other, now, out var stateB, CrossSilkSessionState.LeaseSeconds) &&
            sigA.MatchesRemoteLive(peerId, other, stateB.Pulse.CrossSilk))
        {
            partnerId = other;
            linkToken = canonical;
            return true;
        }
        return false;
    }

    internal void TryExternalSnareCapture(HealthManager enemy, uint linkToken, Vector2 left, Vector2 right, bool isWeb) =>
        TryCaptureAuthorityFlyer(enemy, linkToken, left, right, isWeb);

    internal CrossSilkController(
        CoopActionsNetwork network,
        CoopActionsSettings settings,
        Action markPulseDirty,
        Action<string> log)
    {
        this.network = network;
        this.settings = settings;
        this.markPulseDirty = markPulseDirty;
        this.log = log;
        active = this;

        network.CrossSilkHitReceived += OnCrossSilkHitFx;
        network.SilkSnareReceived += OnSilkSnareEvent;

        var hitMethod = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.Hit), new[] { typeof(HitInstance) });
        if (hitMethod != null)
        {
            harmony.Patch(hitMethod,
                postfix: new HarmonyMethod(typeof(CrossSilkController), nameof(AfterEnemyHit)));
        }
    }

    internal void Tick(
        HeroController hero,
        IReadOnlyList<SilkPeerSnapshot> peers,
        bool enabled,
        bool blockedByPairAction,
        float now)
    {
        TickSnareTrapsAndImpacts(enabled, hero);

        bool busy = session.PeerId.HasValue;
        bool playing = CoopInputHelper.IsGameplayActive(hero);
        bool alive = !hero.cState.dead && PlayerData.instance is { health: > 0 } &&
            SilkConnectApi.Rescue?.IsLocalDown != true;

        if (!enabled || blockedByPairAction || !alive)
        {
            if (busy) StopLink(enabled ? "player unavailable" : "disabled");
            ClearObservedVisuals();
            return;
        }

        bool acceptsInput = playing && SilkConnectApi.Players?.IsLocalGameplayActionable() == true &&
            !CoopInputHelper.IsUiBlocking() && !hero.IsInputBlocked();
        if (busy && session.CutPressed(acceptsInput, CoopInputHelper.IsCoopHeld(settings), CoopInputHelper.WasCoopPressed(settings)))
        {
            StopLink("manual");
        }
        else
        {
            AdvanceLocalLink(hero, peers, playing, acceptsInput, now);
        }

        // Render & evaluate peer-to-peer observed links (and run authority damage checks for ALL joined links in room).
        TickAllJoinedLinks(hero, peers, playing, now);
    }

    private void AdvanceLocalLink(
        HeroController hero,
        IReadOnlyList<SilkPeerSnapshot> peers,
        bool playing,
        bool acceptsInput,
        float now)
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return;

        var beforeSignal = session.Signal;
        bool beforeJoined = session.Joined;
        ushort? peer = session.PeerId;

        if (!peer.HasValue)
        {
            if (!playing) return;
            bool startPressed = acceptsInput && CoopInputHelper.IsCoopHeld(settings) && CoopInputHelper.IsAttackPressed();
            peer = FindTarget(localId, hero, peers, now, startPressed, out bool isIncomingOffer);
            if (!peer.HasValue) return;
            if (!isIncomingOffer)
            {
                session.Offer(peer.Value, NextNonZeroToken(), answering: false);
                log($"[coop-actions] cross-silk.offer target={peer.Value}");
            }
        }

        ushort partnerId = peer.Value;
        var partnerAvatar = CoopInputHelper.GetRemotePlayerBody(partnerId);
        if (partnerAvatar == null || SilkConnectApi.Rescue?.IsPeerDown(partnerId) == true)
        {
            StopLink("partner unavailable");
            return;
        }

        bool hasState = network.TryGetPeerState(partnerId, now, out var state, maxAge: 2.0f);
        if (hasState && (!state.Pulse.Tether.IsIdle || !state.Pulse.Carry.IsIdle))
        {
            StopLink("partner busy");
            return;
        }

        var remoteSignal = hasState ? state.Pulse.CrossSilk : CrossSilkSignal.Idle;
        float sampleAge = hasState ? Mathf.Max(0f, now - state.ReceivedAt) : 0f;

        if (!session.Advance(localId, partnerId, remoteSignal, sampleAge, NextNonZeroToken))
        {
            StopLink("partner ended or changed");
            return;
        }

        if (beforeSignal != session.Signal || beforeJoined != session.Joined)
        {
            markPulseDirty();
            if (!beforeJoined && session.Joined)
                log($"[coop-actions] cross-silk.joined peer={partnerId} link={session.Signal.CanonicalLinkToken}");
        }

        if (!playing || session.Suspended || IsSuppressedByWeb?.Invoke(localId, partnerId) == true)
        {
            ownVisual.Hide();
            return;
        }

        var localOrigin = EnemySceneHelper.SilkOrigin(hero.gameObject);
        var partnerOrigin = EnemySceneHelper.SilkOrigin(partnerAvatar);
        if (session.Answering)
            ownVisual.Draw(partnerOrigin, localOrigin, partnerId, session.Joined, session.Signal.CanonicalLinkToken);
        else
            ownVisual.Draw(localOrigin, partnerOrigin, partnerId, session.Joined, session.Signal.CanonicalLinkToken);
    }

    private ushort? FindTarget(
        ushort localId,
        HeroController hero,
        IReadOnlyList<SilkPeerSnapshot> peers,
        float now,
        bool starting,
        out bool incomingOffer)
    {
        incomingOffer = false;
        var room = SilkConnectApi.Room;
        if (room == null) return null;

        var offerSelector = new CrossSilkTargetSelector();
        var startSelector = new CrossSilkTargetSelector();
        var origin = (Vector2)hero.transform.position;

        for (int i = 0; i < peers.Count; i++)
        {
            ushort id = peers[i].PlayerId;
            if (!network.IsPeerInteractive(id) || SilkConnectApi.Rescue?.IsPeerDown(id) == true) continue;
            var avatar = CoopInputHelper.GetRemotePlayerBody(id);
            if (avatar == null) continue;

            float distSq = ((Vector2)avatar.transform.position - origin).sqrMagnitude;
            if (network.TryGetPeerState(id, now, out var state, CrossSilkSessionState.LeaseSeconds))
            {
                if (!state.Pulse.Tether.IsIdle || !state.Pulse.Carry.IsIdle) continue;
                var sig = state.Pulse.CrossSilk;
                if (sig.IsOffer && sig.PartnerId == localId)
                {
                    offerSelector.Consider(id, distSq);
                    continue;
                }
                if (!sig.IsIdle) continue;
            }
            if (starting) startSelector.Consider(id, distSq);
        }

        if (offerSelector.PeerId.HasValue)
        {
            incomingOffer = true;
            return offerSelector.PeerId;
        }
        return starting ? startSelector.PeerId : null;
    }

    private void TickAllJoinedLinks(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, bool playing, float now)
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return;

        staleObservedKeys.Clear();
        foreach (var k in observedVisuals.Keys) staleObservedKeys.Add(k);

        // 1. Evaluate local joined link for combat authority touch hits.
        if (playing && session.Joined && !session.Suspended && session.PeerId is { } ownPeer &&
            IsSuppressedByWeb?.Invoke(localId, ownPeer) != true)
        {
            var partner = CoopInputHelper.GetRemotePlayerBody(ownPeer);
            if (partner != null)
            {
                uint token = session.Signal.CanonicalLinkToken;
                var a = EnemySceneHelper.SilkHand(hero.gameObject);
                var b = EnemySceneHelper.SilkHand(partner);
                EvaluateSegmentAuthorityHits(hero, token, localId, a, b, isLocalLink: true);
            }
        }

        // 2. Render and evaluate peer-to-peer links observed in the same scene.
        for (int i = 0; i < peers.Count; i++)
        {
            ushort idA = peers[i].PlayerId;
            if (!network.TryGetPeerState(idA, now, out var stateA, CrossSilkSessionState.LeaseSeconds)) continue;
            var sigA = stateA.Pulse.CrossSilk;
            if (!sigA.IsLive) continue;
            ushort idB = sigA.PartnerId;
            if (idA >= idB || idB == localId) continue;
            if (!network.TryGetPeerState(idB, now, out var stateB, CrossSilkSessionState.LeaseSeconds)) continue;
            if (!sigA.MatchesRemoteLive(idA, idB, stateB.Pulse.CrossSilk)) continue;

            var avA = CoopInputHelper.GetRemotePlayerBody(idA);
            var avB = CoopInputHelper.GetRemotePlayerBody(idB);
            if (avA == null || avB == null) continue;

            uint linkToken = sigA.CanonicalLinkToken;
            staleObservedKeys.Remove(linkToken);
            if (!observedVisuals.TryGetValue(linkToken, out var view))
                observedVisuals[linkToken] = view = new CrossSilkVisual();
            if (IsSuppressedByWeb?.Invoke(idA, idB) == true)
            {
                view.Hide();
                continue;
            }
            view.Draw(EnemySceneHelper.SilkOrigin(avA), EnemySceneHelper.SilkOrigin(avB), idB, true, linkToken);

            EvaluateSegmentAuthorityHits(hero, linkToken, sigA.IsLeader ? idA : idB,
                EnemySceneHelper.SilkHand(avA), EnemySceneHelper.SilkHand(avB), isLocalLink: false);
        }

        for (int i = 0; i < staleObservedKeys.Count; i++)
        {
            uint key = staleObservedKeys[i];
            if (observedVisuals.Remove(key, out var view)) view.Clear();
            contactsByLink.Remove(key);
        }

        foreach (var cd in contactsByLink.Values) cd.EndFrame();
    }

    private void EvaluateSegmentAuthorityHits(
        HeroController hero,
        uint linkToken,
        ushort contributorId,
        Vector3 a,
        Vector3 b,
        bool isLocalLink)
    {
        var combat = SilkConnectApi.Combat;
        if (combat == null || linkToken == 0) return;

        var delta = (Vector2)(b - a);
        float sqrLen = delta.sqrMagnitude;
        if (sqrLen <= 0.0001f || !float.IsFinite(sqrLen)) return;

        if (!contactsByLink.TryGetValue(linkToken, out var contactCooldown))
            contactsByLink[linkToken] = contactCooldown = new SilkContactCooldown();

        var filter = new ContactFilter2D { useTriggers = true };
        filter.SetLayerMask(1 << (int)PhysLayers.ENEMIES);
        overlapEnemies.Clear();
        Physics2D.OverlapBox(
            (Vector2)(a + b) * 0.5f,
            new Vector2(Mathf.Sqrt(sqrLen), 0.045f),
            Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg,
            filter,
            overlapEnemies);

        for (int i = 0; i < overlapEnemies.Count; i++)
        {
            var col = overlapEnemies[i];
            var enemy = combat.ResolvePrimaryEnemy(col);
            if (enemy == null || !combat.IsLocalAuthority(enemy)) continue;
            if (!contactCooldown.Enter(enemy.GetInstanceID(), Time.time)) continue;

            float along = Mathf.Clamp01(Vector2.Dot((Vector2)col.bounds.center - (Vector2)a, delta) / sqrLen);
            var hitPoint = Vector3.Lerp(a, b, along);
            int hpBefore = enemy.hp;
            var hit = CreateSilkHit(hero, enemy, 5, a.x);
            bool struck = combat.TryApplyCoopDamage(enemy, hit, contributorId, out int applied);
            if (!struck) continue;
            log($"[coop-actions] cross-silk.hit enemy={enemy.name} damage={applied} hp={enemy.hp} link={linkToken}");

            if (isLocalLink) ownVisual.CrossFlash(hitPoint);
            else if (observedVisuals.TryGetValue(linkToken, out var obs)) obs.CrossFlash(hitPoint);
            network.SendCrossSilkHit(new CoopCrossSilkHitMessage(0, linkToken, hitPoint.x, hitPoint.y));

            if (SilkSnareRules.CanBind(hpBefore, enemy.hp, !enemy.isDead, applied > 0))
                TryCaptureAuthorityFlyer(enemy, linkToken, a, b);
        }
        overlapEnemies.Clear();
    }

    private void TryCaptureAuthorityFlyer(HealthManager enemy, uint linkToken, Vector2 left, Vector2 right, bool isWeb = false)
    {
        int instId = enemy.GetInstanceID();
        if (snareImmunityByInstance.ContainsKey(instId)) return;
        for (int i = 0; i < traps.Count; i++)
            if (traps[i].Victim == enemy) return;

        if (!SilkFlyerPrisoner.TryFindLanding(enemy, out var landing, out string rejectReason))
        {
            if (CoopTestProbe.IsIsolatedRoomTest)
                log($"[coop-actions] silk-snare.skip enemy={enemy.name} reason={rejectReason}");
            return;
        }
        float now = Time.time;
        if (!sweepLedger.CanCapture(linkToken, instId, now)) return;

        var start = (Vector2)enemy.transform.position;
        var prisoner = SilkFlyerPrisoner.Catch(enemy, start, landing);
        if (prisoner == null) return;

        if (!sweepLedger.TryCapture(linkToken, instId, now, web: isWeb, out float sweepEnd))
        {
            prisoner.Release();
            return;
        }

        uint snareId = ++nextSnareId;
        if (snareId == 0) snareId = ++nextSnareId;
        string path = EnemySceneHelper.GetScenePath(enemy.transform);
        var trap = new ActiveTrap(snareId, linkToken, enemy, prisoner, path, start, landing, left, right, sweepEnd, isAuthorityOwned: true);
        traps.Add(trap);
        snareImmunityByInstance[instId] = trap.Started + trap.Fall.ImmuneUntil;

        float remaining = Mathf.Clamp(sweepEnd - now, 0f, SilkSnareRules.SweepWindow);
        network.SendSilkSnare(new CoopSilkSnareMessage(
            isWeb ? SilkSnareAction.WebCapture : SilkSnareAction.Capture, 0, snareId, linkToken,
            left.x, left.y, right.x, right.y,
            start.x, start.y, landing.y, trap.Fall.Depth, remaining, false, path));
        log($"[coop-actions] silk-snare.capture id={snareId} web={isWeb} enemy={enemy.name} depth={trap.Fall.Depth:F2}");
    }

    private static void AfterEnemyHit(HealthManager __instance, HitInstance __0)
    {
        if (active is not { } self || __instance == null) return;
        if (!self.network.IsActive || !self.network.EffectiveRules.CoopCrossSilk) return;
        var hero = HeroController.UnsafeInstance;
        if (hero == null || __0.AttackType != AttackTypes.Nail || !__0.IsHeroDamage) return;
        bool downward = Mathf.Abs(Mathf.DeltaAngle(__0.Direction, 270f)) < 45f ||
            hero.cState.downAttacking || hero.cState.downSpiking;
        if (!downward)
        {
            if (CoopTestProbe.IsIsolatedRoomTest && self.traps.Count > 0)
                self.log($"[coop-actions] silk-snare.pogo-miss enemy={__instance.name} reason=not-down dir={__0.Direction:F0} downAtk={hero.cState.downAttacking} downSpk={hero.cState.downSpiking}");
            return;
        }

        var primary = SilkConnectApi.Combat?.ResolvePrimaryEnemy(__instance.GetComponent<Collider2D>()) ?? __instance;
        self.TryTriggerPogoPlunge(primary);
    }

    private void TryTriggerPogoPlunge(HealthManager enemy)
    {
        ActiveTrap? match = null;
        string path = EnemySceneHelper.GetScenePath(enemy.transform);
        for (int i = 0; i < traps.Count; i++)
        {
            var t = traps[i];
            if (t.Released || t.Ended) continue;
            if (t.Victim == enemy || (!string.IsNullOrEmpty(t.EnemyPath) && t.EnemyPath == path))
            {
                match = t;
                break;
            }
        }
        if (match == null) return;
        float age = match.Age;
        if (!match.Fall.CanStrike(age, remote: !match.IsAuthorityOwned))
        {
            if (CoopTestProbe.IsIsolatedRoomTest)
                log($"[coop-actions] silk-snare.pogo-miss enemy={enemy.name} reason=window age={age:F3} touchdown={match.Fall.Touchdown:F3} plunging={match.Fall.Plunging} landed={match.Fall.Landed}");
            return;
        }

        silkBounceUntil = Time.time + 0.16f;
        float clampedAge = Mathf.Clamp(age, 0f, SilkSnareRules.Windup);
        if (match.IsAuthorityOwned)
        {
            if (ApplyPlunge(match, clampedAge))
            {
                network.SendSilkSnare(new CoopSilkSnareMessage(
                    SilkSnareAction.Plunge, 0, match.SnareId, match.LinkToken,
                    0, 0, 0, 0, 0, 0, 0, match.Fall.Depth, clampedAge, true, match.EnemyPath));
                log($"[coop-actions] silk-snare.plunge id={match.SnareId} at={clampedAge:F2}");
            }
        }
        else
        {
            network.SendSilkSnare(new CoopSilkSnareMessage(
                SilkSnareAction.PlungeRequest, 0, match.SnareId, match.LinkToken,
                0, 0, 0, 0, 0, 0, 0, match.Fall.Depth, clampedAge, true, match.EnemyPath));
        }
    }

    private bool ApplyPlunge(ActiveTrap trap, float at)
    {
        if (trap.Released || !trap.Fall.Plunge(at)) return false;
        if (trap.Victim != null)
            snareImmunityByInstance[trap.Victim.GetInstanceID()] = trap.Started + trap.Fall.ImmuneUntil;
        return true;
    }

    private void TickSnareTrapsAndImpacts(bool enabled, HeroController? hero)
    {
        TickSilkBounce(enabled, hero);

        for (int i = impacts.Count - 1; i >= 0; i--)
        {
            if (enabled && impacts[i].Draw()) continue;
            impacts[i].Clear();
            impacts.RemoveAt(i);
        }

        expiredImmunity.Clear();
        foreach (var kv in snareImmunityByInstance)
            if (Time.time >= kv.Value) expiredImmunity.Add(kv.Key);
        for (int i = 0; i < expiredImmunity.Count; i++)
            snareImmunityByInstance.Remove(expiredImmunity[i]);

        for (int i = traps.Count - 1; i >= 0; i--)
        {
            var trap = traps[i];
            if (enabled && trap.Step((releasedTrap, reason) => log($"[coop-actions] silk-snare.release id={releasedTrap.SnareId} enemy={releasedTrap.EnemyName} reason={reason}")))
            {
                if (trap.IsAuthorityOwned && !trap.Released && trap.Fall.Land(trap.Age))
                    ApplySnareLanding(trap, hero);
                continue;
            }
            if (trap.IsAuthorityOwned && !trap.Released && !trap.Fall.Landed && enabled)
            {
                network.SendSilkSnare(new CoopSilkSnareMessage(
                    SilkSnareAction.Cut, 0, trap.SnareId, trap.LinkToken,
                    0, 0, 0, 0, 0, 0, 0, trap.Fall.Depth, 0f, false, trap.EnemyPath));
            }
            trap.Clear();
            traps.RemoveAt(i);
        }
    }

    private void TickSilkBounce(bool enabled, HeroController? hero)
    {
        if (silkBounceUntil <= 0f) return;
        if (enabled && Time.time < silkBounceUntil && hero != null && !hero.controlReqlinquished &&
            !hero.cState.onGround && !hero.cState.dead && !hero.cState.recoiling && !hero.IsStunned)
        {
            if (!hero.cState.downSpikeBouncing && !hero.cState.downSpikeBouncingShort) return;
            hero.CancelDownSpikeBounces();
            hero.BounceHigh();
        }
        silkBounceUntil = 0f;
    }

    private void ApplySnareLanding(ActiveTrap trap, HeroController? hero)
    {
        var foot = trap.Foot;
        float depth = trap.Fall.Depth;
        bool plunge = trap.Fall.Plunging;
        int damage = SilkSnareRules.Damage(depth, plunge);
        var span = ShowSilkImpact(foot, depth, plunge);

        network.SendSilkSnare(new CoopSilkSnareMessage(
            SilkSnareAction.Impact, 0, trap.SnareId, trap.LinkToken,
            0, 0, 0, 0, foot.x, foot.y, foot.y, depth, 0f, plunge, trap.EnemyPath));

        var combat = SilkConnectApi.Combat;
        if (hero == null || combat == null) return;
        ushort? contributor = SilkConnectApi.Room is { } r && r.TryGetLocalPlayerId(out ushort lid) ? lid : null;

        if (trap.Victim != null && combat.IsLocalAuthority(trap.Victim))
            combat.TryApplyCoopDamage(trap.Victim, CreateSilkHit(hero, trap.Victim, damage, foot.x), contributor, out _);

        int waveHitCount = 0;
        if (span.x + span.y > 0f)
        {
            var filter = new ContactFilter2D { useTriggers = true };
            filter.SetLayerMask(1 << (int)PhysLayers.ENEMIES);
            var centre = foot + new Vector2((span.y - span.x) * 0.5f, 0.7f);
            overlapEnemies.Clear();
            Physics2D.OverlapBox(centre, new Vector2(span.x + span.y, 1.5f), 0f, filter, overlapEnemies);

            waveTargets.Clear();
            for (int i = 0; i < overlapEnemies.Count; i++)
            {
                var enemy = combat.ResolvePrimaryEnemy(overlapEnemies[i]);
                if (enemy == null || enemy == trap.Victim || !combat.IsLocalAuthority(enemy) || combat.IsBossEnemy(enemy))
                    continue;
                bool alreadySnared = false;
                for (int t = 0; t < traps.Count; t++)
                    if (traps[t].Victim == enemy) { alreadySnared = true; break; }
                if (!alreadySnared) waveTargets.Add(enemy);
            }
            overlapEnemies.Clear();

            int waveDamage = SilkSnareRules.ShockwaveDamage(depth, plunge);
            foreach (var target in waveTargets)
            {
                if (target != null && target.isActiveAndEnabled &&
                    combat.TryApplyCoopDamage(target, CreateSilkHit(hero, target, waveDamage, foot.x), contributor, out _))
                    waveHitCount++;
            }
            waveTargets.Clear();
        }
        log($"[coop-actions] silk-snare.impact id={trap.SnareId} enemy={trap.EnemyName} plunge={plunge} depth={depth:F2} dmg={damage} hp={(trap.Victim != null ? trap.Victim.hp : -1)} wave={waveHitCount}");
    }

    private Vector2 ShowSilkImpact(Vector2 foot, float depth, bool plunge)
    {
        float radius = SilkSnareRules.ShockwaveRadius(depth, plunge);
        var span = new Vector2(WaveReach(foot, Vector2.left, radius), WaveReach(foot, Vector2.right, radius));
        impacts.Add(new SilkImpactVisual(foot, span, plunge));
        if (radius >= 3f && Time.time >= nextImpactShake)
        {
            nextImpactShake = Time.time + 0.15f;
            try
            {
                var shake = GameCameras.instance?.cameraShakeFSM;
                if (shake != null && shake.ActiveStateName == "Resting")
                    shake.SendEvent("AverageShake");
            }
            catch { }
        }
        return span;
    }

    private float WaveReach(Vector2 foot, Vector2 direction, float radius)
    {
        if (radius <= 0f) return 0f;
        var start = foot + Vector2.up * 0.35f;
        waveHits.Clear();
        Physics2D.Linecast(start, start + direction * radius, new ContactFilter2D().NoFilter(), waveHits);
        for (int i = 0; i < waveHits.Count; i++)
        {
            var c = waveHits[i].collider;
            if (c == null) continue;
            var layer = (PhysLayers)c.gameObject.layer;
            if (layer is PhysLayers.ENEMIES or PhysLayers.PLAYER or PhysLayers.HERO_BOX) continue;
            if (c.gameObject.layer == (int)PhysLayers.TERRAIN && !c.isTrigger)
                radius = Mathf.Min(radius, waveHits[i].distance);
        }
        return radius;
    }

    private void OnCrossSilkHitFx(CoopCrossSilkHitMessage msg)
    {
        var pos = new Vector3(msg.X, msg.Y, 0f);
        if (session.Joined && session.Signal.CanonicalLinkToken == msg.LinkToken)
            ownVisual.CrossFlash(pos);
        else if (observedVisuals.TryGetValue(msg.LinkToken, out var view))
            view.CrossFlash(pos);
    }

    private void OnSilkSnareEvent(CoopSilkSnareMessage msg)
    {
        if (!network.EffectiveRules.CoopCrossSilk) return;

        switch (msg.Action)
        {
            case SilkSnareAction.Capture:
            case SilkSnareAction.WebCapture:
            {
                for (int i = 0; i < traps.Count; i++)
                    if (traps[i].SnareId == msg.SnareId) return;
                var start = new Vector2(msg.StartX, msg.StartY);
                var landing = new Vector2(msg.StartX, msg.LandingY);
                var enemy = EnemySceneHelper.FindEnemy(msg.EnemyPath, start);
                var trap = new ActiveTrap(
                    msg.SnareId, msg.LinkToken, enemy, prisoner: null, msg.EnemyPath,
                    start, landing, new Vector2(msg.LeftX, msg.LeftY), new Vector2(msg.RightX, msg.RightY),
                    Time.time + Mathf.Clamp(msg.Timing, 0f, SilkSnareRules.SweepWindow),
                    isAuthorityOwned: false);
                traps.Add(trap);
                break;
            }

            case SilkSnareAction.PlungeRequest:
            {
                for (int i = 0; i < traps.Count; i++)
                {
                    var t = traps[i];
                    if (t.SnareId != msg.SnareId || !t.IsAuthorityOwned) continue;
                    float age = t.Age;
                    if (!t.Fall.CanStrike(age, remote: true)) break;
                    float at = Mathf.Clamp(age, 0f, SilkSnareRules.Windup);
                    if (ApplyPlunge(t, at))
                    {
                        network.SendSilkSnare(new CoopSilkSnareMessage(
                            SilkSnareAction.Plunge, 0, t.SnareId, t.LinkToken,
                            0, 0, 0, 0, 0, 0, 0, t.Fall.Depth, at, true, t.EnemyPath));
                        log($"[coop-actions] silk-snare.plunge id={t.SnareId} at={at:F2} remote=True");
                    }
                    break;
                }
                break;
            }

            case SilkSnareAction.Plunge:
            {
                for (int i = 0; i < traps.Count; i++)
                    if (traps[i].SnareId == msg.SnareId) { ApplyPlunge(traps[i], msg.Timing); break; }
                break;
            }

            case SilkSnareAction.Impact:
                ShowSilkImpact(new Vector2(msg.StartX, msg.StartY), msg.Depth, msg.Plunge);
                break;

            case SilkSnareAction.Cut:
            {
                for (int i = traps.Count - 1; i >= 0; i--)
                {
                    if (traps[i].SnareId != msg.SnareId) continue;
                    traps[i].Clear();
                    traps.RemoveAt(i);
                    log($"[coop-actions] silk-snare.cut id={msg.SnareId}");
                    break;
                }
                break;
            }
        }
    }

    private static HitInstance CreateSilkHit(HeroController hero, HealthManager enemy, int damage, float originX) => new()
    {
        Source = hero.gameObject,
        IsHeroDamage = true,
        IsFirstHit = true,
        AttackType = AttackTypes.Generic,
        DamageDealt = damage,
        Multiplier = 1f,
        Direction = enemy.transform.position.x >= originX ? 0f : 180f,
        SilkGeneration = HitSilkGeneration.None
    };

    private void StopLink(string reason)
    {
        if (!session.PeerId.HasValue) return;
        log($"[coop-actions] cross-silk.ended reason={reason}");
        ownVisual.Clear();
        session.Clear();
        markPulseDirty();
    }

    private void ClearObservedVisuals()
    {
        foreach (var view in observedVisuals.Values) view.Clear();
        observedVisuals.Clear();
    }

    private static uint NextNonZeroToken()
    {
        uint v = (uint)Guid.NewGuid().GetHashCode();
        return v == 0 ? 1u : v;
    }

    internal void Clear()
    {
        ownVisual.Clear();
        ClearObservedVisuals();
        session.Clear();
        contactsByLink.Clear();
        sweepLedger.Clear();
        for (int i = 0; i < traps.Count; i++)
        {
            var trap = traps[i];
            if (trap.IsAuthorityOwned && !trap.Released)
            {
                if (network.IsActive && !trap.Fall.Landed)
                {
                    network.SendSilkSnare(new CoopSilkSnareMessage(
                        SilkSnareAction.Cut, 0, trap.SnareId, trap.LinkToken,
                        0, 0, 0, 0, 0, 0, 0, trap.Fall.Depth, 0f, false, trap.EnemyPath));
                }
                log($"[coop-actions] silk-snare.release id={trap.SnareId} enemy={trap.EnemyName} reason=clear");
            }
            trap.Clear();
        }
        traps.Clear();
        snareImmunityByInstance.Clear();
        for (int i = 0; i < impacts.Count; i++) impacts[i].Clear();
        impacts.Clear();
        silkBounceUntil = 0f;
        nextImpactShake = 0f;
    }

    public void Dispose()
    {
        Clear();
        network.CrossSilkHitReceived -= OnCrossSilkHitFx;
        network.SilkSnareReceived -= OnSilkSnareEvent;
        harmony.UnpatchSelf();
        if (ReferenceEquals(active, this)) active = null;
    }
}

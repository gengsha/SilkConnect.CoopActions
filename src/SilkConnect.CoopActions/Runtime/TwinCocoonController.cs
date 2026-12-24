// Phase 2 #3: Twin Cocoon (双生蚕茧) — 2-player overlapping self-Bind within 6u clear LOS.
// - Shares ONE host-authoritative protective silk shell across both players (concurrent hits approve strictly one).
// - Upstream Unreleased fix: dodging / pogoing invuln moves (EnemyHitCheck.Avoided) never consume the shared shield.
// - On dual completion: knocks back nearby non-boss enemies (authority-only), grants +1 extra mask each,
//   and converts full-HP overflow into +1 pale-blue lifeblood mask for the teammate.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.TwinCocoon.cs & TwinCocoon.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using GlobalEnums;
using HutongGames.PlayMaker;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class TwinCocoonController : IDisposable
{
    private sealed class ActiveCocoonFx
    {
        internal TwinCocoonSnapshot Snapshot;
        internal float StartedAt;
        internal float Duration;
        internal readonly TwinCocoonVisual View = new();

        internal ActiveCocoonFx(TwinCocoonSnapshot snap, float startedAt, float duration)
        {
            Snapshot = snap;
            StartedAt = startedAt;
            Duration = duration;
        }
    }

    private sealed class PendingTwinHit
    {
        internal readonly uint Token;
        internal readonly uint Serial;
        internal readonly byte Side;
        internal readonly float SentAt;
        internal readonly HeroController Hero;
        internal readonly DamageHero Source;
        internal readonly int Amount;
        internal readonly DamagePropertyFlags Flags;
        internal readonly CollisionSide HitSide;
        internal readonly bool Audio;
        internal readonly string Scene;
        internal readonly int Visit;
        internal bool? Granted;
        internal TwinBindAction? DeferredFinish;
        internal Vector2 DeferredPos;

        internal PendingTwinHit(
            uint token, uint serial, byte side, float sentAt,
            HeroController hero, DamageHero source, int amount,
            DamagePropertyFlags flags, CollisionSide hitSide, bool audio,
            string scene, int visit)
        {
            Token = token;
            Serial = serial;
            Side = side;
            SentAt = sentAt;
            Hero = hero;
            Source = source;
            Amount = amount;
            Flags = flags;
            HitSide = hitSide;
            Audio = audio;
            Scene = scene;
            Visit = visit;
        }

        internal bool Expired(float now) => now - SentAt >= 1.0f;
    }

    private readonly CoopActionsNetwork network;
    private readonly AssistHealController aidController;
    private readonly Action<string> log;

    private readonly TwinCocoonClientState state = new();
    private readonly List<ActiveCocoonFx> effects = new(4);
    private readonly List<Collider2D> knockbackHits = new(24);
    private readonly HashSet<HealthManager> knockbackSeen = new();

    private Fsm? activeBindFsm;
    private int bindHealthBefore;
    private int bindSilkBefore;
    private bool bindSkippedBefore;
    private uint nextSerial;
    private PendingTwinHit? pendingHit;
    private bool replayingHit;

    internal TwinCocoonController(
        CoopActionsNetwork network,
        AssistHealController aidController,
        GuardAndParryController guardController,
        Action<string> log)
    {
        this.network = network;
        this.aidController = aidController;
        this.log = log;

        network.TwinCocoonStateReceived += OnTwinCocoonSnapshot;
        aidController.BindStateBefore += OnBindStateBefore;
        aidController.BindStateAfter += OnBindStateAfter;
        guardController.RegisterTwinShieldHook(TryTwinBlock, state.OnContactReactivated);
    }

    private bool IsTwinReady() =>
        network.IsActive && network.EffectiveRules.CoopSilkCombos &&
        CoopInputHelper.IsGameplayActive(HeroController.UnsafeInstance);

    internal void Tick(HeroController hero, bool enabled, float now)
    {
        SettlePendingHit(clearing: false);
        state.Expire(now);

        if (state.Binding)
        {
            bool stillValid = enabled && IsTwinReady() && !aidController.IsCastingAid &&
                activeBindFsm != null && activeBindFsm.GameObject == hero.gameObject &&
                activeBindFsm.ActiveStateName is not (
                    "Idle" or "Cooldown" or "End Bind" or "Cancel Frame" or "Cancel All" or
                    "Witch Binding?" or "Leave Scene Bind?") &&
                PlayerData.instance is { IsAnyCursed: false, health: > 0 };

            if (!stillValid)
            {
                uint serial = state.Serial;
                state.Start(0);
                activeBindFsm = null;
                SendBindEvent(TwinBindAction.Cancel, serial, 0, hero.transform.position);
            }
        }

        TickEffects(hero, enabled, now);
    }

    private void OnBindStateBefore(FsmState fsmState)
    {
        var fsm = fsmState.Fsm;
        var hero = HeroController.UnsafeInstance;
        var data = PlayerData.instance;
        if (fsm == null || hero == null || data == null || fsm.GameObject != hero.gameObject) return;

        bool isStart = fsmState.Name == "Bind Start";
        if (!isStart && (!ReferenceEquals(activeBindFsm, fsm) || !state.Binding)) return;
        if (isStart && aidController.IsCastingAid) return;

        bindHealthBefore = data.health;
        bindSilkBefore = data.silk;
        bindSkippedBefore = !isStart && fsm.Variables.FindFsmBool("Skip Heal") is not { Value: false };
    }

    private void OnBindStateAfter(FsmState fsmState)
    {
        var fsm = fsmState.Fsm;
        var hero = HeroController.UnsafeInstance;
        var data = PlayerData.instance;
        if (fsm == null || hero == null || data == null || fsm.GameObject != hero.gameObject) return;

        bool isStart = fsmState.Name == "Bind Start";
        bool isHeal = fsmState.Name == "Heal";
        if (!isStart && !isHeal) return;
        if (!isStart && (!ReferenceEquals(activeBindFsm, fsm) || !state.Binding)) return;
        if (!IsTwinReady() || aidController.IsCastingAid || data.IsAnyCursed || data.health <= 0) return;

        if (isStart)
        {
            if (state.Binding)
                SendBindEvent(TwinBindAction.Cancel, state.Serial, 0, hero.transform.position);
            bool paidSilk = data.silk < bindSilkBefore && !hero.cState.isMaggoted && !data.disableSilkAbilities;
            if (!paidSilk)
            {
                state.Start(0);
                activeBindFsm = null;
                return;
            }
            uint serial = ++nextSerial;
            if (serial == 0) serial = ++nextSerial;
            state.Start(serial);
            activeBindFsm = fsm;
            SendBindEvent(TwinBindAction.Start, serial, 0, EnemySceneHelper.SilkHand(hero.gameObject));
            return;
        }

        // Heal state completed.
        uint finishedSerial = state.Serial;
        activeBindFsm = null;
        float now = Time.unscaledTime;
        var action = state.Finish(bindSkippedBefore, bindHealthBefore, data.health, data.CurrentMaxHealth, now);
        if (!action.HasValue) return;

        var pos = EnemySceneHelper.SilkHand(hero.gameObject);
        if (action.Value != TwinBindAction.Cancel && pendingHit != null && pendingHit.Serial == finishedSerial)
        {
            pendingHit.DeferredFinish = action.Value;
            pendingHit.DeferredPos = pos;
        }
        else
        {
            SendBindEvent(action.Value, finishedSerial, 0, pos);
        }
    }

    private bool TryTwinBlock(
        HeroController hero,
        GameObject source,
        CollisionSide side,
        int amount,
        HazardType hazard,
        DamagePropertyFlags flags,
        bool audio)
    {
        if (replayingHit || !state.HasProtection ||
            hazard != HazardType.ENEMY || amount <= 0 ||
            (flags & DamagePropertyFlags.Self) != 0 ||
            hero != HeroController.UnsafeInstance ||
            source == null || !IsTwinReady() || aidController.IsCastingAid ||
            !source.TryGetComponent<DamageHero>(out var hit) ||
            !hit.isActiveAndEnabled || hit.damageDealt != amount || hit.hazardType != hazard ||
            !EnemySceneHelper.CanHurtHero(hero))
            return false;

        if (state.Binding && !hero.cState.isBinding &&
            activeBindFsm?.Variables.FindFsmBool("Is Binding") is not { Value: true })
            return false;

        float now = Time.unscaledTime;
        uint shieldSerial = state.ShieldSerial;
        var check = EnemySceneHelper.ReadEnemyHit(hero, source, hit);
        if (!state.Block(check, now, trackContact: true, out bool spent))
            return false;
        if (!spent) return true;

        bool accepted = false;
        try
        {
            accepted = ClaimTwinShield(shieldSerial, hero, hit, amount, flags, side, audio, now);
            return accepted;
        }
        finally
        {
            if (!accepted) state.OnContactReactivated(hit);
        }
    }

    private bool ClaimTwinShield(
        uint serial,
        HeroController hero,
        DamageHero hit,
        int amount,
        DamagePropertyFlags flags,
        CollisionSide side,
        bool audio,
        float now)
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return false;

        for (int i = 0; i < effects.Count; i++)
        {
            var snap = effects[i].Snapshot;
            if (snap.Phase != TwinCocoonPhase.Live || snap.Mask != 0 || !snap.Includes(localId)) continue;
            bool isFirst = snap.FirstPeer == localId;
            if ((isFirst ? snap.FirstSerial : snap.SecondSerial) != serial) continue;

            var pos = EnemySceneHelper.SilkHand(hero.gameObject);
            if (network.IsServerRunning)
            {
                bool granted = network.TryHostClaimTwinShield(localId, serial, snap.Token, room.CurrentScene, pos.x, pos.y);
                log($"[coop-actions] twin-cocoon.hostClaim token={snap.Token} granted={granted}");
                return granted;
            }

            if (pendingHit != null) return false;
            pendingHit = new PendingTwinHit(
                snap.Token, serial, isFirst ? (byte)1 : (byte)2, now,
                hero, hit, amount, flags, side, audio, room.CurrentScene, room.CurrentVisit);
            SendBindEvent(TwinBindAction.ClaimShield, serial, snap.Token, pos);
            return true;
        }
        return false;
    }

    private void OnTwinCocoonSnapshot(TwinCocoonSnapshot snap)
    {
        if (!network.EffectiveRules.CoopSilkCombos) return;
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return;

        if (pendingHit != null)
        {
            var res = snap.ResolveClaimResult(pendingHit.Token, pendingHit.Serial, pendingHit.Side);
            if (res.HasValue)
            {
                pendingHit.Granted = res.Value;
                SettlePendingHit(clearing: false);
            }
        }

        bool includesLocal = snap.Includes(localId);
        uint localSerial = snap.FirstPeer == localId ? snap.FirstSerial : snap.SecondSerial;
        bool receiveBlue = (snap.Mask & (snap.FirstPeer == localId ? 1 : 2)) != 0;

        if (includesLocal)
        {
            if (snap.Phase == TwinCocoonPhase.Live)
                state.Arm(localSerial, snap.Mask == 0);
            else
            {
                bool success = snap.Phase == TwinCocoonPhase.Burst;
                if (success) state.Arm(localSerial, false);
                FinishLocalTwinCocoon(localSerial, success, receiveBlue);
            }
        }

        // Update or spawn visual effect.
        int existingIdx = -1;
        for (int i = 0; i < effects.Count; i++)
            if (effects[i].Snapshot.Token == snap.Token) { existingIdx = i; break; }

        if (snap.Phase == TwinCocoonPhase.Stop)
        {
            if (existingIdx >= 0)
            {
                effects[existingIdx].View.Clear();
                effects.RemoveAt(existingIdx);
            }
            return;
        }

        if (snap.Phase == TwinCocoonPhase.Live)
        {
            if (existingIdx >= 0)
            {
                if (snap.BrokenSide != 0 && effects[existingIdx].Snapshot.BrokenSide == 0)
                    log($"[coop-actions] twin-cocoon.shieldBroken token={snap.Token} brokenSide={snap.BrokenSide}");
                effects[existingIdx].Snapshot = snap;
            }
            else
            {
                effects.Add(new ActiveCocoonFx(snap, Time.unscaledTime, TwinCocoonHostCoordinator.MaxBindLifetime));
                log($"[coop-actions] twin-cocoon.live token={snap.Token} first={snap.FirstPeer} second={snap.SecondPeer}");
            }
            return;
        }

        // Burst!
        if (existingIdx >= 0)
        {
            effects[existingIdx].Snapshot = snap;
            effects[existingIdx].StartedAt = Time.unscaledTime;
            effects[existingIdx].Duration = 0.62f;
        }
        else
        {
            effects.Add(new ActiveCocoonFx(snap, Time.unscaledTime, 0.62f));
        }

        ApplyBurstKnockback(snap);
        log($"[coop-actions] twin-cocoon.burst token={snap.Token} blueMask={snap.Mask} brokenSide={snap.BrokenSide}");
    }

    private void FinishLocalTwinCocoon(uint serial, bool success, bool receiveBlue)
    {
        if (serial == 0) return;
        if (serial == state.Serial) activeBindFsm = null;
        var data = PlayerData.instance;
        var hero = HeroController.UnsafeInstance;
        if (!success || !IsTwinReady() || hero == null || data == null || data.IsAnyCursed)
        {
            state.End(serial, false, false, 0, 0, Time.unscaledTime);
            return;
        }
        var bonus = state.End(serial, true, receiveBlue, data.health, data.CurrentMaxHealth, Time.unscaledTime);
        if (bonus.ExtraMask) hero.AddHealth(1);
        if (bonus.BlueHealth) GameManager.instance?.AddBlueHealthQueued();
    }

    private void ApplyBurstKnockback(TwinCocoonSnapshot snap)
    {
        var combat = SilkConnectApi.Combat;
        if (combat == null) return;
        var a = new Vector2(snap.FirstX, snap.FirstY);
        var b = new Vector2(snap.SecondX, snap.SecondY);
        var mid = (a + b) * 0.5f;
        float radius = (b - a).magnitude * 0.5f + 2.8f;

        var filter = new ContactFilter2D { useTriggers = true };
        filter.SetLayerMask(1 << (int)PhysLayers.ENEMIES);
        knockbackHits.Clear();
        knockbackSeen.Clear();
        Physics2D.OverlapCircle(mid, radius, filter, knockbackHits);

        for (int i = 0; i < knockbackHits.Count; i++)
        {
            var enemy = combat.ResolvePrimaryEnemy(knockbackHits[i]);
            if (enemy == null || !knockbackSeen.Add(enemy)) continue;
            if (!combat.IsLocalAuthority(enemy) || combat.IsBossEnemy(enemy) || enemy.IsInvincible) continue;
            if (!enemy.TryGetComponent<Rigidbody2D>(out var rb) || !rb.simulated || rb.bodyType != RigidbodyType2D.Dynamic)
                continue;
            float side = rb.position.x < mid.x ? -1f : 1f;
            rb.linearVelocity = new Vector2(side * 10f, Mathf.Max(3f, rb.linearVelocity.y));
        }
        knockbackHits.Clear();
        knockbackSeen.Clear();
    }

    private void SettlePendingHit(bool clearing)
    {
        if (pendingHit is not { } pending) return;
        float now = Time.unscaledTime;
        if (!clearing && !pending.Granted.HasValue && !pending.Expired(now)) return;
        pendingHit = null;

        var hero = pending.Hero;
        var room = SilkConnectApi.Room;
        if (hero == null || hero != HeroController.UnsafeInstance || room == null ||
            pending.Scene != room.CurrentScene || pending.Visit != room.CurrentVisit ||
            hero.cState.dead || hero.cState.hazardDeath || hero.cState.hazardRespawning ||
            hero.cState.transitioning || SilkConnectApi.Rescue?.IsLocalDown == true ||
            PlayerData.instance is not { health: > 0 })
            return;

        if (pending.Granted == true)
        {
            if (!clearing && pending.DeferredFinish is { } deferred)
                SendBindEvent(deferred, pending.Serial, 0, pending.DeferredPos);
            return;
        }

        var sourceObj = pending.Source != null && pending.Source.isActiveAndEnabled && state.SameContact(pending.Source)
            ? pending.Source.gameObject
            : hero.gameObject;
        try
        {
            if (!clearing)
            {
                FinishLocalTwinCocoon(pending.Serial, false, false);
                SendBindEvent(TwinBindAction.Cancel, pending.Serial, 0, hero.transform.position);
            }
        }
        finally
        {
            replayingHit = true;
            try
            {
                hero.TakeDamage(sourceObj, pending.HitSide, pending.Amount, HazardType.ENEMY, pending.Flags, pending.Audio);
            }
            finally
            {
                replayingHit = false;
            }
        }
    }

    private void TickEffects(HeroController hero, bool enabled, float now)
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return;

        for (int i = effects.Count - 1; i >= 0; i--)
        {
            var fx = effects[i];
            float age = now - fx.StartedAt;
            if (!enabled || age >= fx.Duration)
            {
                fx.View.Clear();
                effects.RemoveAt(i);
                continue;
            }

            var snap = fx.Snapshot;
            if (snap.Phase == TwinCocoonPhase.Live)
            {
                var firstObj = snap.FirstPeer == localId ? hero.gameObject : room.GetRemotePlayerAvatar(snap.FirstPeer);
                var secondObj = snap.SecondPeer == localId ? hero.gameObject : room.GetRemotePlayerAvatar(snap.SecondPeer);
                if (firstObj == null || secondObj == null)
                {
                    fx.View.Clear();
                    effects.RemoveAt(i);
                    continue;
                }
                fx.View.Draw(snap, EnemySceneHelper.SilkHand(firstObj), EnemySceneHelper.SilkHand(secondObj), age, fx.Duration);
            }
            else
            {
                var a = new Vector2(snap.FirstX, snap.FirstY);
                var b = new Vector2(snap.SecondX, snap.SecondY);
                Vector2 driftA = default, driftB = default;
                if (snap.Mask != 0)
                {
                    var firstObj = snap.FirstPeer == localId ? hero.gameObject : room.GetRemotePlayerAvatar(snap.FirstPeer);
                    var secondObj = snap.SecondPeer == localId ? hero.gameObject : room.GetRemotePlayerAvatar(snap.SecondPeer);
                    if (firstObj != null) driftA = (Vector2)EnemySceneHelper.SilkHand(firstObj) - a;
                    if (secondObj != null) driftB = (Vector2)EnemySceneHelper.SilkHand(secondObj) - b;
                }
                fx.View.Draw(snap, a, b, age, fx.Duration, driftA, driftB);
            }
        }
    }

    private void SendBindEvent(TwinBindAction action, uint serial, uint token, Vector3 pos)
    {
        var room = SilkConnectApi.Room;
        if (room == null || serial == 0 || string.IsNullOrEmpty(room.CurrentScene)) return;
        network.SendTwinBind(new CoopTwinBindMessage(action, 0, serial, token, pos.x, pos.y, room.CurrentScene));
    }

    internal void Clear()
    {
        SettlePendingHit(clearing: true);
        state.Clear();
        activeBindFsm = null;
        for (int i = 0; i < effects.Count; i++) effects[i].View.Clear();
        effects.Clear();
    }

    public void Dispose()
    {
        Clear();
        network.TwinCocoonStateReceived -= OnTwinCocoonSnapshot;
        aidController.BindStateBefore -= OnBindStateBefore;
        aidController.BindStateAfter -= OnBindStateAfter;
    }
}

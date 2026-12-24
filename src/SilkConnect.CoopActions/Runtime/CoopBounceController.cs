// Phase 1 #5: Needle Brace / Co-op Bounce (借力跳跃).
// Ground: hold Coop + Down; Air: hold Coop for 0.14s to brace needle while falling naturally.
// Airborne teammate downstrike hitting the brace bounces higher with directional lateral boost,
// repeatable every 0.30s without landing, zero damage/knockback/silk gain.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.CoopBounce.cs & BracePose.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class CoopBounceController
{
    private readonly CoopActionsNetwork network;
    private readonly CoopActionsSettings settings;
    private readonly Action<string> log;

    private BraceInputReader braceInput;
    private CoopBounceCooldown bounceCooldown;
    private readonly List<NailAttackBase> localAttacks = new(8);
    private readonly Dictionary<GameObject, (CoopPoseOverlay Pose, float LiftUntil)> bracePoses = new();
    private readonly HashSet<GameObject> seenBraces = new();
    private readonly List<GameObject> staleBraces = new();

    private HeroController? boostHero;
    private float boostUntil;

    internal BraceStance LocalStance { get; private set; }
    internal uint LocalBraceToken { get; private set; }
    internal bool IsBracing => LocalStance != BraceStance.None;

    internal CoopBounceController(CoopActionsNetwork network, CoopActionsSettings settings, Action<string> log)
    {
        this.network = network;
        this.settings = settings;
        this.log = log;
        network.BounceImpactReceived += OnRemoteBounceImpact;
    }

    internal void Tick(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, bool enabled, bool reserved, float now)
    {
        if (!enabled || hero == null)
        {
            Clear();
            return;
        }

        // 1. Update local brace stance.
        bool keyHeld = CoopInputHelper.IsCoopHeld(settings);
        bool canBrace = keyHeld && !reserved && CanBrace(hero);
        var nextStance = braceInput.Read(
            now,
            keyHeld,
            reserved,
            canBrace,
            hero.cState.onGround,
            canBrace && CoopInputHelper.IsDownHeld());

        if (nextStance != LocalStance)
        {
            if (nextStance == BraceStance.None) LocalBraceToken = 0;
            else if (LocalStance == BraceStance.None) LocalBraceToken = NextNonZeroToken();
            LocalStance = nextStance;
            log($"[coop-actions] bounce.brace stance={LocalStance} token={LocalBraceToken}");
        }

        // 2. Render brace poses for local & interactive bracing teammates.
        seenBraces.Clear();
        if (IsBracing) RenderBrace(hero.gameObject, LocalStance == BraceStance.Air, now);

        var room = SilkConnectApi.Room;
        if (room != null)
        {
            for (int i = 0; i < peers.Count; i++)
            {
                ushort peerId = peers[i].PlayerId;
                if (!network.TryGetPeerState(peerId, now, out var state)) continue;
                if (state.Pulse.Brace == BraceStance.None || state.Pulse.BraceToken == 0) continue;
                var avatar = CoopInputHelper.GetRemotePlayerBody(peerId);
                if (avatar != null) RenderBrace(avatar, state.Pulse.Brace == BraceStance.Air, now);
            }
        }

        staleBraces.Clear();
        foreach (var pair in bracePoses)
        {
            if (pair.Key == null)
            {
                pair.Value.Pose.End();
                continue;
            }
            if (!seenBraces.Contains(pair.Key)) staleBraces.Add(pair.Key);
        }
        for (int i = 0; i < staleBraces.Count; i++)
        {
            if (bracePoses.TryGetValue(staleBraces[i], out var entry))
                entry.Pose.End();
            bracePoses.Remove(staleBraces[i]);
        }

        // 3. Check local airborne downstrike hitting a bracing teammate.
        TryExecuteBounce(hero, peers, now);
    }

    internal void FixedTick(HeroController? hero, bool enabled, bool pairBusy)
    {
        if (hero == null || boostHero != hero) return;
        var s = hero.cState;
        var rb = CoopInputHelper.GetHeroBody(hero);
        if (!enabled || pairBusy || !s.downSpikeBouncing || Time.time >= boostUntil ||
            s.onGround || s.recoiling || s.recoilFrozen || s.isInCutsceneMovement || s.swimming ||
            s.dashing || s.airDashing || s.backDashing || s.doubleJumping || s.wallSliding || s.mantling ||
            hero.IsStunned || rb == null || rb.linearVelocity.y <= 0f ||
            hero.IsInputBlocked() || CoopInputHelper.IsUiBlocking())
        {
            StopBoost();
            return;
        }

        var vel = rb.linearVelocity;
        if (s.jumping) vel.y = Mathf.Max(vel.y, hero.JUMP_SPEED * 1.4f);
        float lateral = hero.move_input * hero.RUN_SPEED * 1.85f;
        if (vel.x * lateral > 0f && Mathf.Abs(vel.x) < Mathf.Abs(lateral)) vel.x = lateral;
        rb.linearVelocity = vel;
    }

    private void TryExecuteBounce(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, float now)
    {
        var s = hero.cState;
        if (s.onGround || (!s.attacking && !s.downAttacking && !s.isScrewDownAttacking && !s.downSpiking && !s.downTravelling))
        {
            bounceCooldown.EndStrike();
            return;
        }
        if (peers.Count == 0 || !bounceCooldown.Ready(now) || s.dead || s.transitioning || s.isPaused ||
            s.isInCutsceneMovement || s.swimming || s.recoiling || hero.IsStunned || !hero.CanCustomRecoil() ||
            s.downSpikeBouncing || s.downSpikeBouncingShort || s.bouncing || s.downSpikeRecovery)
            return;

        var room = SilkConnectApi.Room;
        if (room == null) return;

        Vector2 origin = hero.transform.position;
        var targetSelector = new BraceTargetSelector();
        NailAttackBase? chosenAttack = null;
        GameObject? chosenAvatar = null;
        uint chosenToken = 0;
        Vector2 chosenContact = default;

        localAttacks.Clear();
        hero.GetComponentsInChildren(false, localAttacks);
        for (int a = 0; a < localAttacks.Count; a++)
        {
            var attack = localAttacks[a];
            if (attack == null || !attack.isActiveAndEnabled || !attack.IsDamagerActive ||
                attack.EnemyDamager == null || !IsDownstrike(hero, attack))
                continue;
            if (attack.EnemyDamager.DidHit)
            {
                bounceCooldown.TryUse(now, alreadyHitEnemy: true);
                localAttacks.Clear();
                return;
            }
            if (!attack.TryGetComponent<Collider2D>(out var strikeCol) || !strikeCol.enabled) continue;
            var strikeBounds = strikeCol.bounds;

            for (int i = 0; i < peers.Count; i++)
            {
                ushort peerId = peers[i].PlayerId;
                if (!network.TryGetPeerState(peerId, now, out var state)) continue;
                if (state.Pulse.Brace == BraceStance.None || state.Pulse.BraceToken == 0) continue;
                var avatar = CoopInputHelper.GetRemotePlayerBody(peerId);
                if (avatar == null || !TryGetBraceRegion(hero, avatar, out var bracePos, out var braceSize)) continue;

                var braceBounds = new Bounds(bracePos, new Vector3(braceSize.x + 0.55f, braceSize.y + 0.55f, 4f));
                if (!strikeBounds.Intersects(braceBounds)) continue;

                Vector2 offset = bracePos - origin;
                if (!targetSelector.Consider(peerId, offset.x, offset.y, s.facingRight)) continue;
                chosenAttack = attack;
                chosenAvatar = avatar;
                chosenToken = state.Pulse.BraceToken;
                chosenContact = bracePos;
            }
        }
        localAttacks.Clear();

        if (chosenAttack == null || chosenAvatar == null || targetSelector.Id is not { } supportId) return;
        if (!bounceCooldown.TryUse(now, chosenAttack.EnemyDamager.DidHit)) return;

        hero.CancelAttack();
        hero.DownspikeBounce(false, null);
        StopBoost();
        boostHero = hero;
        boostUntil = Time.time + 0.16f;
        hero.OnTakenDamage += StopBoost;

        CoopInputHelper.SpawnSmallSilkBurst(chosenContact);
        TriggerLift(chosenAvatar);
        network.SendBounceImpact(new CoopBounceImpactMessage(0, supportId, chosenToken, chosenContact.x, chosenContact.y));
        log($"[coop-actions] bounce.triggered support={supportId} pos=({chosenContact.x:F2},{chosenContact.y:F2})");
    }

    private void OnRemoteBounceImpact(CoopBounceImpactMessage msg)
    {
        if (!network.EffectiveRules.CoopBounce) return;
        var room = SilkConnectApi.Room;
        if (room == null) return;

        GameObject? support = null;
        bool isLocalSupport = false;
        if (room.TryGetLocalPlayerId(out ushort localId) && msg.SupportId == localId &&
            IsBracing && msg.BraceToken == LocalBraceToken)
        {
            support = HeroController.UnsafeInstance?.gameObject;
            isLocalSupport = support != null;
        }
        else
        {
            support = CoopInputHelper.GetRemotePlayerBody(msg.SupportId);
        }

        if (support == null || !support.activeInHierarchy) return;
        TriggerLift(support);
        CoopInputHelper.SpawnSmallSilkBurst(support.transform.position + Vector3.up * 0.5f);
        log($"[coop-actions] bounce.remoteImpact jumper={msg.JumperId} support={msg.SupportId} localSupport={isLocalSupport}");
    }

    private void RenderBrace(GameObject actor, bool air, float now)
    {
        seenBraces.Add(actor);
        if (!bracePoses.TryGetValue(actor, out var entry))
        {
            var pose = CoopPoseOverlay.Begin(actor, "SilkConnectCoop_BracePose");
            if (pose == null) return;
            CoopInputHelper.SpawnSmallSilkBurst(actor.transform.position + Vector3.up * 0.5f);
            entry = (pose, float.NegativeInfinity);
            bracePoses[actor] = entry;
        }

        int facing = actor.transform.lossyScale.x < 0f ? 1 : -1;
        bool lifting = now < entry.LiftUntil;
        string clip = lifting ? "UpSlash" : (air ? "Fall" : "LookUp");
        float elapsed = lifting ? Mathf.Max(0f, 0.22f - (entry.LiftUntil - now)) : 0.04f;
        entry.Pose.Draw(clip, elapsed, facing);
    }

    private void TriggerLift(GameObject actor)
    {
        if (bracePoses.TryGetValue(actor, out var entry))
            bracePoses[actor] = (entry.Pose, Time.unscaledTime + 0.22f);
    }

    private static bool TryGetBraceRegion(HeroController hero, GameObject peer, out Vector2 centre, out Vector2 size)
    {
        centre = size = default;
        Vector2 origin = hero.transform.position;
        Vector2 peerPos = peer.transform.position;
        if (peer.TryGetComponent<BoxCollider2D>(out var box) && box.enabled)
        {
            var b = box.bounds;
            if (origin.y <= b.center.y) return false;
            centre = (Vector2)b.center + Vector2.up * (b.extents.y * 0.5f);
            size = new Vector2(b.size.x, b.extents.y);
        }
        else
        {
            if (origin.y <= peerPos.y) return false;
            centre = peerPos + Vector2.up * 0.35f;
            size = new Vector2(0.9f, 0.9f);
        }
        return (centre - origin).sqrMagnitude <= CoopTargetSelector.DefaultReach * CoopTargetSelector.DefaultReach &&
               CoopInputHelper.HasClearLineOfSight(hero.transform, centre, peer.transform);
    }

    private static bool IsDownstrike(HeroController hero, NailAttackBase attack)
    {
        if (hero.cState.downAttacking || hero.cState.isScrewDownAttacking || hero.cState.downSpiking || hero.cState.downTravelling)
            return true;
        return attack.EnemyDamager != null && Mathf.Abs(Mathf.DeltaAngle(attack.EnemyDamager.direction, 270f)) <= 35f;
    }

    private static bool CanBrace(HeroController hero)
    {
        if (SilkConnectApi.Players?.IsLocalGameplayActionable() != true) return false;
        var s = hero.cState;
        if (CoopInputHelper.IsAttackHeld() || CoopInputHelper.IsCastHeld() || hero.IsInputBlocked() || hero.IsStunned ||
            s.attacking || s.downAttacking || s.isScrewDownAttacking || s.downTravelling ||
            s.downSpiking || s.downSpikeAntic || s.downSpikeRecovery || s.parryAttack ||
            s.isBinding || s.casting || s.isToolThrowing || s.isInCutsceneMovement ||
            s.recoiling || s.recoilFrozen || s.swimming || s.evading || s.parrying ||
            s.dashing || s.airDashing || s.superDashing || s.backDashing || s.mantling ||
            s.floating || s.wallSliding || s.wallClinging || s.wallScrambling ||
            s.GetState("umbrellaFloating") || s.GetState("isCaptured") ||
            s.GetState("isHarpoonDashing") || s.GetState("isUsingSilkSkill"))
            return false;
        return !s.onGround || (!CoopInputHelper.IsUpHeld() && hero.CheckTouchingGround());
    }

    private void StopBoost()
    {
        if (boostHero != null) boostHero.OnTakenDamage -= StopBoost;
        boostHero = null;
        boostUntil = 0f;
    }

    private static uint NextNonZeroToken()
    {
        uint v = (uint)Guid.NewGuid().GetHashCode();
        return v == 0 ? 1u : v;
    }

    internal void Clear()
    {
        StopBoost();
        braceInput = default;
        bounceCooldown = default;
        LocalStance = BraceStance.None;
        LocalBraceToken = 0;
        foreach (var entry in bracePoses.Values) entry.Pose.End();
        bracePoses.Clear();
        seenBraces.Clear();
        staleBraces.Clear();
    }
}

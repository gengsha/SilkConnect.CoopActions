// Phase 1 #1: Friendly Needle Clash (互相碰针).
// Detects facing horizontal needle swings between interactive teammates in the same scene, spawning
// spark + pitch-escalating metallic audio without damage, recoil, or silk gain.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.Clash.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using GlobalSettings;
using SilkConnect.Api;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class FriendlyClashController
{
    private readonly CoopActionsNetwork network;
    private readonly Action<string> log;
    private readonly FriendlyClashTracker tracker = new();
    private readonly List<NailAttackBase> localAttacks = new(8);
    private readonly List<(FriendlyClashTracker.Swing Swing, Collider2D Blade, Transform Owner)> blades = new(16);
    private readonly List<PolygonCollider2D> peerBlades = new(8);
    private float lastRemoteFxAt = float.NegativeInfinity;

    internal FriendlyClashController(CoopActionsNetwork network, Action<string> log)
    {
        this.network = network;
        this.log = log;
        network.FriendlyClashReceived += OnRemoteFriendlyClash;
    }

    internal void Tick(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, bool enabled)
    {
        float now = Time.time;
        tracker.BeginFrame(now);
        if (!enabled || hero == null || peers.Count == 0) return;

        blades.Clear();

        // 1. Collect local horizontal needle swings.
        if (CoopInputHelper.IsGameplayActive(hero))
        {
            localAttacks.Clear();
            hero.GetComponentsInChildren(false, localAttacks);
            for (int i = 0; i < localAttacks.Count; i++)
            {
                var attack = localAttacks[i];
                if (attack == null || !attack.isActiveAndEnabled || !attack.IsDamagerActive ||
                    attack.EnemyDamager == null ||
                    !attack.TryGetComponent<PolygonCollider2D>(out var poly) || !poly.enabled)
                    continue;
                AddBlade(hero.transform, poly, attack.EnemyDamager.direction, hero.cState.facingRight, isRemote: false, now);
            }
            localAttacks.Clear();
        }

        // 2. Collect interactive same-scene remote peers' active horizontal slashes.
        var room = SilkConnectApi.Room;
        if (room != null)
        {
            for (int p = 0; p < peers.Count; p++)
            {
                ushort peerId = peers[p].PlayerId;
                if (!network.IsPeerInteractive(peerId)) continue;
                var avatar = room.GetRemotePlayerAvatar(peerId);
                if (avatar == null) continue;
                var body = CoopInputHelper.ResolveAvatarBody(avatar)!;

                peerBlades.Clear();
                avatar.GetComponentsInChildren(false, peerBlades);
                bool peerFacingRight = body.transform.lossyScale.x < 0f;
                for (int b = 0; b < peerBlades.Count; b++)
                {
                    var poly = peerBlades[b];
                    if (poly == null || !poly.enabled || !poly.gameObject.activeInHierarchy) continue;
                    if (poly.transform.parent is not { name: "Slash Parent" }) continue;
                    if (!poly.TryGetComponent<DamageEnemies>(out var damager)) continue;
                    if (!poly.TryGetComponent<MeshRenderer>(out var mesh) || !mesh.enabled || mesh.forceRenderingOff)
                        continue;
                    AddBlade(body.transform, poly, damager.direction, peerFacingRight, isRemote: true, now);
                }
                peerBlades.Clear();
            }
        }

        // 3. Test facing pairs for blade contact with clear line of sight.
        for (int i = 0; i < blades.Count; i++)
        {
            var (first, colA, ownerA) = blades[i];
            for (int j = i + 1; j < blades.Count; j++)
            {
                var (second, colB, ownerB) = blades[j];
                if (!FriendlyClashTracker.AreFacing(first, second, ownerB.position.x - ownerA.position.x))
                    continue;
                var dist = colA.Distance(colB);
                if (!dist.isValid || dist.distance > 0.02f) continue;
                if (!CoopInputHelper.HasClearLineOfSight(ownerA, ownerB.position, ownerB)) continue;
                if (tracker.Touch(first, second, now) is { } beat)
                {
                    Vector3 mid = (dist.pointA + dist.pointB) * 0.5f;
                    PlayClashEffect(mid, beat.Precise, beat.Streak);
                    bool involvesLocal = ownerA == hero.transform || ownerB == hero.transform;
                    log($"[coop-actions] friendly-clash.hit local={involvesLocal} precise={beat.Precise} streak={beat.Streak} pos=({mid.x:F2},{mid.y:F2})");
                    if (involvesLocal)
                    {
                        network.SendFriendlyClash(new CoopFriendlyClashMessage(
                            0, mid.x, mid.y, beat.Precise, (byte)Mathf.Clamp(beat.Streak, 1, 8)));
                    }
                }
            }
        }
    }

    private void AddBlade(Transform owner, Collider2D blade, float direction, bool facingRight, bool isRemote, float now)
    {
        // On local slashes NailSlash updates direction to 0 (right) or 180 (left).
        // On SSMP remote slash clones, NailSlash is destroyed immediately after cloning so direction retains
        // whichever horizontal angle (0 or 180) the prefab last had, while body.lossyScale.x tracks facing.
        if (isRemote)
        {
            if (Mathf.Abs(Mathf.DeltaAngle(direction, 0f)) > 15f &&
                Mathf.Abs(Mathf.DeltaAngle(direction, 180f)) > 15f)
                return;
        }
        else
        {
            float expected = facingRight ? 0f : 180f;
            if (Mathf.Abs(Mathf.DeltaAngle(direction, expected)) > 15f) return;
        }
        var swing = tracker.Track(owner.GetInstanceID(), blade.GetInstanceID(), facingRight, now);
        blades.Add((swing, blade, owner));
    }

    private void OnRemoteFriendlyClash(CoopFriendlyClashMessage msg)
    {
        if (!network.EffectiveRules.CoopClash) return;
        // Deduplicate against our own locally detected clash within 80ms.
        if (Time.unscaledTime - lastRemoteFxAt < 0.08f) return;
        log($"[coop-actions] friendly-clash.remote sender={msg.SenderId} precise={msg.Precise} streak={Mathf.Max(1, msg.Streak)}");
        PlayClashEffect(new Vector3(msg.X, msg.Y, 0f), msg.Precise, Mathf.Max(1, msg.Streak));
    }

    private void PlayClashEffect(Vector3 point, bool precise, int streak)
    {
        lastRemoteFxAt = Time.unscaledTime;
        try
        {
            var spark = precise || streak >= 3 ? Effects.NailClashParryEffect : Effects.NailClashParryEffectSmall;
            if (spark != null) spark.Spawn(point);

            var sound = Effects.NailClashParrySound;
            if (sound.Clip == null) return;
            float pitchScale = 1f + 0.045f * (streak - 1) + (precise ? 0.06f : 0f);
            sound.PitchMin *= pitchScale;
            sound.PitchMax *= pitchScale;
            sound.Volume *= precise ? 0.85f : 0.65f;
            sound.SpawnAndPlayOneShot(point);
        }
        catch { }
    }

    internal void Clear()
    {
        tracker.Clear();
        blades.Clear();
    }
}

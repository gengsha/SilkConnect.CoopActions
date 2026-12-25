// Standalone enemy freeze helper and Wing-Bind Slam flyer prisoner (SilkPrisoner) + scene path lookup.
// Strictly operates on non-boss flying enemies owned by the local SilkConnect combat authority.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/SilkPrisoner.cs & CoopHits.Clash.cs (Still) — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using System.Text;
using GlobalEnums;
using HutongGames.PlayMaker;
using SilkConnect.Api;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal static class EnemySceneHelper
{
    private static readonly HarmonyLib.AccessTools.FieldRef<HealthManager, HealthManager>? SendDamageToRef = ResolveSendDamageToRef();

    private static HarmonyLib.AccessTools.FieldRef<HealthManager, HealthManager>? ResolveSendDamageToRef()
    {
        try { return HarmonyLib.AccessTools.FieldRefAccess<HealthManager, HealthManager>("sendDamageTo"); }
        catch { return null; }
    }
    internal static string GetScenePath(Transform? t)
    {
        if (t == null) return "";
        var stack = new List<string>(8);
        for (var cur = t; cur != null; cur = cur.parent)
            stack.Add(cur.name);
        var sb = new StringBuilder(64);
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            if (sb.Length > 0) sb.Append('/');
            sb.Append(stack[i]);
        }
        return sb.ToString();
    }

    internal static HealthManager? FindEnemy(string scenePath, Vector2 fallbackPos, float maxFallbackDistance = 4.5f)
    {
        if (string.IsNullOrEmpty(scenePath)) return null;
        var all = UnityEngine.Object.FindObjectsByType<HealthManager>(FindObjectsSortMode.None);
        HealthManager? exact = null;
        float exactBestSq = float.PositiveInfinity;
        HealthManager? near = null;
        float nearBestSq = maxFallbackDistance * maxFallbackDistance;

        for (int i = 0; i < all.Length; i++)
        {
            var hm = all[i];
            if (hm == null || !hm.isActiveAndEnabled || hm.isDead || hm.hp <= 0) continue;
            float distSq = ((Vector2)hm.transform.position - fallbackPos).sqrMagnitude;
            if (GetScenePath(hm.transform) == scenePath)
            {
                if (distSq < exactBestSq)
                {
                    exactBestSq = distSq;
                    exact = hm;
                }
            }
            else if (distSq < nearBestSq)
            {
                nearBestSq = distSq;
                near = hm;
            }
        }
        return exact ?? near;
    }

    internal static HealthManager? ResolveMeleeEnemy(DamageHero? attack)
    {
        if (attack == null || !attack.canClashTink || attack.hazardType != HazardType.ENEMY) return null;
        var part = attack.GetComponentInParent<HealthManager>(true);
        if (part == null || part.gameObject == attack.gameObject) return null;
        for (var node = attack.transform; node != part.transform; node = node.parent)
        {
            if (node == null || node.gameObject.layer == (int)PhysLayers.PROJECTILES ||
                node.GetComponent<FireballProjectile>() != null)
                return null;
        }
        var redirected = SendDamageToRef != null ? SendDamageToRef(part) : null;
        var enemy = redirected != null ? redirected : part;
        return enemy != null && enemy.isActiveAndEnabled && !enemy.isDead && enemy.hp > 0 ? enemy : null;
    }

    internal static Vector3 SilkHand(GameObject body) => body.transform.position + Vector3.down * 0.5f;

    internal static Vector3 SilkOrigin(GameObject actor)
    {
        var p = SilkHand(actor);
        var clip = actor.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name;
        if (clip is "Run" or "Sprint" or "Sprint Lv2" or "Sprint Lv3") p.y -= 0.15f;
        return p;
    }

    internal static bool CanHurtHero(HeroController hero) =>
        hero.CanTakeDamage() &&
        hero.damageMode == DamageMode.FULL_DAMAGE &&
        !hero.IsParrying() &&
        !hero.WillDoBellBindHit();

    internal static EnemyHitCheck ReadEnemyHit(HeroController hero, GameObject source, DamageHero hit)
    {
        var s = hero.cState;
        return new EnemyHitCheck(
            hit,
            body: source.layer == (int)PhysLayers.ENEMIES,
            shadowDashing: s.shadowDashing,
            evading: s.evading,
            whipLashing: s.whipLashing,
            downspikeSteps: s.downspikeInvulnerabilitySteps,
            noBounceCooldown: hit.noBounceCooldown);
    }

    internal static bool IsUnsafeSurface(Collider2D c) =>
        (c.TryGetComponent<DamageHero>(out var damage) && damage.isActiveAndEnabled &&
         damage.hazardType is not (HazardType.NON_HAZARD or HazardType.ENEMY or HazardType.EXPLOSION)) ||
        c.GetComponentInParent<TransitionPoint>() != null ||
        c.GetComponentInParent<SceneTransitionZoneBase>() != null ||
        c.GetComponentInParent<Gate>() != null ||
        c.GetComponentInParent<TempGate>() != null ||
        c.GetComponentInParent<TimelineGate>() != null ||
        c.TryGetComponent<RespawnTrigger>(out _) ||
        c.TryGetComponent<LavaBox>(out _) ||
        c.TryGetComponent<SurfaceWaterRegion>(out _) ||
        c.TryGetComponent<AbyssWater>(out _) ||
        c.TryGetComponent<MaggotRegion>(out _);
}

internal sealed class EnemyFreezeHold
{
    private readonly List<Fsm> machines = new();
    private readonly List<Behaviour> runners = new();
    private readonly List<(tk2dSpriteAnimator Animator, tk2dSpriteAnimationClip? Clip)> clips = new();
    private readonly List<(Rigidbody2D Body, Vector2 Speed, float Turn, RigidbodyConstraints2D Held)> bodies = new();
    private bool released;

    internal static bool HasActiveTween(GameObject creature)
    {
        if (creature == null) return false;
        var behaviours = creature.GetComponentsInChildren<MonoBehaviour>();
        for (int i = 0; i < behaviours.Length; i++)
        {
            var b = behaviours[i];
            if (b != null && b.enabled && b.GetType().Name == "iTween" && IsOf(b, creature))
                return true;
        }
        return false;
    }

    internal EnemyFreezeHold(GameObject creature)
    {
        if (creature == null) return;

        foreach (var fsm in creature.GetComponentsInChildren<PlayMakerFSM>())
        {
            if (fsm != null && IsOf(fsm, creature) && !fsm.Fsm.ManualUpdate)
            {
                fsm.Fsm.ManualUpdate = true;
                machines.Add(fsm.Fsm);
            }
        }
        foreach (var runner in creature.GetComponentsInChildren<PlayMakerFixedUpdate>())
            Hold(runner, creature);
        foreach (var runner in creature.GetComponentsInChildren<PlayMakerLateUpdate>())
            Hold(runner, creature);

        foreach (var anim in creature.GetComponentsInChildren<tk2dSpriteAnimator>())
        {
            if (anim != null && IsOf(anim, creature) && anim.Playing && !anim.Paused)
            {
                anim.Pause();
                clips.Add((anim, anim.CurrentClip));
            }
        }

        foreach (var body in creature.GetComponentsInChildren<Rigidbody2D>())
        {
            if (body != null && IsOf(body, creature))
            {
                bodies.Add((body, body.linearVelocity, body.angularVelocity, body.constraints));
                body.constraints = RigidbodyConstraints2D.FreezeAll;
                body.linearVelocity = Vector2.zero;
                body.angularVelocity = 0f;
            }
        }
    }

    private void Hold(Behaviour? runner, GameObject creature)
    {
        if (runner != null && IsOf(runner, creature) && runner.enabled)
        {
            runner.enabled = false;
            runners.Add(runner);
        }
    }

    private static bool IsOf(Component thing, GameObject creature)
    {
        for (var at = thing.transform; at != null && at.gameObject != creature; at = at.parent)
        {
            if (at.GetComponent<HeroController>() != null) return false;
        }
        return true;
    }

    internal void Release()
    {
        if (released) return;
        released = true;

        for (int i = 0; i < machines.Count; i++)
            if (machines[i] != null && machines[i].ManualUpdate) machines[i].ManualUpdate = false;
        for (int i = 0; i < runners.Count; i++)
            if (runners[i] != null) runners[i].enabled = true;
        for (int i = 0; i < clips.Count; i++)
        {
            var (anim, clip) = clips[i];
            if (anim != null && anim.Paused && anim.CurrentClip == clip) anim.Resume();
        }
        for (int i = 0; i < bodies.Count; i++)
        {
            var (body, speed, turn, held) = bodies[i];
            if (body != null && body.constraints == RigidbodyConstraints2D.FreezeAll)
            {
                body.constraints = held;
                if (body.linearVelocity == Vector2.zero) body.linearVelocity = speed;
                if (body.angularVelocity == 0f) body.angularVelocity = turn;
            }
        }

        machines.Clear();
        runners.Clear();
        clips.Clear();
        bodies.Clear();
    }
}

internal sealed class SilkFlyerPrisoner
{
    private const float Clearance = 0.08f;

    private readonly HealthManager enemy;
    private readonly Rigidbody2D body;
    private readonly Collider2D shape;
    private readonly Vector2 start, landing, offset, size;
    private readonly float baseRotation;
    private readonly DamageHero[] attacks;
    private readonly List<Collider2D> overlaps = new(16);
    private readonly LifetimeWatcher lifetime;
    private EnemyFreezeHold? hold;

    internal Vector2 Foot => landing + offset - Vector2.up * (size.y * 0.5f);

    private sealed class LifetimeWatcher : MonoBehaviour
    {
        internal SilkFlyerPrisoner? Current;
        private void OnDisable() => Current?.Release();
    }

    private SilkFlyerPrisoner(HealthManager enemy, Collider2D shape, Vector2 start, Vector2 landing, LifetimeWatcher lifetime)
    {
        this.enemy = enemy;
        this.shape = shape;
        body = shape.attachedRigidbody;
        this.start = start;
        this.landing = landing;
        offset = (Vector2)(shape.bounds.center - enemy.transform.position);
        size = shape.bounds.size;
        baseRotation = body.rotation;
        attacks = enemy.GetComponentsInChildren<DamageHero>(true);
        this.lifetime = lifetime;
    }

    internal static bool IsEligibleFlyer(HealthManager? enemy, out Collider2D shape)
    {
        shape = null!;
        if (enemy == null || enemy.isDead || enemy.hp <= 0 || !enemy.isActiveAndEnabled || enemy.IsInvincible)
            return false;
        if (SilkConnectApi.Combat?.IsBossEnemy(enemy) == true)
            return false;
        if (enemy.gameObject.layer != (int)PhysLayers.ENEMIES)
            return false;
        if (!enemy.TryGetComponent(out shape) || !shape.isActiveAndEnabled)
            return false;
        var rb = shape.attachedRigidbody;
        if (rb == null || !rb.simulated || rb.gameObject != enemy.gameObject)
            return false;
        if (rb.bodyType != RigidbodyType2D.Dynamic || rb.constraints == RigidbodyConstraints2D.FreezeAll)
            return false;
        // Flying enemies in Silksong run zero/near-zero gravity and have no ground-walker/crawler scripts.
        if (rb.gravityScale > 0.05f)
            return false;
        var behaviours = enemy.GetComponents<MonoBehaviour>();
        for (int i = 0; i < behaviours.Length; i++)
        {
            var b = behaviours[i];
            if (b == null || !b.enabled) continue;
            string n = b.GetType().Name;
            if (n is "Walker" or "WalkerV2" or "Crawler" or "Climber" or "WallClinger")
                return false;
        }
        return !EnemyFreezeHold.HasActiveTween(enemy.gameObject);
    }

    private static bool InFlightArea(HealthManager enemy, Vector2 point)
    {
        if (!enemy.TryGetComponent<ConstrainPosition>(out var limit) || !limit.isActiveAndEnabled)
            return true;
        if (limit.localSpace && enemy.transform.parent != null)
            point = enemy.transform.parent.InverseTransformPoint(new Vector3(point.x, point.y, enemy.transform.position.z));
        return (!limit.constrainX || (point.x >= limit.xMin && point.x <= limit.xMax)) &&
               (!limit.constrainY || (point.y >= limit.yMin && point.y <= limit.yMax));
    }

    private static bool IsSafeFloor(RaycastHit2D hit) =>
        hit.collider != null && !hit.collider.isTrigger && hit.normal.y >= 0.8f &&
        (hit.rigidbody == null || hit.rigidbody.bodyType == RigidbodyType2D.Static) &&
        !EnemySceneHelper.IsUnsafeSurface(hit.collider);

    private static bool IsSupported(Vector2 center, Vector2 size)
    {
        var foot = center - Vector2.up * (size.y * 0.5f - 0.12f);
        var hit = Physics2D.Raycast(foot, Vector2.down, 0.35f, 1 << (int)PhysLayers.TERRAIN);
        return IsSafeFloor(hit) && hit.distance >= 0.12f;
    }

    private static bool IsPathClear(HealthManager enemy, Vector2 a, Vector2 b, Vector2 size, List<Collider2D> buffer, out string blockedBy)
    {
        blockedBy = "";
        buffer.Clear();
        var sweep = size + new Vector2(Mathf.Abs(a.x - b.x), Mathf.Abs(a.y - b.y));
        Physics2D.OverlapBox((a + b) * 0.5f, sweep, 0f, new ContactFilter2D().NoFilter(), buffer);
        for (int i = 0; i < buffer.Count; i++)
        {
            var c = buffer[i];
            if (c == null || c.transform.IsChildOf(enemy.transform)) continue;
            var layer = (PhysLayers)c.gameObject.layer;
            if ((!c.isTrigger && layer is PhysLayers.TERRAIN or PhysLayers.HERO_ONLY) ||
                layer == PhysLayers.WATER ||
                EnemySceneHelper.IsUnsafeSurface(c))
            {
                blockedBy = $"{c.name}[{layer},trig={c.isTrigger}]";
                return false;
            }
        }
        return true;
    }

    private static bool IsPathClear(HealthManager enemy, Vector2 a, Vector2 b, Vector2 size, List<Collider2D> buffer) =>
        IsPathClear(enemy, a, b, size, buffer, out _);

    internal static bool TryFindLanding(HealthManager enemy, out Vector2 landing) =>
        TryFindLanding(enemy, out landing, out _);

    internal static bool TryFindLanding(HealthManager enemy, out Vector2 landing, out string rejectReason)
    {
        landing = default;
        rejectReason = "";
        if (!IsEligibleFlyer(enemy, out var shape)) { rejectReason = "not-eligible-flyer"; return false; }
        var start = (Vector2)enemy.transform.position;
        var size = (Vector2)shape.bounds.size;
        var center = (Vector2)shape.bounds.center;
        if (!(size.x > 0f && size.y > 0f)) { rejectReason = "zero-bounds"; return false; }

        var hit = Physics2D.BoxCast(center, size, 0f, Vector2.down, SilkSnareRules.MaxDepth, 1 << (int)PhysLayers.TERRAIN);
        if (!IsSafeFloor(hit)) { rejectReason = $"unsafe-floor(col={hit.collider?.name ?? "null"},dist={hit.distance:F2},ny={hit.normal.y:F2})"; return false; }
        if (hit.distance < SilkSnareRules.MinDepth) { rejectReason = $"too-close(dist={hit.distance:F2})"; return false; }
        var end = center + Vector2.down * (hit.distance - Clearance);
        var buf = new List<Collider2D>(16);
        if (!IsSupported(end, size)) { rejectReason = $"unsupported(dist={hit.distance:F2})"; return false; }
        if (!IsPathClear(enemy, center, end, size, buf, out string blockedBy)) { rejectReason = $"path-blocked({blockedBy},dist={hit.distance:F2})"; return false; }
        landing = new Vector2(start.x, start.y - hit.distance + Clearance);
        if (!InFlightArea(enemy, start) || !InFlightArea(enemy, landing)) { rejectReason = "out-of-flight-area"; return false; }
        return true;
    }

    internal static SilkFlyerPrisoner? Catch(HealthManager enemy, Vector2 start, Vector2 landing)
    {
        float depth = start.y - landing.y;
        if (Mathf.Abs(start.x - landing.x) > 0.01f || depth <= 0f || depth > SilkSnareRules.MaxDepth)
            return null;
        if (!IsEligibleFlyer(enemy, out var shape) || !InFlightArea(enemy, start) || !InFlightArea(enemy, landing))
            return null;
        var now = (Vector2)enemy.transform.position;
        if ((start - now).sqrMagnitude > 25f) return null;

        if (!enemy.TryGetComponent<LifetimeWatcher>(out var watcher))
            watcher = enemy.gameObject.AddComponent<LifetimeWatcher>();
        if (watcher.Current != null) return null;

        var prisoner = new SilkFlyerPrisoner(enemy, shape, start, landing, watcher);
        if (!IsSupported(landing + prisoner.offset, prisoner.size) ||
            !IsPathClear(enemy, now + prisoner.offset, start + prisoner.offset, prisoner.size, prisoner.overlaps) ||
            !IsPathClear(enemy, start + prisoner.offset, landing + prisoner.offset, prisoner.size, prisoner.overlaps))
            return null;

        prisoner.hold = new EnemyFreezeHold(enemy.gameObject);
        try
        {
            watcher.Current = prisoner;
            enemy.OnDeath += prisoner.Release;
            if (prisoner.Move(start, 0f)) return prisoner;
        }
        catch
        {
            prisoner.Release();
            throw;
        }
        prisoner.Release();
        return null;
    }

    internal bool Move(Vector2 position, float tilt)
    {
        if (hold == null || enemy == null || enemy.isDead || enemy.hp <= 0 || !enemy.isActiveAndEnabled ||
            body == null || !body.simulated || shape == null || !shape.isActiveAndEnabled)
            return false;
        if (Mathf.Abs(position.x - start.x) > 0.3f ||
            position.y < landing.y - 0.03f ||
            position.y > start.y + 0.3f ||
            Mathf.Abs(tilt) > 60f)
            return false;
        if (!InFlightArea(enemy, position) ||
            !IsSupported(landing + offset, size) ||
            !IsPathClear(enemy, position + offset, landing + offset, size, overlaps))
            return false;

        for (int i = 0; i < attacks.Length; i++)
        {
            var attack = attacks[i];
            if (attack != null && attack.isActiveAndEnabled && attack.transform.IsChildOf(enemy.transform))
                attack.SetCooldown(0.1f);
        }

        body.linearVelocity = Vector2.zero;
        body.angularVelocity = 0f;
        body.position = position;
        body.rotation = baseRotation + tilt;
        return true;
    }

    internal void Release()
    {
        if (hold == null) return;
        var toRelease = hold;
        hold = null;
        if (lifetime != null && lifetime.Current == this) lifetime.Current = null;
        if (enemy != null) enemy.OnDeath -= Release;
        try
        {
            if (body != null) body.rotation = baseRotation;
        }
        finally
        {
            toRelease.Release();
        }
    }
}

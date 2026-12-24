// Phase 3 Combat Authority Execution & Spiral Lance Auto-Aim/Drilling for SilkComboController.
// All enemy damage flows strictly through SilkConnectApi.Combat.TryApplyCoopDamage on the local combat authority.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.ComboStrikes.cs & CoopSave.SpiralLance.cs
// Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using GlobalEnums;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;
using NumVec2 = System.Numerics.Vector2;

namespace SilkConnect.CoopActions.Runtime;

internal sealed partial class SilkComboController
{
    private readonly struct LanceContact
    {
        internal readonly HealthManager Enemy;
        internal readonly HealthManager Part;
        internal readonly Vector2 Point;
        internal readonly float Distance;
        internal readonly Collider2D Shape;

        internal LanceContact(HealthManager enemy, HealthManager part, Vector2 point, float distance, Collider2D shape)
        {
            Enemy = enemy; Part = part; Point = point; Distance = distance; Shape = shape;
        }
    }

    private readonly struct LanceShape
    {
        internal readonly Collider2D Shape;
        internal readonly HealthManager Enemy;
        internal readonly Vector2 Offset;
        internal readonly Vector2 Extent;
        internal readonly float Angle;

        internal LanceShape(Collider2D shape, HealthManager enemy, Vector2 offset, Vector2 extent, float angle)
        {
            Shape = shape; Enemy = enemy; Offset = offset; Extent = extent; Angle = angle;
        }
    }

    private readonly struct LanceScore
    {
        internal readonly HealthManager? Main;
        internal readonly bool Boss;
        internal readonly int Count;
        internal readonly float Error;
        internal readonly float Angle;

        internal LanceScore(HealthManager? main, bool boss, int count, float error, float angle)
        {
            Main = main; Boss = boss; Count = count; Error = error; Angle = angle;
        }

        internal bool Beats(LanceScore other)
        {
            if (Boss != other.Boss) return Boss;
            if (Count != other.Count) return Count > other.Count;
            if (Mathf.Abs(Error - other.Error) > 0.00001f) return Error < other.Error;
            return Mathf.Abs(Angle) < Mathf.Abs(other.Angle);
        }
    }

    private sealed class LanceAttackState
    {
        internal readonly int Power;
        internal readonly HealthManager? Primary;
        internal readonly HashSet<int> Hit = new();
        internal LanceContact Target;
        internal float Travelled;

        internal LanceAttackState(int power, HealthManager? primary)
        {
            Power = power;
            Primary = primary;
        }
    }

    private readonly Dictionary<uint, WebContactCooldown> webContacts = new();
    private readonly List<Vector2> webHitsBuffer = new(4);
    private readonly List<Collider2D> comboShapes = new(32);
    private readonly Dictionary<HealthManager, (HealthManager Part, Vector2 Point)> comboTargets = new();
    private readonly List<RaycastHit2D> lineHits = new(16);
    private readonly List<Collider2D> lanceInside = new(8);
    private readonly List<LanceShape> lanceShapes = new(24);
    private readonly Dictionary<HealthManager, bool> lanceBosses = new();
    private readonly Dictionary<HealthManager, (float Error, float Along)> lanceScores = new();
    private readonly Dictionary<HealthManager, LanceContact> lanceNearest = new();
    private readonly List<LanceContact> lanceContacts = new(16);
    private float nextComboShakeAt;

    private static DamageEnemies? FindLanceDamager(GameObject actor)
    {
        var root = actor.transform.Find("Special Attacks/Needle Throw");
        if (root == null) return null;
        var damagers = root.GetComponentsInChildren<DamageEnemies>(true);
        for (int i = 0; i < damagers.Length; i++)
            if (damagers[i] != null && damagers[i].name == "Needle Damage") return damagers[i];
        return null;
    }

    private void FindComboShapes(Vector2 a, Vector2 b, float radius)
    {
        comboShapes.Clear();
        var delta = b - a;
        float length = delta.magnitude;
        var filter = new ContactFilter2D { useTriggers = true };
        filter.SetLayerMask(1 << (int)PhysLayers.ENEMIES);
        if (length > 0.001f)
        {
            Physics2D.OverlapCapsule(
                (a + b) * 0.5f,
                new Vector2(length + 2f * radius, 2f * radius),
                CapsuleDirection2D.Horizontal,
                Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg,
                filter,
                comboShapes);
        }
        else
        {
            Physics2D.OverlapCircle(a, radius, filter, comboShapes);
        }
    }

    private static bool TryResolveComboEnemy(Collider2D? shape, out HealthManager part, out HealthManager enemy)
    {
        part = enemy = null!;
        if (shape == null) return false;
        var combat = SilkConnectApi.Combat;
        if (combat == null) return false;
        var hm = shape.GetComponentInParent<HealthManager>();
        if (hm == null || !hm.isActiveAndEnabled || hm.isDead || hm.IsInvincible) return false;
        var primary = combat.ResolvePrimaryEnemy(shape) ?? hm;
        if (primary == null || !primary.isActiveAndEnabled || primary.isDead || primary.hp <= 0) return false;
        part = hm;
        enemy = primary;
        return true;
    }

    private static bool IsLiveTarget(LanceContact hit) =>
        hit.Enemy != null && hit.Enemy.isActiveAndEnabled && !hit.Enemy.isDead && hit.Enemy.hp > 0 &&
        hit.Part != null && hit.Part.isActiveAndEnabled && !hit.Part.isDead && !hit.Part.IsInvincible &&
        hit.Shape != null && hit.Shape.isActiveAndEnabled;

    private bool ApplyAuthoritativeComboHit(HealthManager part, HealthManager primary, int damage, float originX, ushort contributorId)
    {
        var hero = HeroController.UnsafeInstance;
        var combat = SilkConnectApi.Combat;
        if (hero == null || combat == null || damage <= 0 || primary == null || part == null) return false;
        if (!combat.IsLocalAuthority(primary) && !combat.IsLocalAuthority(part)) return false;
        var hit = new HitInstance
        {
            Source = hero.gameObject,
            IsHeroDamage = true,
            IsFirstHit = true,
            AttackType = AttackTypes.Generic,
            DamageDealt = damage,
            Multiplier = 1f,
            Direction = primary.transform.position.x >= originX ? 0f : 180f,
            SilkGeneration = HitSilkGeneration.None
        };
        bool ok = combat.TryApplyCoopDamage(part, hit, contributorId, out int applied) && (applied > 0 || primary.isDead);
        if (ok) log($"[coop-actions] combo.hit enemy={primary.name} damage={applied} contributor={contributorId} hp={primary.hp}");
        return ok;
    }

    private bool PierceReachable(Vector2 origin, Vector2 path, Vector2 point)
    {
        float along = Vector2.Dot(point - origin, path);
        if (along < 0f) return false;
        var start = path.sqrMagnitude > 0f ? origin + path * Mathf.Clamp01(along / path.sqrMagnitude) : origin;
        if ((point - start).sqrMagnitude < 0.0001f) return true;
        lineHits.Clear();
        Physics2D.Linecast(start, point, new ContactFilter2D().NoFilter(), lineHits);
        for (int i = 0; i < lineHits.Count; i++)
        {
            if (lineHits[i].collider != null && BlocksComboSilk(lineHits[i].collider)) return false;
        }
        return true;
    }

    private static bool BlocksComboSilk(Collider2D c) =>
        (c.gameObject.layer == (int)PhysLayers.TERRAIN && !c.isTrigger) ||
        c.GetComponentInParent<TransitionPoint>() != null ||
        c.GetComponentInParent<SceneTransitionZoneBase>() != null ||
        c.GetComponentInParent<Gate>() != null ||
        c.GetComponentInParent<TempGate>() != null ||
        c.GetComponentInParent<TimelineGate>() != null;

    private static bool StopsLance(Collider2D shape) =>
        shape != null && !shape.CompareTag("Piercable Terrain") && BlocksComboSilk(shape);

    private float LanceClear(Vector2 origin, Vector2 axis, float range)
    {
        if (range <= 0f) return 0f;
        var filter = new ContactFilter2D().NoFilter();
        filter.SetLayerMask(~((1 << (int)PhysLayers.ENEMIES) | (1 << (int)PhysLayers.PLAYER) | (1 << (int)PhysLayers.HERO_BOX)));
        lanceInside.Clear();
        Physics2D.OverlapPoint(origin, filter, lanceInside);
        for (int i = 0; i < lanceInside.Count; i++)
            if (StopsLance(lanceInside[i])) return 0f;

        lineHits.Clear();
        Physics2D.Linecast(origin, origin + axis * range, filter, lineHits);
        for (int i = 0; i < lineHits.Count; i++)
            if (StopsLance(lineHits[i].collider)) range = Mathf.Min(range, lineHits[i].distance);
        return range;
    }

    private bool ClearGuardLine(Vector2 from, Vector2 to)
    {
        var path = to - from;
        float mag = path.magnitude;
        if (mag < 0.001f) return true;
        return LanceClear(from, path / mag, mag) + 0.001f >= mag;
    }

    private bool TouchesSpin(Collider2D shape, Vector2 centre, float age, bool right, out Vector2 point)
    {
        float ang = PierceSpinTracker.Angle(age);
        for (int i = 0; i <= 16; i++)
        {
            float t = ang + Mathf.PI * (i / 16f - 0.5f);
            var edge = centre + new Vector2((right ? 1f : -1f) * Mathf.Cos(t), Mathf.Sin(t)) * PierceSpinTracker.Radius;
            point = shape.ClosestPoint(edge);
            if ((point - edge).sqrMagnitude <= PierceSpinTracker.Margin * PierceSpinTracker.Margin &&
                PierceReachable(centre, Vector2.zero, point))
                return true;
        }
        point = default;
        return false;
    }

    private Vector2? StrikeCombo(
        ComboForm form,
        Vector2 a,
        Vector2 b,
        float radius,
        int damage,
        uint token,
        ushort contributorId,
        bool burst = false,
        PierceSpinTracker? spin = null,
        float spinAge = 0f,
        bool right = true)
    {
        var combat = SilkConnectApi.Combat;
        var delta = b - a;
        float length = delta.magnitude;
        if (combat == null || !float.IsFinite(length) || !float.IsFinite(radius) || radius <= 0f || token == 0)
            return null;

        FindComboShapes(a, b, radius);
        comboTargets.Clear();
        for (int i = 0; i < comboShapes.Count; i++)
        {
            var shape = comboShapes[i];
            if (!TryResolveComboEnemy(shape, out var part, out var enemy)) continue;
            if (!combat.IsLocalAuthority(enemy) && !combat.IsLocalAuthority(part)) continue;

            var origin = a;
            if (form == ComboForm.Web && length > 0f)
            {
                float along = Vector2.Dot((Vector2)shape.bounds.center - a, delta) / delta.sqrMagnitude;
                origin += delta * Mathf.Clamp01(along);
            }

            Vector2 point;
            if (spin != null)
            {
                if (spin.Damage(enemy.GetInstanceID(), spinAge) == 0 || !TouchesSpin(shape, a, spinAge, right, out point))
                    continue;
            }
            else
            {
                point = shape.ClosestPoint(origin);
                if (form == ComboForm.Pierce && !PierceReachable(a, delta, point)) continue;
            }

            if (!comboTargets.TryGetValue(enemy, out var prev) ||
                (point - a).sqrMagnitude < (prev.Point - a).sqrMagnitude)
            {
                comboTargets[enemy] = (part, point);
            }
        }
        comboShapes.Clear();

        WebContactCooldown? webCd = null;
        if (form == ComboForm.Web && !webContacts.TryGetValue(token, out webCd))
            webContacts[token] = webCd = new WebContactCooldown();

        bool canSnare = length > 0f && form is (ComboForm.Web or ComboForm.Sever) && network.EffectiveRules.CoopCrossSilk;
        bool moveTarget = form == ComboForm.Sever || (!burst && form is ComboForm.Storm or ComboForm.Corridor);

        Vector2? nearest = null;
        foreach (var kv in comboTargets)
        {
            var enemy = kv.Key;
            var hit = kv.Value;
            if (enemy == null || hit.Part == null || !enemy.isActiveAndEnabled || enemy.isDead || enemy.hp <= 0)
                continue;
            if (webCd != null && !webCd.Enter(enemy.GetInstanceID(), Time.time)) continue;

            int id = spin == null ? 0 : enemy.GetInstanceID();
            int amount = spin?.Damage(id, spinAge) ?? damage;
            if (amount <= 0 || !ApplyAuthoritativeComboHit(hit.Part, enemy, amount, a.x, contributorId))
                continue;

            spin?.Confirm(id, spinAge);
            if (webCd != null && webHitsBuffer.Count < 4) webHitsBuffer.Add(hit.Point);
            if (!nearest.HasValue || (hit.Point - a).sqrMagnitude < (nearest.Value - a).sqrMagnitude)
                nearest = hit.Point;

            if (enemy == null || enemy.isDead || enemy.hp <= 0 || !enemy.isActiveAndEnabled) continue;
            if (canSnare) crossSilk.TryExternalSnareCapture(enemy, token, a, b, isWeb: webCd != null);
            if (moveTarget) MoveComboTarget(enemy, form, a, delta);
        }
        comboTargets.Clear();
        return nearest;
    }

    private void MoveComboTarget(HealthManager enemy, ComboForm form, Vector2 start, Vector2 delta)
    {
        if (SilkConnectApi.Combat?.IsBossEnemy(enemy) == true) return;
        if (!enemy.TryGetComponent<Rigidbody2D>(out var body) || !body.simulated || body.bodyType != RigidbodyType2D.Dynamic)
            return;
        var speed = body.linearVelocity;
        if (form == ComboForm.Sever)
        {
            if (body.gravityScale > 0f) body.linearVelocity = new Vector2(speed.x, Mathf.Max(10f, speed.y));
        }
        else
        {
            float t = delta.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(body.position - start, delta) / delta.sqrMagnitude) : 0f;
            var toward = start + delta * t - body.position;
            body.linearVelocity = Vector2.MoveTowards(speed, Vector2.ClampMagnitude(toward * 4f, 6f), 3f);
        }
    }

    private bool IsLanceOpen(ComboCastRecord spear, ComboCastRecord storm, NumVec2 entry)
    {
        var hero = HeroController.UnsafeInstance;
        if (hero == null) return false;
        var start = ToUnity(spear.Start.Position);
        var eye = SpearFlightRules.EntryEye(spear, storm, entry);
        var end = ToUnity(SpiralLanceRules.Origin(spear.Start.Position, eye));
        var path = end - ToUnity(entry);
        var side = spear.Start.FacingRight ? Vector2.right : Vector2.left;
        float distance = Mathf.Abs(entry.X - start.x);
        return LanceClear(start, side, distance) >= distance &&
            LanceClear(end, side, 0.01f) >= 0.01f &&
            (path.magnitude < 0.001f || LanceClear(ToUnity(entry), path.normalized, path.magnitude) >= path.magnitude) &&
            FindLanceDamager(hero.gameObject) is { damageDealt: > 0 };
    }

    private LanceAttackState? BeginLance(NumVec2 a, NumVec2 b, NumVec2 entry, out NumVec2 outC, out NumVec2 outD, out LanceStateData state)
    {
        outC = entry;
        outD = default;
        state = default;
        var hero = HeroController.UnsafeInstance;
        var template = hero != null ? FindLanceDamager(hero.gameObject) : null;
        if (template == null || template.damageDealt <= 0) return null;

        var origin = ToUnity(SpiralLanceRules.Origin(a, b));
        float gap = origin.x - a.X;
        float reach = SpiralLanceRules.Reach - Mathf.Abs(gap);
        var (ax, range, main) = AimLance(origin, Mathf.Sign(gap), reach);
        if (range < 0.01f) return null;

        float span = 19.74f;
        if (template.TryGetComponent<BoxCollider2D>(out var blade))
        {
            float measured = Mathf.Abs(blade.size.x * blade.transform.lossyScale.x);
            if (measured > 1f && measured <= 10f) span = measured * 3f;
        }
        outD = ToNum(origin + ax * range);
        state = new LanceStateData(span, main != null, range < reach - 0.001f);
        return new LanceAttackState(Mathf.RoundToInt(template.damageDealt * 2.2f), main);
    }

    private bool LanceTouch(Collider2D shape, Vector2 origin, Vector2 axis, float from, float to, float limit, out Vector2 point)
    {
        point = default;
        const float r = SpiralLanceRules.Radius;
        for (float x = from; x <= to;)
        {
            var centre = origin + axis * x;
            var closest = shape.ClosestPoint(centre);
            float gap = (closest - centre).magnitude - r;
            if (gap <= 0f)
            {
                var path = closest - origin;
                float dist = Vector2.Dot(path, axis);
                float mag = path.magnitude;
                if (dist >= 0f && dist <= limit + 0.001f &&
                    (mag < 0.001f || LanceClear(origin, path / mag, mag) + 0.001f >= mag))
                {
                    point = closest;
                    return true;
                }
            }
            if (x >= to) break;
            x = Mathf.Min(to, x + Mathf.Max(0.08f, gap));
        }
        return false;
    }

    private LanceScore ScoreLance(Vector2 origin, Vector2 axis, float angle, float range, bool exact)
    {
        lanceScores.Clear();
        float ax = Mathf.Abs(axis.x), ay = Mathf.Abs(axis.y);
        for (int i = 0; i < lanceShapes.Count; i++)
        {
            var cand = lanceShapes[i];
            var delta = cand.Offset;
            var ext = cand.Extent;
            float along = Vector2.Dot(delta, axis);
            float reach = ax * ext.x + ay * ext.y + SpiralLanceRules.Radius;
            float lateral = Mathf.Abs(delta.x * axis.y - delta.y * axis.x);
            float width = ay * ext.x + ax * ext.y;
            if (along <= 0f || along - reach > range || lateral > width + SpiralLanceRules.Radius) continue;
            if (exact && !LanceTouch(cand.Shape, origin, axis, Mathf.Max(0f, along - reach), Mathf.Min(range, along + reach), range, out _))
                continue;
            float miss = lateral / Mathf.Max(0.45f, width);
            if (!lanceScores.TryGetValue(cand.Enemy, out var best) || miss < best.Error)
                lanceScores[cand.Enemy] = (miss, along);
        }

        HealthManager? main = null;
        bool boss = false;
        float farthest = 0f;
        float error = 0.000015f * angle * angle;
        foreach (var kv in lanceScores)
        {
            bool prio = lanceBosses[kv.Key];
            error += (prio ? 8f : 1f) * kv.Value.Error * kv.Value.Error;
            if ((boss && !prio) || (boss == prio && kv.Value.Along <= farthest)) continue;
            main = kv.Key;
            boss = prio;
            farthest = kv.Value.Along;
        }
        return new LanceScore(main, boss, lanceScores.Count, error, angle);
    }

    private (Vector2 Axis, float Range, HealthManager? Main) AimLance(Vector2 origin, float side, float range)
    {
        var direction = Vector2.right * side;
        float limit = LanceClear(origin, direction, range);
        var best = default(LanceScore);
        FindComboShapes(origin, origin, range + SpiralLanceRules.Radius);
        lanceShapes.Clear();
        lanceBosses.Clear();

        for (int i = 0; i < comboShapes.Count; i++)
        {
            var shape = comboShapes[i];
            if (shape == null) continue;
            var bounds = shape.bounds;
            var offset = (Vector2)bounds.center - origin;
            float ang = Mathf.Atan2(offset.y, side * offset.x) * Mathf.Rad2Deg;
            if (side * offset.x <= 0f || Mathf.Abs(ang) > SpiralLanceRules.AngleLimit ||
                !TryResolveComboEnemy(shape, out _, out var enemy))
                continue;
            if (!lanceBosses.ContainsKey(enemy))
                lanceBosses[enemy] = SilkConnectApi.Combat?.IsBossEnemy(enemy) == true;
            lanceShapes.Add(new LanceShape(shape, enemy, offset, bounds.extents, ang));
        }
        comboShapes.Clear();

        void Consider(float deg)
        {
            float rad = deg * Mathf.Deg2Rad;
            var ax = new Vector2(side * Mathf.Cos(rad), Mathf.Sin(rad));
            if (!ScoreLance(origin, ax, deg, range, false).Beats(best)) return;
            float stop = LanceClear(origin, ax, range);
            if (stop < 0.01f) return;
            var score = ScoreLance(origin, ax, deg, stop, true);
            if (!score.Beats(best)) return;
            direction = ax;
            limit = stop;
            best = score;
        }

        for (int i = 0; i < lanceShapes.Count; i++) Consider(lanceShapes[i].Angle);
        if (lanceShapes.Count != 0)
        {
            for (float a = -SpiralLanceRules.AngleLimit; a <= SpiralLanceRules.AngleLimit; a += 0.25f)
                Consider(a);
        }

        lanceShapes.Clear();
        lanceBosses.Clear();
        lanceScores.Clear();
        return (direction, limit, best.Main);
    }

    private void CollectLanceHits(Vector2 origin, Vector2 axis, float from, float to, float limit, List<LanceContact> output)
    {
        output.Clear();
        limit = LanceClear(origin, axis, limit);
        to = Mathf.Min(to, limit);
        if (from >= to) return;

        FindComboShapes(origin + axis * from, origin + axis * to, SpiralLanceRules.Radius);
        lanceNearest.Clear();
        for (int i = 0; i < comboShapes.Count; i++)
        {
            var shape = comboShapes[i];
            if (!TryResolveComboEnemy(shape, out var part, out var enemy) ||
                Vector2.Dot((Vector2)shape.bounds.center - origin, axis) <= 0f ||
                !LanceTouch(shape, origin, axis, from, to, limit, out var pt))
                continue;
            float dist = Vector2.Dot(pt - origin, axis);
            if (!lanceNearest.TryGetValue(enemy, out var prior) || dist < prior.Distance)
                lanceNearest[enemy] = new LanceContact(enemy, part, pt, dist, shape);
        }
        comboShapes.Clear();
        foreach (var hit in lanceNearest.Values) output.Add(hit);
        lanceNearest.Clear();
        output.Sort((a, b) => a.Distance.CompareTo(b.Distance));
    }

    private void UpdateLance(ComboEffect fx, ComboShowData show)
    {
        if (!show.Lance.Follows(fx.Show.Lance)) return;
        int prevSteps = fx.Show.Lance.Steps;
        fx.Show = show;
        ShowLanceContact(fx, show, prevSteps);
    }

    private void ShowLanceContact(ComboEffect fx, ComboShowData show, int prevSteps)
    {
        var state = show.Lance;
        if (state.HasPass) fx.View.LanceHit(ToUnity(state.Pass), 0f);
        if (state.Steps == 4 && prevSteps != 4) TryCameraShake();
    }

    private void TryCameraShake()
    {
        if (Time.time < nextComboShakeAt) return;
        nextComboShakeAt = Time.time + 0.15f;
        try
        {
            var shake = GameCameras.instance?.cameraShakeFSM;
            if (shake != null && shake.ActiveStateName == "Resting")
                shake.SendEvent("AverageShake");
        }
        catch { }
    }

    private bool StillPinned(LanceContact hit, Vector2 origin, Vector2 axis, float pin)
    {
        if (!IsLiveTarget(hit)) return false;
        var tip = origin + axis * pin;
        var pt = hit.Shape.ClosestPoint(tip);
        var path = pt - origin;
        float mag = path.magnitude;
        return (pt - tip).sqrMagnitude <= SpiralLanceRules.Radius * SpiralLanceRules.Radius &&
            (mag < 0.001f || LanceClear(origin, path / mag, mag) >= mag);
    }

    private void DrillLance(ComboEffect fx, LanceAttackState attack, Vector2 origin, Vector2 axis, float age)
    {
        var state = fx.Show.Lance;
        var hit = attack.Target;
        if (StillPinned(hit, origin, axis, state.Pin))
        {
            if (!state.Due(age)) return;
            if (ApplyAuthoritativeComboHit(hit.Part, hit.Enemy, SpiralLanceRules.Damage(attack.Power, state.Steps), origin.x, fx.Show.FirstPeer))
            {
                state = state.Strike(age, state.Pin);
                if (IsLiveTarget(hit))
                {
                    BroadcastCombo(fx.Show.WithPhase(ComboPhase.Live, lance: state), fx.Pair);
                    return;
                }
            }
        }
        BroadcastCombo(fx.Show.WithPhase(ComboPhase.Live, lance: state.Release(age)), fx.Pair);
    }

    private void PierceLance(ComboEffect fx, LanceAttackState attack, Vector2 origin, Vector2 axis, float range, float distance, float age)
    {
        if (distance <= attack.Travelled) return;
        CollectLanceHits(origin, axis, attack.Travelled, distance, range, lanceContacts);
        for (int i = 0; i < lanceContacts.Count; i++)
        {
            var hit = lanceContacts[i];
            if (!IsLiveTarget(hit) || !attack.Hit.Add(hit.Enemy.GetInstanceID())) continue;
            bool primary = hit.Enemy == attack.Primary;
            int amount = primary ? SpiralLanceRules.Damage(attack.Power, 0) : attack.Power;
            if (!ApplyAuthoritativeComboHit(hit.Part, hit.Enemy, amount, origin.x, fx.Show.FirstPeer)) continue;

            var state = fx.Show.Lance;
            if (!primary)
            {
                BroadcastCombo(fx.Show.WithPhase(ComboPhase.Live, lance: state.WithPass(age, ToNum(hit.Point))), fx.Pair);
                continue;
            }
            attack.Target = hit;
            distance = Mathf.Clamp(hit.Distance + 0.4f, attack.Travelled, range);
            state = state.Strike(age, distance);
            if (!IsLiveTarget(hit)) state = state.Release(age);
            BroadcastCombo(fx.Show.WithPhase(ComboPhase.Live, lance: state), fx.Pair);
            break;
        }
        lanceContacts.Clear();
        attack.Travelled = distance;
    }

    private void TickLance(ComboEffect fx, GameObject spearObj, GameObject casterObj, float age, int index, bool isHost)
    {
        var show = fx.Show;
        var origin = ToUnity(SpiralLanceRules.Origin(show.A, show.B));
        var path = ToUnity(show.D) - origin;
        float range = path.magnitude;
        if (range < 0.001f) { RemoveCombo(index); return; }
        var axis = path / range;
        age = Mathf.Max(age, show.Lance.Age);
        var travel = SpiralLanceRules.Sample(age, range, show.Lance);

        if (isHost && fx.Lance is { } attack)
        {
            if (fx.Pair is { Cancelled: true } && travel.Drive < 0f)
            {
                BroadcastCombo(show.WithPhase(ComboPhase.Stop), fx.Pair);
                return;
            }
            if (show.Lance.Drilling) DrillLance(fx, attack, origin, axis, age);
            else if (travel.Drive >= 0f) PierceLance(fx, attack, origin, axis, range, travel.Tip, age);
            show = fx.Show;
            travel = SpiralLanceRules.Sample(age, range, show.Lance);
        }

        var state = show.Lance;
        float elapsed = age - travel.Pause;
        float hold = Mathf.Max(0f, travel.Drive - travel.Duration);
        if (hold > 0.47f)
        {
            RemoveCombo(index);
            return;
        }

        float head = travel.Tip;
        float fire = Mathf.Sign(axis.x);
        if (travel.Drive < 0f)
        {
            float turn = Mathf.SmoothStep(0f, 1f, age / 0.082f);
            float ang = Mathf.Atan2(axis.y, Mathf.Abs(axis.x)) * turn;
            axis = new Vector2(fire * Mathf.Cos(ang), Mathf.Sin(ang));
            head = Mathf.Lerp(-2.45f, head, Mathf.SmoothStep(0f, 1f, age / 0.079f));
        }

        float gap = Mathf.Abs(origin.x - show.A.X);
        float tail = -Mathf.Lerp(gap - 1.3f, 3.1f, Mathf.SmoothStep(0f, 1f, elapsed / 0.22f));
        if (axis.y > 0.095f) tail = Mathf.Max(tail, -0.94f / axis.y);
        tail = Mathf.Max(tail, head - Mathf.Min(state.Span, range + 1.7f));
        tail = Mathf.SmoothStep(tail, head, (hold - 0.092f) / 0.234f);

        fx.View.DrawLance(spearObj, casterObj, new LancePose(
            origin, ToUnity(show.B), ToUnity(show.C), axis,
            origin + axis * head, origin + axis * tail, origin + axis * state.Pin,
            age, travel.Drive, travel.Duration, travel.Pause,
            state.Steps == 0 ? -1f : age - state.Inserted,
            state.Released == 0f ? -1f : age - state.Released,
            age - state.Pulse, state.Solid, state.Locked, state.Steps));
    }
}

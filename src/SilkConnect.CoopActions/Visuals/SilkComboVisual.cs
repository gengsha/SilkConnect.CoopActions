// Core procedural renderer for Phase 3 2-player Silk Combos:
// - HunterString (Silk Web / 天罗地网)
// - Sever (Broken-String Slash / 断弦斩)
// - VoidRift (Pierce / 穿云破阵 trail & spinning orbit blade)
// - DoubleStitch (双面绣 needle strike & cut)
// Additional partial files render TwinStorm/Corridor, SpiralLance, StormGuard, and RuneSurge.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/SilkComboView.cs, HunterStringView.cs, VoidRiftView.cs, DoubleStitchView.cs
// Copyright (c) JadeWithinInk & SSMP contributors.

using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal sealed partial class SilkComboVisual : SilkMesh
{
    internal const float RiftDuration = 0.57f;
    private static readonly Color StitchInk = new(0.036f, 0.049f, 0.082f);

    private Vector3 axis, normal;
    private float half;
    private bool? sounded;
    private bool failed;
    private float beatAt = float.NegativeInfinity;
    private Vector2? contact;
    private float stitchCutAt = float.PositiveInfinity;

    private TwinStormPart? stormPart;
    private HunterStringPart? hunterPart;
    private VoidRiftPart? riftPart;
    private SpiralLancePart? lancePart;
    private StormGuardPart? guardPart;
    private RuneSurgePart? runePart;

    internal SilkComboVisual() : base("SilkConnect SilkCombo", 10) { }

    internal void StormBeat(Vector2? point, float age = 0f)
    {
        beatAt = Time.time - age;
        contact = point;
    }

    internal void WebHit(Vector2 point, float elapsed = 0f)
    {
        if (failed || elapsed >= HunterStringPart.HitLife) return;
        hunterPart ??= new HunterStringPart(this);
        hunterPart.Hit(point, Time.time - Max(0f, elapsed));
    }

    internal void CutDoubleStitch() => stitchCutAt = Min(stitchCutAt, Time.time);

    internal void DrawPierceTrail(GameObject dart, GameObject caster, Vector2 entry, Vector2 tip, Vector2 storm, float age)
    {
        if (failed) return;
        try
        {
            riftPart ??= new VoidRiftPart(this);
            riftPart.Draw(entry, tip, storm, tip, age, -1f, false, tip);
            riftPart.Visibility.ApplyRift(dart, caster, age);
        }
        catch
        {
            Fail();
        }
    }

    internal void SetRiftVisibility(GameObject dart, GameObject caster, float age)
    {
        if (!failed) riftPart?.Visibility.ApplyRift(dart, caster, age + VoidRiftPart.TravelTime);
    }

    internal void Draw(
        ComboShowData show,
        Vector3 a,
        Vector3 b,
        Vector3 c,
        Vector3 d,
        float age,
        StormMotionTracker? motion = null,
        Vector2 carrier = default)
    {
        if (failed) return;
        var form = show.Form;
        float duration = show.Duration;
        float fold = motion?.Fold(Time.time) ?? 0f;
        bool burst = show.Phase == ComboPhase.Burst;
        if (age < 0f || age >= duration || fold >= 1f)
        {
            Hide();
            return;
        }
        try
        {
            if (form == ComboForm.DoubleStitch)
            {
                DrawDoubleStitch(show, a, b, c, d, age);
                return;
            }
            if (form == ComboForm.Pierce)
            {
                riftPart ??= new VoidRiftPart(this);
                riftPart.Draw(a, b, c, burst ? d : b, age + VoidRiftPart.TravelTime, age, burst, carrier);
                if (sounded != burst && age < 0.18f) Chime(form, burst ? d : b, burst);
                sounded = burst;
                return;
            }

            var centre = (a + b) * 0.5f;
            Orient((Vector2)(b - a));
            centre.z = a.z - 0.21f;
            if (!Begin(centre)) return;

            float t = age / duration;
            float fade = SmoothStep(0f, 1f, (duration - age) / 0.14f);
            float delay = form == ComboForm.Sever ? 0.08f : 0f;

            if (form is ComboForm.Storm or ComboForm.Corridor)
            {
                stormPart ??= new TwinStormPart(this);
                float effAge = motion?.Age(Time.time) ?? age;
                float elapsed = Time.time - beatAt;
                float beat = elapsed < SilkComboEngine.StormInterval ? elapsed : Repeat(effAge, SilkComboEngine.StormInterval);
                Vector2? hitSpot = elapsed < 0.10f && contact.HasValue ? contact.Value - (Vector2)centre : null;
                stormPart.Draw(show, effAge, motion, fold, fade, beat, hitSpot);
            }
            else if (form == ComboForm.Web)
            {
                hunterPart ??= new HunterStringPart(this);
                hunterPart.Draw(centre, age, duration - age);
            }
            else if (form == ComboForm.Sever)
            {
                DrawSever(age / delay, t);
            }

            Finish();
            if (sounded != burst && age >= delay)
            {
                sounded = burst;
                if (age - delay < 0.18f) Chime(form, centre, burst);
            }
        }
        catch
        {
            Fail();
        }
    }

    private void Fail()
    {
        failed = true;
        riftPart?.Visibility.Clear();
        lancePart?.Visibility.Clear();
        guardPart?.Visibility.Clear();
        runePart?.Visibility.Clear();
        DisposeMesh();
    }

    private void Orient(Vector2 span)
    {
        half = span.magnitude * 0.5f;
        axis = half < 0.001f ? Vector3.right : (Vector3)span.normalized;
        normal = new Vector3(-axis.y, axis.x);
    }

    private void DrawSever(float beat, float t)
    {
        float pull = SmoothStep(0f, 1f, beat);
        float cut = SmoothStep(0f, 1f, (beat - 1f) / 2.1f);
        float flash = 1f - cut;
        for (int side = -1; side <= 1; side += 2)
        {
            for (int i = 0; i <= 40; i++)
            {
                float u = i / 40f;
                float bow = Sin(PI * u) * (0.34f * (1f - pull) + 0.46f * cut);
                Path[i] = axis * ((2f * u - 1f) * half) + normal * (side * bow);
            }
            Thread(41, 0.064f, Gold, 1f - t);
            var front = axis * (side * half * cut);
            Glow(front, axis, normal, 1.6f, 0.53f, Gold, 1f - t);
            Glint(front, axis, normal, 0.47f, White, 1f - t);
        }
        Path[0] = -axis * half;
        Path[1] = Vector3.zero;
        Path[2] = axis * half;
        Thread(3, 0.28f, Gold, pull * flash, 0.62f);
        Stroke(3, 0.11f, White, pull * flash, 0.62f);
    }

    private void DrawDoubleStitch(ComboShowData show, Vector2 wind, Vector2 hitContact, Vector2 flight, Vector2 target, float age)
    {
        if (!Begin((Vector3)hitContact + Vector3.back * 0.43f)) return;
        bool hit = show.Phase == ComboPhase.Burst;
        bool last = show.StitchIndex == 3;
        float side = show.StitchIndex == 2 ? -1f : 1f;
        var dir = (flight + (wind - target).normalized * 0.65f).normalized;
        var perp = new Vector2(-dir.y, dir.x);
        float pull = hit ? 1f : SmoothStep(0f, 1f, age / show.Duration);
        float pierce = hit ? SmoothStep(0f, 1f, age / 0.083f) : 0f;
        if (pierce < 1f)
        {
            var back = (dir + perp * (last ? -0.08f : side * 0.32f)).normalized;
            var rise = perp * (side * (1f - pull));
            var tip = (wind - hitContact) * (0.66f * (1f - pull)) + rise * 0.51f - back * (pierce * 1.33f);
            float length = (0.29f + pull * (last ? 1.38f : 1.02f)) * (1f - 0.36f * pierce);
            var tail = tip + back * length;
            float light = (0.47f + 0.53f * pull) * (1f - pierce);
            var root = wind - hitContact + perp * (0.58f * side);
            StitchStrand(root, tail, perp * (side * (0.17f + 0.64f * (1f - pull))), 0.066f, light);
            StitchStrand(root + dir * 0.38f, tail, perp * (-0.39f * side), 0.034f, light * 0.72f);
            StitchNail(tip, tail, back, last ? 0.116f : 0.089f, light);
        }
        if (hit)
        {
            var mark = Vector2.ClampMagnitude(target - hitContact, 0.43f);
            float release = last ? age - 0.015f : Time.time - stitchCutAt;
            float split = SmoothStep(0f, 1f, release / (last ? 0.17f : 0.095f));
            float thread = SmoothStep(0f, 1f, (show.Duration - age) / 0.105f) * (1f - split);
            var slope = last ? dir : dir * 0.8f + perp * (0.6f * side);
            var bend = new Vector2(-slope.y, slope.x);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var outwards = slope * sign;
                var curl = bend * (side * sign);
                var inner = mark + (outwards * 0.88f + curl * 0.49f) * split;
                var outer = mark + outwards * (0.57f + 0.17f * pierce + 0.74f * split);
                StitchStrand(inner, outer, curl * (0.059f - 0.38f * split), 0.064f, thread, 0.62f + 0.38f * split);
                if (last && split > 0f && split < 1f)
                {
                    var end = outer + curl * (0.18f + 0.53f * split);
                    StitchStrand(end - outwards * 0.36f, end, curl * -0.081f, 0.044f, Sin(PI * split));
                }
            }
            Glint(Vector3.zero, dir, perp, last ? 0.78f : 0.56f, White, 1f - SmoothStep(0f, 1f, age / 0.075f));
            if (sounded != true && age < 0.1f) Chime(show.Form, hitContact, true, show.StitchIndex);
            sounded = true;
        }
        Finish();
    }

    private void StitchNail(Vector2 tip, Vector2 tail, Vector2 dir, float width, float light)
    {
        var perp = new Vector2(-dir.y, dir.x);
        var shoulder = Vector2.Lerp(tip, tail, 0.76f);
        var ink = StitchInk; ink.a = 0.84f * light;
        var ivory = White; ivory.a = light;
        var shade = new Color(0.68f, 0.75f, 0.84f, light);
        Glow((tip + tail) * 0.5f, dir, perp, 1.23f, 0.34f, White, 0.34f * light);
        for (int side = -1; side <= 1; side += 2)
        {
            var edge = perp * side;
            var guard = shoulder + edge * width;
            var outer = guard + edge * 0.039f;
            Triangle(tip - dir * 0.08f, outer, tail + dir * 0.05f, ink);
            Triangle(tip, guard, tail, ivory, side > 0 ? ivory : shade, ivory);
            StitchStrand(guard, tail + edge * 0.17f, -edge * 0.075f, 0.062f, light);
        }
    }

    private void StitchStrand(Vector2 from, Vector2 to, Vector2 bow, float width, float alpha, float taper = 1f)
    {
        if (alpha <= 0.001f) return;
        for (int i = 0; i <= 12; i++)
        {
            float t = i / 12f;
            Path[i] = Vector2.Lerp(from, to, t) + bow * (4f * t * (1f - t));
        }
        Stroke(13, width + 0.048f, StitchInk, alpha * 0.66f, taper);
        Stroke(13, width, White, alpha, taper);
    }

    private static void Chime(ComboForm form, Vector3 centre, bool burst, int stitchIndex = 0)
    {
        try
        {
            var sound = GlobalSettings.Effects.NailClashParrySound;
            if (sound.Clip == null) return;
            if (form == ComboForm.DoubleStitch)
            {
                sound.PitchMin = sound.PitchMax = stitchIndex switch { 1 => 1.28f, 2 => 1.43f, _ => 1.02f };
                sound.Volume *= stitchIndex == 3 ? 0.47f : 0.29f;
            }
            else
            {
                sound.PitchMin = sound.PitchMax = burst ? 1.34f : form switch
                {
                    ComboForm.Web => 1.49f,
                    ComboForm.Storm or ComboForm.Corridor => 0.79f,
                    _ => 0.97f
                };
                sound.Volume *= form == ComboForm.Web ? 0.24f : 0.54f;
            }
            sound.SpawnAndPlayOneShot(centre);
        }
        catch { }
    }

    internal void Clear()
    {
        riftPart?.Visibility.Clear();
        lancePart?.Visibility.Clear();
        guardPart?.Visibility.Clear();
        runePart?.Visibility.Clear();
        lancePart = null;
        guardPart = null;
        runePart = null;
        stormPart = null;
        hunterPart = null;
        riftPart = null;
        stitchCutAt = float.PositiveInfinity;
        failed = false;
        sounded = null;
        DisposeMesh();
    }

    private sealed class HunterStringPart
    {
        internal const float HitLife = 0.32f;
        private static readonly Color Ink = new(0.009f, 0.012f, 0.024f);
        private static readonly Color WebPearl = new(0.92f, 0.94f, 0.985f);
        private readonly SilkComboVisual mesh;
        private readonly (Vector2 Point, float At)[] hits = new (Vector2, float)[4];
        private int next, count;
        private Vector2 dir, up;
        private float reach;

        internal HunterStringPart(SilkComboVisual mesh) => this.mesh = mesh;

        internal void Hit(Vector2 point, float at)
        {
            hits[next] = (point, at);
            next = (next + 1) % hits.Length;
            count = Min(count + 1, hits.Length);
        }

        private static float Ease(float t) => SmoothStep(0f, 1f, t);
        private static float Unwind(float t) => 1f - Pow(1f - Clamp01(t), 3f);
        private static float Seed(int n) => Repeat(Sin(n * 53.47f + 8.71f) * 647.13f, 1f);
        private static Vector2 Perp(Vector2 v) => new(-v.y, v.x);
        private Vector2 Along(float x, float y) => dir * x + up * y;

        internal void Draw(Vector2 centre, float age, float remaining)
        {
            dir = mesh.axis;
            up = mesh.normal;
            reach = mesh.half - Min(0.29f, mesh.half * 0.26f);
            float now = Time.time;
            var last = hits[(next + hits.Length - 1) % hits.Length];
            float since = count == 0 ? HitLife : now - last.At;
            float flash = 1f - Ease((since - 0.019f) / 0.079f);
            float birth = 1f - Ease(age / 0.16f);
            float fade = Ease(remaining / 0.084f);
            float snap = 1f - Ease(remaining / 0.16f);
            if (reach > 0.004f)
            {
                float origin = Clamp(Vector2.Dot(last.Point - centre, dir), -reach, reach);
                float taut = Max(flash, birth);
                if (snap < 0.015f)
                {
                    Spine(origin, since, taut, age);
                    Wrap(age, taut, birth);
                }
                else
                {
                    Recoil(snap, fade);
                }
                for (int side = -1; side <= 1; side += 2)
                {
                    Cuff(side, age, taut, fade);
                    if (since < HitLife && snap < 0.015f) Echo(origin, side, since);
                }
            }
            for (int i = 0; i < count; i++)
            {
                float time = now - hits[i].At;
                if (time >= 0f && time < HitLife) Strike(hits[i].Point - centre, time, i, fade);
            }
        }

        private void Spine(float origin, float since, float taut, float age)
        {
            float wave = since < HitLife ? 0.18f * Sin(PI * since / HitLife) * (1f - taut) : 0f;
            float speed = Max(reach * 2f, 8f) / 0.27f;
            for (int i = 0; i <= 80; i++)
            {
                float t = i / 80f;
                float x = (2f * t - 1f) * reach;
                float tremor = 0.022f * Sin(7.2f * t + 12f * age) * (1f - taut);
                if (wave > 0f)
                {
                    float d = (Abs(x - origin) - speed * since) / Max(0.73f, reach * 0.18f);
                    tremor += wave * Sin(d * 3.3f) * Exp(-d * d);
                }
                mesh.Path[i] = Along(x, Sin(PI * t) * tremor);
            }
            mesh.Stroke(81, 0.36f, WebPearl, 0.066f + 0.19f * taut, 0.4f);
            mesh.Stroke(81, 0.145f, WebPearl, 0.87f, 0.37f);
            mesh.Stroke(81, 0.096f, Ink, 1f, 0.39f);
            mesh.Stroke(81, 0.029f + 0.045f * taut, White, taut, 0.72f);
        }

        private void Arc(Vector2 start, Vector2 a, Vector2 b, Vector2 end, float width, float alpha, bool dark = false)
        {
            if (alpha < 0.005f || width < 0.001f) return;
            for (int i = 0; i <= 32; i++)
            {
                float t = i / 32f;
                float s = 1f - t;
                mesh.Path[i] = s * s * s * start + 3f * s * t * (s * a + t * b) + t * t * t * end;
            }
            if (dark) mesh.Stroke(33, width, Ink, alpha, 1f);
            else
            {
                mesh.Stroke(33, width * 5.5f, WebPearl, 0.082f * alpha, 1f);
                mesh.Thread(33, width, White, alpha);
            }
        }

        private void Wrap(float age, float taut, float birth)
        {
            float slack = Min(reach, 1f) * Lerp(0.93f, 0.51f, Ease((reach - 2f) / 6f));
            float open = slack * (1f - 0.91f * taut + 2.3f * birth);
            for (int side = -1; side <= 1; side += 2)
            {
                var left = -dir * (reach * side);
                var right = -left;
                float bend = Sin(age * 4.61f + 1.76f * side);
                var knot = Along(reach * (0.28f * bend - 0.19f * side), 0.035f * side);
                var arch = up * (side * open);
                float draw = 0.56f + 0.28f * Sin(age * 6.17f + side);
                Arc(left, left * 0.83f + arch * (1.2f + bend * 0.38f), knot * draw + arch * 0.32f, knot, 0.046f + 0.023f * birth, 0.98f);
                Arc(knot, knot - arch * 0.47f, right * draw - arch * (1.02f - 0.4f * bend), right, 0.035f, 0.80f);
                var hook = left * (0.48f + 0.12f * bend);
                Arc(left, left * 0.6f - arch * 0.57f, hook * 0.7f - arch * 0.13f, knot, 0.024f, 0.69f);
                mesh.Glow(knot, dir, up, 0.63f, 0.25f, White, 0.4f + 0.18f * bend);
            }
        }

        private void Cuff(int side, float age, float taut, float fade)
        {
            var p = dir * (reach * side);
            float size = Min(1f, reach);
            var n = up * (side * size);
            var v = dir * (-side * size);
            float travel = 0.92f + 0.17f * Sin(age * 5.71f + side);
            var tip = p + v * (1.73f * travel);
            var loop = n * (0.54f + 0.41f * taut);
            Arc(p, p - v * 0.22f + loop, p + v * 0.57f + loop * 0.46f, tip, 0.12f, fade, true);
            Arc(p, p - v * 0.32f + loop, p + v * 0.75f + loop * 0.74f, tip, 0.052f, fade);
            Arc(p + v * 0.55f, p - v * 0.18f - loop, p - v * 0.37f - loop * 0.42f, p + v * 0.91f, 0.036f, 0.9f * fade);
            mesh.Glow(p, v, n, 0.77f, 0.42f, White, (0.66f + 0.31f * taut) * fade);
        }

        private void Echo(float origin, int side, float time)
        {
            float dist = time * Max(reach * 2f, 8f) / 0.27f;
            float extent = reach - side * origin;
            if (dist > extent || extent < 0.01f) return;
            var p = dir * (origin + side * dist);
            float width = Min(dist, 1.65f);
            var v = dir * (width * side);
            float amp = Sin(PI * dist / extent);
            var bow = up * (0.49f * amp * side);
            Arc(p - v, p - v * 0.49f + bow, p - v * 0.14f + bow * 0.28f, p, 0.071f, amp);
            Arc(p - v * 1.34f, p - v * 0.7f - bow * 0.18f, p - v * 0.28f - bow, p, 0.038f, amp);
            mesh.Glow(p, dir, up, 1.52f, 0.4f, White, 0.85f * amp);
        }

        private void Strike(Vector2 hit, float time, int index, float fade)
        {
            float flash = (1f - Ease((time - 0.035f) / 0.109f)) * fade;
            float sweep = Unwind(time / 0.123f);
            var d = new Vector2(index % 2 == 0 ? 0.62f : -0.62f, 0.785f);
            var n = Perp(d);
            var start = hit - d * (1.64f - 0.93f * sweep);
            var end = hit + d * (1.64f + 1.55f * sweep);
            var bow = n * (0.35f - 0.24f * sweep);
            Arc(start, hit + bow * 0.45f, end - d * 0.87f, end, 0.34f * flash, 0.96f * flash, true);
            Arc(start, hit - bow * 0.23f, end - d * 0.67f, end, 0.16f * flash, flash);
            Arc(start + n * 0.24f, hit + n * 0.21f, hit + d, end, 0.052f, flash);
            mesh.Glow(hit, d, n, 1.83f, 0.78f, White, 0.89f * flash);
            mesh.Glow(hit, dir, up, 2.09f, 0.38f, White, 0.85f * flash);
            Scatter(hit, time / HitLife, index, fade);
        }

        private void Scatter(Vector2 origin, float t, int seed, float fade)
        {
            for (int i = 0; i < 16; i++)
            {
                float jitter = Seed(23 * seed + i);
                float progress = Clamp01(t * (1f + 0.42f * Seed(i + 3)));
                float opacity = Ease(progress / 0.11f) * (1f - Ease((progress - 0.4f) / 0.6f)) * fade;
                if (opacity < 0.01f) continue;
                float angle = i * 2.39996f + 1.05f * jitter;
                var v = new Vector2(Cos(angle), Sin(angle));
                var p = origin + v * (0.16f + (0.86f + 1.44f * jitter) * Unwind(progress)) - Vector2.up * (0.92f * progress * progress);
                bool ink = i % 3 != 1;
                float r = (0.032f + 0.063f * jitter) * (1f - progress * progress);
                var n = Perp(v) * r;
                var tail = p - v * ((0.13f + 0.37f * Seed(i + 17)) * (1f - progress) + r);
                Color tint = ink ? Ink : White;
                tint.a = opacity;
                var last = tail;
                for (int j = 0; j <= 8; j++)
                {
                    float a = PI * j / 8f;
                    var q = p + n * Cos(a) + v * (r * Sin(a));
                    mesh.Triangle(p, last, q, tint);
                    last = q;
                }
                mesh.Triangle(p, last, tail, tint);
            }
        }

        private void Recoil(float t, float fade)
        {
            float gap = Unwind(t);
            float curl = Sin(PI * gap) * Min(1f, reach);
            for (int side = -1; side <= 1; side += 2)
            {
                var start = dir * (reach * side);
                var bow = up * (side * curl);
                var tip = start * gap - bow * 0.74f;
                var a = start * 0.71f + bow * 1.38f;
                var b = tip - dir * (side * curl) + bow * 0.32f;
                Arc(start, a, b, tip, 0.18f, fade, true);
                Arc(start, a + bow * 0.17f, b + bow * 0.14f, tip, 0.061f, fade);
                Arc(start, a - bow * 1.77f, b - bow * 0.85f, tip + bow * 0.46f, 0.036f, fade);
            }
            Scatter(Vector2.zero, t, 5, fade);
        }
    }

    private sealed class VoidRiftPart
    {
        internal const float TravelTime = 0.1f;
        internal readonly StormVisibilityHelper Visibility = new();
        private static readonly Color RiftPearl = new(0.89f, 0.94f, 1f);
        private readonly SilkComboVisual mesh;

        internal VoidRiftPart(SilkComboVisual mesh) => this.mesh = mesh;

        internal void Draw(Vector2 entry, Vector2 tip, Vector2 storm, Vector2 impact, float age, float closing, bool struck, Vector2 carrier)
        {
            var delta = tip - entry;
            float length = delta.magnitude;
            var dir = length > 0.001f ? delta / length : Vector2.right;
            var norm = new Vector2(-dir.y, dir.x);
            if (norm.y < 0f) norm = -norm;
            if (!mesh.Begin((Vector3)entry + Vector3.back * 0.55f)) return;

            if (closing < 0.19f && length > 0.001f)
            {
                var centre = storm - entry;
                float reach = Clamp(Vector2.Dot(centre, dir), 0f, SilkComboEngine.StormRadius);
                float bend = Clamp(Vector2.Dot(centre, norm), -1.6f, 1.6f);
                float open = SmoothStep(0f, 1f, (age + 0.015f) / 0.068f);
                float advance = Min(length, reach + 2.15f);
                Split(dir, norm, advance, reach, bend, open, closing, true);
                Split(dir, norm, advance, reach, bend, open, closing, false);
            }
            float pickup = closing < 0f ? SmoothStep(0f, 1f, length / 3.1f) : 1f;
            if (pickup > 0f) Orbit(carrier - entry, delta.x >= 0f, pickup, closing);
            if (struck && closing >= 0f && closing < 0.085f)
            {
                var point = impact - entry;
                var cut = norm * 0.79f - dir * 0.61f;
                float t = closing / 0.085f;
                float fade = 1f - SmoothStep(0f, 1f, t);
                var start = point - cut * (0.90f - 0.74f * t);
                var end = point + cut * (1.68f + 0.36f * t);
                Arc(start, point - dir * 0.14f, point - dir * 0.24f, end, 0.18f * fade, White, fade);
            }
            mesh.Finish();
        }

        private void Orbit(Vector2 centre, bool right, float pickup, float age)
        {
            float fade = 1f - SmoothStep(0f, 1f, (age - PierceSpinTracker.Window) / (RiftDuration - PierceSpinTracker.Window));
            float alpha = pickup * fade;
            if (alpha <= 0.001f) return;
            float direction = right ? 1f : -1f;
            float angle = PierceSpinTracker.Angle(age) - (1f - pickup) * 1.35f;
            float radius = PierceSpinTracker.Radius * (0.64f + 0.36f * pickup);
            const int steps = 48;
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps;
                float t = angle + PI * (0.5f - (1f - u) * (0.6f + 0.4f * pickup) * fade);
                var radial = new Vector2(direction * Cos(t), Sin(t));
                var point = centre + radial * radius;
                mesh.Path[i] = point;
                float w = 0.112f * Pow(Max(0f, Sin(PI * u)), 0.62f) * (0.16f + 1.58f * u * u) * alpha;
                for (int j = 0; j < 5; j++)
                {
                    var tint = j == 2 ? White : RiftPearl;
                    tint.a = j == 2 ? alpha : j is 1 or 3 ? 0.68f * alpha : 0f;
                    float offset = (j - 2) * (j is 0 or 4 ? 1.65f : 0.62f);
                    mesh.GridVertex(point + radial * (offset * w), tint, i, j, 5);
                }
            }
            mesh.Stroke(steps + 1, 0.056f, White, alpha, 1f);
        }

        private void Split(Vector2 dir, Vector2 norm, float advance, float reach, float bend, float open, float closing, bool upper)
        {
            float side = upper ? 1f : -1f;
            float back = SmoothStep(0f, 1f, closing / (upper ? 0.19f : 0.145f));
            var rest = dir * reach + norm * bend;
            float height = (upper ? 1.48f : 0.94f) * open;
            var n = norm * side;
            float lead = advance * (upper ? 1f : 0.82f);
            var root = n * (0.12f + 0.35f * open);
            var knee = dir * (0.14f * lead) + n * height;
            var shoulder = dir * (0.68f * lead) + n * (height * 0.92f);
            var end = dir * lead + n * (0.08f + 0.11f * open);

            float angle = back * 0.86f;
            var tangent = dir * Cos(angle) + norm * Sin(angle);
            var radial = (norm * Cos(angle) - dir * Sin(angle)) * side;
            root = Vector2.Lerp(root, rest - tangent * 1.8f + radial * 0.54f, back);
            knee = Vector2.Lerp(knee, rest - tangent * 1.36f + radial * 2.24f, back);
            shoulder = Vector2.Lerp(shoulder, rest + tangent * 1.44f + radial * 2.06f, back);
            end = Vector2.Lerp(end, rest + tangent * 1.85f + radial * 0.18f, back);
            Arc(root, knee, shoulder, end, upper ? 0.076f : 0.061f, upper ? White : RiftPearl,
                (0.45f + 0.55f * open) * (1f - back * back));
        }

        private void Arc(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float width, Color tint, float alpha)
        {
            if (alpha <= 0.001f) return;
            const int steps = 36;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float s = 1f - t;
                mesh.Path[i] = a * (s * s * s) + b * (3f * t * s * s) + c * (3f * t * t * s) + d * (t * t * t);
            }
            mesh.Stroke(steps + 1, width * 2.8f, tint, alpha * 0.14f, 1f);
            mesh.Stroke(steps + 1, width, tint, alpha, 1f);
        }
    }
}

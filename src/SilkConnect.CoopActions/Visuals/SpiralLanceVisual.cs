// Procedural visuals for Spiral Lance (贯天螺旋矛): wind intake, sight flare, feathered spine,
// dual helix, wake flecks, multi-hit drill bite, 4th-hit pierce-out burst, and unraveling silk tail.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/SpiralLanceView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System.Collections.Generic;
using GlobalEnums;
using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal readonly struct LancePose
{
    internal readonly Vector2 Origin, Eye, Entry, Axis, Tip, Tail, Contact;
    internal readonly float Age, Drive, Duration, Pause, DrillAge, ReleaseAge, PulseAge;
    internal readonly bool Solid, Locked;
    internal readonly int Steps;

    internal LancePose(
        Vector2 origin, Vector2 eye, Vector2 entry, Vector2 axis,
        Vector2 tip, Vector2 tail, Vector2 contact,
        float age, float drive, float duration, float pause,
        float drillAge, float releaseAge, float pulseAge,
        bool solid, bool locked, int steps)
    {
        Origin = origin; Eye = eye; Entry = entry; Axis = axis;
        Tip = tip; Tail = tail; Contact = contact;
        Age = age; Drive = drive; Duration = duration; Pause = pause;
        DrillAge = drillAge; ReleaseAge = releaseAge; PulseAge = pulseAge;
        Solid = solid; Locked = locked; Steps = steps;
    }
}

internal sealed partial class SilkComboVisual
{
    internal void LanceHit(Vector2 point, float elapsed)
    {
        if (failed || elapsed >= SpiralLancePart.HitLife) return;
        lancePart ??= new SpiralLancePart(this);
        lancePart.Hit(point, Time.time - Max(0f, elapsed));
    }

    internal void DrawLance(GameObject spear, GameObject caster, in LancePose pose)
    {
        if (failed) return;
        try
        {
            lancePart ??= new SpiralLancePart(this);
            if (pose.Age < 0f || !Begin((Vector3)pose.Origin + Vector3.back * 0.55f))
            {
                lancePart.Visibility.Clear();
                Hide();
                return;
            }
            lancePart.Draw(pose);
            Finish();
            lancePart.Visibility.ApplyLance(spear, caster, pose.Age, pose.Pause);
        }
        catch
        {
            Fail();
        }
    }

    private sealed class SpiralLancePart
    {
        internal const float HitLife = 0.225f;
        internal readonly StormVisibilityHelper Visibility = new();
        private static readonly Color Silk = new(1f, 0.995f, 0.964f);
        private static readonly Color Frost = new(0.84f, 0.907f, 0.98f);
        private static readonly Color Rim = new(0.46f, 0.54f, 0.62f);
        private static readonly Color LancePearl = new(0.91f, 0.948f, 0.996f);
        private static readonly float[] Bands = { -4.3f, -1.39f, -0.68f, -0.33f, 0.34f, 0.68f, 1.39f, 4.3f };
        private static readonly float[] Lights = { 0f, 0.095f, 0.32f, 1f, 1f, 0.32f, 0.095f, 0f };
        private static readonly float[] Edge = { -0.72f, -0.43f, 0.43f, 0.72f };

        private readonly SilkComboVisual mesh;
        private readonly (Vector2 Point, float At)[] hits = new (Vector2, float)[4];
        private readonly Vector2[] path = new Vector2[121];
        private readonly float[] depth = new float[121];
        private readonly List<RaycastHit2D> ground = new(4);
        private int next, count;
        private Vector2 origin, eye, dir, perp, tip, tail;
        private float age, drive, head, back, length, hold, fade, build, phase, press, taut;
        private float shedFrom = float.NaN;
        private float floorReach = -1f;

        internal SpiralLancePart(SilkComboVisual mesh) => this.mesh = mesh;

        internal void Hit(Vector2 point, float at)
        {
            hits[next] = (point, at);
            next = (next + 1) % hits.Length;
            count = Min(count + 1, hits.Length);
        }

        internal void Draw(in LancePose pose)
        {
            origin = pose.Origin;
            eye = pose.Eye - origin;
            dir = pose.Axis;
            perp = Turn(dir) * Sign(dir.x);
            tip = pose.Tip - origin;
            tail = pose.Tail - origin;
            age = pose.Age;
            drive = pose.Drive;
            head = Vector2.Dot(tip, dir);
            back = Vector2.Dot(tail, dir);
            length = head - back;
            hold = Max(0f, drive - pose.Duration);
            fade = 1f - Ease((hold - 0.159f) / 0.204f);
            build = Ease((age - 0.025f) / 0.137f);
            float windUp = Min(age, SpiralLanceRules.Focus);
            phase = 14f * windUp + 60f * windUp * windUp + 28f * Clamp(drive, 0f, pose.Duration)
                + 14f * hold + 1.16667f * (1f - Exp(-12f * hold)) + 41f * pose.Pause + 92f * pose.Pause * pose.Pause;
            bool drilling = pose.DrillAge >= 0f && pose.ReleaseAge < 0f;
            press = drilling ? Ease((pose.DrillAge + 0.023f) / 0.137f) : 0f;
            taut = pose.ReleaseAge >= 0f && pose.Steps == 4 ? 1f - Ease((pose.ReleaseAge - 0.017f) / 0.063f) : 0f;
            if (hold <= 0.092f || float.IsNaN(shedFrom)) shedFrom = back;
            if (age < 0.35f) Wind(pose.Entry - origin);
            if (hold < 0.381f) Wake();
            if (length > 0.11f && fade > 0.002f)
            {
                Helix(false);
                Spine();
                Helix(true);
                if (!drilling && drive > 0.002f) BreakAir();
                if (pose.Locked && drive < 0.074f && pose.DrillAge < 0f) Sight();
            }
            if (hold > 0f) Unravel(pose.Solid);

            float now = Time.time;
            float newest = pose.DrillAge >= 0f ? now - pose.DrillAge : float.NegativeInfinity;
            for (int i = 0; i < count; i++) newest = Max(newest, hits[i].At);
            for (int i = 0; i < count; i++)
            {
                var (pt, at) = hits[i];
                if (now - at < HitLife) Impact(pt - origin, now - at, at < newest ? 0.22f : 0.83f);
            }
            if (drilling) Bite(tip, pose.DrillAge, pose.PulseAge, pose.Steps);
            else if (pose.Steps == 4) PierceOut(pose.Contact - origin, pose.ReleaseAge);
        }

        private Vector2 Lift(Vector2 p)
        {
            const float floor = -1.34f;
            if (dir.y > 0f && p.y < floor + 0.47f) p.y = floor + 0.47f * Exp((p.y - floor - 0.47f) / 0.47f);
            return p;
        }

        private Vector2 Along(float x, float y = 0f) => dir * x + perp * y;
        private Vector2 Polar(float a) => dir * Cos(a) + perp * Sin(a);
        private static float Bell(float a) => Exp(-a * a);
        private static float Taper(float a) => Pow(Max(0f, Sin(PI * a)), 0.66f);
        private static float Ease(float t) => SmoothStep(0f, 1f, t);
        private static float Out(float t) => 1f - Pow(1f - Clamp01(t), 3f);
        private static Vector2 Turn(Vector2 v) => new(-v.y, v.x);
        private static float Seed(int i) => Repeat(Sin(i * 37.83f + 1.32f) * 235.13f, 1f);
        private static Color Tint(Color c, float a) { c.a = Clamp01(a); return c; }

        private void DrawGlow(Vector2 pt, Vector2 ax, float len, float wid, float a) =>
            mesh.Glow(pt, ax, Turn(ax), len, wid, Silk, a);

        private void Fleck(Vector2 start, Vector2 middle, Vector2 end, Vector2 offset, Color color, float tailA, float a)
        {
            var bright = Tint(color, a);
            var dim = Tint(color, tailA);
            mesh.Triangle(start, middle + offset, end, dim, bright, bright);
            mesh.Triangle(start, end, middle - offset, dim, bright, bright);
        }

        private void DrawStroke(int cnt, float width, float alpha, bool rim = false, float peak = 0.78f)
        {
            if (alpha < 0.005f || width < 0.001f) return;
            var bands = rim ? Edge : Bands;
            for (int i = 0; i < cnt; i++)
            {
                var tangent = path[Min(i + 1, cnt - 1)] - path[Max(i - 1, 0)];
                float u = i / (float)(cnt - 1);
                float edge = Pow(Max(0f, Sin(u * PI)), 0.62f);
                float weight = width * edge * (0.6f + 0.29f * u + 0.92f * Bell((u - peak) * 7f));
                var n = Turn(tangent.normalized) * weight;
                for (int j = 0; j < bands.Length; j++)
                {
                    var tint = rim ? Tint(Rim, j is 0 or 3 ? 0f : alpha) : Tint(Silk, alpha * Lights[j]);
                    mesh.GridVertex(path[i] + n * bands[j], tint, i, j, bands.Length);
                }
            }
        }

        private void Arc(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float width, float alpha, bool rim = false)
        {
            if (alpha < 0.005f) return;
            for (int i = 0; i <= 32; i++)
            {
                float u = i / 32f, s = 1f - u;
                path[i] = a * (s * s * s) + (b * s + c * u) * (3f * s * u) + d * (u * u * u);
            }
            if (rim) DrawStroke(33, width * 2.14f, alpha * 0.77f, true);
            DrawStroke(33, width, alpha);
        }

        private void Blade(Vector2 a, Vector2 b, float radius, Color color, float alpha, float swell = 0.30f, float curvature = 0f)
        {
            if (radius < 0.003f || alpha <= 0.002f) return;
            var cross = Turn((b - a).normalized);
            var tint = Tint(color, alpha);
            for (int i = 0; i <= 40; i++)
            {
                float u = i / 40f, shift = Sin(u * PI);
                float w = radius * Pow(Max(0f, shift), 0.76f) * (0.7f + 0.40f * Bell((u - swell) * 5.5f));
                var p = Vector2.Lerp(a, b, u) + cross * (curvature * shift);
                mesh.GridVertex(p + cross * w, tint, i, 0, 2);
                mesh.GridVertex(p - cross * w, tint, i, 1, 2);
            }
        }

        private void Flare(Vector2 p, Vector2 v, float scale, float light)
        {
            if (light < 0.008f) return;
            var n = Turn(v);
            DrawGlow(p, v, scale * 2.4f, scale * 0.64f, 0.86f * light);
            DrawGlow(p, n, scale * 1.72f, scale * 0.38f, light * 0.68f);
            Blade(p - v * (scale * 1.46f), p + v * (scale * 1.11f), scale * 0.064f, Silk, light, 0.52f);
            Blade(p - n * (scale * 0.96f), p + n * (scale * 1.16f), scale * 0.042f, Silk, light, 0.49f);
        }

        private void Wind(Vector2 entryPoint)
        {
            float catchUp = Out(age / 0.10f);
            float slack = 1f - Ease((age - 0.08f) / 0.15f);
            float tighten = Ease(age / 0.114f);
            var intake = Vector2.Lerp(entryPoint, dir * 0.84f, tighten);
            var dest = Vector2.Lerp(intake, dir * (Max(0f, head) * 0.54f), Ease(drive / 0.091f));
            float flame = Ease(age / 0.041f) * (1f - Ease((age - 0.110f) / 0.141f));
            for (int j = 0; j < 3; j++)
            {
                float a = j * 2.094f + catchUp * 2.42f + age * 6.5f;
                for (int i = 0; i <= 56; i++)
                {
                    float u = i / 56f, phi = a - 3.53f * (1f - u);
                    float r = (2.6f + 0.42f * Sin(a + 0.87f)) * (1f - 0.58f * tighten) * (0.81f + 0.21f * u + 0.062f * Sin(phi * 3.29f));
                    var curled = eye + Polar(phi) * r;
                    path[i] = Vector2.Lerp(curled, dest, Ease((u - 0.31f) / 0.69f) * catchUp);
                }
                DrawStroke(57, 0.173f, flame * 0.70f, true, 0.53f);
                DrawStroke(57, 0.092f + 0.054f * tighten, flame, false, 0.54f);
            }
            for (int s = -1; s <= 1; s += 2)
            {
                var basePt = entryPoint + Vector2.left * (dir.x * 3.67f);
                var bend = perp * (s * (0.44f + 0.77f * slack));
                Arc(basePt, entryPoint + bend * 1.65f, eye + bend, dir * 1.04f, 0.057f, slack * 0.92f);
                Arc(eye - dir * 1.19f + bend, eye - dir * 1.67f - bend, eye + dir * 0.36f - bend, dir * 0.79f, 0.091f, flame * 0.86f, true);
            }
            if (drive >= 0f)
            {
                float blast = 1f - Ease(drive / 0.10f);
                DrawGlow(dir * 0.86f, dir, 3.3f, 1.18f, 0.65f * blast);
                Shards(Vector2.zero, -dir, drive / 0.24f, 8, 2.47f, 0.82f);
            }
        }

        private void Sight()
        {
            float glint = Bell((age - 0.102f) / 0.024f);
            float fold = Ease((age - 0.023f) / 0.063f) * (1f - Ease(drive / 0.052f));
            if (fold < 0.001f) return;
            var front = tip + dir * 0.13f;
            for (int k = -1; k <= 1; k += 2)
            {
                var b = perp * k;
                var shoulder = front - dir * 1.9f + b * (1.15f - 0.53f * fold);
                Arc(shoulder - b * 0.43f, shoulder + b * 0.46f, front - dir * 0.78f + b * 0.14f, front, 0.076f, 0.92f * fold, true);
            }
            Blade(front - dir * 0.43f, front + dir * (0.25f + 1.58f * glint), 0.065f, Silk, fold);
            Flare(front, dir, 0.68f + 0.44f * glint, glint);
            DrawGlow(front, dir, 1.4f, 0.56f, fold * 0.51f);
        }

        private static float SpineWidth(float u)
        {
            float shaft = 0.163f - 0.038f * u;
            float eyeBulge = 0.126f * Bell((u - 0.128f) * 15.8f);
            float blade = u > 0.665f ? 0.19f : 0.19f * Bell((u - 0.665f) * 9.4f);
            float taper = Pow(1f - Clamp01((u - 0.69f) / 0.31f), 1.22f);
            return (shaft + eyeBulge + blade) * Ease(u / 0.078f) * taper;
        }

        private void Spine()
        {
            float weight = Lerp(0.35f, 1f, build) * (1f - 0.72f * Ease((hold - 0.112f) / 0.166f));
            float a = fade;
            float w = Min(1f, length / 5.8f) * weight;
            float glow = 1f - Ease((hold - 0.009f) / 0.142f);
            DrawGlow(Along(back + length * 0.58f), dir, length * 0.69f, 0.86f * w, 0.31f * glow);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var outward = perp * sign;
                for (int i = 0; i <= 144; i++)
                {
                    float u = i / 144f;
                    float r = w * SpineWidth(u);
                    float hole = Taper(Clamp01((u - 0.052f) / 0.155f));
                    float gap = 0.148f * w * hole;
                    var q = Along(Lerp(back, head, u), 0.012f * Sin(5.15f * u) * Taper(u));
                    float rim = Min(r * 0.42f, 0.026f * w * Taper(u));
                    var side = sign > 0 ? Silk : Frost;
                    mesh.GridVertex(q + outward * gap, Tint(LancePearl, a), i, 0, 8);
                    mesh.GridVertex(q + outward * (gap + rim * 0.52f * hole), Tint(Rim, a * 0.93f), i, 1, 8);
                    mesh.GridVertex(q + outward * Lerp(gap, r, 0.19f), Tint(Silk, a), i, 2, 8);
                    mesh.GridVertex(q + outward * Lerp(gap, r, 0.77f), Tint(side, a), i, 3, 8);
                    mesh.GridVertex(q + outward * r, Tint(side, a), i, 4, 8);
                    mesh.GridVertex(q + outward * (r + rim * 0.26f), Tint(Rim, a * 0.91f), i, 5, 8);
                    mesh.GridVertex(q + outward * (r + rim), Tint(Rim, a * 0.77f), i, 6, 8);
                    mesh.GridVertex(q + outward * (r + rim * 1.58f), Tint(Rim, 0f), i, 7, 8);
                }
            }
            Blade(Along(back + 0.202f * length), Along(head - 0.085f * length), 0.018f * w, Rim, a * 0.88f, 0.6f, 0.014f * w);
            Blade(Along(back + 0.41f * length, 0.052f * w), Along(head - 0.053f * length, 0.013f * w), 0.028f * w, Color.white, a, 0.41f);
            float spool = 1f - Ease((hold - 0.068f) / 0.147f);
            var cord = Along(back + length * 0.182f);
            for (int j = 0; j < 3; j++)
            {
                float k = j == 0 ? 1f : j == 1 ? -0.85f : 0.52f;
                float shift = phase * 0.34f + j * 2.22f;
                float span = (4.04f - 0.59f * j) * (0.71f + 0.29f * build);
                float opening = k * (1.06f + 0.34f * Sin(shift)) * (1f - 0.39f * press);
                var end = Lift(tail - dir * span + perp * (0.65f * Sin(shift - 0.77f) + k * 0.72f));
                var c1 = Lift(cord + perp * (opening * 1.12f) - dir * (length * 0.091f));
                var c2 = Lift(tail - dir * (span * 0.49f) - perp * (opening * 1.32f));
                Arc(end, c2, c1, cord, j == 0 ? 0.109f : j == 1 ? 0.071f : 0.044f, a * spool * (1f - 0.18f * j), j == 0);
            }
            DrawGlow(tip, dir, 1.71f, 0.254f * w, a * 0.69f);
            DrawGlow(Along(head - 0.32f * length), dir, 1.63f, 0.52f * w, a * 0.18f);
        }

        private void Helix(bool front)
        {
            float active = Ease(age / 0.089f) * fade;
            if (active < 0.006f || length < 0.36f) return;
            float drv = 1f - Ease((hold - 0.101f) / 0.194f);
            float turns = Min(1.26f, 0.27f + 0.057f * length) + press * 0.72f;
            float radius = Min(1f, 0.29f + 0.12f * length) * (0.51f + 0.52f * build) * drv * (1f - 0.86f * taut);
            for (int j = 0; j < 3; j++)
            {
                float off = j == 0 ? 0f : j == 1 ? 2.97f : 4.80f;
                float pitch = turns * (j == 2 ? 0.81f : 1f);
                float width = j == 0 ? 0.148f : j == 1 ? 0.093f : 0.046f;
                float feather = j == 0 ? 1f : j == 1 ? 0.94f : 0.74f;
                for (int i = 0; i <= 120; i++)
                {
                    float u = i / 120f;
                    float theta = pitch * 2f * PI * u + off - phase + 0.26f * Sin(6.7f * u + phase * 0.22f + j);
                    float env = Ease(u / 0.192f) * (1f - Ease((u - 0.61f) / 0.39f));
                    float r = radius * (0.76f + 0.37f * Sin(u * PI) + 0.14f * Sin(phase * 0.55f + u * 6.7f + j)) * (j == 0 ? 1f : j == 1 ? 0.83f : 1.24f);
                    float wound = u + press * 0.59f * u * (1f - u);
                    float along = Lerp(back - 0.54f + press * 0.18f * length, head - (j == 0 ? 0.095f : j == 1 ? 0.139f : 0.046f) * length, wound);
                    path[i] = Lift(Along(along + 0.3f * r * Cos(theta) * env, Sin(theta) * r * env * (1f + 0.17f * press)));
                    depth[i] = Cos(theta);
                }
                if (!front)
                {
                    DrawStroke(121, width * 1.44f, active * 0.33f * feather, true, 0.46f);
                    DrawStroke(121, width * 0.71f, active * 0.7f * feather, false, 0.46f);
                    continue;
                }
                for (int k = 0; k < 3; k++)
                {
                    for (int i = 0; i <= 120; i++)
                    {
                        float u = i / 120f, z = depth[i];
                        float win = Ease((z + 0.18f) / 0.4f) * Ease(u / 0.082f) * (1f - Ease((u - 0.72f) / 0.28f));
                        float size = width * (0.50f + 0.57f * z) * 0.56f * (k == 0 ? 1.79f : k == 1 ? 4.3f : 1f) * win;
                        var pNorm = Turn((path[Min(i + 1, 120)] - path[Max(i - 1, 0)]).normalized);
                        float alpha = active * win * feather * (k == 0 ? 0.88f : k == 1 ? 0.12f : 1f);
                        var col = k == 0 ? Rim : j == 1 ? LancePearl : Silk;
                        var tint = Tint(col, alpha);
                        mesh.GridVertex(path[i] + pNorm * size, tint, i, 0, 2);
                        mesh.GridVertex(path[i] - pNorm * size, tint, i, 1, 2);
                    }
                }
            }
        }

        private void Wake()
        {
            if (drive < 0f) return;
            float loose = 1f - Ease((hold - 0.05f) / 0.28f);
            float show = Ease(drive / 0.08f) * loose * (1f - 0.78f * taut);
            for (int strand = 0; strand < 3; strand++)
            {
                int sign = strand % 2 == 0 ? 1 : -1;
                float shift = Seed(strand + 3);
                float radius = sign * (0.6f + shift * 1.5f);
                float far = Min(head, 19f);
                var start = Along(-3.24f + shift * 3.1f + 11.9f * hold, radius * (0.42f + 0.47f * shift));
                var finish = Along(far * (0.46f + 0.19f * shift), radius * 0.08f);
                var a = Along(far * 0.13f, radius * (1f + 0.72f * Sin(shift + phase * 0.46f)));
                var b = Along(far * 0.48f, -radius * (0.4f + 0.96f * Cos(phase * 0.28f + strand)));
                Arc(Lift(start), Lift(a), Lift(b), finish, strand < 2 ? 0.052f : 0.031f, show * (strand < 2 ? 0.73f : 0.45f), strand == 0);
            }
            for (int i = 0; i < 16; i++)
            {
                float seed = Seed(i);
                float u2 = Repeat(1.38f * age + Seed(i + 3), 1f);
                int s = i % 2 == 0 ? 1 : -1;
                float x = Min(head, (head + 3f) * u2 - 3f);
                float y = s * (0.57f + 0.93f * seed + hold * (4f + seed)) * Sin(PI * u2);
                var p = Lift(Along(x, y + 0.51f * Sin(i + 4f * u2)));
                var v = (dir + perp * (0.14f * s * Cos(i + u2 * 14f))).normalized;
                float z = show * Taper(u2);
                var col = i % 4 == 0 ? Frost : Silk;
                float w = 0.026f + 0.04f * seed;
                Fleck(p - v * (0.31f + 0.94f * seed), p, p + v * 0.11f, perp * w, col, 0.01f, z);
            }
        }

        private void BreakAir()
        {
            float drv = Ease(drive / 0.066f) * (1f - Ease(hold / 0.121f));
            if (drv <= 0.001f) return;
            float glint = Bell((hold - 0.042f) / 0.025f) * Ease((drive - 0.066f) / 0.065f);
            DrawGlow(tip, dir, 1.86f, 0.31f, glint);
            Blade(tip - perp * (0.48f * glint), tip + perp * (0.61f * glint), 0.034f * glint, Silk, glint, 0.5f);
            float wave = Out((drive - 0.031f) / 0.147f);
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var up = perp * sign;
                var shoulder = tip - dir * (0.29f * length) + up * 0.71f;
                float k = sign > 0 ? 1f : 0.73f;
                var end = tip - dir * ((1.78f + wave * 4.57f) * k) + up * ((0.54f + wave * 1.69f) * k);
                Arc(tip - dir * 0.08f, tip - dir * 1.46f + up * 0.86f, end + dir * 1.55f, end, 0.049f, drv * 0.76f);
                Blade(shoulder - dir * 2.12f + up * 0.32f, shoulder + dir * 0.12f, 0.029f, Silk, drv * 0.69f, 0.72f);
            }
        }

        private void Shards(Vector2 p, Vector2 v, float u, int cnt, float reach, float width)
        {
            if (u < 0f || u >= 1f) return;
            var n = Turn(v);
            for (int i = 0; i < cnt; i++)
            {
                float k = Seed(i + 11);
                float q = Clamp01(u * (1f + 0.52f * Seed(i)));
                float ang = (Seed(i + 3) - 0.5f) * width * 2f;
                var ray = v * Cos(ang) + n * Sin(ang);
                float extent = Out(q) * (0.35f + 0.70f * k) * reach;
                var at = p + ray * extent - Vector2.up * (0.82f * q * q);
                var col = i % 3 == 0 ? Frost : Silk;
                float size = (0.045f + 0.09f * k) * (1f - 0.52f * q);
                float op = Ease(q / 0.113f) * (1f - Ease((q - 0.34f) / 0.66f));
                Fleck(at - ray * ((0.68f + 0.86f * k) * (1f - q)), at, at + ray * (size * 1.4f), Turn(ray) * (size * 0.66f), col, op * 0.04f, op);
            }
        }

        private void Bite(Vector2 p, float drillAge, float last, int steps)
        {
            float squeeze = Ease(drillAge / 0.145f);
            for (int i = 0; i < 2; i++)
            {
                float phi = phase + i * PI;
                float reach = 2.22f - 0.66f * squeeze;
                for (int j = 0; j <= 52; j++)
                {
                    float u = j / 52f, a = phi - 3.26f * (1f - u);
                    float rad = reach * (0.23f + 0.77f * (1f - u));
                    float dist = (1f - u) * (3.6f - 1.08f * squeeze);
                    path[j] = p - dir * (dist + Cos(a) * rad * 0.31f) + perp * (Sin(a) * rad);
                }
                float w = i == 0 ? 0.122f : 0.077f;
                DrawStroke(53, w * 1.69f, 0.67f, true, 0.53f);
                DrawStroke(53, w, 0.94f, false, 0.54f);
            }
            float fresh = 1f - Ease(last / 0.048f);
            var n = (perp + dir * (steps % 2 == 0 ? -0.61f : 0.5f)).normalized;
            DrawGlow(p, dir, 1.26f, 0.58f, 0.38f + 0.41f * fresh);
            Blade(p - n * 1.14f, p + n * (1.56f + 0.20f * squeeze), 0.063f, Silk, fresh, 0.46f);
            for (int i = 0; i < steps; i++)
            {
                float u = (drillAge - SpiralLanceRules.Interval * i) / 0.104f;
                if (u < 0f || u >= 1f) continue;
                for (int j = 0; j < 6; j++)
                {
                    int sign = j % 2 == 0 ? -1 : 1;
                    float r = Seed(i * 11 + j);
                    var d = (-dir * (0.26f + r) + perp * (sign * (1.32f - r * 0.83f))).normalized;
                    var at = p + d * (0.32f + Out(u) * (1.31f + r * 1.37f));
                    Blade(at - d * ((0.31f + r * 0.77f) * (1f - u)), at, 0.032f + 0.046f * r, j % 3 == 0 ? Frost : Silk, 1f - Ease(u), 0.58f, 0.078f * sign);
                }
            }
        }

        private Vector2 SweepFloor(Vector2 p, Vector2 point)
        {
            if (dir.y >= -0.08f) return point;
            if (floorReach < 0f)
            {
                floorReach = 7f;
                var filter = new ContactFilter2D { useTriggers = false };
                filter.SetLayerMask(1 << (int)PhysLayers.TERRAIN);
                ground.Clear();
                Physics2D.Raycast(origin + p, Vector2.down, filter, ground, floorReach);
                for (int i = 0; i < ground.Count; i++)
                {
                    if (ground[i].collider != null && !ground[i].collider.CompareTag("Piercable Terrain"))
                        floorReach = Min(floorReach, ground[i].distance);
                }
                ground.Clear();
            }
            float y = p.y - floorReach + 0.09f;
            if (point.y >= y + 0.46f) return point;
            float loss = y + 0.46f - point.y;
            point.y = y + 0.46f * Exp(-loss / 0.46f);
            point.x += Sign(dir.x) * 0.71f * loss;
            return point;
        }

        private void PierceOut(Vector2 p, float dt)
        {
            if (dt < 0f || dt > 0.22f) return;
            float flare = 1f - Ease((dt - 0.012f) / 0.055f);
            float z = Out(dt / 0.098f);
            var flash = (perp + dir * 0.33f).normalized;
            float lower = dir.y > 0.08f ? 2.67f : 1.93f;
            DrawGlow(p, dir, 4.92f, 1.93f, 0.78f * flare);
            DrawGlow(p, flash, 4.38f, 0.78f, 0.58f * flare);
            Blade(p - flash * lower, p + flash * 4.12f, 0.143f, Silk, flare, 0.43f);
            Blade(p - dir * 3.14f, SweepFloor(p, p + dir * 6.29f), 0.172f, Silk, flare, 0.4f);
            float bloom = 1f - Ease((dt - 0.018f) / 0.117f);
            for (int s = -1; s <= 1; s += 2)
            {
                var up = perp * s;
                float k = s > 0 ? 1f : dir.y > 0.08f ? 0.68f : 0.43f;
                float sweep = s > 0 ? 1f : 1.28f;
                float lift = (1.22f + z * 3.46f) * k;
                var end = p + dir * ((0.64f + z * 2.74f) * sweep) + up * lift;
                var bend = p + dir * ((0.46f + z * 2.46f) * sweep);
                var near = p - dir * (0.64f + 1.56f * z);
                var slope = bend + up * ((0.91f + z * 1.56f) * k);
                var flick = bend + up * (lift * 0.48f);
                if (s < 0) { end = SweepFloor(p, end); slope = SweepFloor(p, slope); flick = SweepFloor(p, flick); }
                Arc(near, bend - up * 0.56f, slope, end, 0.17f, bloom, true);
                var feather = end - dir * (0.82f + z * 0.73f) - up * 0.19f;
                Arc(near - dir * 0.61f, bend - dir * 0.22f, flick, feather, 0.067f, 0.76f * bloom);
                var edge = p + dir * ((2.23f + z * 4.46f) * sweep) + up * ((0.58f + z * 1.69f) * k);
                if (s < 0) edge = SweepFloor(p, edge);
                Blade(p + dir * z, edge, 0.117f, Silk, 1f - Ease(dt / 0.09f), 0.32f, 0.16f * s);
                var outwards = (up * 0.86f - dir * 0.56f).normalized;
                Blade(p + outwards * 0.49f, p + outwards * ((1.78f + 2.07f * z) * k), 0.079f, LancePearl, bloom * 0.92f, 0.21f, s * 0.10f);
            }
            Shards(p, dir, dt / 0.214f, 16, 5.58f, 1.06f);
            Shards(p, -dir, dt / 0.161f, 8, 3.54f, 1.25f);
        }

        private void Impact(Vector2 p, float dt, float gain)
        {
            float u = dt / HitLife;
            float shift = Out(u);
            float flare = (1f - Ease((dt - 0.009f) / 0.052f)) * gain;
            var slash = (perp + dir * 0.51f).normalized;
            float height = 2.38f + 0.69f * shift;
            DrawGlow(p, dir, 3.16f, 1.26f, 0.68f * flare);
            Blade(p - slash * (height * 0.65f), p + slash * height, 0.103f, Silk, flare, 0.46f);
            Blade(p - dir * 2.25f, p + dir * 3.47f, 0.103f, Silk, flare, 0.44f);
            float echo = (1f - Ease(u / 0.53f)) * gain;
            float r = 0.58f + shift * 2.73f;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var up = perp * sign;
                float k = sign > 0 ? 1f : 0.59f;
                var start = p - up * 0.43f - dir * 0.74f;
                var end = p + up * (r * 1.18f * k) + dir * (r * 0.29f * sign);
                var bend = p + dir * (r * (sign > 0 ? 0.64f : 0.30f));
                Arc(start, bend, bend + up * (r * 0.75f), end, 0.102f, echo, true);
                Blade(p + up * 0.16f, p + up * (r * 0.62f) + dir * (1.44f + r * k), 0.065f, Silk, 0.79f * echo);
            }
            Shards(p, dir, u, 12, 4.46f, 1.03f);
            Shards(p, -dir, u, 6, 2.69f, 1.1f);
        }

        private void Unravel(bool wall)
        {
            if (wall && hold < 0.19f) Shards(tip, -dir, hold / 0.19f, 11, 2.48f, 1.14f);
            if (hold < 0.092f) return;
            for (int i = 0; i < 11; i++)
            {
                float u = (i + 0.16f) / 11f;
                float release = 0.092f + 0.234f * (0.5f - Sin(Asin(1f - 2f * u) / 3f));
                float v = (hold - release) / 0.174f;
                if (v <= 0f || v >= 1f) continue;
                float speed = Out(v), a = Taper(v), s = Seed(i * 11);
                int sign = i % 2 == 0 ? 1 : -1;
                if (wall && u > 0.74f && dir.y < 0f) sign = 1;
                float x = Lerp(shedFrom, head, u);
                float run = Min(2.48f + 1.18f * s, head - x);
                var start = Along(x - 0.23f + run * 0.46f * speed, 0.11f * sign);
                var end = Along(x + run * (0.32f + speed * 0.67f), sign * (0.32f + (1.22f + s * 0.62f) * speed));
                var curl = perp * (sign * (0.71f + 0.72f * s + 0.28f * speed));
                var mid = Vector2.Lerp(start, end, 0.53f);
                Arc(start, mid + curl, mid - curl * 0.69f, end, 0.044f + 0.023f * s, 0.82f * a);
                DrawGlow(end, dir, 0.46f, 0.23f, a * 0.48f);
                if (i % 3 == 0) Shards(start, dir, v, 3, 1.18f, 1.15f);
            }
        }
    }
}

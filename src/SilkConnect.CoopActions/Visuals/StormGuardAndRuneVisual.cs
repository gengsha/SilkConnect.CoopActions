// Procedural visuals for Storm Guard (风暴共御) and Rune Surge (万象归墟).
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/StormGuardView.cs & RuneSurgeView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal readonly struct StormGuardPose
{
    internal readonly Vector2 Wind, Pivot, Contact, Exit, Target;
    internal readonly float Side, Age, ClashAge, DashAge, CatchAge, CutAge, CloseAge;
    internal readonly bool AtWind;
    internal readonly int Cuts;

    internal StormGuardPose(
        Vector2 wind, Vector2 pivot, Vector2 contact, Vector2 exit, Vector2 target,
        float side, float age, float clashAge, float dashAge, float catchAge,
        float cutAge, float closeAge, bool atWind, int cuts)
    {
        Wind = wind; Pivot = pivot; Contact = contact; Exit = exit; Target = target;
        Side = side; Age = age; ClashAge = clashAge; DashAge = dashAge; CatchAge = catchAge;
        CutAge = cutAge; CloseAge = closeAge; AtWind = atWind; Cuts = cuts;
    }
}

internal readonly struct RuneLight
{
    internal readonly Vector2 Point;
    internal readonly float At;
    internal readonly float Socket;

    internal RuneLight(Vector2 point, float at, float socket)
    {
        Point = point;
        At = at;
        Socket = socket;
    }
}

internal readonly struct RunePose
{
    internal readonly Vector2 Centre, Hand;
    internal readonly float Frame, Age, Radius, Angle;
    internal readonly bool WindActive;
    internal readonly IReadOnlyList<RuneLight> Points;
    internal readonly IReadOnlyList<RuneLight> Runes;

    internal RunePose(
        Vector2 centre, Vector2 hand, float frame, float age, float radius, float angle,
        bool windActive, IReadOnlyList<RuneLight> points, IReadOnlyList<RuneLight> runes)
    {
        Centre = centre; Hand = hand; Frame = frame; Age = age; Radius = radius; Angle = angle;
        WindActive = windActive; Points = points; Runes = runes;
    }
}

internal sealed partial class SilkComboVisual
{
    internal void DrawStormGuard(GameObject caster, GameObject defender, in StormGuardPose pose)
    {
        if (failed) return;
        try
        {
            guardPart ??= new StormGuardPart(this);
            if (caster == null || defender == null || pose.Age < 0f ||
                !Begin((Vector3)pose.Pivot + Vector3.back * 0.55f))
            {
                guardPart.Visibility.Clear();
                Hide();
                return;
            }
            guardPart.Draw(pose);
            Finish();
            guardPart.Visibility.ApplyGuard(caster, pose);
        }
        catch
        {
            Fail();
        }
    }

    internal void DrawRuneSurge(GameObject caster, in RunePose pose)
    {
        if (failed) return;
        try
        {
            runePart ??= new RuneSurgePart(this);
            if (pose.Frame < 0f || pose.Age >= RuneSurgeRules.Duration * 60f ||
                !Begin((Vector3)pose.Centre + Vector3.back * 0.55f))
            {
                runePart.Visibility.Clear();
                Hide();
                return;
            }
            runePart.Draw(pose);
            Finish();
            runePart.Visibility.ApplyRuneSurge(caster, pose);
        }
        catch
        {
            Fail();
        }
    }

    private sealed class StormGuardPart
    {
        internal readonly StormVisibilityHelper Visibility = new();
        private static readonly Color Silk = new(1f, 0.995f, 0.964f);
        private static readonly Color Frost = new(0.84f, 0.907f, 0.98f);
        private static readonly Color Rim = new(0.177f, 0.215f, 0.28f);
        private static readonly Color GuardPearl = new(0.91f, 0.948f, 0.996f);
        private static readonly float[] Bands = { -4.3f, -1.39f, -0.68f, -0.33f, 0.34f, 0.68f, 1.39f, 4.3f };
        private static readonly float[] Lights = { 0f, 0.095f, 0.32f, 1f, 1f, 0.32f, 0.095f, 0f };
        private static readonly float[] Edge = { -0.72f, -0.43f, 0.43f, 0.72f };

        private readonly SilkComboVisual mesh;
        private readonly Vector2[] path = new Vector2[65];
        private Vector2 forward;

        internal StormGuardPart(SilkComboVisual mesh) => this.mesh = mesh;

        internal void Draw(in StormGuardPose pose)
        {
            forward = Vector2.right * pose.Side;
            var wind = pose.Wind - pose.Pivot;
            var contact = pose.Contact - pose.Pivot + forward * (pose.AtWind ? 1.04f : 0.67f) + Vector2.up * 0.16f;
            if (pose.CloseAge < 0.25f)
                Shelter(wind, contact, pose.Age, pose.CloseAge, pose.ClashAge >= 0f, pose.AtWind);
            if (pose.ClashAge >= 0f && pose.ClashAge < 0.48f) Answer(contact, pose.ClashAge);
            if (pose.DashAge >= 0f && pose.DashAge < 0.73f) Echoes(wind, pose.Exit - pose.Pivot, pose.DashAge);
            var target = pose.Target - pose.Pivot;
            if (pose.DashAge > 0.33f && pose.Cuts < 3) Marks(target, pose.DashAge, pose.CatchAge, pose.Cuts);
            if (pose.Cuts > 0 && pose.CutAge >= 0f && pose.CutAge < 0.38f) Cut(target, pose.CutAge, pose.Cuts);
        }

        private Vector2 Direction(float angle) => forward * Cos(angle) + Vector2.up * Sin(angle);
        private static float Bell(float a) => Exp(-a * a);
        private static float Taper(float a) => Pow(Max(0f, Sin(PI * a)), 0.68f);
        private static float Ease(float t) => SmoothStep(0f, 1f, t);
        private static float Out(float t) => 1f - Pow(1f - Clamp01(t), 3f);
        private static Vector2 Turn(Vector2 v) => new(-v.y, v.x);
        private static float Seed(int i) => Repeat(Sin(i * 37.83f + 1.32f) * 235.13f, 1f);
        private static Color Tint(Color c, float a) { c.a = Clamp01(a); return c; }
        private static Vector2 Cubic(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float u)
        {
            float v = 1f - u;
            return a * (v * v * v) + (b * v + c * u) * (3f * v * u) + d * (u * u * u);
        }

        private void DrawGlow(Vector2 p, Vector2 ax, float len, float wid, float a) =>
            mesh.Glow(p, ax, Turn(ax), len, wid, Silk, a);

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
            for (int i = 0; i <= 32; i++) path[i] = Cubic(a, b, c, d, i / 32f);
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

        private void Shelter(Vector2 wind, Vector2 stop, float age, float closed, bool spent, bool inStorm)
        {
            float set = Ease(age / 0.139f);
            float coast = Max(0f, closed);
            float open = 1f - Ease(coast / (spent ? 0.182f : 0.242f));
            if (open <= 0.001f) return;
            float inward = spent ? Out(coast / 0.203f) : Ease(coast / 0.242f);
            var cast = Vector2.up * 0.27f + forward * 0.34f;
            var ax = (wind - cast).normalized;
            var rise = Turn(ax) * Sign(ax.x);
            var tie = Vector2.Lerp(cast, wind, set);
            float creak = 0.18f + 0.47f * Sin(age * 9.3f);
            float light = Ease(age / 0.07f) * open;
            float tension = spent ? 0f : 1f;
            var strandEnd = Vector2.Lerp(tie, spent ? stop : cast, inward);
            var root = Vector2.Lerp(cast, spent ? stop : cast, inward * 0.71f);
            var edge = Vector2.Lerp(root, strandEnd, 0.33f) + rise * ((0.73f + creak) * tension);
            Arc(root, edge, Vector2.Lerp(root, strandEnd, 0.71f) - rise * (0.78f * tension), strandEnd, 0.071f, light, true);
            if (set < 1f) Flare(tie, ax, 0.82f, Taper(set));
            float bloom = Ease((age - 0.055f) / 0.152f);
            float r = (1.11f + 1.7f * bloom + 0.09f * Sin(age * 10.3f)) * (spent ? 1f : open);
            var centre = wind + Vector2.up * 0.19f;
            for (int pass = 0; pass < 2; pass++)
            {
                int s = pass == 0 ? 1 : -1;
                float tilt = s * (0.76f + 0.083f * Sin(age * 6.8f + pass));
                var major = Direction(tilt);
                var minor = Turn(major);
                float phase = age * (2.79f + 0.6f * pass) + pass * 2.41f;
                float height = r * (0.59f + 0.03f * Cos(phase * 1.5f));
                for (int limb = -1; limb <= 1; limb += 2)
                {
                    float omega = phase + limb * 1.57f;
                    for (int i = 0; i <= 64; i++)
                    {
                        float u = i / 64f, a = omega + 3.48f * (u - 0.52f);
                        float radial = 1f + 0.024f * Sin(3f * a + phase);
                        var q = centre + major * (Cos(a) * r * radial * 1.19f) + minor * (Sin(a) * height);
                        float pull = spent ? Ease(inward * (0.79f + 0.21f * u)) : 0f;
                        path[i] = Vector2.Lerp(q, stop, pull);
                    }
                    float width = limb == s ? 0.091f : 0.055f;
                    float alpha = light * bloom * (limb == s ? 1f : 0.78f);
                    DrawStroke(65, width * 1.94f, alpha * 0.70f, true, 0.54f);
                    DrawStroke(65, width, alpha, false, 0.54f);
                    float glint = Bell((Repeat(age * 0.98f + 0.13f * pass + 0.34f * limb, 1f) - 0.44f) * 7f) * alpha;
                    Flare(path[36], major, 0.61f, glint * 0.83f);
                }
            }
            if (spent)
            {
                var d = (stop - (inStorm ? wind : cast)).normalized;
                float pulse = 1f - Ease(coast / 0.171f);
                float w = Out(coast / 0.14f);
                for (int s = -1; s <= 1; s += 2)
                {
                    var front = stop + forward * (0.44f + w * 0.68f);
                    var wing = Vector2.up * (s * (s > 0 ? 1f : 0.68f));
                    var tip = stop - forward * (0.57f + 1.63f * w) + wing * (1.64f + 1.55f * w);
                    Arc(stop - wing * 0.28f, front + wing * 0.42f, front + wing * 1.86f, tip, 0.155f, pulse, true);
                }
                DrawGlow(stop, d, 2.41f, 1.01f, pulse * 0.61f);
            }
        }

        private void Answer(Vector2 p, float t)
        {
            float pinch = Out(t / 0.15f);
            float alpha = 1f - Ease((t - 0.06f) / 0.21f);
            if (alpha < 0.002f) return;
            var n = (Vector2.up + forward * 0.36f).normalized;
            float high = 1.72f + pinch * 0.67f;
            Blade(p - n * 1.12f, p + n * high, 0.084f, Silk, alpha, 0.37f);
            Flare(p, forward, 1.34f, alpha);
            for (int s = -1; s <= 1; s += 2)
            {
                var up = Vector2.up * s;
                var e = p + up * ((0.68f + 1.48f * pinch) * (s < 0 ? 0.44f : 1f)) - forward * pinch;
                Arc(p - forward * 0.74f, p + forward * 1.37f, p + up * 1.76f, e, 0.102f, alpha);
            }
            float travel = Out(t / 0.35f);
            var tint = Tint(Silk, alpha);
            for (int i = 0; i < 8; i++)
            {
                var d = Direction((Seed(i) - 0.52f) * 3.53f);
                var tip = p + d * (travel * (1.33f + 1.44f * Seed(i + 4)));
                var basePt = tip - d * 0.54f;
                var mid = tip - d * 0.19f;
                var edge = Turn(d) * 0.04f;
                mesh.Triangle(basePt, mid + edge, tip, tint);
                mesh.Triangle(basePt, tip, mid - edge, tint);
            }
        }

        private void Echoes(Vector2 wind, Vector2 end, float t)
        {
            float span = end.magnitude;
            float z = Ease((t - 0.043f) / 0.139f);
            if (t < 0.45f)
            {
                float after = Ease((t - 0.16f) / 0.29f);
                var a = forward * (span * after * 0.7f);
                var b = forward * (span * z) + Vector2.up * (0.40f * z);
                if (z > 0.08f)
                {
                    Blade(a, b, 0.088f, GuardPearl, (1f - after) * 0.88f, 0.67f, 0.024f);
                    DrawGlow(b, forward, 2.4f, 0.33f, Taper(z));
                }
            }
            for (int j = 0; j < 2; j++)
            {
                float shift = t - (j == 0 ? 0f : 0.057f);
                float u = Clamp01(shift / 0.397f);
                float opacity = Ease(shift / 0.076f) * (1f - Ease((shift - 0.32f) / 0.174f));
                if (opacity <= 0.004f) continue;
                bool high = j == 0;
                float d = high ? 1f : -1f;
                var b = wind + Vector2.up * (high ? 1f : -0.71f);
                bool windAhead = wind.x * forward.x > 0f;
                var h1 = (windAhead ? wind + forward * 0.82f : -forward * 1.3f) + Vector2.up * (high ? 4.34f : -0.34f);
                var h2 = end * 0.60f + Vector2.up * (high ? 2.56f : 1.93f);
                var e = end + forward * 0.49f + Vector2.up * (high ? 0.56f : 0.33f);
                float travel = Ease(u);
                float from = Min(travel, Ease(Clamp01((shift - 0.118f) / 0.38f)));
                var at = Cubic(b, h1, h2, e, travel);
                var ax = (Cubic(b, h1, h2, e, Min(1f, travel + 0.023f)) - Cubic(b, h1, h2, e, Max(0f, travel - 0.023f))).normalized;
                var up = Turn(ax) * forward.x;
                for (int i = 0; i < 3; i++)
                {
                    for (int k = 0; k <= 52; k++)
                    {
                        float v = k / 52f, x = Lerp(from, travel, v);
                        float wave = 0.19f * Sin(x * 11.4f + shift * 16f + i * 0.97f) * d;
                        float off = ((i == 0 ? 0f : i == 1 ? -0.26f : 0.24f) + wave) * Taper(v);
                        path[k] = Cubic(b, h1, h2, e, x) + Vector2.up * off;
                    }
                    if (i == 0) DrawStroke(53, 0.179f, 0.43f * opacity, true, 0.86f);
                    DrawStroke(53, i == 0 ? 0.09f : 0.037f, (i == 0 ? 0.94f : 0.65f) * opacity, false, 0.83f);
                }
                float glow = opacity * (1f - Ease((shift - 0.31f) / 0.136f));
                DrawGlow(at, ax, 1.94f, 0.84f, glow * 0.68f);
                Blade(at - ax * 2.28f - up * 0.27f, at + ax * 1.67f + up * 0.06f, 0.043f, Silk, glow, 0.76f);
                var a = at - ax * 0.13f + up * 0.35f;
                Blade(a - ax * 1.28f, a + ax * 0.60f, 0.345f, Frost, 0.33f * glow, 0.71f, -0.056f);
                for (int c = -1; c <= 1; c += 2)
                {
                    var dir = up * c;
                    Arc(a - ax * 1.19f + dir * 0.72f + up * 0.17f, a - ax * 0.22f + dir * 0.24f,
                        a + ax * 0.33f + dir * 0.35f, a + ax * 0.59f - up * 0.05f, 0.125f, 0.92f * glow);
                    Blade(a - ax * 0.43f + dir * 0.16f, a + ax * 0.50f, 0.106f, Silk, 0.41f * glow, 0.64f, c * 0.083f);
                    var heel = at - ax * (2.66f + 0.53f * c) + dir * 0.47f;
                    Arc(heel, heel + ax * 0.63f - up * 0.76f, at - ax * 0.79f + dir * 0.27f, at + ax * 0.22f, 0.16f, 0.64f * glow);
                }
            }
        }

        private void Marks(Vector2 p, float t, float release, int step)
        {
            float settle = Clamp01(release / 0.15f);
            float pulled = Ease(settle);
            float fade = 1f - Ease(release < 0f ? (t - 0.75f) / 0.14f : (release - 0.25f) / 0.12f);
            if (fade <= 0.001f) return;
            for (int i = 0; i < 4; i++)
            {
                float a = i switch { 0 => 0.71f, 1 => -0.53f, 2 => 0.29f, _ => -1.04f };
                var d = Direction(a);
                var bent = Turn(d) * forward.x;
                float u = Ease((t - 0.33f - i * 0.045f) / 0.13f);
                float alpha = u * fade * (step == 0 ? 0.91f : 0.38f);
                float k = Seed(i + 21);
                float r = (1.84f + k * 1.55f) * (0.84f + pulled * 0.16f);
                int sign = i % 2 == 0 ? 1 : -1;
                var origin = p + bent * (sign * (0.72f - 0.38f * pulled) + 0.13f * i - 0.18f);
                var b = origin + d * (r * sign);
                var to = Vector2.Lerp(b, origin - d * (r * sign), u);
                float h = (0.44f - 0.42f * pulled) * -sign;
                Arc(b, Vector2.Lerp(b, to, 0.31f) + bent * h, Vector2.Lerp(b, to, 0.74f) - bent * (h * 0.33f),
                    to, 0.039f + pulled * 0.024f, alpha, true);
                if (u < 1f) Flare(to, d, 0.47f, Taper(u) * 0.75f * fade);
                float glint = Bell((settle - 0.78f - i * 0.041f) / 0.155f) * alpha;
                Flare(origin + d * (r * (i % 2 == 0 ? -0.67f : 0.57f)), d, 0.65f, glint);
            }
        }

        private void Cut(Vector2 p, float t, int count)
        {
            if (count < 3)
            {
                var d = Direction(count == 1 ? 0.36f : -0.49f);
                var src = p + Vector2.up * (count == 1 ? -0.31f : 0.43f);
                float bright = 1f - Ease(t / 0.082f);
                float h = 2.42f + 0.88f * Out(t / 0.065f);
                DrawGlow(src, d, 3.07f, 0.60f, 0.69f * bright);
                Blade(src - d * h, src + d * h, 0.087f, Silk, bright, 0.62f);
                for (int i = -1; i <= 1; i += 2)
                {
                    var dir = d * i;
                    Blade(src + dir * 1.21f + Vector2.up * 0.17f, src + dir * (h + 0.65f) + Vector2.up * 0.23f, 0.026f, Silk, bright, 0.26f);
                }
                return;
            }
            float flare = 1f - Ease((t - 0.021f) / 0.055f);
            float silk = 1f - Ease((t - 0.042f) / 0.142f);
            float k = Out(t / 0.093f);
            float shrink = Ease((t - 0.066f) / 0.127f);
            DrawGlow(p, forward, 3.4f, 2.43f, 0.68f * flare);
            for (int i = 0; i < 2; i++)
            {
                var ax = Direction(i == 0 ? 0.78f : -0.606f);
                var n = Turn(ax) * forward.x;
                float end = i == 0 ? 4.13f : 3.57f;
                int sign = i == 0 ? 1 : -1;
                float scale = 0.87f + 0.17f * k;
                var start = p - ax * ((i == 0 ? 2.83f : 4.44f) * scale);
                var dest = p + ax * (end * scale);
                float strength = silk * (i == 0 ? 1f : 0.90f);
                DrawGlow(p, ax, 5.26f, 0.61f, 0.78f * flare);
                Blade(start, dest, 0.191f, Rim, 0.71f * strength, 0.56f);
                Blade(start, dest, 0.143f, Silk, strength, 0.53f);
                for (int j = -1; j <= 1; j += 2)
                {
                    var outer = j < 0 ? start : dest;
                    var to = outer + ax * (j * (0.55f + 0.83f * k));
                    var u = Vector2.Lerp(p, to, shrink * 0.79f);
                    Blade(u, to, 0.086f, Silk, 1f - Ease((t - 0.044f) / 0.139f), 0.34f);
                    var shift = n * (sign * j);
                    Arc(p + ax * (j * 0.28f), Vector2.Lerp(p, to, 0.46f) + shift * 0.085f,
                        to + shift * (0.21f + 0.53f * k) - ax * (j * 0.73f), to + shift * 0.22f, 0.053f, 0.94f * silk);
                    Flare(Vector2.Lerp(p, to, 0.71f + 0.16f * k), ax, 0.67f, 0.78f * flare);
                }
            }
            for (int j = 0; j < 19; j++)
            {
                float v = Clamp01(t / (0.21f + 0.16f * Seed(j + 15)));
                if (v >= 1f) continue;
                float size = Seed(j + 6);
                var d = Direction(Seed(j * 17 + 10) * 2f * PI);
                if (d.y < -0.51f) d.y *= -0.75f;
                var at = p + d * (Out(v) * (1.2f + 2.6f * size)) - Vector2.up * (0.7f * v * v);
                Blade(at - d * ((0.22f + 0.56f * size) * (1f - v)), at, 0.03f + 0.045f * size, j % 3 == 0 ? Frost : Silk, 1f - Ease(v));
            }
        }
    }

    private sealed class RuneSurgePart
    {
        internal readonly StormVisibilityHelper Visibility = new();
        private static readonly Color Silk = new(1f, 0.995f, 0.964f);
        private static readonly Color Mist = new(0.70f, 0.80f, 0.94f);
        private static readonly Color Rim = new(0.177f, 0.215f, 0.28f);
        private static readonly Color RunePearl = new(0.91f, 0.948f, 0.996f);
        private static readonly float[] Bands = { -4.3f, -1.39f, -0.68f, -0.33f, 0.34f, 0.68f, 1.39f, 4.3f };
        private static readonly float[] Lights = { 0f, 0.095f, 0.32f, 1f, 1f, 0.32f, 0.095f, 0f };
        private static readonly float[] Edge = { -0.72f, -0.43f, 0.43f, 0.72f };

        private readonly SilkComboVisual mesh;
        private readonly Vector2[] path = new Vector2[65];
        private readonly Color32[] tints = new Color32[Bands.Length];
        private float windEnded = -1f;

        internal RuneSurgePart(SilkComboVisual mesh) => this.mesh = mesh;

        internal void Draw(in RunePose pose)
        {
            if (!pose.WindActive && pose.Age < RuneSurgeRules.Pull) DrawEye(pose);
            if (pose.Frame >= 56f && pose.Frame < 96f)
            {
                float t = Clamp01((pose.Frame - 56f) / 39f);
                DrawThread(pose.Hand - pose.Centre, Vector2.zero, Out(t * 1.72f), Taper(t) * 0.88f, 0);
            }
            float age = pose.Age;
            if (age < 0f)
            {
                for (int i = 0; i < pose.Points.Count; i++)
                {
                    var mark = pose.Points[i];
                    var point = mark.Point - pose.Centre;
                    float t = pose.Frame - mark.At;
                    float visible = Ease((t - 4f) / 9f);
                    Seal(point, 0.14f * Sin(i + t * 0.11f), 0.64f, visible * 0.88f, i);
                    if (t >= 7f) DrawThread(Vector2.zero, point, Out((t - 7f) / 15f), visible * 0.40f, i + 1);
                }
                return;
            }
            float spinAge = age - RuneSurgeRules.Pull;
            if (spinAge < 0f)
            {
                for (int i = 0; i < pose.Runes.Count; i++)
                {
                    var rune = pose.Runes[i];
                    Recall(rune.Point - pose.Centre, rune.Socket, i, age);
                }
                if (spinAge >= -6f)
                {
                    for (int i = 0; i < 3; i++)
                        Curl(i * 2.094f - 0.91f, 2.64f, pose.Radius, 0.16f, 0.064f, Ease((spinAge + 6f) / 6f), i);
                }
                return;
            }
            if (age >= RuneSurgeRules.Vent)
            {
                Wave(age - RuneSurgeRules.Vent, pose.Radius);
                return;
            }
            float turn = Clamp01(spinAge / RuneSurgeRules.Spin);
            float squeeze = Clamp01((spinAge - RuneSurgeRules.Spin) / RuneSurgeRules.Collapse);
            float held = Clamp01((spinAge - RuneSurgeRules.Spin - RuneSurgeRules.Collapse) / RuneSurgeRules.Pause);
            if (squeeze < 1f) Wheel(spinAge, pose.Angle, pose.Radius, turn, squeeze, pose.Runes);
            Knot(spinAge, squeeze, held);
        }

        private void DrawEye(in RunePose pose)
        {
            if (windEnded < 0f) windEnded = pose.Frame;
            float elapsed = pose.Frame - windEnded;
            float fade = Ease(elapsed / 30f);
            float handoff = Ease((pose.Age - RuneSurgeRules.Pull + 6f) / 6f);
            float light = (0.63f - 0.31f * fade) * (1f - handoff);
            for (int i = 0; i < 3; i++)
                Curl(i * 2.094f - 0.91f + elapsed * 0.041f, 2.64f, RuneSurgeRules.Rim * (0.84f - 0.13f * fade), 0.16f, 0.069f, light, i);
        }

        private static Vector2 Direction(float angle) => new(Cos(angle), Sin(angle));
        private static Vector2 Socket(float angle, float radius) => Direction(angle) * radius;
        private static float Bell(float a) => Exp(-a * a);
        private static float Taper(float a) => Pow(Max(0f, Sin(PI * Clamp01(a))), 0.68f);
        private static float Ease(float t) => SmoothStep(0f, 1f, t);
        private static float Out(float t) => 1f - Pow(1f - Clamp01(t), 3f);
        private static Vector2 Turn(Vector2 v) => new(-v.y, v.x);
        private static float Seed(int i) => Repeat(Sin(i * 37.83f + 1.32f) * 235.13f, 1f);
        private static Color Tint(Color c, float a) { c.a = Clamp01(a); return c; }
        private static Vector2 Cubic(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float u)
        {
            float v = 1f - u;
            return a * (v * v * v) + (b * v + c * u) * (3f * v * u) + d * (u * u * u);
        }

        private void DrawGlow(Vector2 p, Vector2 ax, float len, float wid, float a) =>
            mesh.Glow(p, ax, Turn(ax), len, wid, Silk, a);

        private void DrawStroke(int cnt, float width, float alpha, bool rim = false, float peak = 0.78f)
        {
            if (alpha < 0.005f || width < 0.001f) return;
            var bands = rim ? Edge : Bands;
            for (int j = 0; j < bands.Length; j++)
                tints[j] = rim ? Tint(Rim, j is 0 or 3 ? 0f : alpha) : Tint(Silk, alpha * Lights[j]);
            for (int i = 0; i < cnt; i++)
            {
                var tangent = path[Min(i + 1, cnt - 1)] - path[Max(i - 1, 0)];
                float u = i / (float)(cnt - 1);
                float edge = Pow(Max(0f, Sin(u * PI)), 0.62f);
                float weight = width * edge * (0.6f + 0.29f * u + 0.92f * Bell((u - peak) * 7f));
                var n = Turn(tangent.normalized) * weight;
                for (int j = 0; j < bands.Length; j++)
                    mesh.GridVertex(path[i] + n * bands[j], tints[j], i, j, bands.Length);
            }
        }

        private void Arc(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float width, float alpha, bool rim = false)
        {
            if (alpha < 0.005f) return;
            for (int i = 0; i <= 32; i++) path[i] = Cubic(a, b, c, d, i / 32f);
            if (rim) DrawStroke(33, width * 2.14f, alpha * 0.77f, true);
            DrawStroke(33, width, alpha);
        }

        private void Blade(Vector2 a, Vector2 b, float radius, Color color, float alpha, float swell = 0.30f, float curvature = 0f)
        {
            if (radius < 0.003f || alpha <= 0.002f) return;
            var cross = Turn((b - a).normalized);
            var tint = Tint(color, alpha);
            Color32 fill = tint;
            for (int i = 1; i < 40; i++)
            {
                float u = i / 40f, shift = Sin(u * PI);
                float w = radius * Pow(Max(0f, shift), 0.76f) * (0.7f + 0.40f * Bell((u - swell) * 5.5f));
                var p = Vector2.Lerp(a, b, u) + cross * (curvature * shift);
                var left = p + cross * w;
                var right = p - cross * w;
                if (i == 1) mesh.Triangle(a, right, left, tint);
                mesh.GridVertex(left, fill, i - 1, 0, 2);
                mesh.GridVertex(right, fill, i - 1, 1, 2);
                if (i == 39) mesh.Triangle(left, right, b, tint);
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

        private void Seal(Vector2 p, float tilt, float size, float alpha, int i)
        {
            if (alpha < 0.008f || size < 0.03f) return;
            var y = Direction(PI * 0.5f + tilt);
            var x = new Vector2(y.y, -y.x);
            var u = x * size;
            var v = y * size;
            DrawGlow(p, x, 1.48f * size, 1.38f * size, 0.41f * alpha);
            var cap = p + v * 0.53f;
            var foot = p - v * 0.80f;
            Blade(p - v * 0.91f, p + v * 0.78f, 0.058f * size, RunePearl, alpha, 0.58f);
            for (int s = -1; s <= 1; s += 2)
            {
                var a = u * s;
                var left = p + a * 0.40f - v * 0.025f;
                Arc(foot, p - v * 0.38f + a * 0.05f, left - v * 0.015f, left, 0.077f * size, alpha, true);
                Arc(left, left + v * 0.29f, p + a * 0.12f + v * 0.48f, cap, 0.066f * size, alpha, true);
                var horn = cap + a * (i % 2 == 0 ? 0.55f : 0.36f) + v * (i % 2 == 0 ? 0.23f : 0.38f);
                Arc(left - v * 0.32f, p + a * 0.76f + v * 0.04f, horn - v * 0.06f, horn, 0.047f * size, alpha * 0.93f);
                Blade(left - v * 0.12f, left + v * 0.15f, 0.065f * size, Silk, alpha, 0.65f);
                for (int j = 0; j <= 24; j++)
                {
                    float t = j / 24f, theta = (t * 0.77f - 0.43f) * PI;
                    path[j] = p + (0.72f + 0.047f * Sin(t * PI)) * (a * Cos(theta) + v * Sin(theta));
                }
                DrawStroke(25, 0.048f * size, alpha * 0.88f, false, s == 1 ? 0.69f : 0.31f);
            }
            Blade(p - u * 0.24f, p + u * 0.24f, 0.044f * size, Silk, alpha, 0.5f);
            Blade(p - v * 0.23f, p + v * 0.23f, 0.096f * size, Silk, alpha, 0.5f);
            DrawGlow(p, x, 0.52f * size, 0.61f * size, alpha * 0.61f);
        }

        private void Curl(float start, float sweep, float r, float pulse, float width, float alpha, int k, bool rim = false)
        {
            if (alpha < 0.008f || width < 0.003f) return;
            for (int i = 0; i <= 64; i++)
            {
                float t = i / 64f, a = start + sweep * t;
                float d = r + pulse * (0.48f * Sin(a * 3.07f + k * 1.47f) + 0.52f * Cos(a * 2.17f + k * 3.13f));
                path[i] = Socket(a, d);
            }
            if (rim) DrawStroke(65, width * 1.87f, alpha * 0.53f, true, 0.54f);
            DrawStroke(65, width, alpha, false, 0.55f);
        }

        private void DrawThread(Vector2 a, Vector2 b, float u, float alpha, int i)
        {
            if (alpha < 0.005f) return;
            var ax = (b - a).normalized;
            var curl = Turn(ax);
            float reach = Min(4.24f, (b - a).magnitude * 0.45f);
            var first = Vector2.Lerp(a, b, 0.29f) + curl * reach;
            var last = Vector2.Lerp(a, b, 0.74f) - curl * (reach * 0.36f);
            for (int j = 0; j <= 48; j++) path[j] = Cubic(a, first, last, b, u * j / 48f);
            DrawStroke(49, 0.116f, alpha * 0.48f, true, 0.60f);
            DrawStroke(49, 0.065f, alpha, false, 0.60f);
            Flare(path[48], ax, 0.72f, 0.86f * Taper(u) * alpha);
            if (i % 2 == 0) Arc(a, first - curl * 0.44f, last + curl * 0.32f, b, 0.038f, alpha * 0.59f);
        }

        private void Recall(Vector2 a, float phi, int i, float age)
        {
            var b = Socket(phi, RuneSurgeRules.Rim);
            float u = Clamp01((age - 0.95f * i) / (RuneSurgeRules.Pull - 5f));
            float v = Ease(u);
            float lift = 1f - Ease((u - 0.45f) / 0.55f);
            var n = Turn((b - a).normalized);
            float reach = Min(4.17f, (b - a).magnitude * 0.53f + 0.23f);
            var first = Vector2.Lerp(a, b, 0.38f) + n * (reach * 0.94f) + Vector2.up * 0.42f;
            var last = b - Turn(Direction(phi)) * (reach * 0.84f);
            var p = Cubic(a, first, last, b, v);
            float end = Max(0f, u - 0.38f);
            float glow = Taper(u);
            if (u < 0.95f)
            {
                DrawThread(Vector2.zero, a, Out(age / 9f), lift * 0.74f, i);
                DrawGlow(a, Vector2.up, 0.93f, 0.63f, lift * 0.4f);
            }
            for (int num = 0; glow > 0f && num < 2; num++)
            {
                for (int j = 0; j <= 42; j++)
                {
                    float t = j / 42f, w = Ease(Lerp(end, u, t));
                    path[j] = Cubic(a, first, last, b, w) + n * (num * Sin(PI * t) * (0.21f + 0.19f * Sin(12f * w)));
                }
                DrawStroke(43, num == 0 ? 0.097f : 0.034f, (num == 0 ? 0.87f : 0.6f) * glow, false, 0.70f);
            }
            Seal(p, 0.62f * Sin(phi + PI * u) * glow, 0.62f + 0.12f * v + 0.22f * glow, 0.97f, i);
            DrawGlow(p, Vector2.right, 0.89f, 0.64f, glow * 0.64f);
        }

        private void Wheel(float age, float angle, float r, float spin, float squeeze, IReadOnlyList<RuneLight> runes)
        {
            float enter = Ease((age + 6f) / 10f);
            float arcLight = enter * (1f - 0.36f * squeeze);
            float rotation = angle - 0.31f;
            for (int i = 0; i < 3; i++)
            {
                float a = rotation + 2.0944f * i, q = Sin(a + age * 0.19f);
                Curl(a - 0.78f, 2.86f, r * (0.96f + 0.038f * q), 0.25f * (1f - squeeze), 0.127f, arcLight * 0.91f, i, true);
                Curl(a - 0.82f, 2.23f, r * (1.09f + 0.065f * q), 0.16f, 0.048f, arcLight * 0.61f, i + 4);
                Curl(a + 0.07f, 1.96f, r * (0.83f + 0.057f * q), 0.36f * (1f - squeeze), 0.071f, arcLight * 0.72f, i + 7);
            }
            float extent = 0.74f * (1f - Ease((squeeze - 0.23f) / 0.77f));
            float light = 1f - Ease((squeeze - 0.58f) / 0.42f);
            float reach = (0.97f + 0.65f * squeeze) * enter;
            for (int i = 0; i < runes.Count; i++)
            {
                float phase = runes[i].Socket + angle;
                var v = Direction(phase);
                var p = v * r;
                for (int k = 0; k < 2; k++)
                {
                    for (int j = 0; j <= 32; j++)
                    {
                        float f = j / 32f, a = phase - reach * (1f - f);
                        float rad = r + (0.31f + k * 0.36f + 2.18f * squeeze) * (1f - f) * (1f - f);
                        path[j] = Socket(a, rad);
                    }
                    DrawStroke(33, k == 0 ? 0.157f : 0.055f, enter * (k == 0 ? 0.83f : 0.69f) * light, false, 0.78f);
                }
                float tilt = Sin(phase) * 0.22f * enter + 0.14f * Sin(age * 0.18f + i);
                Seal(p, tilt, extent * (1f + 0.16f * Sin(phase * 2f + 0.35f)), light, i);
                float glint = Bell((Repeat(spin * 2f + i * 0.177f, 1f) - 0.45f) * 7f);
                Flare(p, Turn(v), 0.77f, light * glint * 0.81f);
            }
            for (int i = 0; i < 19; i++)
            {
                float a = rotation * (1f + Seed(i) * 0.36f) + Seed(i + 8) * 2f * PI;
                var at = Socket(a, r * (0.65f + 0.63f * Seed(i + 30)));
                var v = Turn(Direction(a));
                float glint = arcLight * (0.4f + 0.47f * Sin(i + age * 0.35f));
                Blade(at - v * 0.48f, at + v * 0.10f, 0.038f, RunePearl, glint, 0.73f, 0.09f);
            }
        }

        private void Knot(float t, float squeeze, float held)
        {
            float u = Ease(squeeze);
            float charge = Ease((squeeze - 0.08f) / 0.64f);
            float tiny = Ease(held);
            float spin = t * 0.32f;
            float core = (1.04f - 0.40f * tiny) * charge;
            if (charge < 0.01f) return;
            for (int i = 0; i < 6; i++)
            {
                float a = spin + i * PI / 3f;
                float extent = (1f - u) * 4.53f + 0.63f;
                for (int j = 0; j <= 44; j++)
                {
                    float w = j / 44f;
                    path[j] = Socket(a - 3.45f * w, (0.12f + extent * w) * (0.91f + 0.1f * Sin(i + w * 5f)));
                }
                DrawStroke(45, 0.089f, charge * (1f - tiny) * 0.97f, false, 0.36f);
            }
            for (int i = 0; i < 3; i++)
                Curl(spin * 1.37f + 2.094f * i, 3.97f, core * (0.85f + 0.19f * i), 0.126f, 0.094f, charge, i);
            DrawGlow(Vector2.zero, Vector2.right, 2.74f, 2.74f, charge * 0.9f);
            DrawGlow(Vector2.zero, Vector2.right, 1.37f, 1.37f, charge);
            Blade(-Vector2.up * core, Vector2.up * core, 0.64f * core, Silk, charge, 0.5f);
            Flare(Vector2.zero, Vector2.right, 0.91f + tiny * 1.84f, charge * (0.57f + 0.43f * tiny));
            for (int i = 0; i < 14; i++)
            {
                float a = Seed(i) * PI * 2f + spin * 0.09f;
                var d = Direction(a);
                var p = d * (0.41f + 4f * Pow(1f - Repeat(t * 0.048f + Seed(i + 3), 1f), 3f));
                Blade(p, p + d * (0.37f + Seed(i + 4) * 0.81f), 0.035f, Silk, charge * (1f - tiny), 0.26f);
            }
        }

        private void Wave(float t, float distance)
        {
            const float max = RuneSurgeRules.Range;
            float flash = 1f - Ease((t - 0.32f) / 4.81f);
            float wave = 1f - Ease((t - 6f) / 12.3f);
            float fan = 1f - Ease((t - 3f) / 15f);
            float launch = Out(t / 11f);
            float close = Ease((t - 5f) / 14f);
            DrawGlow(Vector2.zero, Vector2.right, 11.1f, 5.28f, 0.64f * flash);
            DrawGlow(Vector2.zero, Vector2.up, 4.2f, 1.61f, 0.93f * flash);
            Flare(Vector2.zero, Vector2.right, 3.62f, flash);
            if (wave > 0.002f)
            {
                for (int i = 0; i < 6; i++)
                {
                    float a = i * PI / 3f + 0.31f;
                    Curl(a - 0.86f, 1.65f, distance, 0.09f, 0.23f, wave * 0.95f, i, true);
                    Curl(a - 0.83f, 1.44f, distance * (0.88f + 0.026f * Sin(i)), 0.29f, 0.073f, wave * 0.88f, i + 7);
                    Curl(a - 0.24f, 1.13f, distance * 0.76f, 0.26f, 0.048f, wave * 0.63f, i + 3);
                }
            }
            for (int i = 0; fan > 0f && i < 12; i++)
            {
                float a = i * PI / 6f + 0.10f + 0.08f * Sin(i * 2.73f);
                var d = Direction(a);
                var pNorm = Turn(d);
                float size = Seed(i + 4);
                float reach = (i % 2 == 0 ? 0.97f : 0.71f) * (0.84f + 0.12f * size);
                float r = Min(max, distance + 0.47f + 1.2f * flash) * reach;
                var tip = d * r;
                var foot = d * (r * (0.038f + close * 0.88f));
                var side = pNorm * ((0.58f + size * 0.67f) * (1f - close));
                float k = i % 2 == 0 ? 1f : 0.60f;
                var m = Vector2.Lerp(foot, tip, 0.58f);
                float alpha = fan * k;
                Blade(foot, tip, 0.105f * k, Silk, alpha, 0.42f, (0.94f - 0.55f * launch) * (1f - close));
                Arc(foot, foot + side * 1.72f + d * 0.7f, m + side, tip, 0.112f * k, alpha * 0.93f);
                Arc(foot, m - side * 0.78f, tip - side * 0.98f - d * 0.52f, tip, 0.048f * k, alpha * 0.83f);
                if (i % 2 == 0)
                    Flare(Socket(a + 0.06f, Min(max, distance * 0.96f)), d, 0.72f + 0.57f * size, wave * 0.83f * Taper(t / 15f));
            }
            if (t > 4f && t < 38f)
            {
                for (int i = 0; i < 6; i++)
                {
                    float a = i * PI / 3f + 0.14f, u = Ease((t - 3f) / 33f);
                    var dir = Direction(a);
                    Arc(dir * (0.54f + u * 4.88f), Socket(a + 0.71f, 3.8f + u * 2.14f),
                        Socket(a + 0.42f, 6.51f + 2.34f * u) - Turn(dir) * (2.94f + u * 2.8f),
                        Socket(a + 0.42f, 6.51f + 2.34f * u), 0.074f, Taper(u) * 0.86f);
                }
            }
            for (int i = 0; i < 68; i++)
            {
                float q = Clamp01((t - 0.7f - Seed(i + 3) * 6f) / (26f + Seed(i + 21) * 29f));
                if (q <= 0f || q >= 1f) continue;
                float a = Seed(i + 59) * 2f * PI + 0.22f * Sin(q * 3f + i);
                var d = Direction(a);
                float r = Out(q) * (0.18f + 0.76f * Seed(i + 2)) * max;
                var p = d * r - Vector2.up * (1.34f * q * q);
                var v = (d * (1f - q) - Vector2.up * 0.21f + Turn(d) * (Sin(7f * q + i) * 0.45f)).normalized;
                float len = 0.14f + (0.21f + Seed(i + 82) * 0.58f) * (1f - q);
                float glow = Taper(q);
                if (i % 6 == 0) Arc(p - v * (len * 1.48f), p + Turn(v) * 0.48f, p - Turn(v) * 0.29f, p, 0.052f, 0.87f * glow);
                else Blade(p - v * len, p + v * 0.12f, 0.027f + Seed(i) * 0.047f, i % 3 == 0 ? Mist : Silk, glow, 0.64f, 0.112f * Sin(i * 0.6f + q * 7f));
            }
        }
    }
}

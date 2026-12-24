// Procedural visuals for Twin Cocoon (双生蚕茧): outer silk shell mantle, inner threads,
// single-use shield crack (retaining inner threads), burst open explosion, and pale-blue lifeblood orb transfer.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/TwinCocoonView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class TwinCocoonVisual : SilkMesh
{
    private static readonly Color Ink = new(0.022f, 0.024f, 0.049f);
    private static readonly Color CocoonPearl = new(0.89f, 0.94f, 0.98f);
    private static readonly Color SilkBlue = new(0.25f, 0.78f, 1f);
    private static readonly Color DeepBlue = new(0.05f, 0.36f, 0.88f);
    private static readonly Vector2 CentreOffset = Vector2.up * 0.22f;

    private static readonly (float Edge, float Strength)[] Brush =
    {
        (-3.7f, 0f), (-1.15f, 0.14f), (-0.54f, 0.41f), (-0.31f, 1f),
        (0.24f, 0.98f), (0.57f, 0.29f), (1.6f, 0.09f), (3.5f, 0f)
    };

    private Vector2 axis, normal;
    private float half;
    private float brokenAt = float.PositiveInfinity;
    private bool failed;

    internal TwinCocoonVisual() : base("SilkConnect TwinCocoon", 8) { }

    private static float Ease(float t) => SmoothStep(0f, 1f, t);
    private static float Unwind(float t) => 1f - Pow(1f - Clamp01(t), 3f);
    private static float Seed(int n) => Repeat(Sin(n * 18.71f + 4.23f) * 571.17f, 1f);
    private static Vector2 Perp(Vector2 v) => new(-v.y, v.x);
    private Vector2 Local(float x, float y) => CentreOffset + axis * x + normal * y;

    internal void Draw(
        TwinCocoonSnapshot snap,
        Vector2 firstPos,
        Vector2 secondPos,
        float age,
        float duration,
        Vector2 firstDrift = default,
        Vector2 secondDrift = default)
    {
        if (failed) return;
        try
        {
            var mid = (firstPos + secondPos) * 0.5f;
            var delta = secondPos - firstPos;
            float dist = delta.magnitude;
            axis = dist > 0.01f ? delta / dist : Vector2.right;
            normal = Perp(axis);
            if (normal.y < 0f) normal = -normal;
            half = dist * 0.5f;

            var origin = new Vector3(mid.x, mid.y, -0.17f);
            if (!Begin(origin)) return;

            if (snap.Phase == TwinCocoonPhase.Burst)
            {
                float t = Clamp01(age / Max(0.05f, duration));
                Open(t, 2.8f, snap.BrokenSide != 0);
                if ((snap.Mask & 1) != 0) Transfer(-1, t, false, firstDrift);
                if ((snap.Mask & 2) != 0) Transfer(1, t, snap.Mask == 3, secondDrift);
                Finish();
                return;
            }

            if (snap.Mask != 0) brokenAt = Min(age, brokenAt);
            float since = age - brokenAt;
            float shell = 1f - Ease(since / 0.12f);
            float weave = Unwind(age / 0.20f);
            float breath = Sin(age * 8f);
            float radius = 1.45f * (0.84f + 0.16f * weave + 0.025f * breath);
            float fade = 1f;
            float light = (0.80f + 0.20f * shell) * fade;

            Glow(CentreOffset, axis, normal, half + radius, radius * 1.3f, Ink, 0.30f * light);
            for (int side = -1; side <= 1; side += 2)
            {
                if (shell > 0f) Mantle(side, radius, age, weave, fade * shell, 0f);
                Wrap(side, age, weave, light);
                Tie(side, age, weave, light);
            }
            if (since >= 0f && since < 0.31f)
                Crack(snap.Mask == 1 ? -1 : 1, radius, since / 0.31f);

            Finish();
        }
        catch
        {
            failed = true;
            DisposeMesh();
        }
    }

    private void Strand(int count, float width, float alpha, bool outline = false)
    {
        if (outline) Stroke(count, width * 1.85f, Ink, 0.83f * alpha, 1f);
        Stroke(count, width * 5.1f, CocoonPearl, 0.10f * alpha, 1f);
        Thread(count, width, White, alpha);
    }

    private void Arc(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float width, float alpha, bool outline = false)
    {
        if (alpha < 0.005f) return;
        for (int i = 0; i <= 24; i++)
        {
            float t = i / 24f;
            float s = 1f - t;
            Path[i] = a * (s * s * s) + (b * s + c * t) * (3f * s * t) + d * (t * t * t);
        }
        Strand(25, width, alpha, outline);
    }

    private void Mantle(int side, float radius, float age, float weave, float alpha, float split)
    {
        float phase = age * 5.4f + side * 1.07f;
        float wave = Sin(phase);
        float reach = half + radius * (1.13f + 0.038f * wave);
        float height = radius * 1.32f + 0.076f * half;
        var lift = Vector2.up * 1.11f;
        float sweep = 0.31f + 0.80f * weave - 0.71f * split + 0.045f * wave;
        float start = -0.078f + 0.034f * Cos(phase) + 0.25f * split;
        const int steps = 64;
        for (int i = 0; i <= steps; i++)
        {
            float u = i / (float)steps;
            float angle = PI * (start + sweep * u);
            float x = Cos(angle);
            float y = Sin(angle);
            float irregular = Sin(3.7f * angle + phase) + 0.43f * Sin(7f * angle - phase * 0.62f);
            float span = reach * x + half * 0.32f * x * y * y + 0.071f * irregular;
            float arch = height * y * (0.988f + 0.061f * x + 0.032f * irregular);
            float curl = split * Sin(5f * u + side) * height;
            Path[i] = lift + Local(side * (span + 0.26f * curl), side * (arch + 0.4f * curl));
        }

        Stroke(steps + 1, 0.082f, Ink, 0.40f * alpha, 0.98f);
        Color tint = White;
        for (int i = 0; i <= steps; i++)
        {
            float u = i / (float)steps;
            var tangent = (Vector2)(Path[Min(i + 1, steps)] - Path[Max(i - 1, 0)]);
            float crest = Sin(phase * 0.58f + u * 9.1f);
            float front = (u - 0.87f + 0.044f * wave) * 10.7f;
            float weight = (0.048f + 0.026f * crest + 0.098f * Exp(-front * front)) *
                Ease(u / 0.18f) * Ease((1f - u) / 0.085f);
            var offset = Perp(tangent.normalized) * weight;
            for (int j = 0; j < Brush.Length; j++)
            {
                var band = Brush[j];
                tint.a = alpha * band.Strength * (0.91f + 0.09f * crest);
                GridVertex(Path[i] + (Vector3)(offset * band.Edge), tint, i, j, Brush.Length);
            }
        }

        var tip = (Vector2)Path[56];
        var dir = ((Vector2)(Path[57] - Path[55])).normalized;
        var norm = Perp(dir);
        var startWisp = (Vector2)Path[40];
        var tail = (Vector2)Path[60];
        Glow(tip, dir, norm, 1.47f, 0.52f, White, 0.82f * alpha);
        Arc(startWisp, tip - dir * 1.74f + norm * (0.41f + 0.33f * wave),
            tip - dir * 0.54f + norm * 0.14f, tail, 0.037f, alpha * 0.78f);
        Arc(tip, tip + dir * 0.67f - norm * 0.21f, tail + dir * 0.74f - norm * 0.01f,
            tail + dir * 0.49f + norm * (0.45f + 0.16f * wave), 0.044f, alpha * 0.91f);
        for (int j = 0; j < 10; j++)
        {
            int k = j + side * 13;
            float t = Repeat(age * (0.71f + 0.35f * Seed(k)) + Seed(k + 7), 1f);
            var p = tip - dir * (Seed(k * 3) * 1.61f + 0.6f * t) +
                norm * ((Seed(k + 5) - 0.5f) * 1.31f * t) + Vector2.up * (0.46f * t * t);
            var v = (dir + norm * (0.8f * Sin(t * 5.3f + j))).normalized;
            float length = (0.053f + Seed(k + 9) * 0.22f) * (1f - t * 0.71f);
            Path[0] = p - v * length;
            Path[1] = p + Perp(v) * (0.11f * length);
            Path[2] = p + v * (length * 0.36f);
            Stroke(3, 0.026f + 0.023f * Seed(k + 12), CocoonPearl, Sin(PI * t) * alpha, 1f);
        }
    }

    private void Wrap(int side, float age, float weave, float alpha)
    {
        if (side == 1) alpha *= Ease(half / 0.82f);
        if (alpha < 0.005f) return;
        var p = Local(side * half, 0f);
        var outward = axis * side;
        var up = Vector2.up;
        float wave = Sin(age * 6.84f + side);
        float reach = 1.21f + 0.23f * wave;
        var low = p - up * (0.55f + 0.13f * wave);
        var tip = p + outward * reach + up * (1.0f + 0.51f * wave);
        var hook = p - outward * (0.72f + 0.50f * weave) + up * (0.39f + 0.46f * wave);
        Arc(hook, low - outward * 1.3f - up * 0.42f, low + outward * 1.62f - up * 0.48f, tip, 0.062f, alpha * 0.93f, true);
        Arc(tip - up * 0.98f, low + outward * 2.05f, tip + up * 0.97f, tip - outward * 0.38f + up * 0.69f, 0.031f, alpha * 0.74f);
        Arc(p + outward * 1.59f + up * 0.27f, p + outward * 0.83f - up * 0.71f, low - outward * 1.42f, hook + up * 0.88f, 0.038f, alpha * 0.72f);
    }

    private void Tie(int side, float age, float weave, float alpha)
    {
        float opening = Min(1f, half / 1.44f) * weave;
        if (opening < 0.01f) return;
        float tension = Sin(age * 6.7f + side * 1.83f);
        var along = axis * side;
        var up = Vector2.up;
        var start = Local(side * (half + 0.66f), 0f) - up * (0.22f + 0.31f * tension);
        var knot = Local(0.25f * tension - 0.13f, 0.17f * side) + up * (0.22f + 0.25f * weave);
        var bow = normal * (side * 0.79f + 0.31f * tension);
        float strength = alpha * opening;
        Arc(start, start - along * 0.54f - up * 0.91f, knot + along * 0.84f - bow * 0.79f, knot, 0.058f, strength, true);
        Arc(knot - along * 0.25f, knot - along * 0.72f + bow, start - along * 1.81f - up * 0.42f, start + along * 0.13f, 0.028f, 0.74f * strength);
        if (side < 0)
            Arc(knot + along * 0.57f, knot + up * 0.87f, knot - along * 1.22f + up * 0.32f, knot - along * 0.28f - up * 0.41f, 0.039f, 0.82f * strength);
        Glow(knot, axis, normal, 1.30f, 0.82f, White, strength * 0.95f);
    }

    private void Crack(int side, float radius, float progress)
    {
        var spot = Local(side * (half + radius * 0.85f), 0f);
        float fade = 1f - Ease(progress);
        float split = Unwind(progress * 1.8f);
        var inward = -axis * side;
        Glow(spot, inward, normal, 1.44f, 2.42f, White, fade);
        for (int i = -2; i <= 2; i++)
        {
            var v = inward * Cos(i * 0.73f) + normal * Sin(i * 0.73f);
            var n = Perp(v);
            var ray = v * ((0.27f + split) * (0.82f + 0.89f * Seed(i)));
            Path[0] = spot + ray * (progress * 0.51f);
            Path[1] = spot + ray * 0.36f + n * 0.09f;
            Path[2] = spot + ray * 0.53f - n * 0.085f;
            Path[3] = spot + ray;
            Strand(4, 0.106f * fade, fade, true);
        }
        Scatter(spot, progress, 13, 1.7f, side);
    }

    private void Open(float t, float radius, bool broken)
    {
        float flash = 1f - Ease(t / 0.30f);
        float split = Unwind(t / 0.64f);
        Glow(CentreOffset, axis, normal, half + radius, 1.3f, White, flash * 0.67f);
        for (int side = -1; side <= 1; side += 2)
        {
            var p = Local(half * side, 0f);
            Glow(p, Vector2.right, Vector2.up, 1.42f, 2.94f, White, flash);
            if (!broken && t < 0.64f) Mantle(side, Lerp(1.45f, radius, split), 0f, 1f, 1f - Ease(t / 0.64f), split);
            for (int i = 0; i < 5; i++)
            {
                float u = Clamp01((t - 0.027f * i) / 0.77f);
                if (u <= 0f || u >= 1f) continue;
                float pull = Unwind(u);
                float twist = Sin(i * 2.35f + u * 6.18f);
                var lift = Vector2.up * ((0.94f + 2.12f * Seed(i + 2)) * pull);
                var reach = axis * (side * (0.72f + i * 0.54f) * pull);
                var wave = normal * ((0.6f + 0.38f * pull) * twist);
                var tip = p + reach + lift + wave * 0.27f - Vector2.up * (u * u);
                Arc(Vector2.Lerp(p, tip, u * u), p + wave + lift * pull, tip - wave - reach * 0.34f,
                    tip, 0.036f + 0.042f * Seed(i), 1f - Ease(u));
            }
            Scatter(p, t, 24, radius, side);
        }
    }

    private void Scatter(Vector2 p, float t, int count, float reach, int side)
    {
        for (int i = 0; i < count; i++)
        {
            float seed = Seed(i + side * 17);
            float u = Clamp01(t * (1f + 0.34f * seed));
            if (u >= 1f) continue;
            float angle = i * 2.4f + seed * 0.56f + 0.33f * side;
            var drift = new Vector2(Cos(angle), Sin(angle) * 0.64f + 0.54f);
            float extent = reach * (0.48f + 0.77f * Seed(i + 3));
            var point = p + drift * (Unwind(u) * extent) - Vector2.up * (1.12f * u * u);
            var v = (drift + Vector2.right * (0.39f * Sin(i + u * 11f)) - Vector2.up * u).normalized;
            float length = (0.10f + 0.32f * seed) * (1f - u * 0.71f);
            Path[0] = point - v * length;
            Path[1] = point + Perp(v) * (0.17f * length);
            Path[2] = point + v * (0.49f * length);
            Stroke(3, 0.018f + 0.066f * seed, White, 1f - u * u, 1f);
        }
    }

    private void Transfer(int side, float t, bool lower, Vector2 drift)
    {
        float u = Ease((t - 0.10f) / 0.62f);
        float trail = Ease((t - 0.35f) / 0.51f);
        float fade = Ease(t / 0.13f) * (1f - Ease((t - 0.76f) / 0.24f));
        float lift = (lower ? -0.83f : 1.12f + half * 0.39f) * (normal.y >= 0f ? 1f : -1f);
        for (int i = 0; i <= 32; i++)
        {
            float q = Lerp(trail, u, i / 32f);
            float arc = Sin(PI * q);
            Path[i] = Local(side * (half * (2f * q - 1f) + 0.37f * Sin(q * 2f * PI)), lift * arc) +
                Vector2.up * (0.36f * arc) + drift * q;
        }
        Stroke(33, 0.31f, DeepBlue, fade * 0.52f, 1f);
        Stroke(33, 0.116f, SilkBlue, fade, 1f);
        Stroke(33, 0.036f, White, fade, 1f);
        var head = Path[32];
        float pulse = 0.77f + 0.69f * Sin(PI * Ease((t - 0.63f) / 0.37f));
        Glow(head, Vector2.right, Vector2.up, 1.21f * pulse, 1.58f * pulse, DeepBlue, fade);
        Glow(head, Vector2.right, Vector2.up, 0.77f * pulse, 0.92f * pulse, SilkBlue, fade);
        Glow(head, Vector2.right, Vector2.up, 0.33f * pulse, 0.51f * pulse, White, fade);
    }

    internal void Clear()
    {
        failed = false;
        brokenAt = float.PositiveInfinity;
        DisposeMesh();
    }
}

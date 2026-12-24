// Procedural visuals for Storm Echo (残丝接续) lingering silk curls and Thread Storm windup resonance cue.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/StormEchoView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class StormEchoVisual : SilkMesh
{
    private const int Steps = 40;
    private static readonly Color EchoPearl = new(0.90f, 0.94f, 0.99f);
    private static readonly Color Ink = new(0.042f, 0.052f, 0.077f);
    private static readonly float[] Bands = { -2.4f, -0.92f, -0.47f, -0.29f, 0.29f, 0.47f, 0.92f, 2.4f };
    private static readonly float[] Lights = { 0f, 0.10f, 0.50f, 1f, 1f, 0.50f, 0.10f, 0f };
    private bool failed;

    internal StormEchoVisual() : base("SilkConnect StormEcho", 9) { }

    private static float Ease(float t) => SmoothStep(0f, 1f, t);
    private static Vector3 Dir(float angle) => new(Cos(angle), Sin(angle));
    private static Vector3 Perp(Vector3 v) => new(-v.y, v.x);

    internal void DrawAntic(Vector3 from, Vector3 to, float fraction)
    {
        if (failed || fraction <= 0f || fraction >= 1f)
        {
            Hide();
            return;
        }
        try
        {
            var span = to - from;
            span.z = 0f;
            var dir = span.sqrMagnitude > 0.0001f ? span.normalized : Vector3.right;
            from.z -= 0.19f;
            if (!Begin(from)) return;

            float end = Ease(fraction / 0.77f);
            float start = Ease((fraction - 0.23f) / 0.77f);
            float opacity = Pow(Sin(PI * fraction), 0.6f);
            for (int strand = 0; strand < 2; strand++)
            {
                for (int i = 0; i <= Steps; i++)
                {
                    float t = Lerp(start, end, i / (float)Steps);
                    float bow = Sin(t * PI);
                    float bend = Sin(t * 7.2f - fraction * 2.9f) * (0.21f + 0.03f * span.magnitude);
                    Path[i] = span * t + Vector3.up * (bow * (0.53f + (strand == 0 ? bend : -bend)));
                }
                float width = strand == 0 ? 0.041f : 0.029f;
                Stroke(Steps + 1, width * 3f, Ink, opacity * 0.31f, 1f);
                Stroke(Steps + 1, width * 1.9f, EchoPearl, opacity * 0.25f, 1f);
                Stroke(Steps + 1, width, White, opacity * 0.91f, 1f);
            }
            float tip = 0.15f + 0.20f * Ease((fraction - 0.50f) / 0.28f);
            Glint(Path[Steps], dir * 1.35f, Perp(dir), tip, EchoPearl, opacity);
            Finish();
        }
        catch
        {
            failed = true;
            DisposeMesh();
        }
    }

    internal void DrawEcho(Vector3 centre, float age, float remaining, bool primed, float consumedAge = -1f)
    {
        if (failed) return;
        bool caught = consumedAge >= 0f;
        if (age < 0f || consumedAge >= 0.16f || (!caught && !primed && remaining <= 0f))
        {
            Hide();
            return;
        }
        try
        {
            centre.z -= 0.22f;
            if (!Begin(centre)) return;
            float pull = Clamp01(consumedAge / 0.16f);
            float drift = caught || primed ? 0f : 1f - Ease(remaining / 0.21f);
            float light = caught || primed ? 0.98f : 0.77f + 0.19f * Exp(-6f * age);
            float spin = 3.32f * age + 1.15f * (1f - Exp(-5.6f * age));
            float alpha = light * (1f - drift) * (1f - Ease((pull - 0.40f) / 0.60f));
            for (int i = 0; i < 3; i++) Curl(i, spin, age, drift, pull, alpha);
            Wisps(spin, age, drift, pull, alpha);
            Finish();
        }
        catch
        {
            failed = true;
            DisposeMesh();
        }
    }

    private void Curl(int strand, float spin, float age, float drift, float pull, float alpha)
    {
        var (phase, span, radius, width) = strand switch
        {
            0 => (0.43f, 2.02f, 0.98f, 0.086f),
            1 => (3.04f, 1.64f, 0.95f, 0.076f),
            _ => (4.95f, 1.22f, 0.81f, 0.056f)
        };
        float sway = 5.8f * age + phase;
        float turn = spin + phase + 0.14f * Sin(sway);
        float sweep = span * (1f + 0.10f * Cos(sway) - 0.32f * drift);
        for (int i = 0; i <= Steps; i++)
        {
            float u = i / (float)Steps;
            float tip = Ease((u - 0.76f) / 0.24f);
            float take = Ease((pull - 0.33f * (1f - u) - 0.045f * strand) / 0.57f);
            float angle = turn + sweep * (u - 0.5f) - 0.39f * tip + 1.45f * take;
            float edge = radius - 0.22f * (1f - u) * (1f - u) - 0.19f * tip + 0.042f * Sin(6f * u - sway);
            Path[i] = Dir(angle) * (SilkComboEngine.StormRadius * (edge + 0.13f * drift) * (1f - take));
        }

        float strength = strand == 2 ? alpha * 0.77f : alpha;
        Stroke(Steps + 1, width * 1.46f, Ink, strength * 0.32f, 1f);
        for (int i = 0; i <= Steps; i++)
        {
            float u = i / (float)Steps;
            float taper = Pow(Max(0f, Sin(PI * u)), 0.63f);
            var tangent = Path[Min(i + 1, Steps)] - Path[Max(i - 1, 0)];
            var normal = Perp(tangent.normalized) * (width * taper * (0.52f + 0.94f * u));
            var tint = Color.Lerp(EchoPearl, White, Ease(u * 1.55f));
            float opacity = strength * (0.54f + 0.46f * Ease(u * 1.7f));
            for (int j = 0; j < Bands.Length; j++)
            {
                tint.a = Lights[j] * opacity;
                GridVertex(Path[i] + normal * Bands[j], tint, i, j, Bands.Length);
            }
        }
        if (strand == 2) return;
        for (int i = 0; i <= Steps; i++)
        {
            float u = i / (float)Steps;
            Path[i] *= 0.936f + 0.10f * Sin(u * 5.2f + sway * 0.61f);
        }
        Stroke(Steps + 1, 0.032f, EchoPearl, strength * 0.64f, 1f);
    }

    private void Wisps(float spin, float age, float drift, float pull, float alpha)
    {
        for (int i = 0; i < 12; i++)
        {
            float seed = Repeat(0.618f * i + 0.23f, 1f);
            float wave = age * (6f + 3f * seed) + i * 1.73f;
            var radial = Dir(i * 2.4f + spin * (0.80f + 0.44f * seed) + 1.56f * pull);
            float radius = 1.64f + 0.84f * seed + 0.17f * Sin(wave) + 0.45f * drift;
            float take = Ease((pull - seed * 0.24f) / 0.75f);
            var point = radial * (radius * (1f - take));
            var along = (Perp(radial) - radial * (1.8f * take + 0.22f * Cos(wave))).normalized;
            var side = Perp(along) * (0.015f + 0.015f * seed);
            var tail = along * (0.10f + 0.13f * seed + 0.36f * Sin(PI * take));
            Color tint = White;
            tint.a = alpha * (0.57f + 0.37f * Sin(wave));
            Color end = EchoPearl;
            end.a = 0f;
            Triangle(point - tail, point + side, point - side, end, tint, tint);
            Triangle(point + tail * 0.38f, point + side, point - side, end, tint, tint);
        }
    }

    internal void Clear()
    {
        DisposeMesh();
        failed = false;
    }
}

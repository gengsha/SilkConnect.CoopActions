// Procedural dynamic silk link renderer for Cross Silk (交叉丝线).
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CrossSilkView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class CrossSilkVisual : SilkMesh
{
    private SilkLinkTiming timing;
    private Vector3 axis, normal;
    private Vector3 left, right, origin;
    private float time, strain, span, bow;
    private Color hue;
    private SilkLinkPhase phase;
    private float sparkAt = float.NegativeInfinity;
    private Vector3 spark;
    private bool failed;

    internal CrossSilkVisual() : base("SilkConnect CrossSilk", 8) { }

    internal void Draw(Vector3 a, Vector3 b, ushort peer, bool joined, uint linkToken = 0)
    {
        if (failed) return;
        try
        {
            Render(a, b, peer, joined, linkToken);
        }
        catch
        {
            failed = true;
            DisposeMesh();
        }
    }

    private void Render(Vector3 a, Vector3 b, ushort peer, bool joined, uint linkToken)
    {
        phase = timing.Sample(peer, linkToken, joined, Time.time);
        time = phase.Elapsed + 1f;
        origin = a;
        origin.z -= 0.16f;
        if (!Begin(origin)) return;

        var delta = new Vector3(b.x - a.x, b.y - a.y);
        float length = delta.magnitude;
        if (!float.IsFinite(length) || length <= 0.001f)
        {
            Finish();
            return;
        }

        axis = delta / length;
        normal = new Vector3(-axis.y, axis.x);
        float inset = Min(0.329f, 0.22f * length);
        left = axis * inset;
        right = delta - left;
        span = length - 2f * inset;
        strain = Clamp01((length - 3.8f) / 3f + Abs(axis.y) * 0.5f);
        hue = Color.Lerp(Silver, Gold, phase.Warmth);
        bow = 0.105f * phase.Recoil - 0.048f * (1f - strain);

        if (phase.Join < 1f)
        {
            Cast(left, 1f, phase.Growth);
            Cast(right, -1f, phase.Catch);
        }
        if (joined)
        {
            DrawThread();
            DrawLight();
            if (phase.Chime) PlayChime(origin + Spine(0.5f));
        }
        Cuff(left, 1f, phase.Growth);
        Cuff(right, -1f, phase.Catch);

        if (Time.time - sparkAt < 0.18f)
        {
            var p = spark - origin;
            p.z = 0f;
            Burst(p, (Time.time - sparkAt) / 0.18f);
        }
        Finish();
    }

    private static void PlayChime(Vector3 point)
    {
        try
        {
            var sound = GlobalSettings.Effects.NailClashParrySound;
            if (sound.Clip == null) return;
            sound.PitchMin = sound.PitchMax = 1.45f;
            sound.Volume *= 0.20f;
            sound.SpawnAndPlayOneShot(point);
        }
        catch { }
    }

    private void Cast(Vector3 start, float side, float progress)
    {
        if (progress <= 0f) return;
        float join = phase.Join;
        float reach = side > 0f ? 0.32f * progress + 0.18f * join : 0.5f * join;
        float arch = (0.26f * phase.Growth + 0.35f * Sin(PI * join)) * (1f - join);
        var forward = axis * (side * span * reach);
        for (int i = 0; i <= 41; i++)
        {
            float t = i / 41f;
            float lift = side * arch * Sin(PI * t * 0.94f) - 0.04f * t +
                0.085f * Sin(8f * t - time * 8f) * t * (1f - join);
            Path[i] = start + forward * t + normal * lift;
        }
        Stroke(42, 0.14f, hue, 0.2f * progress);
        Stroke(42, 0.053f, White, 0.99f * progress, 0.64f);
        for (int i = 0; i <= 41; i++)
        {
            float t = i / 41f;
            Path[i] += normal * (0.09f * Sin(PI * t) * Sin(7f * t + 3f * time));
        }
        Stroke(42, 0.025f, White, 0.83f * progress, 1f);
        Glint(Path[41], axis, normal, 0.125f, hue, progress);
    }

    private void Cuff(Vector3 p, float side, float growth)
    {
        if (growth <= 0f) return;
        var aAxis = axis * side;
        var up = normal * side;
        Glow(p, aAxis, up, 0.49f, 0.45f, hue, 0.54f * growth);
        for (int k = 0; k < 3; k++)
        {
            float tilt = (k - 1) * 0.42f + 0.05f * Sin(time * 3f + k);
            var a = aAxis * Cos(tilt) + up * Sin(tilt);
            var b = up * Cos(tilt) - aAxis * Sin(tilt);
            float radius = 0.20f + 0.043f * k;
            for (int i = 0; i <= 26; i++)
            {
                float arc = (i / 26f - 0.48f) * 4.6f;
                Path[i] = p + a * (radius * (Cos(arc) - 0.95f)) + b * (0.136f * Sin(arc));
            }
            Stroke(27, k == 1 ? 0.052f : 0.026f, White, growth * (0.9f - 0.07f * k), 1f);
        }
        for (int k = 0; k < 3; k++)
        {
            if (k == 2 && phase.Warmth <= 0f) break;
            float amp = (k == 0 ? 1f : -1f) * (0.14f + 0.04f * Sin(4f * time + side) + 0.07f * k);
            float reach = Min(span * 0.5f, k == 2 ? 0.52f : 0.86f + 0.16f * Cos(time * 2f + 0.9f * k));
            for (int i = 0; i <= 29; i++)
            {
                float t = i / 29f;
                Path[i] = p + aAxis * (reach * t) + up * (amp * Sin(t * PI) * Pow(1f - t, 0.6f));
            }
            Stroke(30, k == 2 ? 0.018f : 0.033f, k == 2 ? Gold : White,
                growth * (k == 2 ? 0.72f * phase.Warmth : 0.91f), 1f);
        }
        Glint(p, aAxis, up, 0.127f + 0.035f * Sin(time * 3.5f), hue, growth);
    }

    private Vector3 Spine(float t) =>
        Vector3.Lerp(left, right, t) + normal * (Sin(PI * t) * (bow + 0.013f * Sin(7f * t - time * 6f)));

    private void DrawThread()
    {
        float beam = phase.Beam;
        float flash = phase.Flash;
        float wave = (0.143f - 0.076f * strain + 0.04f * Sin(time * 4.2f)) * (1f + 0.36f * phase.Knot);
        for (int i = 0; i <= 80; i++) Path[i] = Spine(i / 80f);
        Stroke(81, 0.15f, new Color(0.08f, 0.04f, 0.10f), 0.34f * beam, 0.5f);
        Stroke(81, 0.46f, hue, (0.061f + 0.11f * flash) * beam, 0.36f);
        Stroke(81, 0.245f, hue, (0.1f + 0.21f * flash) * beam, 0.2f);
        Stroke(81, 0.117f, hue, (0.43f + 0.22f * strain) * beam, 0.11f);
        Stroke(81, 0.054f + 0.017f * strain + 0.04f * flash, White, beam, 0.11f);

        float weave = phase.Knot;
        float ph = 0.2f * Sin(time * 2.1f) * PI - time * 3.3f;
        int strands = weave > 0f ? 4 : 2;
        for (int strand = 0; strand < strands; strand++)
        {
            float shift = strand * PI + (strand >= 2 ? PI * 0.5f : 0f);
            float loose = 0.36f * (1f - phase.Tension) * Cos(shift);
            for (int i = 0; i <= 72; i++)
            {
                float t = i / 72f;
                float sway = wave * Sin(2.45f * t * PI + shift + ph) +
                    0.046f * Sin(PI * t * 5f + shift + time * 3f) +
                    loose * Sin(6f * t);
                Path[i] = Spine(t) + normal * (Sin(PI * t) * sway);
            }
            Stroke(73, strand < 2 ? 0.029f : 0.017f, strand == 0 ? White : hue,
                (strand < 2 ? 0.94f : 0.70f * phase.Knot) * beam, 0.8f);
        }
    }

    private void DrawLight()
    {
        float roll = phase.Return;
        float age = phase.Age;
        for (int i = 0; i < 2; i++)
        {
            if (roll < 1f)
            {
                var p = Spine(0.5f + (i == 0 ? -1f : 1f) * 0.49f * roll);
                float strength = (1f - roll) * SmoothStep(0f, 1f, (age - 6f) / 5f);
                Glow(p, axis, normal, 0.96f, 0.30f, Gold, 0.98f * strength);
                Glint(p, axis, normal, 0.21f, Gold, strength);
            }
            float t = Repeat(0.38f * (age / 60f) + 0.5f * i, 1f);
            float fade = Sin(PI * t) * phase.Tension;
            var spot = Spine(t);
            Glow(spot, axis, normal, 0.61f, 0.126f, hue, 0.82f * fade);
            Glint(spot, axis, normal, 0.084f + 0.035f * phase.Knot, hue, fade);
        }

        var mid = Spine(0.5f);
        Glow(mid, axis, normal, 0.96f, 0.94f, hue, 0.85f * phase.Flash);
        Glint(mid, axis, normal, 0.46f, hue, phase.Flash);
        if (phase.Knot > 0.001f) DrawKnot(mid);

        for (int i = 0; i < 17; i++)
        {
            float t = Repeat(i * 0.618f + time * 0.057f, 1f);
            float alpha = Clamp01(0.38f + 0.62f * Sin(i * 2.456f + time * 4.4f)) * Sin(t * PI) * phase.Beam;
            var p = Spine(t) + normal * ((0.125f + 0.235f * Sin(i * 3.46f + time * 1.72f)) * (i % 2 == 0 ? 1f : -1f));
            Glint(p, axis, normal, 0.022f + 0.0095f * (i % 5), hue, alpha);
        }
        if (age >= 8f && age <= 32f) Burst(mid, (age - 8f) / 24f);
    }

    private void DrawKnot(Vector3 mid)
    {
        float weave = phase.Knot;
        float extent = Min(span * 0.43f, 0.76f + 0.35f * weave);
        float fullness = (0.205f + 0.028f * Sin(0.4f * phase.Age)) * weave;
        Glow(mid, axis, normal, 1.35f, 0.63f, Gold, 0.72f * weave);
        for (int side = -1; side <= 1; side += 2)
        {
            for (int i = 0; i <= 50; i++)
            {
                float t = i / 50f;
                float arch = Sin(t * PI);
                Path[i] = mid + axis * (extent * (2f * t - 1f)) + normal * (side * fullness * arch * arch);
            }
            Stroke(51, 0.052f, Gold, weave, 1f);
            for (int i = 0; i <= 50; i++)
            {
                var v = Path[i] - mid;
                Path[i] = mid + v * 0.73f + axis * (0.14f * Vector3.Dot(v, axis));
            }
            Stroke(51, 0.021f, White, weave * 0.91f, 1f);
        }
        Glint(mid, axis, normal, 0.27f * weave, Gold, weave);
    }

    private void Burst(Vector3 centre, float t)
    {
        for (int i = 0; i < 15; i++)
        {
            var v = axis * Cos(i * 2.4f) + normal * Sin(i * 2.4f);
            Path[0] = centre + v * ((0.08f + 0.95f * t * (2f - t)) * (0.58f + (i % 4) * 0.18f));
            Path[1] = Path[0] + v * (0.16f * (1f - t));
            Stroke(2, 0.025f, White, 1f - t);
        }
    }

    internal void CrossFlash(Vector3 position)
    {
        sparkAt = Time.time;
        spark = position;
    }

    internal void Clear()
    {
        failed = false;
        timing.Reset();
        sparkAt = float.NegativeInfinity;
        DisposeMesh();
    }
}

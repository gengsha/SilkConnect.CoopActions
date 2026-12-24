// Procedural visuals for Wing-Bind Slam (缠翅坠地) snare wrap & ground shockwave impact.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/SilkSnareView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class SilkSnareVisual : SilkMesh
{
    private const int LoopPoints = 47;
    private int soundStage;

    internal SilkSnareVisual() : base("SilkConnect SilkSnare", 6) { }

    internal void Draw(Vector3 centre, Vector3 left, Vector3 right, float age, SilkFallTimeline fall, float radius)
    {
        float scale = Mathf.Clamp(radius / 0.57f, 0.72f, 1.8f);
        centre.z -= 0.14f;
        if (!Begin(centre)) return;

        float frame = age * 60f;
        float grounded = (age - fall.Touchdown) * 60f;
        float unwind = grounded - fall.Hold * 60f;
        float burst = Mathf.Clamp01(unwind / 13f);

        if (frame >= 0f && frame < 15f)
        {
            var span = new Vector3(right.x - left.x, right.y - left.y);
            var axis = span.sqrMagnitude > 0.0001f ? span.normalized : Vector3.right;
            var normal = new Vector3(-axis.y, axis.x);
            var inset = axis * Mathf.Min(0.329f, Vector2.Distance(left, right) * 0.22f);
            Retract(left - centre + inset, axis, normal, frame);
            Retract(right - centre - inset, -axis, -normal, frame);
        }

        if (burst < 1f)
            Wrap(frame + 14f, grounded, scale, Mathf.SmoothStep(0f, 1f, (frame + 12f) / 20f), burst);
        if (unwind >= 0f)
            Scatter(unwind, scale);

        if (grounded < 0f && fall.PlungedAt is { } at && age >= at)
        {
            float streak = Mathf.Min(fall.Drop(age), 2.6f);
            for (int i = -1; i <= 1; i++)
            {
                Path[0] = Vector3.right * (0.32f * i * scale);
                Path[1] = Path[0] + Vector3.up * (streak * 0.4f);
                Path[2] = Path[0] + Vector3.up * (streak * (i == 0 ? 1f : 0.72f));
                Stroke(3, 0.095f, i == 0 ? Gold : White, 0.93f, 1f);
            }
        }
        else if (fall.CanStrike(age, false))
        {
            float pulse = Mathf.Sin(Mathf.PI * age / SilkSnareRules.Windup);
            Glint(Vector3.up * (scale * 0.55f), Vector3.right, Vector3.up, scale * (0.14f + 0.19f * pulse), Gold, 1f);
        }

        Finish();
        PlaySound(centre, age, unwind);
    }

    private void Wrap(float frame, float grounded, float scale, float pull, float burst)
    {
        float twist = grounded > 30f ? 0.064f * Mathf.Sin(frame * 0.52f) : 0f;
        for (int i = 0; i < 7; i++)
        {
            float progress = Mathf.Clamp01((frame - 2f - i * 0.88f) / 8f);
            if (progress <= 0f) continue;
            float tilt = i == 6 ? 1.25f : (i < 3 ? 0.51f : -0.46f) + (i % 3 - 1) * 0.084f + twist;
            float cos = Mathf.Cos(tilt);
            float sin = Mathf.Sin(tilt);
            var offset = new Vector2(0.12f + burst * (i % 2 == 0 ? 1f : -1f), 0.055f + burst * Mathf.Sin(i * 3.7f));
            for (int j = 0; j < LoopPoints; j++)
            {
                float a = Mathf.PI * (2f * j * progress / (LoopPoints - 1) + (i % 2));
                float depth = Mathf.Sin(a);
                float x = (0.775f + 0.47f * (1f - pull) + burst * 0.55f) * Mathf.Cos(a);
                float y = 0.164f * depth + (i % 3 - 1) * 0.172f;
                Path[j] = new Vector3(
                    scale * (offset.x + x * cos - y * sin),
                    scale * (offset.y + x * sin + y * cos),
                    depth > 0.12f ? 0.22f : 0f);
            }
            float alpha = (i < 5 ? 0.97f : 0.50f) * (1f - burst) * progress;
            Stroke(LoopPoints, (i is 1 or 3 ? 0.057f : 0.028f) * scale, new Color(1f, 0.966f, 0.864f, alpha));
        }
    }

    private void Retract(Vector3 start, Vector3 axis, Vector3 normal, float frame)
    {
        float t = Mathf.Clamp01(frame / 15f);
        float remaining = 1f - Mathf.SmoothStep(0f, 1f, t);
        float arch = Mathf.Sin(Mathf.PI * t);
        start.z = -0.02f;
        var tip = start * remaining;
        for (int strand = -1; strand <= 1; strand++)
        {
            float bow = strand * (0.15f + 0.29f * arch);
            for (int i = 0; i <= 33; i++)
            {
                float u = i / 33f;
                Path[i] = tip * (1f - u) + normal *
                    (Mathf.Sin(u * Mathf.PI) * (bow + 0.11f * Mathf.Sin(u * 7f + t * 5f)) * remaining);
            }
            Stroke(34, strand == 0 ? 0.076f : 0.024f, White, 1f - t * t, 1f);
        }
        Glint(tip, axis, normal, 0.13f + 0.14f * arch, Color.Lerp(Silver, White, t), 1f - t * t);
    }

    private void Scatter(float frame, float scale)
    {
        if (frame >= 22f) return;
        for (int i = 0; i < 25; i++)
        {
            float t = frame / (15f + (i % 8));
            if (t >= 1f) continue;
            float a = i * 2.39996f;
            var d = new Vector3(Mathf.Cos(a), Mathf.Sin(a));
            Path[0] = scale * (d * (0.4f + t * (1.1f + 0.29f * (i % 4))) - Vector3.up * (0.48f * t * t));
            Path[1] = Path[0] + d * (0.16f * scale * (1f - t));
            Stroke(2, 0.035f * (1f + 0.4f * (i % 3)), new Color(1f, 0.925f, 0.74f, 1f - t));
        }
    }

    private void PlaySound(Vector3 centre, float age, float unwind)
    {
        int stage = unwind >= 0f ? 2 : 1;
        if (stage <= soundStage) return;
        soundStage = stage;
        if ((stage == 1 ? age : unwind / 60f) > 0.18f) return;
        try
        {
            var clip = FindBindClip(stage == 1);
            if (clip == null) return;
            float pitch = stage == 1 ? 1.2f : 1.12f;
            new AudioEvent { Clip = clip, PitchMin = pitch, PitchMax = pitch, Volume = 0.55f }
                .SpawnAndPlayOneShot(centre);
        }
        catch { }
    }

    private static AudioClip? FindBindClip(bool catching)
    {
        var hero = HeroController.UnsafeInstance;
        if (hero == null) return null;
        var bind = hero.gameObject.LocateMyFSM("Bind");
        if (bind == null) return null;
        string stateName = catching ? "Check Grounded" : "Remove Silk?";
        var states = bind.FsmStates;
        if (states == null) return null;
        for (int s = 0; s < states.Length; s++)
        {
            if (states[s].Name != stateName) continue;
            var actions = states[s].Actions;
            if (actions == null) return null;
            for (int a = 0; a < actions.Length; a++)
            {
                if (catching && actions[a] is AudioPlayerOneShotSingle shot)
                    return shot.audioClip.Value as AudioClip;
                if (!catching && actions[a] is PlayAudioEvent snap)
                    return snap.audioClip.Value as AudioClip;
            }
            break;
        }
        return null;
    }

    internal void Clear()
    {
        soundStage = 0;
        DisposeMesh();
    }
}

internal sealed class SilkImpactVisual : SilkMesh
{
    private readonly Vector2 foot;
    private readonly Vector2 span;
    private readonly bool plunge;
    private readonly float started;
    private bool sounded;

    internal SilkImpactVisual(Vector2 foot, Vector2 span, bool plunge) : base("SilkConnect SilkImpact", 7)
    {
        this.foot = foot;
        this.span = span;
        this.plunge = plunge;
        started = Time.time;
    }

    internal bool Draw()
    {
        float t = (Time.time - started) / 0.34f;
        var centre = new Vector3(foot.x, foot.y, -0.16f);
        if (t >= 1f || !Begin(centre)) return false;

        float fade = 1f - t;
        float progress = 1f - fade * fade * fade;
        float strength = plunge ? 1.4f : span == Vector2.zero ? 0.65f : 1f;
        Glow(Vector3.zero, Vector3.right, Vector3.up, strength * 1.6f, strength * 0.48f, Gold, fade * fade);

        for (int side = -1; side <= 1; side += 2)
        {
            float reach = side < 0 ? span.x : span.y;
            float dust = Mathf.Min(1.4f, reach > 0f ? reach : 0.8f);
            for (int i = 0; i < 6; i++)
            {
                var p = new Vector3(side * dust * progress * (0.25f + 0.15f * i), (0.13f + 0.18f * (i % 3)) * t);
                Glow(p, Vector3.right, Vector3.up, 0.46f, 0.18f + 0.24f * t, new Color(0.87f, 0.77f, 0.64f), fade * 0.5f);
            }
            if (reach <= 0f) continue;

            float front = reach * progress;
            for (int band = 0; band < 2; band++)
            {
                for (int i = 0; i <= 20; i++)
                {
                    float u = i / 20f;
                    float arc = Mathf.Sin(Mathf.PI * u) * u * u * u * strength;
                    Path[i] = new Vector3(side * front * u, 0.04f + arc * (band == 0 ? 1.8f : 0.85f));
                }
                Stroke(21, (band == 0 ? 0.105f : 0.055f) * strength, band == 0 ? White : Gold, fade, 1f);
            }
            Glint(Vector3.right * (side * front), Vector3.right, Vector3.up, 0.22f * strength, Gold, fade);
        }

        Finish();
        if (!sounded)
        {
            sounded = true;
            try
            {
                var clip = GlobalSettings.Audio.ObjectSpikeLandAudioTable?.SelectClip(false);
                if (clip != null)
                {
                    float pitch = plunge ? 0.66f : 0.83f;
                    new AudioEvent { Clip = clip, PitchMin = pitch, PitchMax = pitch, Volume = 0.55f }
                        .SpawnAndPlayOneShot(centre);
                }
            }
            catch { }
        }
        return true;
    }

    internal void Clear() => DisposeMesh();
}

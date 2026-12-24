// Procedural visuals for Co-op Guard (协同格挡) shield & Dual Perfect Parry (双人完美格挡) golden burst.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/GuardView.cs & PerfectParryView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class GuardVisual : SilkMesh
{
    internal GuardLeaseState Lease { get; private set; }
    private float started;
    private bool breaking;
    private Vector3 centre, direction;
    private bool failed;

    internal GuardVisual() : base("SilkConnect Guard", 9) { }

    internal void Start(GuardLeaseState lease, float now)
    {
        Lease = lease;
        started = now;
        breaking = false;
        failed = false;
    }

    internal void Break(Vector3 hitCentre, Vector3 hitDirection, float now)
    {
        Lease = default;
        started = now;
        centre = hitCentre;
        direction = hitDirection;
        breaking = true;
    }

    internal bool DrawImpact(float now)
    {
        if (!breaking || failed || now >= started + 0.2f) return false;
        Draw(centre, centre, now);
        return true;
    }

    internal void Draw(Vector3 from, Vector3 to, float now)
    {
        if (failed) return;
        try
        {
            to.z -= 0.19f;
            if (!Begin(to)) return;
            float elapsed = now - started;
            if (breaking)
            {
                Scatter(elapsed / 0.2f);
                Finish();
                return;
            }

            float fade = SmoothStep(0f, 1f, (Lease.Until - now) / 0.15f);
            float light = Clamp01(elapsed / (Lease.Offer.Linked ? 0.19f : 0.13f));
            var origin = new Vector3(from.x - to.x, from.y - to.y);
            if (light < 1f && origin.sqrMagnitude > 0.25f) Transfer(origin, light, fade);
            Shield(elapsed, fade);
            Finish();
        }
        catch
        {
            failed = true;
            DisposeMesh();
        }
    }

    private void Scatter(float t)
    {
        var up = new Vector3(-direction.y, direction.x);
        float pull = SmoothStep(0f, 1f, t * 4f);
        float split = Clamp01((t - 0.2f) / 0.8f);
        var knot = direction * 0.68f;
        for (int i = 0; i < 12; i++)
        {
            float angle = i * PI / 6f;
            var radial = Cos(angle) * direction + Sin(angle) * up;
            var tip = Vector3.Lerp(radial * 0.92f, knot, pull);
            var flight = radial * (0.55f + 0.19f * (i % 4)) + direction * 0.42f;
            for (int j = 0; j <= 10; j++)
            {
                float u = j / 10f;
                float tail = (u - 1f) * 0.42f * (1f - split);
                Path[j] = tip + flight * (split + tail) + up * (Sin(PI * u + angle) * 0.12f * (1f - pull));
            }
            Stroke(11, i % 2 == 0 ? 0.048f : 0.029f, i % 2 == 0 ? White : Gold, 1f - split, 1f);
        }
        Glint(knot, direction, up, 0.43f, Gold, 1f - split);
    }

    private void Transfer(Vector3 from, float progress, float fade)
    {
        var axis = -from.normalized;
        var up = new Vector3(-axis.y, axis.x);
        bool gold = Lease.Offer.Linked;
        float tip = SmoothStep(0f, 1f, progress);
        float strength = fade * (1f - SmoothStep(0f, 1f, (progress - 0.7f) / 0.3f));
        for (int i = 0; i <= 40; i++)
        {
            float t = i / 40f * (gold ? 1f : tip);
            float bend = gold ? -0.035f : 0.23f * Sin(4f * t - progress);
            Path[i] = from * (1f - t) + up * (Sin(PI * t) * bend);
        }
        Stroke(41, gold ? 0.34f : 0.18f, Gold, 0.32f * strength, 0.6f);
        Stroke(41, gold ? 0.11f : 0.065f, Gold, strength, 0.7f);
        Stroke(41, 0.031f, White, strength, 0.7f);
        var spot = from * (1f - tip) + up * (Sin(PI * tip) * (gold ? -0.035f : 0.23f * Sin(4f * tip - progress)));
        Glow(spot, axis, up, 1.22f, 0.38f, Gold, strength);
        Glint(spot, axis, up, 0.3f, Gold, strength);
    }

    private void Shield(float elapsed, float fade)
    {
        float rise = SmoothStep(0f, 1f, elapsed / 0.14f);
        float radius = 0.83f + 0.11f * (1f - rise) + 0.03f * Sin(elapsed * 15f);
        float brightness = (0.55f + 0.45f * rise) * fade;
        for (int side = -1; side <= 1; side += 2)
        {
            for (int strand = -1; strand <= 1; strand += 2)
            {
                for (int i = 0; i <= 40; i++)
                {
                    float t = i / 40f;
                    float arc = (t - 0.5f) * (2.12f + 0.74f * rise);
                    float weave = 0.075f * strand * Sin(3f * PI * t - elapsed * 5f);
                    Path[i] = new Vector3(side * (radius + weave) * Cos(arc), 1.15f * Sin(arc) + 0.12f);
                }
                Stroke(41, 0.15f, Gold, 0.17f * brightness, 1f);
                Stroke(41, strand > 0 ? 0.045f : 0.026f, strand > 0 ? White : Gold, brightness, 1f);
                if (strand > 0) Glint(Path[20], Vector3.right, Vector3.up, 0.15f, Gold, brightness);
            }
        }
    }

    internal void Clear()
    {
        if (Lease.Equals(default) && !breaking) return;
        Lease = default;
        breaking = false;
        DisposeMesh();
    }
}

internal sealed class PerfectParryVisual : SilkMesh
{
    private readonly Vector3 first;
    private readonly Vector3 second;
    private readonly float started;
    private int notes;

    internal PerfectParryVisual(Vector3 first, Vector3 second, float started)
        : base("SilkConnect PerfectParry", 10)
    {
        this.first = first;
        this.second = second;
        this.started = started;
    }

    internal bool Draw(float now)
    {
        float age = now - started;
        if (age >= 0.54f) return false;
        var centre = (first + second) * 0.5f;
        centre.z -= 0.22f;
        try
        {
            int noteCount = age >= 0.205f ? 2 : age >= 0.125f ? 1 : 0;
            if (noteCount > notes)
            {
                notes = noteCount;
                if (age < 0.32f) Chime(centre, notes == 2);
            }
            if (!Begin(centre)) return false;

            var span = new Vector3(second.x - first.x, second.y - first.y);
            var axis = span.sqrMagnitude < 0.01f ? Vector3.right : span.normalized;
            var normal = new Vector3(-axis.y, axis.x);
            float radius = Max(0.56f, span.magnitude * 0.5f);
            float pull = SmoothStep(0f, 1f, age / 0.14f);
            float bloom = Clamp01((age - 0.12f) / 0.42f);
            float fade = 1f - SmoothStep(0f, 1f, bloom);

            for (int side = -1; side <= 1; side += 2)
            {
                var start = axis * (side * radius * (1f - SmoothStep(0f, 1f, bloom * 1.8f)));
                for (int i = 0; i <= 32; i++)
                {
                    float u = i / 32f;
                    float bow = Sin(PI * u) * (0.19f * (1f - pull) + 0.035f * Sin(12f * u + age * 46f));
                    Path[i] = start * u + normal * (side * bow);
                }
                Stroke(33, 0.23f, Gold, 0.31f * fade);
                Stroke(33, 0.075f, Gold, fade);
                Stroke(33, 0.035f, White, fade);

                var spot = axis * (side * radius * (1f - pull));
                Glow(spot, axis, normal, 1.4f, 0.47f, Gold, fade);
                Glint(spot, axis, normal, 0.33f, Gold, fade);

                if (age >= 0.12f)
                {
                    float size = 0.6f + 0.72f * SmoothStep(0f, 1f, bloom * 3f);
                    for (int i = 0; i <= 56; i++)
                    {
                        float t = i * PI / 28f;
                        Path[i] = size * (axis * Sin(t) + normal * (0.31f * Sin(2f * t) + side * 0.18f * Sin(t)));
                    }
                    Stroke(57, 0.085f, Gold, fade);
                    Stroke(57, 0.033f, White, fade);
                }
            }

            if (age >= 0.12f)
            {
                Glow(Vector3.zero, axis, normal, 1.48f, 1.15f, Gold, fade);
                Glint(Vector3.zero, axis, normal, 0.76f, White, fade);
                for (int i = 0; i < 16; i++)
                {
                    var ray = axis * Cos(i * 2.4f) + normal * Sin(i * 2.4f);
                    Path[0] = ray * ((0.7f + 0.25f * (i % 4)) * (1f - fade) + 0.15f);
                    Path[1] = Path[0] + ray * (0.32f * fade);
                    Stroke(2, 0.034f, i % 2 == 0 ? Gold : White, fade);
                }
            }

            Finish();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void Chime(Vector3 centre, bool echo)
    {
        try
        {
            var sound = GlobalSettings.Effects.NailClashParrySound;
            if (sound.Clip == null) return;
            sound.PitchMin = sound.PitchMax = echo ? 1.32f : 0.88f;
            sound.Volume *= echo ? 0.58f : 0.78f;
            sound.SpawnAndPlayOneShot(centre);
        }
        catch { }
    }

    internal void Clear() => DisposeMesh();
}

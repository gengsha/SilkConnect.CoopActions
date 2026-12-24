// Needolin duet resonance procedural silk thread + sparkle motes.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/NeedolinDuet.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class DuetSilkVisual : SilkMesh
{
    private float startedAt;

    internal DuetSilkVisual() : base("SilkConnectCoop_NeedolinDuet", 7) { }

    internal void DrawLinks(IReadOnlyList<(Vector3 A, Vector3 B)> links)
    {
        if (links.Count == 0)
        {
            Clear();
            return;
        }
        if (startedAt <= 0f) startedAt = Time.time;
        Vector3 origin = links[0].A;
        if (!Begin(origin + Vector3.back * 0.10f)) return;

        float tNow = Time.time;
        float fadeIn = Clamp01((tNow - startedAt) / 0.25f);

        for (int k = 0; k < links.Count; k++)
        {
            Vector3 a = links[k].A - origin + Vector3.up * 0.15f;
            Vector3 b = links[k].B - origin + Vector3.up * 0.15f;
            Vector3 delta = b - a;
            float dist = delta.magnitude;
            if (dist < 0.05f) continue;

            Vector3 dir = delta / dist;
            Vector3 perp = new(-dir.y, dir.x, 0f);
            const int segs = 24;
            for (int i = 0; i <= segs; i++)
            {
                float u = (float)i / segs;
                float env = Sin(PI * u);
                float wave = Sin(u * 9f + tNow * 10f + k * 1.7f) * 0.11f * env;
                Path[i] = a + delta * u + perp * wave;
            }
            Stroke(segs + 1, 0.09f, Pearl, 0.28f * fadeIn, 0.9f);
            Stroke(segs + 1, 0.025f, White, 0.88f * fadeIn, 0.8f);

            // Subtle drifting glints along the resonant silk.
            for (int m = 0; m < 3; m++)
            {
                float mu = Repeat(tNow * 0.35f + m * 0.333f + k * 0.19f, 1f);
                Vector3 pt = a + delta * mu + perp * (Sin(mu * 7f + tNow * 6f) * 0.20f);
                float alpha = Sin(mu * PI) * 0.78f * fadeIn;
                Glint(pt, dir, perp, 0.16f, Pearl, alpha);
            }
        }

        Finish();
    }

    internal void Clear()
    {
        startedAt = 0f;
        DisposeMesh();
    }
}

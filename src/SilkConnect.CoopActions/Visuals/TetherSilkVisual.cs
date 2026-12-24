// Procedural dual-strand silk tether renderer + harpoon pose overlay.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/TetherThread.cs & TetherView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class TetherSilkVisual : SilkMesh
{
    private CoopPoseOverlay? anchorPose;
    private CoopPoseOverlay? riderPose;
    private GameObject? lastAnchor;
    private GameObject? lastRider;

    internal TetherSilkVisual() : base("SilkConnectCoop_TetherSilk", 8) { }

    internal void Draw(GameObject anchor, GameObject rider, bool pulling, float elapsed)
    {
        if (anchor == null || rider == null || !anchor.activeInHierarchy || !rider.activeInHierarchy)
        {
            Clear();
            return;
        }

        if (lastAnchor != anchor) { anchorPose?.End(); anchorPose = null; lastAnchor = anchor; }
        if (lastRider != rider) { riderPose?.End(); riderPose = null; lastRider = rider; }

        Vector3 start = anchor.transform.position + Vector3.up * 0.1f;
        Vector3 end = rider.transform.position;
        Vector3 delta = end - start;
        float dist = delta.magnitude;
        if (dist < 0.05f) { Clear(); return; }

        int dir = delta.x >= 0f ? 1 : -1;
        anchorPose ??= CoopPoseOverlay.Begin(anchor, "SilkConnectCoop_TetherAnchorPose");
        anchorPose?.Draw(pulling ? "Harpoon Catch" : "Harpoon Throw", elapsed, dir);

        if (pulling)
        {
            riderPose ??= CoopPoseOverlay.Begin(rider, "SilkConnectCoop_TetherRiderPose");
            riderPose?.Draw("Harpoon Dash", elapsed, -dir);
        }
        else if (riderPose != null)
        {
            riderPose.End();
            riderPose = null;
        }

        if (!Begin(start + Vector3.back * 0.12f)) return;

        float flight = pulling ? 1f : Clamp01(elapsed / Max(0.08f, TetherMotionCurve.WindupSeconds));
        Vector3 tip = delta * flight;
        Vector3 dirVec = delta / dist;
        Vector3 perp = new(-dirVec.y, dirVec.x, 0f);

        const int segs = 28;
        float twistFreq = pulling ? 11f : 7f;
        float amp = pulling ? 0.055f : 0.09f * (1f - flight * 0.4f);

        for (int strand = -1; strand <= 1; strand += 2)
        {
            for (int i = 0; i <= segs; i++)
            {
                float t = (float)i / segs;
                float env = Sin(PI * t);
                float wave = Sin(t * twistFreq + Time.time * 16f * strand) * amp * env;
                Path[i] = tip * t + perp * (wave + strand * 0.025f * env);
            }
            Stroke(segs + 1, 0.065f, Silver, 0.30f, 0.7f);
            Stroke(segs + 1, 0.024f, White, 0.92f, 0.6f);
        }

        // Needle glint at tip.
        Glint(tip, dirVec, perp, pulling ? 0.36f : 0.45f, White, 0.95f);
        Glow(tip, dirVec, perp, 0.55f, 0.35f, Pearl, 0.45f);
        Finish();
    }

    internal void Clear()
    {
        anchorPose?.End();
        anchorPose = null;
        riderPose?.End();
        riderPose = null;
        lastAnchor = null;
        lastRider = null;
        DisposeMesh();
    }
}

// Skin-preserving compact carry & throw visuals.
// Clones the rider's live mesh & material scaled to 0.55x slung at the carrier's side so any custom
// SilkConnect.Skins atlas renders faithfully without hardcoded red-cloak sprites, bound by procedural SilkMesh wraps.
//
// Design reference: JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CarryView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using UnityEngine;
using Object = UnityEngine.Object;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class CarryVisual : SilkMesh
{
    private GameObject? compactNode;
    private MeshFilter? compactFilter;
    private MeshRenderer? compactRenderer;
    private MeshRenderer? hiddenRiderBody;
    private CoopPoseOverlay? throwPose;
    private float throwStartedAt = -1f;
    private int throwDir;
    private float swayPhase;

    internal bool IsThrowing => throwDir != 0;

    internal CarryVisual() : base("SilkConnectCoop_CarrySilk", 10) { }

    internal void DrawCarrying(GameObject carrier, GameObject rider)
    {
        if (carrier == null || rider == null || !carrier.activeInHierarchy || !rider.activeInHierarchy)
        {
            Clear();
            return;
        }
        if (IsThrowing) EndThrowPose();

        var riderMeshFilter = rider.GetComponent<MeshFilter>();
        var riderRenderer = rider.GetComponent<MeshRenderer>();
        var carrierRenderer = carrier.GetComponent<MeshRenderer>();
        if (riderMeshFilter == null || riderRenderer == null || carrierRenderer == null)
        {
            Clear();
            return;
        }

        if (hiddenRiderBody != null && hiddenRiderBody != riderRenderer)
            hiddenRiderBody.forceRenderingOff = false;
        hiddenRiderBody = riderRenderer;
        hiddenRiderBody.forceRenderingOff = true;

        if (compactNode == null)
        {
            compactNode = new GameObject("SilkConnectCoop_CompactRider") { layer = carrier.layer };
            compactFilter = compactNode.AddComponent<MeshFilter>();
            compactRenderer = compactNode.AddComponent<MeshRenderer>();
        }

        float facing = -Mathf.Sign(carrier.transform.lossyScale.x);
        if (facing == 0f) facing = 1f;
        swayPhase += Time.deltaTime * 8f;
        float bob = Mathf.Sin(swayPhase) * 0.045f;
        Vector3 slingPos = carrier.transform.position + new Vector3(-facing * 0.42f, -0.18f + bob, -0.06f);

        compactFilter!.sharedMesh = riderMeshFilter.sharedMesh;
        compactRenderer!.sharedMaterial = riderRenderer.sharedMaterial;
        compactRenderer.sortingLayerID = carrierRenderer.sortingLayerID;
        compactRenderer.sortingOrder = carrierRenderer.sortingOrder + 1;
        compactRenderer.enabled = carrierRenderer.enabled && !carrierRenderer.forceRenderingOff;

        compactNode.transform.position = slingPos;
        compactNode.transform.localScale = new Vector3(-facing * 0.54f, 0.54f, 1f);
        compactNode.transform.localRotation = Quaternion.Euler(0f, 0f, facing * (12f + Mathf.Sin(swayPhase) * 4f));

        // Draw silk sling straps tying the compact Hornet to the carrier's waist/shoulder.
        if (!Begin(carrier.transform.position + Vector3.back * 0.14f)) return;
        Vector3 localSling = slingPos - carrier.transform.position;
        for (int i = 0; i < 3; i++)
        {
            float yOff = -0.10f + i * 0.14f;
            Vector3 a = new Vector3(-facing * 0.06f, yOff, 0f);
            Vector3 b = localSling + new Vector3(0f, yOff * 0.65f, 0f);
            Vector3 mid = (a + b) * 0.5f + Vector3.down * 0.09f;
            for (int s = 0; s <= 12; s++)
            {
                float t = s / 12f;
                float u = 1f - t;
                Path[s] = u * u * a + 2f * u * t * mid + t * t * b;
            }
            Stroke(13, 0.045f, Silver, 0.25f, 0.8f);
            Stroke(13, 0.018f, White, 0.90f, 0.7f);
        }
        Finish();
    }

    internal void BeginThrow(GameObject carrier, int direction)
    {
        RestoreCompact();
        DisposeMesh();
        if (carrier == null || direction == 0) return;
        throwDir = direction;
        throwStartedAt = Time.time;
        throwPose?.End();
        throwPose = CoopPoseOverlay.Begin(carrier, "SilkConnectCoop_ThrowPose");
    }

    internal bool TickThrow()
    {
        if (!IsThrowing) return false;
        float elapsed = Time.time - throwStartedAt;
        if (elapsed >= 0.30f || throwPose == null)
        {
            EndThrowPose();
            return false;
        }
        if (elapsed < 0.16f) throwPose.Draw("NeedleThrow Throwing", elapsed, throwDir);
        else throwPose.Draw("NeedleThrow Catch", elapsed - 0.16f, throwDir);
        return true;
    }

    private void EndThrowPose()
    {
        throwDir = 0;
        throwStartedAt = -1f;
        throwPose?.End();
        throwPose = null;
    }

    private void RestoreCompact()
    {
        if (hiddenRiderBody != null)
        {
            hiddenRiderBody.forceRenderingOff = false;
            hiddenRiderBody = null;
        }
        if (compactNode != null)
        {
            Object.Destroy(compactNode);
            compactNode = null;
            compactFilter = null;
            compactRenderer = null;
        }
    }

    internal void Clear()
    {
        EndThrowPose();
        RestoreCompact();
        DisposeMesh();
    }
}

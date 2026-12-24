// Procedural silk unwind burst + rising pose played when a downed teammate breaks out of a rescue cocoon.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/RebirthSilk.cs & RebirthView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.Mathf;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class RebirthSilkMesh : SilkMesh
{
    internal RebirthSilkMesh() : base("SilkConnectCoop_RebirthSilk", 9) { }

    internal void Draw(Vector3 centre, float time)
    {
        if (!Begin(centre + Vector3.back * 0.16f)) return;
        float flash = 1f - Clamp01(time / 0.19f);
        if (flash > 0f)
        {
            Glow(Vector3.zero, Vector3.right, Vector3.up, 2.45f, 2.76f, Pearl, flash * 0.94f);
            Glow(Vector3.zero, Vector3.right, Vector3.up, 3.12f, 0.37f, White, flash);
            Glint(Vector3.zero, Vector3.up, Vector3.right, 1.17f * flash, White, flash);
        }
        Unwind(time);
        Motes(time);
        Gather(time);
        Finish();
    }

    private static float Variety(int i) => Repeat(i * 0.618034f, 1f);

    private void Unwind(float time)
    {
        const int steps = 22;
        for (int i = 0; i < 20; i++)
        {
            int side = i % 2 == 0 ? -1 : 1;
            float spread = Variety(i + 1);
            float u = Clamp01((time - 0.07f * Variety(i * 7)) / (0.42f + spread * 0.46f));
            if (u >= 1f) continue;
            float tail = SmoothStep(0f, 0.96f, u * 1.32f);
            float head = 1f - Pow(1f - u, 3.4f);
            float band = (Variety(i * 3) - 0.5f) * 1.85f;
            for (int j = 0; j <= steps; j++)
            {
                float p = (float)j / steps;
                float v = Lerp(tail, head, p);
                float phase = v * (5f + spread * 5f) + i * 2.21f + u * 4.7f;
                float x = 0.51f * (2f * p - 1f) * (1f - head) +
                    v * (1.6f + spread * 2.04f + 0.48f * Sin(phase));
                float y = band * (1f - v) + v * (0.72f + 2.45f * Variety(i * 5) + 0.48f * Cos(phase)) -
                    0.93f * u * u + 0.11f * Sin(PI * p);
                Path[j] = new Vector3(side * x, y);
            }
            float fade = 1f - SmoothStep(0f, 1f, u);
            float width = 0.016f + 0.026f * Variety(i * 9);
            Stroke(steps + 1, width * 3.5f, Silver, 0.23f * fade, 1f);
            Stroke(steps + 1, width, White, fade, 0.93f);
        }
    }

    private void Motes(float time)
    {
        for (int i = 1; i <= 54; i++)
        {
            float u = (time - Variety(i * 7) * 0.165f) / (0.45f + 0.82f * Variety(i * 4));
            if (u is < 0f or >= 1f) continue;
            float rise = 1f - Pow(1f - u, 3f);
            float drift = 7f * u + i;
            float x = (Variety(i) - 0.5f) * 7.24f;
            float y = 0.49f + 3.04f * Variety(i * 3);
            var point = new Vector3((x + 0.23f * Sin(drift)) * rise, (y + 0.17f * Cos(drift)) * rise - 1.28f * u * u);
            var axis = new Vector3(x, y - u * u * 6f).normalized;
            var normal = new Vector3(-axis.y, axis.x);
            float radius = 0.016f + 0.039f * Variety(i * 11);
            float fade = 1f - u * u;
            if (i % 6 == 0)
            {
                Glint(point, axis, normal, radius * 2.5f, Pearl, fade);
            }
            else
            {
                float extent = radius * (1.6f + 5f * (1f - rise));
                Path[0] = point - axis * extent;
                Path[1] = point + normal * (radius * 0.46f);
                Path[2] = point + axis * extent;
                Stroke(3, radius, White, fade, 0.94f);
            }
        }
    }

    private void Gather(float time)
    {
        float settle = Clamp01((time - CocoonRebirthCurve.Landing) / 0.26f);
        if (settle is > 0f and < 1f)
            Glow(Vector3.down * 0.94f, Vector3.right, Vector3.up, 1.9f * Sqrt(settle), 0.32f, Pearl, 1f - settle);

        for (int i = 0; i < 3; i++)
        {
            float t = (time - 0.22f - 0.079f * i) / 0.72f;
            if (t is <= 0f or >= 1f) continue;
            for (int j = 0; j <= 32; j++)
            {
                float v = Lerp(t * t, 1f - Pow(1f - t, 3f), j / 32f);
                float turn = v * 5.9f + i * 2.1f;
                Path[j] = new Vector3((1.24f - 0.75f * v) * Cos(turn),
                    -0.91f + (2.42f + 0.31f * i) * v - 0.2f * Sin(turn));
            }
            float fade = Sin(t * PI);
            Stroke(33, 0.1f, Pearl, 0.24f * fade, 1f);
            Stroke(33, 0.028f, White, fade, 1f);
        }
    }

    internal void Clear() => DisposeMesh();
}

internal sealed class RebirthEffectPlayer
{
    private readonly List<Instance> active = new();

    private sealed class Instance
    {
        internal readonly RebirthSilkMesh Silk = new();
        internal readonly GameObject? Actor;
        internal readonly Vector3 Centre;
        internal readonly float StartedAt;
        internal CoopPoseOverlay? Pose;
        internal Vector3 RestPos;
        internal bool PoseDone;

        internal Instance(GameObject? actor, Vector3 centre)
        {
            Actor = actor;
            Centre = centre;
            StartedAt = Time.time;
        }

        internal bool Tick()
        {
            float age = Time.time - StartedAt;
            if (age < 0f || age >= CocoonRebirthCurve.Duration) return false;
            Silk.Draw(Centre, age);
            if (!PoseDone) DrawPose(age);
            return true;
        }

        private void DrawPose(float age)
        {
            if (Actor == null || !Actor.activeInHierarchy || CocoonRebirthCurve.Pose(age) is not { } frame)
            {
                FinishPose();
                return;
            }
            var root = Actor.transform;
            float moveSq = Pose == null ? 0f : (root.position - RestPos).sqrMagnitude;
            if (!Actor.TryGetComponent<tk2dSpriteAnimator>(out var anim) ||
                !CocoonRebirthCurve.CanPose(anim.CurrentClip?.name, ((Vector2)(root.position - Centre)).sqrMagnitude, moveSq))
            {
                if (Pose != null || age > 0.10f) FinishPose();
                return;
            }
            if (Pose == null)
            {
                Pose = CoopPoseOverlay.Begin(Actor, "SilkConnectCoop_RebirthPose");
                RestPos = root.position;
            }
            if (Pose == null) { FinishPose(); return; }
            Pose.transform.position = root.position + Vector3.up * frame.Height;
            Pose.Draw(frame.Clip, frame.Seconds, root.lossyScale.x < 0f ? 1 : -1);
        }

        private void FinishPose()
        {
            PoseDone = true;
            Pose?.End();
            Pose = null;
        }

        internal void Clear()
        {
            FinishPose();
            Silk.Clear();
        }
    }

    internal void Spawn(GameObject? actor, Vector3 centre)
    {
        active.Add(new Instance(actor, centre));
    }

    internal void Tick()
    {
        for (int i = active.Count - 1; i >= 0; i--)
        {
            if (!active[i].Tick())
            {
                active[i].Clear();
                active.RemoveAt(i);
            }
        }
    }

    internal void Clear()
    {
        for (int i = 0; i < active.Count; i++) active[i].Clear();
        active.Clear();
    }
}

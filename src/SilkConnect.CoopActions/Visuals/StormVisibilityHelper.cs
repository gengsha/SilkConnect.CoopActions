// Per-camera pre-cull/post-render visibility helper that softly fades native Thread Storm / Silkspear /
// Sharp Dart sub-effects while a 2-player combo mesh renders in their place, without mutating prefabs or skins.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/StormVisibility.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System.Collections.Generic;
using UnityEngine;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class StormVisibilityHelper
{
    private const string BallPath = "Special Attacks/Sphere Ball/Ball";
    private static bool IsStormClip(string? clip) => clip is "AirSphere Attack" or "AirSphere Refresh";
    private readonly List<(tk2dBaseSprite Sprite, Color Color)> balls = new(2);
    private readonly List<(SpriteRenderer Sprite, Color Color)> rings = new(4);
    private readonly List<Renderer> hidden = new(4);
    private Transform? dart;
    private Transform? needle;
    private List<Renderer>? needleParts;
    private Renderer? caster;
    private int casterOrder;
    private bool raised;
    private bool closing;
    private Transform? first;
    private Transform? second;
    private float opacity;
    private Camera? activeCamera;
    private bool registered;
    private bool failed;

    internal void ApplyStorm(GameObject firstObj, GameObject secondObj, float alpha, bool corridor = false, bool echo = false)
    {
        if (failed) return;
        opacity = corridor ? Mathf.Lerp(0.135f, 1f, Mathf.Clamp01(alpha)) : Mathf.Clamp01(alpha);
        if (opacity >= 1f)
        {
            Clear();
            return;
        }
        Restore();
        first = firstObj.transform.Find(BallPath);
        second = echo ? null : secondObj.transform.Find(BallPath);
        Register();
    }

    internal void ApplyGuard(GameObject casterObj, in StormGuardPose pose)
    {
        if (failed || closing) return;
        float delay = pose.ClashAge < 0f ? 0f : 7f / 60f;
        float fade = Mathf.SmoothStep(0f, 1f, pose.Age / 0.15f) *
            (1f - Mathf.SmoothStep(0f, 1f, (pose.CloseAge - delay) / 0.25f));
        if (fade <= 0f || !IsStormClip(casterObj.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name))
        {
            bool ended = registered;
            Clear();
            closing = ended;
            return;
        }
        Restore();
        first = casterObj.transform.Find(BallPath);
        opacity = 1f - 0.80f * fade;
        Register();
    }

    internal void ApplyRuneSurge(GameObject casterObj, in RunePose pose)
    {
        if (failed || closing) return;
        if (!pose.WindActive)
        {
            Clear();
            closing = true;
            return;
        }
        float fade = 0.54f * Mathf.SmoothStep(0f, 1f, (pose.Frame - 24f) / 38f);
        if (pose.Age >= 0f) fade += 0.43f * Mathf.SmoothStep(0f, 1f, (pose.Age + 3f) / 22f);
        if (fade <= 0f || casterObj == null ||
            !IsStormClip(casterObj.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name))
        {
            Clear();
            return;
        }
        Restore();
        first = casterObj.transform.Find(BallPath);
        opacity = 1f - fade;
        Register();
    }

    internal void ApplyRift(GameObject dartObj, GameObject casterObj, float age)
    {
        if (failed || closing) return;
        Restore();
        if (!IsStormClip(casterObj.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name))
        {
            Clear();
            closing = true;
            return;
        }
        first = null;
        caster = casterObj.GetComponent<Renderer>();
        string? clip = dartObj.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name;
        dart = age < 0.20f && clip is ("Silk Charge" or "Silk Charge Zap") ? dartObj.transform : null;
        opacity = 1f;
        Register();
    }

    internal void ApplyLance(GameObject spearObj, GameObject casterObj, float age, float pause)
    {
        if (failed || closing) return;
        Restore();
        float windAge = age - pause;
        bool storm = windAge < 0.70f &&
            IsStormClip(casterObj.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name);
        first = storm ? casterObj.transform.Find(BallPath) : null;
        caster = storm ? casterObj.GetComponent<Renderer>() : null;
        opacity = 1f - 0.83f * Mathf.SmoothStep(0f, 1f, age / 0.097f) *
            (1f - Mathf.SmoothStep(0f, 1f, (windAge - 0.38f) / 0.32f));
        needle = age < 0.52f ? spearObj.transform.Find("Special Attacks/Needle Throw") : null;
        if (first == null && needle == null)
        {
            Clear();
            closing = true;
            return;
        }
        Register();
    }

    private void Register()
    {
        if (registered) return;
        Camera.onPreCull += Prepare;
        Camera.onPostRender += Finish;
        registered = true;
    }

    private void Prepare(Camera camera)
    {
        if (activeCamera != null) return;
        activeCamera = camera;
        try
        {
            Tint(first, camera.cullingMask);
            Tint(second, camera.cullingMask);
            if (needle != null && needle.gameObject.activeInHierarchy)
            {
                needleParts ??= new List<Renderer>(12);
                needle.GetComponentsInChildren(false, needleParts);
                for (int i = 0; i < needleParts.Count; i++)
                {
                    var part = needleParts[i];
                    if (part == null || part.forceRenderingOff ||
                        (camera.cullingMask & (1 << part.gameObject.layer)) == 0) continue;
                    hidden.Add(part);
                    part.forceRenderingOff = true;
                }
                needleParts.Clear();
            }
            if (caster != null && caster.sortingOrder <= 10)
            {
                casterOrder = caster.sortingOrder;
                caster.sortingOrder = 11;
                raised = true;
            }
            if (dart != null && (camera.cullingMask & (1 << dart.gameObject.layer)) != 0)
            {
                HideDash("Effects/Silk Charge Particles");
                HideDash("Effects/Silk Charge Particles Zap");
                HideDash("Special Attacks/Silk Charge DashBurst/ball_effects");
                HideDash("Special Attacks/Silk Charge DashBurst/sprint_fall_dash_effect0002");
            }
        }
        catch
        {
            failed = true;
            Clear();
        }
    }

    private void Tint(Transform? ball, int mask)
    {
        if (ball == null || !ball.gameObject.activeInHierarchy) return;
        if ((mask & (1 << ball.gameObject.layer)) != 0 &&
            ball.TryGetComponent<tk2dBaseSprite>(out var sprite) && sprite.color.a > 0f)
        {
            var c = sprite.color;
            balls.Add((sprite, c));
            c.a *= opacity;
            sprite.color = c;
        }
        TintRing(ball.Find("thread_sphere_effect_basic"), mask);
        TintRing(ball.Find("thread_sphere_effect_zap"), mask);
    }

    private void HideDash(string path)
    {
        var part = dart!.Find(path);
        if (part == null || !part.TryGetComponent<Renderer>(out var r) || r.forceRenderingOff) return;
        hidden.Add(r);
        r.forceRenderingOff = true;
    }

    private void TintRing(Transform? ring, int mask)
    {
        if (ring == null || !ring.gameObject.activeInHierarchy || (mask & (1 << ring.gameObject.layer)) == 0 ||
            !ring.TryGetComponent<SpriteRenderer>(out var sr) || !sr.enabled) return;
        var c = sr.color;
        rings.Add((sr, c));
        c.a *= opacity;
        sr.color = c;
    }

    private void Finish(Camera camera)
    {
        if (camera == activeCamera) Restore();
    }

    private void Restore()
    {
        if (raised && caster != null) caster.sortingOrder = casterOrder;
        raised = false;
        for (int i = 0; i < hidden.Count; i++)
            if (hidden[i] != null) hidden[i].forceRenderingOff = false;
        hidden.Clear();
        for (int i = 0; i < rings.Count; i++)
            if (rings[i].Sprite != null) rings[i].Sprite.color = rings[i].Color;
        for (int i = 0; i < balls.Count; i++)
            if (balls[i].Sprite != null) balls[i].Sprite.color = balls[i].Color;
        rings.Clear();
        balls.Clear();
        activeCamera = null;
    }

    internal void Clear()
    {
        if (registered)
        {
            Camera.onPreCull -= Prepare;
            Camera.onPostRender -= Finish;
            registered = false;
        }
        Restore();
        first = second = dart = needle = null;
        needleParts?.Clear();
        caster = null;
        closing = false;
    }
}

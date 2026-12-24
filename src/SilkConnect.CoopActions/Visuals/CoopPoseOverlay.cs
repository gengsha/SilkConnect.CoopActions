// Skin-preserving animation pose overlay for temporary co-op stances (brace, tether, rebirth rise, throw).
// Reuses the actor's live tk2dSprite collection and material so SilkConnect.Skins custom atlases render seamlessly.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopPose.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using UnityEngine;

namespace SilkConnect.CoopActions.Visuals;

internal sealed class CoopPoseOverlay : MonoBehaviour
{
    private tk2dSpriteAnimator animator = null!;
    private tk2dSprite source = null!;
    private MeshRenderer body = null!;
    private tk2dSprite? pose;
    private MeshRenderer? drawing;
    private string? clipName;
    private tk2dSpriteAnimationClip? clip;
    private bool hidden;

    internal static CoopPoseOverlay? Begin(GameObject actor, string name)
    {
        if (actor == null ||
            !actor.TryGetComponent<tk2dSpriteAnimator>(out var anim) ||
            !actor.TryGetComponent<tk2dSprite>(out var sprite) ||
            !actor.TryGetComponent<MeshRenderer>(out var renderer) ||
            renderer.forceRenderingOff)
            return null;

        var view = new GameObject(name) { layer = actor.layer };
        view.transform.SetParent(actor.transform, false);
        var layer = view.AddComponent<CoopPoseOverlay>();
        layer.source = sprite;
        layer.body = renderer;
        layer.animator = anim;
        return layer;
    }

    internal static bool IsClipUsable(tk2dSpriteAnimationClip? candidate)
    {
        if (candidate?.frames is not { Length: > 0 } frames || !(candidate.fps > 0f)) return false;
        foreach (var frame in frames)
        {
            if (frame?.spriteCollection == null || frame.spriteCollection.inst == null ||
                frame.spriteCollection.inst.spriteDefinitions is not { } defs ||
                (uint)frame.spriteId >= (uint)defs.Length ||
                defs[frame.spriteId] is not { } def ||
                def.colliderType is not (tk2dSpriteDefinition.ColliderType.None or tk2dSpriteDefinition.ColliderType.Unset))
                return false;
        }
        return true;
    }

    internal void Draw(string name, float seconds, int facing)
    {
        if (animator == null) { Restore(); return; }
        if (clipName != name)
        {
            clipName = name;
            var resolved = animator.GetClipByName(name);
            clip = IsClipUsable(resolved) ? resolved : null;
        }
        if (clip == null) { Restore(); return; }

        int count = clip.frames.Length;
        int index = (int)(Mathf.Max(0f, seconds) * clip.fps);
        if (index >= count)
        {
            int start = clip.wrapMode switch
            {
                tk2dSpriteAnimationClip.WrapMode.Loop => 0,
                tk2dSpriteAnimationClip.WrapMode.LoopSection => Mathf.Clamp(clip.loopStart, 0, count - 1),
                _ => count - 1
            };
            index = start + (index - start) % Math.Max(1, count - start);
        }

        float bodySign = Mathf.Sign(body.transform.lossyScale.x);
        if (bodySign == 0f) bodySign = 1f;
        transform.localScale = new Vector3(-facing * bodySign, 1f, 1f);
        DrawFrame(clip.frames[index]);
    }

    internal void DrawFrame(tk2dSpriteAnimationFrame frame)
    {
        if (body == null || source == null || !body.enabled || !isActiveAndEnabled ||
            (!hidden && body.forceRenderingOff))
        {
            Restore();
            return;
        }
        try
        {
            if (pose == null)
            {
                pose = tk2dBaseSprite.AddComponent<tk2dSprite>(gameObject, frame.spriteCollection, frame.spriteId);
                drawing = gameObject.GetComponent<MeshRenderer>();
                if (drawing != null)
                {
                    drawing.sortingLayerID = body.sortingLayerID;
                    drawing.sortingOrder = body.sortingOrder;
                }
            }
            else if (pose.Collection != frame.spriteCollection || pose.spriteId != frame.spriteId)
            {
                pose.SetSprite(frame.spriteCollection, frame.spriteId);
            }

            if (pose.color != source.color) pose.color = source.color;
            if (pose.scale != source.scale) pose.scale = source.scale;
            if (drawing != null)
            {
                drawing.enabled = true;
                // Follow live material if a SilkConnect skin pack updated the body's material.
                if (body.sharedMaterial != null && drawing.sharedMaterial != body.sharedMaterial)
                    drawing.sharedMaterial = body.sharedMaterial;
            }
            body.forceRenderingOff = true;
            hidden = true;
        }
        catch (Exception)
        {
            End();
        }
    }

    internal void Lean(float angle, float scale, Vector2 shift = default)
    {
        if (!hidden || body == null) return;
        var waist = Vector3.down * 0.6f;
        transform.localScale *= scale;
        float sign = Mathf.Sign(body.transform.lossyScale.x);
        if (sign == 0f) sign = 1f;
        transform.localRotation = Quaternion.Euler(0f, 0f, angle * sign);
        transform.position = body.transform.position + waist + (Vector3)shift -
            Quaternion.Euler(0f, 0f, angle) * (waist * scale);
    }

    internal void End()
    {
        Restore();
        if (gameObject != null)
        {
            gameObject.SetActive(false);
            Destroy(gameObject);
        }
    }

    private void OnDisable() => Restore();
    private void OnDestroy() => Restore();

    internal void Restore()
    {
        if (drawing != null) drawing.enabled = false;
        if (hidden && body != null) body.forceRenderingOff = false;
        hidden = false;
    }
}

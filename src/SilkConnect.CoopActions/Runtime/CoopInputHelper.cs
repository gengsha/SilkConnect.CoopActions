// Shared input reading (keyboard CoopKeyPreset + Gamepad L3), gameplay gating, terrain line-of-sight,
// and lightweight native silk burst helpers for Phase 1 co-op actions.
//
// Design reference: JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.CoopActions.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using GlobalEnums;
using GlobalSettings;
using HarmonyLib;
using InControl;
using SilkConnect.Api;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace SilkConnect.CoopActions.Runtime;

internal static class CoopInputHelper
{
    private static readonly List<RaycastHit2D> LineHits = new(16);
    private static readonly AccessTools.FieldRef<HeroController, Rigidbody2D>? HeroBodyRef = ResolveHeroBodyRef();

    private static AccessTools.FieldRef<HeroController, Rigidbody2D>? ResolveHeroBodyRef()
    {
        try { return AccessTools.FieldRefAccess<HeroController, Rigidbody2D>("rb2d"); }
        catch { return null; }
    }

    internal static Rigidbody2D? GetHeroBody(HeroController? hero)
    {
        if (hero == null) return null;
        return HeroBodyRef != null ? HeroBodyRef(hero) : hero.GetComponent<Rigidbody2D>();
    }

    internal static bool IsGameplayActive(HeroController? hero)
    {
        if (hero == null || !hero.isActiveAndEnabled) return false;
        if (SilkConnectApi.Rescue?.IsLocalDown == true || SilkConnectApi.Rescue?.IsLocalSpectating == true)
            return false;
        var s = hero.cState;
        if (s.dead || s.hazardDeath || s.hazardRespawning || s.transitioning) return false;
        var gm = GameManager.UnsafeInstance;
        if (gm == null || gm.GameState != GameState.PLAYING || gm.isPaused ||
            gm.IsInSceneTransition || !gm.HasFinishedEnteringScene)
            return false;
        if (PlayerData.instance is not { health: > 0, atBench: false, isInventoryOpen: false })
            return false;
        if (GameCameras.SilentInstance is { IsInCinematic: true }) return false;
        if (UIManager.instance?.uiState != UIState.PLAYING) return false;
        return true;
    }

    internal static GameObject? ResolveAvatarBody(GameObject? container)
    {
        if (container == null) return null;
        var prefab = container.transform.Find("Player Prefab");
        return prefab != null ? prefab.gameObject : container;
    }

    internal static GameObject? GetRemotePlayerBody(ushort peerId) =>
        ResolveAvatarBody(SilkConnectApi.Room?.GetRemotePlayerAvatar(peerId));

    internal static bool IsMenuBlocking()
    {
        var gm = GameManager.UnsafeInstance;
        if (gm == null || gm.isPaused || gm.IsInSceneTransition) return true;
        if (UIManager.instance is { uiState: not UIState.PLAYING }) return true;
        var selected = EventSystem.current?.currentSelectedGameObject;
        if (selected != null && selected.GetComponent<InputField>() != null) return true;
        return false;
    }

    internal static bool IsUiBlocking() =>
        (!Application.isFocused && !CoopTestProbe.IsIsolatedRoomTest) || IsMenuBlocking();

    internal static bool IsCoopHeld(CoopActionsSettings settings)
    {
        if (IsUiBlocking()) return false;
        var key = settings.ResolvedKeyboardKey;
        if (key != KeyCode.None && (Input.GetKey(key) || CoopTestProbe.IsKeyHeld(key))) return true;
        if (settings.LocalGamepadLeftStick)
        {
            try
            {
                if (InputManager.ActiveDevice is { LeftStickButton.IsPressed: true }) return true;
            }
            catch { }
            try
            {
                if (Gamepad.current is { leftStickButton.isPressed: true }) return true;
            }
            catch { }
        }
        return false;
    }

    internal static bool WasCoopPressed(CoopActionsSettings settings)
    {
        if (IsUiBlocking()) return false;
        var key = settings.ResolvedKeyboardKey;
        if (key != KeyCode.None && (Input.GetKeyDown(key) || CoopTestProbe.WasKeyDown(key))) return true;
        if (settings.LocalGamepadLeftStick)
        {
            try
            {
                if (InputManager.ActiveDevice is { LeftStickButton.WasPressed: true }) return true;
            }
            catch { }
            try
            {
                if (Gamepad.current is { leftStickButton.wasPressedThisFrame: true }) return true;
            }
            catch { }
        }
        return false;
    }

    internal static bool IsJumpPressed()
    {
        try { return InputHandler.Instance?.inputActions?.Jump.WasPressed == true; }
        catch { return false; }
    }

    internal static bool IsAttackPressed()
    {
        try { return InputHandler.Instance?.inputActions?.Attack.WasPressed == true; }
        catch { return false; }
    }

    internal static bool IsAttackHeld()
    {
        try { return InputHandler.Instance?.inputActions?.Attack.IsPressed == true; }
        catch { return false; }
    }

    internal static bool IsCastHeld()
    {
        try { return InputHandler.Instance?.inputActions?.Cast.IsPressed == true; }
        catch { return false; }
    }

    internal static bool IsUpHeld()
    {
        try { return InputHandler.Instance?.inputActions?.Up.IsPressed == true; }
        catch { return false; }
    }

    internal static bool WasUpPressed()
    {
        try { return InputHandler.Instance?.inputActions?.Up.WasPressed == true; }
        catch { return false; }
    }

    internal static bool IsDownHeld()
    {
        try { return InputHandler.Instance?.inputActions?.Down.IsPressed == true; }
        catch { return false; }
    }

    internal static float ReadHorizontalAxis()
    {
        try
        {
            var actions = InputHandler.Instance?.inputActions;
            if (actions == null) return 0f;
            float x = 0f;
            if (actions.Left.IsPressed) x -= 1f;
            if (actions.Right.IsPressed) x += 1f;
            return x;
        }
        catch { return 0f; }
    }

    internal static bool IsSolidTerrainOrGate(Collider2D? col, Transform ignoreA, Transform? ignoreB = null)
    {
        if (col == null || !col.enabled || !col.gameObject.activeInHierarchy) return false;
        if (col.transform.IsChildOf(ignoreA)) return false;
        if (ignoreB != null && col.transform.IsChildOf(ignoreB)) return false;
        if (col.GetComponentInParent<TransitionPoint>() != null) return true;
        if (col.isTrigger) return false;
        if (col.GetComponentInParent<HealthManager>() != null) return false;
        return col.gameObject.layer == (int)PhysLayers.TERRAIN;
    }

    internal static bool HasClearLineOfSight(Transform origin, Vector2 target, Transform? ignoreTarget = null)
    {
        LineHits.Clear();
        Physics2D.Linecast(origin.position, target, new ContactFilter2D().NoFilter(), LineHits);
        for (int i = 0; i < LineHits.Count; i++)
        {
            if (IsSolidTerrainOrGate(LineHits[i].collider, origin, ignoreTarget))
                return false;
        }
        return true;
    }

    internal static bool IsFreeForPairAction(HeroController hero, bool allowRunning = false)
    {
        if (hero == null || GetHeroBody(hero) == null) return false;
        if (SilkConnectApi.Players?.IsLocalGameplayActionable() != true) return false;
        if (SilkConnectApi.Combat?.IsBossOrLockedEncounterActive() == true) return false;

        var s = hero.cState;
        if (hero.IsInputBlocked() || hero.IsStunned ||
            s.isInCutsceneMovement || s.recoiling || s.recoilFrozen || s.swimming ||
            s.attacking || s.isBinding || s.casting || s.superDashing || s.backDashing ||
            s.evading || s.isToolThrowing || s.downSpiking || s.spellQuake ||
            s.GetState("isUsingSilkSkill") || s.GetState("isHarpoonDashing") || s.GetState("isCaptured"))
            return false;

        if (!allowRunning && (s.dashing || s.airDashing || s.isSprinting || s.mantling))
            return false;
        return true;
    }

    internal static void SpawnSmallSilkBurst(Vector3 position)
    {
        try
        {
            var spark = Effects.NailClashParryEffectSmall;
            if (spark != null) spark.Spawn(position);
        }
        catch { }
    }
}

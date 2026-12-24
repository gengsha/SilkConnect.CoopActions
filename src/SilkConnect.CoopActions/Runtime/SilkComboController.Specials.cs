// Phase 3 Special Silk Combos for SilkComboController:
// - Storm Guard (风暴共御): Cross Stitch + Thread Storm shared melee interception, stance hold, counter-teleport & 3-cut follow-up
// - Rune Surge (万象归墟): Rune Rage + Thread Storm blast collection, 6-rune recall wheel & 11.85u arcane wave
// - Double Stitch (双面绣): Pale Nails + Thread Storm flanking detection & mirrored 4/4/6 follow-up cuts
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.StormGuard.cs, CoopSave.RuneSurge.cs, CoopSave.DoubleStitch.cs
// Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using GlobalEnums;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;
using NumVec2 = System.Numerics.Vector2;

namespace SilkConnect.CoopActions.Runtime;

internal sealed partial class SilkComboController
{
    private sealed class GuardBattleState
    {
        internal float Opened, Clashed, Slashed, Caught, Cut, Closed, Side;
        internal Vector2 Pivot, Contact, Exit;
        internal HealthManager? Target;
        internal bool Responded, Defended, SentSlash, SentCatch, Done;
    }

    private sealed class PendingStormHit
    {
        internal readonly uint Token;
        internal readonly uint CastSerial;
        internal readonly HeroController Hero;
        internal readonly DamageHero Hit;
        internal readonly int Amount;
        internal readonly DamagePropertyFlags Flags;
        internal readonly CollisionSide Side;
        internal readonly bool Audio;
        internal readonly string Scene;
        internal readonly int Visit;
        internal readonly float At;

        internal PendingStormHit(
            uint token, uint castSerial, HeroController hero, DamageHero hit, int amount,
            DamagePropertyFlags flags, CollisionSide side, bool audio, string scene, int visit, float at)
        {
            Token = token; CastSerial = castSerial; Hero = hero; Hit = hit; Amount = amount;
            Flags = flags; Side = side; Audio = audio; Scene = scene; Visit = visit; At = at;
        }
    }

    private sealed class RuneBattleState
    {
        internal readonly RuneWaveTracker Wave = new();
        internal RuneLight[] Lights = Array.Empty<RuneLight>();
        internal RunePointData[]? Candidates;
        internal float Received, GatheredAt;
        internal bool SawWind, WindEnded, Released;
    }

    private sealed class LocalRuneCast
    {
        internal readonly uint Serial;
        internal readonly float Started;
        internal bool StartedSpawning;
        internal readonly List<RunePointData> Points = new(RuneSurgeRules.MaxPoints);
        internal readonly HashSet<int> SeenDamagers = new();
        internal int Sent;

        internal LocalRuneCast(uint serial, float started)
        {
            Serial = serial;
            Started = started;
        }
    }

    private sealed class LocalPaleBlade
    {
        internal readonly DamageEnemies Blade;
        internal readonly Rigidbody2D Body;
        internal readonly uint Serial;
        internal readonly byte Index;
        internal readonly float Until;
        internal Vector2 LastPos;
        internal Vector2 LastFlightDir;

        internal LocalPaleBlade(DamageEnemies blade, Rigidbody2D body, uint serial, byte index, float until)
        {
            Blade = blade;
            Body = body;
            Serial = serial;
            Index = index;
            Until = until;
            LastPos = body.position;
        }
    }

    // Storm Guard state
    private PendingStormHit? pendingStormHit;
    private DamageHero? stormBlockedContact;
    private float stormBlockedUntil;
    private bool replayingStormHit;
    private uint stitchSerial;
    private float stitchStarted;
    private tk2dSpriteAnimationClip? heldStanceClip;
    private float heldStanceFps;
    private CoopStormGuardReportMessage? earlyStitchReport;
    private DamageHero? currentParryAttack;
    private bool drivingStormGuardParry;

    // Rune Surge & Pale Nails state
    private readonly List<LocalRuneCast> localRuneCasts = new(4);
    private readonly List<LocalPaleBlade> localPaleBlades = new(6);

    // ======================= Harmony Observers =======================

    private static void BeforeHeroCheckParry(DamageHero? __0, out DamageHero? __state)
    {
        __state = null;
        if (active is { } self)
        {
            __state = self.currentParryAttack;
            self.currentParryAttack = __0;
        }
    }

    private static void AfterHeroCheckParry(DamageHero? __state)
    {
        if (active is { } self) self.currentParryAttack = __state;
    }

    private static void BeforeHeroTakeDamageForParry(HeroController __instance, GameObject? __0, HazardType __3, out DamageHero? __state)
    {
        __state = null;
        if (active is not { } self) return;
        __state = self.currentParryAttack;
        if (__instance == HeroController.UnsafeInstance && __3 == HazardType.ENEMY && __0 != null)
            self.currentParryAttack = __0.GetComponent<DamageHero>();
    }

    private static void AfterHeroTakeDamageForParry(DamageHero? __state)
    {
        if (active is { } self) self.currentParryAttack = __state;
    }

    private static void AfterDamageEnemiesEnable(DamageEnemies __instance)
    {
        if (active is not { } self || __instance == null || self.localRuneCasts.Count == 0) return;
        var t = __instance.transform;
        if (t.name != "damager" || t.parent == null || t.parent.name != "Blast") return;
        var root = t.parent.parent;
        if (root == null || !root.name.Contains("Weaver Bomb", StringComparison.Ordinal)) return;
        self.RecordLocalRuneBlast(__instance);
    }

    private static void BeforeHealthManagerHitForNails(HealthManager __instance, HitInstance __0)
    {
        if (active is not { } self || __instance == null || self.localPaleBlades.Count == 0) return;
        if (__0.Source == null) return;
        var dmg = __0.Source.GetComponent<DamageEnemies>() ?? __0.Source.GetComponentInChildren<DamageEnemies>();
        if (dmg == null) return;
        self.OnLocalPaleNailHitEnemy(dmg, __instance, __0);
    }

    // ======================= Storm Guard (风暴共御) =======================

    private bool IsGuardOpen(ComboCastRecord wind, ComboCastRecord stitch)
    {
        if (!wind.Storming || Time.unscaledTime - stitch.At >= StormGuardRules.Window) return false;
        var room = SilkConnectApi.Room;
        if (room != null && room.TryGetLocalPlayerId(out ushort localId) && stitch.PeerId == localId)
        {
            var hero = HeroController.UnsafeInstance;
            if (hero == null || stitchSerial != stitch.Start.Serial ||
                (!InStitchStance(hero) && !earlyStitchReport.HasValue))
                return false;
        }
        return NumVec2.DistanceSquared(wind.Start.Position, stitch.Start.Position) <= 36f ||
            (network.EffectiveRules.CoopCrossSilk && GetCurrentLinkForPeer(stitch.PeerId) is var lnk &&
             lnk.Partner == wind.PeerId && lnk.LinkToken == stitch.Start.LinkToken && lnk.LinkToken != 0);
    }

    private bool IsGuardConnected(ComboShowData show, GameObject first, GameObject second)
    {
        if (!CoopInputHelper.HasClearLineOfSight(first.transform, EnemySceneHelper.SilkHand(second), second.transform))
            return false;
        if ((first.transform.position - second.transform.position).sqrMagnitude <= 36f) return true;
        return network.EffectiveRules.CoopCrossSilk && GetCurrentLinkForPeer(show.SecondPeer).Partner == show.FirstPeer;
    }

    private static bool InStitchStance(HeroController hero) =>
        hero.silkSpecialFSM?.ActiveStateName == "Parry Stance" && hero.cState.parrying && !hero.cState.parryAttack;

    private void StartLocalStitch(uint serial)
    {
        RestoreStitchStance();
        earlyStitchReport = null;
        stitchSerial = serial;
        stitchStarted = Time.time;
    }

    private void ExtendStitchStance(ComboEffect fx)
    {
        var room = SilkConnectApi.Room;
        var hero = HeroController.UnsafeInstance;
        if (room == null || hero == null || !room.TryGetLocalPlayerId(out ushort localId)) return;
        if (fx.Show.SecondPeer != localId || fx.Show.SecondCast != stitchSerial || heldStanceClip != null) return;
        if (!InStitchStance(hero)) return;

        var anim = hero.GetComponent<tk2dSpriteAnimator>();
        if (anim == null || anim.CurrentClip is not { name: "Parry Stance" or "Parry Stance Ground" } clip || anim.ClipFps <= 0f)
            return;
        float left = StormGuardRules.Window - (Time.time - Mathf.Min(fx.Started, stitchStarted));
        float frames = clip.frames.Length - anim.ClipTimeSeconds * anim.ClipFps;
        if (left <= 0f || frames <= 0f || frames / anim.ClipFps >= left) return;

        heldStanceClip = clip;
        heldStanceFps = anim.ClipFps;
        anim.ClipFps = frames / left;
    }

    private void RestoreStitchStance()
    {
        var clip = heldStanceClip;
        heldStanceClip = null;
        var hero = HeroController.UnsafeInstance;
        if (clip != null && hero != null && hero.TryGetComponent<tk2dSpriteAnimator>(out var anim) &&
            anim.CurrentClip == clip)
        {
            anim.ClipFps = heldStanceFps;
        }
    }

    private void EndStormGuard(ComboEffect fx)
    {
        var room = SilkConnectApi.Room;
        if (room != null && room.TryGetLocalPlayerId(out ushort localId) &&
            fx.Show.SecondPeer == localId && fx.Show.SecondCast == stitchSerial)
        {
            RestoreStitchStance();
            earlyStitchReport = null;
        }
        if (pendingStormHit?.Token == fx.Show.Token) SettleStormHit(cancel: true);
    }

    private void OnCrossStitchParried()
    {
        if (drivingStormGuardParry) return;
        var hero = HeroController.UnsafeInstance;
        var room = SilkConnectApi.Room;
        if (hero == null || room == null || !room.TryGetLocalPlayerId(out ushort localId)) return;
        if (stitchSerial == 0 || !IsComboReady() || Time.time - stitchStarted >= StormGuardRules.Window) return;

        for (int i = 0; i < effects.Count; i++)
        {
            var existing = effects[i];
            if (existing.Guard != null && existing.Show.SecondPeer == localId &&
                existing.Show.SecondCast == stitchSerial && existing.Show.Phase == ComboPhase.Burst)
                return;
        }

        var source = currentParryAttack;
        var enemy = EnemySceneHelper.ResolveMeleeEnemy(source);
        if (enemy == null)
        {
            PublishLocalComboInput(new ComboInputData(ComboAction.Cancel, stitchSerial, Time.unscaledTime,
                ToNum(EnemySceneHelper.SilkHand(hero.gameObject)), hero.cState.facingRight));
            RestoreStitchStance();
            stitchSerial = 0;
            return;
        }

        var point = (Vector2)EnemySceneHelper.SilkHand(hero.gameObject);
        if (source != null && source.TryGetComponent<Collider2D>(out var col)) point = col.ClosestPoint(point);
        string path = EnemySceneHelper.GetScenePath(enemy.transform);

        for (int i = 0; i < effects.Count; i++)
        {
            var fx = effects[i];
            if (fx.Guard == null || fx.Show.SecondPeer != localId || fx.Show.SecondCast != stitchSerial) continue;
            if (fx.Show.Phase == ComboPhase.Live)
            {
                network.SendStormGuardReportToServer(new CoopStormGuardReportMessage(
                    0, fx.Show.Token, stitchSerial, StormGuardSignal.Contact, point.x, point.y, path));
            }
            return;
        }

        earlyStitchReport = new CoopStormGuardReportMessage(
            0, 0, stitchSerial, StormGuardSignal.Contact, point.x, point.y, path);
    }

    private void OnStormGuardContactReactivated(DamageHero hit)
    {
        if (ReferenceEquals(stormBlockedContact, hit)) stormBlockedContact = null;
    }

    private bool TryStormGuard(
        HeroController hero,
        GameObject source,
        CollisionSide side,
        int amount,
        HazardType hazard,
        DamagePropertyFlags flags,
        bool audio)
    {
        if (replayingStormHit || hazard != HazardType.ENEMY || source == null || amount <= 0 ||
            (flags & DamagePropertyFlags.Self) != 0 || hero != HeroController.UnsafeInstance || !IsComboReady())
            return false;
        if (!source.TryGetComponent<DamageHero>(out var hit)) return false;

        float now = Time.unscaledTime;
        if (ReferenceEquals(hit, stormBlockedContact) && now < stormBlockedUntil) return true;
        if (pendingStormHit != null || localCasting != ComboAction.Storm) return false;

        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return false;

        for (int i = 0; i < effects.Count; i++)
        {
            var fx = effects[i];
            var show = fx.Show;
            if (fx.Guard == null || show.Phase != ComboPhase.Live || show.FirstPeer != localId ||
                show.FirstCast != localCastingSerial || Time.time - fx.Started >= StormGuardRules.Window ||
                !TryGetActor(show.SecondPeer, out var partner) || !IsGuardConnected(show, hero.gameObject, partner))
                continue;

            var enemy = EnemySceneHelper.ResolveMeleeEnemy(hit);
            if (hit.damageDealt != amount || !EnemySceneHelper.CanHurtHero(hero) ||
                EnemySceneHelper.ReadEnemyHit(hero, source, hit).Avoided || enemy == null)
                return false;

            var point = (Vector2)EnemySceneHelper.SilkHand(hero.gameObject);
            if (source.TryGetComponent<Collider2D>(out var blade)) point = blade.ClosestPoint(point);
            var report = new CoopStormGuardReportMessage(
                localId, show.Token, show.FirstCast, StormGuardSignal.Contact, point.x, point.y,
                EnemySceneHelper.GetScenePath(enemy.transform));

            if (network.IsServerRunning)
            {
                if (!AcceptServerStormGuardReport(report)) return false;
            }
            else
            {
                network.SendStormGuardReportToServer(report);
            }

            pendingStormHit = new PendingStormHit(
                show.Token, show.FirstCast, hero, hit, amount, flags, side, audio,
                room.CurrentScene, room.CurrentVisit, now);
            stormBlockedContact = hit;
            stormBlockedUntil = now + 0.12f;
            return true;
        }
        return false;
    }

    private void SettleStormHit(bool cancel)
    {
        if (pendingStormHit is not { } pending) return;
        if (!cancel && Time.unscaledTime - pending.At < 0.65f) return;
        pendingStormHit = null;

        var src = ReferenceEquals(stormBlockedContact, pending.Hit) && pending.Hit != null && pending.Hit.isActiveAndEnabled
            ? pending.Hit.gameObject : null;
        stormBlockedContact = null;

        var hero = pending.Hero;
        var room = SilkConnectApi.Room;
        if (hero == null || hero != HeroController.UnsafeInstance || room == null ||
            pending.Scene != room.CurrentScene || pending.Visit != room.CurrentVisit ||
            hero.cState.dead || hero.cState.hazardDeath || hero.cState.hazardRespawning ||
            hero.cState.transitioning || SilkConnectApi.Rescue?.IsLocalDown == true ||
            PlayerData.instance is not { health: > 0 })
            return;

        replayingStormHit = true;
        try
        {
            hero.TakeDamage(src != null ? src : hero.gameObject, pending.Side, pending.Amount,
                HazardType.ENEMY, pending.Flags, pending.Audio);
        }
        finally
        {
            replayingStormHit = false;
        }
    }

    private void OnClientStormGuardDenied(CoopStormGuardReportMessage denied)
    {
        if (pendingStormHit is { } p && p.Token == denied.Token && p.CastSerial == denied.Serial)
            SettleStormHit(cancel: true);
    }

    private void OnServerStormGuardReport(CoopStormGuardReportMessage report)
    {
        if (AcceptServerStormGuardReport(report) || report.Signal != StormGuardSignal.Contact) return;
        network.ServerSendStormGuardDenied(report.SenderId,
            new CoopStormGuardReportMessage(0, report.Token, report.Serial, StormGuardSignal.Denied, 0f, 0f, ""));
    }

    private bool AcceptServerStormGuardReport(CoopStormGuardReportMessage report)
    {
        for (int i = 0; i < effects.Count; i++)
        {
            var fx = effects[i];
            if (fx.Guard is not { } guard || fx.Show.Token != report.Token || fx.Pair is not { } pair) continue;
            var show = fx.Show;

            if (report.Signal == StormGuardSignal.Contact && show.Phase == ComboPhase.Burst &&
                show.Mask == 1 && show.FirstPeer == report.SenderId && show.FirstCast == report.Serial)
                return true;

            if (report.Signal == StormGuardSignal.Abort && show.SecondPeer == report.SenderId &&
                report.Serial == show.SecondCast && show.GuardBeat == StormGuardRules.Clash)
            {
                StopStormGuard(fx);
                return true;
            }

            if (!TryGetActor(show.FirstPeer, out var windObj) || !TryGetActor(show.SecondPeer, out var stitchObj))
                return false;

            if (report.Signal != StormGuardSignal.Contact)
            {
                if (Time.time - fx.Started >= StormGuardRules.BurstTime ||
                    StormGuardRules.Advance(show, report.Signal, report.SenderId, report.Serial,
                        new NumVec2(report.X, report.Y)) is not { } next)
                    return false;
                if (guard.Target != null) next = next.WithPhase(next.Phase, d: ToNum(GetGuardEnemyCenter(guard.Target)));
                BroadcastCombo(next, pair);
                return true;
            }

            float age = Time.time - fx.Started;
            if (pair.Cancelled || !(pair.A.Storming || pair.B.Storming) ||
                !IsGuardConnected(show, windObj, stitchObj) || show.Phase != ComboPhase.Live)
                return false;

            var pt = new Vector2(report.X, report.Y);
            var target = EnemySceneHelper.FindEnemy(report.EnemyPath, pt, maxFallbackDistance: 6f);
            if (target == null) return false;
            var centre = GetGuardEnemyCenter(target);
            if ((centre - pt).sqrMagnitude > 14f * 14f || !ClearGuardLine(pt, centre)) return false;

            if (StormGuardRules.Counter(show, report.SenderId, report.Serial, age, ToNum(pt), ToNum(centre)) is not { } result)
                return false;

            guard.Target = target;
            BroadcastCombo(result.WithPhase(ComboPhase.Burst,
                a: ToNum(EnemySceneHelper.SilkHand(windObj)),
                b: ToNum(EnemySceneHelper.SilkHand(stitchObj))), pair);
            log($"[coop-actions] storm-guard.counter token={show.Token} defender={show.SecondPeer} by={report.SenderId} enemy={target.name}");
            return true;
        }
        return false;
    }

    private static Vector2 GetGuardEnemyCenter(HealthManager enemy) =>
        enemy.TryGetComponent<Collider2D>(out var col) && col.isActiveAndEnabled
            ? (Vector2)col.bounds.center
            : (Vector2)enemy.transform.position;

    private void ApplyStormGuard(ComboEffect fx, ComboShowData show, float started)
    {
        var battle = fx.Guard!;
        var old = fx.Show;
        fx.Show = show;

        var room = SilkConnectApi.Room;
        ushort localId = room != null && room.TryGetLocalPlayerId(out ushort lid) ? lid : ushort.MaxValue;

        if (show.Phase == ComboPhase.Live)
        {
            fx.Started = started - show.C.X;
            battle.Opened = fx.Started;
            battle.Pivot = ToUnity(show.B);
            if (Time.time - fx.Started < StormGuardRules.Window) ExtendStitchStance(fx);
            return;
        }

        if (pendingStormHit is { } pending && pending.Token == show.Token &&
            pending.CastSerial == show.FirstCast && show.FirstPeer == localId)
        {
            var res = StormGuardRules.ShieldResult(show);
            if (res == true) pendingStormHit = null;
            else if (res == false) SettleStormHit(cancel: true);
        }

        if (show.SecondPeer == localId && show.SecondCast == stitchSerial && show.GuardBeat != StormGuardRules.Clash)
            RestoreStitchStance();

        if (show.Phase == ComboPhase.Stop)
        {
            battle.Closed = Time.time;
            return;
        }

        float now = Time.unscaledTime;
        if (old.Phase != ComboPhase.Burst || battle.Clashed == 0f)
        {
            fx.Started = started;
            battle.Clashed = now;
            battle.Pivot = ToUnity(show.B);
            battle.Contact = ToUnity(show.C);
            battle.Side = show.D.X >= show.B.X ? 1f : -1f;
            battle.Exit = new Vector2(show.D.X + battle.Side * 2.8f, show.B.Y);
        }
        if (show.GuardBeat >= StormGuardRules.Slash && battle.Slashed == 0f) battle.Slashed = now;
        if (show.GuardBeat >= StormGuardRules.Catch)
        {
            battle.Exit = ToUnity(show.C);
            if (battle.Caught == 0f) battle.Caught = started;
            if (show.GuardBeat > StormGuardRules.Catch) battle.Cut = started;
        }
    }

    private void StopStormGuard(ComboEffect fx)
    {
        if (fx.Show.Phase == ComboPhase.Stop) return;
        BroadcastCombo(fx.Show.WithPhase(ComboPhase.Stop, mask: 0, guardBeat: 0), fx.Pair);
    }

    private void DriveLocalStitch(ComboEffect fx, HeroController hero)
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return;
        var show = fx.Show;
        var battle = fx.Guard!;
        if (show.SecondPeer != localId || show.SecondCast != stitchSerial || !IsComboReady()) return;

        var skill = hero.silkSpecialFSM;
        if (skill == null) return;

        if (!battle.Responded)
        {
            battle.Responded = true;
            if (show.GuardBeat == StormGuardRules.Clash)
            {
                if (!InStitchStance(hero) || Time.time - stitchStarted >= StormGuardRules.Window)
                {
                    network.SendStormGuardReportToServer(new CoopStormGuardReportMessage(0, show.Token, stitchSerial, StormGuardSignal.Abort, 0f, 0f, ""));
                    return;
                }
                if (battle.Side > 0f) hero.FaceRight();
                else hero.FaceLeft();
                drivingStormGuardParry = true;
                try { skill.SendEvent("PARRIED"); }
                finally { drivingStormGuardParry = false; }
                if (skill.ActiveStateName != "Parry Clash")
                {
                    network.SendStormGuardReportToServer(new CoopStormGuardReportMessage(0, show.Token, stitchSerial, StormGuardSignal.Abort, 0f, 0f, ""));
                    return;
                }
                hero.cState.parrying = false;
                hero.cState.parryAttack = true;
                network.SendStormGuardReportToServer(new CoopStormGuardReportMessage(0, show.Token, stitchSerial, StormGuardSignal.Confirm, 0f, 0f, ""));
            }
            battle.Defended = true;
        }

        if (!battle.Defended) return;
        if (!battle.SentSlash && skill.ActiveStateName == "Parry Cross Slash")
        {
            battle.SentSlash = true;
            var pos = EnemySceneHelper.SilkHand(hero.gameObject);
            network.SendStormGuardReportToServer(new CoopStormGuardReportMessage(0, show.Token, stitchSerial, StormGuardSignal.Slash, pos.x, pos.y, ""));
        }
        if (!battle.SentCatch && skill.ActiveStateName == "Parry Catch")
        {
            battle.SentSlash = true;
            battle.SentCatch = true;
            FinishStitchTeleport(hero, ToUnity(show.D), battle.Side);
            var pos = EnemySceneHelper.SilkHand(hero.gameObject);
            network.SendStormGuardReportToServer(new CoopStormGuardReportMessage(0, show.Token, stitchSerial, StormGuardSignal.Catch, pos.x, pos.y, ""));
        }
    }

    private void FinishStitchTeleport(HeroController hero, Vector2 target, float side)
    {
        var body = CoopInputHelper.GetHeroBody(hero);
        if (body == null) return;
        var origin = body.position;
        if ((target.x - origin.x) * side <= 0f || Mathf.Abs(origin.y - target.y) > 4f) return;
        var end = new Vector2(target.x + side * 3.1f, origin.y);
        if (Mathf.Abs(end.x - origin.x) > 13.5f) return;
        if (!CoopInputHelper.HasClearLineOfSight(hero.transform, end)) return;

        var pos = hero.transform.position;
        pos.x = end.x;
        hero.transform.position = pos;
        body.position = end;
        if (side > 0f) hero.FaceLeft();
        else hero.FaceRight();
        body.linearVelocity = Vector2.right * (side * 6.45f);
        Physics2D.SyncTransforms();
    }

    private void StrikeStormGuard(ComboEffect fx)
    {
        var guard = fx.Guard!;
        var show = fx.Show;
        if (guard.Done || show.GuardBeat < StormGuardRules.Catch || show.GuardBeat >= StormGuardRules.Final) return;
        int damage = StormGuardRules.NextDamage(show.GuardBeat, Time.time - guard.Caught);
        if (damage == 0) return;

        var target = guard.Target;
        if (target == null || !target.isActiveAndEnabled || target.isDead || target.hp <= 0 || target.IsInvincible)
        {
            guard.Done = true;
            return;
        }
        var point = GetGuardEnemyCenter(target);
        if ((point - ToUnity(show.D)).sqrMagnitude > 16f || !ClearGuardLine(guard.Contact, point))
        {
            guard.Done = true;
            return;
        }
        if (!ApplyAuthoritativeComboHit(target, target, damage, guard.Pivot.x, show.SecondPeer))
        {
            guard.Done = true;
            return;
        }
        BroadcastCombo(show.WithPhase(ComboPhase.Burst, guardBeat: (byte)(show.GuardBeat + 1), d: ToNum(point)), fx.Pair);
        log($"[coop-actions] storm-guard.slash token={show.Token} beat={show.GuardBeat + 1} damage={damage} enemy={target.name}");
    }

    private bool TickStormGuard(ComboEffect fx, GameObject caster, GameObject defender, bool isHost)
    {
        var guard = fx.Guard!;
        var show = fx.Show;
        float time = Time.time;
        float now = Time.unscaledTime;
        var room = SilkConnectApi.Room;
        ushort localId = room != null && room.TryGetLocalPlayerId(out ushort lid) ? lid : ushort.MaxValue;

        if (show.Phase == ComboPhase.Live)
        {
            if (time - fx.Started >= StormGuardRules.Window || !IsGuardConnected(show, caster, defender) ||
                (fx.Pair is { } pair && (pair.Cancelled || !(pair.A.Storming || pair.B.Storming))))
            {
                if (isHost) StopStormGuard(fx);
                else
                {
                    if (show.SecondPeer == localId && show.SecondCast == stitchSerial) RestoreStitchStance();
                    fx.View.Clear();
                    return time - fx.Started < StormGuardRules.Window + 0.3f;
                }
            }
            else if (show.SecondPeer == localId && show.SecondCast == stitchSerial)
            {
                if (earlyStitchReport is { } early && early.Serial == stitchSerial)
                {
                    earlyStitchReport = null;
                    network.SendStormGuardReportToServer(new CoopStormGuardReportMessage(
                        0, show.Token, early.Serial, early.Signal, early.X, early.Y, early.EnemyPath));
                }
                else
                {
                    ExtendStitchStance(fx);
                }
            }
        }

        if (fx.Show.Phase == ComboPhase.Burst)
        {
            if (time - fx.Started > StormGuardRules.BurstTime || (guard.Caught > 0f && time - guard.Caught > 0.72f))
                return false;
            if (isHost && fx.Show.GuardBeat == StormGuardRules.Clash && now - guard.Clashed > 0.55f)
            {
                StopStormGuard(fx);
                return false;
            }
            if (HeroController.UnsafeInstance is { } hero) DriveLocalStitch(fx, hero);
            if (isHost) StrikeStormGuard(fx);
        }

        show = fx.Show;
        if (show.Phase == ComboPhase.Stop && (guard.Clashed != 0f || time - guard.Closed >= 0.25f)) return false;

        bool burst = show.Phase == ComboPhase.Burst;
        var pivot = burst ? guard.Pivot : (Vector2)EnemySceneHelper.SilkHand(defender);
        float side = burst ? guard.Side : -Mathf.Sign(defender.transform.localScale.x);
        float clash = burst ? Mathf.Max(0f, now - guard.Clashed) : -1f;
        fx.View.DrawStormGuard(caster, defender, new StormGuardPose(
            EnemySceneHelper.SilkHand(caster), pivot, guard.Contact, guard.Exit, ToUnity(show.D),
            side, time - guard.Opened, clash,
            guard.Slashed == 0f ? -1f : now - guard.Slashed,
            guard.Caught == 0f ? -1f : time - guard.Caught,
            guard.Cut == 0f ? -1f : time - guard.Cut,
            burst ? clash : (guard.Closed == 0f ? -1f : time - guard.Closed),
            show.Mask == 1, Mathf.Max(0, show.GuardBeat - StormGuardRules.Catch)));
        return true;
    }

    // ======================= Rune Surge (万象归墟) =======================

    private bool IsRuneOpen(ComboCastRecord wind, ComboCastRecord rage)
    {
        if (NumVec2.DistanceSquared(wind.Start.Position, rage.Start.Position) <= 36f) return true;
        return network.EffectiveRules.CoopCrossSilk && GetCurrentLinkForPeer(rage.PeerId) is var lnk &&
            lnk.Partner == wind.PeerId && lnk.LinkToken == rage.Start.LinkToken && lnk.LinkToken != 0;
    }

    private void StartLocalRuneCast(uint serial)
    {
        localRuneCasts.Add(new LocalRuneCast(serial, Time.time));
    }

    private void MarkLatestRuneCastStarted()
    {
        if (localRuneCasts.Count > 0)
            localRuneCasts[^1].StartedSpawning = true;
    }

    private void RecordLocalRuneBlast(DamageEnemies damager)
    {
        if (localRuneCasts.Count == 0) return;
        var cast = localRuneCasts[^1];
        if (cast.Points.Count >= RuneSurgeRules.MaxPoints) return;
        int id = damager.GetInstanceID();
        if (!cast.SeenDamagers.Add(id)) return;
        float elapsed = Mathf.Clamp(Time.time - cast.Started, 0f, RuneSurgeRules.Wait - 0.05f);
        var pos = damager.TryGetComponent<Collider2D>(out var col) ? (Vector2)col.bounds.center : (Vector2)damager.transform.position;
        cast.Points.Add(new RunePointData(ToNum(pos), elapsed));
        cast.StartedSpawning = true;
    }

    private void CollectLocalRuneCasts(HeroController hero, bool playing)
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return;

        for (int i = localRuneCasts.Count - 1; i >= 0; i--)
        {
            var cast = localRuneCasts[i];
            float elapsed = Time.time - cast.Started;
            ComboEffect? combo = null;
            for (int e = 0; e < effects.Count; e++)
            {
                if (effects[e].Rune != null && effects[e].Show.SecondPeer == localId && effects[e].Show.SecondCast == cast.Serial)
                {
                    combo = effects[e];
                    break;
                }
            }

            string? fsmState = hero.silkSpecialFSM?.ActiveStateName;
            if (!playing || elapsed >= RuneSurgeRules.Wait || combo?.Show.Phase == ComboPhase.Burst ||
                (combo == null && elapsed > 2f) ||
                (!cast.StartedSpawning && elapsed > 0.1f && fsmState is "Idle" or "Cancel All" or "Cancel Frame"))
            {
                localRuneCasts.RemoveAt(i);
                if (combo?.Show.Phase == ComboPhase.Live || (!cast.StartedSpawning && combo == null))
                {
                    PublishLocalComboInput(new ComboInputData(ComboAction.Cancel, cast.Serial, Time.unscaledTime,
                        ToNum(EnemySceneHelper.SilkHand(hero.gameObject)), hero.cState.facingRight));
                }
                continue;
            }

            if (combo == null || cast.Sent >= cast.Points.Count) continue;
            var pts = cast.Points.ToArray();
            if (network.IsServerRunning)
                OnServerRuneBlastReport(new CoopRuneBlastReportMessage(localId, combo.Show.Token, cast.Serial, pts));
            else
                network.SendRuneBlastReportToServer(new CoopRuneBlastReportMessage(0, combo.Show.Token, cast.Serial, pts));
            cast.Sent = cast.Points.Count;
        }
    }

    private void OnServerRuneBlastReport(CoopRuneBlastReportMessage report)
    {
        for (int i = 0; i < effects.Count; i++)
        {
            var fx = effects[i];
            var show = fx.Show;
            if (fx.Rune == null || show.Token != report.Token || show.Phase != ComboPhase.Live ||
                show.SecondPeer != report.SenderId || show.SecondCast != report.Serial || fx.Pair is not { Cancelled: false })
                continue;

            float elapsed = Time.time - fx.Started;
            if (elapsed >= RuneSurgeRules.Wait || !RuneSurgeRules.Extends(show.Runes, report.Points)) return;
            for (int p = 0; p < report.Points.Length; p++)
                if (NumVec2.DistanceSquared(report.Points[p].Point, show.B) > 32f * 32f) return;

            BroadcastCombo(show.WithPhase(ComboPhase.Live, c: new NumVec2(elapsed, 0f), runes: report.Points), fx.Pair);
            return;
        }
    }

    private static void ApplyRunes(ComboEffect fx, ComboShowData show, float started)
    {
        var battle = fx.Rune!;
        bool burst = show.Phase == ComboPhase.Burst;
        var points = show.Runes ?? Array.Empty<RunePointData>();
        if (burst && (fx.Show.Phase != ComboPhase.Burst || battle.Lights.Length == 0))
            fx.Started = started - show.C.Y;

        if (burst || points.Length != battle.Lights.Length)
        {
            float offset = burst ? RuneSurgeRules.AngleOffset(points, show.A) : 0f;
            battle.Lights = new RuneLight[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                battle.Lights[i] = new RuneLight(
                    ToUnity(points[i].Point),
                    points[i].At * 60f,
                    burst ? offset + i * 2f * Mathf.PI / points.Length : 0f);
            }
            battle.Received = Time.time;
        }
        battle.WindEnded |= show.Mask == 1;
        fx.Show = show;
    }

    private bool TickRunes(ComboEffect fx, GameObject windObj, GameObject casterObj, bool isHost)
    {
        var battle = fx.Rune!;
        var show = fx.Show;
        float elapsed = Time.time - fx.Started;
        if (elapsed >= show.Duration) return false;

        if (isHost && fx.Pair is { } pair && !battle.Released)
        {
            if (pair.Cancelled)
            {
                BroadcastCombo(show.WithPhase(ComboPhase.Stop), null);
                return true;
            }
            var storm = pair.A.Start.Action == ComboAction.Storm ? pair.A : pair.B;
            if (storm.State == ComboAction.StormEnd && show.Mask == 0 && show.Phase == ComboPhase.Live)
            {
                show = show.WithPhase(ComboPhase.Live, mask: 1, a: storm.End, c: new NumVec2(elapsed, 0f));
                BroadcastCombo(show, pair);
            }
            if (show.Phase == ComboPhase.Live && RuneSurgeRules.CanRecall(show.Runes, elapsed) &&
                Time.time - battle.Received >= 0.0999f)
            {
                battle.Candidates = show.Runes;
                battle.GatheredAt = Time.unscaledTime;
                var eye = show.Mask == 1 ? show.A : ToNum(EnemySceneHelper.SilkHand(windObj));
                var picked = RuneSurgeRules.Select(battle.Candidates!, eye);
                if (picked.Length == 0)
                {
                    BroadcastCombo(show.WithPhase(ComboPhase.Stop), null);
                    return true;
                }
                show = show.WithPhase(ComboPhase.Burst, a: eye, c: new NumVec2(elapsed, 0f),
                    duration: RuneSurgeRules.Duration, runes: picked);
                BroadcastCombo(show, pair);
                log($"[coop-actions] rune-surge.burst token={show.Token} runes={picked.Length} damage={RuneSurgeRules.Damage(picked.Length)}");
                elapsed = 0f;
            }
        }

        bool burst = show.Phase == ComboPhase.Burst;
        var centre = burst || show.Mask == 1 ? ToUnity(show.A) : (Vector2)EnemySceneHelper.SilkHand(windObj);
        float frame = 60f * (burst ? show.C.X + elapsed : elapsed);
        float age = burst ? 60f * elapsed : -1f;
        var (radius, angle) = RuneSurgeRules.Motion(age);

        if (burst && age >= RuneSurgeRules.Vent)
        {
            if (!battle.Released)
            {
                battle.Released = true;
                if (age - RuneSurgeRules.Vent < 8f) TryCameraShake();
            }
            if (isHost && battle.Wave.Advance(age, radius))
                StrikeRuneWave(centre, radius, RuneSurgeRules.Damage(battle.Lights.Length), battle.Wave, show.SecondPeer);
        }

        if (!battle.WindEnded)
        {
            bool casting = StillCastingStorm(show.FirstPeer);
            if (casting) battle.SawWind = true;
            if ((!casting && battle.SawWind) ||
                (fx.Pair is { } active && !active.A.Storming && !active.B.Storming))
                battle.WindEnded = true;
        }

        fx.View.DrawRuneSurge(windObj, new RunePose(
            centre, EnemySceneHelper.SilkHand(casterObj), frame, age, radius, angle,
            !battle.WindEnded,
            burst ? Array.Empty<RuneLight>() : battle.Lights,
            burst ? battle.Lights : Array.Empty<RuneLight>()));
        return true;
    }

    private void StrikeRuneWave(Vector2 centre, float radius, int damage, RuneWaveTracker wave, ushort contributorId)
    {
        if (damage <= 0) return;
        FindComboShapes(centre, centre, radius);
        comboTargets.Clear();
        for (int i = 0; i < comboShapes.Count; i++)
        {
            var shape = comboShapes[i];
            if (!TryResolveComboEnemy(shape, out var part, out var enemy)) continue;
            var pt = shape.ClosestPoint(centre);
            var path = pt - centre;
            float sq = path.sqrMagnitude;
            if (sq > radius * radius) continue;
            float mag = Mathf.Sqrt(sq);
            if (mag > 0.001f && LanceClear(centre, path / mag, mag) + 0.001f < mag) continue;
            if (!comboTargets.TryGetValue(enemy, out var found) || sq < (found.Point - centre).sqrMagnitude)
                comboTargets[enemy] = (part, pt);
        }
        comboShapes.Clear();

        foreach (var kv in comboTargets)
        {
            if (kv.Key == null || kv.Key.isDead || kv.Key.hp <= 0 || kv.Value.Part == null || kv.Value.Part.IsInvincible)
                continue;
            if (!wave.TryEnter(kv.Key.GetInstanceID())) continue;
            ApplyAuthoritativeComboHit(kv.Value.Part, kv.Key, damage, centre.x, contributorId);
        }
        comboTargets.Clear();
    }

    // ======================= Double Stitch (双面绣) =======================

    private void OnPaleNailsStateEntered(HeroController hero, FsmState state)
    {
        float now = Time.unscaledTime;
        localNailsPending = false;
        localCasting = ComboAction.Silk;
        localCastingSerial = NextCastSerial();

        bool found = false;
        byte idx = 0;
        var actions = state.Actions;
        if (actions != null)
        {
            for (int i = 0; i < actions.Length; i++)
            {
                if (actions[i] is not SpawnObjectFromGlobalPool spawn) continue;
                idx++;
                var nail = spawn.storeObject?.Value;
                if (nail == null || !nail.TryGetComponent<Rigidbody2D>(out var body)) continue;
                var damagerTransform = nail.transform.Find("Enemy Damager");
                if (damagerTransform == null || !damagerTransform.TryGetComponent<DamageEnemies>(out var blade)) continue;
                localPaleBlades.RemoveAll(b => b.Blade == blade);
                localPaleBlades.Add(new LocalPaleBlade(blade, body, localCastingSerial, idx, now + DoubleStitchRules.Lifetime));
                found = true;
            }
        }

        PublishLocalComboInput(new ComboInputData(
            ComboAction.Silk, localCastingSerial, now,
            ToNum(EnemySceneHelper.SilkHand(hero.gameObject)), hero.cState.facingRight,
            flavor: found ? ComboSkillFlavor.Nails : ComboSkillFlavor.None,
            linkToken: GetLocalLinkToken()));
    }

    private void OnLocalPaleNailHitEnemy(DamageEnemies attack, HealthManager part, HitInstance hit)
    {
        var room = SilkConnectApi.Room;
        if (room == null || !IsComboReady()) return;

        for (int i = localPaleBlades.Count - 1; i >= 0; i--)
        {
            var blade = localPaleBlades[i];
            if (blade.Blade != attack || blade.Body == null || Time.unscaledTime > blade.Until) continue;

            var bounds = attack.TryGetComponent<Collider2D>(out var col) && col.isActiveAndEnabled
                ? col.bounds : new UnityEngine.Bounds(blade.Body.position, Vector3.zero);
            var primary = SilkConnectApi.Combat?.ResolvePrimaryEnemy(part.GetComponent<Collider2D>()) ?? part;
            var hitPoint = part.TryGetComponent<Collider2D>(out var enemyCol)
                ? enemyCol.ClosestPoint(bounds.center) : (Vector2)part.transform.position;

            var flight = blade.Body.linearVelocity;
            if (flight.sqrMagnitude < 0.01f)
            {
                var moved = blade.Body.position - blade.LastPos;
                if (moved.sqrMagnitude >= 0.0004f) flight = moved;
                else if (blade.LastFlightDir.sqrMagnitude >= 0.01f) flight = blade.LastFlightDir;
                else flight = -(Vector2)blade.Body.transform.right;
            }
            if (flight.sqrMagnitude < 0.01f) continue;
            flight.Normalize();

            string path = EnemySceneHelper.GetScenePath(primary.transform);
            if (string.IsNullOrEmpty(path)) continue;

            localPaleBlades.RemoveAt(i);
            var contactData = new NailContactData(blade.Serial, blade.Index, ToNum(hitPoint), ToNum(flight), path);
            if (network.IsServerRunning && room.TryGetLocalPlayerId(out ushort localId))
                OnServerPaleNailContact(new CoopPaleNailContactMessage(localId, room.CurrentScene, contactData));
            else
                network.SendPaleNailContactToServer(new CoopPaleNailContactMessage(0, room.CurrentScene, contactData));
            break;
        }
    }

    private void TickPaleNails(bool playing, float now)
    {
        for (int i = localPaleBlades.Count - 1; i >= 0; i--)
        {
            var b = localPaleBlades[i];
            if (!playing || b.Body == null || !b.Body.gameObject.activeInHierarchy || now > b.Until)
            {
                localPaleBlades.RemoveAt(i);
                continue;
            }
            var curPos = b.Body.position;
            var delta = curPos - b.LastPos;
            if (delta.sqrMagnitude >= 0.0004f)
            {
                b.LastFlightDir = delta.normalized;
                b.LastPos = curPos;
            }
        }
    }

    private void OnServerPaleNailContact(CoopPaleNailContactMessage msg)
    {
        var pt = ToUnity(msg.Contact.Point);
        var enemy = EnemySceneHelper.FindEnemy(msg.Contact.EnemyPath, pt, maxFallbackDistance: 5f);
        if (enemy == null || !enemy.TryGetComponent<Collider2D>(out var col) || !col.isActiveAndEnabled) return;

        var target = new LanceContact(enemy, enemy, col.ClosestPoint(pt), 0f, col);
        var centre = ToNum(col.bounds.center);
        NumVec2? Eye(ComboCastRecord wind)
        {
            if (!TryGetActor(wind.PeerId, out var actor) || !StillCastingStorm(wind.PeerId)) return null;
            var origin = (Vector2)EnemySceneHelper.SilkHand(actor);
            return ClearGuardLine(origin, pt) ? ToNum(origin) : null;
        }

        if (engine.PairNail(msg.SenderId, msg.Scene, msg.Contact, Time.unscaledTime, centre, ResolveComboLink, Eye) is not { } pair)
            return;

        var show = new ComboShowData(
            engine.NextToken(), NextComboRevision(), ComboForm.DoubleStitch, ComboPhase.Live, 0,
            msg.SenderId, pair.B.PeerId, msg.Contact.Serial, pair.B.Start.Serial,
            pair.Entry, msg.Contact.Point, msg.Contact.Direction, centre,
            DoubleStitchRules.Radius, DoubleStitchRules.Delay,
            stitchIndex: msg.Contact.Index, stitchTarget: enemy.GetInstanceID());
        StopReplacedWebs(show);
        BroadcastCombo(show, pair, nail: target);
        log($"[coop-actions] combo.begin form=DoubleStitch token={show.Token} peers=({show.FirstPeer},{show.SecondPeer}) index={show.StitchIndex} enemy={enemy.name}");
    }

    private void FinishDoubleStitch(ComboEffect fx, ComboPairRecord pair, GameObject caster, float age)
    {
        var show = fx.Show;
        var target = fx.NailTarget;
        var wind = (Vector2)EnemySceneHelper.SilkHand(caster);
        var pt = ToUnity(show.B);
        int stitchDamage = DoubleStitchRules.Damage(show.StitchIndex);
        if (IsLiveTarget(target) && StillCastingStorm(show.SecondPeer) &&
            DoubleStitchRules.CanHit(pair, age, (target.Shape.ClosestPoint(pt) - pt).sqrMagnitude) &&
            ClearGuardLine(wind, pt) &&
            ApplyAuthoritativeComboHit(target.Part, target.Enemy, stitchDamage, wind.x, show.FirstPeer))
        {
            BroadcastCombo(show.WithPhase(ComboPhase.Burst, duration: DoubleStitchRules.Fade), null);
            log($"[coop-actions] double-stitch.burst token={show.Token} index={show.StitchIndex} damage={stitchDamage} enemy={target.Enemy.name}");
        }
        else
        {
            BroadcastCombo(show.WithPhase(ComboPhase.Stop), null);
        }
    }

    private void ClearStormGuardState()
    {
        RestoreStitchStance();
        earlyStitchReport = null;
        stitchSerial = 0;
        stormBlockedContact = null;
        currentParryAttack = null;
        SettleStormHit(cancel: true);
    }

    private void ClearRuneAndNailState()
    {
        localRuneCasts.Clear();
        localPaleBlades.Clear();
    }
}

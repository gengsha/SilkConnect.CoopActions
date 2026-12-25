// Phase 3 Core Runtime Controller for all 8 remaining 2-player Silk Combos:
// Twin Storm / Storm Corridor (+ Storm Echo), Pierce, Spiral Lance, Storm Guard, Rune Surge,
// Double Stitch, Silk Web, and Sever (Twin Cocoon delivered in Phase 2; Crosscut excluded).
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.SilkCombo.cs, CoopSave.ComboCasts.cs, CoopSave.StormEcho.cs
// Copyright (c) JadeWithinInk & SSMP contributors. Adapted for SilkConnect's combat authority.

using System;
using System.Collections.Generic;
using GlobalEnums;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;
using NumVec2 = System.Numerics.Vector2;

namespace SilkConnect.CoopActions.Runtime;

internal sealed partial class SilkComboController : IDisposable
{
    private static SilkComboController? active;

    private sealed class ComboEffect
    {
        internal ComboShowData Show;
        internal readonly ComboPairRecord? Pair;
        internal readonly SilkComboVisual View = new();
        internal readonly StormMotionTracker? Storm;
        internal readonly StormVisibilityHelper? Visibility;
        internal readonly PierceSpinTracker? Spin;
        internal LanceAttackState? Lance;
        internal LanceContact NailTarget;
        internal readonly GuardBattleState? Guard;
        internal readonly RuneBattleState? Rune;
        internal float Started;
        internal float NextHit;
        internal float GrewAt;
        internal bool Hit;

        internal ComboEffect(ComboShowData show, float started, ComboPairRecord? pair)
        {
            Show = show;
            Pair = pair;
            Started = started;
            Storm = show.LiveStorm ? new StormMotionTracker(started, show.Radius) : null;
            Visibility = show.LiveStorm ? new StormVisibilityHelper() : null;
            Spin = pair.HasValue && show.Form == ComboForm.Pierce ? new PierceSpinTracker() : null;
            Guard = show.Form == ComboForm.StormGuard ? new GuardBattleState() : null;
            Rune = show.Form == ComboForm.RuneSurge ? new RuneBattleState() : null;
            GrewAt = pair is { } p ? Mathf.Max(p.A.At, p.B.At) : float.NegativeInfinity;
        }

        internal bool Includes(ushort peerId) => Show.Includes(peerId);
    }

    private sealed class ThrownSpearState
    {
        internal ComboInputData Input;
        internal readonly Collider2D Blade;
        internal int Peak;

        internal ThrownSpearState(ComboInputData input, Collider2D blade)
        {
            Input = input;
            Blade = blade;
        }
    }

    private sealed class EchoMark
    {
        internal readonly NumVec2 Centre;
        internal readonly float EndedAt;
        internal readonly StormEchoUse Use = new();
        internal StormEchoVisual? View;

        internal EchoMark(NumVec2 centre, float endedAt)
        {
            Centre = centre;
            EndedAt = endedAt;
        }
    }

    private sealed class EchoCue
    {
        internal readonly StormEchoVisual View = new();
        internal float? Antic;
        internal float? Ready;
    }

    private readonly CoopActionsNetwork network;
    private readonly CrossSilkController crossSilk;
    private readonly AssistHealController aidController;
    private readonly Action<string> log;
    private readonly Harmony harmony = new("org.silkconnect.coopactions.silkcombo");

    private readonly SilkComboEngine engine = new();
    private readonly List<ComboEffect> effects = new(12);
    private readonly Dictionary<uint, uint> comboRevisions = new();
    private readonly Dictionary<(ushort Peer, uint Serial), EchoMark> echoes = new();
    private readonly List<(ushort Peer, uint Serial)> oldEchoes = new(8);
    private readonly Dictionary<ushort, EchoCue> echoCues = new();
    private StormEchoClock echoClock = new();

    private TimeManager.TimeControlInstance? echoSlow;
    private float echoSlowReleaseAt;

    private uint nextCastSerial;
    private uint nextComboRevision;
    private string? lastLocalClip;
    private ComboAction? localCasting;
    private uint localCastingSerial;
    private bool localNailsPending;
    private ThrownSpearState? localSpear;
    private Vector2 localDartLast;
    private SilkComboVisual? piercePreview;
    private Vector2 pierceEntry;
    private GameObject? pierceCaster;
    private Vector2 pierceStorm;
    private float pierceBegan;
    private bool pierceBoostChecked;
    private Rigidbody2D? dartBoostBody;
    private float dartOrigSpeed, dartBoostSpeed;

    private float? stormWindup;
    private float? echoAntic;
    private bool echoThrow;

    internal SilkComboController(
        CoopActionsNetwork network,
        CrossSilkController crossSilk,
        AssistHealController aidController,
        GuardAndParryController guardController,
        Action<string> log)
    {
        this.network = network;
        this.crossSilk = crossSilk;
        this.aidController = aidController;
        this.log = log;
        active = this;

        network.ServerComboInputReceived += OnServerComboInput;
        network.ServerStormGuardReportReceived += OnServerStormGuardReport;
        network.ServerRuneBlastReportReceived += OnServerRuneBlastReport;
        network.ServerPaleNailContactReceived += OnServerPaleNailContact;
        network.ServerPeerLeft += OnServerPeerLeft;
        network.ComboShowReceived += OnClientComboShow;
        network.StormEchoNoticeReceived += OnClientStormEchoNotice;
        network.StormContactReceived += OnClientStormContact;
        network.ClientStormGuardDeniedReceived += OnClientStormGuardDenied;

        aidController.SilkSpecialStateAfter += OnSilkSpecialStateAfter;
        crossSilk.IsSuppressedByWeb = HasActiveWeb;
        guardController.RegisterStormGuardHook(TryStormGuard, OnStormGuardContactReactivated);

        var checkParry = AccessTools.Method(typeof(HeroController), "CheckParry", new[] { typeof(DamageHero) });
        if (checkParry != null)
        {
            harmony.Patch(checkParry,
                prefix: new HarmonyMethod(typeof(SilkComboController), nameof(BeforeHeroCheckParry)),
                postfix: new HarmonyMethod(typeof(SilkComboController), nameof(AfterHeroCheckParry)));
        }

        var takeDamage = AccessTools.Method(typeof(HeroController), nameof(HeroController.TakeDamage),
            new[]
            {
                typeof(GameObject), typeof(CollisionSide), typeof(int),
                typeof(HazardType), typeof(DamagePropertyFlags), typeof(bool)
            });
        if (takeDamage != null)
        {
            harmony.Patch(takeDamage,
                prefix: new HarmonyMethod(typeof(SilkComboController), nameof(BeforeHeroTakeDamageForParry)),
                postfix: new HarmonyMethod(typeof(SilkComboController), nameof(AfterHeroTakeDamageForParry)));
        }

        var dmgEnable = AccessTools.Method(typeof(DamageEnemies), "OnEnable");
        if (dmgEnable != null)
        {
            harmony.Patch(dmgEnable,
                postfix: new HarmonyMethod(typeof(SilkComboController), nameof(AfterDamageEnemiesEnable)));
        }

        var hmHit = AccessTools.Method(typeof(HealthManager), nameof(HealthManager.Hit), new[] { typeof(HitInstance) });
        if (hmHit != null)
        {
            harmony.Patch(hmHit,
                prefix: new HarmonyMethod(typeof(SilkComboController), nameof(BeforeHealthManagerHitForNails))
                {
                    priority = Priority.First
                });
        }
    }

    internal int ActiveComboCount => effects.Count;
    internal bool HasHeldStitchStance => heldStanceClip != null;

    internal bool HasActiveWeb(ushort a, ushort b)
    {
        for (int i = 0; i < effects.Count; i++)
        {
            var s = effects[i].Show;
            if (s.Form == ComboForm.Web && s.Includes(a) && s.Includes(b)) return true;
        }
        return false;
    }

    private bool IsComboReady() =>
        network.IsActive && network.EffectiveRules.CoopSilkCombos &&
        CoopInputHelper.IsGameplayActive(HeroController.UnsafeInstance);

    private static NumVec2 ToNum(Vector2 v) => new(v.x, v.y);
    private static Vector2 ToUnity(NumVec2 p) => new(p.X, p.Y);

    internal void Tick(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, bool enabled, bool crossSilkEnabled, float now)
    {
        if (echoSlow != null && (!enabled || now >= echoSlowReleaseAt))
            ReleaseEchoSlow();

        if (!enabled)
        {
            if (effects.Count > 0 || localCasting.HasValue || echoes.Count > 0) Clear();
            return;
        }

        bool isHost = network.IsServerRunning;
        bool playing = IsComboReady();

        if (isHost) PublishServerEchoes(now);
        else engine.ReleaseStorms(StillCastingStorm);

        ObserveLocalHeroClip(hero, playing);
        TickLocalCasts(hero, playing);
        SettleStormHit(cancel: false);
        TickPaleNails(playing, now);

        if (!playing)
        {
            stormWindup = null;
            echoAntic = null;
        }

        if (isHost)
        {
            while (engine.Match(now, crossSilkEnabled, ResolveComboLink, StillCastingStorm,
                IsLanceOpen, IsGuardOpen, IsRuneOpen, ResolveEchoLink) is { } pair)
            {
                BeginCombo(pair);
            }
            while (engine.TakeLinkedWeb(GetCurrentLinkForPeer) is { } web)
            {
                if (crossSilkEnabled) BeginLinkedWeb(web);
            }
        }

        DrawStormEchoes(hero, peers, now);
        CollectLocalRuneCasts(hero, playing);

        for (int i = effects.Count - 1; i >= 0; i--)
        {
            var fx = effects[i];
            var show = fx.Show;

            if (!TryGetActor(show.FirstPeer, out var firstObj) || !TryGetActor(show.SecondPeer, out var secondObj) ||
                (show.LiveStorm && (engine.Superseded(show.FirstPeer, show.FirstCast) ||
                    (!show.FromEcho && engine.Superseded(show.SecondPeer, show.SecondCast)))) ||
                (!crossSilkEnabled && show.Form is ComboForm.Web or ComboForm.Sever) ||
                (show.LinkedWeb && isHost && !MatchesCurrentLink(show.FirstPeer, show.SecondPeer, show.SecondCast)))
            {
                if (isHost && fx.Guard == null) BroadcastCombo(show.WithPhase(ComboPhase.Stop), fx.Pair);
                else
                {
                    if (isHost && fx.Guard != null) StopStormGuard(fx);
                    RemoveCombo(i);
                }
                continue;
            }

            if (fx.Guard != null)
            {
                if (!TickStormGuard(fx, firstObj, secondObj, isHost)) RemoveCombo(i);
                continue;
            }
            if (fx.Rune != null)
            {
                if (!TickRunes(fx, firstObj, secondObj, isHost)) RemoveCombo(i);
                continue;
            }

            float age = Time.time - fx.Started;
            if (isHost && show.Form == ComboForm.DoubleStitch && show.Phase == ComboPhase.Live &&
                fx.Pair is { } stitch && (age >= DoubleStitchRules.Delay || !stitch.B.Storming || stitch.Cancelled))
            {
                FinishDoubleStitch(fx, stitch, secondObj, age);
                continue;
            }

            if (age >= show.Duration)
            {
                RemoveCombo(i);
                continue;
            }

            if (show.Form == ComboForm.Lance)
            {
                TickLance(fx, firstObj, secondObj, age, i, isHost);
                continue;
            }

            var a = ToUnity(show.A);
            var b = ToUnity(show.B);
            if (show.Phase == ComboPhase.Live && show.Form is not (ComboForm.Pierce or ComboForm.DoubleStitch) &&
                !(show.LiveStorm && show.Mask != 0))
            {
                a = EnemySceneHelper.SilkHand(firstObj);
                if (!show.FromEcho || !show.LiveStorm) b = EnemySceneHelper.SilkHand(secondObj);
            }

            if (isHost && show.Form == ComboForm.Web)
            {
                if (fx.Pair is { Cancelled: true })
                {
                    BroadcastCombo(show.WithPhase(ComboPhase.Stop), fx.Pair);
                    continue;
                }
                webHitsBuffer.Clear();
                StrikeCombo(show.Form, a, b, show.Radius, 10, show.Token, show.FirstPeer);
                for (int w = 0; w < webHitsBuffer.Count; w++)
                    BroadcastCombo(show.WithWebHit(ToNum(webHitsBuffer[w]), age), fx.Pair);
            }
            else if (isHost && fx.Pair is { } activePair && show.Phase == ComboPhase.Live &&
                !TickComboHit(fx, activePair, a, b, age, now))
            {
                continue;
            }

            if (fx.Storm is { } motion)
                fx.Visibility!.ApplyStorm(firstObj, secondObj, motion.Opacity(Time.time), show.Form == ComboForm.Corridor, show.FromEcho);

            var carrier = show.Form == ComboForm.Pierce ? (Vector2)EnemySceneHelper.SilkHand(firstObj) : default;
            if (isHost && fx.Spin is { } spin && age < PierceSpinTracker.Window)
            {
                StrikeCombo(ComboForm.Pierce, carrier, carrier, PierceSpinTracker.Radius + PierceSpinTracker.Margin,
                    0, show.Token, show.FirstPeer, spin: spin, spinAge: age, right: b.x >= a.x);
            }

            fx.View.Draw(fx.Show, a, b, ToUnity(show.C), ToUnity(fx.Show.D), Time.time - fx.Started, fx.Storm, carrier);
            if (show.Form == ComboForm.Pierce) fx.View.SetRiftVisibility(firstObj, secondObj, age);
        }
    }

    private void ObserveLocalHeroClip(HeroController hero, bool playing)
    {
        var anim = hero.GetComponent<tk2dSpriteAnimator>();
        string? clip = anim?.CurrentClip?.name;
        if (clip == lastLocalClip) return;
        lastLocalClip = clip;
        if (string.IsNullOrEmpty(clip)) return;

        OnLocalClipChanged(hero, clip!, playing);
    }

    private void OnLocalClipChanged(HeroController hero, string clip, bool playing)
    {
        TrackEchoWindup(clip, playing);

        ComboAction? next = clip switch
        {
            "AirSphere Attack" or "AirSphere Refresh" => ComboAction.Storm,
            "Silk Charge" or "Silk Charge Zap" => ComboAction.Dart,
            "NeedleThrow Throwing" or "Parry Stance" or "Parry Stance Ground" or
                "Silk Bomb Antic" or "Silk Bomb Antic Q" or "Silk Boss Needle Cast" => ComboAction.Silk,
            "Dash" or "Air Dash" => ComboAction.Dash,
            _ => null
        };

        if (next == localCasting) return;

        if (localSpear != null)
        {
            if (clip is "NeedleThrow Out" or "NeedleThrow Thread" or "NeedleThrow Burst") return;
            if (playing) SampleLocalSpear(localSpear, close: true);
        }

        if (localCasting == ComboAction.Storm)
        {
            FinishLocalCast(hero, clip is "AirSphere End" or "AirSphere Dissipate"
                ? ComboAction.StormEnd : ComboAction.Cancel);
        }
        else if (localCasting == ComboAction.Dart)
        {
            FinishLocalCast(hero, clip is "Silk Charge Recover" or "Silk Charge Recover Zap" or "Silk Charge End"
                ? ComboAction.DartEnd : ComboAction.Cancel);
        }
        else if (localCasting == ComboAction.Silk && localCastingSerial != 0 &&
            localCastingSerial == stitchSerial && clip != "Parry Clash" &&
            !hero.cState.parryAttack &&
            hero.silkSpecialFSM?.ActiveStateName is not ("Parry Clash" or "Parry Cross Slash" or "Parry Catch"))
        {
            FinishLocalCast(hero, ComboAction.Cancel);
        }
        else
        {
            ClearLocalCastState();
        }

        if (!next.HasValue || !playing) return;
        var action = next.Value;

        if (clip is "Parry Stance" or "Parry Stance Ground" or "Silk Bomb Antic" or "Silk Bomb Antic Q")
        {
            localCasting = action;
            localCastingSerial = NextCastSerial();
            bool isRage = clip is "Silk Bomb Antic" or "Silk Bomb Antic Q";
            if (isRage) StartLocalRuneCast(localCastingSerial);
            else StartLocalStitch(localCastingSerial);

            uint linkTok = GetLocalLinkToken();
            var input = new ComboInputData(
                action, localCastingSerial, Time.unscaledTime,
                ToNum(EnemySceneHelper.SilkHand(hero.gameObject)), hero.cState.facingRight,
                flavor: isRage ? ComboSkillFlavor.Rage : ComboSkillFlavor.Stitch,
                linkToken: linkTok);
            PublishLocalComboInput(input);
            return;
        }

        if (clip == "NeedleThrow Throwing" &&
            FindLanceDamager(hero.gameObject)?.GetComponent<Collider2D>() is { } blade)
        {
            localCasting = action;
            localCastingSerial = NextCastSerial();
            var input = new ComboInputData(
                action, localCastingSerial, Time.unscaledTime,
                ToNum(EnemySceneHelper.SilkHand(hero.gameObject)), hero.cState.facingRight,
                flavor: ComboSkillFlavor.Spear,
                linkToken: GetLocalLinkToken(),
                echoDelay: CurrentEchoDelay(throwing: true));
            localSpear = new ThrownSpearState(input, blade);
            return;
        }

        if (clip == "Silk Boss Needle Cast" &&
            hero.silkSpecialFSM?.ActiveStateName is "BossNeedle Antic" or "BossNeedle Cast")
        {
            localCasting = action;
            localNailsPending = true;
            return;
        }

        if (action == ComboAction.Dash && (!network.EffectiveRules.CoopCrossSilk || !crossSilk.IsJoined))
            return;

        if (action == ComboAction.Dart)
            localDartLast = EnemySceneHelper.SilkHand(hero.gameObject);

        localCastingSerial = NextCastSerial();
        localCasting = action;
        var baseInput = new ComboInputData(
            action, localCastingSerial, Time.unscaledTime,
            ToNum(EnemySceneHelper.SilkHand(hero.gameObject)), hero.cState.facingRight,
            linkToken: action is ComboAction.Storm or ComboAction.Dart or ComboAction.Silk ? GetLocalLinkToken() : 0u,
            echoDelay: action == ComboAction.Dart
                ? CurrentEchoDelay(throwing: false)
                : action == ComboAction.Storm ? CurrentStormWindupDelay() : null);
        PublishLocalComboInput(baseInput);
    }

    private void OnSilkSpecialStateAfter(FsmState state)
    {
        if (state == null || !IsComboReady()) return;
        var hero = HeroController.UnsafeInstance;
        if (hero == null || hero.silkSpecialFSM == null || !ReferenceEquals(state.Fsm, hero.silkSpecialFSM.Fsm)) return;

        if (state.Name == "Extend" && localCasting == ComboAction.Storm && localCastingSerial != 0)
        {
            PublishLocalComboInput(new ComboInputData(
                ComboAction.Extend, localCastingSerial, Time.unscaledTime,
                ToNum(EnemySceneHelper.SilkHand(hero.gameObject)), hero.cState.facingRight));
            return;
        }

        if (state.Name == "BossNeedle Cast")
        {
            OnPaleNailsStateEntered(hero, state);
            return;
        }

        if (state.Name == "Build Enemy Array")
        {
            MarkLatestRuneCastStarted();
            return;
        }

        if (state.Name == "Parry Clash")
        {
            OnCrossStitchParried();
        }
    }

    private void TrackEchoWindup(string clip, bool playing)
    {
        if (clip == "AirSphere Antic")
        {
            if (playing && !stormWindup.HasValue) stormWindup = Time.unscaledTime;
        }
        else if (clip is not ("AirSphere Attack" or "AirSphere Refresh"))
        {
            stormWindup = null;
        }

        if (clip is "Silk Charge Antic" or "Silk Charge Antic Zap" or "NeedleThrow AnticG" or "NeedleThrow AnticA")
        {
            bool throwing = clip is "NeedleThrow AnticG" or "NeedleThrow AnticA";
            if (!CurrentEchoDelay(throwing).HasValue)
                echoAntic = playing ? Time.unscaledTime : null;
            echoThrow = throwing;
        }
        else if (clip is not ("Silk Charge" or "Silk Charge Zap" or "NeedleThrow Throwing" or
            "NeedleThrow Out" or "NeedleThrow Thread" or "NeedleThrow Burst"))
        {
            echoAntic = null;
        }
    }

    private float? CurrentEchoDelay(bool throwing)
    {
        if (echoThrow != throwing || !echoAntic.HasValue) return null;
        float d = Time.unscaledTime - echoAntic.Value;
        return d >= 0f && d <= SilkComboEngine.EchoGrace ? d : null;
    }

    private float? CurrentStormWindupDelay()
    {
        if (!stormWindup.HasValue) return null;
        float d = Time.unscaledTime - stormWindup.Value;
        return d >= 0f && d <= SilkComboEngine.EchoGrace ? d : null;
    }

    private void SampleLocalSpear(ThrownSpearState spear, bool close)
    {
        var input = spear.Input;
        int elapsed = Mathf.RoundToInt((Time.unscaledTime - input.Time) * 1000f);
        var prior = input.SpearSamples ?? Array.Empty<int>();
        close |= elapsed < 0 || elapsed >= SpearFlightRules.MaxMillis;

        if (!close && spear.Blade != null && spear.Blade.isActiveAndEnabled)
        {
            var bounds = spear.Blade.bounds;
            float dist = input.FacingRight ? bounds.max.x - input.Position.X : input.Position.X - bounds.min.x;
            int reach = Mathf.RoundToInt(dist * 1000f);
            if (reach > SpearFlightRules.ReachMm(spear.Peak) && reach <= SpearFlightRules.MaxReach)
            {
                if (spear.Peak == 0)
                    input = new ComboInputData(input.Action, input.Serial, input.Time,
                        new NumVec2(input.Position.X, bounds.center.y), input.FacingRight,
                        input.Flavor, input.LinkToken, input.EchoDelay, input.SpearSamples);
                spear.Peak = SpearFlightRules.Pack(elapsed, reach);
                if (prior.Length > 0 && reach - SpearFlightRules.ReachMm(prior[^1]) < 1000) return;
                close = prior.Length == SpearFlightRules.MaxSamples - 1;
            }
            else if (reach == SpearFlightRules.ReachMm(spear.Peak)) return;
            else close = true;
        }
        else if (!close && spear.Peak == 0) return;
        else close = true;

        if (close) localSpear = null;
        if (spear.Peak != 0)
        {
            var list = new List<int>(prior.Length + 2);
            list.AddRange(prior);
            if (list.Count == 0 || list[^1] != spear.Peak) list.Add(spear.Peak);
            if (close) list.Add(0);
            var samples = list.ToArray();
            spear.Input = input = new ComboInputData(input.Action, input.Serial, input.Time, input.Position,
                input.FacingRight, input.Flavor, input.LinkToken, input.EchoDelay, samples);
        }
        if (input.SpearSamples is { Length: > 0 })
            PublishLocalComboInput(input);
    }

    private void TickLocalCasts(HeroController hero, bool playing)
    {
        if (localSpear == null && !localNailsPending && localCasting is not (ComboAction.Storm or ComboAction.Dart))
            return;

        if (!playing)
        {
            FinishLocalCast(hero, ComboAction.Cancel);
            return;
        }

        if (localSpear is { } spear)
        {
            SampleLocalSpear(spear, close: false);
            return;
        }

        string? state = hero.silkSpecialFSM?.ActiveStateName;
        if (localNailsPending)
        {
            if (state is "BossNeedle Cast" or "BossNeedle Recover")
            {
                localNailsPending = false;
                localCastingSerial = NextCastSerial();
                PublishLocalComboInput(new ComboInputData(
                    ComboAction.Silk, localCastingSerial, Time.unscaledTime,
                    ToNum(EnemySceneHelper.SilkHand(hero.gameObject)), hero.cState.facingRight,
                    linkToken: GetLocalLinkToken()));
            }
            return;
        }

        if (hero.cState.recoiling || hero.IsStunned || state is "Cancel All" or "Idle")
        {
            FinishLocalCast(hero, ComboAction.Cancel);
            return;
        }

        if (localCasting != ComboAction.Dart) return;
        if (state is "Can Wallslide" or "Silk Charge Wall" or "Silk Charge End")
        {
            FinishLocalCast(hero, ComboAction.DartEnd);
            return;
        }

        var current = (Vector2)EnemySceneHelper.SilkHand(hero.gameObject);
        var previous = localDartLast;
        localDartLast = current;
        if (state is not ("Silk Charge Start" or "Silk Charge")) return;

        if (piercePreview == null)
        {
            if (!CrossedLiveOrEchoStorm(hero, previous, current, out pierceEntry, out pierceCaster, out pierceStorm))
                return;
            pierceBegan = Time.time;
            piercePreview = new SilkComboVisual();
        }
        if (pierceCaster == null)
        {
            piercePreview.Clear();
            return;
        }
        piercePreview.DrawPierceTrail(hero.gameObject, pierceCaster, pierceEntry, current, pierceStorm, Time.time - pierceBegan);

        if (state != "Silk Charge" || pierceBoostChecked) return;
        var body = CoopInputHelper.GetHeroBody(hero);
        if (body == null) return;
        var speed = body.linearVelocity;
        if (!(speed.x * (current.x - pierceEntry.x) > 0f)) return;
        pierceBoostChecked = true;

        var anim = hero.GetComponent<tk2dSpriteAnimator>();
        if (anim == null || anim.CurrentClip == null || anim.CurrentClip.frames.Length == 0 || anim.ClipFps <= 0f) return;
        float boosted = speed.x + Mathf.Clamp(speed.x * 0.25f, -12f, 12f);
        float remaining = anim.CurrentClip.frames.Length / anim.ClipFps - anim.ClipTimeSeconds;
        float reach = Mathf.Abs(boosted) * Mathf.Max(Time.fixedDeltaTime, remaining) + 0.05f;
        if (!CoopInputHelper.HasClearLineOfSight(hero.transform, current + Vector2.right * (Mathf.Sign(boosted) * reach)))
            return;

        dartBoostBody = body;
        dartOrigSpeed = speed.x;
        dartBoostSpeed = boosted;
        dartBoostBody.linearVelocity = new Vector2(boosted, speed.y);
    }

    private bool CrossedLiveOrEchoStorm(
        HeroController hero, Vector2 start, Vector2 current,
        out Vector2 entry, out GameObject caster, out Vector2 eye)
    {
        entry = default;
        caster = null!;
        eye = default;

        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return false;

        var peers = new List<SilkPeerSnapshot>(8);
        room.GetSameScenePeers(peers);

        float nearest = float.PositiveInfinity;
        bool bestLinked = false;
        EchoMark? chosenEcho = null;
        bool isHost = network.IsServerRunning;
        Vector2 foundEntry = default;
        Vector2 foundEye = default;
        GameObject? foundCaster = null;

        void Consider(ushort id, GameObject actor, Vector2 origin, EchoMark? mark)
        {
            if (!SilkComboEngine.ThroughStorm(ToNum(start), ToNum(current), ToNum(origin), out var hit)) return;
            var rel = ResolveComboLink(localId, id);
            if (rel == ComboLink.Blocked) return;
            bool paired = rel == ComboLink.Linked;
            float distSq = (ToUnity(hit) - start).sqrMagnitude;
            if (bestLinked && !paired) return;
            if (bestLinked == paired && distSq >= nearest) return;
            nearest = distSq;
            foundEntry = ToUnity(hit);
            foundEye = origin;
            foundCaster = actor;
            chosenEcho = mark;
            bestLinked = paired;
        }

        for (int i = 0; i < peers.Count; i++)
        {
            ushort id = peers[i].PlayerId;
            if (!network.IsPeerInteractive(id) || !engine.CanEnterStorm(id, isHost)) continue;
            var actor = CoopInputHelper.GetRemotePlayerBody(id);
            if (actor == null || !IsStormClip(actor.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name))
                continue;
            Consider(id, actor, EnemySceneHelper.SilkHand(actor), null);
        }

        float now = Time.unscaledTime;
        float? windupStart = CurrentEchoDelay(false) is { } d ? now - d : null;
        foreach (var kv in echoes)
        {
            if (kv.Key.Peer == localId || kv.Value.Use.Spent || now < kv.Value.EndedAt ||
                now >= SilkComboEngine.EchoUntil(kv.Value.EndedAt, windupStart))
                continue;
            var actor = CoopInputHelper.GetRemotePlayerBody(kv.Key.Peer);
            if (actor != null) Consider(kv.Key.Peer, actor, ToUnity(kv.Value.Centre), kv.Value);
        }

        entry = foundEntry;
        eye = foundEye;
        caster = foundCaster!;
        chosenEcho?.Use.Preview(Time.time);
        return foundCaster != null;
    }

    private void FinishLocalCast(HeroController hero, ComboAction result)
    {
        if (localCasting == ComboAction.Dart && result == ComboAction.Cancel)
        {
            foreach (var mark in echoes.Values) mark.Use.CancelPreview();
        }
        uint serial = localCastingSerial;
        ClearLocalCastState();
        if (serial != 0)
        {
            PublishLocalComboInput(new ComboInputData(
                result, serial, Time.unscaledTime,
                ToNum(EnemySceneHelper.SilkHand(hero.gameObject)), hero.cState.facingRight));
        }
    }

    private void ClearLocalCastState()
    {
        localCasting = null;
        localCastingSerial = 0;
        localNailsPending = false;
        localSpear = null;
        piercePreview?.Clear();
        piercePreview = null;
        pierceCaster = null;
        pierceBoostChecked = false;
        if (dartBoostBody != null)
        {
            var vel = dartBoostBody.linearVelocity;
            if (Mathf.Approximately(vel.x, dartBoostSpeed))
                dartBoostBody.linearVelocity = new Vector2(dartOrigSpeed, vel.y);
        }
        dartBoostBody = null;
    }

    private void PublishLocalComboInput(ComboInputData input)
    {
        var room = SilkConnectApi.Room;
        if (room == null || string.IsNullOrEmpty(room.CurrentScene)) return;
        if (network.IsServerRunning && network.IsActive && network.EffectiveRules.CoopSilkCombos &&
            room.TryGetLocalPlayerId(out ushort localId))
        {
            OnServerComboInput(new CoopComboInputMessage(localId, room.CurrentScene, input));
            return;
        }
        network.SendComboInput(new CoopComboInputMessage(0, room.CurrentScene, input));
    }

    private void OnServerComboInput(CoopComboInputMessage msg)
    {
        float now = Time.unscaledTime;
        var link = GetCurrentLinkForPeer(msg.SenderId);
        if (!engine.Accept(msg.SenderId, msg.Scene, msg.Input, now, link.Partner, link.LinkToken))
            return;
        if (msg.Input.Action is ComboAction.Storm or ComboAction.StormEnd or ComboAction.Extend &&
            DiscardPriorEchoes(msg.SenderId))
        {
            network.ServerBroadcastStormEcho(new CoopStormEchoNoticeMessage(msg.SenderId, msg.Input.Serial, opening: true, 0f, 0f));
        }
    }

    private void OnServerPeerLeft(ushort peerId)
    {
        ForgetPeer(peerId);
    }

    private void PublishServerEchoes(float now)
    {
        var list = engine.Casts;
        for (int i = 0; i < list.Count; i++)
        {
            var cast = list[i];
            if (cast.State != ComboAction.StormEnd || cast.Used) continue;
            float age = now - cast.ChangedAt;
            if (age < 0f || age >= 1f) continue;
            var key = (cast.PeerId, cast.Start.Serial);
            if (echoes.ContainsKey(key)) continue;
            var notice = new CoopStormEchoNoticeMessage(cast.PeerId, cast.Start.Serial, opening: false, cast.End.X, cast.End.Y);
            network.ServerBroadcastStormEcho(notice);
        }
    }

    private void OnClientStormEchoNotice(CoopStormEchoNoticeMessage notice)
    {
        if (!network.EffectiveRules.CoopSilkCombos) return;
        var key = (notice.OwnerId, notice.Serial);
        if (engine.Superseded(notice.OwnerId, notice.Serial) || echoes.ContainsKey(key)) return;
        if (engine.NoteStorm(notice.OwnerId, notice.Serial)) DiscardPriorEchoes(notice.OwnerId);
        if (notice.Opening) return;
        echoes[key] = new EchoMark(new NumVec2(notice.X, notice.Y), Time.unscaledTime);
    }

    private bool DiscardPriorEchoes(ushort ownerId)
    {
        bool changed = false;
        foreach (var kv in echoes)
        {
            if (kv.Key.Peer != ownerId || kv.Value.Use.Spent || !engine.Superseded(ownerId, kv.Key.Serial)) continue;
            kv.Value.Use.Discard();
            kv.Value.View?.Hide();
            changed = true;
        }
        return changed;
    }

    private void TakeEcho(ComboShowData show)
    {
        if (show.FromEcho)
        {
            var key = (show.SecondPeer, show.SecondCast);
            if (!echoes.TryGetValue(key, out var mark))
            {
                mark = new EchoMark(default, Time.unscaledTime);
                mark.Use.Discard();
                echoes[key] = mark;
            }
            if (show.Phase == ComboPhase.Stop) mark.Use.Discard();
            else mark.Use.Consume(Time.time);
        }
        else if (show.Phase == ComboPhase.Live && !show.LinkedWeb && !show.WebImpact)
        {
            if (echoes.TryGetValue((show.FirstPeer, show.FirstCast), out var first)) first.Use.Discard();
            if (echoes.TryGetValue((show.SecondPeer, show.SecondCast), out var second)) second.Use.Discard();
        }
    }

    private void DrawStormEchoes(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, float now)
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return;

        GameObject? nearest = null;
        float bestSq = float.PositiveInfinity;
        bool localAntic = hero.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name == "AirSphere Antic" ||
            (echoCues.TryGetValue(localId, out var ownCue) && ownCue.Antic.HasValue);

        for (int i = 0; i < peers.Count; i++)
        {
            ushort id = peers[i].PlayerId;
            var actor = CoopInputHelper.GetRemotePlayerBody(id);
            if (actor == null || !network.IsPeerInteractive(id))
            {
                if (echoCues.Remove(id, out var stale)) stale.View.Clear();
                continue;
            }
            DrawEchoCue(id, actor, hero.gameObject, now, isLocal: false);
            if (!localAntic) continue;
            float distSq = (actor.transform.position - hero.transform.position).sqrMagnitude;
            if (distSq < bestSq && CoopInputHelper.HasClearLineOfSight(hero.transform, EnemySceneHelper.SilkHand(actor), actor.transform))
            {
                nearest = actor;
                bestSq = distSq;
            }
        }
        if (localAntic) DrawEchoCue(localId, hero.gameObject, nearest, now, isLocal: true);

        oldEchoes.Clear();
        foreach (var kv in echoes)
        {
            var mark = kv.Value;
            float age = now - mark.EndedAt;
            if (age > 1.6f || !TryGetActor(kv.Key.Peer, out var owner))
            {
                oldEchoes.Add(kv.Key);
                continue;
            }
            var fold = mark.Use.FoldedAt(Time.time);
            if (fold is { } taken && Time.time - taken >= 0.16f)
            {
                mark.View?.Hide();
                continue;
            }

            float? start = kv.Key.Peer == localId ? null : (CurrentEchoDelay(echoThrow) is { } d ? now - d : null);
            if (kv.Key.Peer != localId && stormWindup is { } sw && now - sw >= 0f && now - sw < SilkComboEngine.EchoGrace)
                start = sw;
            foreach (var cueKv in echoCues)
            {
                if (cueKv.Key == kv.Key.Peer || cueKv.Value.Ready is not { } ready ||
                    ready >= mark.EndedAt + SilkComboEngine.EchoDuration || now - ready >= SilkComboEngine.EchoGrace)
                    continue;
                if (!start.HasValue || ready > start.Value) start = ready;
            }
            bool primed = start.HasValue && start.Value < mark.EndedAt + SilkComboEngine.EchoDuration;
            float until = SilkComboEngine.EchoUntil(mark.EndedAt, primed ? start : null);
            var point = new Vector3(mark.Centre.X, mark.Centre.Y, owner.transform.position.z);
            mark.View ??= new StormEchoVisual();
            mark.View.DrawEcho(point, age, until - now, primed, fold is { } at ? Time.time - at : -1f);
        }

        for (int i = 0; i < oldEchoes.Count; i++)
        {
            if (echoes.Remove(oldEchoes[i], out var dead)) dead.View?.Clear();
        }
        oldEchoes.Clear();
    }

    private void DrawEchoCue(ushort peerId, GameObject caster, GameObject? target, float now, bool isLocal)
    {
        var anim = caster.GetComponent<tk2dSpriteAnimator>();
        string? clip = anim?.CurrentClip?.name;
        bool storm = clip == "AirSphere Antic";
        bool windup = !isLocal && clip is "AirSphere Antic" or "Silk Charge Antic" or "Silk Charge Antic Zap" or
            "NeedleThrow AnticG" or "NeedleThrow AnticA";
        if (!echoCues.TryGetValue(peerId, out var cue))
        {
            if (!storm && !windup) return;
            echoCues[peerId] = cue = new EchoCue();
        }
        if (windup && anim != null) cue.Ready ??= now - anim.ClipTimeSeconds;
        else if (!IsStormClip(clip) && clip is not ("Silk Charge" or "Silk Charge Zap" or
            "NeedleThrow Throwing" or "NeedleThrow Out" or "NeedleThrow Thread" or "NeedleThrow Burst"))
            cue.Ready = null;

        if (storm && anim != null) cue.Antic ??= now - anim.ClipTimeSeconds;
        if (!cue.Antic.HasValue) return;
        float fraction = (now - cue.Antic.Value) * 3f;
        if (target == null || fraction >= 1f || (!storm && !IsStormClip(clip)) ||
            (caster.transform.position - target.transform.position).sqrMagnitude > 19f * 19f ||
            !CoopInputHelper.HasClearLineOfSight(caster.transform, EnemySceneHelper.SilkHand(target), target.transform))
        {
            if (!storm) cue.Antic = null;
            cue.View.Hide();
            return;
        }
        var a = EnemySceneHelper.SilkHand(caster);
        var b = EnemySceneHelper.SilkHand(target);
        float sign = Mathf.Sign(b.x - a.x);
        cue.View.DrawAntic(a + Vector3.right * (0.49f * sign), b - Vector3.right * (0.56f * sign), fraction);
    }

    private void ShowEchoBeat(ComboShowData show, float age)
    {
        float left = StormEchoClock.Remaining(show, age);
        if (left <= 0f || echoSlow != null || !IsComboReady()) return;
        try
        {
            echoSlowReleaseAt = Time.unscaledTime + left;
            echoSlow = TimeManager.CreateTimeControl(0.35f, TimeManager.TimeControlInstance.Type.MinValue);
        }
        catch { echoSlow = null; }
    }

    private void ReleaseEchoSlow()
    {
        try { echoSlow?.Release(); }
        catch { }
        echoSlow = null;
    }

    private void BeginCombo(ComboPairRecord pair)
    {
        var a = pair.A;
        var b = pair.B;
        if ((pair.Form == ComboForm.Pierce && b.Start.Action == ComboAction.Dart) ||
            (pair.Form == ComboForm.Lance && b.Start.Action == ComboAction.Silk) ||
            (pair.Form is ComboForm.StormGuard or ComboForm.RuneSurge && b.Start.Action == ComboAction.Storm))
        {
            (a, b) = (b, a);
        }

        var (radius, duration) = pair.Form switch
        {
            ComboForm.Web => (SilkComboEngine.WebRadius, SilkComboEngine.WebDuration),
            ComboForm.Storm => (StormMotionTracker.VortexRadius, 2.0f),
            ComboForm.Corridor => (1.65f, 2.0f),
            ComboForm.Pierce => (0.85f, SilkComboVisual.RiftDuration),
            ComboForm.Lance => (SpiralLanceRules.Radius, SpiralLanceRules.Lifetime),
            ComboForm.StormGuard => (SilkComboEngine.StormRadius, StormGuardRules.Window),
            ComboForm.RuneSurge => (RuneSurgeRules.Range, RuneSurgeRules.Wait),
            ComboForm.Sever => (0.55f, 0.42f),
            _ => (1.45f, 2.0f)
        };

        byte mask = 0;
        var posA = a.Start.Position;
        var posB = b.Start.Position;
        NumVec2 posC = default, posD = default;
        LanceAttackState? lance = null;
        LanceStateData lanceState = default;

        if (pair.Form == ComboForm.Web && (a.Start.IsNails || b.Start.IsNails)) mask = 2;
        if (pair.Form == ComboForm.RuneSurge)
        {
            bool ended = a.State == ComboAction.StormEnd;
            posA = ended ? a.End : a.Start.Position;
            mask = ended ? (byte)1 : (byte)0;
            posC = new NumVec2(Mathf.Max(0f, Time.unscaledTime - b.At), 0f);
        }
        else if (pair.Form == ComboForm.StormGuard)
        {
            posC = new NumVec2(Mathf.Max(0f, Time.unscaledTime - b.At), 0f);
        }
        else if (pair.Form == ComboForm.Lance)
        {
            posB = pair.Eye;
            lance = BeginLance(posA, posB, pair.Entry, out posC, out posD, out lanceState);
            if (lance == null) return;
        }
        else if (pair.Form == ComboForm.Pierce)
        {
            posA = pair.Entry;
            posB = a.End;
            posC = pair.Eye;
        }
        if (pair.EchoTwin) posB = b.End;

        uint token = engine.NextToken();
        bool fromEcho = pair.EchoTwin || (pair.Form is ComboForm.Pierce or ComboForm.Lance && b.State == ComboAction.StormEnd);
        var show = new ComboShowData(
            token, NextComboRevision(), pair.Form, ComboPhase.Live, mask,
            a.PeerId, b.PeerId, a.Start.Serial, b.Start.Serial,
            posA, posB, posC, posD, radius, duration,
            fromEcho: fromEcho, echoBeat: false, lance: lanceState);

        if (show.CanResonate && echoClock.Grant(show, Time.unscaledTime))
            show = show.WithPhase(show.Phase, echoBeat: true);

        StopReplacedWebs(show);
        BroadcastCombo(show, pair, lance);
        log($"[coop-actions] combo.begin form={show.Form} token={show.Token} peers=({show.FirstPeer},{show.SecondPeer}) echo={show.FromEcho}");
    }

    private void BeginLinkedWeb(ComboShowData web)
    {
        if (!TryGetActor(web.FirstPeer, out var first) || !TryGetActor(web.SecondPeer, out var second)) return;
        uint token = web.Token;
        for (int i = 0; i < effects.Count; i++)
        {
            var s = effects[i].Show;
            if (s.LinkedWeb && s.Includes(web.FirstPeer) && s.Includes(web.SecondPeer) && s.SecondCast == web.SecondCast)
            {
                token = s.Token;
                break;
            }
        }
        var live = new ComboShowData(
            token, NextComboRevision(), ComboForm.Web, ComboPhase.Live, 1,
            web.FirstPeer, web.SecondPeer, web.FirstCast, web.SecondCast,
            ToNum(EnemySceneHelper.SilkHand(first)), ToNum(EnemySceneHelper.SilkHand(second)),
            default, default, web.Radius, web.Duration);
        BroadcastCombo(live, null);
        log($"[coop-actions] combo.begin form=Web token={live.Token} peers=({live.FirstPeer},{live.SecondPeer}) linked=True");
    }

    private void StopReplacedWebs(ComboShowData incoming)
    {
        for (int i = effects.Count - 1; i >= 0; i--)
        {
            var prior = effects[i].Show;
            if (incoming.SupersedesWeb(prior))
                BroadcastCombo(prior.WithPhase(ComboPhase.Stop), null);
        }
    }

    private void BroadcastCombo(ComboShowData show, ComboPairRecord? pair, LanceAttackState? lance = null, LanceContact nail = default)
    {
        var stamped = show.WithRevision(NextComboRevision());
        ApplyCombo(stamped, Time.time, pair, lance, nail);
        network.ServerBroadcastComboShow(stamped);
    }

    private void OnClientComboShow(ComboShowData show)
    {
        if (!network.EffectiveRules.CoopSilkCombos) return;
        if (show.Form is ComboForm.Web or ComboForm.Sever && !network.EffectiveRules.CoopCrossSilk) return;
        if (comboRevisions.TryGetValue(show.Token, out uint last) && last >= show.Revision) return;
        comboRevisions[show.Token] = show.Revision;
        if (comboRevisions.Count > 128) comboRevisions.Clear();

        if (show.LiveStorm && (engine.Superseded(show.FirstPeer, show.FirstCast) ||
            (!show.FromEcho && engine.Superseded(show.SecondPeer, show.SecondCast))))
            return;

        engine.ObserveStormUse(show, StillCastingStorm);
        if (show.LiveStorm)
        {
            DiscardPriorEchoes(show.FirstPeer);
            if (!show.FromEcho) DiscardPriorEchoes(show.SecondPeer);
        }

        ApplyCombo(show, Time.time, null);
    }

    private void OnClientStormContact(CoopStormContactMessage contact)
    {
        for (int i = 0; i < effects.Count; i++)
        {
            if (effects[i].Show.Token != contact.Token || effects[i].Storm == null) continue;
            effects[i].View.StormBeat(new Vector2(contact.X, contact.Y));
            break;
        }
    }

    private void ApplyCombo(ComboShowData show, float started, ComboPairRecord? pair,
        LanceAttackState? lance = null, LanceContact nail = default)
    {
        if (show.FromEcho) TakeEcho(show);
        bool impact = show.WebImpact;
        if (impact)
        {
            started -= show.D.Y;
            if (Time.time - started >= show.Duration) return;
        }
        if (show.Form == ComboForm.Lance && show.Phase == ComboPhase.Live)
        {
            started -= show.Lance.Age;
            if (Time.time - started >= show.Duration) return;
        }
        if (show.Form == ComboForm.RuneSurge && show.Phase == ComboPhase.Live)
        {
            started -= show.C.X;
            if (Time.time - started >= show.Duration) return;
        }

        for (int i = effects.Count - 1; i >= 0; i--)
        {
            var prior = effects[i];
            if (prior.Show.Token == show.Token && show.Form == ComboForm.Pierce &&
                prior.Show.Form == ComboForm.Pierce && show.Phase != ComboPhase.Stop)
            {
                if (show.ReplacesPierceTrail(prior.Show)) prior.Show = show;
                return;
            }
            if (prior.Show.Token == show.Token && (prior.Rune != null || show.Form == ComboForm.RuneSurge))
            {
                if (show.Phase == ComboPhase.Stop) RemoveCombo(i);
                else ApplyRunes(prior, show, started);
                return;
            }
            if (show is { Form: ComboForm.DoubleStitch, Phase: ComboPhase.Burst, StitchIndex: 3 } &&
                prior.Show is { Form: ComboForm.DoubleStitch, Phase: ComboPhase.Burst, StitchIndex: < 3 } &&
                prior.Show.FirstPeer == show.FirstPeer && prior.Show.FirstCast == show.FirstCast &&
                prior.Show.StitchTarget == show.StitchTarget)
            {
                prior.View.CutDoubleStitch();
            }
            if (prior.Show.Token == show.Token && (prior.Guard != null || show.Form == ComboForm.StormGuard))
            {
                if (StormGuardRules.Follows(prior.Show, show)) ApplyStormGuard(prior, show, started);
                return;
            }
            if (prior.Show.Token == show.Token && show.Phase == ComboPhase.Live && prior.Show.Phase == ComboPhase.Live)
            {
                if (show.Form == ComboForm.Lance)
                {
                    UpdateLance(prior, show);
                    return;
                }
                if (show.Form == ComboForm.Web)
                {
                    if (impact) prior.View.WebHit(ToUnity(show.C));
                    prior.Show = show;
                    prior.Started = started;
                    return;
                }
                prior.Show = show;
                if (prior.Storm != null)
                {
                    prior.Storm.Refresh(started, show.Radius, show.Mask != 0);
                    prior.Started = started;
                }
                return;
            }
            if (prior.Show.Token == show.Token || show.ReplacesPierceTrail(prior.Show) ||
                show.SupersedesWeb(prior.Show) ||
                (show.Form == ComboForm.Web && show.Phase == ComboPhase.Live &&
                 prior.Show.Form == ComboForm.Web && prior.Includes(show.FirstPeer) && prior.Includes(show.SecondPeer)))
            {
                RemoveCombo(i);
            }
        }

        if (show.Phase == ComboPhase.Stop) return;
        if (!TryGetActor(show.FirstPeer, out _) || !TryGetActor(show.SecondPeer, out _)) return;

        var effect = new ComboEffect(show, started, pair) { Lance = lance, NailTarget = nail };
        effects.Add(effect);
        if (!show.FromEcho) TakeEcho(show);
        if (show.EchoBeat) ShowEchoBeat(show, show.Lance.Age);
        if (effect.Rune != null) ApplyRunes(effect, show, started);
        if (effect.Guard != null) ApplyStormGuard(effect, show, started);
        if (show.Form == ComboForm.Lance) ShowLanceContact(effect, show, 0);
        if (impact) effect.View.WebHit(ToUnity(show.C));
        if (show.LiveStorm && show.Mask != 0) effect.Storm!.Refresh(started, show.Radius, true);
    }

    private void RemoveCombo(int index)
    {
        var fx = effects[index];
        effects.RemoveAt(index);
        if (fx.Guard != null) EndStormGuard(fx);
        fx.Visibility?.Clear();
        fx.View.Clear();
        webContacts.Remove(fx.Show.Token);
    }

    private bool TickComboHit(ComboEffect fx, ComboPairRecord pair, Vector2 a, Vector2 b, float age, float now)
    {
        var show = fx.Show;
        if (pair.Cancelled)
        {
            BroadcastCombo(show.WithPhase(ComboPhase.Stop), pair);
            return false;
        }
        switch (show.Form)
        {
            case ComboForm.Sever:
                if (!fx.Hit && age >= 0.08f)
                {
                    fx.Hit = true;
                    StrikeCombo(ComboForm.Sever, a, b, show.Radius, 15, show.Token, show.FirstPeer);
                }
                break;

            case ComboForm.Pierce:
                if (!fx.Hit)
                {
                    fx.Hit = true;
                    if (StrikeCombo(ComboForm.Pierce, a, b, show.Radius, 8, show.Token, show.FirstPeer) is { } hitPos)
                    {
                        BroadcastCombo(show.WithPhase(ComboPhase.Burst, d: ToNum(hitPos), radius: PierceSpinTracker.Radius), pair);
                    }
                }
                break;

            case ComboForm.Storm:
            case ComboForm.Corridor:
                return TickStorm(fx, pair, a, b, now);
        }
        return true;
    }

    private bool TickStorm(ComboEffect fx, ComboPairRecord pair, Vector2 a, Vector2 b, float now)
    {
        var show = fx.Show.WithPhase(fx.Show.Phase, echoBeat: false);
        Vector2 left = a, right = b;
        if (show.Form == ComboForm.Storm) left = right = (a + b) * 0.5f;

        if (pair.EchoTwin)
        {
            float age = fx.Storm!.Age(Time.time);
            if (pair.FoldEcho(age))
            {
                if (show.Mask == 0) BroadcastCombo(show.WithPhase(ComboPhase.Live, mask: 2, a: ToNum(a), b: ToNum(b)), pair);
                if (fx.Storm.Fold(Time.time) >= 1f)
                {
                    BroadcastCombo(show.WithPhase(ComboPhase.Stop), pair);
                    return false;
                }
                return true;
            }
        }
        else if (pair.FinalWave)
        {
            float waveRadius = show.Radius + 1.15f;
            StrikeCombo(show.Form, left, right, waveRadius, 10, show.Token, show.FirstPeer, burst: true);
            BroadcastCombo(show.WithPhase(ComboPhase.Burst, a: ToNum(a), b: ToNum(b), radius: waveRadius, duration: 0.42f), pair);
            return false;
        }

        if (!pair.EchoTwin && pair.EndedStorm != 0)
        {
            if ((pair.A.State == ComboAction.StormEnd && now - pair.A.ChangedAt > 0.45f) ||
                (pair.B.State == ComboAction.StormEnd && now - pair.B.ChangedAt > 0.45f))
            {
                BroadcastCombo(show.WithPhase(ComboPhase.Stop), pair);
                return false;
            }
            if (show.Mask == 0)
                BroadcastCombo(show.WithPhase(ComboPhase.Live, mask: pair.EndedStorm, a: ToNum(a), b: ToNum(b)), pair);
            return true;
        }

        float extension = Mathf.Min(pair.A.ExtendedAt, pair.B.ExtendedAt);
        if (pair.Grow && extension > fx.GrewAt)
        {
            fx.GrewAt = Mathf.Max(pair.A.ExtendedAt, pair.B.ExtendedAt);
            float nextRadius = show.Form == ComboForm.Storm
                ? StormMotionTracker.ExtendVortex(show.Radius)
                : StormMotionTracker.ExtendCorridor(show.Radius);
            BroadcastCombo(show.WithPhase(ComboPhase.Live, radius: nextRadius), pair);
        }

        if (Time.time >= fx.NextHit)
        {
            fx.NextHit = Time.time + SilkComboEngine.StormInterval;
            var impact = StrikeCombo(show.Form, left, right, show.Radius, 4, show.Token, show.FirstPeer);
            fx.View.StormBeat(impact);
            if (impact is { } pt)
                network.ServerBroadcastStormContact(show.FirstPeer, new CoopStormContactMessage(show.Token, NextComboRevision(), pt.x, pt.y));
        }
        return true;
    }

    private bool TryGetActor(ushort peerId, out GameObject actor)
    {
        actor = null!;
        var room = SilkConnectApi.Room;
        var hero = HeroController.UnsafeInstance;
        if (room == null || hero == null || !room.TryGetLocalPlayerId(out ushort localId)) return false;
        if (peerId == localId)
        {
            actor = hero.gameObject;
            return SilkConnectApi.Rescue?.IsLocalDown != true && hero.isActiveAndEnabled &&
                !hero.cState.dead && PlayerData.instance is { health: > 0 };
        }
        if (!network.IsPeerInteractive(peerId) || SilkConnectApi.Rescue?.IsPeerDown(peerId) == true) return false;
        var avatar = CoopInputHelper.GetRemotePlayerBody(peerId);
        if (avatar == null) return false;
        actor = avatar;
        return true;
    }

    private static bool IsStormClip(string? clip) =>
        clip is "AirSphere Attack" or "AirSphere Refresh";

    private bool StillCastingStorm(ushort peerId)
    {
        var room = SilkConnectApi.Room;
        if (room != null && room.TryGetLocalPlayerId(out ushort localId) && peerId == localId)
            return localCasting == ComboAction.Storm;
        return TryGetActor(peerId, out var actor) &&
            IsStormClip(actor.GetComponent<tk2dSpriteAnimator>()?.CurrentClip?.name);
    }

    private (ushort Partner, uint LinkToken) GetCurrentLinkForPeer(ushort peerId) =>
        crossSilk.TryGetLiveLinkPartner(peerId, Time.unscaledTime, out ushort partner, out uint token)
            ? (partner, token)
            : (ushort.MaxValue, 0u);

    private uint GetLocalLinkToken()
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.TryGetLocalPlayerId(out ushort localId)) return 0u;
        return GetCurrentLinkForPeer(localId).LinkToken;
    }

    private bool MatchesCurrentLink(ushort first, ushort second, uint linkToken)
    {
        var cur = GetCurrentLinkForPeer(first);
        return cur.Partner == second && cur.LinkToken == linkToken;
    }

    private ComboLink ResolveComboLink(ushort a, ushort b)
    {
        if (!TryGetActor(a, out var first) || !TryGetActor(b, out var second)) return ComboLink.Blocked;
        if (!CoopInputHelper.HasClearLineOfSight(first.transform, EnemySceneHelper.SilkHand(second), second.transform))
            return ComboLink.Blocked;
        var cur = GetCurrentLinkForPeer(a);
        return cur.Partner == b && cur.LinkToken != 0 ? ComboLink.Linked : ComboLink.Free;
    }

    private ComboLink ResolveEchoLink(ComboCastRecord wind, ComboCastRecord echo)
    {
        if (!TryGetActor(wind.PeerId, out var first) || !TryGetActor(echo.PeerId, out var second))
            return ComboLink.Blocked;
        if (!CoopInputHelper.HasClearLineOfSight(first.transform, ToUnity(echo.End), second.transform))
            return ComboLink.Blocked;
        var cur = GetCurrentLinkForPeer(wind.PeerId);
        return cur.Partner == echo.PeerId && cur.LinkToken != 0 ? ComboLink.Linked : ComboLink.Free;
    }

    private uint NextCastSerial()
    {
        uint s = ++nextCastSerial;
        return s == 0 ? ++nextCastSerial : s;
    }

    private uint NextComboRevision()
    {
        uint r = ++nextComboRevision;
        return r == 0 ? ++nextComboRevision : r;
    }

    private void ForgetPeer(ushort peerId)
    {
        if (echoCues.Remove(peerId, out var cue)) cue.View.Clear();
        oldEchoes.Clear();
        foreach (var k in echoes.Keys) if (k.Peer == peerId) oldEchoes.Add(k);
        for (int i = 0; i < oldEchoes.Count; i++)
            if (echoes.Remove(oldEchoes[i], out var dead)) dead.View?.Clear();
        oldEchoes.Clear();

        engine.Forget(peerId);
        for (int i = effects.Count - 1; i >= 0; i--)
            if (effects[i].Includes(peerId)) RemoveCombo(i);
    }

    internal void Clear()
    {
        ReleaseEchoSlow();
        echoClock = new StormEchoClock();
        stormWindup = null;
        echoAntic = null;
        foreach (var cue in echoCues.Values) cue.View.Clear();
        foreach (var mark in echoes.Values) mark.View?.Clear();
        echoCues.Clear();
        echoes.Clear();
        oldEchoes.Clear();

        engine.Clear();
        comboRevisions.Clear();
        while (effects.Count > 0) RemoveCombo(effects.Count - 1);
        ClearStormGuardState();
        ClearRuneAndNailState();
        ClearLocalCastState();
        webContacts.Clear();
        lastLocalClip = null;
    }

    public void Dispose()
    {
        Clear();
        network.ServerComboInputReceived -= OnServerComboInput;
        network.ServerStormGuardReportReceived -= OnServerStormGuardReport;
        network.ServerRuneBlastReportReceived -= OnServerRuneBlastReport;
        network.ServerPaleNailContactReceived -= OnServerPaleNailContact;
        network.ServerPeerLeft -= OnServerPeerLeft;
        network.ComboShowReceived -= OnClientComboShow;
        network.StormEchoNoticeReceived -= OnClientStormEchoNotice;
        network.StormContactReceived -= OnClientStormContact;
        network.ClientStormGuardDeniedReceived -= OnClientStormGuardDenied;
        aidController.SilkSpecialStateAfter -= OnSilkSpecialStateAfter;
        crossSilk.IsSuppressedByWeb = null;
        harmony.UnpatchSelf();
        if (ReferenceEquals(active, this)) active = null;
    }
}

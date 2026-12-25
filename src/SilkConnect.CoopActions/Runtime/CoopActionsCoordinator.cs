// Orchestrates all Phase 1, Phase 2 & Phase 3 co-op action and combo controllers and publishes sparse
// PeerActionPulse updates (0 bytes/sec when idle; immediate on state change; 0.15s keepalive while active).

using System;
using System.Collections.Generic;
using SilkConnect.Api;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class CoopActionsCoordinator : IDisposable
{
    private readonly CoopActionsNetwork network;
    private readonly CoopActionsSettings settings;
    private readonly Action<string> log;

    private readonly FriendlyClashController clash;
    private readonly NeedolinDuetController duet;
    private readonly CocoonCrawlController cocoonCrawl;
    private readonly AssistHealController aid;
    private readonly CoopBounceController bounce;
    private readonly TetherAndCarryController tetherCarry;
    private readonly CrossSilkController crossSilk;
    private readonly GuardAndParryController guardParry;
    private readonly TwinCocoonController twinCocoon;
    private readonly SilkComboController silkCombo;

    private readonly List<SilkPeerSnapshot> peers = new(8);
    private string lastScene = "";
    private int lastVisit;
    private CoopPeerPulseMessage lastSentPulse;
    private float nextPulseAt;
    private bool pulseDirty;

    internal BraceStance LocalBraceStance => bounce.LocalStance;
    internal TetherMode LocalTetherMode => tetherCarry.LocalTetherSignal.Mode;
    internal CarryMode LocalCarryMode => tetherCarry.LocalCarrySignal.Mode;
    internal bool LocalCarryReady => tetherCarry.LocalCarryReady;
    internal bool LocalAidCasting => aid.IsCastingAid;
    internal bool LocalCanBeAided => aid.LocalCanBeAided;
    internal bool LocalCrossSilkJoined => crossSilk.IsJoined;
    internal int LocalActiveSnareCount => crossSilk.ActiveSnareCount;
    internal bool LocalGuardActive => guardParry.HasActiveGuard;
    internal bool LocalGuardLinked => guardParry.ActiveGuardLinked;
    internal int LocalActiveComboCount => silkCombo.ActiveComboCount;
    internal bool LocalHeldStitchStance => silkCombo.HasHeldStitchStance;

    internal CoopActionsCoordinator(CoopActionsNetwork network, CoopActionsSettings settings, Action<string> log)
    {
        this.network = network;
        this.settings = settings;
        this.log = log;

        clash = new FriendlyClashController(network, log);
        duet = new NeedolinDuetController(network, log);
        cocoonCrawl = new CocoonCrawlController(network, log);
        tetherCarry = new TetherAndCarryController(network, settings, () => pulseDirty = true, log);
        aid = new AssistHealController(network, settings, () => tetherCarry.IsBusy, log);
        bounce = new CoopBounceController(network, settings, log);
        crossSilk = new CrossSilkController(network, settings, () => pulseDirty = true, log);
        guardParry = new GuardAndParryController(network, crossSilk, log);
        twinCocoon = new TwinCocoonController(network, aid, guardParry, log);
        silkCombo = new SilkComboController(network, crossSilk, aid, guardParry, log);

        network.SetServerPairValidators(ValidateHostParryPair, ValidateHostTwinPair);
        network.SessionReset += ResetAll;
    }

    internal void Tick()
    {
        var room = SilkConnectApi.Room;
        if (room == null || !room.IsConnected || !network.IsActive)
        {
            if (lastScene.Length != 0) ResetAll();
            return;
        }

        string scene = room.CurrentScene;
        int visit = room.CurrentVisit;
        if (scene != lastScene || visit != lastVisit)
        {
            ResetAll();
            lastScene = scene;
            lastVisit = visit;
        }

        cocoonCrawl.EnsureRescueSubscribed();

        var hero = HeroController.UnsafeInstance;
        var rules = network.EffectiveRules;
        float now = Time.unscaledTime;

        peers.Clear();
        room.GetSameScenePeers(peers);

        cocoonCrawl.Tick(hero, rules.CoopCocoonCrawl, now);

        if (hero == null || !hero.isActiveAndEnabled)
        {
            clash.Clear();
            duet.Clear();
            bounce.Clear();
            tetherCarry.Clear();
            crossSilk.Clear();
            guardParry.Clear(resetCooldown: false);
            twinCocoon.Clear();
            silkCombo.Clear();
            return;
        }

        aid.Tick(hero, peers, rules.CoopAid, now);
        bool crossSilkWasActive = crossSilk.IsActiveOrOffering;
        if (crossSilkWasActive)
            crossSilk.Tick(hero, peers, rules.CoopCrossSilk, tetherCarry.IsBusy, now);
        tetherCarry.Tick(hero, peers, rules.CoopTether, rules.CoopCarry,
            bounce.IsBracing || crossSilkWasActive || crossSilk.IsActiveOrOffering, now);
        bounce.Tick(hero, peers, rules.CoopBounce, tetherCarry.IsBusy, now);
        if (!crossSilkWasActive)
            crossSilk.Tick(hero, peers, rules.CoopCrossSilk, tetherCarry.IsBusy, now);
        guardParry.Tick(hero, peers, rules.CoopGuard, now);
        twinCocoon.Tick(hero, rules.CoopSilkCombos, now);
        silkCombo.Tick(hero, peers, rules.CoopSilkCombos, rules.CoopCrossSilk, now);
        duet.Tick(hero, peers, rules.CoopDuet, now);
        clash.Tick(hero, peers, rules.CoopClash);

        PublishPulseIfNeeded(now);
    }

    internal void FixedTick()
    {
        if (!network.IsActive || SilkConnectApi.Room is not { IsConnected: true }) return;
        var hero = HeroController.UnsafeInstance;
        if (hero == null) return;
        var rules = network.EffectiveRules;
        tetherCarry.FixedTick(hero, rules.CoopTether, rules.CoopCarry);
        bounce.FixedTick(hero, rules.CoopBounce, tetherCarry.IsBusy);
    }

    private void PublishPulseIfNeeded(float now)
    {
        var flags = CoopPeerStateFlags.None;
        if (duet.LocalPerforming) flags |= CoopPeerStateFlags.NeedolinPerforming;
        if (tetherCarry.LocalCarryReady) flags |= CoopPeerStateFlags.CarryReady;
        if (aid.LocalCanBeAided) flags |= CoopPeerStateFlags.CanBeAided;
        if (tetherCarry.LocalCanSharpDart) flags |= CoopPeerStateFlags.CanSharpDart;

        var pulse = new CoopPeerPulseMessage(
            0,
            flags,
            bounce.LocalStance,
            bounce.LocalBraceToken,
            aid.LocalAidToken,
            tetherCarry.LocalTetherSignal,
            tetherCarry.LocalCarrySignal,
            crossSilk.LocalSignal);

        bool changed = pulseDirty ||
            pulse.Flags != lastSentPulse.Flags ||
            pulse.Brace != lastSentPulse.Brace ||
            pulse.BraceToken != lastSentPulse.BraceToken ||
            pulse.AidToken != lastSentPulse.AidToken ||
            pulse.Tether != lastSentPulse.Tether ||
            pulse.Carry != lastSentPulse.Carry ||
            pulse.CrossSilk != lastSentPulse.CrossSilk;

        bool hasActiveState = pulse.Flags != CoopPeerStateFlags.None ||
            pulse.Brace != BraceStance.None ||
            !pulse.Tether.IsIdle ||
            !pulse.Carry.IsIdle ||
            !pulse.CrossSilk.IsIdle;

        if (changed || (hasActiveState && now >= nextPulseAt))
        {
            pulseDirty = false;
            lastSentPulse = pulse;
            nextPulseAt = now + TetherSessionState.PulseInterval;
            network.SendPeerPulse(pulse, reliable: changed && (!pulse.Tether.IsIdle || !pulse.Carry.IsIdle || !pulse.CrossSilk.IsIdle));
        }
    }

    private bool ValidateHostParryPair(ushort a, ushort b)
    {
        if (!TryResolveHostSceneActors(a, b, out var objA, out var objB)) return true;
        return CoopInputHelper.HasClearLineOfSight(objA.transform, EnemySceneHelper.SilkHand(objB), objB.transform);
    }

    private bool ValidateHostTwinPair(ushort a, ushort b)
    {
        if (!TryResolveHostSceneActors(a, b, out var objA, out var objB)) return true;
        var posA = (Vector2)objA.transform.position;
        var posB = (Vector2)objB.transform.position;
        if ((posA - posB).sqrMagnitude > TwinCocoonHostCoordinator.MaxPairDistance * TwinCocoonHostCoordinator.MaxPairDistance)
            return false;
        return CoopInputHelper.HasClearLineOfSight(objA.transform, EnemySceneHelper.SilkHand(objB), objB.transform);
    }

    private static bool TryResolveHostSceneActors(ushort a, ushort b, out GameObject objA, out GameObject objB)
    {
        objA = null!;
        objB = null!;
        var room = SilkConnectApi.Room;
        var hero = HeroController.UnsafeInstance;
        if (room == null || hero == null || !room.TryGetLocalPlayerId(out ushort localId)) return false;

        GameObject? resolvedA = a == localId ? hero.gameObject : CoopInputHelper.GetRemotePlayerBody(a);
        GameObject? resolvedB = b == localId ? hero.gameObject : CoopInputHelper.GetRemotePlayerBody(b);
        if (resolvedA == null || resolvedB == null) return false;
        objA = resolvedA;
        objB = resolvedB;
        return true;
    }

    internal void ResetAll()
    {
        lastScene = "";
        lastVisit = 0;
        lastSentPulse = default;
        pulseDirty = false;
        nextPulseAt = 0f;
        clash.Clear();
        duet.Clear();
        cocoonCrawl.Clear();
        aid.Clear();
        bounce.Clear();
        tetherCarry.Clear();
        crossSilk.Clear();
        guardParry.Clear(resetCooldown: true);
        twinCocoon.Clear();
        silkCombo.Clear();
    }

    public void Dispose()
    {
        network.SessionReset -= ResetAll;
        ResetAll();
        silkCombo.Dispose();
        twinCocoon.Dispose();
        guardParry.Dispose();
        crossSilk.Dispose();
        cocoonCrawl.Dispose();
        aid.Dispose();
    }
}

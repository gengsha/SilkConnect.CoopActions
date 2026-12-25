// Phase 2 #2: Co-op Guard (协同格挡) & Dual Perfect Parry (双人完美格挡) + unified HeroController.TakeDamage guard.
// - Base Co-op Guard: melee clash protects nearest clear-LOS interactive peer (<= 6u) for 0.8s (no cooldown, no silk cost).
// - Cross-Silk Linked Guard: protects lower (health + healthBlue) teammate for 1.0s (2.0s cooldown; spends 1 silk each ONLY on block).
// - Upstream Unreleased fix: invuln moves (shadow dash, scuttle evade, whip-lash, pogo invuln) never consume guard or Twin Cocoon shield.
// - Dual Perfect Parry: 2 players melee-clash the same enemy within 0.30s -> golden chime & burst, +1 silk each,
//   and authoritative counter-strike via SilkConnectApi.Combat.TryApplyCoopDamage.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CoopSave.Guard.cs & CoopSave.PerfectParry.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using GlobalEnums;
using HarmonyLib;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class GuardAndParryController : IDisposable
{
    private static GuardAndParryController? active;

    private readonly CoopActionsNetwork network;
    private readonly CrossSilkController crossSilk;
    private readonly Action<string> log;
    private readonly Harmony harmony = new("org.silkconnect.coopactions.guard");

    private readonly SharedGuardLedger guards = new();
    private readonly GuardVisual ownGuardView = new();
    private readonly Dictionary<ushort, GuardVisual> givenGuardViews = new();
    private readonly List<ushort> endedGuards = new(8);
    private readonly List<PerfectParryVisual> parryFlashes = new(8);
    private readonly Dictionary<uint, int> localParryEnemyInstances = new();

    private Func<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool, bool>? stormGuardInterceptor;
    private Action<DamageHero>? stormGuardContactReactivated;
    private Func<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool, bool>? twinShieldInterceptor;
    private Action<DamageHero>? twinContactReactivated;
    private DamageHero? blockedContact;
    private float blockedContactUntil;
    private uint guardSerial;
    private int lastClashFrame = -1;

    internal bool HasActiveGuard => guards.Active.HasValue;
    internal bool ActiveGuardLinked => guards.Active is { Offer.Linked: true };

    internal GuardAndParryController(
        CoopActionsNetwork network,
        CrossSilkController crossSilk,
        Action<string> log)
    {
        this.network = network;
        this.crossSilk = crossSilk;
        this.log = log;
        active = this;

        network.GuardPacketReceived += OnGuardPacket;
        network.PerfectParryRewardReceived += OnPerfectParryReward;

        var nailClash = AccessTools.Method(typeof(DamageHero), "NailClash",
            new[] { typeof(float), typeof(string), typeof(Vector3) });
        if (nailClash != null)
        {
            harmony.Patch(nailClash,
                postfix: new HarmonyMethod(typeof(GuardAndParryController), nameof(AfterNailClash)));
        }

        var onEnable = AccessTools.Method(typeof(DamageHero), "OnEnable");
        if (onEnable != null)
        {
            harmony.Patch(onEnable,
                prefix: new HarmonyMethod(typeof(GuardAndParryController), nameof(BeforeDamageHeroEnable)));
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
                prefix: new HarmonyMethod(typeof(GuardAndParryController), nameof(BeforeHeroTakeDamage)));
        }
    }

    internal void RegisterStormGuardHook(
        Func<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool, bool> interceptor,
        Action<DamageHero> onContactReactivated)
    {
        stormGuardInterceptor = interceptor;
        stormGuardContactReactivated = onContactReactivated;
    }

    internal void RegisterTwinShieldHook(
        Func<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool, bool> interceptor,
        Action<DamageHero> onContactReactivated)
    {
        twinShieldInterceptor = interceptor;
        twinContactReactivated = onContactReactivated;
    }

    internal void Tick(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, bool enabled, float now)
    {
        if (!enabled)
        {
            Clear(resetCooldown: false);
            return;
        }

        guards.Expire(now);
        if (now >= blockedContactUntil) blockedContact = null;

        if (guards.Active is { Offer: var offer } && HasValidGuardPath(offer.PeerId, offer.LinkToken, out var giver))
        {
            ownGuardView.Draw(EnemySceneHelper.SilkOrigin(giver), EnemySceneHelper.SilkOrigin(hero.gameObject), now);
        }
        else
        {
            guards.Cancel();
            if (!ownGuardView.DrawImpact(now)) ownGuardView.Clear();
        }

        endedGuards.Clear();
        foreach (var kv in givenGuardViews)
        {
            var view = kv.Value;
            if (view.DrawImpact(now)) continue;
            if (now < view.Lease.Until && HasValidGuardPath(kv.Key, view.Lease.Offer.LinkToken, out var partner))
                view.Draw(EnemySceneHelper.SilkOrigin(hero.gameObject), EnemySceneHelper.SilkOrigin(partner), now);
            else
            {
                view.Clear();
                endedGuards.Add(kv.Key);
            }
        }
        for (int i = 0; i < endedGuards.Count; i++)
            givenGuardViews.Remove(endedGuards[i]);

        for (int i = parryFlashes.Count - 1; i >= 0; i--)
        {
            if (parryFlashes[i].Draw(now)) continue;
            parryFlashes[i].Clear();
            parryFlashes.RemoveAt(i);
        }
    }

    private static void AfterNailClash(DamageHero __instance)
    {
        if (active is not { } self || __instance == null) return;
        self.OnLocalMeleeClash(__instance);
    }

    private static void BeforeDamageHeroEnable(DamageHero __instance)
    {
        if (active is not { } self || __instance == null) return;
        if (ReferenceEquals(self.blockedContact, __instance)) self.blockedContact = null;
        self.stormGuardContactReactivated?.Invoke(__instance);
        self.twinContactReactivated?.Invoke(__instance);
    }

    private static bool BeforeHeroTakeDamage(
        HeroController __instance,
        GameObject __0,
        CollisionSide __1,
        int __2,
        HazardType __3,
        DamagePropertyFlags __4,
        bool __5)
    {
        if (active is not { } self) return true;
        if (self.TryGuardDamage(__instance, __0, __2, __3, __4, __1)) return false;
        if (self.stormGuardInterceptor != null && self.stormGuardInterceptor(__instance, __0, __1, __2, __3, __4, __5))
            return false;
        if (self.twinShieldInterceptor != null && self.twinShieldInterceptor(__instance, __0, __1, __2, __3, __4, __5))
            return false;
        return true;
    }

    private bool IsGuardReady() =>
        network.IsActive && network.EffectiveRules.CoopGuard &&
        CoopInputHelper.IsGameplayActive(HeroController.UnsafeInstance);

    private void OnLocalMeleeClash(DamageHero attack)
    {
        if (lastClashFrame == Time.frameCount || !IsGuardReady()) return;
        var enemy = EnemySceneHelper.ResolveMeleeEnemy(attack);
        if (enemy == null) return;
        var hero = HeroController.UnsafeInstance;
        var room = SilkConnectApi.Room;
        if (hero == null || room == null) return;

        lastClashFrame = Time.frameCount;
        uint serial = ++guardSerial;
        if (serial == 0) serial = ++guardSerial;
        float now = Time.unscaledTime;

        // 1. Report for Dual Perfect Parry matching on Host.
        string enemyPath = EnemySceneHelper.GetScenePath(enemy.transform);
        if (!string.IsNullOrEmpty(enemyPath))
        {
            if (localParryEnemyInstances.Count > 32) localParryEnemyInstances.Clear();
            localParryEnemyInstances[serial] = enemy.GetInstanceID();
            var pos = enemy.transform.position;
            network.SendPerfectParryReport(new CoopPerfectParryReportMessage(0, serial, pos.x, pos.y, room.CurrentScene, enemyPath));
        }

        // 2. Co-op Guard (Cross-Silk linked priority vs base 6u nearest).
        if (SelectGuardPartner(hero, out uint linkToken) is not { } peerId) return;
        var offer = new GuardOfferData(peerId, serial, now, linkToken);

        if (offer.Linked)
        {
            var data = PlayerData.instance;
            if (data != null &&
                SilkConnectApi.Players?.TryGetPeerVitals(peerId, out var vitals) == true &&
                vitals.AgeSeconds <= 3.0f &&
                GuardTargetSelector.PreferSelf(data.health, data.healthBlue, vitals.Health, vitals.TemporaryHealth))
            {
                if (!guards.ProtectSelf(offer, now)) return;
                ownGuardView.Start(guards.Active!.Value, now);
                network.SendGuardPacket(new CoopGuardPacketMessage(CoopGuardKind.SelfGuard, 0, peerId, serial, linkToken));
                log($"[coop-actions] guard.self peer={peerId} linked={offer.Linked} serial={serial}");
                return;
            }
        }

        if (!guards.TrackSent(offer, now)) return;
        network.SendGuardPacket(new CoopGuardPacketMessage(CoopGuardKind.Offer, 0, peerId, serial, linkToken));
        log($"[coop-actions] guard.offer target={peerId} linked={offer.Linked} serial={serial}");
    }

    private ushort? SelectGuardPartner(HeroController hero, out uint linkToken)
    {
        if (crossSilk.LinkedPeerId is { } linkedPeer && crossSilk.GuardLinkToken(linkedPeer) is var tok and > 0)
        {
            linkToken = tok;
            return HasValidGuardPath(linkedPeer, tok, out _) ? linkedPeer : null;
        }

        linkToken = 0;
        var room = SilkConnectApi.Room;
        if (room == null) return null;
        var peers = new List<SilkPeerSnapshot>(8);
        room.GetSameScenePeers(peers);

        var origin = (Vector2)hero.transform.position;
        var selector = new GuardTargetSelector();
        for (int i = 0; i < peers.Count; i++)
        {
            ushort id = peers[i].PlayerId;
            if (!HasValidGuardPath(id, 0, out var partner)) continue;
            selector.Consider(id, ((Vector2)partner.transform.position - origin).sqrMagnitude);
        }
        return selector.PeerId;
    }

    private bool HasValidGuardPath(ushort peerId, uint linkToken, out GameObject partner)
    {
        partner = null!;
        var room = SilkConnectApi.Room;
        var hero = HeroController.UnsafeInstance;
        if (room == null || hero == null || !network.IsPeerInteractive(peerId)) return false;
        if (SilkConnectApi.Rescue?.IsPeerDown(peerId) == true) return false;
        var avatar = CoopInputHelper.GetRemotePlayerBody(peerId);
        if (avatar == null) return false;
        partner = avatar;

        if (linkToken != 0)
            return network.EffectiveRules.CoopCrossSilk && crossSilk.GuardLinkToken(peerId) == linkToken;

        var a = (Vector2)EnemySceneHelper.SilkHand(hero.gameObject);
        var b = (Vector2)EnemySceneHelper.SilkHand(partner);
        if ((b - a).sqrMagnitude > SharedGuardLedger.Radius * SharedGuardLedger.Radius) return false;
        return CoopInputHelper.HasClearLineOfSight(hero.transform, b, partner.transform);
    }

    private void OnGuardPacket(CoopGuardPacketMessage msg)
    {
        if (!IsGuardReady()) return;
        float now = Time.unscaledTime;
        var offer = new GuardOfferData(msg.SenderId, msg.Serial, now, msg.LinkToken);

        switch (msg.Kind)
        {
            case CoopGuardKind.SelfGuard:
                if (HasValidGuardPath(offer.PeerId, offer.LinkToken, out _) &&
                    guards.ObservePartnerSelfGuard(offer, now, out var lease))
                    GetOrCreateGivenView(offer.PeerId).Start(lease, now);
                break;

            case CoopGuardKind.SelfBlocked:
                if (HasValidGuardPath(offer.PeerId, offer.LinkToken, out var selfPartner) &&
                    guards.ObservePartnerSelfBlocked(offer))
                {
                    SpendLinkedGuardSilkIfActive(offer);
                    TriggerGuardImpact(GetOrCreateGivenView(offer.PeerId), offer, selfPartner, (CollisionSide)msg.HitSide);
                }
                break;

            case CoopGuardKind.Offer:
                if (HasValidGuardPath(offer.PeerId, offer.LinkToken, out _) &&
                    guards.ReceiveOffer(offer, now))
                {
                    ownGuardView.Start(guards.Active!.Value, now);
                    network.SendGuardPacket(new CoopGuardPacketMessage(
                        CoopGuardKind.Accepted, 0, offer.PeerId, offer.Serial, offer.LinkToken));
                    log($"[coop-actions] guard.accepted peer={offer.PeerId} linked={offer.Linked} serial={offer.Serial}");
                }
                break;

            case CoopGuardKind.Accepted:
                if (guards.ReceiveReply(offer, CoopGuardKind.Accepted, now) &&
                    HasValidGuardPath(offer.PeerId, offer.LinkToken, out _))
                {
                    GetOrCreateGivenView(offer.PeerId).Start(new GuardLeaseState(offer, now + offer.Duration), now);
                }
                break;

            case CoopGuardKind.Blocked:
                if (guards.ReceiveReply(offer, CoopGuardKind.Blocked, now) &&
                    CoopInputHelper.GetRemotePlayerBody(offer.PeerId) is { } blockedPartner)
                {
                    SpendLinkedGuardSilkIfActive(offer);
                    TriggerGuardImpact(GetOrCreateGivenView(offer.PeerId), offer, blockedPartner, (CollisionSide)msg.HitSide);
                }
                break;
        }
    }

    private bool TryGuardDamage(
        HeroController hero,
        GameObject source,
        int amount,
        HazardType hazard,
        DamagePropertyFlags flags,
        CollisionSide side)
    {
        if ((guards.Active == null && blockedContact == null) ||
            hazard != HazardType.ENEMY || amount <= 0 ||
            (flags & DamagePropertyFlags.Self) != 0 ||
            hero != HeroController.UnsafeInstance ||
            source == null || !IsGuardReady() ||
            !source.TryGetComponent<DamageHero>(out var hit) ||
            !hit.isActiveAndEnabled || hit.damageDealt != amount ||
            EnemySceneHelper.ResolveMeleeEnemy(hit) == null ||
            !EnemySceneHelper.CanHurtHero(hero))
            return false;

        if (EnemySceneHelper.ReadEnemyHit(hero, source, hit).Avoided)
        {
            if (guards.Active is { Offer: var preserved })
                log($"[coop-actions] guard.avoided peer={preserved.PeerId} linked={preserved.Linked}");
            return false;
        }

        float now = Time.unscaledTime;
        if (ReferenceEquals(hit, blockedContact) && now < blockedContactUntil)
            return true;

        if (guards.Active is not { Offer: var pending, Self: var isSelf } ||
            !HasValidGuardPath(pending.PeerId, pending.LinkToken, out _) ||
            !guards.Consume(now, out var offer))
            return false;

        blockedContact = hit;
        blockedContactUntil = now + 0.12f;

        var replyKind = isSelf ? CoopGuardKind.SelfBlocked : CoopGuardKind.Blocked;
        network.SendGuardPacket(new CoopGuardPacketMessage(replyKind, 0, offer.PeerId, offer.Serial, offer.LinkToken, (byte)side));
        SpendLinkedGuardSilkIfActive(offer);
        TriggerGuardImpact(ownGuardView, offer, hero.gameObject, side);
        log($"[coop-actions] guard.blocked peer={offer.PeerId} linked={offer.Linked} self={isSelf}");
        return true;
    }

    private void SpendLinkedGuardSilkIfActive(GuardOfferData offer)
    {
        if (!offer.Linked || crossSilk.GuardLinkToken(offer.PeerId) != offer.LinkToken) return;
        var hero = HeroController.UnsafeInstance;
        var data = PlayerData.instance;
        if (hero != null && data != null && data.silk >= 1)
        {
            hero.TakeSilk(1);
            log($"[coop-actions] guard.silk-spent peer={offer.PeerId} silk={data.silk}");
        }
    }

    private void TriggerGuardImpact(GuardVisual view, GuardOfferData offer, GameObject target, CollisionSide side)
    {
        var dir = side switch
        {
            CollisionSide.left => Vector3.left,
            CollisionSide.right => Vector3.right,
            CollisionSide.top => Vector3.up,
            CollisionSide.bottom => Vector3.down,
            _ => target.transform.localScale.x < 0f ? Vector3.right : Vector3.left
        };
        var centre = EnemySceneHelper.SilkHand(target);
        if (view.Lease.Equals(default) || view.Lease.Offer == offer)
            view.Break(centre, dir, Time.unscaledTime);
        try
        {
            var point = centre + dir * 0.68f;
            var spark = GlobalSettings.Effects.NailClashParryEffect;
            if (spark != null) spark.Spawn(point);
            var sound = GlobalSettings.Effects.NailClashParrySound;
            if (sound.Clip != null) sound.SpawnAndPlayOneShot(point);
        }
        catch { }
    }

    private void OnPerfectParryReward(CoopPerfectParryRewardMessage reward)
    {
        if (!IsGuardReady()) return;
        var room = SilkConnectApi.Room;
        var hero = HeroController.UnsafeInstance;
        if (room == null || hero == null || !room.TryGetLocalPlayerId(out ushort localId)) return;

        bool isFirst = reward.FirstPeer == localId;
        bool isSecond = reward.SecondPeer == localId;
        float now = Time.unscaledTime;

        GameObject? firstActor = isFirst ? hero.gameObject : CoopInputHelper.GetRemotePlayerBody(reward.FirstPeer);
        GameObject? secondActor = isSecond ? hero.gameObject : CoopInputHelper.GetRemotePlayerBody(reward.SecondPeer);
        if (firstActor != null && secondActor != null)
        {
            parryFlashes.Add(new PerfectParryVisual(
                EnemySceneHelper.SilkOrigin(firstActor),
                EnemySceneHelper.SilkOrigin(secondActor),
                now));
        }

        if (isFirst || isSecond)
        {
            uint mySerial = isFirst ? reward.FirstSerial : reward.SecondSerial;
            localParryEnemyInstances.Remove(mySerial);
            var data = PlayerData.instance;
            if (data != null && !data.disableSilkAbilities && data.silk < data.CurrentSilkMax)
                hero.AddSilk(1, true);
            log($"[coop-actions] perfect-parry.reward first={reward.FirstPeer} second={reward.SecondPeer} enemy={reward.EnemyPath}");
        }

        // Authoritative counter-strike: executed strictly on the combat authority owning the enemy.
        var combat = SilkConnectApi.Combat;
        if (combat == null) return;
        var enemy = EnemySceneHelper.FindEnemy(reward.EnemyPath, new Vector2(reward.X, reward.Y));
        if (enemy == null || !combat.IsLocalAuthority(enemy)) return;

        int damage = PlayerData.instance != null ? Math.Max(1, PlayerData.instance.nailDamage) : 5;
        float originX = secondActor != null ? secondActor.transform.position.x : hero.transform.position.x;
        var strike = new HitInstance
        {
            Source = hero.gameObject,
            IsHeroDamage = true,
            IsFirstHit = true,
            AttackType = AttackTypes.Nail,
            IsUsingNeedleDamageMult = true,
            DamageDealt = damage,
            Multiplier = 1f,
            Direction = enemy.transform.position.x >= originX ? 0f : 180f,
            SilkGeneration = HitSilkGeneration.None,
            StunDamage = 1f,
            MagnitudeMultiplier = 1f
        };
        combat.TryApplyCoopDamage(enemy, strike, reward.SecondPeer, out int applied);
        log($"[coop-actions] perfect-parry.strike enemy={enemy.name} applied={applied}");
    }

    private GuardVisual GetOrCreateGivenView(ushort peerId)
    {
        if (!givenGuardViews.TryGetValue(peerId, out var view))
            givenGuardViews[peerId] = view = new GuardVisual();
        return view;
    }

    internal void Clear(bool resetCooldown = true)
    {
        guards.Clear(resetCooldown);
        blockedContact = null;
        blockedContactUntil = 0f;
        ownGuardView.Clear();
        foreach (var v in givenGuardViews.Values) v.Clear();
        givenGuardViews.Clear();
        for (int i = 0; i < parryFlashes.Count; i++) parryFlashes[i].Clear();
        parryFlashes.Clear();
        localParryEnemyInstances.Clear();
    }

    public void Dispose()
    {
        Clear(resetCooldown: true);
        network.GuardPacketReceived -= OnGuardPacket;
        network.PerfectParryRewardReceived -= OnPerfectParryReward;
        harmony.UnpatchSelf();
        if (ReferenceEquals(active, this)) active = null;
    }
}

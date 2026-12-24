// Phase 1 #3: Rescue Cocoon Crawl + Rebirth Burst (救援茧蠕动与破茧演出).
// Lets downed non-spectating players crawl up to +/-5 units on safe ground via SilkConnectApi.Rescue,
// hop/wiggle locally & visibly, and spawns procedural silk rebirth bursts upon needle/boss/bench revives.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/Save/CocoonCrawl.cs & RebirthView.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class CocoonCrawlController
{
    private readonly CoopActionsNetwork network;
    private readonly Action<string> log;
    private readonly RebirthEffectPlayer rebirth = new();
    private readonly Dictionary<ushort, (float HopUntil, float WiggleUntil)> nudges = new();

    private bool wasDown;
    private float originX;
    private float desiredX;
    private float nextProposalAt;
    private float lastNudgeSentAt;
    private float lastCrawlLogAt = float.NegativeInfinity;

    internal CocoonCrawlController(CoopActionsNetwork network, Action<string> log)
    {
        this.network = network;
        this.log = log;
        network.CocoonNudgeReceived += OnRemoteCocoonNudge;
        if (SilkConnectApi.Rescue != null)
            SilkConnectApi.Rescue.Revived += OnRescueRevived;
    }

    internal void EnsureRescueSubscribed()
    {
        if (SilkConnectApi.Rescue == null) return;
        SilkConnectApi.Rescue.Revived -= OnRescueRevived;
        SilkConnectApi.Rescue.Revived += OnRescueRevived;
    }

    internal void Tick(HeroController? hero, bool enabled, float now)
    {
        rebirth.Tick();

        var rescue = SilkConnectApi.Rescue;
        var room = SilkConnectApi.Room;
        if (!enabled || rescue == null || room == null || !rescue.IsEnabled)
        {
            wasDown = false;
            return;
        }

        bool localCrawling = rescue.IsLocalDown && !rescue.IsLocalSpectating && !CoopInputHelper.IsMenuBlocking();
        if (!localCrawling)
        {
            wasDown = false;
        }
        else if (room.TryGetLocalPlayerId(out ushort localId) && rescue.TryGetCocoonPosition(localId, out var pos))
        {
            if (!wasDown)
            {
                wasDown = true;
                originX = pos.x;
                desiredX = pos.x;
                nextProposalAt = 0f;
            }

            float moveX = CoopInputHelper.ReadHorizontalAxis();
            if (Mathf.Abs(moveX) > 0.1f)
            {
                desiredX = CocoonCrawlRules.ClampOffsetX(originX, desiredX + moveX * CocoonCrawlRules.CrawlSpeed * Time.deltaTime);
                if (now >= nextProposalAt && Mathf.Abs(desiredX - pos.x) >= 0.12f)
                {
                    if (rescue.TryProposeLocalCocoonMove(new Vector2(desiredX, pos.y)))
                    {
                        nextProposalAt = now + CocoonCrawlRules.ProposalIntervalSeconds;
                        if (now - lastCrawlLogAt >= 0.4f)
                        {
                            lastCrawlLogAt = now;
                            log($"[coop-actions] cocoon.crawl fromX={pos.x:F2} toX={desiredX:F2}");
                        }
                    }
                    else
                    {
                        // Snap desiredX back if wall/hazard rejected the move.
                        desiredX = pos.x;
                        nextProposalAt = now + 0.25f;
                    }
                }
            }
            else
            {
                desiredX = pos.x;
            }

            if (CoopInputHelper.WasUpPressed() && now - lastNudgeSentAt >= 0.28f)
            {
                lastNudgeSentAt = now;
                RecordNudge(localId, CocoonNudgeKind.Hop, now);
                network.SendCocoonNudge(new CoopCocoonNudgeMessage(localId, CocoonNudgeKind.Hop));
                CoopInputHelper.SpawnSmallSilkBurst(pos);
                log($"[coop-actions] cocoon.nudge player={localId} kind=Hop");
            }
            else if (CoopInputHelper.IsAttackPressed() && now - lastNudgeSentAt >= 0.25f)
            {
                lastNudgeSentAt = now;
                RecordNudge(localId, CocoonNudgeKind.Wiggle, now);
                network.SendCocoonNudge(new CoopCocoonNudgeMessage(localId, CocoonNudgeKind.Wiggle));
                log($"[coop-actions] cocoon.nudge player={localId} kind=Wiggle");
            }
        }

        // Apply lightweight hop/wiggle animation to visible SilkConnectRescueCocoon_* objects.
        if (nudges.Count > 0) ApplyCocoonNudges(now);
    }

    private void RecordNudge(ushort playerId, CocoonNudgeKind kind, float now)
    {
        nudges.TryGetValue(playerId, out var cur);
        if (kind == CocoonNudgeKind.Hop) cur.HopUntil = now + CocoonCrawlRules.HopDuration;
        else cur.WiggleUntil = now + CocoonCrawlRules.WiggleDuration;
        nudges[playerId] = cur;
    }

    private void OnRemoteCocoonNudge(CoopCocoonNudgeMessage msg)
    {
        if (!network.EffectiveRules.CoopCocoonCrawl) return;
        RecordNudge(msg.PlayerId, msg.Kind, Time.unscaledTime);
        log($"[coop-actions] cocoon.remoteNudge player={msg.PlayerId} kind={msg.Kind}");
        if (msg.Kind == CocoonNudgeKind.Hop &&
            SilkConnectApi.Rescue != null &&
            SilkConnectApi.Rescue.TryGetCocoonPosition(msg.PlayerId, out var pos))
        {
            CoopInputHelper.SpawnSmallSilkBurst(pos);
        }
    }

    private void ApplyCocoonNudges(float now)
    {
        List<ushort>? expired = null;
        foreach (var pair in nudges)
        {
            var go = GameObject.Find($"SilkConnectRescueCocoon_{pair.Key}");
            float hopRem = pair.Value.HopUntil - now;
            float wigRem = pair.Value.WiggleUntil - now;
            if (hopRem <= 0f && wigRem <= 0f)
            {
                if (go != null) go.transform.localRotation = Quaternion.identity;
                expired ??= new List<ushort>();
                expired.Add(pair.Key);
                continue;
            }
            if (go == null) continue;
            float angle = wigRem > 0f ? CocoonCrawlRules.EvaluateWiggleAngle(CocoonCrawlRules.WiggleDuration - wigRem) : 0f;
            go.transform.localRotation = Quaternion.Euler(0f, 0f, angle);
            if (hopRem > 0f && SilkConnectApi.Rescue != null &&
                SilkConnectApi.Rescue.TryGetCocoonPosition(pair.Key, out var basePos))
            {
                float hopY = CocoonCrawlRules.EvaluateHopY(CocoonCrawlRules.HopDuration - hopRem);
                go.transform.position = new Vector3(basePos.x, basePos.y + hopY, basePos.z);
            }
        }
        if (expired != null)
        {
            for (int i = 0; i < expired.Count; i++) nudges.Remove(expired[i]);
        }
    }

    private void OnRescueRevived(SilkRescueRevivedEvent ev)
    {
        if (!network.IsActive || !network.EffectiveRules.CoopCocoonCrawl) return;
        GameObject? actor = ev.IsLocal
            ? HeroController.UnsafeInstance?.gameObject
            : CoopInputHelper.GetRemotePlayerBody(ev.PlayerId);
        rebirth.Spawn(actor, new Vector3(ev.X, ev.Y, 0f));
        CoopInputHelper.SpawnSmallSilkBurst(new Vector3(ev.X, ev.Y, 0f));
        log($"[coop-actions] cocoon.rebirth player={ev.PlayerId} local={ev.IsLocal} pos=({ev.X:F2},{ev.Y:F2})");
    }

    internal void Clear()
    {
        wasDown = false;
        nudges.Clear();
        rebirth.Clear();
    }

    internal void Dispose()
    {
        Clear();
        if (SilkConnectApi.Rescue != null)
            SilkConnectApi.Rescue.Revived -= OnRescueRevived;
    }
}

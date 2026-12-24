// Phase 1 #2: Needolin Duet Resonance (合奏共鸣).
// Draws procedural resonant silk thread + glints between nearby interactive Needolin performers (<= 5u).
// Purely cosmetic/audio overlay; never alters story/gate/boss progression triggers.
//
// Ported and adapted from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later):
// SSMP/Game/Client/NeedolinDuet.cs — Copyright (c) JadeWithinInk & SSMP contributors.

using System;
using System.Collections.Generic;
using SilkConnect.Api;
using SilkConnect.CoopActions.Visuals;
using UnityEngine;

namespace SilkConnect.CoopActions.Runtime;

internal sealed class NeedolinDuetController
{
    private readonly CoopActionsNetwork network;
    private readonly Action<string> log;
    private readonly DuetSilkVisual visual = new();
    private readonly List<Vector3> performers = new(8);
    private readonly List<(Vector3 A, Vector3 B)> links = new(8);
    private bool wasActive;

    internal bool LocalPerforming { get; private set; }

    internal NeedolinDuetController(CoopActionsNetwork network, Action<string> log)
    {
        this.network = network;
        this.log = log;
    }

    internal void Tick(HeroController hero, IReadOnlyList<SilkPeerSnapshot> peers, bool enabled, float now)
    {
        LocalPerforming = false;
        if (!enabled || hero == null || !hero.isActiveAndEnabled)
        {
            visual.Clear();
            return;
        }

        try { LocalPerforming = HeroPerformanceRegion.IsPerforming; }
        catch { LocalPerforming = false; }

        performers.Clear();
        if (LocalPerforming) performers.Add(hero.transform.position);

        var room = SilkConnectApi.Room;
        if (room != null)
        {
            for (int i = 0; i < peers.Count; i++)
            {
                ushort peerId = peers[i].PlayerId;
                if (!network.TryGetPeerState(peerId, now, out var state)) continue;
                if ((state.Pulse.Flags & CoopPeerStateFlags.NeedolinPerforming) == 0) continue;
                var avatar = room.GetRemotePlayerAvatar(peerId);
                if (avatar != null) performers.Add(avatar.transform.position);
            }
        }

        if (performers.Count < 2)
        {
            wasActive = false;
            visual.Clear();
            return;
        }

        performers.Sort((a, b) => a.x == b.x ? a.y.CompareTo(b.y) : a.x.CompareTo(b.x));
        links.Clear();
        for (int i = 1; i < performers.Count; i++)
        {
            Vector3 end = performers[i];
            var selector = new DuetLinkSelector();
            for (int j = i - 1; j >= 0; j--)
            {
                Vector2 delta = (Vector2)(end - performers[j]);
                if (delta.x > DuetLinkSelector.Range) break;
                selector.Consider(j, delta.sqrMagnitude);
            }
            if (selector.Nearest is { } nearest)
                links.Add((performers[nearest], end));
        }

        if (links.Count > 0 && !wasActive)
        {
            wasActive = true;
            log($"[coop-actions] duet.active links={links.Count} performers={performers.Count}");
        }
        else if (links.Count == 0)
        {
            wasActive = false;
        }
        visual.DrawLinks(links);
    }

    internal void Clear()
    {
        LocalPerforming = false;
        wasActive = false;
        visual.Clear();
    }
}

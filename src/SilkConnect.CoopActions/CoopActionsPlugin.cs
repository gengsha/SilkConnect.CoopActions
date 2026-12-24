// Independent optional expansion plugin for SilkConnect: Co-op Actions & 2-Player Silk Combos.
// Gameplay design & reference origin: https://github.com/JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later).
// Licensed under GNU GPL v3.0 (see LICENSE and docs/licenses/JADEWITHININK-SSMP-LGPL-2.1.txt).

using System;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Bootstrap;
using SilkConnect.Api;
using SilkConnect.CoopActions.Runtime;
using UnityEngine;

namespace SilkConnect.CoopActions;

[BepInPlugin(CoopActionsMetadata.PluginGuid, CoopActionsMetadata.PluginName, CoopActionsMetadata.PluginVersion)]
[BepInDependency("ssmp")]
[BepInDependency("org.silkconnect.room")]
[BepInDependency("org.silkconnect.rescue")]
[BepInDependency("org.silkconnect.ux")]
public sealed class CoopActionsPlugin : BaseUnityPlugin
{
    internal static CoopActionsPlugin? Instance { get; private set; }
    internal CoopActionsSettings? Settings { get; private set; }
    internal CoopActionsNetwork? Network { get; private set; }
    internal CoopActionsCoordinator? Coordinator { get; private set; }

    private bool apiAvailable;
    private bool wired;

    private void Awake()
    {
        Instance = this;
        if (!TryVerifySilkConnectApiPresence(out string silkVersion))
        {
            Logger.LogError(
                $"[coop-actions] SilkConnect {silkVersion} does not expose SilkConnect.Api v{CoopActionsMetadata.RequiredSilkConnectApiVersion}. " +
                $"Please update SilkConnect to >= {CoopActionsMetadata.MinimumSilkConnectVersion}. Expansion disabled safely.");
            return;
        }

        apiAvailable = true;
        InitializeWithApi(silkVersion);
    }

    private static bool TryVerifySilkConnectApiPresence(out string silkConnectVersion)
    {
        silkConnectVersion = "unknown";
        if (!Chainloader.PluginInfos.TryGetValue("org.silkconnect.room", out var info) || info?.Instance == null)
            return false;

        var asm = info.Instance.GetType().Assembly;
        silkConnectVersion = asm.GetName().Version?.ToString(3) ?? "unknown";
        return asm.GetType("SilkConnect.Api.SilkConnectApi", throwOnError: false) != null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void InitializeWithApi(string silkConnectVersion)
    {
        if (SilkConnectApi.ApiVersion < CoopActionsMetadata.RequiredSilkConnectApiVersion)
        {
            apiAvailable = false;
            Logger.LogError(
                $"[coop-actions] Incompatible SilkConnect.Api version {SilkConnectApi.ApiVersion}; " +
                $"expected >= {CoopActionsMetadata.RequiredSilkConnectApiVersion} (SilkConnect >= {CoopActionsMetadata.MinimumSilkConnectVersion}).");
            return;
        }

        Settings = new CoopActionsSettings(Config);
        Network = new CoopActionsNetwork(
            () => Settings.ReadConfiguredHostRules(),
            msg => Logger.LogInfo(msg),
            () => Settings.NotifyChanged());
        Settings.HostRulesChanged += () => Network.RefreshHostRules();
        Coordinator = new CoopActionsCoordinator(Network, Settings, msg => Logger.LogInfo(msg));
        CoopTestProbe.Initialize(Network, Settings, Coordinator, msg => Logger.LogInfo(msg));

        Logger.LogInfo(
            $"[coop-actions] loaded v{CoopActionsMetadata.PluginVersion} proto=v{CoopActionsMetadata.ProtocolVersion} " +
            $"silkConnect={silkConnectVersion} game={Application.version} | " +
            $"gameplay & reference origin: {CoopActionsMetadata.UpstreamSourceRepo} ({CoopActionsMetadata.UpstreamReferenceCommit}, LGPL-2.1-or-later)");

        SilkConnectApi.Ready += TryWire;
        TryWire();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void TryWire()
    {
        if (!apiAvailable || wired || Network == null || Settings == null) return;
        if (SilkConnectApi.Room == null || SilkConnectApi.Transport == null) return;

        Network.Attach(SilkConnectApi.Room, SilkConnectApi.Transport);
        if (SilkConnectApi.Settings != null)
            Settings.RegisterWith(SilkConnectApi.Settings, Network);
        wired = true;
        Logger.LogInfo("[coop-actions] wired to SilkConnect.Api v" + SilkConnectApi.ApiVersion);
    }

    private void Update()
    {
        if (!apiAvailable) return;
        TickWithApi();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void TickWithApi()
    {
        CoopTestProbe.AdvanceFrameIfNeeded();
        if (!wired) TryWire();
        else if (Settings != null && Network != null && SilkConnectApi.Settings != null)
            Settings.RegisterWith(SilkConnectApi.Settings, Network);

        Settings?.TickPostCloseInputGuard();
        Network?.Tick();
        Coordinator?.Tick();
    }

    private void FixedUpdate()
    {
        if (!apiAvailable) return;
        CoopTestProbe.AdvanceFrameIfNeeded();
        Coordinator?.FixedTick();
    }

    private void OnDestroy()
    {
        if (!apiAvailable) return;
        DisposeWithApi();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void DisposeWithApi()
    {
        SilkConnectApi.Ready -= TryWire;
        CoopTestProbe.Dispose();
        Settings?.Unregister();
        Coordinator?.Dispose();
        Network?.Dispose();
    }
}

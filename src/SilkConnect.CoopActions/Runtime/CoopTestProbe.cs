// Strictly isolated RoomTest probe for virtual Coop-key injection, rule bitmask updates,
// and state inspection during visible dual-client automated tests.
// Double-gated by BOTH `--silkconnect-room-test` AND isolated `SC[0-9a-f]{9}` companyName
// (identical boundary to SilkConnect.TestHarness.DebugWarp.TryEnable) — never active in normal gameplay.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using SilkConnect.Api;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace SilkConnect.CoopActions.Runtime;

internal static class CoopTestProbe
{
    private const string CommandFileName = "coopactions.probe.cmd";
    private static readonly Regex IsolatedCompanyRegex = new(@"\ASC[0-9a-f]{9}\z", RegexOptions.Compiled);

    private static bool enabled;
    private static string commandPath = "";
    private static CoopActionsNetwork? network;
    private static CoopActionsSettings? settings;
    private static CoopActionsCoordinator? coordinator;
    private static Action<string>? log;

    private static int lastAdvancedFrame = -1;
    private static KeyCode pendingKey = KeyCode.None;
    private static float pendingPressAt;
    private static float pendingReleaseAt;

    private static KeyCode activeKey = KeyCode.None;
    private static float activeReleaseAt;
    private static int justPressedFrame = -1;

    private static Gamepad? virtualGamepad;
    private static bool pendingL3;
    private static float pendingL3PressAt;
    private static float pendingL3ReleaseAt;
    private static bool activeL3;
    private static float activeL3ReleaseAt;

    internal static bool IsIsolatedRoomTest => enabled;

    internal static void Initialize(
        CoopActionsNetwork net,
        CoopActionsSettings cfg,
        CoopActionsCoordinator coord,
        Action<string> logger)
    {
        enabled = HasRoomTestArgument() && IsolatedCompanyRegex.IsMatch(Application.companyName ?? "");
        if (!enabled) return;

        network = net;
        settings = cfg;
        coordinator = coord;
        log = logger;
        commandPath = Path.Combine(Paths.BepInExRootPath, CommandFileName);
        TryDeleteFile(commandPath);
        ResetVirtualKeys();
        log("[coop-actions] probe.enabled file=" + CommandFileName);
    }

    internal static void AdvanceFrameIfNeeded()
    {
        if (!enabled) return;
        int frame = Time.frameCount;
        if (lastAdvancedFrame == frame) return;
        lastAdvancedFrame = frame;

        float now = Time.unscaledTime;

        if (activeKey != KeyCode.None && now >= activeReleaseAt)
        {
            activeKey = KeyCode.None;
            activeReleaseAt = 0f;
        }

        if (pendingKey != KeyCode.None && now >= pendingPressAt)
        {
            activeKey = pendingKey;
            activeReleaseAt = pendingReleaseAt;
            justPressedFrame = frame;
            pendingKey = KeyCode.None;
            pendingPressAt = 0f;
            pendingReleaseAt = 0f;
        }

        if (activeL3 && now >= activeL3ReleaseAt)
        {
            activeL3 = false;
            activeL3ReleaseAt = 0f;
            PushVirtualGamepadL3(pressed: false);
        }

        if (pendingL3 && now >= pendingL3PressAt)
        {
            pendingL3 = false;
            activeL3 = true;
            activeL3ReleaseAt = pendingL3ReleaseAt;
            pendingL3PressAt = 0f;
            pendingL3ReleaseAt = 0f;
            PushVirtualGamepadL3(pressed: true);
        }

        PollCommandFile(now, frame);
    }

    internal static bool IsKeyHeld(KeyCode key) =>
        enabled && key != KeyCode.None && activeKey == key;

    internal static bool WasKeyDown(KeyCode key) =>
        enabled && key != KeyCode.None && activeKey == key && justPressedFrame == Time.frameCount;

    internal static void Dispose()
    {
        if (!enabled) return;
        TryDeleteFile(commandPath);
        ResetVirtualKeys();
        RemoveVirtualGamepad();
        network?.SetSimulatedLatency(0, 0);
        enabled = false;
        network = null;
        settings = null;
        coordinator = null;
        log = null;
    }

    private static void PollCommandFile(float now, int frame)
    {
        if (string.IsNullOrEmpty(commandPath) || !File.Exists(commandPath)) return;
        string raw;
        try
        {
            raw = File.ReadAllText(commandPath, Encoding.UTF8);
            TryDeleteFile(commandPath);
        }
        catch
        {
            return;
        }

        var lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            ExecuteCommand(line, now, frame);
        }
    }

    private static void ExecuteCommand(string line, float now, int frame)
    {
        var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;

        string verb = parts[0].ToLowerInvariant();
        switch (verb)
        {
            case "key":
                HandleKeyCommand(parts, now, frame);
                break;
            case "gamepad":
                HandleGamepadCommand(parts, now);
                break;
            case "local":
                HandleLocalCommand(parts);
                break;
            case "netdelay":
                HandleNetDelayCommand(parts);
                break;
            case "rules":
                HandleRulesCommand(parts);
                break;
            case "state":
                LogStateSnapshot(parts.Length >= 2 ? parts[1] : "");
                break;
            default:
                log?.Invoke($"[coop-actions] probe.unknown cmd=\"{line}\"");
                break;
        }
    }

    private static void HandleKeyCommand(string[] parts, float now, int frame)
    {
        if (parts.Length >= 2 && string.Equals(parts[1], "release", StringComparison.OrdinalIgnoreCase))
        {
            ResetVirtualKeys();
            log?.Invoke("[coop-actions] probe.key action=release");
            return;
        }

        if (parts.Length < 4)
        {
            log?.Invoke("[coop-actions] probe.key error=badArgs");
            return;
        }

        if (!Enum.TryParse<KeyCode>(parts[1], ignoreCase: true, out var key) || key == KeyCode.None)
        {
            log?.Invoke($"[coop-actions] probe.key error=badKey raw={parts[1]}");
            return;
        }

        string mode = parts[2].ToLowerInvariant();
        if (mode is not ("hold" or "tap"))
        {
            log?.Invoke($"[coop-actions] probe.key error=badMode raw={parts[2]}");
            return;
        }

        if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int durationMs) ||
            durationMs is < 16 or > 15000)
        {
            log?.Invoke($"[coop-actions] probe.key error=badDuration raw={parts[3]}");
            return;
        }

        int delayMs = 0;
        if (parts.Length >= 5 &&
            (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out delayMs) ||
             delayMs is < 0 or > 10000))
        {
            log?.Invoke($"[coop-actions] probe.key error=badDelay raw={parts[4]}");
            return;
        }

        float durSec = durationMs / 1000f;
        if (delayMs == 0)
        {
            pendingKey = KeyCode.None;
            activeKey = key;
            activeReleaseAt = now + durSec;
            justPressedFrame = frame;
        }
        else
        {
            pendingKey = key;
            pendingPressAt = now + delayMs / 1000f;
            pendingReleaseAt = pendingPressAt + durSec;
        }

        log?.Invoke($"[coop-actions] probe.key key={key} mode={mode} ms={durationMs} delayMs={delayMs}");
    }

    private static void HandleRulesCommand(string[] parts)
    {
        if (settings == null || network == null || parts.Length < 2) return;
        string sub = parts[1].ToLowerInvariant();
        switch (sub)
        {
            case "reset":
                settings.ResetDefaults();
                log?.Invoke($"[coop-actions] probe.rules action=reset configured=0x{(ushort)settings.ReadConfiguredHostRules().Flags:X4} effective=0x{(ushort)network.EffectiveRules.Flags:X4}");
                break;

            case "set" when parts.Length >= 3:
                if (TryParseRuleMask(parts[2], out ushort rawMask))
                {
                    settings.ApplyHostRuleMask((CoopActionRuleFlags)rawMask);
                    log?.Invoke($"[coop-actions] probe.rules action=set configured=0x{(ushort)settings.ReadConfiguredHostRules().Flags:X4} effective=0x{(ushort)network.EffectiveRules.Flags:X4}");
                }
                else
                {
                    log?.Invoke($"[coop-actions] probe.rules error=badMask raw={parts[2]}");
                }
                break;

            case "flag" when parts.Length >= 4:
                if (bool.TryParse(parts[3], out bool flagVal) && settings.TrySetHostRuleFlag(parts[2], flagVal))
                {
                    log?.Invoke($"[coop-actions] probe.rules action=flag name={parts[2]} value={flagVal} configured=0x{(ushort)settings.ReadConfiguredHostRules().Flags:X4} effective=0x{(ushort)network.EffectiveRules.Flags:X4}");
                }
                else
                {
                    log?.Invoke($"[coop-actions] probe.rules error=badFlag raw={parts[2]}={parts[3]}");
                }
                break;

            default:
                log?.Invoke($"[coop-actions] probe.rules error=unknownSub raw={sub}");
                break;
        }
    }

    private static void LogStateSnapshot(string tag)
    {
        var hero = HeroController.UnsafeInstance;
        var pd = PlayerData.instance;
        var room = SilkConnectApi.Room;
        var players = SilkConnectApi.Players;

        var vitalsBuilder = new StringBuilder();
        if (room != null && players != null)
        {
            var peers = new List<SilkPeerSnapshot>();
            room.GetSameScenePeers(peers);
            for (int i = 0; i < peers.Count; i++)
            {
                ushort pid = peers[i].PlayerId;
                if (players.TryGetPeerVitals(pid, out var v))
                {
                    if (vitalsBuilder.Length > 0) vitalsBuilder.Append(',');
                    vitalsBuilder.Append($"{pid}:{v.Health}/{v.MaxHealth}");
                }
            }
        }

        var fsmSummary = new StringBuilder();
        if (hero != null)
        {
            var fsms = hero.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < fsms.Length; i++)
            {
                var f = fsms[i];
                if (f == null) continue;
                if (f.FsmName is "Needolin" or "Bind" or "Silk Specials" or "Surface Water Region" or "Roar Lock" ||
                    f.FsmName.IndexOf("Needolin", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (fsmSummary.Length > 0) fsmSummary.Append(',');
                    fsmSummary.Append(f.FsmName).Append('=').Append(f.ActiveStateName);
                }
            }
        }
        bool canNeedolin = hero != null && hero.CanPlayNeedolin();
        bool forceRePress = InputHandler.Instance?.ForceDreamNailRePress == true;
        bool isPerf = false;
        try { isPerf = HeroPerformanceRegion.IsPerforming; } catch { }

        bool bodyHidden = hero != null && hero.TryGetComponent<MeshRenderer>(out var heroMr) && heroMr.forceRenderingOff;
        string tagPart = string.IsNullOrEmpty(tag) ? "" : $" tag={tag}";
        log?.Invoke(
            $"[coop-actions] probe.state{tagPart} state={network?.ClientState} active={network?.IsActive} " +
            $"rules=0x{(ushort)(network?.EffectiveRules.Flags ?? 0):X4} key={settings?.ResolvedKeyboardKey} " +
            $"l3={settings?.LocalGamepadLeftStick} netDelayMs={network?.SimulatedOneWayDelayMs ?? 0} " +
            $"brace={coordinator?.LocalBraceStance} tether={coordinator?.LocalTetherMode} carry={coordinator?.LocalCarryMode} " +
            $"carryReady={coordinator?.LocalCarryReady} aidCast={coordinator?.LocalAidCasting} canBeAided={coordinator?.LocalCanBeAided} " +
            $"crossSilk={coordinator?.LocalCrossSilkJoined} snares={coordinator?.LocalActiveSnareCount ?? 0} " +
            $"guard={coordinator?.LocalGuardActive} guardLinked={coordinator?.LocalGuardLinked} " +
            $"combos={coordinator?.LocalActiveComboCount ?? 0} heldStitch={coordinator?.LocalHeldStitchStance} bodyHidden={bodyHidden} " +
            $"canInput={(hero != null && hero.CanInput())} canNeedolin={canNeedolin} forceRePress={forceRePress} perf={isPerf} fsms=[{fsmSummary}] " +
            $"hp={(pd?.health ?? -1)}/{(pd?.CurrentMaxHealth ?? -1)} silk={(pd?.silk ?? -1)} " +
            $"peerVitals=[{vitalsBuilder}]");
    }

    private static bool TryParseRuleMask(string text, out ushort mask)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ushort.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out mask);
        return ushort.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out mask);
    }

    private static void HandleGamepadCommand(string[] parts, float now)
    {
        if (parts.Length >= 2 && string.Equals(parts[1], "release", StringComparison.OrdinalIgnoreCase))
        {
            pendingL3 = false;
            activeL3 = false;
            activeL3ReleaseAt = 0f;
            PushVirtualGamepadL3(pressed: false);
            log?.Invoke("[coop-actions] probe.gamepad action=release");
            return;
        }
        if (parts.Length >= 2 && string.Equals(parts[1], "remove", StringComparison.OrdinalIgnoreCase))
        {
            RemoveVirtualGamepad();
            log?.Invoke("[coop-actions] probe.gamepad action=remove");
            return;
        }
        if (parts.Length < 4 || !string.Equals(parts[1], "l3", StringComparison.OrdinalIgnoreCase))
        {
            log?.Invoke("[coop-actions] probe.gamepad error=badArgs");
            return;
        }
        string mode = parts[2].ToLowerInvariant();
        if (mode is not ("hold" or "tap"))
        {
            log?.Invoke($"[coop-actions] probe.gamepad error=badMode raw={parts[2]}");
            return;
        }
        if (!int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int durationMs) ||
            durationMs is < 16 or > 15000)
        {
            log?.Invoke($"[coop-actions] probe.gamepad error=badDuration raw={parts[3]}");
            return;
        }
        int delayMs = 0;
        if (parts.Length >= 5 &&
            (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out delayMs) ||
             delayMs is < 0 or > 10000))
        {
            log?.Invoke($"[coop-actions] probe.gamepad error=badDelay raw={parts[4]}");
            return;
        }

        EnsureVirtualGamepad();
        float durSec = durationMs / 1000f;
        if (delayMs == 0)
        {
            pendingL3 = false;
            activeL3 = true;
            activeL3ReleaseAt = now + durSec;
            PushVirtualGamepadL3(pressed: true);
        }
        else
        {
            pendingL3 = true;
            pendingL3PressAt = now + (delayMs / 1000f);
            pendingL3ReleaseAt = pendingL3PressAt + durSec;
        }
        log?.Invoke($"[coop-actions] probe.gamepad button=L3 mode={mode} ms={durationMs} delayMs={delayMs} current={(Gamepad.current != null)}");
    }

    private static void EnsureVirtualGamepad()
    {
        if (virtualGamepad != null && virtualGamepad.added) return;
        virtualGamepad = InputSystem.AddDevice<Gamepad>("CoopActionsTestGamepad");
        virtualGamepad.MakeCurrent();
    }

    private static void PushVirtualGamepadL3(bool pressed)
    {
        if (virtualGamepad == null || !virtualGamepad.added) return;
        virtualGamepad.MakeCurrent();
        var state = new GamepadState { buttons = pressed ? (1u << (int)GamepadButton.LeftStick) : 0u };
        InputSystem.QueueStateEvent(virtualGamepad, state);
    }

    private static void RemoveVirtualGamepad()
    {
        pendingL3 = false;
        activeL3 = false;
        activeL3ReleaseAt = 0f;
        if (virtualGamepad != null)
        {
            try
            {
                if (virtualGamepad.added)
                {
                    InputSystem.QueueStateEvent(virtualGamepad, new GamepadState { buttons = 0u });
                    InputSystem.RemoveDevice(virtualGamepad);
                }
            }
            catch { }
            virtualGamepad = null;
        }
    }

    private static void HandleLocalCommand(string[] parts)
    {
        if (settings == null || parts.Length < 3)
        {
            log?.Invoke("[coop-actions] probe.local error=badArgs");
            return;
        }
        string sub = parts[1].ToLowerInvariant();
        if (sub == "key" && Enum.TryParse<CoopKeyPreset>(parts[2], ignoreCase: true, out var preset))
        {
            settings.SetLocalKeyPreset(preset);
            log?.Invoke($"[coop-actions] probe.local key={settings.ResolvedKeyboardKey} l3={settings.LocalGamepadLeftStick}");
            return;
        }
        if (sub == "l3" && bool.TryParse(parts[2], out bool l3Enabled))
        {
            settings.SetLocalGamepadLeftStick(l3Enabled);
            log?.Invoke($"[coop-actions] probe.local key={settings.ResolvedKeyboardKey} l3={settings.LocalGamepadLeftStick}");
            return;
        }
        log?.Invoke($"[coop-actions] probe.local error=badArg sub={parts[1]} val={parts[2]}");
    }

    private static void HandleNetDelayCommand(string[] parts)
    {
        if (network == null || parts.Length < 2 ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int oneWayMs))
        {
            log?.Invoke("[coop-actions] probe.netdelay error=badArgs");
            return;
        }
        int jitterMs = 0;
        if (parts.Length >= 3)
            int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out jitterMs);
        network.SetSimulatedLatency(oneWayMs, jitterMs);
        log?.Invoke($"[coop-actions] probe.netdelay oneWayMs={network.SimulatedOneWayDelayMs} jitterMs={network.SimulatedJitterMs}");
    }

    private static void ResetVirtualKeys()
    {
        pendingKey = KeyCode.None;
        pendingPressAt = 0f;
        pendingReleaseAt = 0f;
        activeKey = KeyCode.None;
        activeReleaseAt = 0f;
        justPressedFrame = -1;
    }

    private static bool HasRoomTestArgument()
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
            if (string.Equals(args[i], "--silkconnect-room-test", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }
}

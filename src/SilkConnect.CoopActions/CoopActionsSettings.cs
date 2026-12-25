// Configuration bindings and native SilkConnect F8 extension sub-page registration.
// Gameplay design & rule options originate from JadeWithinInk/SSMP (commit 24335cf, LGPL-2.1-or-later).

using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using GlobalEnums;
using SilkConnect.Api;
using UnityEngine;

namespace SilkConnect.CoopActions;

internal sealed class CoopActionsSettings
{
    private readonly ConfigFile config;
    private readonly ConfigEntry<bool> masterEnabled;
    private readonly ConfigEntry<bool> coopBounce;
    private readonly ConfigEntry<bool> coopTether;
    private readonly ConfigEntry<bool> coopAid;
    private readonly ConfigEntry<bool> coopCarry;
    private readonly ConfigEntry<bool> coopCocoonCrawl;
    private readonly ConfigEntry<bool> coopClash;
    private readonly ConfigEntry<bool> coopGuard;
    private readonly ConfigEntry<bool> coopCrossSilk;
    private readonly ConfigEntry<bool> coopDuet;
    private readonly ConfigEntry<bool> coopSilkCombos;
    private readonly ConfigEntry<CoopKeyPreset> coopKeyPreset;
    private readonly ConfigEntry<bool> gamepadLeftStick;

    private ISilkSettingsHost? host;
    private bool registered;
    private bool suppressHostRuleEvents;
    private float restoreInputHandlerUntil;

    internal event Action? HostRulesChanged;

    internal CoopActionsSettings(ConfigFile config)
    {
        this.config = config;

        masterEnabled = config.Bind("HostRules", "Enabled", true,
            "Master host toggle for Co-op Actions & Silk Combos expansion.");
        coopBounce = config.Bind("HostRules", "CoopBounce", true,
            "Allow Needle Brace / Co-op Bounce (借力跳跃).");
        coopTether = config.Bind("HostRules", "CoopTether", true,
            "Allow Silk Tether pull across room (灵丝牵引).");
        coopAid = config.Bind("HostRules", "CoopAid", true,
            "Allow Assist Heal for injured nearby teammates (援助回血).");
        coopCarry = config.Bind("HostRules", "CoopCarry", true,
            "Allow grabbing and throwing teammates (抓起与抛出队友).");
        coopCocoonCrawl = config.Bind("HostRules", "CoopCocoonCrawl", true,
            "Allow Rescue Cocoon crawling & rebirth effects (救援茧蠕动与破茧演出).");
        coopClash = config.Bind("HostRules", "CoopClash", true,
            "Allow friendly needle clash sparks & audio (互相碰针).");
        coopGuard = config.Bind("HostRules", "CoopGuard", true,
            "Allow Co-op Guard & Dual Perfect Parry (协同格挡与双人完美格挡).");
        coopCrossSilk = config.Bind("HostRules", "CoopCrossSilk", true,
            "Allow Cross Silk link & aerial wing-bind slams (交叉丝线与缠翅坠地).");
        coopDuet = config.Bind("HostRules", "CoopDuet", true,
            "Allow Needolin duet resonance effects (合奏共鸣).");
        coopSilkCombos = config.Bind("HostRules", "CoopSilkCombos", true,
            "Allow 2-player Silk Skill combos (双人灵丝组合技).");

        coopKeyPreset = config.Bind("LocalInput", "CoopKey", CoopKeyPreset.G,
            "Local keyboard binding for the Co-op Action key (default G).");
        gamepadLeftStick = config.Bind("LocalInput", "GamepadLeftStick", true,
            "Allow pressing Gamepad Left Stick (L3) as the Co-op Action key.");

        foreach (var entry in new[]
        {
            masterEnabled, coopBounce, coopTether, coopAid, coopCarry,
            coopCocoonCrawl, coopClash, coopGuard, coopCrossSilk, coopDuet, coopSilkCombos
        })
        {
            entry.SettingChanged += OnHostRuleEntryChanged;
        }
    }

    private void OnHostRuleEntryChanged(object sender, EventArgs e)
    {
        if (!suppressHostRuleEvents)
            HostRulesChanged?.Invoke();
    }

    internal bool ApplyHostRuleMask(CoopActionRuleFlags flags)
    {
        flags &= CoopActionRuleFlags.All;
        suppressHostRuleEvents = true;
        try
        {
            masterEnabled.Value = (flags & CoopActionRuleFlags.MasterEnabled) != 0;
            coopBounce.Value = (flags & CoopActionRuleFlags.CoopBounce) != 0;
            coopTether.Value = (flags & CoopActionRuleFlags.CoopTether) != 0;
            coopAid.Value = (flags & CoopActionRuleFlags.CoopAid) != 0;
            coopCarry.Value = (flags & CoopActionRuleFlags.CoopCarry) != 0;
            coopCocoonCrawl.Value = (flags & CoopActionRuleFlags.CoopCocoonCrawl) != 0;
            coopClash.Value = (flags & CoopActionRuleFlags.CoopClash) != 0;
            coopGuard.Value = (flags & CoopActionRuleFlags.CoopGuard) != 0;
            coopCrossSilk.Value = (flags & CoopActionRuleFlags.CoopCrossSilk) != 0;
            coopDuet.Value = (flags & CoopActionRuleFlags.CoopDuet) != 0;
            coopSilkCombos.Value = (flags & CoopActionRuleFlags.CoopSilkCombos) != 0;
            config.Save();
        }
        finally
        {
            suppressHostRuleEvents = false;
        }
        HostRulesChanged?.Invoke();
        NotifyChanged();
        return true;
    }

    internal bool TrySetHostRuleFlag(string flagName, bool value)
    {
        if (!Enum.TryParse<CoopActionRuleFlags>(flagName, ignoreCase: true, out var flag))
            return false;
        ConfigEntry<bool>? entry = flag switch
        {
            CoopActionRuleFlags.MasterEnabled => masterEnabled,
            CoopActionRuleFlags.CoopBounce => coopBounce,
            CoopActionRuleFlags.CoopTether => coopTether,
            CoopActionRuleFlags.CoopAid => coopAid,
            CoopActionRuleFlags.CoopCarry => coopCarry,
            CoopActionRuleFlags.CoopCocoonCrawl => coopCocoonCrawl,
            CoopActionRuleFlags.CoopClash => coopClash,
            CoopActionRuleFlags.CoopGuard => coopGuard,
            CoopActionRuleFlags.CoopCrossSilk => coopCrossSilk,
            CoopActionRuleFlags.CoopDuet => coopDuet,
            CoopActionRuleFlags.CoopSilkCombos => coopSilkCombos,
            _ => null
        };
        if (entry == null) return false;
        suppressHostRuleEvents = true;
        try
        {
            entry.Value = value;
            config.Save();
        }
        finally
        {
            suppressHostRuleEvents = false;
        }
        HostRulesChanged?.Invoke();
        NotifyChanged();
        return true;
    }

    internal void ResetDefaults()
    {
        suppressHostRuleEvents = true;
        try
        {
            masterEnabled.Value = true;
            coopBounce.Value = true;
            coopTether.Value = true;
            coopAid.Value = true;
            coopCarry.Value = true;
            coopCocoonCrawl.Value = true;
            coopClash.Value = true;
            coopGuard.Value = true;
            coopCrossSilk.Value = true;
            coopDuet.Value = true;
            coopSilkCombos.Value = true;
            coopKeyPreset.Value = CoopKeyPreset.G;
            gamepadLeftStick.Value = true;
            config.Save();
        }
        finally
        {
            suppressHostRuleEvents = false;
        }
        HostRulesChanged?.Invoke();
        NotifyChanged();
    }

    internal CoopKeyPreset LocalKeyPreset => CoopKeyPresets.Normalize((int)coopKeyPreset.Value);
    internal bool LocalGamepadLeftStick => gamepadLeftStick.Value;

    internal void SetLocalKeyPreset(CoopKeyPreset preset)
    {
        coopKeyPreset.Value = CoopKeyPresets.Normalize((int)preset);
        config.Save();
        NotifyChanged();
    }

    internal void SetLocalGamepadLeftStick(bool enabled)
    {
        gamepadLeftStick.Value = enabled;
        config.Save();
        NotifyChanged();
    }

    internal KeyCode ResolvedKeyboardKey => LocalKeyPreset switch
    {
        CoopKeyPreset.G => KeyCode.G,
        CoopKeyPreset.H => KeyCode.H,
        CoopKeyPreset.V => KeyCode.V,
        CoopKeyPreset.X => KeyCode.X,
        CoopKeyPreset.Tab => KeyCode.Tab,
        _ => KeyCode.None
    };

    internal CoopActionHostRules ReadConfiguredHostRules()
    {
        var flags = CoopActionRuleFlags.None;
        if (masterEnabled.Value) flags |= CoopActionRuleFlags.MasterEnabled;
        if (coopBounce.Value) flags |= CoopActionRuleFlags.CoopBounce;
        if (coopTether.Value) flags |= CoopActionRuleFlags.CoopTether;
        if (coopAid.Value) flags |= CoopActionRuleFlags.CoopAid;
        if (coopCarry.Value) flags |= CoopActionRuleFlags.CoopCarry;
        if (coopCocoonCrawl.Value) flags |= CoopActionRuleFlags.CoopCocoonCrawl;
        if (coopClash.Value) flags |= CoopActionRuleFlags.CoopClash;
        if (coopGuard.Value) flags |= CoopActionRuleFlags.CoopGuard;
        if (coopCrossSilk.Value) flags |= CoopActionRuleFlags.CoopCrossSilk;
        if (coopDuet.Value) flags |= CoopActionRuleFlags.CoopDuet;
        if (coopSilkCombos.Value) flags |= CoopActionRuleFlags.CoopSilkCombos;
        return new CoopActionHostRules(flags);
    }

    internal void RegisterWith(ISilkSettingsHost settingsHost, CoopActionsNetwork network)
    {
        if (registered) return;
        host = settingsHost;
        registered = true;

        var descriptor = new SilkExtensionPageDescriptor(
            id: CoopActionsMetadata.PluginGuid,
            title: "合作玩法拓展包（CoopActions）",
            entryLabel: "合作玩法拓展包  —  来源: JadeWithinInk/SSMP",
            entryDescription: "配置多人合作动作、双人灵丝组合技及本机合作键。玩法创意与参考实现源自 JadeWithinInk/SSMP（LGPL-2.1），支持单边安装自动休眠。",
            attributionNotice: CoopActionsMetadata.InGameAttributionBanner,
            getItems: () => BuildItems(network),
            getStatusBanner: network.FormatStatusBanner,
            onClosed: () => restoreInputHandlerUntil = Time.unscaledTime + 0.6f);

        settingsHost.RegisterExtensionPage(descriptor);
    }

    // SilkConnect 0.2.5 NativeMenuHost.RestoreGameplayInputAndDimmer calls InputHandler.StopUIInput()
    // when closing F8 in-game, which leaves InputHandler.acceptingInput=false (disabling Esc pause
    // and blocking InputHandler.PlayingInput from clearing ForceDreamNailRePress after Needolin).
    // Self-heal once gameplay is cleanly resumed after closing our F8 extension sub-page.
    internal void TickPostCloseInputGuard()
    {
        if (restoreInputHandlerUntil <= 0f) return;
        if (Time.unscaledTime > restoreInputHandlerUntil)
        {
            restoreInputHandlerUntil = 0f;
            return;
        }
        var gm = GameManager.UnsafeInstance;
        var hero = HeroController.UnsafeInstance;
        var ih = InputHandler.Instance;
        if (gm == null || hero == null || ih == null) return;
        if (gm.GameState == GameState.PLAYING && !gm.isPaused && !gm.IsInSceneTransition &&
            UIManager.instance is { uiState: UIState.PLAYING } &&
            hero.acceptingInput && !hero.controlReqlinquished && !ih.acceptingInput)
        {
            ih.StartAcceptingInput();
            restoreInputHandlerUntil = 0f;
        }
    }

    internal void NotifyChanged() => host?.NotifyExtensionSettingsChanged();

    internal void Unregister()
    {
        if (!registered || host == null) return;
        host.UnregisterExtensionPage(CoopActionsMetadata.PluginGuid);
        registered = false;
        host = null;
    }

    private IReadOnlyList<SilkExtensionSettingItem> BuildItems(CoopActionsNetwork network)
    {
        bool ShowEffective(CoopActionRuleFlags flag, ConfigEntry<bool> entry)
        {
            if (SilkConnectApi.Room is { IsConnected: true, IsHost: false } &&
                network.ClientState == CoopSessionCapabilityState.Active)
                return network.EffectiveRules.HasRaw(flag);
            return entry.Value;
        }

        void SetHostEntry(ConfigEntry<bool> entry, bool value)
        {
            entry.Value = value;
            config.Save();
        }

        bool MasterOn() => ShowEffective(CoopActionRuleFlags.MasterEnabled, masterEnabled);

        return new List<SilkExtensionSettingItem>
        {
            new(
                "coopactions.key",
                "本机合作键（键盘）",
                "触发借力跳、牵引、援护回血、抓队友与交叉丝线的键盘快捷键（默认 G，与 SilkConnect F1/F3/F6/F8/F9/F10 零冲突）。",
                SilkExtensionSettingCategory.Local,
                SilkExtensionSettingKind.Choice,
                CoopKeyPresets.Labels,
                () => (int)LocalKeyPreset,
                idx =>
                {
                    coopKeyPreset.Value = CoopKeyPresets.Normalize(idx);
                    config.Save();
                }),

            SilkExtensionSettingItem.Toggle(
                "coopactions.gamepadL3",
                "本机合作键（手柄左摇杆 L3）",
                "启用后可按手柄左摇杆（L3）作为合作键，与键盘合作键互不冲突。",
                SilkExtensionSettingCategory.Local,
                () => gamepadLeftStick.Value,
                val =>
                {
                    gamepadLeftStick.Value = val;
                    config.Save();
                }),

            SilkExtensionSettingItem.Toggle(
                "coopactions.master",
                "房主规则：启用合作玩法拓展包",
                "总开关。开房后自动同步给已安装拓展包的队友并锁定；未安装拓展包的队友仍可正常联机不受影响。",
                SilkExtensionSettingCategory.HostRule,
                MasterOn,
                val => SetHostEntry(masterEnabled, val)),

            SilkExtensionSettingItem.Toggle(
                "coopactions.bounce",
                "借力跳跃（地面/空中架针）",
                "按合作键+下或空中长按合作键架针，队友下劈弹高；不造成伤害、不回丝。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopBounce, coopBounce),
                val => SetHostEntry(coopBounce, val),
                isEditable: MasterOn,
                indented: true),

            SilkExtensionSettingItem.Toggle(
                "coopactions.tether",
                "灵丝牵引（同房拖拽）",
                "站稳按合作键+上向同房队友出针直线拖拽；Boss 战与锁门遭遇战期间自动停用。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopTether, coopTether),
                val => SetHostEntry(coopTether, val),
                isEditable: MasterOn,
                indented: true),

            SilkExtensionSettingItem.Toggle(
                "coopactions.aid",
                "援助回血",
                "按住合作键面向附近受伤队友按回血键，耗一次敷丝灵丝替对方恢复最多 2 格。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopAid, coopAid),
                val => SetHostEntry(coopAid, val),
                isEditable: MasterOn,
                indented: true),

            SilkExtensionSettingItem.Toggle(
                "coopactions.carry",
                "抓起与抛出队友",
                "安全处靠近队友轻按合作键抓起挂身侧，再按抛出；灵丝充足时队友可顺势使出丝刃冲刺。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopCarry, coopCarry),
                val => SetHostEntry(coopCarry, val),
                isEditable: MasterOn,
                indented: true),

            SilkExtensionSettingItem.Toggle(
                "coopactions.cocoonCrawl",
                "救援茧蠕动与破茧演出",
                "倒地未观战时可在安全平地小幅蠕动，获救时播放破茧动画与音效。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopCocoonCrawl, coopCocoonCrawl),
                val => SetHostEntry(coopCocoonCrawl, val),
                isEditable: MasterOn,
                indented: true),

            SilkExtensionSettingItem.Toggle(
                "coopactions.clash",
                "互相碰针",
                "与队友面对面挥针相碰迸出火花和金属声，不造成伤害、击退或回丝。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopClash, coopClash),
                val => SetHostEntry(coopClash, val),
                isEditable: MasterOn,
                indented: true),

            SilkExtensionSettingItem.Toggle(
                "coopactions.guard",
                "协同格挡与双人完美格挡",
                "近战拼刀短暂守护附近队友，0.3 秒内双人拼刀同一敌人触发金丝共鸣与反击。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopGuard, coopGuard),
                val => SetHostEntry(coopGuard, val),
                isEditable: MasterOn,
                indented: true),

            SilkExtensionSettingItem.Toggle(
                "coopactions.crossSilk",
                "交叉丝线与缠翅坠地",
                "按合作键+攻击自动连线同房队友，触线伤敌并可缠翅坠地束缚普通飞怪（Boss 免疫束缚）。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopCrossSilk, coopCrossSilk),
                val => SetHostEntry(coopCrossSilk, val),
                isEditable: MasterOn,
                indented: true),

            SilkExtensionSettingItem.Toggle(
                "coopactions.duet",
                "合奏共鸣",
                "靠近队友共同演奏 Needolin 时增加灵丝粒子与短和声。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopDuet, coopDuet),
                val => SetHostEntry(coopDuet, val),
                isEditable: MasterOn,
                indented: true),

            SilkExtensionSettingItem.Toggle(
                "coopactions.silkCombos",
                "双人灵丝组合技",
                "启用双生风暴、穿云破阵、贯天螺旋矛、风暴共御、万象归墟、双面绣、天罗地网、断弦斩与双生蚕茧（全部经 SilkConnect 权威结算）。",
                SilkExtensionSettingCategory.HostRule,
                () => ShowEffective(CoopActionRuleFlags.CoopSilkCombos, coopSilkCombos),
                val => SetHostEntry(coopSilkCombos, val),
                isEditable: MasterOn,
                indented: true)
        };
    }
}

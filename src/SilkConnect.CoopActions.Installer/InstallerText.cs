// Provenance: Adapted from SilkConnect (src/SilkConnect.Installer/InstallerText.cs, GPL-3.0-only;
// originally adapted from HollowConnect v0.3.3, GPL-3.0-only) for SilkConnect.CoopActions.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace SilkConnect.CoopActions.Installer;

internal static class InstallerText {
    internal static string Language = Normalize(CultureInfo.CurrentUICulture.Name);

    private static readonly Dictionary<string, (string En, string Ja)> Entries = new Dictionary<string, (string En, string Ja)>(StringComparer.Ordinal) {
        ["SilkConnect.CoopActions 安装器"] = ("SilkConnect.CoopActions Installer", "SilkConnect.CoopActions インストーラー"),
        ["安装 SilkConnect.CoopActions 合作动作拓展包"] = ("Install SilkConnect.CoopActions Expansion", "SilkConnect.CoopActions 協力アクション拡張をインストール"),
        ["自动识别各盘 Steam 游戏库。前置要求：已安装 SilkConnect >= 0.2.5（本拓展包不含主模组或 BepInEx）。"] = (
            "Automatically detects Steam libraries across drives. Prerequisite: SilkConnect >= 0.2.5 must already be installed (this pack does not bundle SilkConnect or BepInEx).",
            "各ドライブの Steam ライブラリを自動検出します。前提条件：SilkConnect >= 0.2.5 の事前導入が必要です（本体や BepInEx は同梱しません）。"),
        ["选择游戏…"] = ("Browse...", "ゲームを選択…"),
        ["重新查找"] = ("Rescan", "再検索"),
        ["重新检查"] = ("Recheck", "再チェック"),
        ["安装 / 更新"] = ("Install / Update", "インストール / 更新"),
        ["卸载并恢复"] = ("Uninstall & Restore", "アンインストールと復元"),
        ["安装前请关闭游戏。卸载仅移除本拓展包，不影响 SilkConnect 与存档。"] = (
            "Close the game before installing. Uninstall removes only this expansion and preserves SilkConnect and saves.",
            "インストール前にゲームを閉じてください。アンインストールは本拡張のみ削除し、SilkConnect とセーブは保持します。"),
        ["正在查找 Steam 游戏库…"] = ("Searching Steam libraries...", "Steam ライブラリを検索中…"),
        ["已找到游戏，正在检查 SilkConnect 前置版本…"] = ("Game found. Checking SilkConnect prerequisite...", "ゲームを検出しました。SilkConnect の前提条件を確認中…"),
        ["前置检查通过，点击“安装 / 更新”即可。"] = ("Prerequisite OK. Click \"Install / Update\" to continue.", "前提条件OK。「インストール / 更新」をクリックしてください。"),
        ["前置检查未通过：需要 SilkConnect >= {0}，请先通过上方引导下载并安装主模组。"] = (
            "Prerequisite failed: SilkConnect >= {0} is required. Use the guide above to download and install SilkConnect first.",
            "前提条件未達：SilkConnect >= {0} が必要です。上の案内から先に本体をダウンロード・導入してください。"),
        ["找到多个游戏副本，请从列表选择要安装的目录。"] = ("Multiple game installations found. Select one from the list.", "複数のゲームが見つかりました。一覧から対象フォルダを選択してください。"),
        ["未自动找到游戏，请点击“选择游戏…”找到 Hollow Knight Silksong.exe。"] = (
            "Game not found automatically. Click \"Browse...\" to select Hollow Knight Silksong.exe.",
            "ゲームが自動検出されませんでした。「ゲームを選択…」から Hollow Knight Silksong.exe を指定してください。"),
        ["自动查找失败，可手动选择游戏。"] = ("Auto-detection failed. You can choose the game folder manually.", "自動検出に失敗しました。手動でゲームを選択してください。"),
        ["已选择游戏，正在检查 SilkConnect 前置版本…"] = ("Game selected. Checking SilkConnect prerequisite...", "ゲームを選択しました。SilkConnect の前提条件を確認中…"),
        ["选择《空洞骑士：丝之歌》的 Hollow Knight Silksong.exe"] = (
            "Select Hollow Knight Silksong.exe",
            "Hollow Knight: Silksong の Hollow Knight Silksong.exe を選択"),
        ["所选目录不是《空洞骑士：丝之歌》游戏目录，请重新选择。"] = (
            "The selected folder is not a Hollow Knight: Silksong game directory.",
            "選択されたフォルダは Hollow Knight: Silksong のゲームディレクトリではありません。"),
        ["正在完成操作，请稍候。"] = ("Operation in progress, please wait.", "処理を実行中です。しばらくお待ちください。"),
        ["正在校验 SilkConnect 前置、备份并安装…"] = ("Verifying SilkConnect prerequisite, backing up, and installing...", "SilkConnect の前提確認・バックアップ・インストール中…"),
        ["正在卸载合作动作拓展包…"] = ("Uninstalling SilkConnect.CoopActions...", "SilkConnect.CoopActions をアンインストール中…"),
        ["安装完成！启动游戏后按 F8 进入「合作玩法拓展包」即可配置快捷键与房规。"] = (
            "Installation complete! Press F8 in-game and open the CoopActions sub-page to configure keybinds and host rules.",
            "インストール完了！ゲーム内で F8 を開き、「協力プレイ拡張」からキー設定やホストルールを変更できます。"),
        ["安装完成（提示：游戏版本哈希与已验证版本不同，已按 BepInEx 模式完成安装）。"] = (
            "Installation complete (note: game assembly hash differs from verified target; installed via BepInEx).",
            "インストール完了（注意：ゲームバージョンが検証済み対象と異なりますが、BepInEx経由で配置しました）。"),
        ["安装失败：未检测到满足要求的 SilkConnect (>= {0})，请先下载安装主模组。"] = (
            "Installation failed: SilkConnect (>= {0}) was not satisfied. Please download and install SilkConnect first.",
            "インストール失敗：必要な SilkConnect (>= {0}) が見つかりません。先に本体を導入してください。"),
        ["卸载完成，SilkConnect 主模组与当前存档已保留。"] = (
            "Uninstall complete. SilkConnect and current saves were preserved.",
            "アンインストール完了。SilkConnect 本体と現在のセーブデータは保持されました。"),
        ["操作失败，请查看下方日志。"] = ("Operation failed. See the log below.", "操作に失敗しました。下のログを確認してください。"),
        ["操作失败，请查看下方日志。 写入权限不足时，请右键安装器选择“以管理员身份运行”。"] = (
            "Operation failed. See the log below. If access was denied, right-click the installer and run as Administrator.",
            "操作に失敗しました。書き込み権限が不足している場合は、インストーラーを管理者として実行してください。"),
        ["操作未完成，请查看下方日志。"] = ("Operation did not finish. See the log below.", "操作が完了しませんでした。下のログを確認してください。"),
        ["请先完整解压安装包，保留安装器旁的所有文件。"] = (
            "Please extract the entire archive first and keep all files alongside the installer.",
            "アーカイブをすべて展開し、インストーラーと同じフォルダに全ファイルを残してください。"),
        ["日志："] = ("Log: ", "ログ: "),
        ["卸载 SilkConnect.CoopActions"] = ("Uninstall SilkConnect.CoopActions", "SilkConnect.CoopActions をアンインストール"),
        ["确定要卸载合作动作拓展包吗？\r\n仅移除 SilkConnect.CoopActions，不会影响 SilkConnect 主模组、BepInEx、其他模组或当前游戏存档。"] = (
            "Uninstall the SilkConnect.CoopActions expansion?\r\nOnly CoopActions files will be removed; SilkConnect, BepInEx, other mods, and your current saves will NOT be touched.",
            "SilkConnect.CoopActions 拡張をアンインストールしますか？\r\n本拡張のみ削除され、SilkConnect 本体・BepInEx・他Mod・現在のセーブデータは変更されません。"),
        ["确定"] = ("OK", "OK"),
        ["取消"] = ("Cancel", "キャンセル"),
        ["关闭"] = ("Close", "閉じる"),

        // Live prerequisite banner
        ["请选择有效的《空洞骑士：丝之歌》游戏目录以检查 SilkConnect (>= 0.2.5) 前置环境。"] = (
            "Select a valid Hollow Knight: Silksong directory to check SilkConnect (>= 0.2.5).",
            "有効な Hollow Knight: Silksong フォルダを選択すると SilkConnect (>= 0.2.5) を確認します。"),
        ["正在检查 SilkConnect 与 BepInEx 环境…"] = ("Checking SilkConnect and BepInEx environment...", "SilkConnect と BepInEx の環境を確認中…"),
        ["前置检查通过：已检测到 SilkConnect {0}（BepInEx {1}），可直接安装本拓展包。"] = (
            "Prerequisite OK: Detected SilkConnect {0} (BepInEx {1}). Ready to install CoopActions.",
            "前提条件OK：SilkConnect {0}（BepInEx {1}）を検出しました。拡張パックをインストールできます。"),
        ["前置检查通过：已检测到 SilkConnect {0}（BepInEx {1}），当前已安装 CoopActions {2}，可原地更新或卸载。"] = (
            "Prerequisite OK: Detected SilkConnect {0} (BepInEx {1}). CoopActions {2} is already installed (ready to update or uninstall).",
            "前提条件OK：SilkConnect {0}（BepInEx {1}）を検出。CoopActions {2} は導入済みです（上書き更新・アンインストール可）。"),
        ["前置检查未通过：未检测到 BepInEx 与 SilkConnect（需要 >= {0}）。请先下载并安装 SilkConnect 主模组！"] = (
            "Prerequisite FAILED: Neither BepInEx nor SilkConnect (>= {0}) was found. Please download and install SilkConnect first!",
            "前提条件不足：BepInEx と SilkConnect（>= {0}）が未導入です。先に SilkConnect 本体をダウンロードして導入してください！"),
        ["前置检查未通过：当前仅检测到 BepInEx {0}，未找到 SilkConnect（需要 >= {1}）。请先下载并安装 SilkConnect 主模组！"] = (
            "Prerequisite FAILED: BepInEx {0} found, but SilkConnect (>= {1}) is missing. Please download and install SilkConnect first!",
            "前提条件不足：BepInEx {0} はありますが、SilkConnect（>= {1}）が見つかりません。先に SilkConnect 本体を導入してください！"),
        ["前置检查未通过：当前 SilkConnect 版本为 {0}，低于要求的 {1}！请先更新 SilkConnect 至 {1} 及以上版本。"] = (
            "Prerequisite FAILED: Installed SilkConnect {0} is older than required {1}! Please update SilkConnect to {1} or newer first.",
            "前提条件不足：現在の SilkConnect は {0} で、必要な {1} 未満です！先に SilkConnect を {1} 以上に更新してください。"),
        ["前置检查未通过：BepInEx 环境不完整或不兼容（{0}）。请先使用 SilkConnect >= {1} 官方一键安装器修复或重新安装。"] = (
            "Prerequisite FAILED: BepInEx is incomplete or incompatible ({0}). Please install or repair using the official SilkConnect >= {1} installer.",
            "前提条件不足：BepInEx 環境が不完全または非互換です（{0}）。SilkConnect >= {1} 公式インストーラーで導入・修復してください。"),
        ["前置检查未通过：检测到多份 SilkConnect.dll（{0}）。请删除重复文件或使用 SilkConnect 官方安装器重装。"] = (
            "Prerequisite FAILED: Multiple copies of SilkConnect.dll found ({0}). Remove duplicates or reinstall via the official SilkConnect installer.",
            "前提条件不足：複数の SilkConnect.dll が検出されました（{0}）。重複を削除するか公式インストーラーで再導入してください。"),
        ["前置检查未通过：无法读取 SilkConnect.dll 版本信息（可能已损坏）。请重新下载安装 SilkConnect >= {0}。"] = (
            "Prerequisite FAILED: Could not read version info from SilkConnect.dll (file may be corrupted). Please reinstall SilkConnect >= {0}.",
            "前提条件不足：SilkConnect.dll のバージョン情報を読み取れません（破損の可能性）。SilkConnect >= {0} を再導入してください。"),

        // Inline download guide bar & buttons
        ["SilkConnect 主模组下载引导（前置要求 >= {0}，内置 BepInEx）："] = (
            "SilkConnect Download Guide (Requires >= {0}, includes BepInEx):",
            "SilkConnect 本体ダウンロード案内（前提 >= {0}、BepInEx 同梱）："),
        ["下载 SilkConnect (>= {0})…"] = ("Download SilkConnect (>= {0})...", "SilkConnect (>= {0}) をダウンロード…"),
        ["查看下载引导"] = ("Install Guide", "導入ガイドを見る"),
        ["复制下载链接"] = ("Copy Link", "リンクをコピー"),
        ["已打开 SilkConnect 官方下载页。安装完成后请点击“重新检查”。"] = (
            "Opened the SilkConnect download page. Click \"Recheck\" after installing SilkConnect.",
            "SilkConnect 公式ダウンロードページを開きました。導入後に「再チェック」を押してください。"),
        ["无法自动打开浏览器，已将下载链接复制到剪贴板："] = (
            "Could not launch browser automatically; download URL copied to clipboard: ",
            "ブラウザを自動で開けなかったため、ダウンロードURLをコピーしました："),
        ["已复制 SilkConnect 下载链接到剪贴板："] = (
            "Copied SilkConnect download link to clipboard: ",
            "SilkConnect のダウンロードリンクをクリップボードにコピーしました："),
        ["已复制！"] = ("Copied!", "コピー完了！"),

        // Download & Prerequisite Failure modal dialog
        ["安装失败 — 需要 SilkConnect >= {0}"] = ("Installation Failed — SilkConnect >= {0} Required", "インストール失敗 — SilkConnect >= {0} が必要です"),
        ["SilkConnect 下载与安装引导"] = ("SilkConnect Download & Install Guide", "SilkConnect ダウンロード・導入ガイド"),
        ["安装已中止：未满足 SilkConnect >= {0} 前置要求！"] = (
            "Installation aborted: SilkConnect >= {0} prerequisite not met!",
            "インストールを中止しました：SilkConnect >= {0} の前提条件を満たしていません！"),
        ["本拓展包依赖 SilkConnect >= {0} 联机主模组"] = (
            "This expansion requires SilkConnect >= {0}",
            "本拡張パックには SilkConnect >= {0} 本体が必要です"),
        ["当前检测：{0}\r\n最低要求：SilkConnect >= {1}（含 BepInEx 5）\r\n诊断说明：{2}"] = (
            "Detected: {0}\r\nMinimum Required: SilkConnect >= {1} (with BepInEx 5)\r\nDetails: {2}",
            "検出状態：{0}\r\n必要条件：SilkConnect >= {1}（BepInEx 5 含む）\r\n詳細：{2}"),
        ["未检测到 SilkConnect"] = ("SilkConnect not found", "SilkConnect 未検出"),
        ["如何下载并安装 / 更新 SilkConnect：\r\n" +
         "1. 点击下方「打开 SilkConnect 下载页」，下载最新版 SilkConnect-x.y.z-windows.zip（版本号需 >= {0}，不要下载 Source code）。\r\n" +
         "2. 完整解压后先关闭游戏，双击运行其中的「一键安装.exe」即可自动安装或更新主模组（已内置适配的 BepInEx 5 与 SSMP）。\r\n" +
         "3. 主模组安装完成后，回到本安装器点击「重新检查」，确认变为绿色提示后再点击「安装 / 更新」。"] = (
            "How to download and install / update SilkConnect:\r\n" +
            "1. Click \"Open SilkConnect Download Page\" below and download SilkConnect-x.y.z-windows.zip (version >= {0}; do NOT download Source code).\r\n" +
            "2. Extract the archive completely, close the game, and run its one-click installer (bundles BepInEx 5 and SSMP automatically).\r\n" +
            "3. Return to this installer, click \"Recheck\" until the banner turns green, then click \"Install / Update\".",
            "SilkConnect 本体のダウンロード・導入手順：\r\n" +
            "1. 下の「SilkConnect ダウンロードページを開く」から最新の SilkConnect-x.y.z-windows.zip（バージョン >= {0}、Source code 不可）を入手します。\r\n" +
            "2. ZIP をすべて展開してゲームを閉じ、同梱のワンクリックインストーラーを実行します（BepInEx 5 と SSMP も自動導入されます）。\r\n" +
            "3. 完了後この画面に戻り、「再チェック」で緑色の表示を確認してから「インストール / 更新」を押してください。"),
        ["官方下载页（Releases）："] = ("Official Download (Releases):", "公式ダウンロード（Releases）："),
        ["项目主页（GitHub）："] = ("Project Home (GitHub):", "プロジェクトページ（GitHub）："),
        ["打开 SilkConnect 下载页"] = ("Open SilkConnect Download Page", "SilkConnect ダウンロードページを開く"),

        // Reason codes
        ["OK"] = ("Prerequisite satisfied", "前提条件を満たしています"),
        ["NotInstalled"] = ("BepInEx and SilkConnect are not installed", "BepInEx と SilkConnect が未導入です"),
        ["BepInEx6Detected"] = ("BepInEx 6 detected (incompatible with SilkConnect)", "BepInEx 6 を検出（SilkConnect 非対応）"),
        ["MissingBepInExCoreDll"] = ("Incomplete BepInEx (missing BepInEx.dll)", "不完全な BepInEx（BepInEx.dll 不足）"),
        ["UnreadableBepInExDll"] = ("Corrupted or unreadable BepInEx.dll", "破損した BepInEx.dll"),
        ["UnsupportedBepInExMajor"] = ("Unsupported BepInEx major version (requires BepInEx 5)", "非対応の BepInEx メジャーバージョン（5系が必要）"),
        ["MissingWinhttpDll"] = ("Missing Doorstop winhttp.dll", "winhttp.dll 不足"),
        ["MissingDoorstopConfig"] = ("Missing doorstop_config.ini", "doorstop_config.ini 不足"),
        ["DoorstopConfigInvalid"] = ("doorstop_config.ini is disabled or invalid", "doorstop_config.ini が無効または不正"),
        ["SilkConnectNotFound"] = ("SilkConnect.dll not found under BepInEx\\plugins", "BepInEx\\plugins 配下に SilkConnect.dll が見つかりません"),
        ["DuplicateSilkConnectDll"] = ("Multiple SilkConnect.dll copies detected", "複数の SilkConnect.dll が検出されました"),
        ["UnreadableSilkConnectVersion"] = ("Cannot read version info from SilkConnect.dll", "SilkConnect.dll のバージョン情報を読み取れません"),
        ["VersionTooOld"] = ("SilkConnect version is below the minimum requirement", "SilkConnect のバージョンが必要要件未満です"),
        ["PrereleaseBelowMinimum"] = ("Prerelease build is lower than the required release version", "プレリリース版のため必要リリースバージョン未満です")
    };

    private static readonly Dictionary<string, string> ZhReasons = new Dictionary<string, string>(StringComparer.Ordinal) {
        ["OK"] = "前置检查通过",
        ["NotInstalled"] = "尚未安装 BepInEx 与 SilkConnect",
        ["BepInEx6Detected"] = "检测到 BepInEx 6，与 SilkConnect 不兼容",
        ["MissingBepInExCoreDll"] = "BepInEx 不完整（缺少 BepInEx.dll）",
        ["UnreadableBepInExDll"] = "BepInEx.dll 已损坏或无法读取版本",
        ["UnsupportedBepInExMajor"] = "BepInEx 主版本不兼容（需要 BepInEx 5）",
        ["MissingWinhttpDll"] = "缺少 Doorstop 入口 winhttp.dll",
        ["MissingDoorstopConfig"] = "缺少 doorstop_config.ini",
        ["DoorstopConfigInvalid"] = "doorstop_config.ini 未启用（enabled=true）",
        ["SilkConnectNotFound"] = "BepInEx\\plugins 目录下未找到 SilkConnect.dll",
        ["DuplicateSilkConnectDll"] = "BepInEx\\plugins 目录下存在多份重复的 SilkConnect.dll",
        ["UnreadableSilkConnectVersion"] = "无法读取 SilkConnect.dll 的版本号（文件可能已损坏）",
        ["VersionTooOld"] = "当前 SilkConnect 版本过低，低于最低要求",
        ["PrereleaseBelowMinimum"] = "当前为低于正式版要求的预发布版本"
    };

    internal static string Normalize(string name) {
        if (string.IsNullOrEmpty(name)) return "EN";
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "ZH";
        if (name.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return "JA";
        return "EN";
    }

    internal static string T(string zhSource) {
        if (string.IsNullOrEmpty(zhSource)) return zhSource;
        if (Language == "ZH") return zhSource;
        if (Entries.TryGetValue(zhSource, out var pair)) {
            return Language == "JA" ? pair.Ja : pair.En;
        }
        return zhSource;
    }

    internal static string Reason(string code) {
        if (string.IsNullOrEmpty(code)) return "";
        if (Language == "ZH") {
            return ZhReasons.TryGetValue(code, out var zh) ? zh : code;
        }
        return T(code);
    }

    internal static string F(string zhTemplate, params object[] args) {
        return string.Format(CultureInfo.CurrentCulture, T(zhTemplate), args);
    }
}

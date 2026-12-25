// Provenance: Adapted from SilkConnect (src/SilkConnect.Installer/Program.cs, GPL-3.0-only;
// originally adapted from HollowConnect v0.3.3, GPL-3.0-only) for SilkConnect.CoopActions.
// Verifies SilkConnect >= 0.2.5 prerequisite before installation and provides built-in
// SilkConnect download & installation guidance.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SilkConnect.CoopActions.Installer;

internal static class Program {
    internal const string GameExeName = "Hollow Knight Silksong.exe";
    internal const string DefaultMinimumSilkConnectVersion = "0.2.5";
    internal const string DefaultSilkConnectDownloadUrl = "https://github.com/gengsha/SilkConnect/releases/latest";
    internal const string DefaultSilkConnectRepoUrl = "https://github.com/gengsha/SilkConnect";

    [STAThread]
    private static int Main(string[] args) {
        if (args.Length > 0) {
            return RunCli(args);
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new InstallerForm());
        return 0;
    }

    private static int RunCli(string[] args) {
        string mode = null;
        string targetPath = null;
        string backupPath = null;
        bool strictGameVersion = false;

        for (int i = 0; i < args.Length; i++) {
            string arg = args[i];
            if (arg == "--detect") {
                mode = "detect";
            } else if (arg == "--inspect" || arg == "--install" || arg == "--uninstall") {
                if (i + 1 >= args.Length) {
                    WriteOutput("Missing path argument after " + arg + Environment.NewLine);
                    return 2;
                }
                mode = arg.Substring(2);
                targetPath = args[++i];
            } else if (arg == "--strict-game-version") {
                strictGameVersion = true;
            } else if (arg == "--backup") {
                if (i + 1 >= args.Length) {
                    WriteOutput("Missing path argument after --backup" + Environment.NewLine);
                    return 2;
                }
                backupPath = args[++i];
            } else {
                WriteOutput("Unknown argument: " + arg + Environment.NewLine +
                    "Usage: --detect | --inspect <gameDir> | --install <gameDir> [--strict-game-version] | --uninstall <gameDir> [--backup <backupDir>]" + Environment.NewLine);
                return 2;
            }
        }

        try {
            ScriptResult result;
            if (mode == "detect") {
                result = ScriptRunner.RunAsync("GamePath.ps1", " -List").GetAwaiter().GetResult();
            } else if (mode == "inspect" && !string.IsNullOrEmpty(targetPath)) {
                result = ScriptRunner.RunAsync("GamePath.ps1", " -Inspect " + ScriptRunner.Quote(targetPath)).GetAwaiter().GetResult();
            } else if (mode == "install" && !string.IsNullOrEmpty(targetPath)) {
                var sb = new StringBuilder();
                sb.Append(" -GamePath ").Append(ScriptRunner.Quote(targetPath));
                if (strictGameVersion) sb.Append(" -StrictGameVersion");
                result = ScriptRunner.RunAsync("Install.ps1", sb.ToString()).GetAwaiter().GetResult();
            } else if (mode == "uninstall" && !string.IsNullOrEmpty(targetPath)) {
                var sb = new StringBuilder();
                sb.Append(" -GamePath ").Append(ScriptRunner.Quote(targetPath));
                if (!string.IsNullOrEmpty(backupPath)) sb.Append(" -BackupPath ").Append(ScriptRunner.Quote(backupPath));
                result = ScriptRunner.RunAsync("Uninstall.ps1", sb.ToString()).GetAwaiter().GetResult();
            } else {
                WriteOutput("Usage: --detect | --inspect <gameDir> | --install <gameDir> [--strict-game-version] | --uninstall <gameDir> [--backup <backupDir>]" + Environment.NewLine);
                return 2;
            }
            WriteOutput(result.Output);
            return result.ExitCode;
        } catch (Exception ex) {
            WriteOutput(ex.Message + Environment.NewLine);
            return 1;
        }
    }

    internal static void WriteOutput(string text) {
        // A Windows GUI executable has no console code page. Write UTF-8 directly to stdout pipe.
        using (var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))) {
            writer.Write(text ?? "");
        }
    }

    internal static bool IsValidSilksongDirectory(string path) {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return File.Exists(Path.Combine(path, GameExeName)) &&
               File.Exists(Path.Combine(path, @"Hollow Knight Silksong_Data\Managed\Assembly-CSharp.dll"));
    }

    internal static bool TryOpenHttpsUrl(string url) {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        try {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        } catch {
            return false;
        }
    }

    internal static bool TryCopyToClipboard(string text) {
        if (string.IsNullOrEmpty(text)) return false;
        try {
            Clipboard.SetText(text);
            return true;
        } catch {
            return false;
        }
    }
}

internal sealed class ScriptResult {
    internal int ExitCode;
    internal string Output;
}

internal sealed class EnvironmentInspectInfo {
    internal string Status = "";
    internal string Reason = "";
    internal string MinimumSilkConnect = Program.DefaultMinimumSilkConnectVersion;
    internal string DetectedSilkConnect = "";
    internal string SilkConnectPath = "";
    internal string DetectedBepInEx = "";
    internal bool HasCoopActions;
    internal string DetectedCoopActions = "";
    internal bool HasBackup;
    internal string DownloadUrl = Program.DefaultSilkConnectDownloadUrl;
    internal string RepoUrl = Program.DefaultSilkConnectRepoUrl;

    internal bool IsReady => string.Equals(Status, "Ready", StringComparison.OrdinalIgnoreCase);

    internal static EnvironmentInspectInfo ParsePairs(string output) {
        var info = new EnvironmentInspectInfo();
        if (string.IsNullOrEmpty(output)) return info;
        foreach (var rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            int eq = rawLine.IndexOf('=');
            if (eq <= 0) continue;
            string key = rawLine.Substring(0, eq).Trim();
            string val = rawLine.Substring(eq + 1).Trim();
            switch (key) {
                case "STATUS": info.Status = val; break;
                case "REASON": info.Reason = val; break;
                case "MINIMUM_SILKCONNECT": if (!string.IsNullOrEmpty(val)) info.MinimumSilkConnect = val; break;
                case "DETECTED_SILKCONNECT": info.DetectedSilkConnect = val; break;
                case "SILKCONNECT_PATH": info.SilkConnectPath = val; break;
                case "DETECTED_BEPINEX": info.DetectedBepInEx = val; break;
                case "HAS_COOPACTIONS": bool.TryParse(val, out info.HasCoopActions); break;
                case "DETECTED_COOPACTIONS": info.DetectedCoopActions = val; break;
                case "HAS_BACKUP": bool.TryParse(val, out info.HasBackup); break;
                case "DOWNLOAD_URL": if (!string.IsNullOrEmpty(val)) info.DownloadUrl = val; break;
                case "REPO_URL": if (!string.IsNullOrEmpty(val)) info.RepoUrl = val; break;
            }
        }
        return info;
    }

    internal static bool TryParsePrerequisiteHeader(string output, out EnvironmentInspectInfo info) {
        info = null;
        if (string.IsNullOrEmpty(output)) return false;
        var match = Regex.Match(output, @"\[SILKCONNECT_PREREQUISITE_FAILED\]\s*([^\r\n]+)");
        if (!match.Success) return false;

        var parsed = new EnvironmentInspectInfo();
        foreach (var part in match.Groups[1].Value.Split(';')) {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string key = part.Substring(0, eq).Trim();
            string val = part.Substring(eq + 1).Trim();
            if (string.Equals(val, "none", StringComparison.OrdinalIgnoreCase)) val = "";
            switch (key) {
                case "status": parsed.Status = val; break;
                case "reason": parsed.Reason = val; break;
                case "detected": parsed.DetectedSilkConnect = val; break;
                case "minimum": if (!string.IsNullOrEmpty(val)) parsed.MinimumSilkConnect = val; break;
                case "bepinex": parsed.DetectedBepInEx = val; break;
                case "path": parsed.SilkConnectPath = val; break;
                case "downloadUrl": if (!string.IsNullOrEmpty(val)) parsed.DownloadUrl = val; break;
                case "repoUrl": if (!string.IsNullOrEmpty(val)) parsed.RepoUrl = val; break;
            }
        }
        info = parsed;
        return true;
    }
}

internal static class ScriptRunner {
    internal static string Quote(string text) => "'" + text.Replace("'", "''") + "'";

    internal static async Task<ScriptResult> RunAsync(string script, string arguments) {
        var scriptPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, script);
        if (!File.Exists(scriptPath)) {
            throw new FileNotFoundException(InstallerText.T("请先完整解压安装包，保留安装器旁的所有文件。"), scriptPath);
        }
        // EncodedCommand keeps apostrophes, spaces, brackets, ampersands, and Chinese characters literal.
        var command = "$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); " +
            "$ErrorActionPreference = 'Stop'; try { & " + Quote(scriptPath) + arguments +
            "; exit 0 } catch { [Console]::Error.WriteLine($_.ToString()); exit 1 }";
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        var start = new ProcessStartInfo(powershell, "-NoLogo -NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy Bypass -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes(command))) {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
        };
        // Isolate PSModulePath so launching from PowerShell 7 never breaks Windows PowerShell 5.1 modules.
        start.EnvironmentVariables["PSModulePath"] = Path.Combine(Path.GetDirectoryName(powershell), "Modules") +
            Path.PathSeparator + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"WindowsPowerShell\Modules");
        using (var process = Process.Start(start)) {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await Task.WhenAll(output, error);
            await Task.Run(() => process.WaitForExit());
            return new ScriptResult { ExitCode = process.ExitCode, Output = output.Result + error.Result };
        }
    }
}

internal sealed class InstallerForm : Form {
    private readonly ComboBox language = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private readonly Dictionary<Control, string> captions = new Dictionary<Control, string>();
    private string statusSource = "正在查找 Steam 游戏库…";
    private object[] statusArgs = Array.Empty<object>();

    private readonly ComboBox paths = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly Button browse = new Button { Text = "选择游戏…", AutoSize = true };
    private readonly Button scan = new Button { Text = "重新查找", AutoSize = true };

    private readonly Label envBanner = new Label {
        Text = "请选择有效的《空洞骑士：丝之歌》游戏目录以检查 SilkConnect (>= 0.2.5) 前置环境。",
        AutoSize = true,
        Dock = DockStyle.Fill,
        Padding = new Padding(10, 8, 10, 8),
        Margin = new Padding(0, 8, 0, 4),
        BorderStyle = BorderStyle.FixedSingle
    };

    private readonly TableLayoutPanel guideStrip = new TableLayoutPanel {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Dock = DockStyle.Fill,
        ColumnCount = 1,
        RowCount = 2,
        Padding = new Padding(10, 7, 10, 7),
        Margin = new Padding(0, 2, 0, 6),
        CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
        BorderStyle = BorderStyle.FixedSingle
    };
    private readonly Label guideLabel = new Label { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 0, 0, 4) };
    private readonly Button downloadScBtn = new Button { AutoSize = true };
    private readonly Button showGuideBtn = new Button { Text = "查看下载引导", AutoSize = true };
    private readonly Button copyLinkBtn = new Button { Text = "复制下载链接", AutoSize = true };
    private readonly Button recheckBtn = new Button { Text = "重新检查", AutoSize = true };

    private readonly Button install = new Button { Text = "安装 / 更新", AutoSize = true, Enabled = false, UseMnemonic = false };
    private readonly Button restore = new Button { Text = "卸载并恢复", AutoSize = true, Enabled = false, UseMnemonic = false };
    private readonly Label status = new Label { Text = "正在查找 Steam 游戏库…", AutoSize = true, Dock = DockStyle.Fill };
    private readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };

    private bool busy;
    private int inspectGeneration;
    private EnvironmentInspectInfo currentInspect;

    private string CurrentMinVersion => currentInspect?.MinimumSilkConnect ?? Program.DefaultMinimumSilkConnectVersion;
    private string CurrentDownloadUrl => currentInspect?.DownloadUrl ?? Program.DefaultSilkConnectDownloadUrl;
    private string CurrentRepoUrl => currentInspect?.RepoUrl ?? Program.DefaultSilkConnectRepoUrl;

    internal InstallerForm() {
        Text = "SilkConnect.CoopActions 安装器";
        Font = new Font("Microsoft YaHei UI", 10f);
        ClientSize = new Size(960, 650);
        MinimumSize = new Size(840, 580);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22), ColumnCount = 1, RowCount = 9 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var languageRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        languageRow.Controls.Add(new Label { Text = "Language / 言語 / 语言", AutoSize = true, Padding = new Padding(0, 6, 12, 0) });
        language.Items.AddRange(new object[] { "简体中文", "English", "日本語" });
        languageRow.Controls.Add(language);
        layout.Controls.Add(languageRow, 0, 0);

        layout.Controls.Add(new Label {
            Text = "安装 SilkConnect.CoopActions 合作动作拓展包",
            AutoSize = true,
            Font = new Font(Font.FontFamily, 15.5f, FontStyle.Bold),
            Margin = new Padding(0, 4, 0, 10)
        }, 0, 1);

        layout.Controls.Add(new Label {
            Text = "自动识别各盘 Steam 游戏库。前置要求：已安装 SilkConnect >= 0.2.5（本拓展包不含主模组或 BepInEx）。",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 10)
        }, 0, 2);

        var location = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
        location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        location.Controls.Add(paths, 0, 0);
        location.Controls.Add(browse, 1, 0);
        location.Controls.Add(scan, 2, 0);
        layout.Controls.Add(location, 0, 3);

        layout.Controls.Add(envBanner, 0, 4);

        guideStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        guideStrip.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        guideStrip.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var guideButtons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0) };
        guideButtons.Controls.Add(downloadScBtn);
        guideButtons.Controls.Add(showGuideBtn);
        guideButtons.Controls.Add(copyLinkBtn);
        guideButtons.Controls.Add(recheckBtn);
        guideStrip.Controls.Add(guideLabel, 0, 0);
        guideStrip.Controls.Add(guideButtons, 0, 1);
        layout.Controls.Add(guideStrip, 0, 5);

        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 8) };
        actions.Controls.Add(install);
        actions.Controls.Add(restore);
        actions.Controls.Add(new Label { Text = "安装前请关闭游戏。卸载仅移除本拓展包，不影响 SilkConnect 与存档。", AutoSize = true, Padding = new Padding(8) });
        layout.Controls.Add(actions, 0, 6);

        status.Margin = new Padding(0, 0, 0, 8);
        layout.Controls.Add(status, 0, 7);
        layout.Controls.Add(log, 0, 8);
        Controls.Add(layout);

        CaptureCaptions(this);
        language.SelectedIndex = InstallerText.Language == "ZH" ? 0 : InstallerText.Language == "JA" ? 2 : 1;
        language.SelectedIndexChanged += (_, _) => {
            InstallerText.Language = new[] { "ZH", "EN", "JA" }[language.SelectedIndex];
            ApplyLanguage();
        };
        ApplyLanguage();

        paths.TextChanged += async (_, _) => {
            RefreshActions();
            await InspectSelectedDirectoryAsync();
        };
        browse.Click += (_, _) => Browse();
        scan.Click += async (_, _) => await DetectAsync();
        recheckBtn.Click += async (_, _) => await InspectSelectedDirectoryAsync();
        downloadScBtn.Click += (_, _) => OpenSilkConnectDownloadPage(CurrentDownloadUrl);
        copyLinkBtn.Click += (_, _) => CopySilkConnectDownloadUrl(CurrentDownloadUrl);
        showGuideBtn.Click += (_, _) => ShowPrerequisiteGuideDialog(currentInspect ?? new EnvironmentInspectInfo(), isInstallFailure: false);
        install.Click += async (_, _) => await ApplyAsync(false);
        restore.Click += async (_, _) => await ApplyAsync(true);
        Shown += async (_, _) => await DetectAsync();
        FormClosing += (_, e) => {
            if (busy) {
                e.Cancel = true;
                SetStatus("正在完成操作，请稍候。");
            }
        };
    }

    private void CaptureCaptions(Control control) {
        if (!(control is TextBox) && !(control is ComboBox) && control != status && control != envBanner &&
            control != guideLabel && control != downloadScBtn &&
            control.Text.Any(c => c >= '\u4e00' && c <= '\u9fff') && control.Text != "Language / 言語 / 语言") {
            captions[control] = control.Text;
        }
        foreach (Control child in control.Controls) CaptureCaptions(child);
    }

    private void ApplyLanguage() {
        Font = new Font(InstallerText.Language == "JA" ? "Yu Gothic UI" : (InstallerText.Language == "ZH" ? "Microsoft YaHei UI" : "Segoe UI"), 10f);
        foreach (var item in captions) item.Key.Text = InstallerText.T(item.Value);
        RenderStatus();
        RenderEnvironmentBanner();
    }

    private void SetStatus(string source, params object[] args) {
        statusSource = source;
        statusArgs = args ?? Array.Empty<object>();
        RenderStatus();
    }

    private void RenderStatus() {
        status.Text = statusArgs.Length > 0 ? InstallerText.F(statusSource, statusArgs) : InstallerText.T(statusSource);
    }

    private void RefreshActions() {
        bool hasText = !string.IsNullOrWhiteSpace(paths.Text);
        install.Enabled = restore.Enabled = !busy && hasText;
        recheckBtn.Enabled = !busy && hasText;
    }

    private void SetBusy(bool value) {
        busy = value;
        browse.Enabled = scan.Enabled = paths.Enabled = !value;
        RefreshActions();
    }

    private string NormalizeCandidateGamePath(string raw) {
        var game = (raw ?? "").Trim().Trim('"');
        if (File.Exists(game) && Path.GetFileName(game).Equals(Program.GameExeName, StringComparison.OrdinalIgnoreCase)) {
            game = Path.GetDirectoryName(game);
        }
        return game;
    }

    private void OpenSilkConnectDownloadPage(string url) {
        if (Program.TryOpenHttpsUrl(url)) {
            SetStatus("已打开 SilkConnect 官方下载页。安装完成后请点击“重新检查”。");
        } else {
            Program.TryCopyToClipboard(url);
            statusSource = "";
            statusArgs = Array.Empty<object>();
            status.Text = InstallerText.T("无法自动打开浏览器，已将下载链接复制到剪贴板：") + url;
        }
    }

    private void CopySilkConnectDownloadUrl(string url) {
        if (Program.TryCopyToClipboard(url)) {
            statusSource = "";
            statusArgs = Array.Empty<object>();
            status.Text = InstallerText.T("已复制 SilkConnect 下载链接到剪贴板：") + url;
        }
    }

    private void RenderEnvironmentBanner() {
        string minVer = CurrentMinVersion;
        guideLabel.Text = InstallerText.F("SilkConnect 主模组下载引导（前置要求 >= {0}，内置 BepInEx）：", minVer);
        downloadScBtn.Text = InstallerText.F("下载 SilkConnect (>= {0})…", minVer);

        if (currentInspect == null) {
            envBanner.ForeColor = SystemColors.GrayText;
            envBanner.BackColor = SystemColors.ControlLight;
            envBanner.Text = InstallerText.T("请选择有效的《空洞骑士：丝之歌》游戏目录以检查 SilkConnect (>= 0.2.5) 前置环境。");
            guideStrip.BackColor = SystemColors.ControlLight;
            downloadScBtn.ForeColor = SystemColors.ControlText;
            downloadScBtn.Font = new Font(Font, FontStyle.Regular);
            return;
        }

        if (currentInspect.IsReady) {
            envBanner.ForeColor = Color.FromArgb(20, 108, 67);
            envBanner.BackColor = Color.FromArgb(232, 246, 238);
            string bepDisplay = string.IsNullOrEmpty(currentInspect.DetectedBepInEx) ? "5.x" : currentInspect.DetectedBepInEx;
            if (currentInspect.HasCoopActions) {
                string coopVer = string.IsNullOrEmpty(currentInspect.DetectedCoopActions) ? "installed" : currentInspect.DetectedCoopActions;
                envBanner.Text = InstallerText.F("前置检查通过：已检测到 SilkConnect {0}（BepInEx {1}），当前已安装 CoopActions {2}，可原地更新或卸载。",
                    currentInspect.DetectedSilkConnect, bepDisplay, coopVer);
            } else {
                envBanner.Text = InstallerText.F("前置检查通过：已检测到 SilkConnect {0}（BepInEx {1}），可直接安装本拓展包。",
                    currentInspect.DetectedSilkConnect, bepDisplay);
            }
            guideStrip.BackColor = SystemColors.ControlLight;
            downloadScBtn.ForeColor = SystemColors.ControlText;
            downloadScBtn.Font = new Font(Font, FontStyle.Regular);
            return;
        }

        // Prerequisite NOT met -> prominent red banner + highlighted download guide strip.
        envBanner.ForeColor = Color.FromArgb(176, 42, 55);
        envBanner.BackColor = Color.FromArgb(253, 236, 238);
        guideStrip.BackColor = Color.FromArgb(255, 248, 232);
        downloadScBtn.ForeColor = Color.FromArgb(10, 88, 202);
        downloadScBtn.Font = new Font(Font, FontStyle.Bold);

        switch (currentInspect.Status) {
            case "MissingBepInEx":
                envBanner.Text = InstallerText.F("前置检查未通过：未检测到 BepInEx 与 SilkConnect（需要 >= {0}）。请先下载并安装 SilkConnect 主模组！", minVer);
                break;
            case "MissingSilkConnect":
                envBanner.Text = InstallerText.F("前置检查未通过：当前仅检测到 BepInEx {0}，未找到 SilkConnect（需要 >= {1}）。请先下载并安装 SilkConnect 主模组！",
                    string.IsNullOrEmpty(currentInspect.DetectedBepInEx) ? "5.x" : currentInspect.DetectedBepInEx, minVer);
                break;
            case "SilkConnectTooOld":
                envBanner.Text = InstallerText.F("前置检查未通过：当前 SilkConnect 版本为 {0}，低于要求的 {1}！请先更新 SilkConnect 至 {1} 及以上版本。",
                    string.IsNullOrEmpty(currentInspect.DetectedSilkConnect) ? "unknown" : currentInspect.DetectedSilkConnect, minVer);
                break;
            case "DuplicateSilkConnect":
                envBanner.Text = InstallerText.F("前置检查未通过：检测到多份 SilkConnect.dll（{0}）。请删除重复文件或使用 SilkConnect 官方安装器重装。",
                    currentInspect.SilkConnectPath);
                break;
            case "SilkConnectUnreadable":
                envBanner.Text = InstallerText.F("前置检查未通过：无法读取 SilkConnect.dll 版本信息（可能已损坏）。请重新下载安装 SilkConnect >= {0}。", minVer);
                break;
            default:
                envBanner.Text = InstallerText.F("前置检查未通过：BepInEx 环境不完整或不兼容（{0}）。请先使用 SilkConnect >= {1} 官方一键安装器修复或重新安装。",
                    InstallerText.Reason(currentInspect.Reason), minVer);
                break;
        }
    }

    private async Task InspectSelectedDirectoryAsync() {
        int gen = ++inspectGeneration;
        var game = NormalizeCandidateGamePath(paths.Text);
        if (!Program.IsValidSilksongDirectory(game)) {
            currentInspect = null;
            RenderEnvironmentBanner();
            return;
        }
        envBanner.ForeColor = SystemColors.ControlText;
        envBanner.BackColor = SystemColors.ControlLight;
        envBanner.Text = InstallerText.T("正在检查 SilkConnect 与 BepInEx 环境…");
        try {
            var result = await ScriptRunner.RunAsync("GamePath.ps1", " -Inspect " + ScriptRunner.Quote(game) + " -Format Pairs");
            if (gen != inspectGeneration) return;
            if (result.ExitCode == 0) {
                currentInspect = EnvironmentInspectInfo.ParsePairs(result.Output);
                RenderEnvironmentBanner();
                if (statusSource == "已找到游戏，正在检查 SilkConnect 前置版本…" ||
                    statusSource == "已选择游戏，正在检查 SilkConnect 前置版本…" ||
                    statusSource == "前置检查通过，点击“安装 / 更新”即可。" ||
                    statusSource == "前置检查未通过：需要 SilkConnect >= {0}，请先通过上方引导下载并安装主模组。" ||
                    statusSource == "已打开 SilkConnect 官方下载页。安装完成后请点击“重新检查”。") {
                    if (currentInspect.IsReady) {
                        SetStatus("前置检查通过，点击“安装 / 更新”即可。");
                    } else {
                        SetStatus("前置检查未通过：需要 SilkConnect >= {0}，请先通过上方引导下载并安装主模组。", currentInspect.MinimumSilkConnect);
                    }
                }
            } else {
                currentInspect = null;
                RenderEnvironmentBanner();
            }
        } catch {
            if (gen != inspectGeneration) return;
            currentInspect = null;
            RenderEnvironmentBanner();
        }
    }

    private void Browse() {
        using (var picker = new OpenFileDialog {
            Title = InstallerText.T("选择《空洞骑士：丝之歌》的 Hollow Knight Silksong.exe"),
            Filter = "Hollow Knight Silksong|Hollow Knight Silksong.exe",
            CheckFileExists = true
        }) {
            if (Directory.Exists(paths.Text)) picker.InitialDirectory = paths.Text;
            if (picker.ShowDialog(this) == DialogResult.OK) {
                paths.Text = Path.GetDirectoryName(picker.FileName);
                SetStatus("已选择游戏，正在检查 SilkConnect 前置版本…");
            }
        }
    }

    private async Task DetectAsync() {
        SetBusy(true);
        SetStatus("正在查找 Steam 游戏库…");
        try {
            var result = await ScriptRunner.RunAsync("GamePath.ps1", " -List");
            if (result.ExitCode != 0) throw new InvalidOperationException(result.Output);
            var found = result.Output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Where(Directory.Exists).ToArray();
            paths.Items.Clear();
            paths.Items.AddRange(found);
            if (found.Length == 1) {
                paths.Text = found[0];
                SetStatus("已找到游戏，正在检查 SilkConnect 前置版本…");
            } else if (found.Length > 1) {
                paths.Text = "";
                SetStatus("找到多个游戏副本，请从列表选择要安装的目录。");
            } else {
                SetStatus("未自动找到游戏，请点击“选择游戏…”找到 Hollow Knight Silksong.exe。");
            }
        } catch (Exception e) {
            SetStatus("自动查找失败，可手动选择游戏。");
            log.Text = e.Message;
        } finally {
            SetBusy(false);
            await InspectSelectedDirectoryAsync();
        }
    }

    private bool ConfirmUninstall() {
        using (var dialog = new Form {
            Text = InstallerText.T("卸载 SilkConnect.CoopActions"),
            Font = Font,
            ClientSize = new Size(580, 195),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false
        }) {
            var message = new Label {
                Text = InstallerText.T("确定要卸载合作动作拓展包吗？\r\n仅移除 SilkConnect.CoopActions，不会影响 SilkConnect 主模组、BepInEx、其他模组或当前游戏存档。"),
                AutoSize = false,
                Dock = DockStyle.Top,
                Height = 120,
                Padding = new Padding(18)
            };
            var ok = new Button { Text = InstallerText.T("确定"), DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = InstallerText.T("取消"), DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(12) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            dialog.Controls.Add(message);
            dialog.Controls.Add(buttons);
            dialog.AcceptButton = cancel;
            dialog.CancelButton = cancel;
            return dialog.ShowDialog(this) == DialogResult.OK;
        }
    }

    private void ShowPrerequisiteGuideDialog(EnvironmentInspectInfo info, bool isInstallFailure) {
        string minVer = string.IsNullOrEmpty(info?.MinimumSilkConnect) ? Program.DefaultMinimumSilkConnectVersion : info.MinimumSilkConnect;
        string downloadUrl = string.IsNullOrEmpty(info?.DownloadUrl) ? Program.DefaultSilkConnectDownloadUrl : info.DownloadUrl;
        string repoUrl = string.IsNullOrEmpty(info?.RepoUrl) ? Program.DefaultSilkConnectRepoUrl : info.RepoUrl;

        using (var dialog = new Form {
            Text = isInstallFailure
                ? InstallerText.F("安装失败 — 需要 SilkConnect >= {0}", minVer)
                : InstallerText.T("SilkConnect 下载与安装引导"),
            Font = Font,
            ClientSize = new Size(700, 470),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false
        }) {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 5 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var title = new Label {
                Text = isInstallFailure
                    ? InstallerText.F("安装已中止：未满足 SilkConnect >= {0} 前置要求！", minVer)
                    : InstallerText.F("本拓展包依赖 SilkConnect >= {0} 联机主模组", minVer),
                ForeColor = isInstallFailure ? Color.FromArgb(176, 42, 55) : Color.FromArgb(10, 88, 202),
                Font = new Font(Font.FontFamily, 12.5f, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 10)
            };

            string detectedText = !string.IsNullOrEmpty(info?.DetectedSilkConnect)
                ? "SilkConnect " + info.DetectedSilkConnect
                : InstallerText.T("未检测到 SilkConnect");
            string reasonText = !string.IsNullOrEmpty(info?.Reason)
                ? InstallerText.Reason(info.Reason)
                : InstallerText.T("NotInstalled");

            var summary = new Label {
                Text = InstallerText.F("当前检测：{0}\r\n最低要求：SilkConnect >= {1}（含 BepInEx 5）\r\n诊断说明：{2}",
                    detectedText, minVer, reasonText),
                AutoSize = true,
                Padding = new Padding(10, 8, 10, 8),
                Margin = new Padding(0, 0, 0, 10),
                BackColor = isInstallFailure ? Color.FromArgb(253, 236, 238) : SystemColors.ControlLight,
                BorderStyle = BorderStyle.FixedSingle,
                Dock = DockStyle.Fill
            };

            var steps = new Label {
                Text = InstallerText.F(
                    "如何下载并安装 / 更新 SilkConnect：\r\n" +
                    "1. 点击下方「打开 SilkConnect 下载页」，下载最新版 SilkConnect-x.y.z-windows.zip（版本号需 >= {0}，不要下载 Source code）。\r\n" +
                    "2. 完整解压后先关闭游戏，双击运行其中的「一键安装.exe」即可自动安装或更新主模组（已内置适配的 BepInEx 5 与 SSMP）。\r\n" +
                    "3. 主模组安装完成后，回到本安装器点击「重新检查」，确认变为绿色提示后再点击「安装 / 更新」。",
                    minVer),
                BackColor = Color.FromArgb(245, 249, 255),
                BorderStyle = BorderStyle.FixedSingle,
                Padding = new Padding(12),
                Dock = DockStyle.Fill
            };

            var linksPanel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 10, 0, 4) };
            linksPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            linksPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var dlLabel = new Label { Text = InstallerText.T("官方下载页（Releases）："), AutoSize = true, Padding = new Padding(0, 3, 6, 3) };
            var dlLink = new LinkLabel { Text = downloadUrl, AutoSize = true, Padding = new Padding(0, 3, 0, 3) };
            dlLink.LinkClicked += (_, _) => OpenSilkConnectDownloadPage(downloadUrl);
            var repoLabel = new Label { Text = InstallerText.T("项目主页（GitHub）："), AutoSize = true, Padding = new Padding(0, 3, 6, 3) };
            var repoLink = new LinkLabel { Text = repoUrl, AutoSize = true, Padding = new Padding(0, 3, 0, 3) };
            repoLink.LinkClicked += (_, _) => OpenSilkConnectDownloadPage(repoUrl);
            linksPanel.Controls.Add(dlLabel, 0, 0);
            linksPanel.Controls.Add(dlLink, 1, 0);
            linksPanel.Controls.Add(repoLabel, 0, 1);
            linksPanel.Controls.Add(repoLink, 1, 1);

            var closeBtn = new Button { Text = InstallerText.T("关闭"), DialogResult = DialogResult.Cancel, AutoSize = true };
            var copyBtn = new Button { Text = InstallerText.T("复制下载链接"), AutoSize = true };
            copyBtn.Click += (_, _) => {
                CopySilkConnectDownloadUrl(downloadUrl);
                copyBtn.Text = InstallerText.T("已复制！");
            };
            var openBtn = new Button {
                Text = InstallerText.T("打开 SilkConnect 下载页"),
                AutoSize = true,
                ForeColor = Color.FromArgb(10, 88, 202),
                Font = new Font(Font, FontStyle.Bold)
            };
            openBtn.Click += (_, _) => OpenSilkConnectDownloadPage(downloadUrl);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 8, 0, 0) };
            buttons.Controls.Add(closeBtn);
            buttons.Controls.Add(copyBtn);
            buttons.Controls.Add(openBtn);

            root.Controls.Add(title, 0, 0);
            root.Controls.Add(summary, 0, 1);
            root.Controls.Add(steps, 0, 2);
            root.Controls.Add(linksPanel, 0, 3);
            root.Controls.Add(buttons, 0, 4);
            dialog.Controls.Add(root);
            dialog.AcceptButton = openBtn;
            dialog.CancelButton = closeBtn;
            dialog.ShowDialog(this);
        }
    }

    private void SavePersistentLog(string game, string content) {
        var logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SilkConnect.CoopActions", "Installer");
        try {
            Directory.CreateDirectory(logDirectory);
            var logPath = Path.Combine(logDirectory, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".log");
            File.WriteAllText(logPath, "Game: " + game + Environment.NewLine + content, Encoding.UTF8);
            log.AppendText(Environment.NewLine + InstallerText.T("日志：") + logPath);
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private async Task ApplyAsync(bool uninstall) {
        var game = NormalizeCandidateGamePath(paths.Text);
        if (!Program.IsValidSilksongDirectory(game)) {
            SetStatus("所选目录不是《空洞骑士：丝之歌》游戏目录，请重新选择。");
            return;
        }
        if (uninstall && !ConfirmUninstall()) return;
        SetBusy(true);
        SetStatus(uninstall ? "正在卸载合作动作拓展包…" : "正在校验 SilkConnect 前置、备份并安装…");
        log.Clear();
        try {
            var scriptName = uninstall ? "Uninstall.ps1" : "Install.ps1";
            var result = await ScriptRunner.RunAsync(scriptName, " -GamePath " + ScriptRunner.Quote(game));
            log.Text = result.Output;
            SavePersistentLog(game, log.Text);

            if (result.ExitCode == 0) {
                if (uninstall) {
                    SetStatus("卸载完成，SilkConnect 主模组与当前存档已保留。");
                } else if (result.Output.Contains("[GAME_VERSION_WARNING]")) {
                    SetStatus("安装完成（提示：游戏版本哈希与已验证版本不同，已按 BepInEx 模式完成安装）。");
                } else {
                    SetStatus("安装完成！启动游戏后按 F8 进入「合作玩法拓展包」即可配置快捷键与房规。");
                }
            } else if (!uninstall && EnvironmentInspectInfo.TryParsePrerequisiteHeader(result.Output, out var prereq)) {
                currentInspect = prereq;
                RenderEnvironmentBanner();
                SetStatus("安装失败：未检测到满足要求的 SilkConnect (>= {0})，请先下载安装主模组。", prereq.MinimumSilkConnect);
                ShowPrerequisiteGuideDialog(prereq, isInstallFailure: true);
            } else {
                if (result.Output.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0 || result.Output.Contains("拒绝访问")) {
                    SetStatus("操作失败，请查看下方日志。 写入权限不足时，请右键安装器选择“以管理员身份运行”。");
                } else {
                    SetStatus("操作失败，请查看下方日志。");
                }
            }
        } catch (Exception e) {
            SetStatus("操作未完成，请查看下方日志。");
            log.Text = e.Message;
        } finally {
            SetBusy(false);
            await InspectSelectedDirectoryAsync();
        }
    }
}

using UsageTray.App;
using UsageTray.Core;
using UsageTray.Providers.Antigravity;
using UsageTray.Services;

namespace UsageTray.UI;

public sealed class SettingsForm : Form
{
    private readonly AppSettingsStore _settingsStore;
    private readonly RefreshCoordinator _coordinator;
    private readonly StartupManager _startupManager;
    private readonly ComboBox _languageCombo;
    private readonly CheckBox _enableCodex;
    private readonly CheckBox _enableAntigravity;
    private readonly CheckBox _enableAntigravityCliQuota;
    private readonly ComboBox _agCliIdlePollCombo;
    private readonly CheckBox _startup;

    private static readonly int[] AgCliIdlePollMinuteValues = [0, 5, 15, 30, 60, 120];
    private readonly CheckBox _checkUpdates;
    private readonly NumericUpDown _refresh;
    private readonly NumericUpDown _retention;
    private readonly TextBox _extraRoots;

    public DashboardSnapshot? LatestManualSnapshot { get; private set; }

    public SettingsForm(AppSettingsStore settingsStore, RefreshCoordinator coordinator)
    {
        _settingsStore = settingsStore;
        _coordinator = coordinator;
        _startupManager = new StartupManager();
        var settings = settingsStore.Load();

        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 9F);
        Icon = AppIcon.Create();
        Text = I18n.T("QuotaTrace 设置", "QuotaTrace Settings");
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;

        var textHeight = TextRenderer.MeasureText(I18n.T("刷新间隔（秒）", "Refresh Interval (Seconds)"), Font).Height;
        var controlHeight = Math.Max(28, textHeight + 8);
        var buttonHeight = Math.Max(30, textHeight + 10);
        var numericWidth = Math.Max(90, TextRenderer.MeasureText("0000", Font).Width + 40);

        _languageCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = Math.Max(220, (int)(220 * (DeviceDpi / 96f))),
            Height = controlHeight,
            Margin = new Padding(0, 2, 0, 8)
        };
        _languageCombo.Items.AddRange([
            I18n.T("自动 (跟随系统) / Auto", "Auto (System) / 自动"),
            "简体中文 (Simplified Chinese)",
            "English"
        ]);
        _languageCombo.SelectedIndex = settings.Language?.ToLowerInvariant() switch
        {
            "zh-cn" or "zh" => 1,
            "en-us" or "en" => 2,
            _ => 0
        };

        _enableCodex = new CheckBox
        {
            Text = I18n.T("启用 OpenAI Codex 监测", "Enable OpenAI Codex Monitoring"),
            Checked = settings.EnableCodex,
            AutoSize = true,
            Margin = new Padding(0, 4, 0, 4)
        };

        _enableAntigravity = new CheckBox
        {
            Text = I18n.T("启用 Google Antigravity 监测", "Enable Google Antigravity Monitoring"),
            Checked = settings.EnableAntigravity,
            AutoSize = true,
            Margin = new Padding(0, 4, 0, 8)
        };

        _enableAntigravityCliQuota = new CheckBox
        {
            Text = I18n.T("自动调用官方 agy CLI（agy usage --json）同步 Antigravity 实时额度", "Auto-sync Antigravity quota via official agy CLI (agy usage --json)"),
            Checked = settings.EnableAntigravityCliQuota,
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 4)
        };

        var idleOptions = new[]
        {
            I18n.T("仅在有新对话 / 重置时（关闭空闲定时同步）", "On new usage / reset only (No idle polling)"),
            I18n.T("每 5 分钟（高频）", "Every 5 minutes (High frequency)"),
            I18n.T("每 15 分钟", "Every 15 minutes"),
            I18n.T("每 30 分钟（推荐）", "Every 30 minutes (Recommended)"),
            I18n.T("每 60 分钟", "Every 60 minutes"),
            I18n.T("每 2 小时", "Every 2 hours")
        };
        var maxOptionWidth = idleOptions.Max(o => TextRenderer.MeasureText(o, Font).Width);
        _agCliIdlePollCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = Math.Max(280, maxOptionWidth + 40),
            Height = controlHeight,
            Margin = new Padding(0, 2, 0, 4),
            Enabled = settings.EnableAntigravityCliQuota
        };
        _agCliIdlePollCombo.Items.AddRange(idleOptions);
        var idleIndex = Array.IndexOf(AgCliIdlePollMinuteValues, settings.AntigravityCliIdlePollMinutes);
        _agCliIdlePollCombo.SelectedIndex = idleIndex >= 0 ? idleIndex : 3; // default 30 min
        _enableAntigravityCliQuota.CheckedChanged += (_, _) => _agCliIdlePollCombo.Enabled = _enableAntigravityCliQuota.Checked;

        _startup = new CheckBox
        {
            Text = I18n.T("开机启动", "Start with Windows"),
            Checked = settings.StartWithWindows,
            AutoSize = true,
            Margin = new Padding(0, 4, 0, 4)
        };
        _checkUpdates = new CheckBox
        {
            Text = I18n.T("启动时自动检测新版本", "Check for updates on startup"),
            Checked = settings.CheckUpdatesOnStartup,
            AutoSize = true,
            Margin = new Padding(0, 4, 0, 8)
        };
        _refresh = new NumericUpDown
        {
            Minimum = 60,
            Maximum = 300,
            Increment = 30,
            Value = Math.Clamp(settings.RefreshSeconds, 60, 300),
            Width = numericWidth,
            Height = controlHeight,
            TextAlign = HorizontalAlignment.Center
        };
        _retention = new NumericUpDown
        {
            Minimum = 7,
            Maximum = 3650,
            Value = Math.Clamp(settings.DataRetentionDays, 7, 3650),
            Width = numericWidth,
            Height = controlHeight,
            TextAlign = HorizontalAlignment.Center
        };
        _extraRoots = new TextBox
        {
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            Height = Math.Max(70, textHeight * 3 + 16),
            Text = string.Join(Environment.NewLine, settings.ExtraCodexRoots),
            Margin = new Padding(0, 4, 0, 4)
        };

        var title = new Label
        {
            Text = I18n.T("常规配置", "General Settings"),
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 6)
        };

        var agSyncTitle = new Label
        {
            Text = I18n.T("Antigravity 配额同步与手动校准说明", "Antigravity Quota Sync & Manual Calibration"),
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 12, 0, 6)
        };

        var calibrateAgButton = new Button
        {
            Text = I18n.T("手动校准 Antigravity 额度...", "Calibrate Antigravity Quota..."),
            AutoSize = true,
            Height = buttonHeight,
            Padding = new Padding(10, 2, 10, 2),
            Margin = new Padding(0, 0, 8, 0)
        };
        calibrateAgButton.Click += (_, _) =>
        {
            var existing = _coordinator.GetLatestQuotas(ProviderKind.Antigravity);
            using var dialog = new AntigravityManualQuotaDialog(existing);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.ResultSnapshots.Count == 0)
                return;

            LatestManualSnapshot = _coordinator.SaveManualAntigravityQuotas(dialog.ResultSnapshots);
            MessageBox.Show(
                this,
                I18n.Format(
                    "已写入 {0} 条 Antigravity 手动校准记录，周期归属与额度测算已立即更新。",
                    "Saved {0} manual Antigravity quota entries. Cycle tracking and projections are updated.",
                    dialog.ResultSnapshots.Count),
                "QuotaTrace",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        };

        var copyStatusLineButton = new Button
        {
            Text = I18n.T("复制 agy CLI statusLine 配置", "Copy agy CLI statusLine Config"),
            AutoSize = true,
            Height = buttonHeight,
            Padding = new Padding(10, 2, 10, 2),
            Margin = Padding.Empty
        };
        copyStatusLineButton.Click += (_, _) =>
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                exePath = Path.Combine(AppContext.BaseDirectory, "UsageTray.exe");
            var snippet = AntigravityManualQuotaHelper.BuildAgyStatusLineConfigSnippet(exePath);
            try
            {
                Clipboard.SetText(snippet);
                MessageBox.Show(
                    this,
                    I18n.Format(
                        "已复制以下 statusLine 配置片段到剪贴板，请将其合并到 ~/.gemini/antigravity-cli/settings.json：\r\n\r\n{0}",
                        "Copied the statusLine snippet below to clipboard. Merge it into ~/.gemini/antigravity-cli/settings.json:\r\n\r\n{0}",
                        snippet),
                    "QuotaTrace",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch
            {
                MessageBox.Show(this, snippet, "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };

        var agCliIdlePanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(18, 0, 0, 6)
        };
        agCliIdlePanel.Controls.Add(CreateLabel(I18n.T("无新对话时空闲同步间隔：", "Idle sync interval (no new chats):")));
        agCliIdlePanel.Controls.Add(_agCliIdlePollCombo);

        var agSyncButtonsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 4)
        };
        agSyncButtonsPanel.Controls.Add(calibrateAgButton);
        agSyncButtonsPanel.Controls.Add(copyStatusLineButton);

        var maxNoteWidth = Math.Max(500, (int)(580 * (DeviceDpi / 96f)));
        var agSyncNote = new Label
        {
            Text = I18n.T(
                "• 机制变化：自 Antigravity v2.34.0 起桌面端隐藏了进程令牌，不再直接轮询桌面内网接口。\r\n" +
                "• 方案 1（自动 agy CLI 同步，推荐）：勾选上方选项后，本程序自动调用未修改的官方 agy usage --json 子命令获取精准 5h/周额度\r\n" +
                "  （零 Token 消耗、不创建对话；启动时、检测到新对话变动 60 秒后、窗口到期重置或手动刷新时自动同步，空闲时段按上方间隔低频保底或完全关闭）。\r\n" +
                "• 方案 2（被动 statusLine 同步）：在 ~/.gemini/antigravity-cli/settings.json 配置 statusLine 调用本程序 --status-recorder，\r\n" +
                "  在交互式使用 agy CLI 时实时同步额度。\r\n" +
                "• 方案 3（手动临时校准）：未安装 agy CLI 时，可手动录入周倒计时（天/小时/分）或精确重置日期与当前剩余百分比。",
                "• Background: Since Antigravity v2.34.0, the desktop app hides process CSRF tokens so local desktop polling is unavailable.\r\n" +
                "• Method 1 (Auto agy CLI Sync, Recommended): When enabled above, QuotaTrace invokes the unmodified official `agy usage --json` subcommand\r\n" +
                "  (zero token cost, no conversation created; syncs on startup, 60s after new chats, on window reset, or manual refresh; idle polling uses the interval above or can be disabled).\r\n" +
                "• Method 2 (Passive statusLine Sync): Configure statusLine in ~/.gemini/antigravity-cli/settings.json to pipe into --status-recorder.\r\n" +
                "• Method 3 (Manual Calibration): Enter the weekly countdown (days/hours/minutes) or exact reset date plus remaining % when agy CLI is unavailable."),
            AutoSize = true,
            MaximumSize = new Size(maxNoteWidth, 0),
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 4, 0, 10)
        };

        var pricingTitle = new Label
        {
            Text = I18n.T("模型定价", "Model Pricing"),
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 12, 0, 6)
        };

        var viewPricingButton = new Button
        {
            Text = I18n.T("查看当前所有模型价格", "View Current Model Prices"),
            AutoSize = true,
            Height = buttonHeight,
            Padding = new Padding(10, 2, 10, 2),
            Margin = new Padding(0, 0, 8, 0)
        };
        viewPricingButton.Click += (_, _) =>
        {
            using var viewer = new PricingViewerForm(_coordinator);
            viewer.ShowDialog(this);
        };

        var pricingButton = new Button
        {
            Text = I18n.T("更新内置参考基准", "Update Built-in Benchmarks"),
            AutoSize = true,
            Height = buttonHeight,
            Padding = new Padding(10, 2, 10, 2),
            Margin = Padding.Empty
        };

        pricingButton.Click += async (_, _) =>
        {
            if (!pricingButton.Enabled) return;
            pricingButton.Enabled = false;
            try
            {
                var result = await _coordinator.UpdatePricingAsync();
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                var message = result.UpdatedCount > 0
                    ? I18n.Format(
                        "已更新内置参考基准，共 {0} 条价格规则（{1:HH:mm:ss}）。",
                        "Updated built-in benchmarks, {0} rules total ({1:HH:mm:ss}).",
                        result.UpdatedCount, result.FetchedAt.ToLocalTime())
                    : I18n.T("已使用当前软件内置基准，自定义规则保留。", "Already using current built-in benchmarks, custom rules preserved.");
                if (result.Warnings.Count > 0) message += $"{Environment.NewLine}{I18n.T("提示：", "Note: ")}{result.Warnings[0]}";
                MessageBox.Show(this, message, "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception exception)
            {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                MessageBox.Show(this, I18n.Format("获取价格失败：{0}", "Failed to update pricing: {0}", exception.Message), "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (!IsDisposed && !Disposing && IsHandleCreated) pricingButton.Enabled = true;
            }
        };

        var pricingButtonsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 4)
        };
        pricingButtonsPanel.Controls.Add(viewPricingButton);
        pricingButtonsPanel.Controls.Add(pricingButton);

        var pricingNote = new Label
        {
            Text = I18n.T(
                "• 可查看 Antigravity 与 Codex 各模型的输入、缓存读写、输出单价及长上下文规则。\r\n• 点击“更新内置参考基准”可合并软件附带的已核对基准；不会用 API 促销价覆盖订阅参考口径。",
                "• View input, cache read/write, output rates and long-context rules for Antigravity and Codex.\r\n• Click 'Update Built-in Benchmarks' to merge verified benchmarks; API promotional prices will not overwrite subscription benchmarks."),
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 4, 0, 10)
        };

        var reviewNoteTitle = new Label
        {
            Text = I18n.T("Reserve / 自动审批 计量说明", "Reserve / Auto-Review Pricing Notes"),
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 10, 0, 4)
        };

        var reviewNote = new Label
        {
            Text = I18n.T(
                "• 额度来自官方快照、主动 CLI 同步或手动校准；满额参考金额只能基于同周期本机用量样本外推，其他设备、云端任务及缺失日志都会影响结果。",
                "• Reserve uses GPT-5.6 Luna benchmark: Input $0.2 / CacheRead $0.02 / CacheCreation $0.25 / Output $1.2 per 1M tokens; long context and Fast tiers match Luna.\r\n• Official Auto-Review / Moderation is now free of charge and no longer priced ($0.00).\r\n• This is a local benchmark convention; underlying models and official consumption carry uncertainty.\r\n• Subscription reference values reflect estimated equivalent worth, not actual bills or account balances.\r\n• Quotas reflect official snapshots, user-initiated CLI sync, or manual calibration; full projections are estimated solely from local samples."),
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 4, 0, 10)
        };

        var speedNoteTitle = new Label
        {
            Text = I18n.T("速率反推原理说明", "Speed Estimation Methodology"),
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 10, 0, 4)
        };

        var speedNote = new Label
        {
            Text = I18n.T(
                "• 统计机制：基于本地会话记录中每个 Turn 的时间戳差分与 Token 增量反推。\r\n• 未命中 Prefill 速度：针对未命中输入，计算冷启动 Prompt 矩阵计算吞吐。\r\n• 命中 Prefill 速度：针对命中缓存的输入，计算 KV Cache 检索与加载吞吐。\r\n• 输出速度：计算模型自回归逐字生成（含思考过程与正文）的平均速率。\r\n• 局限性说明：该指标为客户端视角端到端估算，包含了网络 RTT、TLS 握手、云端排队调度及客户端写入缓冲等非模型计算耗时，因此数值不一定绝对准确且通常低于服务端的纯硬件物理速度，仅供性能参考与趋势对比。",
                "• Method: Derived from turn-by-turn timestamp differences and token deltas in local session records.\r\n• Uncached Prefill Speed: Cold prompt matrix throughput.\r\n• Cached Prefill Speed: KV Cache retrieval throughput.\r\n• Output Speed: Autoregressive decoding rate (including reasoning and text).\r\n• Limitations: End-to-end client-side estimate that includes network RTT, TLS, and buffering; provided for trend and performance comparisons."),
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 4, 0, 10)
        };

        var lastScanText = settings.LastFullScanUtc.HasValue
            ? settings.LastFullScanUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : I18n.T("尚未执行（将自动调度）", "Not yet executed (will auto-schedule)");

        var note = new Label
        {
            Text = I18n.Format(
                "• 普通刷新只处理新增或发生变化的文件；程序启动时默认增量扫描，每 7 天自动执行一次全量校准。\r\n• 上次全量扫描时间：{0}。\r\n• 如需重新解析全部历史记录，请点击下方的“全量重新读取”。",
                "• Normal refresh only inspects modified files; full calibration runs automatically every 7 days.\r\n• Last full scan: {0}.\r\n• Click 'Perform Full Scan' below to re-parse all local records.",
                lastScanText),
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 8, 0, 10)
        };

        var updateTitle = new Label
        {
            Text = I18n.T("软件更新与关于", "Software Updates & About"),
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 12, 0, 6)
        };

        var versionLabel = new Label
        {
            Text = I18n.Format("当前版本：{0}", "Current Version: {0}", AppUpdateService.GetCurrentVersionString()),
            AutoSize = true,
            ForeColor = Color.FromArgb(15, 23, 42),
            Margin = new Padding(0, 2, 0, 4)
        };

        var checkUpdateButton = new Button
        {
            Text = I18n.T("检查新版本", "Check for Updates"),
            AutoSize = true,
            Height = buttonHeight,
            Padding = new Padding(10, 2, 10, 2),
            Margin = new Padding(0, 0, 8, 0)
        };

        checkUpdateButton.Click += async (_, _) =>
        {
            if (!checkUpdateButton.Enabled) return;
            checkUpdateButton.Enabled = false;
            var originalText = checkUpdateButton.Text;
            checkUpdateButton.Text = I18n.T("正在检查...", "Checking...");
            try
            {
                var checkResult = await AppUpdateService.CheckForUpdateAsync();
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                if (checkResult.IsUpdateAvailable && checkResult.LatestRelease != null)
                {
                    using var dlg = new UpdateDialog(checkResult.LatestRelease);
                    dlg.ShowDialog(this);
                }
                else if (string.IsNullOrEmpty(checkResult.ErrorMessage))
                {
                    MessageBox.Show(this,
                        I18n.Format("当前已是最新版本 ({0})，暂无可用更新。",
                                    "You are running the latest version ({0}).",
                                    AppUpdateService.GetCurrentVersionString()),
                        "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(this,
                        I18n.Format("检查更新失败：{0}\r\n请检查网络连接或稍后重试。",
                                    "Failed to check for updates: {0}",
                                    checkResult.ErrorMessage),
                        "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing && IsHandleCreated)
                {
                    checkUpdateButton.Text = originalText;
                    checkUpdateButton.Enabled = true;
                }
            }
        };

        var openReleasesButton = new Button
        {
            Text = I18n.T("打开 Releases 网页", "Open Releases Webpage"),
            AutoSize = true,
            Height = buttonHeight,
            Padding = new Padding(10, 2, 10, 2),
            Margin = Padding.Empty
        };
        openReleasesButton.Click += (_, _) => AppUpdateService.OpenUrl(AppUpdateService.GitHubReleasesUrl);

        var updateButtonsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 4)
        };
        updateButtonsPanel.Controls.Add(checkUpdateButton);
        updateButtonsPanel.Controls.Add(openReleasesButton);

        var githubRepoLink = new LinkLabel
        {
            Text = "GitHub: https://github.com/Yu0496/QuotaTrace",
            AutoSize = true,
            LinkColor = Color.FromArgb(2, 132, 199),
            Margin = new Padding(0, 4, 0, 8)
        };
        githubRepoLink.LinkClicked += (_, _) => AppUpdateService.OpenUrl(AppUpdateService.GitHubRepoUrl);

        var saveButton = new Button
        {
            Text = I18n.T("保存", "Save"),
            Width = Math.Max(80, TextRenderer.MeasureText(I18n.T("保存", "Save"), Font).Width + 28),
            Height = buttonHeight
        };
        var cancelButton = new Button
        {
            Text = I18n.T("取消", "Cancel"),
            DialogResult = DialogResult.Cancel,
            Width = Math.Max(80, TextRenderer.MeasureText(I18n.T("取消", "Cancel"), Font).Width + 28),
            Height = buttonHeight
        };
        var fullScanButton = new Button
        {
            Text = I18n.T("全量重新读取", "Perform Full Scan"),
            Width = Math.Max(120, TextRenderer.MeasureText(I18n.T("全量重新读取", "Perform Full Scan"), Font).Width + 24),
            Height = buttonHeight
        };

        saveButton.Click += (_, _) =>
        {
            if (SaveSettings())
            {
                DialogResult = DialogResult.OK;
                Close();
            }
        };

        fullScanButton.Click += async (_, _) =>
        {
            if (!fullScanButton.Enabled) return;
            if (!SaveSettings()) return;
            fullScanButton.Enabled = false;
            try
            {
                await _coordinator.RefreshAsync(true);
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                var curScan = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                note.Text = I18n.Format(
                    "• 普通刷新只处理新增或发生变化的文件；程序启动时默认增量扫描，每 7 天自动执行一次全量校准。\r\n• 上次全量扫描时间：{0}。\r\n• 如需重新解析全部历史记录，请点击下方的“全量重新读取”。",
                    "• Normal refresh only inspects modified files; full calibration runs automatically every 7 days.\r\n• Last full scan: {0}.\r\n• Click 'Perform Full Scan' below to re-parse all local records.",
                    curScan);
                MessageBox.Show(this, I18n.T("全量重新读取完成。之后的自动刷新会继续使用增量模式。", "Full scan completed. Automatic refreshes will continue in incremental mode."), "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception exception)
            {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                MessageBox.Show(this, I18n.Format("全量重新读取失败：{0}", "Full scan failed: {0}", exception.Message), "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (!IsDisposed && !Disposing && IsHandleCreated) fullScanButton.Enabled = true;
            }
        };

        var bottomPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = buttonHeight + 24,
            Padding = new Padding(16, 10, 16, 14),
            BackColor = Color.FromArgb(248, 250, 252)
        };

        var leftActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Margin = Padding.Empty
        };
        leftActions.Controls.Add(fullScanButton);

        var rightActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Margin = Padding.Empty
        };
        rightActions.Controls.Add(cancelButton);
        rightActions.Controls.Add(saveButton);

        bottomPanel.Controls.Add(leftActions);
        bottomPanel.Controls.Add(rightActions);

        // General settings table
        var numericTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 3,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8)
        };
        numericTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        numericTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        numericTable.Controls.Add(CreateLabel(I18n.T("语言 / Language：", "Language / 语言：")), 0, 0);
        numericTable.Controls.Add(_languageCombo, 1, 0);
        numericTable.Controls.Add(CreateLabel(I18n.T("刷新间隔（秒）：", "Refresh Interval (Sec):")), 0, 1);
        numericTable.Controls.Add(_refresh, 1, 1);
        numericTable.Controls.Add(CreateLabel(I18n.T("数据保留天数：", "Retention (Days):")), 0, 2);
        numericTable.Controls.Add(_retention, 1, 2);

        var contentPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(16, 16, 16, 8),
            BackColor = SystemColors.Control
        };

        var mainPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 1,
            RowCount = 26,
            AutoSize = true,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = SystemColors.Control
        };
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 0: title
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 1: provider label
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 2: enableCodex
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 3: enableAntigravity
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 4: startup
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 5: numericTable
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 6: extraLabel
        mainPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 85)); // 7: extraRoots
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 8: agSyncTitle
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 9: enableAntigravityCliQuota
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 10: agCliIdlePanel
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 11: agSyncButtonsPanel
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 12: agSyncNote
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 13: pricingTitle
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 14: pricingButtonsPanel
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 15: pricingNote
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 16: reviewNoteTitle
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 17: reviewNote
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 18: speedNoteTitle
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 19: speedNote
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 20: note
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 21: updateTitle
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 22: versionLabel
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 23: _checkUpdates
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 24: updateButtonsPanel
        mainPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 25: githubRepoLink

        mainPanel.Controls.Add(title, 0, 0);
        mainPanel.Controls.Add(CreateLabel(I18n.T("监测提供商 (至少开启一项)：", "Monitored Providers (Enable at least one):")), 0, 1);
        mainPanel.Controls.Add(_enableCodex, 0, 2);
        mainPanel.Controls.Add(_enableAntigravity, 0, 3);
        mainPanel.Controls.Add(_startup, 0, 4);
        mainPanel.Controls.Add(numericTable, 0, 5);
        mainPanel.Controls.Add(CreateLabel(I18n.T("额外 Codex sessions 目录（每行一个）：", "Extra Codex sessions directories (one per line):")), 0, 6);
        mainPanel.Controls.Add(_extraRoots, 0, 7);
        mainPanel.Controls.Add(agSyncTitle, 0, 8);
        mainPanel.Controls.Add(_enableAntigravityCliQuota, 0, 9);
        mainPanel.Controls.Add(agCliIdlePanel, 0, 10);
        mainPanel.Controls.Add(agSyncButtonsPanel, 0, 11);
        mainPanel.Controls.Add(agSyncNote, 0, 12);
        mainPanel.Controls.Add(pricingTitle, 0, 13);
        mainPanel.Controls.Add(pricingButtonsPanel, 0, 14);
        mainPanel.Controls.Add(pricingNote, 0, 15);
        mainPanel.Controls.Add(reviewNoteTitle, 0, 16);
        mainPanel.Controls.Add(reviewNote, 0, 17);
        mainPanel.Controls.Add(speedNoteTitle, 0, 18);
        mainPanel.Controls.Add(speedNote, 0, 19);
        mainPanel.Controls.Add(note, 0, 20);
        mainPanel.Controls.Add(updateTitle, 0, 21);
        mainPanel.Controls.Add(versionLabel, 0, 22);
        mainPanel.Controls.Add(_checkUpdates, 0, 23);
        mainPanel.Controls.Add(updateButtonsPanel, 0, 24);
        mainPanel.Controls.Add(githubRepoLink, 0, 25);

        contentPanel.Controls.Add(mainPanel);

        Controls.Add(contentPanel);
        Controls.Add(bottomPanel);

        AcceptButton = saveButton;
        CancelButton = cancelButton;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var settings = _settingsStore.Load();
        var width = settings.SettingsWindowWidth ?? 680;
        var height = settings.SettingsWindowHeight ?? 560;
        ClientSize = new Size(Math.Max(560, width), Math.Max(460, height));
        MinimumSize = new Size(560, 460);
        CenterToParent();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (ClientSize.Width < 560 || ClientSize.Height < 460)
        {
            ClientSize = new Size(680, 560);
            CenterToParent();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (WindowState == FormWindowState.Normal)
        {
            var settings = _settingsStore.Load();
            settings.SettingsWindowWidth = ClientSize.Width;
            settings.SettingsWindowHeight = ClientSize.Height;
            _settingsStore.Save(settings);
        }
    }

    private static Label CreateLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        TextAlign = ContentAlignment.MiddleLeft,
        Margin = new Padding(0, 4, 8, 4)
    };

    private bool SaveSettings()
    {
        if (!_enableCodex.Checked && !_enableAntigravity.Checked)
        {
            MessageBox.Show(this,
                I18n.T("必须至少勾选一个监控提供商（Codex 或 Antigravity）。", "At least one provider must be enabled (Codex or Antigravity)."),
                "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        var settings = _settingsStore.Load();
        settings.EnableCodex = _enableCodex.Checked;
        settings.EnableAntigravity = _enableAntigravity.Checked;
        settings.EnableAntigravityCliQuota = _enableAntigravityCliQuota.Checked;
        var selectedIdleIdx = _agCliIdlePollCombo.SelectedIndex;
        settings.AntigravityCliIdlePollMinutes = selectedIdleIdx >= 0 && selectedIdleIdx < AgCliIdlePollMinuteValues.Length
            ? AgCliIdlePollMinuteValues[selectedIdleIdx]
            : 30;
        settings.Language = _languageCombo.SelectedIndex switch
        {
            1 => "zh-CN",
            2 => "en-US",
            _ => "auto"
        };
        settings.StartWithWindows = _startup.Checked;
        settings.CheckUpdatesOnStartup = _checkUpdates.Checked;
        settings.RefreshSeconds = (int)_refresh.Value;
        settings.DataRetentionDays = (int)_retention.Value;
        settings.ExtraCodexRoots = _extraRoots.Lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToList();
        if (WindowState == FormWindowState.Normal)
        {
            settings.SettingsWindowWidth = ClientSize.Width;
            settings.SettingsWindowHeight = ClientSize.Height;
        }
        try { _startupManager.SetEnabled(settings.StartWithWindows); } catch { }
        I18n.SetLanguage(settings.Language);
        _coordinator.UpdateSettings(settings);
        return true;
    }
}

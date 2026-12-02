using UsageTray.App;
using UsageTray.Core;
using UsageTray.Data;
using UsageTray.Pricing;
using UsageTray.Providers.Antigravity;
using UsageTray.Providers.Codex;
using UsageTray.Services;

namespace UsageTray.UI;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _applicationIcon;
    private readonly AppSettingsStore _settingsStore;
    private readonly UsageDatabase _database;
    private readonly RefreshCoordinator _coordinator;
    private readonly System.Threading.Timer _refreshTimer;
    private readonly System.Windows.Forms.Timer _singleClickTimer;
    private readonly SynchronizationContext _uiContext;

    private readonly ToolStripMenuItem _openDashboardMenuItem;
    private readonly ToolStripMenuItem _refreshNowMenuItem;
    private readonly ToolStripMenuItem _calibrateAntigravityMenuItem;
    private readonly ToolStripMenuItem _quotaMenuItem;
    private readonly ToolStripMenuItem _pinQuotaMenuItem;
    private readonly ToolStripMenuItem _startupMenuItem;
    private readonly ToolStripMenuItem _settingsMenuItem;
    private readonly ToolStripMenuItem _checkUpdatesMenuItem;
    private readonly ToolStripMenuItem _exitMenuItem;

    private MainForm? _mainForm;
    private QuotaPopupForm? _quotaPopup;
    private DashboardSnapshot _lastSnapshot;
    private ReleaseInfo? _latestRelease;
    private bool _quotaPopupPinned;
    private bool _contextMenuOpen;
    private bool _disposed;

    public TrayApplicationContext(bool isAutoStart = false)
    {
        _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        AppPaths.EnsureDirectories();
        _settingsStore = new AppSettingsStore(AppPaths.SettingsPath);
        var settings = _settingsStore.Load();
        I18n.SetLanguage(settings.Language);
        new StartupManager().SyncStartupPathIfEnabled();
        var pricing = PricingService.LoadOrCreate(AppPaths.PricingPath, Path.Combine(AppContext.BaseDirectory, "Pricing", "default-pricing.json"));
        _database = new UsageDatabase(AppPaths.DatabasePath);
        var repository = new UsageRepository(_database);
        var providers = new Providers.IUsageProvider[] { new CodexProvider(), new AntigravityProvider() };
        _coordinator = new RefreshCoordinator(providers, _settingsStore, repository, pricing, new UsageAggregator(repository, pricing), settings);
        _lastSnapshot = _coordinator.CurrentSnapshot;
        _coordinator.SnapshotChanged += (_, snapshot) => _uiContext.Post(_ => ApplySnapshot(snapshot), null);

        _singleClickTimer = new System.Windows.Forms.Timer
        {
            Interval = Math.Max(180, Math.Min(350, SystemInformation.DoubleClickTime))
        };
        _singleClickTimer.Tick += (_, _) =>
        {
            _singleClickTimer.Stop();
            if (!_contextMenuOpen) ToggleQuotaPopup();
        };

        _applicationIcon = AppIcon.Create();
        _notifyIcon = new NotifyIcon { Icon = _applicationIcon, Visible = true, Text = "QuotaTrace" };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                if (_quotaPopup is { IsDisposed: false, Visible: true })
                {
                    _singleClickTimer.Stop();
                    HideQuotaPopup();
                }
                else
                {
                    _singleClickTimer.Stop();
                    _singleClickTimer.Start();
                }
            }
        };
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                _singleClickTimer.Stop();
                HideQuotaPopup();
                ShowMainForm();
            }
        };

        var menu = new ContextMenuStrip();
        menu.Opening += (_, _) =>
        {
            _contextMenuOpen = true;
            _singleClickTimer.Stop();
            HideQuotaPopup();
        };
        menu.Closed += (_, _) =>
        {
            _contextMenuOpen = false;
            if (_quotaPopupPinned) ShowQuotaPopup();
        };

        _openDashboardMenuItem = new ToolStripMenuItem(string.Empty, null, (_, _) => ShowMainForm());
        _refreshNowMenuItem = new ToolStripMenuItem(string.Empty, null, async (_, _) => await RefreshAsync(false, forceQuotaRefresh: true));
        _calibrateAntigravityMenuItem = new ToolStripMenuItem(string.Empty, null, (_, _) => CalibrateAntigravity());
        _quotaMenuItem = new ToolStripMenuItem(string.Empty) { Enabled = false };
        _pinQuotaMenuItem = new ToolStripMenuItem(string.Empty) { CheckOnClick = true };
        _pinQuotaMenuItem.Click += (_, _) => SetQuotaPopupPinned(_pinQuotaMenuItem.Checked);

        _startupMenuItem = new ToolStripMenuItem(string.Empty) { Checked = settings.StartWithWindows, CheckOnClick = true };
        _startupMenuItem.Click += (_, _) => { try { new StartupManager().SetEnabled(_startupMenuItem.Checked); } catch { } };

        _settingsMenuItem = new ToolStripMenuItem(string.Empty, null, (_, _) => ShowSettings());
        _checkUpdatesMenuItem = new ToolStripMenuItem(string.Empty, null, async (_, _) => await CheckForUpdatesManuallyAsync());
        _exitMenuItem = new ToolStripMenuItem(string.Empty, null, (_, _) => ExitApplication());

        menu.Items.Add(_openDashboardMenuItem);
        menu.Items.Add(_refreshNowMenuItem);
        menu.Items.Add(_calibrateAntigravityMenuItem);
        menu.Items.Add(_quotaMenuItem);
        menu.Items.Add(_pinQuotaMenuItem);
        menu.Items.Add(_startupMenuItem);
        menu.Items.Add(_settingsMenuItem);
        menu.Items.Add(_checkUpdatesMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_exitMenuItem);
        _notifyIcon.ContextMenuStrip = menu;
        _notifyIcon.BalloonTipClicked += (_, _) =>
        {
            if (_latestRelease != null) ShowUpdateDialog(_latestRelease);
        };

        UpdateMenuTexts();
        I18n.LanguageChanged += HandleLanguageChanged;

        _refreshTimer = new System.Threading.Timer(async _ => await RefreshAsync(false), null,
            TimeSpan.FromSeconds(settings.RefreshSeconds), TimeSpan.FromSeconds(settings.RefreshSeconds));
        ApplySnapshot(_lastSnapshot);

        var now = DateTimeOffset.UtcNow;
        var isWeeklyFullScanDue = !settings.LastFullScanUtc.HasValue || (now - settings.LastFullScanUtc.Value).TotalDays >= 7;
        _ = RefreshAsync(isWeeklyFullScanDue);
        _ = StartBackgroundUpdateCheckAsync();

        if (!isAutoStart)
        {
            _uiContext.Post(_ => ShowMainForm(), null);
        }
    }

    public void ActivateMainForm()
    {
        _uiContext.Post(_ =>
        {
            ShowMainForm();
            if (_mainForm is { IsDisposed: false })
            {
                _mainForm.WindowState = FormWindowState.Normal;
                _mainForm.BringToFront();
                _mainForm.Activate();
            }
        }, null);
    }

    private void HandleLanguageChanged() => _uiContext.Post(_ => UpdateMenuTexts(), null);

    private void UpdateMenuTexts()
    {
        _openDashboardMenuItem.Text = I18n.T("打开仪表盘", "Open Dashboard");
        _refreshNowMenuItem.Text = I18n.T("立即刷新（增量）", "Refresh Now (Incremental)");
        _calibrateAntigravityMenuItem.Text = I18n.T("校准 Antigravity 额度...", "Calibrate Antigravity Quota...");
        _calibrateAntigravityMenuItem.Visible = _coordinator.Settings.EnableAntigravity;
        _pinQuotaMenuItem.Text = I18n.T("固定显示额度摘要", "Pin Quota Summary");
        _startupMenuItem.Text = I18n.T("开机启动", "Start with Windows");
        _settingsMenuItem.Text = I18n.T("设置", "Settings");
        _checkUpdatesMenuItem.Text = I18n.T("检查更新...", "Check for Updates...");
        _exitMenuItem.Text = I18n.T("退出", "Exit");
        UpdateTooltip(_lastSnapshot);
    }

    private async Task RefreshAsync(bool force, bool forceQuotaRefresh = false)
    {
        try { await _coordinator.RefreshAsync(force, forceQuotaRefresh: forceQuotaRefresh); } catch { }
    }

    private void ApplySnapshot(DashboardSnapshot snapshot)
    {
        if (_disposed) return;
        _lastSnapshot = snapshot;
        if (_mainForm is { IsDisposed: false }) _mainForm.RefreshCurrentSelection();
        if (_quotaPopup is { IsDisposed: false, Visible: true })
        {
            _quotaPopup.UpdateProviderSettings(_coordinator.Settings.EnableCodex, _coordinator.Settings.EnableAntigravity);
            _quotaPopup.SetSnapshot(snapshot);
        }
        UpdateTooltip(snapshot);
    }

    private void ShowMainForm()
    {
        _mainForm ??= CreateMainForm();
        if (!_mainForm.Visible) _mainForm.Show();
        _mainForm.WindowState = FormWindowState.Normal;
        _mainForm.Activate();
        _mainForm.RefreshCurrentSelection();
    }

    private MainForm CreateMainForm()
    {
        var form = new MainForm(_coordinator, _settingsStore);
        WindowGeometryPersistence.Attach(form, _settingsStore);
        return form;
    }

    private void ShowSettings()
    {
        ShowMainForm();
        using var form = new SettingsForm(_settingsStore, _coordinator);
        form.ShowDialog(_mainForm);
        UpdateMenuTexts();
        if (form.LatestManualSnapshot is not null)
        {
            ApplySnapshot(form.LatestManualSnapshot);
        }
        _quotaPopup?.UpdateProviderSettings(_coordinator.Settings.EnableCodex, _coordinator.Settings.EnableAntigravity);
        _mainForm?.RefreshCurrentSelection();
    }

    private void CalibrateAntigravity()
    {
        var existing = _coordinator.GetLatestQuotas(ProviderKind.Antigravity);
        using var dialog = new AntigravityManualQuotaDialog(existing);
        var owner = _mainForm is { IsDisposed: false, Visible: true } ? _mainForm : null;
        if ((owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog()) != DialogResult.OK)
            return;

        if (dialog.ResultSnapshots.Count == 0)
            return;

        var snapshot = _coordinator.SaveManualAntigravityQuotas(dialog.ResultSnapshots);
        ApplySnapshot(snapshot);
        _mainForm?.RefreshCurrentSelection();
    }

    private void ToggleQuotaPopup()
    {
        if (_quotaPopup is { IsDisposed: false, Visible: true })
            HideQuotaPopup();
        else
            ShowQuotaPopup();
    }

    private void TogglePinnedQuotaPopup() => SetQuotaPopupPinned(!_quotaPopupPinned);

    private void SetQuotaPopupPinned(bool pinned)
    {
        if (_disposed) return;
        _quotaPopupPinned = pinned;
        _pinQuotaMenuItem.Checked = pinned;
        if (!pinned)
        {
            HideQuotaPopup();
            return;
        }

        if (!_contextMenuOpen) ShowQuotaPopup();
    }

    private void ShowQuotaPopup()
    {
        if (_disposed || _contextMenuOpen || _notifyIcon.ContextMenuStrip?.Visible == true) return;
        _quotaPopup ??= CreateQuotaPopup();
        _quotaPopup.UpdateProviderSettings(_coordinator.Settings.EnableCodex, _coordinator.Settings.EnableAntigravity);
        _quotaPopup.SetSnapshot(_lastSnapshot);
        _quotaPopup.ShowAt(Cursor.Position);
    }

    private QuotaPopupForm CreateQuotaPopup()
    {
        var popup = new QuotaPopupForm();
        popup.UpdateProviderSettings(_coordinator.Settings.EnableCodex, _coordinator.Settings.EnableAntigravity);
        popup.CloseRequested += (_, _) => SetQuotaPopupPinned(false);
        popup.DismissRequested += (_, _) =>
        {
            if (!_quotaPopupPinned) HideQuotaPopup();
        };
        return popup;
    }

    private void HideQuotaPopup()
    {
        if (_quotaPopup is { IsDisposed: false, Visible: true }) _quotaPopup.Hide();
    }

    private void UpdateTooltip(DashboardSnapshot snapshot)
    {
        var text = QuotaDisplayFormatter.BuildCompactText(snapshot, _coordinator.Settings.EnableCodex, _coordinator.Settings.EnableAntigravity);
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
        _quotaMenuItem.Text = $"{I18n.T("额度：", "Quota: ")}{text}";
    }

    private async Task StartBackgroundUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(5000);
            if (_disposed) return;
            var settings = _settingsStore.Load();
            if (!settings.CheckUpdatesOnStartup) return;

            var result = await AppUpdateService.CheckForUpdateAsync();
            if (result.IsUpdateAvailable && result.LatestRelease != null && !_disposed)
            {
                _latestRelease = result.LatestRelease;
                _uiContext.Post(_ =>
                {
                    if (_disposed) return;
                    _notifyIcon.BalloonTipTitle = "QuotaTrace " + I18n.T("发现新版本", "New Version Available");
                    _notifyIcon.BalloonTipText = I18n.Format(
                        "发现新版本 {0}，点击查看并升级。",
                        "New version {0} is available. Click to view and update.",
                        result.LatestRelease.TagName);
                    _notifyIcon.ShowBalloonTip(6000);
                }, null);
            }
        }
        catch
        {
            // 忽略后台静默更新检测失败
        }
    }

    private async Task CheckForUpdatesManuallyAsync()
    {
        try
        {
            var result = await AppUpdateService.CheckForUpdateAsync();
            if (result.IsUpdateAvailable && result.LatestRelease != null)
            {
                ShowUpdateDialog(result.LatestRelease);
            }
            else if (string.IsNullOrEmpty(result.ErrorMessage))
            {
                MessageBox.Show(
                    I18n.Format("当前已是最新版本 ({0})，暂无可用更新。",
                                "You are running the latest version ({0}).",
                                AppUpdateService.GetCurrentVersionString()),
                    "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(
                    I18n.Format("检查更新失败：{0}\r\n请检查网络连接或稍后重试。",
                                "Failed to check for updates: {0}",
                                result.ErrorMessage),
                    "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "QuotaTrace", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowUpdateDialog(ReleaseInfo release)
    {
        using var dlg = new UpdateDialog(release);
        dlg.ShowDialog();
    }

    private void ExitApplication()
    {
        DisposeResources();
        ExitThread();
    }

    private void DisposeResources()
    {
        if (_disposed) return;
        _disposed = true;
        I18n.LanguageChanged -= HandleLanguageChanged;
        _singleClickTimer.Stop();
        _singleClickTimer.Dispose();
        _quotaPopup?.Dispose();
        _refreshTimer.Dispose();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _applicationIcon.Dispose();
        _coordinator.Dispose();
        _database.Dispose();
        if (_mainForm is { IsDisposed: false })
        {
            WindowGeometryPersistence.Save(_mainForm, _settingsStore);
            _mainForm.Dispose();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) DisposeResources();
        base.Dispose(disposing);
    }
}

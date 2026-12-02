using System.Drawing.Drawing2D;
using UsageTray.App;
using UsageTray.Core;
using UsageTray.Providers.Antigravity;
using UsageTray.Services;

namespace UsageTray.UI.Controls;

public sealed class QuotaSummaryControl : UserControl
{
    private DashboardSnapshot? _snapshot;
    private readonly Font _titleFont;
    private readonly Font _sectionFont;
    private readonly Font _boldFont;
    private readonly Font _regularFont;
    private readonly Font _smallFont;

    public bool ShowDismissHint { get; set; }
    public bool ShowHeader { get; set; } = true;
    public bool ShowFooterNote { get; set; } = true;
    public bool IsLocked { get; set; }
    public bool EnableCodex { get; set; } = true;
    public bool EnableAntigravity { get; set; } = true;

    public QuotaSummaryControl()
    {
        _titleFont = new Font("Segoe UI", 10F, FontStyle.Bold, GraphicsUnit.Point);
        _sectionFont = new Font("Segoe UI", 9F, FontStyle.Bold, GraphicsUnit.Point);
        _boldFont = new Font("Segoe UI", 9F, FontStyle.Bold, GraphicsUnit.Point);
        _regularFont = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        _smallFont = new Font("Segoe UI", 8F, FontStyle.Regular, GraphicsUnit.Point);

        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
        BackColor = Color.White;
        DoubleBuffered = true;
        AutoScroll = true;
    }

    public void SetSnapshot(DashboardSnapshot? snapshot)
    {
        _snapshot = snapshot;
        RecalculateContentSize();
        Invalidate();
    }

    public int MeasureHeight(int width)
    {
        using var g = CreateGraphics();
        return MeasureContentHeight(g, width);
    }

    private void RecalculateContentSize()
    {
        if (_titleFont is null || IsDisposed) return;
        using var g = CreateGraphics();
        var width = Math.Max(ClientSize.Width, (int)Math.Round(560f * DeviceDpi / 96f));
        var height = MeasureContentHeight(g, width);
        AutoScrollMinSize = new Size(width - 20, height);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_titleFont is null || IsDisposed) return;
        RecalculateContentSize();
        Invalidate();
    }

    private int MeasureContentHeight(Graphics g, int width)
    {
        if (_titleFont is null || _regularFont is null) return 60;
        var y = 14;
        if (ShowHeader)
        {
            y += _titleFont.Height + 10;
            y += 1; // Divider
            y += 8;
        }

        if (_snapshot is null)
        {
            y += _regularFont.Height + 20;
            return y;
        }

        if (!EnableAntigravity && !EnableCodex)
        {
            y += _regularFont.Height + 20;
            return y;
        }

        // Section 1: Antigravity
        if (EnableAntigravity)
        {
            y += _sectionFont.Height + 6;
            var rawAgSnapshots = _snapshot.Quotas
                .Where(q => q.Snapshot.Provider == ProviderKind.Antigravity &&
                            !IsArgon(q.Snapshot) &&
                            !q.Snapshot.IsExpiredStaleAntigravityFiveHour())
                .Select(q => q.Snapshot).ToList();
            var agSnapshots = DeduplicateAntigravityQuotas(rawAgSnapshots);
            if (agSnapshots.Count == 0)
            {
                y += _regularFont.Height + 4;
            }
            else
            {
                var fiveHour = agSnapshots.Where(IsFiveHour).ToList();
                if (fiveHour.Count > 0) y += MeasureQuotaWindowHeight(fiveHour);
                var weekly = agSnapshots.Where(IsWeekly).ToList();
                if (weekly.Count > 0) y += MeasureQuotaWindowHeight(weekly);
                var others = agSnapshots.Where(s => !IsFiveHour(s) && !IsWeekly(s)).ToList();
                if (others.Count > 0) y += MeasureQuotaWindowHeight(others);
            }

            // Antigravity Weekly Cycle Estimates
            var agWeeklyEstimates = (_snapshot.AntigravityEstimates?
                .Where(e => e.WindowKind == "weekly" && !IsArgonEstimate(e))
                .ToList() ?? []).ToList();

            if (agWeeklyEstimates.Count == 0)
            {
                var weeklySnaps = agSnapshots.Where(IsWeekly).ToList();
                if (weeklySnaps.Count > 0)
                {
                    agWeeklyEstimates = weeklySnaps.Select(w =>
                    {
                        var isGemini = (w.DisplayLabel?.Contains("Gemini", StringComparison.OrdinalIgnoreCase) == true) || (w.ModelOrPoolId?.Contains("Gemini", StringComparison.OrdinalIgnoreCase) == true);
                        var name = isGemini ? "Gemini Models" : "Claude and GPT models";
                        var rem = w.EffectiveRemainingFraction();
                        var used = rem.HasValue ? Math.Clamp(1.0 - rem.Value, 0.0, 1.0) : (double?)null;
                        return new AntigravityQuotaEstimate(w.ModelOrPoolId ?? string.Empty, "weekly", name, rem, w.ResetAt, null, used, null, QuotaEstimateConfidence.Low, 0, null, null, null, null);
                    }).ToList();
                }
            }

            if (agWeeklyEstimates.Count > 0)
            {
                y += 2;
                y += _boldFont.Height + 3;
                foreach (var _ in agWeeklyEstimates)
                {
                    y += _regularFont.Height + 3;
                    y += _regularFont.Height + 4;
                }
            }
        }

        if (EnableAntigravity && EnableCodex)
        {
            y += 6;
            y += 1; // Divider
            y += 8;
        }

        // Section 2: Codex
        if (EnableCodex)
        {
            y += _sectionFont.Height + 6;
            var codexSnapshots = _snapshot.Quotas
                .Where(q => q.Snapshot.Provider == ProviderKind.Codex)
                .Select(q => q.Snapshot).ToList();

            if (codexSnapshots.Count > 0)
            {
                var fiveHour = codexSnapshots.Where(IsFiveHour).ToList();
                if (fiveHour.Count > 0) y += MeasureQuotaWindowHeight(fiveHour);
                var weekly = codexSnapshots.Where(IsWeekly).ToList();
                if (weekly.Count > 0) y += MeasureQuotaWindowHeight(weekly);
                var others = codexSnapshots.Where(s => !IsFiveHour(s) && !IsWeekly(s)).ToList();
                if (others.Count > 0) y += MeasureQuotaWindowHeight(others);

                if (codexSnapshots.Any(s => s.IsResetPassed()))
                {
                    y += _smallFont.Height + 4;
                }
            }
            else
            {
                y += _regularFont.Height + 4;
            }

            // Codex Weekly Cycle & Projection
            var codexCycles = _snapshot.CodexWeeklyCycles.Count > 0
                ? _snapshot.CodexWeeklyCycles
                : _snapshot.CodexWeeklyCycle != null
                    ? [_snapshot.CodexWeeklyCycle]
                    : [];

            if (codexCycles.Count > 0)
            {
                y += 2;
                y += _boldFont.Height + 3;
                foreach (var cycle in codexCycles)
                {
                    y += _regularFont.Height + 3;
                    y += _regularFont.Height + 4;

                    if (!ShowHeader && cycle.ModelProjections is { Count: > 0 })
                    {
                        foreach (var _ in cycle.ModelProjections)
                        {
                            y += _regularFont.Height + 4;
                        }
                    }
                }
            }
        }

        if (EnableAntigravity || EnableCodex)
        {
            y += 6;
            y += 1; // Divider
            y += 8;
        }

        // Footer / Timestamp
        y += _smallFont.Height + 6;

        if (ShowFooterNote)
        {
            y += (_smallFont.Height + 3) * 2 + 6;
        }

        y += 10;
        return y;
    }

    private int MeasureQuotaWindowHeight(IReadOnlyList<QuotaSnapshot> snapshots)
    {
        if (snapshots.Count == 0) return 0;
        return _boldFont.Height + 2 + (_regularFont.Height + _smallFont.Height + 7) * snapshots.Count + 1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_titleFont is null || _regularFont is null || _smallFont is null) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        // Apply scroll offset
        g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);

        var bounds = ClientRectangle;
        var width = Math.Max(bounds.Width, AutoScrollMinSize.Width);
        var padX = (int)Math.Round(16f * DeviceDpi / 96f);
        var y = (int)Math.Round(12f * DeviceDpi / 96f);

        using var titleBrush = new SolidBrush(Color.FromArgb(15, 23, 42));
        using var hintBrush = new SolidBrush(Color.FromArgb(148, 163, 184));
        using var dividerPen = new Pen(Color.FromArgb(226, 232, 240));

        // Header
        if (ShowHeader)
        {
            g.DrawString(I18n.T("额度与用量摘要", "Quota & Usage Summary"), _titleFont, titleBrush, padX, y);
            if (ShowDismissHint)
            {
                var closeText = IsLocked
                    ? I18n.T("已拖动锁定 (点击面板关闭)", "Locked (Click panel to close)")
                    : I18n.T("点击任意位置关闭 (支持拖动)", "Click anywhere to close (Draggable)");
                var closeSize = TextRenderer.MeasureText(g, closeText, _smallFont);
                g.DrawString(closeText, _smallFont, hintBrush, width - padX - closeSize.Width, y + (_titleFont.Height - _smallFont.Height) / 2);
            }

            y += _titleFont.Height + 8;
            g.DrawLine(dividerPen, padX, y, width - padX, y);
            y += 8;
        }

        if (_snapshot is null)
        {
            using var muted = new SolidBrush(Color.FromArgb(100, 116, 139));
            g.DrawString(I18n.T("暂无额度快照，请先刷新。", "No quota snapshots available. Please refresh."), _regularFont, muted, padX, y);
            return;
        }

        if (!EnableAntigravity && !EnableCodex)
        {
            using var muted = new SolidBrush(Color.FromArgb(100, 116, 139));
            g.DrawString(I18n.T("所有提供商均已禁用，请在设置中开启。", "All providers are disabled. Please enable them in Settings."), _regularFont, muted, padX, y);
            return;
        }

        // Section 1: Antigravity
        if (EnableAntigravity)
        {
            var agViews = _snapshot.Quotas
                .Where(q => q.Snapshot.Provider == ProviderKind.Antigravity &&
                            !IsArgon(q.Snapshot) &&
                            !q.Snapshot.IsExpiredStaleAntigravityFiveHour())
                .ToList();
            var rawAgSnapshots = agViews.Select(q => q.Snapshot).ToList();
            var agSnapshots = DeduplicateAntigravityQuotas(rawAgSnapshots);
            var agPlan = agSnapshots
                .Where(s => !string.IsNullOrWhiteSpace(s.PlanTier))
                .OrderByDescending(s => s.CapturedAt)
                .Select(s => s.PlanTier)
                .FirstOrDefault();

            var (agStatusBadge, agStatusBg, agStatusBorder, agStatusFore) = ResolveAntigravityStatusBadge(agSnapshots);

            var agTitle = I18n.T("Antigravity 额度与周订阅", "Antigravity Quota & Weekly Sub");
            DrawSectionHeader(g, padX, ref y, agTitle, agPlan, agStatusBadge, Color.FromArgb(59, 130, 246),
                agStatusBg, agStatusBorder, agStatusFore);

            if (agSnapshots.Count == 0)
            {
                using var muted = new SolidBrush(Color.FromArgb(148, 163, 184));
                g.DrawString(I18n.T("暂无可用额度快照，可点击“手动校准”或在 agy CLI 中运行 /usage 同步。", "No quota snapshot. Use 'Calibrate Quota' or run /usage in agy CLI."), _regularFont, muted, padX + 8, y);
                y += _regularFont.Height + 4;
            }
            else
            {
                var fiveHour = agSnapshots.Where(IsFiveHour)
                    .OrderBy(s => (s.DisplayLabel?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true) || (s.ModelOrPoolId?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true) ? 0 : 1)
                    .ToList();
                if (fiveHour.Count > 0) DrawQuotaWindowLine(g, padX + 8, ref y, I18n.T("5 小时窗口", "5-Hour Window"), fiveHour);

                var weekly = agSnapshots.Where(IsWeekly)
                    .OrderBy(s => (s.DisplayLabel?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true) || (s.ModelOrPoolId?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true) ? 0 : 1)
                    .ToList();
                if (weekly.Count > 0) DrawQuotaWindowLine(g, padX + 8, ref y, I18n.T("周窗口", "Weekly Window"), weekly);

                var others = agSnapshots.Where(s => !IsFiveHour(s) && !IsWeekly(s))
                    .OrderBy(s => (s.DisplayLabel?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true) || (s.ModelOrPoolId?.Contains("gemini", StringComparison.OrdinalIgnoreCase) == true) ? 0 : 1)
                    .ToList();
                if (others.Count > 0) DrawQuotaWindowLine(g, padX + 8, ref y, I18n.T("其他窗口", "Other Windows"), others);
            }

            // Antigravity Weekly Cycle Estimates (Gemini, Claude/GPT)
            var agWeeklyEstimates = (_snapshot.AntigravityEstimates?
                .Where(e => e.WindowKind == "weekly" && !IsArgonEstimate(e))
                .ToList() ?? []).ToList();

            if (agWeeklyEstimates.Count == 0)
            {
                var weeklySnaps = agSnapshots.Where(IsWeekly).ToList();
                if (weeklySnaps.Count > 0)
                {
                    agWeeklyEstimates = weeklySnaps.Select(w =>
                    {
                        var isGemini = (w.DisplayLabel?.Contains("Gemini", StringComparison.OrdinalIgnoreCase) == true) || (w.ModelOrPoolId?.Contains("Gemini", StringComparison.OrdinalIgnoreCase) == true);
                        var name = isGemini ? "Gemini Models" : "Claude and GPT models";
                        var rem = w.EffectiveRemainingFraction();
                        var used = rem.HasValue ? Math.Clamp(1.0 - rem.Value, 0.0, 1.0) : (double?)null;
                        return new AntigravityQuotaEstimate(w.ModelOrPoolId ?? string.Empty, "weekly", name, rem, w.ResetAt, null, used, null, QuotaEstimateConfidence.Low, 0, null, null, null, null);
                    }).ToList();
                }
            }

            agWeeklyEstimates = agWeeklyEstimates
                .OrderBy(e => (e.DisplayName?.Contains("Gemini", StringComparison.OrdinalIgnoreCase) == true) ? 0 : 1)
                .ToList();

            if (agWeeklyEstimates.Count > 0)
            {
                y += 2;
                using var estHeaderBrush = new SolidBrush(Color.FromArgb(71, 85, 105));
                g.DrawString(I18n.T("周订阅统计与预估 (本轮 7 天窗口)", "Weekly Sub Stats & Estimates (7-Day Window)"), _boldFont, estHeaderBrush, padX + 8, y);
                y += _boldFont.Height + 3;

                foreach (var est in agWeeklyEstimates)
                {
                    var usedText = est.ConsumedFraction.HasValue ? $"{est.ConsumedFraction.Value:P0}" : (est.RemainingFraction.HasValue ? $"{1.0 - est.RemainingFraction.Value:P0}" : I18n.T("未知", "Unknown"));
                    var cycleCostText = est.ObservedCostUsd.HasValue ? "$" + est.ObservedCostUsd.Value.ToString("0.00") : "—";
                    var estCostText = est.EstimatedFullQuotaUsd.HasValue
                        ? I18n.Format("约 ${0:0.00}", "~ ${0:0.00}", est.EstimatedFullQuotaUsd.Value)
                        : LocalizeEstimateNote(est.CalculationDetails);

                    var matchingWeeklySnap = agSnapshots.FirstOrDefault(s =>
                        IsWeekly(s) &&
                        ((est.DisplayName.Contains("Gemini", StringComparison.OrdinalIgnoreCase) &&
                          (s.ModelOrPoolId.Contains("gemini", StringComparison.OrdinalIgnoreCase) || s.DisplayLabel.Contains("gemini", StringComparison.OrdinalIgnoreCase))) ||
                         (!est.DisplayName.Contains("Gemini", StringComparison.OrdinalIgnoreCase) &&
                          !s.ModelOrPoolId.Contains("gemini", StringComparison.OrdinalIgnoreCase))));
                    var isStale = est.CalculationDetails == "快照待更新";
                    var estBadge = !est.EstimatedFullQuotaUsd.HasValue
                        ? string.Empty
                        : matchingWeeklySnap?.IsManualCalibration == true
                            ? I18n.T("（手动校准）", " (Manual)")
                            : matchingWeeklySnap?.IsCliSync == true
                                ? I18n.T("（CLI 同步）", " (CLI Sync)")
                                : isStale ? I18n.T("（待更新）", " (Pending Update)") : I18n.T("（仅本机样本）", " (Local Samples)");

                    var cycleKey = I18n.Format("{0} 本轮参考金额", "{0} Cycle Sub Ref", est.DisplayName);
                    var fullKey = I18n.Format("{0} 满额样本外推", "{0} Est. Full Quota", est.DisplayName);
                    var consumedNote = I18n.Format("（已消耗 {0}）", " (Consumed {0})", usedText);

                    DrawKeyValueHighlight(g, padX + 16, ref y, cycleKey, cycleCostText, consumedNote, Color.FromArgb(37, 99, 235));
                    DrawKeyValueHighlight(g, padX + 16, ref y, fullKey, estCostText, estBadge, Color.FromArgb(5, 150, 105));
                }
            }
        }

        if (EnableAntigravity && EnableCodex)
        {
            y += 6;
            g.DrawLine(dividerPen, padX, y, width - padX, y);
            y += 8;
        }

        // Section 2: Codex
        if (EnableCodex)
        {
            var codexViews = _snapshot.Quotas.Where(q => q.Snapshot.Provider == ProviderKind.Codex).ToList();
            var codexSnapshots = codexViews.Select(q => q.Snapshot).ToList();
            var codexPlan = codexSnapshots
                .Where(s => !UsageAggregator.IsReserveSnapshot(s) && !string.IsNullOrWhiteSpace(s.PlanTier))
                .OrderByDescending(s => s.CapturedAt)
                .Select(s => s.PlanTier)
                .FirstOrDefault()
                ?? codexSnapshots
                .Where(s => !UsageAggregator.IsReserveSnapshot(s) && !string.IsNullOrWhiteSpace(s.PlanTier))
                .Select(s => s.PlanTier)
                .FirstOrDefault();

            var codexTitle = I18n.T("Codex 额度与周订阅", "Codex Quota & Weekly Sub");
            DrawSectionHeader(g, padX, ref y, codexTitle, codexPlan, null, Color.FromArgb(16, 185, 129));

            if (codexSnapshots.Count > 0)
            {
                var fiveHour = codexSnapshots.Where(IsFiveHour).ToList();
                if (fiveHour.Count > 0) DrawQuotaWindowLine(g, padX + 8, ref y, I18n.T("5 小时窗口", "5-Hour Window"), fiveHour);
                var weekly = codexSnapshots.Where(IsWeekly).ToList();
                if (weekly.Count > 0) DrawQuotaWindowLine(g, padX + 8, ref y, I18n.T("周窗口", "Weekly Window"), weekly);
                var others = codexSnapshots.Where(s => !IsFiveHour(s) && !IsWeekly(s)).ToList();
                if (others.Count > 0) DrawQuotaWindowLine(g, padX + 8, ref y, I18n.T("其他窗口", "Other Windows"), others);

                var activeSnapshots = codexSnapshots;
                if (activeSnapshots.Any(s => s.IsResetPassed()))
                {
                    using var tipBrush = new SolidBrush(Color.FromArgb(100, 116, 139));
                    g.DrawString(I18n.T("部分窗口已过期；使用对应模型后等待新快照。", "Some windows expired; a new snapshot will be recorded upon model usage."), _smallFont, tipBrush, padX + 8, y);
                    y += _smallFont.Height + 4;
                }
            }
            else
            {
                using var muted = new SolidBrush(Color.FromArgb(100, 116, 139));
                g.DrawString(I18n.T("暂无可用快照（当前 session 未写入 rate_limits）", "No snapshot available (rate_limits not written to active sessions)"), _regularFont, muted, padX + 8, y);
                y += _regularFont.Height + 4;
            }

            // Codex Weekly Cycle & Projection
            var codexCycles = _snapshot.CodexWeeklyCycles.Count > 0
                ? _snapshot.CodexWeeklyCycles
                : _snapshot.CodexWeeklyCycle != null
                    ? [_snapshot.CodexWeeklyCycle]
                    : [];

            if (codexCycles.Count > 0)
            {
                y += 2;
                using var subHeaderBrush = new SolidBrush(Color.FromArgb(71, 85, 105));
                g.DrawString(I18n.T("周订阅统计与预估 (本轮 7 天窗口)", "Weekly Sub Stats & Estimates (7-Day Window)"), _boldFont, subHeaderBrush, padX + 8, y);
                y += _boldFont.Height + 3;

                foreach (var cycle in codexCycles)
                {
                    var usedText = cycle.UsedFraction.HasValue ? $"{cycle.UsedFraction.Value:P0}" : I18n.T("未知", "Unknown");
                    var cycleCostText = cycle.CycleCostUsd.HasValue ? "$" + cycle.CycleCostUsd.Value.ToString("0.00") : "—";
                    var estCostText = cycle.EstimatedWeeklyCostUsd.HasValue
                        ? I18n.Format("约 ${0:0.00}", "~ ${0:0.00}", cycle.EstimatedWeeklyCostUsd.Value)
                        : LocalizeEstimateNote(cycle.EstimateNote);
                    var poolPrefix = codexCycles.Count > 1 ? $"{LocalizePoolName(cycle.PoolName)} " : string.Empty;
                    var isStale = cycle.EstimateNote == "快照待更新";
                    var estBadge = cycle.EstimatedWeeklyCostUsd.HasValue
                        ? (isStale ? I18n.T("（待更新）", " (Pending Update)") : I18n.T("（仅本机样本）", " (Local Samples)"))
                        : string.Empty;

                    var cycleKey = I18n.Format("{0}本轮参考金额", "{0}Cycle Sub Ref", poolPrefix);
                    var fullKey = I18n.Format("{0}满额样本外推", "{0}Est. Full Quota", poolPrefix);
                    var consumedNote = I18n.Format("（已消耗 {0}）", " (Consumed {0})", usedText);

                    DrawKeyValueHighlight(g, padX + 16, ref y, cycleKey, cycleCostText, consumedNote, Color.FromArgb(37, 99, 235));
                    DrawKeyValueHighlight(g, padX + 16, ref y, fullKey, estCostText, estBadge, Color.FromArgb(5, 150, 105));

                    if (!ShowHeader && cycle.ModelProjections is { Count: > 0 })
                    {
                        foreach (var mp in cycle.ModelProjections)
                        {
                            var note = mp.IsFromCurrentCycle
                                ? (isStale ? I18n.T("（实测·待更新）", " (Measured · Pending Update)") : I18n.T("（本周实测）", " (Measured This Week)"))
                                : I18n.T("（历史样本）", " (Historical Samples)");
                            var mpKey = I18n.Format("├─ 按 {0} 测算", "├─ Projected for {0}", mp.ModelId);
                            DrawKeyValueHighlight(g, padX + 28, ref y, mpKey, $"约 ${mp.EstimatedWeeklyCostUsd:0.00}", note, Color.FromArgb(13, 148, 136));
                        }
                    }
                }
            }
        }

        if (EnableAntigravity || EnableCodex)
        {
            y += 6;
            g.DrawLine(dividerPen, padX, y, width - padX, y);
            y += 8;
        }

        // Footer / Timestamp
        using var footerBrush = new SolidBrush(Color.FromArgb(148, 163, 184));
        var refreshStr = I18n.Format("界面刷新：{0:yyyy-MM-dd HH:mm:ss}", "Refreshed: {0:yyyy-MM-dd HH:mm:ss}", _snapshot.RefreshedAt.ToLocalTime());
        g.DrawString(refreshStr, _smallFont, footerBrush, padX, y);
        y += _smallFont.Height + 6;

        if (ShowFooterNote)
        {
            using var noteBrush = new SolidBrush(Color.FromArgb(160, 174, 192));
            g.DrawString(I18n.T("• 订阅参考金额按固定基准计量，并非账单或可用余额。", "• Subscription reference values use fixed benchmarks and are not bills or balances."), _smallFont, noteBrush, padX, y);
            y += _smallFont.Height + 3;
            g.DrawString(I18n.T("• 满额金额仅按本机样本外推；Antigravity 支持手动校准或主动 CLI 同步。", "• Full projections use local samples; Antigravity supports manual calibration or active CLI sync."), _smallFont, noteBrush, padX, y);
        }
    }

    private static (string? Text, Color Bg, Color Border, Color Fore) ResolveAntigravityStatusBadge(IReadOnlyList<QuotaSnapshot> snapshots)
    {
        var active = snapshots.Where(s => !s.IsResetPassed()).ToList();
        var activeWeekly = active.FirstOrDefault(IsWeekly) ?? active.FirstOrDefault();
        if (activeWeekly is null)
        {
            return (I18n.T("待校准 / CLI同步", "Manual / CLI Sync"),
                Color.FromArgb(255, 251, 235), Color.FromArgb(253, 230, 138), Color.FromArgb(180, 83, 9));
        }

        if (activeWeekly.IsManualCalibration)
        {
            return (I18n.T("手动校准", "Manual"),
                Color.FromArgb(239, 246, 255), Color.FromArgb(191, 219, 254), Color.FromArgb(29, 78, 216));
        }

        if (activeWeekly.IsCliUsageSync && !activeWeekly.IsStale())
        {
            return (I18n.T("CLI 自动同步", "CLI Auto Sync"),
                Color.FromArgb(236, 253, 245), Color.FromArgb(167, 243, 208), Color.FromArgb(4, 120, 87));
        }

        if (activeWeekly.IsStatusLineSync)
        {
            return (I18n.T("CLI 同步", "CLI Sync"),
                Color.FromArgb(236, 253, 245), Color.FromArgb(167, 243, 208), Color.FromArgb(4, 120, 87));
        }

        if (activeWeekly.IsStale())
        {
            return (I18n.T("待校准 / CLI同步", "Manual / CLI Sync"),
                Color.FromArgb(255, 251, 235), Color.FromArgb(253, 230, 138), Color.FromArgb(180, 83, 9));
        }

        return (null, default, default, default);
    }

    private void DrawSectionHeader(Graphics g, int x, ref int y, string title, string? badge, string? statusBadge, Color dotColor,
        Color? statusBg = null, Color? statusBorder = null, Color? statusFore = null)
    {
        using var dotBrush = new SolidBrush(dotColor);
        g.FillEllipse(dotBrush, x, y + 4, 8, 8);

        using var titleBrush = new SolidBrush(Color.FromArgb(30, 41, 59));
        g.DrawString(title, _sectionFont, titleBrush, x + 14, y);
        var titleWidth = TextRenderer.MeasureText(g, title, _sectionFont).Width;

        var currentX = x + 18 + titleWidth;

        if (!string.IsNullOrWhiteSpace(badge))
        {
            using var badgeBg = new SolidBrush(Color.FromArgb(240, 249, 255));
            using var badgePen = new Pen(Color.FromArgb(186, 230, 253));
            using var badgeText = new SolidBrush(Color.FromArgb(2, 132, 199));
            var text = badge.Trim();
            var size = TextRenderer.MeasureText(g, text, _smallFont);
            var rect = new Rectangle(currentX, y + 1, size.Width + 8, size.Height + 2);
            g.FillRectangle(badgeBg, rect);
            g.DrawRectangle(badgePen, rect);
            g.DrawString(text, _smallFont, badgeText, currentX + 4, y + 2);
            currentX += rect.Width + 6;
        }

        if (!string.IsNullOrWhiteSpace(statusBadge))
        {
            using var badgeBg = new SolidBrush(statusBg ?? Color.FromArgb(254, 242, 242));
            using var badgePen = new Pen(statusBorder ?? Color.FromArgb(254, 202, 202));
            using var badgeText = new SolidBrush(statusFore ?? Color.FromArgb(220, 38, 38));
            var text = statusBadge.Trim();
            var size = TextRenderer.MeasureText(g, text, _smallFont);
            var rect = new Rectangle(currentX, y + 1, size.Width + 8, size.Height + 2);
            g.FillRectangle(badgeBg, rect);
            g.DrawRectangle(badgePen, rect);
            g.DrawString(text, _smallFont, badgeText, currentX + 4, y + 2);
        }

        y += _sectionFont.Height + 5;
    }

    private void DrawQuotaWindowLine(Graphics g, int x, ref int y, string windowLabel, IReadOnlyList<QuotaSnapshot> snapshots)
    {
        if (snapshots.Count == 0) return;
        using var labelBrush = new SolidBrush(Color.FromArgb(71, 85, 105));
        using var detailBrush = new SolidBrush(Color.FromArgb(100, 116, 139));
        g.DrawString($"{windowLabel}：", _boldFont, labelBrush, x, y);
        y += _boldFont.Height + 2;
        foreach (var snapshot in snapshots)
        {
            var label = $"{ShortLabel(snapshot)}  ";
            g.DrawString(label, _regularFont, labelBrush, x + 12, y);
            var (text, color) = GetRemainingTextAndColor(snapshot);
            using var brush = new SolidBrush(color);
            g.DrawString(text, _boldFont, brush, x + 12 + TextRenderer.MeasureText(g, label, _regularFont).Width, y);
            y += _regularFont.Height + 3;
            var detail = snapshot.IsManualCalibration
                ? I18n.Format("手动校准 {0:MM-dd HH:mm} · 重置 {1}", "Manual {0:MM-dd HH:mm} · Reset {1}", snapshot.CapturedAt.ToLocalTime(), FormatReset(snapshot))
                : snapshot.IsCliSync
                    ? I18n.Format("CLI 同步 {0:MM-dd HH:mm} · 重置 {1}", "CLI Sync {0:MM-dd HH:mm} · Reset {1}", snapshot.CapturedAt.ToLocalTime(), FormatReset(snapshot))
                    : I18n.Format("采样 {0:MM-dd HH:mm} · 重置 {1}", "Sampled {0:MM-dd HH:mm} · Reset {1}", snapshot.CapturedAt.ToLocalTime(), FormatReset(snapshot));
            g.DrawString(detail, _smallFont, detailBrush, x + 12, y);
            y += _smallFont.Height + 4;
        }
        y += 1;
    }

    private void DrawKeyValueHighlight(Graphics g, int x, ref int y, string key, string highlightValue, string note, Color highlightColor)
    {
        using var keyBrush = new SolidBrush(Color.FromArgb(71, 85, 105));
        var keyText = $"{key}：";
        g.DrawString(keyText, _regularFont, keyBrush, x, y);
        var keyWidth = TextRenderer.MeasureText(g, keyText, _regularFont).Width;

        var currentX = x + keyWidth;

        using var valBrush = new SolidBrush(highlightColor);
        g.DrawString(highlightValue, _boldFont, valBrush, currentX, y);
        var valWidth = TextRenderer.MeasureText(g, highlightValue, _boldFont).Width;

        currentX += valWidth;

        if (!string.IsNullOrWhiteSpace(note))
        {
            using var noteBrush = new SolidBrush(Color.FromArgb(100, 116, 139));
            g.DrawString($"  {note}", _regularFont, noteBrush, currentX, y);
        }

        y += _regularFont.Height + 4;
    }

    private static (string Text, Color Color) GetRemainingTextAndColor(QuotaSnapshot snapshot)
    {
        if (!snapshot.RemainingFraction.HasValue) return (I18n.T("剩余未知", "Remaining Unknown"), Color.FromArgb(100, 116, 139));
        var frac = snapshot.RemainingFraction.Value;
        if (snapshot.IsResetPassed())
        {
            return snapshot.IsManualCalibration
                ? (I18n.Format("周期已重置（上次手动校准 {0:P0}）", "Cycle Reset (Last Manual {0:P0})", frac), Color.FromArgb(100, 116, 139))
                : (I18n.Format("待同步（上次 {0:P0}）", "Syncing (Last {0:P0})", frac), Color.FromArgb(100, 116, 139));
        }
        var staleText = snapshot.IsStale() ? I18n.T("（旧快照）", " (Stale)") : "";
        var text = I18n.Format("{0:P0} 剩余{1}", "{0:P0} Remaining{1}", frac, staleText);
        var color = frac switch
        {
            > 0.30 => Color.FromArgb(22, 163, 74),  // Green
            > 0.10 => Color.FromArgb(217, 119, 6),  // Amber
            _ => Color.FromArgb(220, 38, 38)        // Red
        };
        return (text, color);
    }

    private static string FormatReset(QuotaSnapshot snapshot) =>
        !snapshot.ResetAt.HasValue && snapshot.RemainingFraction >= 0.9999
            ? I18n.T("未触发（满额）", "Idle (Full)")
            : TimeFormatter.FormatResetWithRelative(snapshot.ResetAt);

    private static string LocalizeEstimateNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return I18n.T("样本不足", "Insufficient drop");
        return note switch
        {
            "样本消耗不足5%" => I18n.T("样本消耗不足5%", "Drop < 5%"),
            "快照待更新" => I18n.T("快照待更新", "Pending update"),
            "需同周期两个快照" => I18n.T("需同周期两个快照", "Need 2 snapshots"),
            "额度或周期未知" => I18n.T("额度或周期未知", "Quota unknown"),
            "缺少对应本机用量" => I18n.T("缺少对应本机用量", "No local usage"),
            "样本含未定价用量" => I18n.T("样本含未定价用量", "Unpriced usage"),
            "按手动校准外推" => I18n.T("按手动校准外推", "Projected from manual calibration"),
            "按手动校准全周期外推" => I18n.T("按手动校准全周期外推", "Full-cycle manual projection"),
            "按 CLI 同步样本外推" => I18n.T("按 CLI 同步样本外推", "Projected from CLI sync"),
            "按 CLI 同步全周期外推" => I18n.T("按 CLI 同步全周期外推", "Full-cycle CLI sync projection"),
            "按全周期累计消耗外推" => I18n.T("按全周期累计消耗外推", "Full-cycle cumulative projection"),
            _ => note
        };
    }

    private static string LocalizePoolName(string name)
    {
        if (name.Contains("主力")) return I18n.T("Codex 主力模型", "Codex Primary");
        return name;
    }

    private static string ShortLabel(QuotaSnapshot snapshot)
    {
        var label = string.IsNullOrWhiteSpace(snapshot.DisplayLabel) ||
            string.Equals(snapshot.DisplayLabel, snapshot.ModelOrPoolId, StringComparison.OrdinalIgnoreCase)
            ? snapshot.ModelOrPoolId
            : snapshot.DisplayLabel;
        var clean = label
            .Replace("(5小时额度)", "")
            .Replace("(周额度)", "")
            .Replace("(5h)", "")
            .Replace("(weekly)", "")
            .Trim();
        if (clean.Contains("主力")) return I18n.T("Codex 主力模型", "Codex Primary");
        return clean;
    }

    private static bool IsFiveHour(QuotaSnapshot snapshot)
    {
        var value = $"{snapshot.WindowKind} {snapshot.ModelOrPoolId} {snapshot.DisplayLabel}".ToLowerInvariant();
        return value.Contains("5h", StringComparison.Ordinal) || value.Contains("5 h", StringComparison.Ordinal) ||
            value.Contains("5-hour", StringComparison.Ordinal) || value.Contains("5 hour", StringComparison.Ordinal) ||
            value.Contains("five_hour", StringComparison.Ordinal) || value.Contains("five hour", StringComparison.Ordinal) ||
            value.Contains("5小时", StringComparison.Ordinal);
    }

    private static bool IsArgon(QuotaSnapshot snapshot) =>
        (snapshot.ModelOrPoolId?.Contains("argon", StringComparison.OrdinalIgnoreCase) == true) ||
        (snapshot.DisplayLabel?.Contains("argon", StringComparison.OrdinalIgnoreCase) == true);

    private static bool IsArgonEstimate(AntigravityQuotaEstimate estimate) =>
        (estimate.PoolId?.Contains("argon", StringComparison.OrdinalIgnoreCase) == true) ||
        (estimate.DisplayName?.Contains("argon", StringComparison.OrdinalIgnoreCase) == true);

    private static IReadOnlyList<QuotaSnapshot> DeduplicateAntigravityQuotas(IEnumerable<QuotaSnapshot> snapshots)
    {
        var list = snapshots.ToList();
        var hasSpecific = list.Any(s => (s.DisplayLabel?.Contains("Gemini", StringComparison.OrdinalIgnoreCase) == true) ||
                                        (s.DisplayLabel?.Contains("Claude", StringComparison.OrdinalIgnoreCase) == true) ||
                                        (s.DisplayLabel?.Contains("GPT", StringComparison.OrdinalIgnoreCase) == true));
        if (hasSpecific)
        {
            list = list.Where(s => !string.Equals(s.ModelOrPoolId, "Five Hour Limit Remaining", StringComparison.OrdinalIgnoreCase) &&
                                   !string.Equals(s.ModelOrPoolId, "Weekly Limit Remaining", StringComparison.OrdinalIgnoreCase) &&
                                   !string.Equals(s.DisplayLabel, "Five Hour Limit Remaining", StringComparison.OrdinalIgnoreCase) &&
                                   !string.Equals(s.DisplayLabel, "Weekly Limit Remaining", StringComparison.OrdinalIgnoreCase)).ToList();
        }
        return list;
    }

    private static bool IsWeekly(QuotaSnapshot snapshot)
    {
        var value = $"{snapshot.WindowKind} {snapshot.ModelOrPoolId} {snapshot.DisplayLabel}".ToLowerInvariant();
        return value.Contains("week", StringComparison.Ordinal) || value.Contains("weekly", StringComparison.Ordinal) ||
            value.Contains("7-day", StringComparison.Ordinal) || value.Contains("7 day", StringComparison.Ordinal) ||
            value.Contains("7d", StringComparison.Ordinal) || value.Contains("周", StringComparison.Ordinal);
    }

    public static bool IsProOrAbovePlan(string? planTier) => UsageAggregator.IsProOrAbovePlan(planTier);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont.Dispose();
            _sectionFont.Dispose();
            _boldFont.Dispose();
            _regularFont.Dispose();
            _smallFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

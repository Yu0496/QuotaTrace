using UsageTray.Core;
using UsageTray.Data;

namespace UsageTray.Providers.Antigravity;

public sealed class AntigravityProvider : IUsageProvider, IDisposable
{
    public const int ParserVersion = 4;

    private static readonly TimeSpan CliActiveUsagePollInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CliForceScanMinInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CliFailureBackoffInterval = TimeSpan.FromMinutes(10);

    private readonly AntigravityHistoryLocator _historyLocator;
    private readonly AntigravitySqliteHistoryParser _sqliteHistoryParser;
    private readonly AntigravityProjectResolver _projectResolver;
    private readonly AntigravityProcessDiscovery _processDiscovery;
    private readonly AntigravityPortDiscovery _portDiscovery;
    private readonly AntigravityLocalApi _localApi;
    private readonly IAntigravityCliQuotaClient _cliQuotaClient;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly Dictionary<string, SourceFileState?> _sourceStates = new(StringComparer.OrdinalIgnoreCase);

    private DateTimeOffset? _lastCliAttemptUtc;
    private DateTimeOffset? _lastCliSuccessUtc;
    private DateTimeOffset? _lastCliFailureUtc;

    public ProviderKind Kind => ProviderKind.Antigravity;

    public AntigravityProvider(
        AntigravityHistoryLocator? historyLocator = null,
        AntigravitySqliteHistoryParser? sqliteHistoryParser = null,
        AntigravityProjectResolver? projectResolver = null,
        AntigravityProcessDiscovery? processDiscovery = null,
        AntigravityPortDiscovery? portDiscovery = null,
        AntigravityLocalApi? localApi = null,
        IAntigravityCliQuotaClient? cliQuotaClient = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _historyLocator = historyLocator ?? new AntigravityHistoryLocator();
        _sqliteHistoryParser = sqliteHistoryParser ?? new AntigravitySqliteHistoryParser();
        _projectResolver = projectResolver ?? new AntigravityProjectResolver();
        _processDiscovery = processDiscovery ?? new AntigravityProcessDiscovery();
        _portDiscovery = portDiscovery ?? new AntigravityPortDiscovery();
        _localApi = localApi ?? new AntigravityLocalApi();
        _cliQuotaClient = cliQuotaClient ?? new AntigravityCliQuotaClient();
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public Task<ProviderAvailability> DetectAsync(CancellationToken cancellationToken)
    {
        var processes = _processDiscovery.Discover();
        var history = _historyLocator.GetCandidateRoots();
        var available = processes.Count > 0 || history.Count > 0;
        return Task.FromResult(new ProviderAvailability(available, available ? "本地数据源可用" : "未检测到 Antigravity 本地数据源",
            $"进程：{processes.Count}；历史目录：{history.Count}"));
    }

    public async Task<ProviderRefreshResult> RefreshAsync(RefreshContext context, CancellationToken cancellationToken)
    {
        var usage = new List<UsageBucket>();
        var warnings = new List<string>();

        // 1. Load project summaries
        _projectResolver.LoadSummariesFromRoots(_historyLocator.GetCandidateAppRoots());

        // 2. Discover & parse conversation databases
        var dbFiles = _historyLocator.DiscoverConversationDatabaseFiles();
        var historyHasTokens = false;
        var hasNewConversationChanges = false;
        var pricingRules = context.Pricing?.Rules;

        var sourcePaths = context.Repository.GetSourcePaths(ProviderKind.Antigravity);
        var forceRebuild = context.ForceFullScan;
        if (!forceRebuild)
        {
            forceRebuild = sourcePaths.Any(path => context.Repository.GetSourceFile(ProviderKind.Antigravity, path)?.ParserVersion != ParserVersion);
        }

        foreach (var path in dbFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileInfo info;
            try { info = new FileInfo(path); if (!info.Exists) continue; } catch { continue; }
            var fullPath = info.FullName;
            var state = forceRebuild ? null : GetSourceState(context.Repository, fullPath);
            if (!forceRebuild && state is not null && state.FileSize == info.Length && state.MtimeUtcTicks == info.LastWriteTimeUtc.Ticks && state.ParserVersion == ParserVersion)
            {
                continue;
            }

            hasNewConversationChanges = true;
            var parsed = _sqliteHistoryParser.ParseFile(fullPath, _projectResolver, pricingRules);
            var error = parsed.Warnings.Count == 0 ? null : string.Join(" ", parsed.Warnings);
            var firstGen = parsed.Generations.FirstOrDefault();
            var conversationId = firstGen?.ConversationId ?? Path.GetFileNameWithoutExtension(fullPath);
            var projectKey = firstGen?.ProjectKey;
            var modelId = firstGen?.Model;

            context.Repository.ReplaceAntigravitySource(info, parsed.Generations, parsed.Buckets, conversationId, projectKey, modelId, error, ParserVersion);
            RememberSourceState(fullPath, info, conversationId, projectKey, modelId, error);

            usage.AddRange(parsed.Buckets);
            warnings.AddRange(parsed.Warnings);
            if (parsed.Generations.Count > 0) historyHasTokens = true;
        }

        // Clean up deleted/stale source files
        var candidateRoots = _historyLocator.GetCandidateAppRoots();
        if (candidateRoots.Count > 0)
        {
            var discovered = dbFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var stale in sourcePaths.Where(path => !discovered.Contains(path)).ToList())
            {
                context.Repository.DeleteSource(ProviderKind.Antigravity, stale);
                _sourceStates.Remove(stale);
            }
        }

        if (historyHasTokens || string.Equals(context.Repository.GetFlag("antigravity_history_tokens"), "1", StringComparison.Ordinal))
        {
            context.Repository.SetFlag("antigravity_history_tokens", "1");
        }

        // 3. Quota polling: prefer local desktop API when CSRF token is exposed, otherwise fall back to official `agy usage --json`.
        var processes = _processDiscovery.Discover();
        var quotas = new List<QuotaSnapshot>();
        var now = _utcNowProvider();
        AntigravityQuotaResult? localQuota = null;

        if (processes.Count > 0)
        {
            try
            {
                foreach (var process in processes.Where(process => !string.IsNullOrWhiteSpace(process.CsrfToken)))
                {
                    // Keep each CSRF token paired with ports owned by the same language server process.
                    var ports = _portDiscovery.DiscoverCandidatePorts([process]);
                    localQuota = await _localApi.TryGetQuotaAsync(ports, process.CsrfToken, cancellationToken);
                    if (localQuota is not null) break;
                }
                if (localQuota is not null)
                {
                    quotas.AddRange(localQuota.Snapshots);
                    warnings.AddRange(localQuota.Warnings);
                    if (quotas.Count > 0) context.Repository.AddQuotaSnapshots(quotas);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            {
                warnings.Add($"Antigravity quota 查询失败：{exception.Message}");
            }
        }

        if (quotas.Count == 0)
        {
            var latestKnown = context.Repository.GetLatestQuotas(ProviderKind.Antigravity);
            var hasActiveWeekly = latestKnown.Any(s =>
                !s.IsResetPassed(now) &&
                string.Equals(s.WindowKind, "weekly", StringComparison.OrdinalIgnoreCase));
            var hasPassedResetWindow = latestKnown.Any(s =>
                s.ResetAt.HasValue &&
                s.ResetAt.Value <= now &&
                !s.IsExpiredStaleAntigravityFiveHour(now) &&
                (!_lastCliAttemptUtc.HasValue || _lastCliAttemptUtc.Value < s.ResetAt.Value.AddMinutes(2)));

            var cliEnabled = context.Settings.EnableAntigravityCliQuota;
            var cliPath = cliEnabled ? _cliQuotaClient.FindExecutablePath() : null;
            var cliAvailable = !string.IsNullOrWhiteSpace(cliPath);
            string? cliError = null;
            var cliSkippedByThrottle = false;

            if (cliEnabled && cliAvailable)
            {
                var forceCliRefresh = context.ForceFullScan || context.ForceQuotaRefresh;
                if (ShouldPollCliQuota(
                        now,
                        forceCliRefresh,
                        hasNewConversationChanges,
                        hasActiveWeekly,
                        hasPassedResetWindow,
                        context.Settings.AntigravityCliIdlePollMinutes))
                {
                    _lastCliAttemptUtc = now;
                    var cliResult = await _cliQuotaClient.TryGetQuotaAsync(cancellationToken);
                    if (cliResult.Quota is { Snapshots.Count: > 0 })
                    {
                        _lastCliSuccessUtc = now;
                        _lastCliFailureUtc = null;
                        quotas.AddRange(cliResult.Quota.Snapshots);
                        warnings.AddRange(cliResult.Quota.Warnings);
                        context.Repository.AddQuotaSnapshots(quotas);
                    }
                    else if (cliResult.CliAvailable)
                    {
                        _lastCliFailureUtc = now;
                        cliError = cliResult.ErrorMessage;
                    }
                }
                else
                {
                    cliSkippedByThrottle = true;
                }
            }

            if (quotas.Count == 0)
            {
                var hasActiveAlternative = latestKnown.Any(s =>
                    !s.IsResetPassed(now) &&
                    string.Equals(s.WindowKind, "weekly", StringComparison.OrdinalIgnoreCase) &&
                    (s.IsManualCalibration || s.IsStatusLineSync || (s.IsCliUsageSync && !s.IsStale(now))));

                if (!string.IsNullOrWhiteSpace(cliError))
                {
                    warnings.Add(cliError);
                }
                else if (!hasActiveAlternative && !cliSkippedByThrottle)
                {
                    if (processes.Count == 0 && !cliAvailable)
                    {
                        warnings.Add("Antigravity 当前离线；仪表盘将显示最后一次成功 quota 快照。");
                    }
                    else if (!cliEnabled)
                    {
                        warnings.Add("Antigravity 桌面端未暴露本地令牌且已关闭 agy CLI 自动同步；可在设置中开启，或在「额度」页手动校准。");
                    }
                    else if (!cliAvailable)
                    {
                        warnings.Add(processes.All(process => string.IsNullOrWhiteSpace(process.CsrfToken))
                            ? "Antigravity 桌面端未暴露本地令牌，且未检测到官方 agy CLI；可安装 agy CLI 启用自动同步，或在「额度」页手动校准。"
                            : "Antigravity 进程存在，但未探测到可用的本地 quota 接口；可安装 agy CLI 自动同步或在「额度」页手动校准。");
                    }
                }
            }
        }

        return new ProviderRefreshResult(usage, quotas, warnings, _utcNowProvider(),
            historyHasTokens || string.Equals(context.Repository.GetFlag("antigravity_history_tokens"), "1", StringComparison.Ordinal));
    }

    private bool ShouldPollCliQuota(
        DateTimeOffset now,
        bool forceRefresh,
        bool hasNewConversationChanges,
        bool hasActiveWeekly,
        bool hasPassedResetWindow,
        int idlePollMinutes)
    {
        if (!_lastCliAttemptUtc.HasValue) return true;
        var elapsed = now - _lastCliAttemptUtc.Value;
        if (elapsed < TimeSpan.Zero) return true;

        var lastFailed = _lastCliFailureUtc.HasValue &&
            (!_lastCliSuccessUtc.HasValue || _lastCliFailureUtc.Value >= _lastCliSuccessUtc.Value);

        if (forceRefresh)
        {
            return elapsed >= CliForceScanMinInterval;
        }

        if (lastFailed)
        {
            return elapsed >= CliFailureBackoffInterval;
        }

        if (!hasActiveWeekly || hasNewConversationChanges || hasPassedResetWindow)
        {
            return elapsed >= CliActiveUsagePollInterval;
        }

        if (idlePollMinutes <= 0)
        {
            return false;
        }

        return elapsed >= TimeSpan.FromMinutes(idlePollMinutes);
    }

    private SourceFileState? GetSourceState(UsageRepository repository, string path)
    {
        if (_sourceStates.TryGetValue(path, out var state)) return state;
        state = repository.GetSourceFile(ProviderKind.Antigravity, path);
        _sourceStates[path] = state;
        return state;
    }

    private void RememberSourceState(string path, FileInfo file, string? sessionId, string? projectKey, string? lastModel, string? error) =>
        _sourceStates[path] = new SourceFileState(ProviderKind.Antigravity, path, file.Length, file.LastWriteTimeUtc.Ticks,
            file.Length, sessionId, projectKey, lastModel, error, ParserVersion);

    public void Dispose() => _localApi.Dispose();
}

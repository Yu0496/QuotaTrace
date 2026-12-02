using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows.Forms;
using UsageTray.App;
using UsageTray.Core;
using UsageTray.Data;
using UsageTray.Pricing;
using UsageTray.Providers;
using UsageTray.Providers.Antigravity;
using UsageTray.Services;
using UsageTray.UI;
using UsageTray.UI.Controls;

namespace UsageTray.Tests;

public sealed class AntigravityCliQuotaTests
{
    private const string RealAgyUsageJson = """
    {
      "conversation_id": "",
      "status": "SUCCESS",
      "response": "Gemini Models\tWeekly Limit Remaining\t98%\t2026-12-08T06:59:18Z\n",
      "duration_seconds": 0,
      "num_turns": 0,
      "usage": { "input_tokens": 0, "output_tokens": 0, "thinking_tokens": 0, "cache_read_tokens": 0, "total_tokens": 0 },
      "command": {
        "name": "usage",
        "data": {
          "groups": [
            {
              "name": "Gemini Models",
              "buckets": [
                {
                  "id": "gemini-weekly",
                  "name": "Weekly Limit Remaining",
                  "window": "weekly",
                  "remaining_fraction": 0.9835224151611328,
                  "reset_time": "2026-12-08T06:59:18Z"
                },
                {
                  "id": "gemini-5h",
                  "name": "Five Hour Limit Remaining",
                  "window": "5h",
                  "remaining_fraction": 0.9367320537567139,
                  "reset_time": "2026-12-02T22:12:58Z"
                }
              ]
            },
            {
              "name": "Claude and GPT models",
              "buckets": [
                {
                  "id": "3p-weekly",
                  "name": "Weekly Limit Remaining",
                  "window": "weekly",
                  "remaining_fraction": 0.9925102591514587,
                  "reset_time": "2026-12-08T05:50:43Z"
                },
                {
                  "id": "3p-5h",
                  "name": "Five Hour Limit Remaining",
                  "window": "5h",
                  "remaining_fraction": 1,
                  "reset_time": "1970-01-01T00:00:00Z"
                }
              ]
            },
            {
              "name": "Gemini 4 Argon",
              "buckets": [
                {
                  "id": "gemini-argon-wtu-weekly",
                  "name": "Weekly Limit Remaining",
                  "window": "weekly",
                  "remaining_fraction": 0.5,
                  "reset_time": "2026-12-08T05:50:43Z"
                }
              ]
            }
          ]
        }
      }
    }
    """;

    [Fact]
    public void CreateUsageProcessStartInfo_DisablesAutoUpdaterAndHidesConsoleWindow()
    {
        var psi = AntigravityCliQuotaClient.CreateUsageProcessStartInfo(@"C:\fake\agy.exe");
        Assert.Equal(@"C:\fake\agy.exe", psi.FileName);
        Assert.Equal("usage --json", psi.Arguments);
        Assert.False(psi.UseShellExecute);
        Assert.True(psi.CreateNoWindow);
        Assert.Equal(System.Diagnostics.ProcessWindowStyle.Hidden, psi.WindowStyle);
        Assert.True(psi.RedirectStandardInput);
        Assert.True(psi.RedirectStandardOutput);
        Assert.True(psi.RedirectStandardError);
        Assert.Equal("true", psi.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"]);
    }

    [Fact]
    public void ParseCliUsageJson_ParsesRealAgyOutputTreatsEpochAsNullAndFiltersArgon()
    {
        var capturedAt = DateTimeOffset.Parse("2026-12-02T17:20:00Z");
        using var doc = JsonDocument.Parse(RealAgyUsageJson);
        var result = new AntigravityQuotaParser().ParseCliUsageJson(doc.RootElement, capturedAt);

        Assert.Empty(result.Warnings);
        Assert.Equal(4, result.Snapshots.Count);
        Assert.All(result.Snapshots, s => Assert.Equal(QuotaSources.AntigravityCliUsage, s.Source));
        Assert.DoesNotContain(result.Snapshots, s => s.ModelOrPoolId.Contains("argon", StringComparison.OrdinalIgnoreCase));

        var geminiWeekly = Assert.Single(result.Snapshots, s => s.ModelOrPoolId == "gemini-weekly");
        Assert.Equal(0.9835224151611328, geminiWeekly.RemainingFraction!.Value, 6);
        Assert.Equal(DateTimeOffset.Parse("2026-12-08T06:59:18Z"), geminiWeekly.ResetAt);
        Assert.True(geminiWeekly.IsCliUsageSync);
        Assert.True(geminiWeekly.IsCliSync);

        var threePFiveHour = Assert.Single(result.Snapshots, s => s.ModelOrPoolId == "3p-5h");
        Assert.Equal(1.0, threePFiveHour.RemainingFraction!.Value, 6);
        Assert.Null(threePFiveHour.ResetAt);
        Assert.False(threePFiveHour.IsResetPassed(capturedAt));
        Assert.False(threePFiveHour.IsExpiredStaleAntigravityFiveHour(capturedAt));
        Assert.Equal(1.0, threePFiveHour.EffectiveRemainingFraction(capturedAt)!.Value, 6);
    }

    [Fact]
    public void ParseCliUsageJson_RejectsErrorStatusAndExtractsWrappedJson()
    {
        const string wrapped = "warning line\n{\"status\":\"ERROR\",\"error\":\"authentication required\"}\n";
        var extracted = AntigravityCliQuotaClient.ExtractJsonObject(wrapped);
        Assert.NotNull(extracted);

        using var doc = JsonDocument.Parse(extracted!);
        var result = new AntigravityQuotaParser().ParseCliUsageJson(doc.RootElement, DateTimeOffset.UtcNow);
        Assert.Empty(result.Snapshots);
        Assert.Contains(result.Warnings, w => w.Contains("authentication required", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AntigravityProvider_PollsCliQuotaWithThrottlingBackoffAndToggle()
    {
        using var workspace = new TempWorkspace();
        var (database, repo) = RepositoryFactory.Create(workspace);
        using (database)
        {
            var now = DateTimeOffset.Parse("2026-12-02T17:20:00Z");
            var pricing = new PricingService("dummy", PricingService.BuiltInDefaults());
            var emptyHistory = new AntigravityHistoryLocator([workspace.Root]);
            var fakeClient = new FakeCliQuotaClient(() =>
            {
                using var doc = JsonDocument.Parse(RealAgyUsageJson);
                var parsed = new AntigravityQuotaParser().ParseCliUsageJson(doc.RootElement, now);
                return new AntigravityCliQuotaFetchResult(true, parsed, null, @"C:\fake\agy.exe");
            });

            using var provider = new AntigravityProvider(
                historyLocator: emptyHistory,
                cliQuotaClient: fakeClient,
                utcNowProvider: () => now);

            var settings = new AppSettings { EnableAntigravityCliQuota = true }; // default idle poll = 30 min

            // 1. First refresh fetches immediately.
            var r1 = await provider.RefreshAsync(new RefreshContext(settings, repo, pricing, ForceFullScan: false), CancellationToken.None);
            Assert.Equal(1, fakeClient.CallCount);
            Assert.Equal(4, r1.Quotas.Count);
            Assert.Empty(r1.Warnings);
            Assert.Equal(4, repo.GetLatestQuotas(ProviderKind.Antigravity).Count);

            // 2. Refresh 15 minutes later without new conversation changes is throttled (default idle poll is 30 min, no warning).
            now = now.AddMinutes(15);
            var r2 = await provider.RefreshAsync(new RefreshContext(settings, repo, pricing, ForceFullScan: false), CancellationToken.None);
            Assert.Equal(1, fakeClient.CallCount);
            Assert.Empty(r2.Quotas);
            Assert.Empty(r2.Warnings);

            // 3. Refresh 31 minutes after first call polls again.
            now = now.AddMinutes(16);
            var r3 = await provider.RefreshAsync(new RefreshContext(settings, repo, pricing, ForceFullScan: false), CancellationToken.None);
            Assert.Equal(2, fakeClient.CallCount);
            Assert.Equal(4, r3.Quotas.Count);
            Assert.Empty(r3.Warnings);

            // 4. Disabling EnableAntigravityCliQuota skips CLI calls completely.
            now = now.AddMinutes(40);
            var disabledSettings = new AppSettings { EnableAntigravityCliQuota = false };
            await provider.RefreshAsync(new RefreshContext(disabledSettings, repo, pricing, ForceFullScan: true), CancellationToken.None);
            Assert.Equal(2, fakeClient.CallCount);

            // 5. Failure enters 10-minute backoff, while forceQuotaRefresh after 15s overrides backoff.
            fakeClient.NextResultFactory = () => new AntigravityCliQuotaFetchResult(true, null, "agy CLI 尚未登录", @"C:\fake\agy.exe");
            now = now.AddMinutes(40);
            var r5 = await provider.RefreshAsync(new RefreshContext(settings, repo, pricing, ForceFullScan: false), CancellationToken.None);
            Assert.Equal(3, fakeClient.CallCount);
            Assert.Contains(r5.Warnings, w => w.Contains("尚未登录", StringComparison.Ordinal));

            now = now.AddMinutes(3);
            await provider.RefreshAsync(new RefreshContext(settings, repo, pricing, ForceFullScan: false), CancellationToken.None);
            Assert.Equal(3, fakeClient.CallCount); // Backed off

            now = now.AddSeconds(20);
            await provider.RefreshAsync(new RefreshContext(settings, repo, pricing, ForceFullScan: false, ForceQuotaRefresh: true), CancellationToken.None);
            Assert.Equal(4, fakeClient.CallCount); // Manual quota refresh retries after >= 15s
        }
    }

    [Fact]
    public async Task AntigravityProvider_IdlePollZeroSkipsIdleButTriggersOnWindowResetOrManualRefresh()
    {
        using var workspace = new TempWorkspace();
        var (database, repo) = RepositoryFactory.Create(workspace);
        using (database)
        {
            var now = DateTimeOffset.Parse("2026-12-02T17:20:00Z");
            var pricing = new PricingService("dummy", PricingService.BuiltInDefaults());
            var emptyHistory = new AntigravityHistoryLocator([workspace.Root]);
            var fakeClient = new FakeCliQuotaClient(() =>
            {
                using var doc = JsonDocument.Parse(RealAgyUsageJson);
                var parsed = new AntigravityQuotaParser().ParseCliUsageJson(doc.RootElement, now);
                return new AntigravityCliQuotaFetchResult(true, parsed, null, @"C:\fake\agy.exe");
            });

            using var provider = new AntigravityProvider(
                historyLocator: emptyHistory,
                cliQuotaClient: fakeClient,
                utcNowProvider: () => now);

            var idleOffSettings = new AppSettings
            {
                EnableAntigravityCliQuota = true,
                AntigravityCliIdlePollMinutes = 0
            };

            // 1. Initial startup fetch runs once.
            var r1 = await provider.RefreshAsync(new RefreshContext(idleOffSettings, repo, pricing), CancellationToken.None);
            Assert.Equal(1, fakeClient.CallCount);
            Assert.Equal(4, r1.Quotas.Count);

            // 2. Two hours later with no new chats and before 5h reset (22:12:58Z): completely idle, zero CLI calls, snapshot not stale.
            now = now.AddHours(2);
            var r2 = await provider.RefreshAsync(new RefreshContext(idleOffSettings, repo, pricing), CancellationToken.None);
            Assert.Equal(1, fakeClient.CallCount);
            Assert.Empty(r2.Warnings);
            var latestWeekly = Assert.Single(repo.GetLatestQuotas(ProviderKind.Antigravity), q => q.ModelOrPoolId == "gemini-weekly");
            Assert.False(latestWeekly.IsStale(now));

            // 3. Right after gemini-5h reset time (22:12:58Z), reset detection automatically triggers a CLI sync.
            now = DateTimeOffset.Parse("2026-12-02T22:13:10Z");
            var r3 = await provider.RefreshAsync(new RefreshContext(idleOffSettings, repo, pricing), CancellationToken.None);
            Assert.Equal(2, fakeClient.CallCount);
            Assert.Equal(4, r3.Quotas.Count);

            // 4. Manual refresh (ForceQuotaRefresh) after 20s triggers immediately even when idle polling is off.
            now = now.AddSeconds(20);
            var r4 = await provider.RefreshAsync(new RefreshContext(idleOffSettings, repo, pricing, ForceFullScan: false, ForceQuotaRefresh: true), CancellationToken.None);
            Assert.Equal(3, fakeClient.CallCount);
            Assert.Equal(4, r4.Quotas.Count);
        }
    }

    [Fact]
    public void AppSettings_NormalizesCliIdlePollMinutesAndSettingsFormTogglesCombo()
    {
        foreach (var valid in new[] { 0, 5, 15, 30, 60, 120 })
        {
            var s = new AppSettings { AntigravityCliIdlePollMinutes = valid };
            s.Normalize();
            Assert.Equal(valid, s.AntigravityCliIdlePollMinutes);
        }

        var invalid = new AppSettings { AntigravityCliIdlePollMinutes = 42 };
        invalid.Normalize();
        Assert.Equal(30, invalid.AntigravityCliIdlePollMinutes);

        RunSta(() =>
        {
            using var workspace = new TempWorkspace();
            var (database, repo) = RepositoryFactory.Create(workspace);
            using (database)
            {
                var settingsStore = new AppSettingsStore(workspace.File("settings.json"));
                settingsStore.Save(new AppSettings { EnableAntigravityCliQuota = true, AntigravityCliIdlePollMinutes = 0 });
                var pricing = new PricingService("dummy", PricingService.BuiltInDefaults());
                using var coordinator = new RefreshCoordinator([], settingsStore, repo, pricing, new UsageAggregator(repo, pricing), settingsStore.Load());
                using var form = new SettingsForm(settingsStore, coordinator);
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-32000, -32000);
                form.ShowInTaskbar = false;
                form.Show();
                Application.DoEvents();

                var combos = FindDescendants<ComboBox>(form).ToList();
                var idleCombo = Assert.Single(combos, c => c.Items.Count == 6);
                Assert.True(idleCombo.Enabled);
                Assert.Equal(0, idleCombo.SelectedIndex);

                var cliCheck = Assert.Single(FindDescendants<CheckBox>(form), c => c.Text.Contains("agy", StringComparison.OrdinalIgnoreCase));
                cliCheck.Checked = false;
                Assert.False(idleCombo.Enabled);
                cliCheck.Checked = true;
                Assert.True(idleCombo.Enabled);
                form.Close();
            }
        });
    }

    [Fact]
    public void StatusRecorder_ThrottledQuotaSuppressesHistoryPriorityWarning()
    {
        using var workspace = new TempWorkspace();
        var (database, repo) = RepositoryFactory.Create(workspace);
        using (database)
        {
            repo.SetFlag("antigravity_history_tokens", "1");
            var recorder = new AntigravityStatusRecorder(repo, new AppSettings { StatusLineCacheSemanticsValidated = true });
            var t0 = DateTimeOffset.Parse("2026-12-02T17:20:00Z");

            const string payload = """
            {
              "quota": {
                "gemini-weekly": {
                  "remaining_fraction": 0.95,
                  "reset_time": "2026-12-08T06:59:18Z",
                  "reset_in_seconds": 480000
                }
              }
            }
            """;

            using var doc = JsonDocument.Parse(payload);
            var first = recorder.Record(doc.RootElement, t0);
            Assert.True(first.Recorded);
            Assert.Equal(1, first.QuotasRecorded);
            Assert.Null(first.Warning);

            var throttled = recorder.Record(doc.RootElement, t0.AddSeconds(10));
            Assert.False(throttled.Recorded);
            Assert.Equal(0, throttled.QuotasRecorded);
            Assert.Null(throttled.Warning);
        }
    }

    [Fact]
    public void FormatterAndControl_RenderCliAutoSyncAndIdleFullFiveHourCleanly()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = new DashboardSnapshot
        {
            Quotas =
            [
                new QuotaView(new QuotaSnapshot(ProviderKind.Antigravity, now.AddMinutes(-1), "gemini-weekly", "Gemini (周额度)", 0.98, now.AddDays(5), "weekly", QuotaSources.AntigravityCliUsage), false),
                new QuotaView(new QuotaSnapshot(ProviderKind.Antigravity, now.AddMinutes(-1), "gemini-5h", "Gemini (5小时额度)", 0.94, now.AddHours(4), "5h", QuotaSources.AntigravityCliUsage), false),
                new QuotaView(new QuotaSnapshot(ProviderKind.Antigravity, now.AddMinutes(-1), "3p-weekly", "Claude / GPT (周额度)", 0.99, now.AddDays(5), "weekly", QuotaSources.AntigravityCliUsage), false),
                new QuotaView(new QuotaSnapshot(ProviderKind.Antigravity, now.AddMinutes(-1), "3p-5h", "Claude / GPT (5小时额度)", 1.0, null, "5h", QuotaSources.AntigravityCliUsage), false)
            ],
            RefreshedAt = now
        };

        var compact = QuotaDisplayFormatter.BuildCompactText(snapshot, enableCodex: false, enableAntigravity: true);
        Assert.Contains("AG 5h", compact);
        Assert.Contains("94%", compact);
        Assert.Contains("98%", compact);
        Assert.DoesNotContain("待校准", compact);

        var popup = QuotaDisplayFormatter.BuildPopupText(snapshot, enableCodex: false, enableAntigravity: true);
        Assert.Contains("CLI 自动同步", popup);
        Assert.Contains("未触发（满额）", popup);
        Assert.DoesNotContain("离线", popup);

        RunSta(() =>
        {
            using var control = new QuotaSummaryControl
            {
                Size = new Size(420, 320),
                EnableCodex = false,
                EnableAntigravity = true
            };
            control.SetSnapshot(snapshot);
            using var bmp = new Bitmap(420, 320);
            control.DrawToBitmap(bmp, new Rectangle(0, 0, 420, 320));
            Assert.True(control.MeasureHeight(420) > 100);
        });
    }

    private sealed class FakeCliQuotaClient : IAntigravityCliQuotaClient
    {
        public Func<AntigravityCliQuotaFetchResult> NextResultFactory { get; set; }
        public int CallCount { get; private set; }

        public FakeCliQuotaClient(Func<AntigravityCliQuotaFetchResult> factory)
        {
            NextResultFactory = factory;
        }

        public string? FindExecutablePath() => @"C:\fake\agy.exe";

        public Task<AntigravityCliQuotaFetchResult> TryGetQuotaAsync(CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(NextResultFactory());
        }
    }

    private static IEnumerable<T> FindDescendants<T>(Control root) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T match) yield return match;
            foreach (var nested in FindDescendants<T>(child)) yield return nested;
        }
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}

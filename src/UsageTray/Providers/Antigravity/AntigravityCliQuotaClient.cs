using System.Diagnostics;
using System.Text;
using System.Text.Json;
using UsageTray.Core;

namespace UsageTray.Providers.Antigravity;

public sealed record AntigravityCliQuotaFetchResult(
    bool CliAvailable,
    AntigravityQuotaResult? Quota,
    string? ErrorMessage,
    string? ExecutablePath = null);

public interface IAntigravityCliQuotaClient
{
    string? FindExecutablePath();
    Task<AntigravityCliQuotaFetchResult> TryGetQuotaAsync(CancellationToken cancellationToken);
}

public sealed class AntigravityCliQuotaClient : IAntigravityCliQuotaClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    private readonly AntigravityQuotaParser _parser;
    private readonly string? _executableOverride;
    private readonly TimeSpan _timeout;

    public AntigravityCliQuotaClient(
        AntigravityQuotaParser? parser = null,
        string? executableOverride = null,
        TimeSpan? timeout = null)
    {
        _parser = parser ?? new AntigravityQuotaParser();
        _executableOverride = executableOverride;
        _timeout = timeout ?? DefaultTimeout;
    }

    public string? FindExecutablePath() => ResolveExecutablePath(_executableOverride);

    public static string? ResolveExecutablePath(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            var trimmed = customPath.Trim().Trim('"');
            if (File.Exists(trimmed)) return trimmed;
        }

        // Official Windows installer default location: %LOCALAPPDATA%\agy\bin\agy.exe
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var officialPath = Path.Combine(localAppData, "agy", "bin", "agy.exe");
            if (File.Exists(officialPath)) return officialPath;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            var localBin = Path.Combine(userProfile, ".local", "bin", "agy.exe");
            if (File.Exists(localBin)) return localBin;
        }

        foreach (var pathValue in EnumerateSearchPaths())
        {
            var candidate = FindInDirectory(pathValue);
            if (candidate is not null) return candidate;
        }

        return null;
    }

    private static IEnumerable<string> EnumerateSearchPaths()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new[]
        {
            Environment.GetEnvironmentVariable("PATH"),
            TryGetTargetPath(EnvironmentVariableTarget.User),
            TryGetTargetPath(EnvironmentVariableTarget.Machine)
        };

        foreach (var raw in sources)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            foreach (var entry in raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var expanded = Environment.ExpandEnvironmentVariables(entry.Trim('"'));
                if (!string.IsNullOrWhiteSpace(expanded) && seen.Add(expanded))
                {
                    yield return expanded;
                }
            }
        }
    }

    private static string? TryGetTargetPath(EnvironmentVariableTarget target)
    {
        try { return Environment.GetEnvironmentVariable("Path", target); }
        catch { return null; }
    }

    private static string? FindInDirectory(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return null;
            foreach (var name in new[] { "agy.exe", "agy.cmd", "agy" })
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch
        {
            // Ignore malformed PATH entries.
        }
        return null;
    }

    internal static ProcessStartInfo CreateUsageProcessStartInfo(string executablePath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            Arguments = "usage --json",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        // Prevent agy.exe's 15-minute background self-updater child process from flashing a console window on Windows.
        startInfo.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";
        return startInfo;
    }

    public async Task<AntigravityCliQuotaFetchResult> TryGetQuotaAsync(CancellationToken cancellationToken)
    {
        var exePath = FindExecutablePath();
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return new AntigravityCliQuotaFetchResult(false, null, null, null);
        }

        var startInfo = CreateUsageProcessStartInfo(exePath);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new AntigravityCliQuotaFetchResult(true, null, "无法启动 agy CLI 进程。", exePath);
            }
            try { process.StandardInput.Close(); } catch { }
        }
        catch (Exception ex)
        {
            return new AntigravityCliQuotaFetchResult(true, null, $"启动 agy CLI 失败：{ex.Message}", exePath);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            var jsonSlice = ExtractJsonObject(stdout);
            if (!string.IsNullOrWhiteSpace(jsonSlice))
            {
                try
                {
                    using var document = JsonDocument.Parse(jsonSlice);
                    var parsed = _parser.ParseCliUsageJson(document.RootElement, DateTimeOffset.UtcNow, QuotaSources.AntigravityCliUsage);
                    if (parsed.Snapshots.Count > 0)
                    {
                        return new AntigravityCliQuotaFetchResult(true, parsed, null, exePath);
                    }

                    var warningMsg = parsed.Warnings.FirstOrDefault() ?? BuildCliErrorMessage(process.ExitCode, stderr);
                    return new AntigravityCliQuotaFetchResult(true, parsed, warningMsg, exePath);
                }
                catch (JsonException ex)
                {
                    return new AntigravityCliQuotaFetchResult(true, null, $"解析 agy usage --json 输出失败：{ex.Message}", exePath);
                }
            }

            return new AntigravityCliQuotaFetchResult(true, null, BuildCliErrorMessage(process.ExitCode, stderr), exePath);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKillProcessTree(process);
            return new AntigravityCliQuotaFetchResult(true, null, $"调用 agy usage --json 超时（>{(int)_timeout.TotalSeconds}秒）。", exePath);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            throw;
        }
        catch (Exception ex)
        {
            TryKillProcessTree(process);
            return new AntigravityCliQuotaFetchResult(true, null, $"读取 agy usage --json 输出失败：{ex.Message}", exePath);
        }
    }

    internal static string? ExtractJsonObject(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var start = output.IndexOf('{');
        var end = output.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        return output[start..(end + 1)];
    }

    private static string BuildCliErrorMessage(int exitCode, string? stderr)
    {
        var err = stderr?.Trim();
        if (!string.IsNullOrWhiteSpace(err))
        {
            if (err.Contains("authentication", StringComparison.OrdinalIgnoreCase) ||
                err.Contains("sign in", StringComparison.OrdinalIgnoreCase) ||
                err.Contains("login", StringComparison.OrdinalIgnoreCase))
            {
                return "agy CLI 尚未登录，请先在终端运行一次 agy 完成登录授权。";
            }

            if (err.Contains("unknown", StringComparison.OrdinalIgnoreCase) &&
                err.Contains("usage", StringComparison.OrdinalIgnoreCase))
            {
                return "当前 agy CLI 版本暂不支持 usage 子命令，请运行 agy update 升级至最新版本。";
            }

            var firstLine = err.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? err;
            return $"agy usage --json 执行失败（退出码 {exitCode}）：{firstLine}";
        }

        return exitCode == 0
            ? "agy usage --json 未返回有效额度数据。"
            : $"agy usage --json 执行失败（退出码 {exitCode}）。";
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }
}

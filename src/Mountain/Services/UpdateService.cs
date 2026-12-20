using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mountain.Services;

/// <summary>官网 version.json 的内容（mountain.dxinfeng.top/version.json）。</summary>
public sealed class UpdateInfo
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("downloadUrl")]
    public string DownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;

    [JsonPropertyName("publishedAt")]
    public string? PublishedAt { get; set; }
}

public enum UpdateCheckStatus
{
    UpdateAvailable,
    UpToDate,
    Skipped,
    TooSoon,
    Disabled,
    Failed
}

public sealed record UpdateCheckResult(UpdateCheckStatus Status, UpdateInfo? Info, string Message);

/// <summary>
/// 版本检查与更新包下载。官网版本清单：https://mountain.dxinfeng.top/version.json
/// 自动检查最多每 24 小时一次（时间戳 + 跳过版本放在 update-state.json，不污染 store.json）。
/// “不再接收此版本更新”只忽略该版本；发布更高版本后仍会提示。
/// </summary>
public sealed class UpdateService
{
    public const string WebsiteUrl = "https://mountain.dxinfeng.top";
    public const string DefaultManifestUrl = WebsiteUrl + "/version.json";
    public const long CheckIntervalSeconds = 24 * 60 * 60;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private readonly StoreService _store;
    private readonly string _dataDir;
    private readonly string _statePath;
    private readonly string _updateDir;

    public UpdateService(StoreService store)
    {
        _store = store;
        _dataDir = Path.GetDirectoryName(store.StorePath) ?? AppEnvironment.LocalDataDirectory;
        _statePath = Path.Combine(_dataDir, "update-state.json");
        _updateDir = Path.Combine(_dataDir, "updates");
    }

    public string CurrentVersion =>
        FormatDisplayVersion(typeof(UpdateService).Assembly.GetName().Version);

    /// <summary>向用户显示时省略无意义的末尾 .0；例如 2.1.1.0 显示为 2.1.1。</summary>
    private static string FormatDisplayVersion(Version? version)
    {
        if (version is null)
        {
            return "2.1.1";
        }

        if (version.Revision > 0)
        {
            return version.ToString(4);
        }

        if (version.Build >= 0)
        {
            return version.ToString(3);
        }

        return version.ToString(2);
    }

    /// <summary>可用环境变量覆盖清单地址（仅本地联调用，例如 http://127.0.0.1:8765/version.json）。</summary>
    private static string ManifestUrl
    {
        get
        {
            var overrideUrl = Environment.GetEnvironmentVariable("MOUNTAIN_UPDATE_MANIFEST_URL");
            return string.IsNullOrWhiteSpace(overrideUrl) ? DefaultManifestUrl : overrideUrl.Trim();
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"Mountain/{typeof(UpdateService).Assembly.GetName().Version}");
        client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
        return client;
    }

    private sealed class UpdateState
    {
        [JsonPropertyName("lastCheckUnix")]
        public long LastCheckUnix { get; set; }

        [JsonPropertyName("skippedVersion")]
        public string? SkippedVersion { get; set; }
    }

    private UpdateState LoadState()
    {
        try
        {
            if (!File.Exists(_statePath))
            {
                return new UpdateState();
            }

            return JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(_statePath), JsonOptions)
                   ?? new UpdateState();
        }
        catch
        {
            return new UpdateState();
        }
    }

    private void SaveState(UpdateState state)
    {
        try
        {
            Directory.CreateDirectory(_dataDir);
            var temp = _statePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _statePath, overwrite: true);
        }
        catch
        {
            // 更新状态写入失败不影响主流程
        }
    }

    public long LastCheckUnix => LoadState().LastCheckUnix;

    public string? SkippedVersion => LoadState().SkippedVersion;

    /// <summary>用户在更新弹窗勾选“不再接收此版本更新”时调用。</summary>
    public void SkipVersion(string version)
    {
        var state = LoadState();
        state.SkippedVersion = version.Trim();
        SaveState(state);
    }

    /// <summary>
    /// 检查新版本。manual=true 忽略 24 小时间隔与“已跳过此版本”；自动检查则遵守两者。
    /// 无论成功失败都会写入 lastCheckUnix，网络故障不会导致每次启动都重试。
    /// </summary>
    public async Task<UpdateCheckResult> CheckAsync(bool manual)
    {
        var state = LoadState();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (!manual)
        {
            if (!_store.LoadStore().Ui.UpdateNotifications)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Disabled, null, "已关闭新版本通知。");
            }

            if (state.LastCheckUnix > 0 && now - state.LastCheckUnix < CheckIntervalSeconds)
            {
                return new UpdateCheckResult(UpdateCheckStatus.TooSoon, null, "距离上次检查不足 24 小时。");
            }
        }

        // 自动检查先记时间戳，避免网络慢/失败时重复触发。
        state.LastCheckUnix = now;
        SaveState(state);

        UpdateInfo? info;
        try
        {
            info = await FetchAsync(ManifestUrl).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, $"检查更新失败：{ex.Message}");
        }

        if (info is null || string.IsNullOrWhiteSpace(info.Version))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "检查更新失败：官网版本信息无效。");
        }

        if (!TryParseVersion(info.Version, out var remote) || !TryParseVersion(CurrentVersion, out var current))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, "检查更新失败：版本号格式无效。");
        }

        if (remote <= current)
        {
            return new UpdateCheckResult(UpdateCheckStatus.UpToDate, info, $"当前已是最新版本 v{CurrentVersion}。");
        }

        if (!manual && string.Equals(state.SkippedVersion?.Trim(), info.Version.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Skipped, info,
                $"已忽略 v{info.Version} 的更新提示。");
        }

        return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, info, $"发现新版本 v{info.Version}。");
    }

    private static bool TryParseVersion(string? text, out Version version)
    {
        if (Version.TryParse((text ?? string.Empty).Trim(), out var parsed))
        {
            version = parsed;
            return true;
        }

        version = new Version(0, 0);
        return false;
    }

    private static async Task<UpdateInfo?> FetchAsync(string url)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return JsonSerializer.Deserialize<UpdateInfo>(json, JsonOptions);
    }

    /// <summary>
    /// 下载更新安装器到数据目录的 updates 子目录，并按 version.json 里的 sha256 校验。
    /// 只允许 https（或本机回环 http 用于本地联调）。
    /// </summary>
    public async Task<string> DownloadInstallerAsync(UpdateInfo info, IProgress<double>? progress,
        CancellationToken ct = default)
    {
        if (!Uri.TryCreate(info.DownloadUrl, UriKind.Absolute, out var uri) ||
            !(uri.Scheme == Uri.UriSchemeHttps ||
              (uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp)))
        {
            throw new InvalidOperationException("更新包下载地址不受信任（必须是 https://mountain.dxinfeng.top）。");
        }

        Directory.CreateDirectory(_updateDir);
        var fileName = $"Mountain-Setup-{SanitizeVersion(info.Version)}-x64.exe";
        var path = Path.Combine(_updateDir, fileName);

        using (var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)
                   .ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? -1;
            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
                81920, useAsync: true);

            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                read += n;
                if (total > 0)
                {
                    progress?.Report(Math.Min(1.0, (double)read / total));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(info.Sha256))
        {
            string hash;
            await using (var fs = File.OpenRead(path))
            {
                hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false));
            }

            if (!hash.Equals(info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(path); } catch { /* 忽略 */ }
                throw new InvalidDataException("更新包校验失败（SHA-256 不匹配），已删除下载文件。");
            }
        }

        progress?.Report(1.0);
        return path;
    }

    private static string SanitizeVersion(string version) =>
        new(version.Trim().Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());

    /// <summary>
    /// 启动一个隐藏的 PowerShell 助手：等启动台子进程与常驻 Dock 进程都完全退出后，
    /// 再静默运行 Inno Setup 安装器（/RELAUNCH=1 让安装器装完后重新启动新版本）。
    /// 不直接在进程内启动安装器，避免 Inno 的 Restart Manager 与自身 Exit 同时关闭窗口造成 XAML 竞态崩溃。
    /// </summary>
    public static void LaunchInstallerAfterExit(
        string installerPath, int currentProcessId, int? ownerProcessId = null)
    {
        var escapedPath = installerPath.Replace("'", "''");
        var waitIds = ownerProcessId is > 0 && ownerProcessId.Value != currentProcessId
            ? $"{currentProcessId},{ownerProcessId.Value}"
            : currentProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var script =
            $"Wait-Process -Id {waitIds} -Timeout 90 -ErrorAction SilentlyContinue; " +
            $"Start-Process -FilePath '{escapedPath}' " +
            "-ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /RELAUNCH=1' -Wait";
        var psi = new ProcessStartInfo("powershell.exe")
        {
            Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -Command \"" +
                        script + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        Process.Start(psi);
    }
}

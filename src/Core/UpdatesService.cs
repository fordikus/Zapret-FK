using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZapretFK.Cli.Core;

public readonly record struct UpdateCheckOutcome(
    bool Success,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string StatusText,
    string? ReleaseUrl,
    string? AssetDownloadUrl = null,
    bool AssetIsZip = false);

public readonly record struct WarpUpdateCheckOutcome(
    bool Success,
    bool HasUpdateOrMissing,
    bool UsqueInstalled,
    bool AmneziaInstalled,
    UpdateCheckOutcome Usque,
    UpdateCheckOutcome AmneziaWg,
    string StatusText);

/// <summary>
/// GitHub release checker & auto-updater for Flowseal strategies/lists,
/// winws/WinDivert core (bol-van/zapret), WARP engines (usque / AmneziaWG),
/// and ZapretFK self-updates (fordikus/Zapret-FK).
/// </summary>
public static class UpdatesService
{
    public const string CurrentAppVersion = "v1.5.4";
    public const string DefaultFlowsealVersion = "v2.0.0";
    public const string DefaultCoreVersion = "v72.13";
    public const string DefaultCore2Version = "v1.0.9";
    public const string DefaultTgProxyVersion = "v1.12.0";
    public const string DefaultUsqueVersion = "v5.0.0";
    public const string DefaultAmneziaWgVersion = "v3.1.0";
    public const string AppRepo = "fordikus/Zapret-FK";
    public const string LegacyAppRepo = "fordikus/Zapret-FK-CLI";
    private const string FlowsealRepo = "Flowseal/zapret-discord-youtube";
    private const string CoreRepo = "bol-van/zapret";
    private const string Core2Repo = "bol-van/zapret2";
    private const string TgProxyRepo = "Flowseal/tg-ws-proxy";
    public const string UsqueRepo = "Diniboy1123/usque";
    public const string AmneziaWgRepo = "amnezia-vpn/amneziawg-windows-client";
    private const string WintunZipUrl = "https://www.wintun.net/builds/wintun-0.14.1.zip";

    private static readonly string[] FlowsealBatFiles =
    [
        "general.bat",
        "general (ALT).bat", "general (ALT2).bat", "general (ALT3).bat", "general (ALT4).bat",
        "general (ALT5).bat", "general (ALT6).bat", "general (ALT7).bat", "general (ALT8).bat",
        "general (ALT9).bat", "general (ALT10).bat", "general (ALT11).bat", "general (ALT12).bat",
        "general (ALT13).bat", "general (EXP).bat",
        "general (FAKE TLS AUTO).bat", "general (FAKE TLS AUTO ALT).bat",
        "general (FAKE TLS AUTO ALT2).bat", "general (FAKE TLS AUTO ALT3).bat",
        "general (SIMPLE FAKE).bat", "general (SIMPLE FAKE ALT).bat", "general (SIMPLE FAKE ALT2).bat"
    ];

    private static readonly HttpClient GitHubClient = CreateClient(useProxy: true, TimeSpan.FromSeconds(12));
    private static readonly HttpClient DirectGitHubClient = CreateClient(useProxy: false, TimeSpan.FromSeconds(12));
    private static readonly HttpClient DownloadClient = CreateClient(useProxy: true, TimeSpan.FromMinutes(3));
    private static readonly HttpClient DirectDownloadClient = CreateClient(useProxy: false, TimeSpan.FromMinutes(3));

    private static HttpClient CreateClient(bool useProxy, TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = useProxy,
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(3)
        };
        var client = new HttpClient(handler)
        {
            Timeout = timeout
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"ZapretFK/{CurrentAppVersion.TrimStart('v', 'V')}");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github.v3+json");
        return client;
    }

    public static async Task<UpdateCheckOutcome> CheckFlowsealAsync(string? installedVersion, CancellationToken ct = default, bool en = false)
    {
        string current = NormalizeVersionTag(installedVersion, DefaultFlowsealVersion);
        ReleaseMeta res = await FetchLatestReleaseAsync(FlowsealRepo, preferCliZip: false, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string errMsg = res.HttpStatus > 0
                ? (en ? $"Failed to check {FlowsealRepo} (HTTP {res.HttpStatus})" : $"Не удалось проверить {FlowsealRepo} (HTTP {res.HttpStatus})")
                : (en ? $"Failed to check {FlowsealRepo} (check network)" : $"Не удалось проверить {FlowsealRepo} (проверьте сеть)");
            return new UpdateCheckOutcome(false, false, current, current, errMsg, res.ReleaseUrl);
        }

        bool newer = IsRemoteNewer(res.Tag, current);
        string text = newer
            ? (en ? $"Update available {res.Tag} (current {current})" : $"Доступно обновление {res.Tag} (текущая {current})")
            : (en ? $"Latest version installed ({res.Tag})" : $"Установлена последняя версия ({res.Tag})");
        return new UpdateCheckOutcome(true, newer, current, res.Tag, text, res.ReleaseUrl);
    }

    public static async Task<UpdateCheckOutcome> CheckCoreAsync(
        string? installedCoreVersion,
        bool useV2Engine = false,
        CancellationToken ct = default,
        bool en = false)
    {
        string repo = useV2Engine ? Core2Repo : CoreRepo;
        string defVer = useV2Engine ? DefaultCore2Version : DefaultCoreVersion;
        string current = NormalizeVersionTag(installedCoreVersion, defVer);
        ReleaseMeta res = await FetchLatestReleaseAsync(repo, preferCliZip: false, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string errMsg = res.HttpStatus > 0
                ? (en ? $"Failed to check {repo} (HTTP {res.HttpStatus})" : $"Не удалось проверить {repo} (HTTP {res.HttpStatus})")
                : (en ? $"Failed to check {repo}" : $"Не удалось проверить {repo}");
            return new UpdateCheckOutcome(false, false, current, current, errMsg, res.ReleaseUrl);
        }

        bool newer = IsRemoteNewer(res.Tag, current);
        string text = newer
            ? (en ? $"Core update available {res.Tag} (current {current})" : $"Доступно обновление ядра {res.Tag} (текущая {current})")
            : (en ? $"Latest version installed ({res.Tag})" : $"Установлена последняя версия ({res.Tag})");
        return new UpdateCheckOutcome(true, newer, current, res.Tag, text, res.ReleaseUrl, res.AssetUrl, res.AssetIsZip);
    }

    public static async Task<UpdateCheckOutcome> CheckTgProxyAsync(string? installedVersion, CancellationToken ct = default, bool en = false)
    {
        string current = NormalizeVersionTag(installedVersion, DefaultTgProxyVersion);
        ReleaseMeta res = await FetchLatestReleaseAsync(TgProxyRepo, preferCliZip: false, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string errMsg = res.HttpStatus > 0
                ? (en ? $"Failed to check {TgProxyRepo} (HTTP {res.HttpStatus})" : $"Не удалось проверить {TgProxyRepo} (HTTP {res.HttpStatus})")
                : (en ? $"Failed to check {TgProxyRepo}" : $"Не удалось проверить {TgProxyRepo}");
            return new UpdateCheckOutcome(false, false, current, current, errMsg, res.ReleaseUrl);
        }

        bool newer = IsRemoteNewer(res.Tag, current);
        string text = newer
            ? (en ? $"Protocol update available {res.Tag} (current {current})" : $"Доступно обновление протокола {res.Tag} (текущая {current})")
            : (en ? $"Latest version installed ({res.Tag})" : $"Установлена последняя версия ({res.Tag})");
        return new UpdateCheckOutcome(true, newer, current, res.Tag, text, res.ReleaseUrl);
    }

    public static async Task<UpdateCheckOutcome> CheckAppUpdateAsync(CancellationToken ct = default, bool en = false)
    {
        ReleaseMeta res = await FetchLatestReleaseAsync(AppRepo, preferCliZip: true, ct).ConfigureAwait(false);
        string checkedRepo = AppRepo;

        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            ReleaseMeta fallback = await FetchLatestReleaseAsync(LegacyAppRepo, preferCliZip: true, ct).ConfigureAwait(false);
            if (fallback.Ok && !string.IsNullOrEmpty(fallback.Tag))
            {
                res = fallback;
                checkedRepo = LegacyAppRepo;
            }
        }

        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string msg = res.HttpStatus == 404
                ? (en ? $"No releases published in {AppRepo} (HTTP 404)" : $"Релизы в {AppRepo} не опубликованы (HTTP 404)")
                : (res.HttpStatus > 0
                    ? (en ? $"Update check failed for {AppRepo} (HTTP {res.HttpStatus})" : $"Ошибка проверки {AppRepo} (HTTP {res.HttpStatus})")
                    : (en ? $"Could not reach {AppRepo}" : $"Не удалось связаться с {AppRepo}"));
            return new UpdateCheckOutcome(false, false, CurrentAppVersion, CurrentAppVersion, msg, res.ReleaseUrl);
        }

        bool newer = IsRemoteNewer(res.Tag, CurrentAppVersion);
        string displayVer = IsRemoteNewer(CurrentAppVersion, res.Tag) ? CurrentAppVersion : res.Tag;
        string text = newer
            ? (en ? $"New ZapretFK version available: {res.Tag}" : $"Доступна новая версия ZapretFK {res.Tag}")
            : (en ? $"Latest version installed ({displayVer})" : $"Установлена последняя версия ({displayVer})");
        _ = checkedRepo;
        return new UpdateCheckOutcome(true, newer, CurrentAppVersion, res.Tag, text, res.ReleaseUrl, res.AssetUrl, res.AssetIsZip);
    }

    public static async Task<UpdateCheckOutcome> CheckUsqueAsync(
        string? installedVersion,
        CancellationToken ct = default,
        bool en = false)
    {
        bool installed = File.Exists(CliPaths.UsqueExePath);
        string current = NormalizeVersionTag(installedVersion, DefaultUsqueVersion);
        ReleaseMeta res = await FetchLatestReleaseAsync(UsqueRepo, preferCliZip: false, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string errMsg = res.HttpStatus > 0
                ? (en ? $"Failed to check {UsqueRepo} (HTTP {res.HttpStatus})" : $"Ошибка проверки {UsqueRepo} (HTTP {res.HttpStatus})")
                : (en ? $"Failed to check {UsqueRepo}" : $"Не удалось проверить {UsqueRepo}");
            return new UpdateCheckOutcome(false, false, current, current, errMsg, res.ReleaseUrl);
        }

        bool newer = !installed || IsRemoteNewer(res.Tag, current);
        string text = !installed
            ? (en ? $"usque not installed (latest {res.Tag})" : $"usque не установлен (последняя {res.Tag})")
            : (newer
                ? (en ? $"usque update available {res.Tag} (current {current})" : $"Доступно обновление usque {res.Tag} (текущая {current})")
                : (en ? $"usque up to date ({res.Tag})" : $"usque актуален ({res.Tag})"));
        return new UpdateCheckOutcome(true, newer, current, res.Tag, text, res.ReleaseUrl, res.AssetUrl, res.AssetIsZip);
    }

    public static async Task<UpdateCheckOutcome> CheckAmneziaWgAsync(
        string? installedVersion,
        CancellationToken ct = default,
        bool en = false)
    {
        bool installed = File.Exists(CliPaths.AmneziaWgExePath);
        string current = NormalizeVersionTag(installedVersion, DefaultAmneziaWgVersion);
        ReleaseMeta res = await FetchLatestReleaseAsync(AmneziaWgRepo, preferCliZip: false, ct).ConfigureAwait(false);
        if (!res.Ok || string.IsNullOrEmpty(res.Tag))
        {
            string errMsg = res.HttpStatus > 0
                ? (en ? $"Failed to check {AmneziaWgRepo} (HTTP {res.HttpStatus})" : $"Ошибка проверки {AmneziaWgRepo} (HTTP {res.HttpStatus})")
                : (en ? $"Failed to check {AmneziaWgRepo}" : $"Не удалось проверить {AmneziaWgRepo}");
            return new UpdateCheckOutcome(false, false, current, current, errMsg, res.ReleaseUrl);
        }

        bool newer = !installed || IsRemoteNewer(res.Tag, current);
        string text = !installed
            ? (en ? $"AmneziaWG not installed (latest {res.Tag})" : $"AmneziaWG не установлен (последняя {res.Tag})")
            : (newer
                ? (en ? $"AmneziaWG update available {res.Tag} (current {current})" : $"Доступно обновление AmneziaWG {res.Tag} (текущая {current})")
                : (en ? $"AmneziaWG up to date ({res.Tag})" : $"AmneziaWG актуален ({res.Tag})"));
        return new UpdateCheckOutcome(true, newer, current, res.Tag, text, res.ReleaseUrl, res.AssetUrl, res.AssetIsZip);
    }

    public static async Task<WarpUpdateCheckOutcome> CheckWarpCombinedAsync(
        CliConfig cfg,
        CancellationToken ct = default,
        bool en = false)
    {
        Task<UpdateCheckOutcome> usqueTask = CheckUsqueAsync(cfg.InstalledUsqueVersion, ct, en);
        Task<UpdateCheckOutcome> awgTask = CheckAmneziaWgAsync(cfg.InstalledAmneziaWgVersion, ct, en);
        await Task.WhenAll(usqueTask, awgTask).ConfigureAwait(false);

        UpdateCheckOutcome u = usqueTask.Result;
        UpdateCheckOutcome a = awgTask.Result;
        bool uInstalled = File.Exists(CliPaths.UsqueExePath);
        bool aInstalled = File.Exists(CliPaths.AmneziaWgExePath);
        bool ok = u.Success || a.Success;
        bool hasAction = (u.Success && (!uInstalled || u.HasUpdate)) ||
                         (a.Success && (!aInstalled || a.HasUpdate));

        string uPart = !u.Success
            ? (en ? "CF usque: err" : "CF usque: ошибка")
            : (!uInstalled
                ? (en ? $"CF usque: not installed ({u.LatestVersion})" : $"CF usque: не уст. ({u.LatestVersion})")
                : (u.HasUpdate ? $"CF usque: {u.CurrentVersion} -> {u.LatestVersion}" : $"CF usque {u.LatestVersion}"));

        string aPart = !a.Success
            ? (en ? "AmneziaWG: err" : "AmneziaWG: ошибка")
            : (!aInstalled
                ? (en ? $"AmneziaWG: not installed ({a.LatestVersion})" : $"AmneziaWG: не уст. ({a.LatestVersion})")
                : (a.HasUpdate ? $"AmneziaWG: {a.CurrentVersion} -> {a.LatestVersion}" : $"AmneziaWG {a.LatestVersion}"));

        string summary = hasAction
            ? $"{uPart}  ·  {aPart}"
            : (!ok
                ? (en ? $"WARP check failed ({uPart}; {aPart})" : $"Ошибка проверки WARP ({uPart}; {aPart})")
                : (en ? $"Latest installed ({uPart} · {aPart})" : $"Актуальны ({uPart} · {aPart})"));

        return new WarpUpdateCheckOutcome(ok, hasAction, uInstalled, aInstalled, u, a, summary);
    }

    public static async Task<(bool Success, string? NewVersion, string Message)> InstallOrUpdateUsqueAsync(
        CliConfig cfg,
        Action<string, LogLevel>? log = null,
        CancellationToken ct = default)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"zfk_usque_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
        try
        {
            CliPaths.EnsureWarpDirectories();
            ReleaseMeta rel = await FetchLatestReleaseAsync(UsqueRepo, preferCliZip: false, ct).ConfigureAwait(false);
            if (!rel.Ok || string.IsNullOrWhiteSpace(rel.AssetUrl))
            {
                return (false, null, $"Не удалось получить релиз {UsqueRepo} с GitHub.");
            }

            string targetVer = NormalizeVersionTag(rel.Tag, DefaultUsqueVersion);
            byte[] zipBytes = await DownloadBytesFollowingRedirectsAsync(rel.AssetUrl, ct).ConfigureAwait(false);
            if (zipBytes.Length < 10_000)
            {
                return (false, null, $"Не удалось скачать архив {UsqueRepo}.");
            }

            Directory.CreateDirectory(tempDir);
            string zipPath = Path.Combine(tempDir, "usque.zip");
            await File.WriteAllBytesAsync(zipPath, zipBytes, ct).ConfigureAwait(false);
            string extractDir = Path.Combine(tempDir, "ext");
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

            string? srcExe = Directory.GetFiles(extractDir, "usque.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (string.IsNullOrEmpty(srcExe))
            {
                return (false, null, "В архиве usque не найден usque.exe.");
            }

            await WarpManager.StopCloudflareWarpInternalAsync().ConfigureAwait(false);
            File.Copy(srcExe, CliPaths.UsqueExePath, overwrite: true);

            bool hasWintun = await EnsureWintunDllForUsqueAsync(tempDir, ct).ConfigureAwait(false);
            cfg.InstalledUsqueVersion = targetVer;
            cfg.Save();

            string msg = hasWintun
                ? $"Cloudflare WARP (usque {targetVer}) установлен."
                : $"usque {targetVer} установлен (wintun.dll не загружен — проверьте сеть).";
            log?.Invoke(msg, hasWintun ? LogLevel.Success : LogLevel.Warning);
            return (true, targetVer, msg);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка установки usque: {ex.Message}", LogLevel.Error);
            return (false, null, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public static async Task<(bool Success, string? NewVersion, string Message)> InstallOrUpdateAmneziaWgAsync(
        CliConfig cfg,
        Action<string, LogLevel>? log = null,
        CancellationToken ct = default)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"zfk_awg_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
        try
        {
            CliPaths.EnsureWarpDirectories();
            ReleaseMeta rel = await FetchLatestReleaseAsync(AmneziaWgRepo, preferCliZip: false, ct).ConfigureAwait(false);
            if (!rel.Ok || string.IsNullOrWhiteSpace(rel.AssetUrl))
            {
                return (false, null, $"Не удалось получить релиз {AmneziaWgRepo} с GitHub.");
            }

            string targetVer = NormalizeVersionTag(rel.Tag, DefaultAmneziaWgVersion);
            byte[] assetBytes = await DownloadBytesFollowingRedirectsAsync(rel.AssetUrl, ct).ConfigureAwait(false);
            if (assetBytes.Length < 10_000)
            {
                return (false, null, $"Не удалось скачать пакет {AmneziaWgRepo}.");
            }

            Directory.CreateDirectory(tempDir);
            string extractDir = Path.Combine(tempDir, "ext");
            Directory.CreateDirectory(extractDir);

            if (rel.AssetIsZip)
            {
                string zipPath = Path.Combine(tempDir, "amneziawg.zip");
                await File.WriteAllBytesAsync(zipPath, assetBytes, ct).ConfigureAwait(false);
                ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
            }
            else
            {
                string msiPath = Path.Combine(tempDir, "amneziawg.msi");
                await File.WriteAllBytesAsync(msiPath, assetBytes, ct).ConfigureAwait(false);
                CmdResult msiRes = await ProcessHelper.RunHiddenAsync(
                    "msiexec.exe",
                    $"/a \"{msiPath}\" /qn TARGETDIR=\"{extractDir}\"",
                    60_000,
                    ct: ct).ConfigureAwait(false);
                if (!msiRes.Ok && Directory.GetFiles(extractDir, "amneziawg.exe", SearchOption.AllDirectories).Length == 0)
                {
                    return (false, null, $"Не удалось распаковать MSI AmneziaWG (код {msiRes.ExitCode}).");
                }
            }

            string? srcExe = Directory.GetFiles(extractDir, "amneziawg.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (string.IsNullOrEmpty(srcExe))
            {
                return (false, null, "В пакете AmneziaWG не найден amneziawg.exe.");
            }

            string srcFolder = Path.GetDirectoryName(srcExe)!;
            await WarpManager.StopAmneziaWgInternalAsync().ConfigureAwait(false);

            foreach (string file in Directory.GetFiles(srcFolder, "*", SearchOption.TopDirectoryOnly))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(file, Path.Combine(CliPaths.AmneziaWgDir, fileName), overwrite: true);
                }
            }

            string awgWintun = Path.Combine(CliPaths.AmneziaWgDir, "wintun.dll");
            string usqueWintun = Path.Combine(CliPaths.UsqueDir, "wintun.dll");
            if (File.Exists(awgWintun) && !File.Exists(usqueWintun))
            {
                try { File.Copy(awgWintun, usqueWintun, overwrite: true); } catch { }
            }

            cfg.InstalledAmneziaWgVersion = targetVer;
            cfg.Save();

            string msg = $"AmneziaWG ({targetVer}) установлен.";
            log?.Invoke(msg, LogLevel.Success);
            return (true, targetVer, msg);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка установки AmneziaWG: {ex.Message}", LogLevel.Error);
            return (false, null, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public static async Task<(bool Success, string Message)> UpdateWarpComponentsAsync(
        CliConfig cfg,
        WarpUpdateCheckOutcome? currentCheck,
        Action<string, LogLevel>? log = null,
        CancellationToken ct = default)
    {
        bool needUsque = !File.Exists(CliPaths.UsqueExePath) || currentCheck?.Usque.HasUpdate == true;
        bool needAwg = !File.Exists(CliPaths.AmneziaWgExePath) || currentCheck?.AmneziaWg.HasUpdate == true;
        if (!needUsque && !needAwg)
        {
            needUsque = true;
            needAwg = true;
        }

        var notes = new List<string>();
        bool anyOk = false;

        if (needUsque)
        {
            (bool okU, string? _, string msgU) = await InstallOrUpdateUsqueAsync(cfg, log, ct).ConfigureAwait(false);
            anyOk |= okU;
            notes.Add(msgU);
        }

        if (needAwg)
        {
            (bool okA, string? _, string msgA) = await InstallOrUpdateAmneziaWgAsync(cfg, log, ct).ConfigureAwait(false);
            anyOk |= okA;
            notes.Add(msgA);
        }

        return (anyOk, string.Join(" | ", notes));
    }

    private static async Task<bool> EnsureWintunDllForUsqueAsync(string tempDir, CancellationToken ct)
    {
        string dst = Path.Combine(CliPaths.UsqueDir, "wintun.dll");
        if (File.Exists(dst)) return true;

        string awgCopy = Path.Combine(CliPaths.AmneziaWgDir, "wintun.dll");
        if (File.Exists(awgCopy))
        {
            File.Copy(awgCopy, dst, overwrite: true);
            return true;
        }

        byte[] wintunZip = await DownloadBytesFollowingRedirectsAsync(WintunZipUrl, ct).ConfigureAwait(false);
        if (wintunZip.Length < 10_000) return false;

        string wz = Path.Combine(tempDir, "wintun.zip");
        await File.WriteAllBytesAsync(wz, wintunZip, ct).ConfigureAwait(false);
        string wExt = Path.Combine(tempDir, "wintun_ext");
        ZipFile.ExtractToDirectory(wz, wExt, overwriteFiles: true);

        string? amd64Dll = Directory.GetFiles(wExt, "wintun.dll", SearchOption.AllDirectories)
            .FirstOrDefault(p => p.Contains("amd64", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(amd64Dll)) return false;

        File.Copy(amd64Dll, dst, overwrite: true);
        return true;
    }

    public static async Task<(bool Success, string? NewVersion, string Message)> UpdateFlowsealAsync(
        ZapretEngine engine,
        Action<string, LogLevel>? log = null,
        CancellationToken ct = default)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"zfk_flowseal_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
        try
        {
            CliPaths.EnsureRuntimeEnvironment(log);

            ReleaseMeta latest = await FetchLatestReleaseAsync(FlowsealRepo, preferCliZip: false, ct).ConfigureAwait(false);
            string latestTag = NormalizeVersionTag(latest.Tag, DefaultFlowsealVersion);

            string? zipUrl = !string.IsNullOrWhiteSpace(latest.AssetUrl) && latest.AssetIsZip
                ? latest.AssetUrl
                : $"https://github.com/{FlowsealRepo}/archive/refs/heads/main.zip";

            byte[] zipBytes = await DownloadBytesFollowingRedirectsAsync(zipUrl, ct).ConfigureAwait(false);
            if (zipBytes.Length < 4096 && !zipUrl.Contains("/archive/", StringComparison.OrdinalIgnoreCase))
            {
                zipBytes = await DownloadBytesFollowingRedirectsAsync(
                    $"https://github.com/{FlowsealRepo}/archive/refs/heads/main.zip", ct).ConfigureAwait(false);
            }

            var strategies = new Dictionary<string, string>(StringComparer.Ordinal);
            string? sourceRoot = null;

            if (zipBytes.Length >= 4096)
            {
                Directory.CreateDirectory(tempDir);
                string zipPath = Path.Combine(tempDir, "flowseal.zip");
                await File.WriteAllBytesAsync(zipPath, zipBytes, ct).ConfigureAwait(false);

                string extractDir = Path.Combine(tempDir, "ext");
                ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
                sourceRoot = UnwrapSingleRootDir(extractDir);

                foreach (string batPath in Directory.GetFiles(sourceRoot, "general*.bat", SearchOption.TopDirectoryOnly))
                {
                    string body = await File.ReadAllTextAsync(batPath, ct).ConfigureAwait(false);
                    string? parsedArgs = ExtractWinwsArgsFromBat(body);
                    if (!string.IsNullOrWhiteSpace(parsedArgs))
                    {
                        string presetName = CliConfig.NormalizeStrategyName(Path.GetFileNameWithoutExtension(batPath));
                        strategies[presetName] = parsedArgs;
                    }
                }
            }

            if (strategies.Count == 0)
            {
                // Fallback to direct raw downloads if archive failed
                List<string> batList = await DiscoverFlowsealBatFilesAsync(ct).ConfigureAwait(false);
                foreach (string batName in batList)
                {
                    string url = $"https://raw.githubusercontent.com/{FlowsealRepo}/main/{Uri.EscapeDataString(batName)}";
                    try
                    {
                        using HttpResponseMessage res = await GitHubClient.GetAsync(url, ct).ConfigureAwait(false);
                        if (!res.IsSuccessStatusCode) continue;

                        string body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        string? parsedArgs = ExtractWinwsArgsFromBat(body);
                        if (!string.IsNullOrWhiteSpace(parsedArgs))
                        {
                            strategies[CliConfig.NormalizeStrategyName(Path.GetFileNameWithoutExtension(batName))] = parsedArgs;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            if (strategies.Count == 0)
            {
                const string errMsg = "Не удалось загрузить пакет стратегий Flowseal с GitHub.";
                log?.Invoke(errMsg, LogLevel.Warning);
                return (false, null, errMsg);
            }

            using (var ms = new MemoryStream())
            {
                using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
                {
                    writer.WriteStartObject();
                    foreach ((string key, string val) in strategies)
                    {
                        writer.WriteString(key, val);
                    }
                    writer.WriteEndObject();
                }

                Directory.CreateDirectory(CliPaths.DataDir);
                File.WriteAllBytes(CliPaths.StrategiesJsonPath, ms.ToArray());
                engine.InvalidateStrategiesCache();
            }

            int listsAdded = 0;

            if (!string.IsNullOrEmpty(sourceRoot))
            {
                // 1. Sync lua/ scripts (for Flowseal 2.x / winws2.exe)
                string srcLua = Path.Combine(sourceRoot, "lua");
                if (Directory.Exists(srcLua))
                {
                    Directory.CreateDirectory(CliPaths.LuaDir);
                    foreach (string luaFile in Directory.GetFiles(srcLua, "*.lua", SearchOption.TopDirectoryOnly))
                    {
                        string dstLua = Path.Combine(CliPaths.LuaDir, Path.GetFileName(luaFile));
                        File.Copy(luaFile, dstLua, overwrite: true);
                    }
                }

                // 2. Sync bin/ assets (winws2.exe, winws.exe, WinDivert, fake .bin blobs)
                string srcBin = Path.Combine(sourceRoot, "bin");
                if (Directory.Exists(srcBin))
                {
                    Directory.CreateDirectory(CliPaths.BinDir);
                    var pending = new List<(string Src, string Dst, bool LocksDriver)>();
                    foreach (string f in Directory.GetFiles(srcBin, "*", SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileName(f);
                        string dst = Path.Combine(CliPaths.BinDir, name);
                        byte[] srcBytes = await File.ReadAllBytesAsync(f, ct).ConfigureAwait(false);
                        if (File.Exists(dst))
                        {
                            try
                            {
                                byte[] dstBytes = await File.ReadAllBytesAsync(dst, ct).ConfigureAwait(false);
                                if (dstBytes.AsSpan().SequenceEqual(srcBytes)) continue;
                            }
                            catch { }
                        }
                        bool locks = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                                     name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                                     name.EndsWith(".sys", StringComparison.OrdinalIgnoreCase);
                        pending.Add((f, dst, locks));
                    }

                    if (pending.Count > 0)
                    {
                        bool needsStop = pending.Any(p => p.LocksDriver);
                        ZapretStatus before = await engine.GetStatusAsync().ConfigureAwait(false);
                        if (needsStop && (before.ServiceRunning || before.WinwsRunning || before.WinDivertLoaded))
                        {
                            await engine.StopAsync(removeService: false).ConfigureAwait(false);
                            await WaitForWinDivertStoppedAsync(ct).ConfigureAwait(false);
                        }

                        foreach ((string srcF, string dstF, _) in pending)
                        {
                            try
                            {
                                File.Copy(srcF, dstF, overwrite: true);
                            }
                            catch
                            {
                            }
                        }
                    }
                }

                // 3. Sync domain/exclude lists additively without overwriting user edits
                string srcLists = Path.Combine(sourceRoot, "lists");
                if (Directory.Exists(srcLists))
                {
                    foreach (string listName in new[] { "list-general.txt", "list-google.txt", "list-exclude.txt", "ipset-exclude.txt" })
                    {
                        string srcListFile = Path.Combine(srcLists, listName);
                        if (File.Exists(srcListFile))
                        {
                            string content = await File.ReadAllTextAsync(srcListFile, ct).ConfigureAwait(false);
                            listsAdded += CliPaths.MergeMissingLinesIntoFile(Path.Combine(CliPaths.ListsDir, listName), content);
                        }
                    }

                    string? srcIpsetBackup = File.Exists(Path.Combine(srcLists, "ipset-all.txt.backup"))
                        ? Path.Combine(srcLists, "ipset-all.txt.backup")
                        : (File.Exists(Path.Combine(sourceRoot, ".service", "ipset-service.txt"))
                            ? Path.Combine(sourceRoot, ".service", "ipset-service.txt")
                            : null);
                    if (srcIpsetBackup != null)
                    {
                        byte[] ipsetBytes = await File.ReadAllBytesAsync(srcIpsetBackup, ct).ConfigureAwait(false);
                        if (ipsetBytes.Length > 1024)
                        {
                            string backupPath = Path.Combine(CliPaths.ListsDir, "ipset-all.txt.backup");
                            string activeIpset = Path.Combine(CliPaths.ListsDir, "ipset-all.txt");
                            File.WriteAllBytes(backupPath, ipsetBytes);
                            if (File.Exists(activeIpset))
                            {
                                string cur = File.ReadAllText(activeIpset, Encoding.UTF8).Trim();
                                if (!string.IsNullOrEmpty(cur) && !string.Equals(cur, "203.0.113.113/32", StringComparison.Ordinal))
                                {
                                    File.WriteAllBytes(activeIpset, ipsetBytes);
                                }
                            }
                        }
                    }
                }
            }

            string msg = $"Стратегии и списки обновлены до {latestTag}" + (listsAdded > 0 ? $" (+{listsAdded})" : string.Empty);
            log?.Invoke(msg, LogLevel.Success);
            return (true, latestTag, msg);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка обновления Flowseal: {ex.Message}", LogLevel.Error);
            return (false, null, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public static async Task<(bool Success, string? NewVersion, string Message)> UpdateCoreAsync(
        ZapretEngine engine,
        CliConfig cfg,
        Action<string, LogLevel>? log = null,
        CancellationToken ct = default)
    {
        if (!ProcessHelper.IsAdministrator())
        {
            return (false, null, "Для обновления ядра WinDivert/winws нужны права Администратора.");
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"zfk_core_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
        try
        {
            bool useV2 = engine.IsCurrentEngineV2();
            string repo = useV2 ? Core2Repo : CoreRepo;
            string exeName = useV2 ? "winws2.exe" : "winws.exe";
            string fallbackVer = useV2 ? cfg.InstalledCore2Version : cfg.InstalledCoreVersion;

            ReleaseMeta rel = await FetchLatestReleaseAsync(repo, preferCliZip: false, ct).ConfigureAwait(false);
            string targetVersion = NormalizeVersionTag(rel.Tag, fallbackVer);

            string[] coreFiles = [exeName, "WinDivert.dll", "WinDivert64.sys", "cygwin1.dll"];
            var downloaded = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

            // 1. Prefer official release .zip archive (extract windows-x86_64 binaries)
            if (!string.IsNullOrWhiteSpace(rel.AssetUrl) && rel.AssetIsZip)
            {
                byte[] zipBytes = await DownloadBytesFollowingRedirectsAsync(rel.AssetUrl, ct).ConfigureAwait(false);
                if (zipBytes.Length > 1024)
                {
                    Directory.CreateDirectory(tempDir);
                    string zipPath = Path.Combine(tempDir, "core.zip");
                    await File.WriteAllBytesAsync(zipPath, zipBytes, ct).ConfigureAwait(false);

                    string extractDir = Path.Combine(tempDir, "ext");
                    ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

                    string[] foundWinws = Directory.GetFiles(extractDir, exeName, SearchOption.AllDirectories)
                        .Where(p => p.Contains("x86_64", StringComparison.OrdinalIgnoreCase) ||
                                    p.Contains("win64", StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    if (foundWinws.Length == 0)
                    {
                        foundWinws = Directory.GetFiles(extractDir, exeName, SearchOption.AllDirectories)
                            .Where(p => !p.Contains("x86" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                                        !p.Contains("win32", StringComparison.OrdinalIgnoreCase))
                            .ToArray();
                    }

                    if (foundWinws.Length > 0)
                    {
                        string binSourceDir = Path.GetDirectoryName(foundWinws[0])!;
                        foreach (string fname in coreFiles)
                        {
                            string candidate = Path.Combine(binSourceDir, fname);
                            if (File.Exists(candidate))
                            {
                                downloaded[fname] = await File.ReadAllBytesAsync(candidate, ct).ConfigureAwait(false);
                            }
                        }

                        if (useV2)
                        {
                            string? luaSrcDir = Directory.GetDirectories(extractDir, "lua", SearchOption.AllDirectories).FirstOrDefault();
                            if (!string.IsNullOrEmpty(luaSrcDir))
                            {
                                Directory.CreateDirectory(CliPaths.LuaDir);
                                foreach (string luaName in new[] { "zapret-antidpi.lua", "zapret-lib.lua" })
                                {
                                    string luaSrc = Path.Combine(luaSrcDir, luaName);
                                    if (File.Exists(luaSrc))
                                    {
                                        byte[] luaBytes = await File.ReadAllBytesAsync(luaSrc, ct).ConfigureAwait(false);
                                        await File.WriteAllBytesAsync(Path.Combine(CliPaths.LuaDir, luaName), luaBytes, ct).ConfigureAwait(false);
                                    }
                                }
                            }
                        }
                    }
                }
            }

            // 2. Fallback to bol-van/zapret-win-bundle zapret-winws raw binaries (v1)
            if (!useV2 && !downloaded.ContainsKey(exeName))
            {
                foreach (string fname in coreFiles)
                {
                    string rawUrl = $"https://raw.githubusercontent.com/bol-van/zapret-win-bundle/master/zapret-winws/{fname}";
                    byte[] bytes = await DownloadBytesFollowingRedirectsAsync(rawUrl, ct).ConfigureAwait(false);
                    if (bytes.Length > 0)
                    {
                        downloaded[fname] = bytes;
                    }
                }
            }

            if (!downloaded.ContainsKey(exeName) || downloaded[exeName].Length < 10_000)
            {
                return (false, null, $"Не удалось скачать файлы ядра {exeName} с GitHub.");
            }

            ZapretStatus before = await engine.GetStatusAsync().ConfigureAwait(false);
            bool wasRunning = before.ServiceRunning || before.WinwsRunning;
            if (wasRunning || before.WinDivertLoaded)
            {
                await engine.StopAsync(removeService: false).ConfigureAwait(false);
                await WaitForWinDivertStoppedAsync(ct).ConfigureAwait(false);
            }

            Directory.CreateDirectory(CliPaths.BinDir);
            foreach ((string fname, byte[] data) in downloaded)
            {
                string dst = Path.Combine(CliPaths.BinDir, fname);
                if (File.Exists(dst))
                {
                    try
                    {
                        byte[] existing = await File.ReadAllBytesAsync(dst, ct).ConfigureAwait(false);
                        if (existing.AsSpan().SequenceEqual(data))
                        {
                            continue;
                        }
                    }
                    catch
                    {
                    }
                }
                await File.WriteAllBytesAsync(dst, data, ct).ConfigureAwait(false);
            }

            if (useV2)
            {
                cfg.InstalledCore2Version = targetVersion;
            }
            else
            {
                cfg.InstalledCoreVersion = targetVersion;
            }
            cfg.Save();

            if (wasRunning)
            {
                await engine.StartAsync(cfg, asService: true).ConfigureAwait(false);
            }

            string msg = useV2
                ? $"Ядро Zapret 2 обновлено до {targetVersion}"
                : $"Ядро Zapret обновлено до {targetVersion}";
            log?.Invoke(msg, LogLevel.Success);
            return (true, targetVersion, msg);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка обновления ядра: {ex.Message}", LogLevel.Error);
            return (false, null, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public static async Task<(bool Success, string Message)> DownloadAndScheduleAppUpdateAsync(
        UpdateCheckOutcome outcome,
        ZapretEngine engine,
        Action<string, LogLevel>? log = null,
        CancellationToken ct = default,
        Action<string>? onStage = null)
    {
        if (string.IsNullOrWhiteSpace(outcome.AssetDownloadUrl))
        {
            return (false, "В релизе GitHub не найден файл обновления (.zip / .exe).");
        }

        string workDir = Path.Combine(Path.GetTempPath(), $"zfk_app_update_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
        try
        {
            onStage?.Invoke("Скачивание архива обновления...");
            byte[] payload = await DownloadBytesFollowingRedirectsAsync(outcome.AssetDownloadUrl, ct).ConfigureAwait(false);
            if (payload.Length < 4096)
            {
                return (false, "Скачанный файл обновления повреждён или пуст.");
            }

            onStage?.Invoke("Распаковка файлов обновления...");
            Directory.CreateDirectory(workDir);
            string stageDir = Path.Combine(workDir, "stage");
            Directory.CreateDirectory(stageDir);

            if (outcome.AssetIsZip)
            {
                string zipPath = Path.Combine(workDir, "release.zip");
                await File.WriteAllBytesAsync(zipPath, payload, ct).ConfigureAwait(false);
                ZipFile.ExtractToDirectory(zipPath, stageDir, overwriteFiles: true);

                // If archive contains a single wrapper directory (e.g. ZapretFK/ or Zapret-FK/), descend into it
                string[] topDirs = Directory.GetDirectories(stageDir);
                string[] topFiles = Directory.GetFiles(stageDir);
                if (topFiles.Length == 0 && topDirs.Length == 1)
                {
                    stageDir = topDirs[0];
                }
            }
            else
            {
                // Direct standalone .exe release asset
                string exeTarget = Path.Combine(stageDir, "app", "ZapretFK.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(exeTarget)!);
                await File.WriteAllBytesAsync(exeTarget, payload, ct).ConfigureAwait(false);
            }

            onStage?.Invoke("Остановка служб перед заменой файлов...");
            ZapretStatus before = await engine.GetStatusAsync().ConfigureAwait(false);
            bool wasRunning = before.ServiceRunning || before.WinwsRunning;
            bool stopsDriver = Directory.Exists(Path.Combine(stageDir, "bin")) || before.WinwsRunning || before.ServiceRunning;
            if (stopsDriver)
            {
                await engine.StopAsync(removeService: false).ConfigureAwait(false);
            }

            var tgMgr = new TgProxyManager();
            TgProxyServiceStatus tgBefore = await tgMgr.GetStatusAsync(CliConfig.Load(), ct).ConfigureAwait(false);
            if (tgBefore.ServiceRunning)
            {
                await tgMgr.StopAsync(disableAutostart: false, ct).ConfigureAwait(false);
            }

            onStage?.Invoke("Запуск установщика обновления...");
            string targetRoot = CliPaths.RootDir.TrimEnd('\\');
            int currentPid = Process.GetCurrentProcess().Id;
            string scriptPath = Path.Combine(Path.GetTempPath(), $"zfk_selfupdate_{currentPid}.cmd");
            string launcherPath = File.Exists(Path.Combine(targetRoot, "ZapretFK.bat"))
                ? Path.Combine(targetRoot, "ZapretFK.bat")
                : Path.Combine(targetRoot, "app", "ZapretFK.exe");
            string appExePath = Path.Combine(targetRoot, "app", "ZapretFK.exe");

            var cmdSb = new StringBuilder();
            cmdSb.AppendLine("@echo off");
            cmdSb.AppendLine("chcp 65001 >nul");
            cmdSb.AppendLine("set /a tries=0");
            cmdSb.AppendLine(":wait_exit");
            cmdSb.AppendLine($"tasklist /NH /FI \"PID eq {currentPid}\" 2>nul | find \"{currentPid}\" >nul");
            cmdSb.AppendLine("if %errorlevel%==0 (");
            cmdSb.AppendLine("  set /a tries+=1");
            cmdSb.AppendLine("  if %tries% LSS 15 (timeout /t 1 /nobreak >nul & goto wait_exit)");
            cmdSb.AppendLine(")");
            cmdSb.AppendLine($"sc stop {TgProxyManager.ServiceName} >nul 2>&1");
            cmdSb.AppendLine($"sc stop {WarpManager.UsqueServiceName} >nul 2>&1");
            cmdSb.AppendLine($"sc stop {WarpManager.AmneziaServiceName} >nul 2>&1");
            cmdSb.AppendLine("sc stop zapret >nul 2>&1");
            cmdSb.AppendLine("sc stop winws2 >nul 2>&1");
            cmdSb.AppendLine("sc stop WinDivert >nul 2>&1");
            cmdSb.AppendLine("taskkill /F /IM winws2.exe /T >nul 2>&1");
            cmdSb.AppendLine("taskkill /F /IM winws.exe /T >nul 2>&1");
            cmdSb.AppendLine("taskkill /F /IM usque.exe /T >nul 2>&1");
            cmdSb.AppendLine("taskkill /F /IM amneziawg.exe /T >nul 2>&1");
            cmdSb.AppendLine("taskkill /F /IM ZapretFK.exe /T >nul 2>&1");
            cmdSb.AppendLine("taskkill /F /IM ZapretFK.Cli.exe /T >nul 2>&1");
            cmdSb.AppendLine("timeout /t 1 /nobreak >nul");
            cmdSb.AppendLine($"robocopy \"{stageDir}\" \"{targetRoot}\" /E /R:3 /W:1 /NJH /NJS /NP /XF zfk-cli-config.json usque-config.json ZapretFK_AWG.conf vpn-exclude.txt list-general-user.txt list-exclude-user.txt ipset-exclude-user.txt >nul");
            cmdSb.AppendLine($"if exist \"{appExePath}\" if exist \"{targetRoot}\\app\\ZapretFK.Cli.exe\" del /f /q \"{targetRoot}\\app\\ZapretFK.Cli.exe\" >nul 2>&1");
            if (wasRunning)
            {
                cmdSb.AppendLine($"if exist \"{appExePath}\" \"{appExePath}\" --start >nul 2>&1");
            }
            if (tgBefore.ServiceRunning)
            {
                cmdSb.AppendLine($"if exist \"{appExePath}\" \"{appExePath}\" --tg-start >nul 2>&1");
            }
            cmdSb.AppendLine($"powershell -NoProfile -WindowStyle Hidden -Command \"Start-Process -FilePath '{launcherPath.Replace("'", "''")}' -WorkingDirectory '{targetRoot.Replace("'", "''")}'\" >nul 2>&1");
            cmdSb.AppendLine($"rmdir /s /q \"{workDir}\" >nul 2>&1");
            cmdSb.AppendLine("del \"%~f0\" >nul 2>&1");

            await File.WriteAllTextAsync(scriptPath, cmdSb.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/d /c \"{scriptPath}\"",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            log?.Invoke($"Обновление до {outcome.LatestVersion}...", LogLevel.Success);
            return (true, $"Обновление {outcome.LatestVersion} загружено — перезапуск приложения...");
        }
        catch (Exception ex)
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true); } catch { }
            log?.Invoke($"Ошибка самообновления: {ex.Message}", LogLevel.Error);
            return (false, $"Ошибка самообновления: {ex.Message}");
        }
    }

    private readonly record struct ReleaseMeta(
        bool Ok,
        int HttpStatus,
        string? Tag,
        string ReleaseUrl,
        string? AssetUrl,
        bool AssetIsZip);

    private static async Task<ReleaseMeta> FetchLatestReleaseAsync(string repo, bool preferCliZip, CancellationToken ct)
    {
        ReleaseMeta first = await FetchLatestReleaseWithClientAsync(GitHubClient, repo, preferCliZip, ct).ConfigureAwait(false);
        if (first.Ok || first.HttpStatus == 404)
        {
            return first;
        }

        ReleaseMeta direct = await FetchLatestReleaseWithClientAsync(DirectGitHubClient, repo, preferCliZip, ct).ConfigureAwait(false);
        return direct.Ok || direct.HttpStatus > 0 ? direct : first;
    }

    private static async Task<ReleaseMeta> FetchLatestReleaseWithClientAsync(
        HttpClient client,
        string repo,
        bool preferCliZip,
        CancellationToken ct)
    {
        string releasesUrl = $"https://github.com/{repo}/releases";
        int lastStatus = 0;

        try
        {
            using HttpResponseMessage apiRes = await GetFollowingRedirectsAsync(
                client,
                $"https://api.github.com/repos/{repo}/releases/latest",
                ct).ConfigureAwait(false);
            lastStatus = (int)apiRes.StatusCode;
            if (apiRes.IsSuccessStatusCode)
            {
                byte[] bytes = await apiRes.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(bytes);
                JsonElement root = doc.RootElement;
                string? tag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
                string htmlUrl = root.TryGetProperty("html_url", out JsonElement urlEl) && !string.IsNullOrWhiteSpace(urlEl.GetString())
                    ? urlEl.GetString()!
                    : releasesUrl;

                (string? assetUrl, bool isZip) = PickReleaseAsset(root, repo, preferCliZip);
                return new ReleaseMeta(true, lastStatus, tag, htmlUrl, assetUrl, isZip);
            }
        }
        catch
        {
        }

        try
        {
            string headUrl = $"https://github.com/{repo}/releases/latest";
            for (int hop = 0; hop < 5; hop++)
            {
                using var headReq = new HttpRequestMessage(HttpMethod.Head, headUrl);
                using HttpResponseMessage headRes = await client.SendAsync(headReq, ct).ConfigureAwait(false);
                if ((int)headRes.StatusCode is >= 300 and < 400 && headRes.Headers.Location != null)
                {
                    string loc = headRes.Headers.Location.IsAbsoluteUri
                        ? headRes.Headers.Location.ToString()
                        : new Uri(new Uri(headUrl), headRes.Headers.Location).ToString();
                    Match m = Regex.Match(loc, @"/releases/tag/([^/?#]+)");
                    if (m.Success)
                    {
                        string tag = m.Groups[1].Value;
                        string resolvedRepo = TryExtractRepoFromGithubUrl(loc) ?? repo;
                        (string? assetUrl, bool isZip) = await FetchAssetFromExpandedHtmlAsync(client, resolvedRepo, tag, preferCliZip, ct).ConfigureAwait(false);
                        return new ReleaseMeta(true, 200, tag, $"https://github.com/{resolvedRepo}/releases/tag/{Uri.EscapeDataString(tag)}", assetUrl, isZip);
                    }

                    // GitHub redirects /releases/latest -> /releases when repository has zero published releases.
                    if (loc.TrimEnd('/').EndsWith("/releases", StringComparison.OrdinalIgnoreCase))
                    {
                        lastStatus = 404;
                        return new ReleaseMeta(false, 404, null, releasesUrl, null, false);
                    }

                    headUrl = loc;
                    continue;
                }

                if (lastStatus == 0 || (int)headRes.StatusCode == 404)
                {
                    lastStatus = (int)headRes.StatusCode;
                }
                break;
            }
        }
        catch
        {
        }

        try
        {
            using HttpResponseMessage tagsRes = await GetFollowingRedirectsAsync(
                client,
                $"https://api.github.com/repos/{repo}/tags?per_page=1",
                ct).ConfigureAwait(false);
            if (tagsRes.IsSuccessStatusCode)
            {
                byte[] bytes = await tagsRes.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(bytes);
                if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                {
                    JsonElement first = doc.RootElement[0];
                    if (first.TryGetProperty("name", out JsonElement nameEl))
                    {
                        return new ReleaseMeta(true, (int)tagsRes.StatusCode, nameEl.GetString(), $"https://github.com/{repo}/tags", null, false);
                    }
                }
            }
            else if (lastStatus == 0)
            {
                lastStatus = (int)tagsRes.StatusCode;
            }
        }
        catch
        {
        }

        return new ReleaseMeta(false, lastStatus, null, releasesUrl, null, false);
    }

    private static (string? Url, bool IsZip) PickReleaseAsset(JsonElement releaseRoot, string repo, bool preferCliZip)
    {
        if (!releaseRoot.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return (null, false);
        }

        var items = new List<(string Name, string Url)>();
        foreach (JsonElement a in assets.EnumerateArray())
        {
            string? name = a.TryGetProperty("name", out JsonElement np) ? np.GetString() : null;
            string? dl = a.TryGetProperty("browser_download_url", out JsonElement dp) ? dp.GetString() : null;
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(dl))
            {
                items.Add((name, dl));
            }
        }

        return SelectBestAsset(items, repo, preferCliZip);
    }

    private static async Task<(string? Url, bool IsZip)> FetchAssetFromExpandedHtmlAsync(
        HttpClient client,
        string repo,
        string tag,
        bool preferCliZip,
        CancellationToken ct)
    {
        try
        {
            string url = $"https://github.com/{repo}/releases/expanded_assets/{Uri.EscapeDataString(tag)}";
            using HttpResponseMessage res = await client.GetAsync(url, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return (null, false);

            string html = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var candidates = new List<(string Name, string Url)>();
            foreach (Match m in Regex.Matches(html, @"href=""([^""]*/releases/download/[^""]+)""", RegexOptions.IgnoreCase))
            {
                string relHref = m.Groups[1].Value;
                string fullUrl = relHref.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? relHref
                    : "https://github.com" + relHref;
                string fileName = Path.GetFileName(relHref.Split('?')[0]);
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    candidates.Add((fileName, fullUrl));
                }
            }

            return SelectBestAsset(candidates, repo, preferCliZip);
        }
        catch
        {
        }
        return (null, false);
    }

    private static (string? Url, bool IsZip) SelectBestAsset(
        IReadOnlyList<(string Name, string Url)> items,
        string repo,
        bool preferCliZip)
    {
        if (preferCliZip)
        {
            var cliZip = items.FirstOrDefault(x =>
                x.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                (x.Name.Contains("cli", StringComparison.OrdinalIgnoreCase) ||
                 x.Name.Contains("zapret", StringComparison.OrdinalIgnoreCase) ||
                 x.Name.Contains("routeutility", StringComparison.OrdinalIgnoreCase) ||
                 x.Name.Contains("win-x64", StringComparison.OrdinalIgnoreCase)));
            if (!string.IsNullOrEmpty(cliZip.Url)) return (cliZip.Url, true);
        }

        if (string.Equals(repo, CoreRepo, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(repo, Core2Repo, StringComparison.OrdinalIgnoreCase))
        {
            var coreZip = items.FirstOrDefault(x =>
                x.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                !x.Name.Contains("openwrt", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(coreZip.Url)) return (coreZip.Url, true);
        }

        if (string.Equals(repo, UsqueRepo, StringComparison.OrdinalIgnoreCase))
        {
            var usqueWin = items.FirstOrDefault(x =>
                x.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                x.Name.Contains("windows", StringComparison.OrdinalIgnoreCase) &&
                (x.Name.Contains("amd64", StringComparison.OrdinalIgnoreCase) ||
                 x.Name.Contains("x86_64", StringComparison.OrdinalIgnoreCase)));
            if (!string.IsNullOrEmpty(usqueWin.Url)) return (usqueWin.Url, true);
        }

        if (string.Equals(repo, AmneziaWgRepo, StringComparison.OrdinalIgnoreCase))
        {
            var awgMsi = items.FirstOrDefault(x =>
                x.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) &&
                x.Name.Contains("amd64", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(awgMsi.Url)) return (awgMsi.Url, false);

            var awgZip = items.FirstOrDefault(x =>
                x.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                x.Name.Contains("amd64", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(awgZip.Url)) return (awgZip.Url, true);
        }

        var anyZip = items.FirstOrDefault(x => x.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(anyZip.Url)) return (anyZip.Url, true);

        var anyExe = items.FirstOrDefault(x => x.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(anyExe.Url)) return (anyExe.Url, false);

        return (null, false);
    }

    public static bool IsRemoteNewer(string remote, string local)
    {
        int[] r = ParseVersionParts(remote);
        int[] l = ParseVersionParts(local);
        int len = Math.Max(3, Math.Max(r.Length, l.Length));
        for (int i = 0; i < len; i++)
        {
            int rv = i < r.Length ? r[i] : 0;
            int lv = i < l.Length ? l[i] : 0;
            if (rv > lv) return true;
            if (rv < lv) return false;
        }
        return false;
    }

    private static string NormalizeVersionTag(string? raw, string fallback)
    {
        string val = string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
        return val.StartsWith('v') || val.StartsWith('V') ? "v" + val[1..] : "v" + val;
    }

    private static async Task<List<string>> DiscoverFlowsealBatFilesAsync(CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage resp = await GitHubClient
                .GetAsync($"https://api.github.com/repos/{FlowsealRepo}/contents", ct)
                .ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                byte[] json = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    var found = new List<string>();
                    foreach (JsonElement item in doc.RootElement.EnumerateArray())
                    {
                        string? name = item.TryGetProperty("name", out var np) ? np.GetString() : null;
                        if (!string.IsNullOrWhiteSpace(name) &&
                            name.StartsWith("general", StringComparison.OrdinalIgnoreCase) &&
                            name.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
                        {
                            found.Add(name);
                        }
                    }
                    if (found.Count >= 5)
                    {
                        return found;
                    }
                }
            }
        }
        catch
        {
        }

        return [.. FlowsealBatFiles];
    }

    private static async Task WaitForWinDivertStoppedAsync(CancellationToken ct)
    {
        for (int i = 0; i < 15; i++)
        {
            WinServiceState r1 = WindowsServiceHelper.QueryService("WinDivert");
            WinServiceState r2 = WindowsServiceHelper.QueryService("WinDivert14");
            bool alive = r1.Running || r1.StartPending || r1.StopPending ||
                         r2.Running || r2.StartPending || r2.StopPending;
            if (!alive)
            {
                await Task.Delay(120, ct).ConfigureAwait(false);
                return;
            }
            await Task.Delay(200, ct).ConfigureAwait(false);
        }
    }

    private static int[] ParseVersionParts(string version)
    {
        string raw = (version ?? string.Empty).Trim().TrimStart('v', 'V');
        Match m = Regex.Match(raw, @"^(\d+(?:\.\d+)*)([a-zA-Z])?");
        if (!m.Success)
        {
            return [0];
        }

        var parts = m.Groups[1].Value
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s, out int n) ? n : 0)
            .ToList();

        if (m.Groups[2].Success && m.Groups[2].Value.Length == 1)
        {
            char c = char.ToLowerInvariant(m.Groups[2].Value[0]);
            if (c is >= 'a' and <= 'z')
            {
                parts.Add(c - 'a' + 1);
            }
        }

        return parts.ToArray();
    }

    private static string UnwrapSingleRootDir(string extractDir)
    {
        string[] subDirs = Directory.GetDirectories(extractDir);
        string[] topFiles = Directory.GetFiles(extractDir);
        return topFiles.Length == 0 && subDirs.Length == 1 ? subDirs[0] : extractDir;
    }

    private static string? ExtractWinwsArgsFromBat(string batContent)
    {
        if (string.IsNullOrWhiteSpace(batContent)) return null;

        string joined = Regex.Replace(batContent, @"\^\s*\r?\n(?:\s*\r?\n)*\s*", " ");
        foreach (string rawLine in joined.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("::", StringComparison.Ordinal) ||
                line.StartsWith("@echo", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Match m = Regex.Match(line, @"winws2?\.exe""?\s+(.+)$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                return m.Groups[1].Value.Trim();
            }
        }

        return null;
    }

    private static async Task<HttpResponseMessage> GetFollowingRedirectsAsync(
        HttpClient client,
        string url,
        CancellationToken ct)
    {
        string currentUrl = url;
        for (int hop = 0; hop < 5; hop++)
        {
            HttpResponseMessage res = await client.GetAsync(currentUrl, ct).ConfigureAwait(false);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location != null)
            {
                string next = res.Headers.Location.IsAbsoluteUri
                    ? res.Headers.Location.ToString()
                    : new Uri(new Uri(currentUrl), res.Headers.Location).ToString();
                res.Dispose();
                currentUrl = next;
                continue;
            }
            return res;
        }
        return await client.GetAsync(currentUrl, ct).ConfigureAwait(false);
    }

    private static string? TryExtractRepoFromGithubUrl(string url)
    {
        Match m = Regex.Match(url, @"github\.com/([^/]+/[^/]+)/releases/", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static async Task<byte[]> DownloadBytesFollowingRedirectsAsync(string url, CancellationToken ct)
    {
        foreach (HttpClient client in new[] { DownloadClient, DirectDownloadClient })
        {
            try
            {
                string currentUrl = url;
                for (int hop = 0; hop < 6; hop++)
                {
                    using HttpResponseMessage res = await client.GetAsync(currentUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location != null)
                    {
                        currentUrl = res.Headers.Location.IsAbsoluteUri
                            ? res.Headers.Location.ToString()
                            : new Uri(new Uri(currentUrl), res.Headers.Location).ToString();
                        continue;
                    }

                    if (!res.IsSuccessStatusCode) break;
                    return await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                }
            }
            catch
            {
            }
        }
        return [];
    }
}

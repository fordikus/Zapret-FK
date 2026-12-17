using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZapretFK.Cli.Core;

public readonly record struct ZapretStatus(
    bool ServiceInstalled,
    bool ServiceRunning,
    bool WinwsRunning,
    bool WinDivertLoaded,
    bool IsAdmin,
    bool VpnActive,
    string VpnReason,
    bool ForeignZapret,
    string ForeignPath,
    string InstalledStrategy,
    bool WinwsExists,
    bool QuicBlocked,
    bool WarpActive = false);

public sealed class ZapretEngine : IDisposable
{
    public const string ServiceName = "zapret";
    public const string ServiceRegistrySubKey = @"SYSTEM\CurrentControlSet\Services\zapret";
    public const string QuicFirewallRuleName = "Zapret_Block_QUIC_UDP443";
    public const string AutostartTaskName = "ZapretFK_Autostart";

    private static readonly string[] ActiveDpiConflictProcessNames =
    [
        "goodbyedpi", "bye_dpi", "spoofdpi"
    ];

    private static readonly (string Prefix, string Label)[] ProxyVpnClientProcesses =
    [
        ("happ", "Happ Proxy"),
        ("xray", "Xray Proxy"),
        ("sing-box", "Sing-box Proxy"),
        ("clash", "Clash Proxy"),
        ("v2ray", "V2Ray Proxy"),
        ("nekobox", "NekoBox Proxy"),
        ("nekoray", "NekoRay Proxy"),
        ("hiddify", "Hiddify Proxy")
    ];

    private static readonly string[] WarpProcessNames =
    [
        "usque"
    ];

    private static readonly Regex TunnelAdapterRegex = new(
        @"tun|tap|wintun|wireguard|tailscale|amnezia|outline|sockstunnel|happ|warp|vpn|nord|proton|mullvad|xray|sing-box|clash|v2ray|planet|adguard|nekobox|hiddify",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NonVpnVirtualAdapterRegex = new(
        @"vmware|virtualbox|vbox|hyper-v|vethernet|loopback|teredo|isatap|wan miniport|bluetooth|npcap|radmin|zerotier",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static readonly string[] QuickBenchmarkPresets =
    [
        "general",
        "general (ALT)",
        "general (ALT2)",
        "general (ALT5)",
        "general (ALT7)",
        "general (ALT9)",
        "general (ALT11)",
        "general (FAKE TLS AUTO)"
    ];

    private Process? _child;
    private bool _isTransientChild;
    private Dictionary<string, string>? _cachedStrategies;
    private DateTime _strategiesLoadedUtc;
    private static bool? _cachedQuicBlocked;
    private static long _quicCachedTick;

    public void InvalidateStrategiesCache()
    {
        _cachedStrategies = null;
        _strategiesLoadedUtc = DateTime.MinValue;
    }

    public Dictionary<string, string> LoadStrategies()
    {
        if (_cachedStrategies != null && (DateTime.UtcNow - _strategiesLoadedUtc).TotalSeconds < 10)
        {
            return _cachedStrategies;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(CliPaths.StrategiesJsonPath))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(CliPaths.StrategiesJsonPath));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                        {
                            result[CliConfig.NormalizeStrategyName(prop.Name)] = prop.Value.GetString() ?? string.Empty;
                        }
                    }
                }
            }
        }
        catch
        {
        }

        _cachedStrategies = result;
        _strategiesLoadedUtc = DateTime.UtcNow;
        return result;
    }

    public List<string> GetStrategyNames()
    {
        List<string> names = LoadStrategies().Keys.ToList();
        names.Sort(CompareStrategyNames);
        return names;
    }

    private static int CompareStrategyNames(string a, string b)
    {
        try
        {
            return StrCmpLogicalW($"{a}.bat", $"{b}.bat");
        }
        catch
        {
            return string.Compare($"{a}.bat", $"{b}.bat", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void ApplyIpSetMode(int ipSetMode)
    {
        CliPaths.EnsureRuntimeEnvironment();
        string ipsetAll = Path.Combine(CliPaths.ListsDir, "ipset-all.txt");
        string ipsetTxtBackup = Path.Combine(CliPaths.ListsDir, "ipset-all.txt.backup");
        string ipsetAltBackup = Path.Combine(CliPaths.ListsDir, "ipset-all.backup.txt");
        const string DummyEntry = "203.0.113.113/32\n";

        try
        {
            string? resolvedBackup = File.Exists(ipsetTxtBackup)
                ? ipsetTxtBackup
                : (File.Exists(ipsetAltBackup) ? ipsetAltBackup : null);

            if (ipSetMode == 0 || ipSetMode == 2)
            {
                if (File.Exists(ipsetAll))
                {
                    string cur = File.ReadAllText(ipsetAll, Encoding.UTF8).Trim();
                    if (!string.IsNullOrEmpty(cur) && !string.Equals(cur, "203.0.113.113/32", StringComparison.Ordinal))
                    {
                        File.WriteAllText(ipsetTxtBackup, cur + "\n", new UTF8Encoding(false));
                    }
                }
                File.WriteAllText(ipsetAll, ipSetMode == 0 ? DummyEntry : string.Empty, new UTF8Encoding(false));
            }
            else
            {
                if (resolvedBackup != null)
                {
                    File.Copy(resolvedBackup, ipsetAll, overwrite: true);
                }
                else if (!File.Exists(ipsetAll) || new FileInfo(ipsetAll).Length == 0)
                {
                    File.WriteAllText(ipsetAll, DummyEntry, new UTF8Encoding(false));
                }
            }
        }
        catch
        {
        }
    }

    public static bool IsV2Strategy(string? rawCmd) =>
        !string.IsNullOrWhiteSpace(rawCmd) &&
        (rawCmd.Contains("--lua-init", StringComparison.OrdinalIgnoreCase) ||
         rawCmd.Contains("--lua-desync", StringComparison.OrdinalIgnoreCase) ||
         rawCmd.Contains("%LUA%", StringComparison.OrdinalIgnoreCase));

    public bool IsCurrentEngineV2()
    {
        Dictionary<string, string> strategies = LoadStrategies();
        return strategies.Values.Any(IsV2Strategy) && File.Exists(CliPaths.Winws2ExePath);
    }

    public static (string Options, string Profile) ResolveYoutubeWsVars(string? mode)
    {
        string normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized == "disabled")
        {
            return (string.Empty, string.Empty);
        }

        const string baseOpts = "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"%LUA%wssize-compensate.lua\" --lua-init=@\"%LUA%wssize-retry.lua\"";
        (string opts, string actions) = normalized switch
        {
            "ws-fake" => (
                baseOpts + " --blob=gz:0x00000000",
                "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero"),
            "ws-disorder2" => (
                baseOpts,
                "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero"),
            _ => (
                baseOpts,
                "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero")
        };

        string profile = $"--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello {actions} --new";
        return (opts, profile);
    }

    public List<string> BuildWinwsArgs(string strategyName, int gameFilterMode, int ipSetMode, string? youtubeWsMode = null)
        => BuildWinwsLaunch(strategyName, gameFilterMode, ipSetMode, youtubeWsMode).Args;

    public (string ExePath, List<string> Args, bool IsV2) BuildWinwsLaunch(
        string strategyName,
        int gameFilterMode,
        int ipSetMode,
        string? youtubeWsMode = null)
    {
        ApplyIpSetMode(ipSetMode);

        Dictionary<string, string> strategies = LoadStrategies();
        string normalizedName = CliConfig.NormalizeStrategyName(strategyName);
        if ((!strategies.TryGetValue(strategyName, out string? rawCmd) || string.IsNullOrWhiteSpace(rawCmd)) &&
            (!strategies.TryGetValue(normalizedName, out rawCmd) || string.IsNullOrWhiteSpace(rawCmd)))
        {
            string? aliasKey = strategies.Keys.FirstOrDefault(k => CliConfig.StrategyNamesEqual(k, strategyName));
            if (aliasKey == null || !strategies.TryGetValue(aliasKey, out rawCmd) || string.IsNullOrWhiteSpace(rawCmd))
            {
                if (!strategies.TryGetValue("general (ALT11)", out rawCmd) &&
                    !strategies.TryGetValue("general ALT11", out rawCmd) &&
                    !strategies.TryGetValue("general", out rawCmd))
                {
                    return (CliPaths.WinwsExePath, [], false);
                }
            }
        }

        bool isV2 = IsV2Strategy(rawCmd) && File.Exists(CliPaths.Winws2ExePath);
        string exePath = isV2 ? CliPaths.Winws2ExePath : CliPaths.WinwsExePath;

        (string ytOpts, string ytProf) = ResolveYoutubeWsVars(youtubeWsMode);
        string vpnExcludePath = WriteActiveVpnExcludeFile();
        string expanded = ExpandStrategyCommand(
            rawCmd,
            gameFilterMode,
            ytOpts,
            ytProf,
            CliPaths.BinDir + Path.DirectorySeparatorChar,
            CliPaths.ListsDir + Path.DirectorySeparatorChar,
            CliPaths.LuaDir + Path.DirectorySeparatorChar,
            vpnExcludePath,
            isV2);

        List<string> args = ParseCommandLine(expanded);
        if (isV2 && args.Count > 0 && !string.Equals(args[0], "--chdir", StringComparison.OrdinalIgnoreCase))
        {
            args.Insert(0, "--chdir");
        }

        return (exePath, args, isV2);
    }

    private const string FortniteAwsUdpPorts = "9000-9200,15000-15200";

    private static string ExpandStrategyCommand(
        string rawCmd,
        int gameFilterMode,
        string ytOpts,
        string ytProf,
        string binDirToken,
        string listsDirToken,
        string luaDirToken,
        string? vpnExcludePath,
        bool isV2)
    {
        // Excluded game ports protect Rocket League (7000-9000), Steam (27000-27055);
        // Fortnite AWS beacon/match UDP ports (9000-9200, 15000-15200) use dedicated TTL-bounded AWS desync below.
        string gfTcp = (gameFilterMode == 1 || gameFilterMode == 2) ? "1024-65535" : "12";
        string gfUdp = (gameFilterMode == 1 || gameFilterMode == 3) ? "1024-6999,9201-26999,27060-49999" : "12";
        string gfAny = gameFilterMode switch
        {
            1 or 2 => gfTcp,
            3 => gfUdp,
            _ => "12"
        };

        string expanded = rawCmd
            .Replace("%YoutubeWSOptions%", ytOpts, StringComparison.Ordinal)
            .Replace("%YoutubeWSProfile%", ytProf, StringComparison.Ordinal)
            .Replace("%BIN%", binDirToken, StringComparison.Ordinal)
            .Replace("%LISTS%", listsDirToken, StringComparison.Ordinal)
            .Replace("%LUA%", luaDirToken, StringComparison.Ordinal)
            .Replace("%GameFilterTCP%", gfTcp, StringComparison.Ordinal)
            .Replace("%GameFilterUDP%", gfUdp, StringComparison.Ordinal)
            .Replace("%GameFilter%", gfAny, StringComparison.Ordinal)
            .Replace("\\\"", "\"", StringComparison.Ordinal);

        if (!string.IsNullOrEmpty(vpnExcludePath))
        {
            string userExcludeToken = $"--ipset-exclude=\"{listsDirToken}ipset-exclude-user.txt\"";
            if (expanded.Contains(userExcludeToken, StringComparison.OrdinalIgnoreCase))
            {
                expanded = expanded.Replace(
                    userExcludeToken,
                    $"{userExcludeToken} --ipset-exclude=\"{vpnExcludePath}\"",
                    StringComparison.OrdinalIgnoreCase);
            }
        }

        if (isV2 && expanded.Contains("--wf-udp-out=", StringComparison.OrdinalIgnoreCase))
        {
            expanded = Regex.Replace(
                expanded,
                @"--wf-udp-out=([^\s]+)",
                m => m.Groups[1].Value.Contains("9000-9200", StringComparison.Ordinal)
                    ? m.Value
                    : $"--wf-udp-out={FortniteAwsUdpPorts},{m.Groups[1].Value}",
                RegexOptions.IgnoreCase);

            string excludeClause = expanded.Contains("--template=i", StringComparison.OrdinalIgnoreCase)
                ? "--import=i"
                : $"--ipset-exclude=\"{listsDirToken}ipset-exclude.txt\" --ipset-exclude=\"{listsDirToken}ipset-exclude-user.txt\"";

            string fortniteProfile =
                $"--name=\"Fortnite AWS UDP\" --filter-udp={FortniteAwsUdpPorts} " +
                $"--ipset=\"{listsDirToken}ipset-aws-game.txt\" {excludeClause} --out-range=-n6 --payload=all " +
                "--lua-desync=fake:blob=ACTIVE_GAME:ip_autottl=-2,3-20:ip_ttl=8:repeats=10:payload=all";

            const string gfUdpMarker = "--name=\"GameFilter UDP\"";
            if (expanded.Contains(gfUdpMarker, StringComparison.Ordinal))
            {
                expanded = expanded.Replace(
                    gfUdpMarker,
                    $"{fortniteProfile}  --new  {gfUdpMarker}",
                    StringComparison.Ordinal);
            }
            else
            {
                expanded = $"{expanded}  --new  {fortniteProfile}";
            }
        }

        return expanded;
    }

    public Task<ZapretStatus> GetStatusAsync(bool forceRefresh = false)
    {
        CliPaths.EnsureRuntimeEnvironment();

        WinServiceState qZapret = WindowsServiceHelper.QueryService(ServiceName);
        WinServiceState qZapretDy = WindowsServiceHelper.QueryService("zapret-discord-youtube");
        WinServiceState qWinws = WindowsServiceHelper.QueryService("winws");
        WinServiceState qWinws2 = WindowsServiceHelper.QueryService("winws2");
        WinServiceState qZapretDisc = WindowsServiceHelper.QueryService("zapret-discord");
        WinServiceState qWinDivert = WindowsServiceHelper.QueryService("WinDivert");
        WinServiceState qWinDivert14 = WindowsServiceHelper.QueryService("WinDivert14");
        WinServiceState qWinDivert64 = WindowsServiceHelper.QueryService("WinDivert64");

        bool svcInstalled = qZapret.Installed;
        bool svcRunning = qZapret.IsActive ||
                          qZapretDy.IsActive ||
                          qWinws.IsActive ||
                          qWinws2.IsActive ||
                          qZapretDisc.IsActive;
        bool winDivertLoaded = qWinDivert.IsActive ||
                               qWinDivert14.IsActive ||
                               qWinDivert64.IsActive;

        (bool foreignZapret, string foreignPath) = CheckForeignZapret();
        bool procRunning = (_child != null && !_child.HasExited) || (!foreignZapret && HasRunningWinwsProcess());
        bool ourSvcRunning = svcRunning && !foreignZapret;

        (bool vpnActive, string vpnReason, bool warpActive) = DetectVpnConflict();
        string installedStrategy = ReadInstalledServiceStrategy();
        bool quicBlocked = GetQuicFirewallBlockedCached(forceRefresh);

        return Task.FromResult(new ZapretStatus(
            svcInstalled && !foreignZapret,
            ourSvcRunning,
            procRunning || ourSvcRunning,
            winDivertLoaded,
            ProcessHelper.IsAdministrator(),
            vpnActive,
            vpnReason,
            foreignZapret,
            foreignPath,
            installedStrategy,
            CliPaths.HasAnyWinwsEngine,
            quicBlocked,
            warpActive));
    }

    private static bool GetQuicFirewallBlockedCached(bool forceRefresh)
    {
        long now = Environment.TickCount64;
        if (!forceRefresh && _cachedQuicBlocked.HasValue && now - _quicCachedTick < 4000)
        {
            return _cachedQuicBlocked.Value;
        }

        try
        {
            CmdResult qQuic = ProcessHelper.RunHiddenAsync(
                "netsh.exe",
                $"advfirewall firewall show rule name=\"{QuicFirewallRuleName}\"",
                1800).GetAwaiter().GetResult();
            string quicOut = qQuic.StdOut;
            bool quicBlocked = qQuic.Ok &&
                               quicOut.Contains(QuicFirewallRuleName, StringComparison.OrdinalIgnoreCase) &&
                               !quicOut.Contains("Enabled:                              No", StringComparison.OrdinalIgnoreCase) &&
                               !quicOut.Contains("Включен:                              Нет", StringComparison.OrdinalIgnoreCase);
            _cachedQuicBlocked = quicBlocked;
            _quicCachedTick = now;
            return quicBlocked;
        }
        catch
        {
            return _cachedQuicBlocked ?? false;
        }
    }

    private static bool HasRunningWinwsProcess()
    {
        return Process.GetProcessesByName("winws").Length > 0 ||
               Process.GetProcessesByName("winws2").Length > 0;
    }

    private static Process[] GetRunningWinwsProcesses()
    {
        Process[] p1 = Process.GetProcessesByName("winws");
        Process[] p2 = Process.GetProcessesByName("winws2");
        if (p1.Length == 0) return p2;
        if (p2.Length == 0) return p1;
        var all = new Process[p1.Length + p2.Length];
        Array.Copy(p1, 0, all, 0, p1.Length);
        Array.Copy(p2, 0, all, p1.Length, p2.Length);
        return all;
    }

    public Task<(bool HasForeign, string ForeignPath)> CheckForeignZapretAsync()
        => Task.FromResult(CheckForeignZapret());

    public (bool HasForeign, string ForeignPath) CheckForeignZapret()
    {
        string ourWinwsFull = NormalizePathSafe(CliPaths.WinwsExePath);
        string ourWinws2Full = NormalizePathSafe(CliPaths.Winws2ExePath);

        bool IsOurEnginePath(string normalized) =>
            string.Equals(normalized, ourWinwsFull, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, ourWinws2Full, StringComparison.OrdinalIgnoreCase);

        Process[] procs = GetRunningWinwsProcesses();
        try
        {
            foreach (Process p in procs)
            {
                if (_child != null && !_child.HasExited && p.Id == _child.Id) continue;
                string? exePath = TryGetProcessExecutablePath(p);
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    string normalized = NormalizePathSafe(exePath);
                    if (!IsOurEnginePath(normalized))
                    {
                        return (true, exePath);
                    }
                }
            }
        }
        finally
        {
            foreach (Process p in procs) p.Dispose();
        }

        string[] svcNames = ["zapret", "zapret-discord-youtube", "winws", "winws2"];
        foreach (string svcName in svcNames)
        {
            try
            {
                WinServiceState svc = WindowsServiceHelper.QueryService(svcName, readConfig: true);
                if (!svc.Installed) continue;
                string? exePath = ExtractExePathFromImagePath(svc.BinaryPath);
                if (string.IsNullOrWhiteSpace(exePath)) continue;

                string normalized = NormalizePathSafe(exePath);
                if (IsOurEnginePath(normalized)) continue;

                if (svc.IsActive || File.Exists(exePath))
                {
                    return (true, exePath);
                }
            }
            catch
            {
            }
        }

        return (false, string.Empty);
    }

    public async Task<(bool Ok, string Message)> TakeoverForeignZapretAsync()
    {
        try
        {
            await Task.WhenAll(
                ProcessHelper.RunHiddenAsync("net.exe", "stop zapret", 3500),
                ProcessHelper.RunHiddenAsync("net.exe", "stop zapret-discord-youtube", 2500),
                ProcessHelper.RunHiddenAsync("net.exe", "stop winws", 2500),
                ProcessHelper.RunHiddenAsync("net.exe", "stop winws2", 2500),
                ProcessHelper.RunHiddenAsync("sc.exe", "stop WinDivert", 2500),
                ProcessHelper.RunHiddenAsync("sc.exe", "stop WinDivert14", 2500)).ConfigureAwait(false);

            await Task.WhenAll(
                ProcessHelper.RunHiddenAsync("taskkill.exe", "/F /IM winws.exe /T", 2500),
                ProcessHelper.RunHiddenAsync("taskkill.exe", "/F /IM winws2.exe /T", 2500)).ConfigureAwait(false);

            await Task.WhenAll(
                ProcessHelper.RunHiddenAsync("sc.exe", "delete zapret", 2500),
                ProcessHelper.RunHiddenAsync("sc.exe", "delete zapret-discord-youtube", 2500),
                ProcessHelper.RunHiddenAsync("sc.exe", "delete winws", 2500),
                ProcessHelper.RunHiddenAsync("sc.exe", "delete winws2", 2500)).ConfigureAwait(false);

            for (int i = 0; i < 15; i++)
            {
                if (!HasRunningWinwsProcess()) break;
                await Task.Delay(100).ConfigureAwait(false);
            }

            return (true, "Сторонний Zapret остановлен, управление передано Zapret FK");
        }
        catch (Exception ex)
        {
            return (false, $"Не удалось перехватить управление: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message)> StartAsync(CliConfig cfg, bool asService, bool transient = false)
    {
        CliPaths.EnsureRuntimeEnvironment();

        EnvironmentHealthReport env = await SystemNetworkService.InspectEnvironmentAsync(checkDefender: false).ConfigureAwait(false);
        string? envError = SystemNetworkService.FormatBlockingReason(env);
        if (envError != null)
        {
            return (false, envError);
        }

        if (!ProcessHelper.IsAdministrator())
        {
            return (false, "Требуются права администратора.");
        }

        (bool hasForeign, _) = CheckForeignZapret();
        if (hasForeign)
        {
            return (false, "Работает сторонний Zapret — нажмите Y (Взять управление), чтобы перехватить.");
        }

        (string engineExe, List<string> argsList, _) = BuildWinwsLaunch(
            cfg.ActiveStrategy,
            cfg.GameFilterMode,
            cfg.IpSetMode,
            cfg.YoutubeWsMode);
        if (argsList.Count == 0 || !File.Exists(engineExe))
        {
            return (false, $"Стратегия '{cfg.ActiveStrategy}' или движок не найдены.");
        }

        await StopAsync(removeService: false).ConfigureAwait(false);
        await Task.Delay(120).ConfigureAwait(false);

        if (cfg.FlushDnsOnStart)
        {
            await ProcessHelper.RunHiddenAsync("ipconfig.exe", "/flushdns", 3000).ConfigureAwait(false);
        }

        await SystemNetworkService.EnsureTcpTimestampsAsync().ConfigureAwait(false);

        (bool vpnActiveBefore, _, bool warpActiveBefore) = DetectVpnConflict();
        if (cfg.DisableQuic && !vpnActiveBefore && !warpActiveBefore)
        {
            await SetQuicFirewallRuleAsync(true).ConfigureAwait(false);
        }
        else if (vpnActiveBefore || warpActiveBefore)
        {
            // Keep UDP 443 open while Amnezia/VPN/WARP is active so Zapret firewall block doesn't kill the tunnel.
            await SetQuicFirewallRuleAsync(false).ConfigureAwait(false);
        }

        if (asService)
        {
            string serviceArgs = FormatArgsForWin32Service(argsList);
            string binPathWithArgs = $"\"{engineExe}\" {serviceArgs}";

            (bool svcCreated, _) = WindowsServiceHelper.InstallOrUpdateAndStart(
                ServiceName,
                "zapret",
                binPathWithArgs,
                cfg.AutostartService);

            if (svcCreated)
            {
                await ProcessHelper.RunHiddenAsync(
                    "sc.exe",
                    $"description {ServiceName} \"Zapret DPI bypass service ({cfg.ActiveStrategy})\"",
                    2500).ConfigureAwait(false);

                try
                {
                    using RegistryKey? key = Registry.LocalMachine.CreateSubKey(ServiceRegistrySubKey, writable: true);
                    key?.SetValue("zapret-discord-youtube", cfg.ActiveStrategy, RegistryValueKind.String);
                }
                catch
                {
                }

                for (int i = 0; i < 10; i++)
                {
                    ZapretStatus snap = await GetStatusAsync().ConfigureAwait(false);
                    if (snap.ServiceRunning)
                    {
                        await ProcessHelper.RunHiddenAsync("schtasks.exe", $"/Delete /TN \"{AutostartTaskName}\" /F", 2000).ConfigureAwait(false);
                        return (true, $"Zapret запущен: {CliConfig.FormatStrategyDisplayName(cfg.ActiveStrategy)}");
                    }
                    await Task.Delay(250).ConfigureAwait(false);
                }
            }
        }

        if (StartDirectWinwsProcess(engineExe, argsList, transient))
        {
            for (int i = 0; i < 6; i++)
            {
                await Task.Delay(180).ConfigureAwait(false);
                if ((_child != null && !_child.HasExited) || HasRunningWinwsProcess())
                {
                    if (!transient)
                    {
                        _child?.Dispose();
                        _child = null;

                        if (asService && cfg.AutostartService)
                        {
                            await EnsureFallbackAutostartTaskAsync().ConfigureAwait(false);
                        }
                    }
                    return (true, $"Zapret запущен: {CliConfig.FormatStrategyDisplayName(cfg.ActiveStrategy)}");
                }
            }

            try
            {
                if (_child != null)
                {
                    try { if (_isTransientChild && !_child.HasExited) _child.Kill(true); } catch { }
                    _child.Dispose();
                    _child = null;
                }
            }
            catch { }
        }

        return (false, env.IsAsciiPath
            ? $"Не удалось запустить {Path.GetFileName(engineExe)}."
            : $"Не удалось запустить {Path.GetFileName(engineExe)} (возможна проблема из-за кириллицы в пути к папке).");
    }

    private bool StartDirectWinwsProcess(string engineExePath, List<string> argsList, bool transient)
    {
        if (_child != null)
        {
            try { if (_isTransientChild && !_child.HasExited) _child.Kill(true); } catch { }
            _child.Dispose();
            _child = null;
        }

        var psi = new ProcessStartInfo
        {
            FileName = engineExePath,
            WorkingDirectory = CliPaths.BinDir,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string a in argsList)
        {
            psi.ArgumentList.Add(a);
        }

        string currentPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        psi.EnvironmentVariables["PATH"] = CliPaths.BinDir + ";" + currentPath;

        _isTransientChild = transient;
        _child = Process.Start(psi);
        return _child != null;
    }

    private static async Task EnsureFallbackAutostartTaskAsync()
    {
        string? selfExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(selfExe) || !File.Exists(selfExe)) return;

        string tr = $"\\\"{selfExe}\\\" --autostart";
        await ProcessHelper.RunHiddenAsync(
            "schtasks.exe",
            $"/Create /TN \"{AutostartTaskName}\" /SC ONSTART /RU SYSTEM /RL HIGHEST /TR \"{tr}\" /F",
            3000).ConfigureAwait(false);
    }

    public async Task<(bool Ok, string Message)> StopAsync(bool removeService)
    {
        try
        {
            if (_child != null)
            {
                try { if (!_child.HasExited) _child.Kill(true); } catch { }
                _child.Dispose();
                _child = null;
            }

            await Task.WhenAll(
                ProcessHelper.RunHiddenAsync("net.exe", $"stop {ServiceName}", 3500),
                ProcessHelper.RunHiddenAsync("net.exe", "stop zapret-discord-youtube", 2500),
                ProcessHelper.RunHiddenAsync("net.exe", "stop winws", 2500),
                ProcessHelper.RunHiddenAsync("net.exe", "stop winws2", 2500),
                ProcessHelper.RunHiddenAsync("taskkill.exe", "/F /IM winws.exe /T", 2500),
                ProcessHelper.RunHiddenAsync("taskkill.exe", "/F /IM winws2.exe /T", 2500)
            ).ConfigureAwait(false);

            foreach (Process p in GetRunningWinwsProcesses())
            {
                try { p.Kill(entireProcessTree: false); } catch { }
                p.Dispose();
            }

            for (int i = 0; i < 15; i++)
            {
                if (!HasRunningWinwsProcess()) break;
                await Task.Delay(100).ConfigureAwait(false);
            }

            // Allow Windows kernel a brief moment to close WFP handles after winws exit before stopping WinDivert.
            await Task.Delay(120).ConfigureAwait(false);
            bool driverUnloaded = await EnsureDriversStoppedAsync(deleteDriverServices: removeService).ConfigureAwait(false);

            if (removeService)
            {
                await Task.WhenAll(
                    ProcessHelper.RunHiddenAsync("sc.exe", $"delete {ServiceName}", 3000),
                    ProcessHelper.RunHiddenAsync("sc.exe", "delete zapret-discord-youtube", 2500),
                    ProcessHelper.RunHiddenAsync("sc.exe", "delete winws", 2500),
                    ProcessHelper.RunHiddenAsync("sc.exe", "delete winws2", 2500),
                    ProcessHelper.RunHiddenAsync("schtasks.exe", $"/Delete /TN \"{AutostartTaskName}\" /F", 2500)
                ).ConfigureAwait(false);
            }

            string okMsg = removeService
                ? (driverUnloaded
                    ? "Zapret полностью выключен"
                    : "Zapret выключен, WinDivert выгружается")
                : (driverUnloaded
                    ? "Zapret полностью остановлен"
                    : "Zapret остановлен, WinDivert выгружается");
            return (true, okMsg);
        }
        catch (Exception ex)
        {
            return (false, $"Ошибка остановки: {ex.Message}");
        }
    }

    private static async Task<bool> EnsureDriversStoppedAsync(bool deleteDriverServices)
    {
        string[] drivers = ["WinDivert", "WinDivert14", "WinDivert64", "Monkey"];

        for (int attempt = 0; attempt < 6; attempt++)
        {
            string[] activeDrivers = drivers
                .Where(d =>
                {
                    WinServiceState st = WindowsServiceHelper.QueryService(d);
                    return st.Installed && (st.Running || st.StartPending || st.StopPending);
                })
                .ToArray();

            if (activeDrivers.Length == 0)
            {
                if (deleteDriverServices)
                {
                    string[] installedDrivers = drivers
                        .Where(d => WindowsServiceHelper.QueryService(d).Installed)
                        .ToArray();
                    if (installedDrivers.Length > 0)
                    {
                        await Task.WhenAll(
                            installedDrivers.Select(d => ProcessHelper.RunHiddenAsync("sc.exe", $"delete {d}", 2000))
                        ).ConfigureAwait(false);
                    }
                }
                return true;
            }

            await Task.WhenAll(
                activeDrivers.Select(d => ProcessHelper.RunHiddenAsync("sc.exe", $"stop {d}", 2500))
            ).ConfigureAwait(false);

            await Task.Delay(180).ConfigureAwait(false);
        }

        if (deleteDriverServices)
        {
            string[] installedDrivers = drivers
                .Where(d => WindowsServiceHelper.QueryService(d).Installed)
                .ToArray();
            if (installedDrivers.Length > 0)
            {
                await Task.WhenAll(
                    installedDrivers.Select(d => ProcessHelper.RunHiddenAsync("sc.exe", $"delete {d}", 2000))
                ).ConfigureAwait(false);
            }
        }

        return false;
    }

    public static async Task<bool> SetQuicFirewallRuleAsync(bool block)
    {
        await ProcessHelper.RunHiddenAsync("netsh.exe", $"advfirewall firewall delete rule name=\"{QuicFirewallRuleName}\"", 3000).ConfigureAwait(false);
        if (!block)
        {
            _cachedQuicBlocked = false;
            _quicCachedTick = Environment.TickCount64;
            return true;
        }

        CmdResult r = await ProcessHelper.RunHiddenAsync(
            "netsh.exe",
            $"advfirewall firewall add rule name=\"{QuicFirewallRuleName}\" dir=out action=block protocol=UDP remoteport=443 enable=yes profile=any",
            3000).ConfigureAwait(false);
        _cachedQuicBlocked = r.Ok;
        _quicCachedTick = Environment.TickCount64;
        return r.Ok;
    }

    public static async Task<bool> DisableVpnAsync()
    {
        try
        {
            await WarpManager.StopAllBuiltInWarpAsync().ConfigureAwait(false);
            await ProcessHelper.RunHiddenAsync("ipconfig.exe", "/flushdns", 2500).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string WriteActiveVpnExcludeFile()
    {
        try
        {
            CliPaths.EnsureDirectories();
            string path = Path.Combine(CliPaths.DataDir, "vpn-exclude.txt");
            var ips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Collect AmneziaWG/usque endpoints and WARP subnets so Zapret (winws/winws2) never corrupts tunnel traffic
            bool hasWarpState = WindowsServiceHelper.QueryService(WarpManager.AmneziaServiceName).IsActive ||
                                WindowsServiceHelper.QueryService(WarpManager.UsqueServiceName).IsActive ||
                                File.Exists(CliPaths.WarpAmneziaConfigPath) ||
                                File.Exists(CliPaths.WarpUsqueConfigPath);
            if (hasWarpState)
            {
                ips.Add("162.159.192.0/20");
                ips.Add("188.114.96.0/22");
                ips.Add("8.6.112.0/24");
            }

            try
            {
                if (File.Exists(CliPaths.WarpAmneziaConfigPath))
                {
                    foreach (string line in File.ReadLines(CliPaths.WarpAmneziaConfigPath, Encoding.UTF8))
                    {
                        Match m = Regex.Match(line.Trim(), @"^Endpoint\s*=\s*([^:\s]+)", RegexOptions.IgnoreCase);
                        if (m.Success && IPAddress.TryParse(m.Groups[1].Value, out IPAddress? epIp))
                        {
                            ips.Add(epIp.ToString());
                        }
                    }
                }
            }
            catch { }

            try
            {
                if (File.Exists(CliPaths.WarpUsqueConfigPath))
                {
                    using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(CliPaths.WarpUsqueConfigPath, Encoding.UTF8));
                    foreach (string prop in new[] { "endpoint_v4", "endpoint_h2_v4" })
                    {
                        if (doc.RootElement.TryGetProperty(prop, out JsonElement el) &&
                            IPAddress.TryParse(el.GetString()?.Trim(), out IPAddress? epIp))
                        {
                            ips.Add(epIp.ToString());
                        }
                    }
                }
            }
            catch { }

            string content = ips.Count > 0
                ? string.Join("\n", ips) + "\n"
                : "203.0.113.114/32\n";
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return path;
        }
        catch
        {
            return string.Empty;
        }
    }

    public async Task<(List<StrategyBenchmarkRow> Rows, string BestStrategy)> RunAutoSelectBenchmarkAsync(
        CliConfig cfg,
        IReadOnlyList<string> candidates,
        bool includeDpi16To20KbSuite,
        bool wasRunningBefore,
        Action<string> onProgress,
        CancellationToken ct = default)
    {
        var results = new List<StrategyBenchmarkRow>();
        string bestPreset = cfg.ActiveStrategy;
        int bestScore = int.MinValue;

        bool canCycleWinws = CliPaths.HasAnyWinwsEngine && ProcessHelper.IsAdministrator();
        if (canCycleWinws)
        {
            await SystemNetworkService.EnsureTcpTimestampsAsync().ConfigureAwait(false);
        }
        await DiagnosticsTools.WarmupDnsAsync(ct).ConfigureAwait(false);

        // Full suite (mode 2 = any) allows hyperion-cs TCP 16-20 KB DPI checkers to traverse winws/winws2
        int effectiveIpsetForProbe = includeDpi16To20KbSuite ? 2 : cfg.IpSetMode;

        try
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string preset = candidates[i];
                onProgress($"{i + 1}/{candidates.Count} · {CliConfig.FormatStrategyDisplayName(preset)}");

                if (canCycleWinws)
                {
                    await StopAsync(removeService: false).ConfigureAwait(false);
                    (string benchExe, List<string> argsList, _) = BuildWinwsLaunch(preset, cfg.GameFilterMode, effectiveIpsetForProbe, cfg.YoutubeWsMode);
                    if (argsList.Count > 0 && File.Exists(benchExe))
                    {
                        StartDirectWinwsProcess(benchExe, argsList, transient: true);
                        await Task.Delay(800, ct).ConfigureAwait(false);
                    }
                }

                StrategyEvaluationResult ev = await DiagnosticsTools.EvaluateStrategyAsync(includeDpi16To20KbSuite, ct).ConfigureAwait(false);

                int tieBonus = string.Equals(preset, "general ALT11", StringComparison.Ordinal) ? 2 : 0;
                int score = ev.Score + tieBonus;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPreset = preset;
                }

                results.Add(new StrategyBenchmarkRow(
                    preset,
                    ev.DiscordOk, ev.DiscordTotal,
                    ev.YouTubeOk, ev.YouTubeTotal,
                    ev.Tls13Ok,
                    ev.HasSslHijack,
                    ev.Dpi16To20KbOk,
                    ev.AvgMs,
                    score));
            }
        }
        finally
        {
            if (canCycleWinws)
            {
                await StopAsync(removeService: false).ConfigureAwait(false);
                if (wasRunningBefore)
                {
                    await StartAsync(cfg, asService: true).ConfigureAwait(false);
                }
                else
                {
                    ApplyIpSetMode(cfg.IpSetMode);
                }
            }
        }

        results.Sort((a, b) => b.Score.CompareTo(a.Score));
        return (results, bestPreset);
    }

    public int GenerateFlowsealBatchFiles(CliConfig cfg)
    {
        CliPaths.EnsureRuntimeEnvironment();
        Dictionary<string, string> strategies = LoadStrategies();
        (string ytOpts, string ytProf) = ResolveYoutubeWsVars(cfg.YoutubeWsMode);

        foreach (string existingBat in Directory.GetFiles(CliPaths.StrategiesDir, "*.bat"))
        {
            string fileName = Path.GetFileName(existingBat);
            if (fileName.Contains('(') || fileName.Contains(')'))
            {
                try { File.Delete(existingBat); } catch { }
            }
        }

        int count = 0;
        foreach ((string name, string rawArgs) in strategies)
        {
            string cleanName = CliConfig.NormalizeStrategyName(name);
            string fileSafe = CliConfig.StripStrategyParens(cleanName);
            string safeFileName = string.Join("_", fileSafe.Split(Path.GetInvalidFileNameChars())) + ".bat";
            string outPath = Path.Combine(CliPaths.StrategiesDir, safeFileName);
            bool isV2 = IsV2Strategy(rawArgs);
            string exeName = isV2 ? "winws2.exe" : "winws.exe";

            string expandedArgs = ExpandStrategyCommand(
                rawArgs,
                cfg.GameFilterMode,
                ytOpts,
                ytProf,
                "%~dp0..\\bin\\",
                "%~dp0..\\lists\\",
                "%~dp0..\\lua\\",
                vpnExcludePath: null,
                isV2);

            string launchArgs = isV2 ? $"--chdir {expandedArgs}" : expandedArgs;

            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("setlocal EnableExtensions");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine($"title Zapret FK :: {cleanName}");
            sb.AppendLine($":: Отдельный ручной запуск стратегии {cleanName} (можно запускать без главного меню)");
            sb.AppendLine("net session >nul 2>&1");
            sb.AppendLine("if %errorlevel% neq 0 (");
            sb.AppendLine("    set \"ELEVATE_TARGET=%~f0\"");
            sb.AppendLine("    powershell -NoProfile -Command \"Start-Process -FilePath $env:ELEVATE_TARGET -Verb RunAs\"");
            sb.AppendLine("    exit /b 0");
            sb.AppendLine(")");
            sb.AppendLine($"echo Starting {exeName}: {cleanName}...");
            sb.AppendLine($"start \"zapret: {cleanName}\" /min \"%~dp0..\\bin\\{exeName}\" {launchArgs}");
            sb.AppendLine("exit /b 0");

            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            count++;
        }
        return count;
    }

    private static string ReadInstalledServiceStrategy()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(ServiceRegistrySubKey);
            string raw = key?.GetValue("zapret-discord-youtube")?.ToString()?.Trim() ?? string.Empty;
            return string.IsNullOrEmpty(raw) ? string.Empty : CliConfig.NormalizeStrategyName(raw);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static (bool VpnActive, string VpnReason, bool WarpActive) DetectVpnConflict()
    {
        try
        {
            bool builtInAwgRunning = WindowsServiceHelper.QueryService(WarpManager.AmneziaServiceName).IsActive;
            bool builtInUsqueRunning = WindowsServiceHelper.QueryService(WarpManager.UsqueServiceName).IsActive;
            bool warpActive = builtInAwgRunning || builtInUsqueRunning;
            string? activeDpiConflict = null;
            string? activeTunnelProc = null;
            string? matchedProxyClientLabel = null;

            Process[] allProcs = Process.GetProcesses();
            try
            {
                foreach (Process p in allProcs)
                {
                    string pn = p.ProcessName;
                    if (WarpProcessNames.Contains(pn, StringComparer.OrdinalIgnoreCase))
                    {
                        warpActive = true;
                        continue;
                    }

                    if (builtInAwgRunning &&
                        (pn.Equals("amneziawg", StringComparison.OrdinalIgnoreCase) ||
                         pn.Contains(WarpManager.AmneziaTunnelName, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    if (builtInUsqueRunning &&
                        pn.Contains("usque", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (ActiveDpiConflictProcessNames.Contains(pn, StringComparer.OrdinalIgnoreCase))
                    {
                        activeDpiConflict ??= pn;
                    }
                    else if (pn.StartsWith("WireGuardTunnel$", StringComparison.OrdinalIgnoreCase))
                    {
                        activeTunnelProc ??= "WireGuard";
                    }
                    else if (pn.StartsWith("AmneziaWGTunnel$", StringComparison.OrdinalIgnoreCase))
                    {
                        activeTunnelProc ??= "Amnezia VPN";
                    }
                    else if (matchedProxyClientLabel == null)
                    {
                        foreach (var (prefix, label) in ProxyVpnClientProcesses)
                        {
                            if (pn.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            {
                                matchedProxyClientLabel = label;
                                break;
                            }
                        }
                    }
                }
            }
            finally
            {
                foreach (Process p in allProcs) p.Dispose();
            }

            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                string combinedName = $"{nic.Name} {nic.Description}";
                if (NonVpnVirtualAdapterRegex.IsMatch(combinedName) || !TunnelAdapterRegex.IsMatch(combinedName))
                {
                    continue;
                }

                bool hasRealIp = nic.GetIPProperties().UnicastAddresses.Any(u =>
                {
                    if (IPAddress.IsLoopback(u.Address)) return false;
                    string ipStr = u.Address.ToString();
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        return !ipStr.StartsWith("169.254.", StringComparison.Ordinal);
                    }
                    if (u.Address.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        return !ipStr.StartsWith("fe80:", StringComparison.OrdinalIgnoreCase);
                    }
                    return false;
                });

                if (!hasRealIp)
                {
                    continue;
                }

                bool isBuiltInAwgNic = builtInAwgRunning &&
                    (nic.Name.Contains(WarpManager.AmneziaTunnelName, StringComparison.OrdinalIgnoreCase) ||
                     combinedName.Contains(WarpManager.AmneziaTunnelName, StringComparison.OrdinalIgnoreCase));
                bool isBuiltInUsqueNic = builtInUsqueRunning &&
                    (combinedName.Contains("wintun", StringComparison.OrdinalIgnoreCase) ||
                     combinedName.Contains("usque", StringComparison.OrdinalIgnoreCase) ||
                     combinedName.Contains("ZapretFK", StringComparison.OrdinalIgnoreCase));
                bool isExternalWarpNic = combinedName.Contains("warp", StringComparison.OrdinalIgnoreCase) ||
                    combinedName.Contains("Cloudflare", StringComparison.OrdinalIgnoreCase);

                if (isBuiltInAwgNic || isBuiltInUsqueNic || isExternalWarpNic)
                {
                    warpActive = true;
                    continue;
                }

                return (true, ClassifyVpnAdapterLabel(combinedName, nic.Name), warpActive);
            }

            if (!string.IsNullOrEmpty(activeTunnelProc))
            {
                return (true, activeTunnelProc, warpActive);
            }

            if (!string.IsNullOrEmpty(activeDpiConflict))
            {
                return (true, activeDpiConflict, warpActive);
            }

            if (IsSystemProxyActive())
            {
                return (true, matchedProxyClientLabel ?? "System Proxy", warpActive);
            }

            return (false, string.Empty, warpActive);
        }
        catch
        {
        }
        return (false, string.Empty, false);
    }

    private static bool IsSystemProxyActive()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key == null) return false;
            object? enabledObj = key.GetValue("ProxyEnable");
            int enabled = enabledObj is int i ? i : (int.TryParse(enabledObj?.ToString(), out int parsed) ? parsed : 0);
            if (enabled == 0) return false;
            string server = key.GetValue("ProxyServer")?.ToString()?.Trim() ?? string.Empty;
            return !string.IsNullOrEmpty(server);
        }
        catch
        {
            return false;
        }
    }

    private static string ClassifyVpnAdapterLabel(string combinedName, string adapterName)
    {
        if (combinedName.Contains("happ", StringComparison.OrdinalIgnoreCase)) return "Happ VPN";
        if (combinedName.Contains("wireguard", StringComparison.OrdinalIgnoreCase)) return "WireGuard";
        if (combinedName.Contains("tailscale", StringComparison.OrdinalIgnoreCase)) return "Tailscale";
        if (combinedName.Contains("amnezia", StringComparison.OrdinalIgnoreCase)) return "Amnezia VPN";
        if (combinedName.Contains("warp", StringComparison.OrdinalIgnoreCase)) return "Cloudflare WARP";
        if (combinedName.Contains("outline", StringComparison.OrdinalIgnoreCase)) return "Outline VPN";
        if (combinedName.Contains("sockstunnel", StringComparison.OrdinalIgnoreCase)) return "SocksTunnel";
        if (combinedName.Contains("tap", StringComparison.OrdinalIgnoreCase)) return "OpenVPN / TAP";
        if (combinedName.Contains("wintun", StringComparison.OrdinalIgnoreCase)) return "Wintun Tunnel";
        if (combinedName.Contains("nord", StringComparison.OrdinalIgnoreCase)) return "NordVPN";
        if (combinedName.Contains("proton", StringComparison.OrdinalIgnoreCase)) return "Proton VPN";
        if (combinedName.Contains("mullvad", StringComparison.OrdinalIgnoreCase)) return "Mullvad";
        if (combinedName.Contains("xray", StringComparison.OrdinalIgnoreCase)) return "Xray VPN";
        if (combinedName.Contains("clash", StringComparison.OrdinalIgnoreCase)) return "Clash";
        if (combinedName.Contains("sing-box", StringComparison.OrdinalIgnoreCase)) return "Sing-box";
        return string.IsNullOrWhiteSpace(adapterName) ? "VPN Туннель" : adapterName;
    }

    public static List<string> ParseCommandLine(string cmdLine)
    {
        var args = new List<string>();
        var cur = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < cmdLine.Length; i++)
        {
            char c = cmdLine[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (cur.Length > 0)
                {
                    args.Add(cur.ToString());
                    cur.Clear();
                }
            }
            else
            {
                cur.Append(c);
            }
        }
        if (cur.Length > 0) args.Add(cur.ToString());
        return args;
    }

    private static string FormatArgsForWin32Service(List<string> args)
    {
        return string.Join(" ", args.Select(a =>
            (a.Contains(' ') || a.Contains('\t')) ? $"\"{a}\"" : a));
    }

    private static string NormalizePathSafe(string path)
    {
        try { return Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\'); }
        catch { return path.Trim().Trim('"').TrimEnd('\\'); }
    }

    private static string? ExtractExePathFromImagePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return null;
        string s = imagePath.Trim();
        if (s.StartsWith("\\??\\", StringComparison.Ordinal)) s = s[4..];
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            return end > 1 ? s[1..end] : null;
        }
        int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeIdx > 0 ? s[..(exeIdx + 4)] : null;
    }

    private static string? TryGetProcessExecutablePath(Process proc)
    {
        try { return proc.MainModule?.FileName; }
        catch { }

        const uint ProcessQueryLimitedInformation = 0x1000;
        IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, proc.Id);
        if (hProc == IntPtr.Zero) return null;

        try
        {
            var sb = new StringBuilder(512);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(hProc, 0, sb, ref size) ? sb.ToString() : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);

    public void Dispose()
    {
        try
        {
            if (_isTransientChild && _child != null && !_child.HasExited)
            {
                _child.Kill(true);
            }
            _child?.Dispose();
            _child = null;
        }
        catch
        {
        }
    }
}

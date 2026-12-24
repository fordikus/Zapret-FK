using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZapretFK.Cli.Core;

public enum DefenderExclusionState
{
    Unknown = 0,
    Included = 1,
    NotIncluded = 2,
    DefenderDisabled = 3
}

public readonly record struct EnvironmentHealthReport(
    bool BfeRunning,
    bool HasWinwsEngine,
    bool HasWinDivertDll,
    bool HasWinDivertSys,
    bool HasCygwinDll,
    string? MissingCoreFile,
    bool IsAsciiPath,
    DefenderExclusionState DefenderExclusion);

public readonly record struct TcpGlobalState(
    bool TimestampsEnabled,
    bool RscEnabled,
    bool AutoTuningDisabled);

/// <summary>
/// Headless Windows network compatibility service:
/// manages TCP Timestamps and Windows 11 NIC LSO/RSC optimization for WinDivert.
/// </summary>
public static class SystemNetworkService
{
    private const string NicClassRegPath =
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    private const string MultimediaProfileRegPath =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";

    public static async Task<TcpGlobalState> ReadTcpGlobalStateAsync(CancellationToken ct = default)
    {
        CmdResult res = await ProcessHelper.RunHiddenAsync(
            "cmd.exe",
            "/c chcp 437 >nul && netsh interface tcp show global",
            3000,
            Encoding.UTF8,
            ct).ConfigureAwait(false);

        string text = res.StdOut;
        if (string.IsNullOrWhiteSpace(text))
        {
            return new TcpGlobalState(TimestampsEnabled: true, RscEnabled: false, AutoTuningDisabled: false);
        }

        bool timestampsEnabled = true;
        bool rscEnabled = false;
        bool autoTuningDisabled = false;

        foreach (string rawLine in text.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Contains("1323", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Timestamps", StringComparison.OrdinalIgnoreCase))
            {
                timestampsEnabled = !IsDisabledValue(line);
            }
            else if (line.Contains("Coalescing", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("объединен", StringComparison.OrdinalIgnoreCase))
            {
                rscEnabled = IsEnabledValue(line);
            }
            else if (line.Contains("Auto-Tuning", StringComparison.OrdinalIgnoreCase) ||
                     line.Contains("автонастр", StringComparison.OrdinalIgnoreCase))
            {
                autoTuningDisabled = IsDisabledValue(line);
            }
        }

        return new TcpGlobalState(timestampsEnabled, rscEnabled, autoTuningDisabled);
    }

    public static async Task EnsureTcpTimestampsAsync(Action<string, LogLevel>? log = null, CancellationToken ct = default)
    {
        try
        {
            TcpGlobalState tcp = await ReadTcpGlobalStateAsync(ct).ConfigureAwait(false);
            if (tcp.TimestampsEnabled && !tcp.AutoTuningDisabled)
            {
                return;
            }

            if (!tcp.TimestampsEnabled)
            {
                bool ok = await RunNetshOrElevateAsync("interface tcp set global timestamps=enabled").ConfigureAwait(false);
                if (ok)
                {
                    log?.Invoke("TCP Timestamps включены", LogLevel.Info);
                }
            }

            if (tcp.AutoTuningDisabled)
            {
                await RunNetshOrElevateAsync("interface tcp set global autotuninglevel=normal").ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    public static async Task<bool> IsWinDivertNetworkOptimizationActiveAsync()
    {
        try
        {
            TcpGlobalState tcp = await ReadTcpGlobalStateAsync().ConfigureAwait(false);
            if (tcp.RscEnabled || !tcp.TimestampsEnabled)
            {
                return false;
            }

            using RegistryKey? mmKey = Registry.LocalMachine.OpenSubKey(MultimediaProfileRegPath);
            object? throttle = mmKey?.GetValue("NetworkThrottlingIndex");
            bool throttlingDisabled = throttle is int i && unchecked((uint)i) == uint.MaxValue;
            if (!throttlingDisabled)
            {
                return false;
            }

            return !AnyActivePhysicalNicHasLsoEnabled();
        }
        catch
        {
            return false;
        }
    }

    public static bool AnyActivePhysicalNicHasLsoEnabled()
    {
        try
        {
            var activeGuids = new HashSet<string>(
                NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .Select(n => n.Id),
                StringComparer.OrdinalIgnoreCase);

            if (activeGuids.Count == 0) return false;

            using RegistryKey? classKey = Registry.LocalMachine.OpenSubKey(NicClassRegPath);
            if (classKey == null) return false;

            foreach (string subName in classKey.GetSubKeyNames())
            {
                using RegistryKey? nicKey = classKey.OpenSubKey(subName);
                string? cfgId = nicKey?.GetValue("NetCfgInstanceId")?.ToString();
                if (string.IsNullOrEmpty(cfgId) || !activeGuids.Contains(cfgId))
                {
                    continue;
                }

                string? lsoV4 = nicKey?.GetValue("*LsoV2IPv4")?.ToString();
                string? lsoV6 = nicKey?.GetValue("*LsoV2IPv6")?.ToString();
                if (lsoV4 == "1" || lsoV6 == "1")
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    public static async Task<bool> ApplyWinDivertNetworkOptimizationAsync(bool enable, Action<string, LogLevel>? log = null)
    {
        try
        {
            string lsoState = enable ? "Disabled" : "Enabled";
            string rscGlobal = enable ? "disabled" : "enabled";
            string lsoReg = enable ? "0" : "1";
            string throttleReg = enable ? "4294967295" : "10";
            string respReg = enable ? "0" : "20";

            string psCommands =
                $"$adapters = Get-NetAdapter | Where-Object {{ -not $_.Virtual -and $_.Status -eq 'Up' }}; " +
                $"foreach ($a in $adapters) {{ " +
                $"Set-NetAdapterLso -Name $a.Name -IPv4State {lsoState} -IPv6State {lsoState} -ErrorAction SilentlyContinue; " +
                $"Set-NetAdapterRsc -Name $a.Name -IPv4State {lsoState} -IPv6State {lsoState} -ErrorAction SilentlyContinue; " +
                $"Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*LsoV2IPv4' -RegistryValue {lsoReg} -ErrorAction SilentlyContinue; " +
                $"Set-NetAdapterAdvancedProperty -Name $a.Name -RegistryKeyword '*LsoV2IPv6' -RegistryValue {lsoReg} -ErrorAction SilentlyContinue " +
                $"}}";

            string encodedPs = Convert.ToBase64String(Encoding.Unicode.GetBytes(psCommands));

            string batchCmd = enable
                ? $"netsh int tcp set global autotuninglevel=normal >nul && " +
                  $"netsh int tcp set global timestamps=enabled >nul && " +
                  $"netsh int tcp set global rsc=disabled >nul && " +
                  $"netsh int tcp set global hystart=enabled >nul && " +
                  $"netsh int tcp set global prr=enabled >nul && " +
                  $"netsh int tcp set global fastopen=enabled >nul && " +
                  $"netsh int tcp set global fastopenfallback=enabled >nul && " +
                  $"reg add \"HKLM\\{MultimediaProfileRegPath}\" /v NetworkThrottlingIndex /t REG_DWORD /d {throttleReg} /f >nul && " +
                  $"reg add \"HKLM\\{MultimediaProfileRegPath}\" /v SystemResponsiveness /t REG_DWORD /d {respReg} /f >nul && " +
                  $"powershell -NoProfile -ExecutionPolicy Bypass -EncodedCommand {encodedPs} && " +
                  $"ipconfig /flushdns >nul"
                : $"netsh int tcp set global rsc={rscGlobal} >nul && " +
                  $"reg add \"HKLM\\{MultimediaProfileRegPath}\" /v NetworkThrottlingIndex /t REG_DWORD /d {throttleReg} /f >nul && " +
                  $"reg add \"HKLM\\{MultimediaProfileRegPath}\" /v SystemResponsiveness /t REG_DWORD /d {respReg} /f >nul && " +
                  $"powershell -NoProfile -ExecutionPolicy Bypass -EncodedCommand {encodedPs} && " +
                  $"ipconfig /flushdns >nul";

            bool ok;
            if (ProcessHelper.IsAdministrator())
            {
                CmdResult res = await ProcessHelper.RunHiddenAsync("cmd.exe", $"/c {batchCmd}", 15000).ConfigureAwait(false);
                ok = res.Ok;
            }
            else
            {
                ok = await ProcessHelper.RunElevatedAsync("cmd.exe", $"/c {batchCmd}", 18000).ConfigureAwait(false);
            }

            if (ok)
            {
                log?.Invoke(
                    enable
                        ? "Фикс сети Win11 включён"
                        : "Фикс сети Win11 отключён",
                    enable ? LogLevel.Success : LogLevel.Info);
            }
            else
            {
                log?.Invoke("Нет прав для настройки LSO/RSC", LogLevel.Warning);
            }

            return ok;
        }
        catch (Exception ex)
        {
            log?.Invoke($"Ошибка настройки сети WinDivert: {ex.Message}", LogLevel.Warning);
            return false;
        }
    }

    public static bool IsAsciiPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        foreach (char ch in path)
        {
            if (ch >= 128) return false;
        }
        return true;
    }

    public static bool IsPathCoveredByExclusions(string targetPath, IEnumerable<string>? exclusions)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || exclusions == null) return false;
        string normTarget = Path.GetFullPath(targetPath).TrimEnd('\\', '/');
        foreach (string raw in exclusions)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                string normExcl = Path.GetFullPath(raw.Trim().Trim('"')).TrimEnd('\\', '/');
                if (string.Equals(normTarget, normExcl, StringComparison.OrdinalIgnoreCase) ||
                    normTarget.StartsWith(normExcl + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
            }
        }
        return false;
    }

    private static DefenderExclusionState? _cachedDefenderExclusionState;
    public static DefenderExclusionState? CachedDefenderExclusionState => _cachedDefenderExclusionState;

    public static async Task<DefenderExclusionState> GetDefenderExclusionStateAsync(
        string? folderPath = null,
        CancellationToken ct = default,
        bool forceRefresh = false)
    {
        bool isDefaultRoot = string.IsNullOrWhiteSpace(folderPath) ||
                             string.Equals(Path.GetFullPath(folderPath), Path.GetFullPath(CliPaths.RootDir), StringComparison.OrdinalIgnoreCase);
        if (!forceRefresh && isDefaultRoot && _cachedDefenderExclusionState.HasValue)
        {
            return _cachedDefenderExclusionState.Value;
        }

        try
        {
            WinServiceState wdSvc = WindowsServiceHelper.QueryService("WinDefend");
            if (!wdSvc.Installed || !wdSvc.Running)
            {
                if (isDefaultRoot) _cachedDefenderExclusionState = DefenderExclusionState.DefenderDisabled;
                return DefenderExclusionState.DefenderDisabled;
            }

            string target = folderPath ?? CliPaths.RootDir;

            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Exclusions\Paths", writable: false);
                if (key != null)
                {
                    string[] regPaths = key.GetValueNames();
                    if (IsPathCoveredByExclusions(target, regPaths))
                    {
                        if (isDefaultRoot) _cachedDefenderExclusionState = DefenderExclusionState.Included;
                        return DefenderExclusionState.Included;
                    }
                }
            }
            catch
            {
            }

            const string script = "try { (Get-MpPreference).ExclusionPath | ForEach-Object { $_ } } catch { exit 2 }";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            CmdResult res = await ProcessHelper.RunHiddenAsync(
                "powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                4000,
                Encoding.UTF8,
                ct).ConfigureAwait(false);
            if (!res.Ok)
            {
                if (isDefaultRoot) _cachedDefenderExclusionState = DefenderExclusionState.Unknown;
                return DefenderExclusionState.Unknown;
            }

            string[] paths = res.StdOut.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries);
            DefenderExclusionState result = IsPathCoveredByExclusions(target, paths)
                ? DefenderExclusionState.Included
                : DefenderExclusionState.NotIncluded;
            if (isDefaultRoot) _cachedDefenderExclusionState = result;
            return result;
        }
        catch
        {
            if (isDefaultRoot) _cachedDefenderExclusionState = DefenderExclusionState.Unknown;
            return DefenderExclusionState.Unknown;
        }
    }

    public static async Task<EnvironmentHealthReport> InspectEnvironmentAsync(
        bool checkDefender = true,
        CancellationToken ct = default)
    {
        bool bfeRunning = WindowsServiceHelper.QueryService("BFE").Running;
        bool hasWinws = CliPaths.HasAnyWinwsEngine;
        bool hasDivertDll = File.Exists(Path.Combine(CliPaths.BinDir, "WinDivert.dll"));
        bool hasDivertSys = File.Exists(Path.Combine(CliPaths.BinDir, "WinDivert64.sys"));
        bool hasCygwin = File.Exists(Path.Combine(CliPaths.BinDir, "cygwin1.dll"));

        string? missingCore = !hasWinws ? "winws2.exe"
            : !hasDivertSys ? "WinDivert64.sys"
            : !hasDivertDll ? "WinDivert.dll"
            : !hasCygwin ? "cygwin1.dll"
            : null;

        bool isAscii = IsAsciiPath(CliPaths.RootDir);
        DefenderExclusionState defender = checkDefender
            ? await GetDefenderExclusionStateAsync(CliPaths.RootDir, ct).ConfigureAwait(false)
            : DefenderExclusionState.Unknown;

        return new EnvironmentHealthReport(
            bfeRunning,
            hasWinws,
            hasDivertDll,
            hasDivertSys,
            hasCygwin,
            missingCore,
            isAscii,
            defender);
    }

    public static string? FormatBlockingReason(EnvironmentHealthReport env, bool en = false)
    {
        if (env.MissingCoreFile != null)
        {
            return en
                ? $"Missing bin\\{env.MissingCoreFile} (check antivirus: Kaspersky, Defender, etc.)"
                : $"Отсутствует bin\\{env.MissingCoreFile} (возможно, удалил антивирус — Kaspersky / Defender)";
        }

        if (!env.BfeRunning)
        {
            return en
                ? "Windows BFE service (Base Filtering Engine) is stopped — WinDivert cannot start"
                : "Служба BFE (Base Filtering Engine) отключена — WinDivert не сможет запуститься";
        }

        return null;
    }

    public static async Task<(bool Ok, string Message)> AddDefenderExclusionAsync(
        string? folderPath = null,
        Action<string, LogLevel>? log = null,
        bool en = false)
    {
        try
        {
            string target = Path.GetFullPath(folderPath ?? CliPaths.RootDir);
            WinServiceState wdSvc = WindowsServiceHelper.QueryService("WinDefend");
            if (!wdSvc.Installed || !wdSvc.Running)
            {
                string offMsg = en
                    ? "Windows Defender service is inactive."
                    : "Служба Windows Defender не активна.";
                log?.Invoke(offMsg, LogLevel.Info);
                return (false, offMsg);
            }

            string escaped = target.Replace("'", "''");
            string script = $"Add-MpPreference -ExclusionPath '{escaped}'";
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            string psArgs = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}";

            bool ok;
            if (ProcessHelper.IsAdministrator())
            {
                CmdResult res = await ProcessHelper.RunHiddenAsync("powershell.exe", psArgs, 8000).ConfigureAwait(false);
                ok = res.Ok;
            }
            else
            {
                ok = await ProcessHelper.RunElevatedAsync("powershell.exe", psArgs, 12000).ConfigureAwait(false);
            }

            if (ok)
            {
                if (string.Equals(target, Path.GetFullPath(CliPaths.RootDir), StringComparison.OrdinalIgnoreCase))
                {
                    _cachedDefenderExclusionState = DefenderExclusionState.Included;
                }
                string okMsg = en
                    ? "Folder added to Windows Defender exclusions."
                    : "Папка добавлена в исключения Windows Defender.";
                log?.Invoke(okMsg, LogLevel.Success);
                return (true, okMsg);
            }

            string errMsg = en
                ? "Failed to add Defender exclusion (Tamper Protection or rights)."
                : "Не удалось добавить в исключения Defender (права или защита от подделки).";
            log?.Invoke(errMsg, LogLevel.Warning);
            return (false, errMsg);
        }
        catch (Exception ex)
        {
            string msg = ex.Message;
            log?.Invoke(msg, LogLevel.Warning);
            return (false, msg);
        }
    }

    public static string BuildRestartAdapterScript(string adapterName)
    {
        string safe = DnsService.SanitizeAdapterName(adapterName).Replace("'", "''");
        return string.Join("; ",
            $"$name = '{safe}'",
            "$ok = $false",
            "try { Restart-NetAdapter -Name $name -Confirm:$false -ErrorAction Stop; $ok = $true } catch { try { Disable-NetAdapter -Name $name -Confirm:$false -ErrorAction Stop; Start-Sleep -Milliseconds 1200; Enable-NetAdapter -Name $name -Confirm:$false -ErrorAction Stop; $ok = $true } catch {} }",
            "if (-not $ok) { netsh interface set interface name=\"$name\" admin=disabled | Out-Null; Start-Sleep -Milliseconds 1200; netsh interface set interface name=\"$name\" admin=enabled | Out-Null }",
            "ipconfig /flushdns | Out-Null");
    }

    public static async Task<(bool Ok, string AdapterName, string Message)> RestartPrimaryNetworkAdapterAsync(
        string? adapterName = null,
        Action<string, LogLevel>? log = null,
        bool en = false,
        CancellationToken ct = default)
    {
        string targetAdapter = DnsService.SanitizeAdapterName(
            string.IsNullOrWhiteSpace(adapterName) ? DnsService.DetectPrimaryAdapterName() : adapterName);

        try
        {
            string script = BuildRestartAdapterScript(targetAdapter);
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            string psArgs = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}";

            bool ok;
            if (ProcessHelper.IsAdministrator())
            {
                CmdResult res = await ProcessHelper.RunHiddenAsync("powershell.exe", psArgs, 15000, ct: ct).ConfigureAwait(false);
                ok = res.Ok;
            }
            else
            {
                ok = await ProcessHelper.RunElevatedAsync("powershell.exe", psArgs, 18000).ConfigureAwait(false);
            }

            if (!ok)
            {
                string failMsg = en
                    ? $"Failed to restart adapter ({targetAdapter})."
                    : $"Не удалось перезагрузить адаптер ({targetAdapter}).";
                log?.Invoke(failMsg, LogLevel.Error);
                return (false, targetAdapter, failMsg);
            }

            for (int i = 0; i < 12; i++)
            {
                ct.ThrowIfCancellationRequested();
                bool isUp = NetworkInterface.GetAllNetworkInterfaces()
                    .Any(n => string.Equals(n.Name, targetAdapter, StringComparison.OrdinalIgnoreCase) &&
                              n.OperationalStatus == OperationalStatus.Up);
                if (isUp) break;
                await Task.Delay(350, ct).ConfigureAwait(false);
            }

            await DnsService.FlushDnsAsync().ConfigureAwait(false);
            string okMsg = en
                ? $"Network adapter restarted ({targetAdapter})."
                : $"Интернет-адаптер перезагружен ({targetAdapter}).";
            log?.Invoke(okMsg, LogLevel.Success);
            return (true, targetAdapter, okMsg);
        }
        catch (Exception ex)
        {
            string errMsg = en
                ? $"Adapter restart error: {ex.Message}"
                : $"Ошибка перезагрузки адаптера: {ex.Message}";
            log?.Invoke(errMsg, LogLevel.Warning);
            return (false, targetAdapter, errMsg);
        }
    }

    private static async Task<bool> RunNetshOrElevateAsync(string netshArgs)
    {
        if (ProcessHelper.IsAdministrator())
        {
            CmdResult r = await ProcessHelper.RunHiddenAsync("netsh.exe", netshArgs, 3500).ConfigureAwait(false);
            return r.Ok;
        }

        return await ProcessHelper.RunElevatedAsync("netsh.exe", netshArgs, 10000).ConfigureAwait(false);
    }

    private static bool IsDisabledValue(string line) =>
        line.Contains("disabled", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("отключ", StringComparison.OrdinalIgnoreCase);

    private static bool IsEnabledValue(string line) =>
        line.Contains("enabled", StringComparison.OrdinalIgnoreCase) ||
        line.Contains("включ", StringComparison.OrdinalIgnoreCase);
}

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ZapretFK.Cli.Core;

public sealed record TgProxyServiceStatus(
    bool ServiceInstalled,
    bool ServiceRunning,
    bool AutoStartEnabled,
    bool PortListening,
    int OwnerPid,
    string? OwnerName,
    string Host,
    int Port,
    string TgLink);

/// <summary>
/// Manages the background Windows service for the built-in Telegram MTProto proxy.
/// Runs headless in Session 0 with no tray icon and no visible console window.
/// </summary>
public sealed class TgProxyManager
{
    public const string ServiceName = "ZapretFK_TgProxy";
    public const string DisplayName = "Zapret FK Telegram Proxy";

    public Task<TgProxyServiceStatus> GetStatusAsync(CliConfig cfg, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        WinServiceState svc = WindowsServiceHelper.QueryService(ServiceName, readConfig: true);
        bool installed = svc.Installed;
        bool running = svc.Running || svc.StartPending;
        bool autoStart = installed ? svc.AutoStart : cfg.TgAutoStart;

        (int pid, string? owner) = TgWsProxyService.FindListeningTcpPortOwner(cfg.TgPort);
        bool listening = pid > 0;
        string link = cfg.BuildTgLink();

        return Task.FromResult(new TgProxyServiceStatus(
            ServiceInstalled: installed,
            ServiceRunning: running,
            AutoStartEnabled: autoStart,
            PortListening: listening,
            OwnerPid: pid,
            OwnerName: owner,
            Host: cfg.TgHost,
            Port: cfg.TgPort,
            TgLink: link));
    }

    public async Task<(bool Ok, string Message)> StartAsync(CliConfig cfg, CancellationToken ct = default)
    {
        if (!ProcessHelper.IsAdministrator())
        {
            return (false, "Требуются права администратора");
        }

        TgProxyServiceStatus before = await GetStatusAsync(cfg, ct).ConfigureAwait(false);
        if (before.ServiceRunning && before.PortListening)
        {
            return (true, $"Telegram Прокси уже работает ({cfg.TgHost}:{cfg.TgPort})");
        }

        string exePath = ResolveHostExePath();
        if (!File.Exists(exePath))
        {
            return (false, $"Не найден исполняемый файл службы: {exePath}");
        }

        string binaryCmd = $"\"{exePath}\" --tg-proxy-service";

        string? takenOverFrom = null;
        if (before.PortListening && !IsOwnProxyProcess(before.OwnerName))
        {
            (bool freed, string takeOverNote) = await TakeOverConflictingProxyAsync(
                before.OwnerPid,
                before.OwnerName,
                cfg.TgPort,
                ct).ConfigureAwait(false);

            if (!freed)
            {
                if (cfg.TgAutoStart)
                {
                    WindowsServiceHelper.EnsureRegistered(ServiceName, DisplayName, binaryCmd, autoStart: true);
                }
                return (false, takeOverNote);
            }

            takenOverFrom = takeOverNote;
        }

        if (before.ServiceRunning && !before.PortListening)
        {
            // Restart stale service instance so updated settings take effect immediately.
            await StopAsync(disableAutostart: false, ct).ConfigureAwait(false);
        }

        cfg.Save();

        (bool ok, string err) = WindowsServiceHelper.InstallOrUpdateAndStart(
            ServiceName,
            DisplayName,
            binaryCmd,
            cfg.TgAutoStart);

        if (!ok)
        {
            return (false, $"Не удалось запустить службу {ServiceName}: {err}");
        }

        for (int i = 0; i < 24; i++)
        {
            await Task.Delay(150, ct).ConfigureAwait(false);
            (bool _, bool running) = await QueryServiceStateAsync(ct).ConfigureAwait(false);
            (int pid, string? owner) = TgWsProxyService.FindListeningTcpPortOwner(cfg.TgPort);
            if (running && pid > 0)
            {
                string prefix = string.IsNullOrWhiteSpace(takenOverFrom)
                    ? string.Empty
                    : $"{takenOverFrom}; ";
                return (true, $"{prefix}Telegram Прокси запущен ({cfg.TgHost}:{cfg.TgPort})");
            }

            if (!running && i >= 6)
            {
                break;
            }
        }

        TgProxyServiceStatus after = await GetStatusAsync(cfg, ct).ConfigureAwait(false);
        if (after.ServiceRunning)
        {
            return (true, $"Telegram Прокси запускается ({cfg.TgPort})");
        }

        if (after.PortListening && !IsOwnProxyProcess(after.OwnerName))
        {
            return (false, $"Порт {cfg.TgPort} занят ({after.OwnerName})");
        }

        return (false, "Не удалось запустить Telegram Прокси");
    }

    public async Task<(bool Ok, string Message)> StopAsync(bool disableAutostart = false, CancellationToken ct = default)
    {
        if (!ProcessHelper.IsAdministrator())
        {
            return (false, "Требуются права администратора");
        }

        (bool installed, bool running) = await QueryServiceStateAsync(ct).ConfigureAwait(false);
        if (!installed)
        {
            return (true, "Telegram Прокси не установлен");
        }

        if (running)
        {
            await ProcessHelper.RunHiddenAsync("sc.exe", $"stop {ServiceName}", 10000, ct).ConfigureAwait(false);
            for (int i = 0; i < 25; i++)
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
                (bool _, bool stillRunning) = await QueryServiceStateAsync(ct).ConfigureAwait(false);
                if (!stillRunning)
                {
                    break;
                }
            }
        }

        if (disableAutostart)
        {
            WindowsServiceHelper.SetServiceAutoStart(ServiceName, autoStart: false);
        }

        (bool _, bool finalRunning) = await QueryServiceStateAsync(ct).ConfigureAwait(false);
        return finalRunning
            ? (false, "Не удалось остановить Telegram Прокси")
            : (true, "Telegram Прокси остановлен");
    }

    public async Task<(bool Ok, string Message)> SyncAutostartAsync(bool autoStart, CancellationToken ct = default)
    {
        (bool installed, bool _) = await QueryServiceStateAsync(ct).ConfigureAwait(false);
        if (!installed)
        {
            return (true, autoStart ? "Автозапуск ТГ Прокси вкл" : "Автозапуск ТГ Прокси выкл");
        }

        if (!ProcessHelper.IsAdministrator())
        {
            return (false, "Требуются права администратора");
        }

        (bool ok, string err) = WindowsServiceHelper.SetServiceAutoStart(ServiceName, autoStart);
        return ok
            ? (true, autoStart ? "Автозапуск ТГ Прокси вкл" : "Автозапуск ТГ Прокси выкл")
            : (false, $"Ошибка автозапуска: {err}");
    }

    public async Task<(bool Ok, string Message)> RestartIfRunningAsync(CliConfig cfg, CancellationToken ct = default)
    {
        (bool installed, bool running) = await QueryServiceStateAsync(ct).ConfigureAwait(false);
        cfg.Save();

        if (!running)
        {
            if (installed && ProcessHelper.IsAdministrator())
            {
                WindowsServiceHelper.SetServiceAutoStart(ServiceName, cfg.TgAutoStart);
            }
            return (true, "Настройки ТГ Прокси сохранены");
        }

        (bool stopped, string stopMsg) = await StopAsync(disableAutostart: false, ct).ConfigureAwait(false);
        if (!stopped)
        {
            return (false, stopMsg);
        }

        await Task.Delay(250, ct).ConfigureAwait(false);
        return await StartAsync(cfg, ct).ConfigureAwait(false);
    }

    private static string ResolveHostExePath()
    {
        string? procPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(procPath) &&
            procPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            !Path.GetFileName(procPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return procPath;
        }

        return Path.Combine(AppContext.BaseDirectory, "ZapretFK.exe");
    }

    public static bool IsOwnProxyProcess(string? ownerName)
    {
        if (string.IsNullOrWhiteSpace(ownerName))
        {
            return false;
        }

        return ownerName.Equals("ZapretFK", StringComparison.OrdinalIgnoreCase) ||
               ownerName.Equals("ZapretFK.Cli", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(bool Freed, string Note)> TakeOverConflictingProxyAsync(
        int pid,
        string? ownerName,
        int port,
        CancellationToken ct)
    {
        string ownerLabel = string.IsNullOrWhiteSpace(ownerName)
            ? $"PID {pid}"
            : $"{ownerName} (PID {pid})";

        string[] criticalSystem = ["System", "Idle", "svchost", "services", "lsass", "csrss", "wininit", "smss"];
        if (!string.IsNullOrWhiteSpace(ownerName) &&
            Array.Exists(criticalSystem, s => s.Equals(ownerName, StringComparison.OrdinalIgnoreCase)))
        {
            return (false, $"Порт {port} занят системным процессом {ownerLabel}.");
        }

        try
        {
            foreach (string knownSvc in new[] { "TgWsProxy", "tg-ws-proxy" })
            {
                await ProcessHelper.RunHiddenAsync("sc.exe", $"stop {knownSvc}", 2000, ct).ConfigureAwait(false);
            }

            if (pid > 0 && pid != Environment.ProcessId)
            {
                try
                {
                    using Process proc = Process.GetProcessById(pid);
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(1500);
                    }
                }
                catch
                {
                    await ProcessHelper.RunHiddenAsync("taskkill.exe", $"/F /PID {pid} /T", 2500, ct).ConfigureAwait(false);
                }
            }

            foreach (string legacyProc in new[] { "TgWsProxy", "tg-ws-proxy" })
            {
                foreach (Process p in Process.GetProcessesByName(legacyProc))
                {
                    try
                    {
                        if (!p.HasExited)
                        {
                            p.Kill(entireProcessTree: true);
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }

            for (int i = 0; i < 16; i++)
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
                (int checkPid, _) = TgWsProxyService.FindListeningTcpPortOwner(port);
                if (checkPid <= 0)
                {
                    return (true, $"Перехвачен порт {port} у {ownerLabel}");
                }
            }
        }
        catch (Exception ex)
        {
            return (false, $"Не удалось освободить порт {port} ({ownerLabel}): {ex.Message}");
        }

        return (false, $"Порт {port} всё ещё занят процессом {ownerLabel}.");
    }

    private static Task<(bool Installed, bool Running)> QueryServiceStateAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        WinServiceState st = WindowsServiceHelper.QueryService(ServiceName);
        return Task.FromResult((st.Installed, st.IsActive));
    }
}

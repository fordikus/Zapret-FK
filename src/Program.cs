using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ZapretFK.Cli.Core;
using ZapretFK.Cli.Tui;

namespace ZapretFK.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && args[0].Trim().Equals("--tg-proxy-service", StringComparison.OrdinalIgnoreCase))
        {
            return RunTgProxyServiceHost();
        }
        if (args.Length > 0 && args[0].Trim().Equals("--warp-usque-service", StringComparison.OrdinalIgnoreCase))
        {
            return RunWarpUsqueServiceHost();
        }

        Ansi.InitConsole();
        Console.Title = $"ZapretFK {UpdatesService.CurrentAppVersion}";

        CliPaths.EnsureDirectories();
        CliConfig cfg = CliConfig.Load();
        using var engine = new ZapretEngine();
        var tgManager = new TgProxyManager();
        var warpManager = new WarpManager();

        if (args.Length > 0)
        {
            string cmd = args[0].Trim().ToLowerInvariant();
            switch (cmd)
            {
                case "--help":
                case "-h":
                    PrintHelp();
                    return 0;

                case "--gen-bats":
                {
                    int n = engine.GenerateFlowsealBatchFiles(cfg);
                    Console.WriteLine($"Generated {n} strategy .bat files in {CliPaths.StrategiesDir}");
                    return 0;
                }

                case "--status":
                {
                    ZapretStatus st = await engine.GetStatusAsync().ConfigureAwait(false);
                    TgProxyServiceStatus tg = await tgManager.GetStatusAsync(cfg).ConfigureAwait(false);
                    Console.WriteLine($"Root: {CliPaths.RootDir}");
                    Console.WriteLine($"Admin: {st.IsAdmin}");
                    Console.WriteLine($"WinwsExists: {st.WinwsExists}");
                    Console.WriteLine($"ServiceInstalled: {st.ServiceInstalled}");
                    Console.WriteLine($"ServiceRunning: {st.ServiceRunning}");
                    Console.WriteLine($"WinwsRunning: {st.WinwsRunning}");
                    Console.WriteLine($"WinDivertLoaded: {st.WinDivertLoaded}");
                    Console.WriteLine($"ActiveStrategy: {cfg.ActiveStrategy}");
                    Console.WriteLine($"StrategiesLoaded: {engine.GetStrategyNames().Count}");
                    Console.WriteLine($"TgProxyServiceInstalled: {tg.ServiceInstalled}");
                    Console.WriteLine($"TgProxyServiceRunning: {tg.ServiceRunning}");
                    Console.WriteLine($"TgProxyListening: {tg.PortListening} ({tg.Host}:{tg.Port})");
                    return 0;
                }

                case "--tg-start":
                {
                    cfg.TgEnabled = true;
                    cfg.Save();
                    (bool ok, string msg) = await tgManager.StartAsync(cfg).ConfigureAwait(false);
                    Console.WriteLine(msg);
                    return ok ? 0 : 1;
                }

                case "--tg-stop":
                {
                    cfg.TgEnabled = false;
                    cfg.Save();
                    (bool ok, string msg) = await tgManager.StopAsync(disableAutostart: false).ConfigureAwait(false);
                    Console.WriteLine(msg);
                    return ok ? 0 : 1;
                }

                case "--tg-status":
                {
                    TgProxyServiceStatus tg = await tgManager.GetStatusAsync(cfg).ConfigureAwait(false);
                    Console.WriteLine($"Service: {(tg.ServiceInstalled ? (tg.ServiceRunning ? "Running" : "Stopped") : "Not installed")}");
                    Console.WriteLine($"AutoStart: {tg.AutoStartEnabled}");
                    Console.WriteLine($"Endpoint: {tg.Host}:{tg.Port} (Listening={tg.PortListening})");
                    Console.WriteLine($"Link: {tg.TgLink}");
                    return 0;
                }

                case "--start":
                {
                    (bool ok, string msg) = await engine.StartAsync(cfg, asService: true, transient: false).ConfigureAwait(false);
                    Console.WriteLine(msg);
                    return ok ? 0 : 1;
                }

                case "--autostart":
                {
                    (bool ok, string msg) = await engine.StartAsync(cfg, asService: false, transient: false).ConfigureAwait(false);
                    Console.WriteLine(msg);
                    return ok ? 0 : 1;
                }

                case "--stop":
                {
                    (bool ok, string msg) = await engine.StopAsync(removeService: false).ConfigureAwait(false);
                    Console.WriteLine(msg);
                    return ok ? 0 : 1;
                }
            }
        }

        // Interactive TUI mode: request Administrator privileges when needed and run in the user's configured terminal
        if (!Console.IsInputRedirected && !Console.IsOutputRedirected)
        {
            if (!ProcessHelper.IsAdministrator())
            {
                if (ProcessHelper.RestartAsAdmin(args))
                {
                    return 0;
                }
            }
        }

        if (Directory.GetFiles(CliPaths.StrategiesDir, "*.bat").Length == 0)
        {
            engine.GenerateFlowsealBatchFiles(cfg);
        }

        ZapretStatus? initialStatus = null;
        _ = args;

        using var app = new MenuApp(cfg, engine, tgManager, initialStatus, warpManager);
        await app.RunAsync().ConfigureAwait(false);
        return 0;
    }

    private static int RunTgProxyServiceHost()
    {
        (bool ok, string hostErr) = WindowsServiceHelper.RunWindowsService(TgProxyManager.ServiceName, async ct =>
        {
            CliPaths.EnsureDirectories();
            CliConfig cfg = CliConfig.Load();
            using var svc = new TgWsProxyService();
            bool started = await svc.StartAsync(cfg.ToTgProxyConfig(), (_, _) => { }).ConfigureAwait(false);
            if (!started)
            {
                string err = svc.LastStartFailureReason ?? "Failed to start TgWsProxyService";
                try
                {
                    File.WriteAllText(
                        Path.Combine(CliPaths.RootDir, "tg-proxy-service.log"),
                        $"{DateTime.Now:O} Start failed: {err}{Environment.NewLine}");
                }
                catch { }
                throw new InvalidOperationException(err);
            }

            try
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                await svc.StopAsync().ConfigureAwait(false);
            }
        });

        if (!ok && !string.IsNullOrWhiteSpace(hostErr))
        {
            try
            {
                File.WriteAllText(
                    Path.Combine(CliPaths.RootDir, "tg-proxy-service.log"),
                    $"{DateTime.Now:O} Host failed: {hostErr}{Environment.NewLine}");
            }
            catch { }
        }

        return ok ? 0 : 1;
    }

    private static int RunWarpUsqueServiceHost()
    {
        string logPath = Path.Combine(CliPaths.WarpDataDir, "usque-service.log");
        (bool ok, string hostErr) = WindowsServiceHelper.RunWindowsService(
            WarpManager.UsqueServiceName,
            WarpManager.RunUsqueServiceLoopAsync);

        if (!ok && !string.IsNullOrWhiteSpace(hostErr))
        {
            try
            {
                CliPaths.EnsureWarpDirectories();
                File.WriteAllText(logPath, $"{DateTime.Now:O} Host failed: {hostErr}{Environment.NewLine}");
            }
            catch { }
        }

        return ok ? 0 : 1;
    }

    private static void PrintHelp()
    {
        Console.WriteLine($"ZapretFK {UpdatesService.CurrentAppVersion} — Менеджер обхода DPI (Flowseal + ZapretFK)");
        Console.WriteLine();
        Console.WriteLine("Использование:");
        Console.WriteLine("  ZapretFK.exe              Запуск интерактивного меню с заставкой");
        Console.WriteLine("  ZapretFK.exe --no-splash  Запуск сразу в меню без заставки");
        Console.WriteLine("  ZapretFK.exe --status     Показать статус служб и стратегий");
        Console.WriteLine("  ZapretFK.exe --gen-bats   Сгенерировать strategies/*.bat из JSON");
        Console.WriteLine("  ZapretFK.exe --start      Запустить winws.exe с текущей стратегией");
        Console.WriteLine("  ZapretFK.exe --stop       Остановить winws.exe и службу zapret");
        Console.WriteLine("  ZapretFK.exe --tg-start   Запустить фоновую службу Telegram Прокси");
        Console.WriteLine("  ZapretFK.exe --tg-stop    Остановить службу Telegram Прокси");
        Console.WriteLine("  ZapretFK.exe --tg-status  Показать статус Telegram Прокси");
    }
}

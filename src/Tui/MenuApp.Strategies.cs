using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ZapretFK.Cli.Core;

namespace ZapretFK.Cli.Tui;

public readonly record struct LiveDiagnosticsReport(
    EnvironmentHealthReport Env,
    ZapretStatus Zapret,
    WarpStatus Warp,
    TcpGlobalState Tcp,
    bool Win11Opt,
    StrategyEvaluationResult NetEval,
    ProtocolProbeResult TelegramProbe,
    ProtocolProbeResult CloudflareProbe,
    string ActiveStrategyDisplay);

public sealed partial class MenuApp
{
    private async Task PickStrategyScreenAsync()
    {
        List<string> names = _engine.GetStrategyNames();
        if (names.Count == 0)
        {
            Log(T("Файл data/flowseal-strategies.json пуст или не найден.", "File data/flowseal-strategies.json is empty or missing."), LogLevel.Error);
            return;
        }

        int selected = Math.Max(0, names.FindIndex(n => CliConfig.StrategyNamesEqual(n, _cfg.ActiveStrategy)));
        bool firstDraw = true;
        int prevStart = -1;
        int prevSelected = selected;

        while (true)
        {
            (int winW, int winH) = GetConsoleSize();
            int windowSize = Math.Min(names.Count, Math.Max(8, winH - 8));
            int start = Math.Max(0, Math.Min(selected - windowSize / 2, Math.Max(0, names.Count - windowSize)));
            int end = Math.Min(names.Count, start + windowSize);

            string FormatStrategyRow(int idx, bool isSel)
            {
                string disp = names[idx];
                string mark = CliConfig.StrategyNamesEqual(names[idx], _cfg.ActiveStrategy) ? $"  {Ansi.Ok}{Ansi.DotOn} {T("активна", "active")}{Ansi.Reset}" : "";
                string line;
                if (_cfg.UseArrowNavigation)
                {
                    line = isSel
                        ? $"  {Ansi.Accent}{Ansi.Bold}{Ansi.Arrow} {Ansi.Reset}{Ansi.Text}{Ansi.Bold}{disp}{Ansi.Reset}{mark}"
                        : $"    {Ansi.Text}{disp}{Ansi.Reset}{mark}";
                }
                else
                {
                    line = $"  {Ansi.Accent}{idx + 1,2}.{Ansi.Reset} {Ansi.Text}{disp}{Ansi.Reset}{mark}";
                }
                return Ansi.SupportsAnsi ? line + Ansi.ClearLine : line;
            }

            if (_cfg.UseArrowNavigation && !firstDraw && start == prevStart && !Console.IsOutputRedirected)
            {
                const int listStartRow = 5;
                if (Ansi.SupportsAnsi)
                {
                    Console.Write(
                        $"{Ansi.SyncStart}{Ansi.HideCursor}\x1b[{listStartRow + (prevSelected - start)};1H{FormatStrategyRow(prevSelected, false)}" +
                        $"\x1b[{listStartRow + (selected - start)};1H{FormatStrategyRow(selected, true)}\x1b[1;1H{Ansi.HideCursor}{Ansi.SyncEnd}");
                }
                else
                {
                    Ansi.WriteAtRow(listStartRow + (prevSelected - start), FormatStrategyRow(prevSelected, false));
                    Ansi.WriteAtRow(listStartRow + (selected - start), FormatStrategyRow(selected, true));
                }
            }
            else
            {
                var sb = new StringBuilder();
                sb.AppendLine(Ansi.ClearLine);
                sb.AppendLine($"  {Ansi.Text}{Ansi.Bold}{T("ВЫБОР СТРАТЕГИИ", "SELECT STRATEGY")}{Ansi.Reset}{Ansi.ClearLine}");
                sb.AppendLine($"  {Ansi.Line}{new string('─', Math.Min(74, Math.Max(10, winW - 4)))}{Ansi.Reset}{Ansi.ClearLine}");
                sb.AppendLine(Ansi.ClearLine);

                for (int i = start; i < end; i++)
                {
                    sb.AppendLine(FormatStrategyRow(i, i == selected));
                }

                sb.AppendLine(Ansi.ClearLine);
                string scrollInfo = (start > 0 || end < names.Count) ? $" ({start + 1}–{end})" : "";
                if (!_cfg.UseArrowNavigation)
                {
                    string stratFooter = $"{T("Номер стратегии", "Strategy no.")}{scrollInfo}: {Ansi.Accent}_{Ansi.Reset}   {T($"1-{names.Count} + Enter   Esc Назад", $"1-{names.Count} + Enter   Esc Back")}";
                    AppendFooter(sb, winW, stratFooter);
                }
                else
                {
                    string stratFooter = T("↑/↓ Выбор   Enter Применить   Esc Назад", "↑/↓ Select   Enter Apply   Esc Back") + scrollInfo;
                    AppendFooter(sb, winW, stratFooter);
                }

                Ansi.WriteFullFrame(sb.ToString(), firstDraw || !Ansi.SupportsAnsi);
                firstDraw = false;
            }

            prevStart = start;
            prevSelected = selected;

            string numBuf = string.Empty;
            int promptRow = 7 + (end - start);

            void UpdatePromptLine()
            {
                if (_cfg.UseArrowNavigation || Console.IsOutputRedirected) return;
                string shown = numBuf.Length > 0 ? $"{Ansi.Text}{Ansi.Bold}{numBuf}{Ansi.Reset}{Ansi.Accent}_{Ansi.Reset}" : $"{Ansi.Accent}_{Ansi.Reset}";
                string scrollInfo = (start > 0 || end < names.Count) ? $" ({start + 1}–{end})" : "";
                string text = $"  {Ansi.Text}{T("Номер стратегии", "Strategy no.")}{scrollInfo}: {shown}{Ansi.Text}   {T($"1-{names.Count} + Enter   Esc Назад", $"1-{names.Count} + Enter   Esc Back")}{Ansi.Reset}{Ansi.ClearLine}";
                Ansi.WriteAtRow(promptRow, Ansi.SupportsAnsi ? $"{text}\x1b[1;1H{Ansi.HideCursor}" : text);
            }

            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Escape) return;

                if (!_cfg.UseArrowNavigation)
                {
                    if (key.KeyChar is >= '0' and <= '9')
                    {
                        if (numBuf.Length == 0 && key.KeyChar == '0') return;
                        if (numBuf.Length < 3)
                        {
                            numBuf += key.KeyChar;
                            UpdatePromptLine();
                        }
                        continue;
                    }
                    if (key.Key == ConsoleKey.Backspace)
                    {
                        if (numBuf.Length > 0)
                        {
                            numBuf = numBuf[..^1];
                            UpdatePromptLine();
                        }
                        continue;
                    }
                    if (key.Key == ConsoleKey.UpArrow && (start > 0 || end < names.Count))
                    {
                        selected = Math.Max(0, start - 1);
                        break;
                    }
                    if (key.Key == ConsoleKey.DownArrow && (start > 0 || end < names.Count))
                    {
                        selected = Math.Min(names.Count - 1, end);
                        break;
                    }
                    if (key.Key == ConsoleKey.Enter)
                    {
                        if (int.TryParse(numBuf, out int picked) && picked >= 1 && picked <= names.Count)
                        {
                            selected = picked - 1;
                        }
                        else
                        {
                            numBuf = string.Empty;
                            UpdatePromptLine();
                            continue;
                        }
                    }
                    else
                    {
                        continue;
                    }
                }
                else
                {
                    if (key.Key == ConsoleKey.UpArrow) { selected = (selected - 1 + names.Count) % names.Count; break; }
                    if (key.Key == ConsoleKey.DownArrow) { selected = (selected + 1) % names.Count; break; }
                    if (key.Key != ConsoleKey.Enter) continue;
                }

                {
                    _cfg.ActiveStrategy = names[selected];
                    _cfg.Save();
                    _engine.GenerateFlowsealBatchFiles(_cfg);
                    string disp = CliConfig.FormatStrategyDisplayName(_cfg.ActiveStrategy);
                    Log($"{T("Стратегия", "Strategy")}: {disp}", LogLevel.Info);
                    ZapretStatus st = await _engine.GetStatusAsync().ConfigureAwait(false);
                    if (st.WinwsRunning || st.ServiceRunning)
                    {
                        (bool ok, string msg) = await _engine.StartAsync(_cfg, asService: true).ConfigureAwait(false);
                        if (ok) Log($"{T("Zapret запущен", "Zapret started")} ({disp})", LogLevel.Success);
                        else Log(msg, LogLevel.Error);
                    }
                    return;
                }
            }
        }
    }

    private async Task AutoBenchmarkScreenAsync()
    {
        int modeChoice = PickArrowMenu(
            T("АВТОПОДБОР И ДИАГНОСТИКА", "BENCHMARK & DIAGNOSTICS"),
            T("Выберите режим проверки", "Choose check mode"),
            () =>
            [
                FormatAlignedOption(T("Диагностика сейчас", "Live check now"), 19, T("2-3 сек", "2-3 sec"), Ansi.Ok, 9, T("Проверка системы и связи без перезапуска", "Check system & live connection without restart")),
                FormatAlignedOption(T("Быстрый подбор", "Quick test"), 19, T("~8 страт.", "~8 strats"), Ansi.Text, 9, T("Основные стратегии для Discord и YouTube", "Core strategies for Discord & YouTube")),
                FormatAlignedOption(T("Полный подбор", "Full test"), 19, T("все + DPI", "all + DPI"), Ansi.Text, 9, T("Все стратегии и тест DPI 16–20 КБ", "All strategies + DPI 16-20 KB suite"))
            ],
            0);

        if (modeChoice < 0) return;

        if (modeChoice == 0)
        {
            await RunLiveDiagnosticsScreenAsync().ConfigureAwait(false);
            return;
        }

        if (!ProcessHelper.IsAdministrator())
        {
            Log(T("Для автоподбора стратегий нужны права Администратора.", "Administrator privileges are required for auto-selection."), LogLevel.Warning);
            return;
        }

        List<string> allNames = _engine.GetStrategyNames();
        bool includeDpi = modeChoice == 2;
        IReadOnlyList<string> candidates = includeDpi
            ? allNames
            : ZapretEngine.QuickBenchmarkPresets
                .Select(p => allNames.FirstOrDefault(n => CliConfig.StrategyNamesEqual(n, p)))
                .Where(n => !string.IsNullOrEmpty(n))
                .Cast<string>()
                .ToList();
        if (candidates.Count == 0) candidates = allNames.Take(8).ToList();

        ZapretStatus before = await _engine.GetStatusAsync().ConfigureAwait(false);
        if (before.WarpActive || before.VpnActive)
        {
            Console.Write(Ansi.ClearScreen);
            Console.WriteLine();
            string reason = before.VpnActive ? before.VpnReason : "WARP";
            Console.WriteLine($"  {Ansi.Warn}{Ansi.Bold}{T("Обнаружен активный туннель / VPN", "Active tunnel / VPN detected")}: {reason}{Ansi.Reset}");
            Console.WriteLine($"  {Ansi.Muted}{T("При активном WARP или VPN трафик идёт через туннель в обход Zapret, и проверка покажет искажённые результаты.", "While WARP or VPN is active, traffic bypasses Zapret and tests may fail.")}{Ansi.Reset}");
            if (before.WarpActive && !before.VpnActive)
            {
                int vpnChoice = PickYesNo(
                    T("Отключить встроенный WARP перед проверкой стратегий?", "Disable built-in WARP before testing strategies?"),
                    T("Да, отключить и проверить", "Yes, disable and test"),
                    T("Нет, проверить с текущим подключением", "No, test with current connection"));
                if (vpnChoice == 0)
                {
                    Console.WriteLine($"\n  {Ansi.Muted}{T("Отключение WARP...", "Disabling WARP...")}{Ansi.Reset}");
                    await ZapretEngine.DisableVpnAsync().ConfigureAwait(false);
                    await Task.Delay(700).ConfigureAwait(false);
                    before = await _engine.GetStatusAsync().ConfigureAwait(false);
                }
            }
            else
            {
                int vpnChoice = PickYesNo(
                    T("Продолжить проверку с активным сторонним VPN (или выйдите по Esc и отключите вручную)?", "Continue test with external VPN active (or press Esc and disable manually)?"),
                    T("Продолжить проверку", "Continue test"),
                    T("Вернуться в меню", "Return to menu"));
                if (vpnChoice != 0)
                {
                    return;
                }
            }
        }

        bool wasRunning = before.ServiceRunning || before.WinwsRunning;

        Ansi.WriteFullFrame(string.Empty, fullClear: true);
        Console.WriteLine();
        Console.WriteLine($"  {Ansi.Text}{Ansi.Bold}{T("АВТОПОДБОР СТРАТЕГИЙ", "STRATEGY AUTO-SELECT")} · {(includeDpi ? T("Полный + DPI 16-20 КБ", "Full + DPI 16-20 KB") : T("Быстрый", "Quick"))}{Ansi.Reset}");
        Console.WriteLine($"  {Ansi.Muted}{T($"Проверка {candidates.Count} стратегий...", $"Testing {candidates.Count} strategies...")}{Ansi.Reset}");
        Console.WriteLine($"  {Ansi.Line}{new string('─', 64)}{Ansi.Reset}");
        Console.WriteLine();

        Log(T($"Автоподбор ({candidates.Count} страт.)...", $"Auto-select ({candidates.Count} strats)..."), LogLevel.Info);

        (List<StrategyBenchmarkRow> rows, string bestPreset) = await _engine.RunAutoSelectBenchmarkAsync(
            _cfg,
            candidates,
            includeDpi,
            wasRunning,
            status => Console.WriteLine($"  {Ansi.Accent}{Ansi.Bullet}{Ansi.Reset} {status}")).ConfigureAwait(false);

        Console.WriteLine();
        Console.WriteLine($"  {Ansi.Text}{Ansi.Bold}{T("Результаты:", "Results:")}{Ansi.Reset}");
        for (int i = 0; i < rows.Count; i++)
        {
            StrategyBenchmarkRow r = rows[i];
            int totalOk = r.DiscordOk + r.YouTubeOk;
            int totalMax = r.DiscordTotal + r.YouTubeTotal;
            string col = (totalOk == totalMax && r.Dpi16To20KbOk && !r.HasSslHijack)
                ? Ansi.Ok
                : (totalOk > 0 ? Ansi.Warn : Ansi.Err);
            string dpiTag = includeDpi ? (r.Dpi16To20KbOk ? "  DPI:OK" : T("  DPI:блок", "  DPI:block")) : string.Empty;
            string sslTag = r.HasSslHijack ? "  SSL!" : string.Empty;
            string tlsTag = r.Tls13Ok ? "  TLS1.3" : string.Empty;
            string msLabel = r.AvgMs > 0 ? $"{r.AvgMs,3} {T("мс", "ms")}" : "   —  ";
            string stratDisp = CliConfig.FormatStrategyDisplayName(r.Strategy);
            Console.WriteLine($"  {col}{i + 1,2}. {stratDisp,-24}  DC {r.DiscordOk}/{r.DiscordTotal} · YT {r.YouTubeOk}/{r.YouTubeTotal}{tlsTag}{dpiTag}{sslTag}  {msLabel}{Ansi.Reset}");
        }

        if (!Console.IsInputRedirected)
        {
            while (Console.KeyAvailable) Console.ReadKey(true);
        }

        if (rows.Count > 0 && (rows[0].DiscordOk + rows[0].YouTubeOk) > 0)
        {
            string bestDisp = CliConfig.FormatStrategyDisplayName(bestPreset);
            Log($"{T("Лучшая", "Best")}: {bestDisp} (DC {rows[0].DiscordOk}/{rows[0].DiscordTotal}, YT {rows[0].YouTubeOk}/{rows[0].YouTubeTotal})", LogLevel.Success);
            int choice = PickYesNo(T($"Применить лучшую ({bestDisp}) и запустить?", $"Apply best strategy ({bestDisp}) and start?"));
            if (choice == 0)
            {
                _cfg.ActiveStrategy = bestPreset;
                _cfg.Save();
                (bool ok, string msg) = await _engine.StartAsync(_cfg, asService: true).ConfigureAwait(false);
                Log(ok ? $"{T("Zapret запущен", "Zapret started")} ({bestDisp})" : msg, ok ? LogLevel.Success : LogLevel.Error);
            }
            return;
        }

        Log(T("Рабочая стратегия не найдена", "No working strategy found"), LogLevel.Error);

        Console.WriteLine($"\n  {Ansi.Muted}{T("Нажмите любую клавишу для возврата...", "Press any key to return...")}{Ansi.Reset}");
        Console.ReadKey(true);
    }

    private async Task RunLiveDiagnosticsScreenAsync()
    {
        (int winW, _) = GetConsoleSize();
        int divLen = Math.Min(68, Math.Max(32, winW - 6));

        var waitSb = new StringBuilder();
        waitSb.AppendLine(Ansi.ClearLine);
        waitSb.AppendLine($"  {Ansi.Text}{Ansi.Bold}{T("ДИАГНОСТИКА СИСТЕМЫ И СВЯЗИ", "SYSTEM & CONNECTION DIAGNOSTICS")}{Ansi.Reset}{Ansi.ClearLine}");
        waitSb.AppendLine($"  {Ansi.Muted}{T("Проверка среды Windows и текущих сервисов без перезапуска...", "Checking Windows environment and live connectivity without restarting...")}{Ansi.Reset}{Ansi.ClearLine}");
        waitSb.AppendLine($"  {Ansi.Line}{new string('─', divLen)}{Ansi.Reset}{Ansi.ClearLine}");
        Ansi.WriteFullFrame(waitSb.ToString(), fullClear: true);

        Task<EnvironmentHealthReport> envTask = SystemNetworkService.InspectEnvironmentAsync(checkDefender: true);
        Task<ZapretStatus> stTask = _engine.GetStatusAsync(forceRefresh: true);
        Task<WarpStatus> warpTask = _warpManager.GetStatusAsync();
        Task<TcpGlobalState> tcpTask = SystemNetworkService.ReadTcpGlobalStateAsync();
        Task<bool> optTask = SystemNetworkService.IsWinDivertNetworkOptimizationActiveAsync();
        Task<StrategyEvaluationResult> netTask = DiagnosticsTools.EvaluateStrategyAsync(includeDpi16To20KbSuite: true);
        Task<ProtocolProbeResult> tgTask = DiagnosticsTools.ProbeEndpointQuickAsync("https://api.telegram.org/", 3200);
        Task<ProtocolProbeResult> cfTask = DiagnosticsTools.ProbeEndpointQuickAsync("https://1.1.1.1/cdn-cgi/trace", 3200);

        await Task.WhenAll(envTask, stTask, warpTask, tcpTask, optTask, netTask, tgTask, cfTask).ConfigureAwait(false);

        var report = new LiveDiagnosticsReport(
            await envTask.ConfigureAwait(false),
            await stTask.ConfigureAwait(false),
            await warpTask.ConfigureAwait(false),
            await tcpTask.ConfigureAwait(false),
            await optTask.ConfigureAwait(false),
            await netTask.ConfigureAwait(false),
            await tgTask.ConfigureAwait(false),
            await cfTask.ConfigureAwait(false),
            CliConfig.FormatStrategyDisplayName(_cfg.ActiveStrategy));

        Ansi.WriteFullFrame(RenderLiveDiagnosticsFrame(report), fullClear: true);
        Log(T(
            $"Диагностика: DC {report.NetEval.DiscordOk}/{report.NetEval.DiscordTotal}, YT {report.NetEval.YouTubeOk}/{report.NetEval.YouTubeTotal}",
            $"Diagnostics: DC {report.NetEval.DiscordOk}/{report.NetEval.DiscordTotal}, YT {report.NetEval.YouTubeOk}/{report.NetEval.YouTubeTotal}"),
            LogLevel.Info);

        if (!Console.IsInputRedirected)
        {
            while (Console.KeyAvailable) Console.ReadKey(true);
            Console.ReadKey(true);
        }
    }

    private string RenderLiveDiagnosticsFrame(LiveDiagnosticsReport r)
    {
        (int winW, _) = GetConsoleSize();
        int maxLineLen = Math.Max(30, winW - 3);
        int divLen = Math.Min(68, Math.Max(32, winW - 6));

        var sb = new StringBuilder();
        sb.AppendLine(Ansi.ClearLine);
        sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Text}{Ansi.Bold}{T("ДИАГНОСТИКА СИСТЕМЫ И СВЯЗИ", "SYSTEM & CONNECTION DIAGNOSTICS")}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
        bool zapretActive = r.Zapret.ServiceRunning || r.Zapret.WinwsRunning;
        string hdrStatus = zapretActive
            ? $"{Ansi.Ok}{T("Zapret активен", "Zapret active")}{Ansi.Reset} ({r.ActiveStrategyDisplay})"
            : $"{Ansi.Warn}{T("Zapret остановлен", "Zapret stopped")}{Ansi.Reset}";
        sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Muted}{T("Режим", "Mode")}: {hdrStatus}", maxLineLen) + Ansi.ClearLine);
        sb.AppendLine($"  {Ansi.Line}{new string('─', divLen)}{Ansi.Reset}{Ansi.ClearLine}");
        sb.AppendLine(Ansi.ClearLine);

        sb.AppendLine($"  {Ansi.Text}:: {T("СРЕДА WINDOWS", "WINDOWS ENVIRONMENT")}{Ansi.Reset}{Ansi.ClearLine}");
        string coreText = r.Env.MissingCoreFile == null
            ? T("все файлы на месте", "all core files OK")
            : T($"нет bin\\{r.Env.MissingCoreFile}", $"missing bin\\{r.Env.MissingCoreFile}");
        sb.AppendLine("  " + FormatAlignedOption(T("Ядро и WinDivert", "Core & WinDivert"), 19,
            r.Env.MissingCoreFile == null ? T("в норме", "OK") : T("ошибка", "missing"),
            r.Env.MissingCoreFile == null ? Ansi.Ok : Ansi.Err, 12, coreText) + Ansi.ClearLine);
        sb.AppendLine("  " + FormatAlignedOption("BFE / WinDivert", 19,
            r.Env.BfeRunning ? T("активна", "running") : T("откл.", "stopped"),
            r.Env.BfeRunning ? Ansi.Ok : Ansi.Err, 12,
            T("Служба фильтрации Windows", "Windows Base Filtering Engine")) + Ansi.ClearLine);
        sb.AppendLine("  " + FormatAlignedOption(T("Путь к папке", "Install path"), 19,
            r.Env.IsAsciiPath ? "ASCII OK" : T("кириллица", "non-ASCII"),
            r.Env.IsAsciiPath ? Ansi.Ok : Ansi.Warn, 12,
            r.Env.IsAsciiPath
                ? T("Без русских символов", "ASCII-clean folder path")
                : T("Рекомендуется путь латиницей (C:\\ZapretFK)", "ASCII path recommended (e.g. C:\\ZapretFK)")) + Ansi.ClearLine);

        (string defVal, string defCol, string defDesc) = r.Env.DefenderExclusion switch
        {
            DefenderExclusionState.Included => (T("добавлено", "included"), Ansi.Ok, T("Защитник не удалит WinDivert", "Excluded from Defender scans")),
            DefenderExclusionState.NotIncluded => (T("нет", "missing"), Ansi.Warn, T("Можно добавить в Настройках", "Addable in Settings")),
            DefenderExclusionState.DefenderDisabled => (T("откл.", "off"), Ansi.Muted, T("Сторонний или выключенный АВ", "Inactive or 3rd-party AV")),
            _ => (T("неизв.", "unknown"), Ansi.Muted, T("Не удалось прочитать список", "Could not query exclusions"))
        };
        sb.AppendLine("  " + FormatAlignedOption("Windows Defender", 19, defVal, defCol, 12, defDesc) + Ansi.ClearLine);
        sb.AppendLine("  " + FormatAlignedOption(T("Сеть Win11 / TCP", "Win11 / TCP Opt"), 19,
            r.Win11Opt ? T("вкл", "enabled") : (r.Tcp.TimestampsEnabled ? "TS OK" : "TS off"),
            r.Win11Opt ? Ansi.Ok : (r.Tcp.TimestampsEnabled ? Ansi.Text : Ansi.Warn), 12,
            T("Timestamps и отключение LSO/RSC", "TCP Timestamps & LSO/RSC tuning")) + Ansi.ClearLine);

        string conflictSummary = r.Zapret.ForeignZapret
            ? T("сторонний Zapret", "foreign Zapret")
            : r.Zapret.VpnActive
                ? r.Zapret.VpnReason
                : r.Warp.UsqueServiceRunning
                    ? "Cloudflare WARP"
                    : r.Warp.AmneziaServiceRunning
                        ? "AmneziaWG"
                        : T("нет", "none");
        string conflictCol = (r.Zapret.ForeignZapret || r.Zapret.VpnActive)
            ? Ansi.Warn
            : (r.Warp.UsqueServiceRunning || r.Warp.AmneziaServiceRunning) ? Ansi.Accent : Ansi.Ok;
        sb.AppendLine("  " + FormatAlignedOption(T("Конфликты / WARP", "Conflicts / WARP"), 19,
            (r.Zapret.ForeignZapret || r.Zapret.VpnActive) ? T("внимание", "warning") : T("чисто", "clean"),
            conflictCol, 12, conflictSummary) + Ansi.ClearLine);

        sb.AppendLine(Ansi.ClearLine);
        sb.AppendLine($"  {Ansi.Text}:: {T("ПРОВЕРКА СЕРВИСОВ", "LIVE CONNECTIVITY")}{Ansi.Reset}{Ansi.ClearLine}");

        string dcStat = $"{r.NetEval.DiscordOk}/{r.NetEval.DiscordTotal}";
        string dcCol = r.NetEval.DiscordOk == r.NetEval.DiscordTotal ? Ansi.Ok : (r.NetEval.DiscordOk > 0 ? Ansi.Warn : Ansi.Err);
        sb.AppendLine("  " + FormatAlignedOption("Discord", 19, dcStat, dcCol, 12,
            r.NetEval.DiscordOk == r.NetEval.DiscordTotal ? T("Web, Gateway и CDN доступны", "Web, Gateway & CDN reachable") : T("Частично или недоступен", "Partial or unreachable")) + Ansi.ClearLine);

        string ytStat = $"{r.NetEval.YouTubeOk}/{r.NetEval.YouTubeTotal}";
        string ytCol = r.NetEval.YouTubeOk == r.NetEval.YouTubeTotal ? Ansi.Ok : (r.NetEval.YouTubeOk > 0 ? Ansi.Warn : Ansi.Err);
        sb.AppendLine("  " + FormatAlignedOption("YouTube / Видео", 19, ytStat, ytCol, 12,
            r.NetEval.YouTubeOk == r.NetEval.YouTubeTotal ? T("Сайт, миниатюры и googlevideo ОК", "Web, thumbs & googlevideo OK") : T("Возможна блокировка видео/TLS", "Video or TLS blocked")) + Ansi.ClearLine);

        sb.AppendLine("  " + FormatAlignedOption("Telegram API", 19,
            r.TelegramProbe.Ok ? "OK" : T("ошибка", "fail"),
            r.TelegramProbe.Ok ? Ansi.Ok : Ansi.Warn, 12,
            r.TelegramProbe.Ok ? $"{r.TelegramProbe.LatencyMs} {T("мс", "ms")}" : T("Доступен встроенный TG Прокси", "Built-in TG Proxy available")) + Ansi.ClearLine);

        sb.AppendLine("  " + FormatAlignedOption("Cloudflare / WARP", 19,
            r.CloudflareProbe.Ok ? "OK" : T("ошибка", "fail"),
            r.CloudflareProbe.Ok ? Ansi.Ok : Ansi.Warn, 12,
            r.CloudflareProbe.Ok ? $"{r.CloudflareProbe.LatencyMs} {T("мс", "ms")}" : T("Узел 1.1.1.1 не отвечает", "1.1.1.1 unreachable")) + Ansi.ClearLine);

        string dpiCol = (!r.NetEval.HasSslHijack && r.NetEval.Dpi16To20KbOk && r.NetEval.Tls13Ok)
            ? Ansi.Ok
            : (r.NetEval.HasSslHijack ? Ansi.Err : Ansi.Warn);
        string dpiVal = r.NetEval.HasSslHijack
            ? T("подмена SSL!", "SSL hijack!")
            : r.NetEval.Dpi16To20KbOk ? T("чисто", "clean") : T("режет 16KB", "16KB drop");
        sb.AppendLine("  " + FormatAlignedOption("TLS 1.3 / DPI 16KB", 19, dpiVal, dpiCol, 12,
            r.NetEval.AvgMs > 0 ? $"{T("Средний отклик", "Avg latency")}: {r.NetEval.AvgMs} {T("мс", "ms")}" : T("Нет ответа", "No response")) + Ansi.ClearLine);

        sb.AppendLine(Ansi.ClearLine);
        AppendFooter(sb, winW, T("Нажмите любую клавишу для возврата...", "Press any key to return..."));
        return sb.ToString();
    }
}

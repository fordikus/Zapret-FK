using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZapretFK.Cli.Core;

namespace ZapretFK.Cli.Tui;

public sealed partial class MenuApp : IDisposable
{
    private readonly CliConfig _cfg;
    private readonly ZapretEngine _engine;
    private readonly TgProxyManager _tgManager;
    private readonly WarpManager _warpManager;
    private readonly List<string> _recentLogs = new();
    private string _lastLogMessage = string.Empty;
    private long _lastLogTicks;
    private bool _initialLogsSeeded;
    private bool? _lastUnlockedState;
    private ZapretStatus? _initialStatus;
    private UpdateCheckOutcome? _startupAppUpdate;
    private volatile bool _startupUpdateDirty;
    private bool _startupCheckStarted;
    private int _mainSelected = 0;

    public MenuApp(
        CliConfig cfg,
        ZapretEngine engine,
        TgProxyManager? tgManager = null,
        ZapretStatus? initialStatus = null,
        WarpManager? warpManager = null)
    {
        _cfg = cfg;
        _engine = engine;
        _tgManager = tgManager ?? new TgProxyManager();
        _warpManager = warpManager ?? new WarpManager();
        _initialStatus = initialStatus;
    }

    private bool IsEn => string.Equals(_cfg.Language, "en", StringComparison.OrdinalIgnoreCase);
    private string T(string ru, string en) => IsEn ? en : ru;

    private void Log(string msg, LogLevel level = LogLevel.Info)
    {
        string cleanMsg = (msg ?? string.Empty).Replace("\r", "").Replace("\n", " ").Trim();
        if (string.IsNullOrWhiteSpace(cleanMsg))
        {
            return;
        }

        long now = Environment.TickCount64;
        lock (_recentLogs)
        {
            if (string.Equals(cleanMsg, _lastLogMessage, StringComparison.Ordinal) && now - _lastLogTicks < 3000)
            {
                return;
            }
            _lastLogMessage = cleanMsg;
            _lastLogTicks = now;

            (string prefix, string msgCol) = level switch
            {
                LogLevel.Success => ($"{Ansi.Ok}{Ansi.Check}{Ansi.Reset}", Ansi.Ok),
                LogLevel.Warning => ($"{Ansi.Warn}!{Ansi.Reset}", Ansi.Warn),
                LogLevel.Error => ($"{Ansi.Err}{Ansi.Cross}{Ansi.Reset}", Ansi.Err),
                LogLevel.System => ($"{Ansi.Muted}·{Ansi.Reset}", Ansi.Muted),
                _ => ($"{Ansi.Accent}{Ansi.Bullet}{Ansi.Reset}", Ansi.Text)
            };

            _recentLogs.Add($"{Ansi.Muted}{DateTime.Now:HH:mm:ss}{Ansi.Reset} {prefix} {msgCol}{cleanMsg}{Ansi.Reset}");
            while (_recentLogs.Count > 150) _recentLogs.RemoveAt(0);
        }
    }

    private void SeedInitialLogs(ZapretStatus st)
    {
        if (_initialLogsSeeded) return;
        _initialLogsSeeded = true;
        bool isFirstLaunch = !System.IO.File.Exists(CliPaths.ConfigPath);
        CliPaths.EnsureRuntimeEnvironment(Log);
        if (!st.ForeignZapret && (st.ServiceRunning || st.WinwsRunning))
        {
            string strat = CliConfig.FormatStrategyDisplayName(_cfg.ActiveStrategy);
            Log(T($"Zapret активен ({strat})", $"Zapret active ({strat})"), LogLevel.Success);
        }
        else if (isFirstLaunch)
        {
            Log(T("Если сайты не откроются — выберите пункт 3 (Автоподбор)", "If sites don't open — run item 3 (Benchmark)"), LogLevel.Info);
        }

        if (!SystemNetworkService.IsAsciiPath(CliPaths.RootDir))
        {
            Log(T("В пути к папке есть кириллица — возможны сбои WinDivert", "Non-ASCII folder path may cause WinDivert issues"), LogLevel.Warning);
        }
        else if (!WindowsServiceHelper.QueryService("BFE").Running)
        {
            Log(T("Служба BFE отключена — WinDivert не запустится", "BFE service stopped — WinDivert cannot start"), LogLevel.Error);
        }
    }

    public async Task RunAsync()
    {
        if (Console.IsInputRedirected)
        {
            ZapretStatus st = _initialStatus ?? await _engine.GetStatusAsync().ConfigureAwait(false);
            SeedInitialLogs(st);
            TgProxyServiceStatus tg = await _tgManager.GetStatusAsync(_cfg).ConfigureAwait(false);
            WarpStatus warp = await _warpManager.GetStatusAsync().ConfigureAwait(false);
            DrawMainDashboard(st, tg, warp, BuildMainMenuItems(st, tg, warp), _mainSelected, fullClear: true);
            return;
        }

        if (_cfg.CheckUpdatesOnStart && !_startupCheckStarted)
        {
            _startupCheckStarted = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    UpdateCheckOutcome res = await UpdatesService.CheckAppUpdateAsync(en: IsEn).ConfigureAwait(false);
                    if (res.Success && res.HasUpdate)
                    {
                        _startupAppUpdate = res;
                        Log(T($"Доступно обновление {res.LatestVersion}", $"Update available: {res.LatestVersion}"), LogLevel.Info);
                        _startupUpdateDirty = true;
                    }
                }
                catch
                {
                }
            });
        }

        try
        {
            Console.Write(Ansi.EnterAltScreen);
            Ansi.SetCursorVisibleSafe(false);
        }
        catch { }
        try
        {
            while (true)
            {
                ZapretStatus st;
                Task<TgProxyServiceStatus> tgTask = _tgManager.GetStatusAsync(_cfg);
                Task<WarpStatus> warpTask = _warpManager.GetStatusAsync();
                if (_initialStatus.HasValue)
                {
                    st = _initialStatus.Value;
                    _initialStatus = null;
                }
                else
                {
                    st = await _engine.GetStatusAsync().ConfigureAwait(false);
                }
                TgProxyServiceStatus tg = await tgTask.ConfigureAwait(false);
                WarpStatus warp = await warpTask.ConfigureAwait(false);
                SeedInitialLogs(st);

                (string Label, Func<Task<bool>> Action)[] items = BuildMainMenuItems(st, tg, warp);
                if (_mainSelected >= items.Length) _mainSelected = items.Length - 1;

                bool isNowUnlocked = st.ServiceRunning || st.WinwsRunning;
                if (_lastUnlockedState.HasValue && _lastUnlockedState.Value != isNowUnlocked)
                {
                    DrawMainDashboard(st, tg, warp, items, _mainSelected, fullClear: true, lockOpenOverride: _lastUnlockedState.Value);
                    await AnimateLockTransitionAsync(isNowUnlocked).ConfigureAwait(false);
                }
                else
                {
                    DrawMainDashboard(st, tg, warp, items, _mainSelected, fullClear: true);
                }
                _lastUnlockedState = isNowUnlocked;

                (int prevWinW, int prevWinH) = GetConsoleSize();
                ConsoleKeyInfo key;
                bool resized = false;
                while (true)
                {
                    if (Console.KeyAvailable)
                    {
                        key = Console.ReadKey(true);
                        if (_cfg.UseArrowNavigation)
                        {
                            if (key.Key == ConsoleKey.UpArrow)
                            {
                                int prev = _mainSelected;
                                _mainSelected = (_mainSelected - 1 + items.Length) % items.Length;
                                RedrawMainMenuSelection(st, warp, items, prev, _mainSelected);
                                continue;
                            }
                            if (key.Key == ConsoleKey.DownArrow)
                            {
                                int prev = _mainSelected;
                                _mainSelected = (_mainSelected + 1) % items.Length;
                                RedrawMainMenuSelection(st, warp, items, prev, _mainSelected);
                                continue;
                            }
                            if (key.Key == ConsoleKey.Enter || key.Key == ConsoleKey.Escape || IsRefreshKey(key) || IsRestartKey(key) || IsClearLogsKey(key) || (st.ForeignZapret && IsTakeoverKey(key)))
                            {
                                break;
                            }
                        }
                        else
                        {
                            if (key.Key == ConsoleKey.Escape || IsRefreshKey(key) || IsRestartKey(key) || IsClearLogsKey(key) || (st.ForeignZapret && IsTakeoverKey(key)) || TryGetMenuDigitKey(key, items.Length, out _))
                            {
                                break;
                            }
                        }
                        continue;
                    }

                    if (_startupUpdateDirty)
                    {
                        _startupUpdateDirty = false;
                        items = BuildMainMenuItems(st, tg, warp);
                        if (_mainSelected >= items.Length) _mainSelected = items.Length - 1;
                        DrawMainDashboard(st, tg, warp, items, _mainSelected, fullClear: false);
                    }

                    (int curW, int curH) = GetConsoleSize();
                    if (curW != prevWinW || curH != prevWinH)
                    {
                        resized = true;
                        key = default;
                        break;
                    }

                    Thread.Sleep(50);
                }

                if (resized)
                {
                    continue;
                }

                if (IsRefreshKey(key))
                {
                    st = await _engine.GetStatusAsync(forceRefresh: true).ConfigureAwait(false);
                    _initialStatus = st;
                    Log(T("Статусы обновлены", "Statuses refreshed"), LogLevel.System);
                    continue;
                }
                if (IsRestartKey(key))
                {
                    await RestartZapretAsync(st, tg, warp).ConfigureAwait(false);
                    continue;
                }
                if (IsClearLogsKey(key))
                {
                    lock (_recentLogs)
                    {
                        _recentLogs.Clear();
                        _lastLogMessage = string.Empty;
                        _lastLogTicks = 0;
                    }
                    continue;
                }
                if (st.ForeignZapret && IsTakeoverKey(key))
                {
                    await TakeoverForeignAsync().ConfigureAwait(false);
                    continue;
                }
                if (key.Key == ConsoleKey.Escape)
                {
                    return;
                }
                if (_cfg.UseArrowNavigation)
                {
                    if (key.Key == ConsoleKey.Enter)
                    {
                        bool shouldExit = await items[_mainSelected].Action().ConfigureAwait(false);
                        if (shouldExit) return;
                    }
                }
                else if (TryGetMenuDigitKey(key, items.Length, out int digitIdx))
                {
                    _mainSelected = digitIdx;
                    bool shouldExit = await items[digitIdx].Action().ConfigureAwait(false);
                    if (shouldExit) return;
                }
            }
        }
        finally
        {
            try
            {
                Ansi.SetCursorVisibleSafe(true);
                Console.Write(Ansi.ExitAltScreen);
            }
            catch { }
        }
    }

    private (string Label, Func<Task<bool>> Action)[] BuildMainMenuItems(ZapretStatus st, TgProxyServiceStatus tg, WarpStatus warp)
    {
        var list = new List<(string Label, Func<Task<bool>> Action)>();

        list.Add((
            (st.ServiceRunning || st.WinwsRunning)
                ? T("Остановить zapret", "Stop zapret")
                : T("Запустить zapret", "Start zapret"),
            async () => { await ToggleServiceAsync(st, tg, warp).ConfigureAwait(false); return false; }
        ));
        list.Add((
            T("Выбрать стратегию", "Select strategy"),
            async () => { await PickStrategyScreenAsync().ConfigureAwait(false); return false; }
        ));
        list.Add((
            T("Автоподбор и тест", "Benchmark & test"),
            async () => { await AutoBenchmarkScreenAsync().ConfigureAwait(false); return false; }
        ));
        list.Add((
            T("Фильтры и сеть", "Filters & network"),
            async () => { await FiltersScreenAsync().ConfigureAwait(false); return false; }
        ));
        list.Add((
            T("Списки доменов и IP", "Domain & IP lists"),
            () => { ListsScreen(); return Task.FromResult(false); }
        ));
        list.Add((
            T("Telegram Прокси", "Telegram Proxy"),
            async () => { await TgProxyScreenAsync().ConfigureAwait(false); return false; }
        ));
        list.Add((
            "Warp",
            async () => { await WarpScreenAsync().ConfigureAwait(false); return false; }
        ));
        string updateBadge = _startupAppUpdate is { HasUpdate: true } upd
            ? $"  {Ansi.Ok}{Ansi.DotOn} {upd.LatestVersion}{Ansi.Reset}"
            : string.Empty;
        list.Add((
            $"{T("Обновления", "Updates")}{updateBadge}",
            async () => await UpdatesScreenAsync().ConfigureAwait(false)
        ));
        list.Add((
            T("Настройки", "Settings"),
            async () => { await SettingsScreenAsync().ConfigureAwait(false); return false; }
        ));

        return list.ToArray();
    }

    private bool HasStartupUpdateNotice => _startupAppUpdate is { HasUpdate: true };

    private int GetTopNoticeLinesCount(ZapretStatus st, WarpStatus warp)
    {
        int count = 0;
        if (st.ForeignZapret) count++;
        if (st.VpnActive) count++;
        if (HasStartupUpdateNotice) count++;
        return count;
    }

    private static (int Width, int Height) GetConsoleSize()
    {
        try
        {
            if (!Console.IsOutputRedirected && Console.WindowWidth > 0 && Console.WindowHeight > 0)
            {
                return (Console.WindowWidth, Console.WindowHeight);
            }
        }
        catch { }
        return (120, 30);
    }

    private static void AppendFooter(StringBuilder sb, int winW, string footerText)
    {
        int maxLineLen = Math.Max(30, winW - 3);
        int divLen = Math.Min(maxLineLen, Math.Max(42, Ansi.VisibleLength(footerText)));
        sb.AppendLine($"  {Ansi.Line}{new string('-', divLen)}{Ansi.Reset}{Ansi.ClearLine}");
        sb.Append(Ansi.TruncateVisible($"  {Ansi.Text}{footerText}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
    }

    private static string FormatAlignedOption(
        string label,
        int labelWidth,
        string valuePlain,
        string valueColor,
        int valueWidth,
        string description,
        int? valueDisplayWidthOverride = null)
    {
        string paddedLabel = label.PadRight(labelWidth);
        int visLen = valueDisplayWidthOverride ?? valuePlain.Length;
        string paddedValue = valuePlain + new string(' ', Math.Max(0, valueWidth - visLen));
        return string.IsNullOrWhiteSpace(description)
            ? $"{paddedLabel} : {valueColor}{paddedValue}{Ansi.Reset}"
            : $"{paddedLabel} : {valueColor}{paddedValue}{Ansi.Reset}  {Ansi.Line}·{Ansi.Reset}  {Ansi.Muted}{description}{Ansi.Reset}";
    }

    private string FormatMenuRow(string label, int index, int totalCount, bool isSelected, bool lastIsZero = false, string indent = "  ")
    {
        if (_cfg.UseArrowNavigation)
        {
            return isSelected
                ? $"{indent}{Ansi.Accent}{Ansi.Bold}{Ansi.Arrow} {Ansi.Reset}{Ansi.Text}{Ansi.Bold}{label}{Ansi.Reset}"
                : $"{indent}  {Ansi.Text}{label}{Ansi.Reset}";
        }

        bool isZero = lastIsZero && index == totalCount - 1;
        string numStr = isZero ? "0." : $"{index + 1,2}.";
        string numCol = Ansi.Text;
        return $"{indent}{numCol}{numStr}{Ansi.Reset} {Ansi.Text}{label}{Ansi.Reset}";
    }

    private static bool TryGetMenuDigitKey(ConsoleKeyInfo key, int itemCount, out int index, bool lastIsZero = false)
    {
        index = -1;
        if (itemCount <= 0) return false;

        int digit = key.KeyChar switch
        {
            >= '0' and <= '9' => key.KeyChar - '0',
            _ => key.Key switch
            {
                >= ConsoleKey.D0 and <= ConsoleKey.D9 => key.Key - ConsoleKey.D0,
                >= ConsoleKey.NumPad0 and <= ConsoleKey.NumPad9 => key.Key - ConsoleKey.NumPad0,
                _ => -1
            }
        };

        if (digit < 0) return false;

        if (lastIsZero)
        {
            if (digit == 0)
            {
                index = itemCount - 1;
                return true;
            }
            if (digit <= itemCount - 1)
            {
                index = digit - 1;
                return true;
            }
            return false;
        }

        if (digit >= 1 && digit <= itemCount)
        {
            index = digit - 1;
            return true;
        }
        return false;
    }

    private static bool IsRefreshKey(ConsoleKeyInfo key) =>
        key.Key == ConsoleKey.R ||
        key.KeyChar is 'r' or 'R' or 'к' or 'К';

    private static bool IsRestartKey(ConsoleKeyInfo key) =>
        key.Key == ConsoleKey.X ||
        key.KeyChar is 'x' or 'X' or 'ч' or 'Ч';

    private static bool IsTakeoverKey(ConsoleKeyInfo key) =>
        key.Key == ConsoleKey.Y ||
        key.KeyChar is 'y' or 'Y' or 'н' or 'Н';

    private static bool IsClearLogsKey(ConsoleKeyInfo key) =>
        key.Key == ConsoleKey.C ||
        key.KeyChar is 'c' or 'C' or 'с' or 'С';

    private string PickHint(string arrowRu, string arrowEn, string digitRu, string digitEn) =>
        _cfg.UseArrowNavigation ? T(arrowRu, arrowEn) : T(digitRu, digitEn);

    private int PickArrowMenu(string title, string subtitle, Func<string[]> getItems, int initialIndex = 0)
    {
        int selected = initialIndex;
        string[] items = getItems();
        if (items.Length == 0) return -1;
        if (selected >= items.Length) selected = items.Length - 1;
        if (selected < 0) selected = 0;

        (int winW, _) = GetConsoleSize();
        int maxLineLen = Math.Max(30, winW - 3);

        var sb = new StringBuilder();
        sb.AppendLine(Ansi.ClearLine);
        sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Text}{Ansi.Bold}{title}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
        if (!string.IsNullOrEmpty(subtitle))
        {
            string subStyled = subtitle.Contains('\x1b')
                ? subtitle
                : $"{Ansi.Muted}{subtitle}{Ansi.Reset}";
            sb.AppendLine(Ansi.TruncateVisible($"  {subStyled}", maxLineLen) + Ansi.ClearLine);
        }
        sb.AppendLine($"  {Ansi.Line}{new string('─', Math.Min(74, Math.Max(10, winW - 4)))}{Ansi.Reset}{Ansi.ClearLine}");
        sb.AppendLine(Ansi.ClearLine);

        int itemStartRow = string.IsNullOrEmpty(subtitle) ? 5 : 6;
        string FormatRow(int idx, bool isSel)
        {
            string line = Ansi.TruncateVisible(FormatMenuRow(items[idx], idx, items.Length, isSel), maxLineLen);
            return Ansi.SupportsAnsi ? line + Ansi.ClearLine : line.PadRight(maxLineLen);
        }

        for (int i = 0; i < items.Length; i++)
        {
            sb.AppendLine(FormatRow(i, i == selected));
        }

        sb.AppendLine(Ansi.ClearLine);
        string footer = _cfg.UseArrowNavigation
            ? T("↑/↓ Выбор   Enter Применить   Esc Назад", "↑/↓ Select   Enter Apply   Esc Back")
            : T($"1-{items.Length} Выбор   Esc Назад", $"1-{items.Length} Select   Esc Back");
        AppendFooter(sb, winW, footer);
        Ansi.WriteFullFrame(sb.ToString(), fullClear: true);

        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(true);
            if (key.Key == ConsoleKey.Escape) return -1;

            if (!_cfg.UseArrowNavigation)
            {
                if (TryGetMenuDigitKey(key, items.Length, out int digitIdx))
                {
                    return digitIdx;
                }
                continue;
            }

            if (key.Key == ConsoleKey.Enter) return selected;

            int next = selected;
            if (key.Key == ConsoleKey.UpArrow) next = (selected - 1 + items.Length) % items.Length;
            else if (key.Key == ConsoleKey.DownArrow) next = (selected + 1) % items.Length;
            else continue;

            if (next != selected && !Console.IsOutputRedirected)
            {
                int prev = selected;
                selected = next;
                if (Ansi.SupportsAnsi)
                {
                    Console.Write(
                        $"{Ansi.SyncStart}{Ansi.HideCursor}\x1b[{itemStartRow + prev};1H{FormatRow(prev, false)}" +
                        $"\x1b[{itemStartRow + selected};1H{FormatRow(selected, true)}\x1b[1;1H{Ansi.HideCursor}{Ansi.SyncEnd}");
                }
                else
                {
                    Ansi.WriteAtRow(itemStartRow + prev, FormatRow(prev, false));
                    Ansi.WriteAtRow(itemStartRow + selected, FormatRow(selected, true));
                }
            }
        }
    }

    private int PickYesNo(string question, string? yesLabel = null, string? noLabel = null)
    {
        yesLabel ??= T("Да, применить и запустить", "Yes, apply and start");
        noLabel ??= T("Нет, вернуться в меню", "No, return to menu");

        if (!Console.IsInputRedirected)
        {
            while (Console.KeyAvailable) Console.ReadKey(true);
        }

        int sel = 0;
        string[] opts = [yesLabel, noLabel];
        Console.WriteLine();
        Console.WriteLine($"  {Ansi.Text}{question}{Ansi.Reset}");
        while (true)
        {
            for (int i = 0; i < opts.Length; i++)
            {
                string line;
                if (_cfg.UseArrowNavigation)
                {
                    line = i == sel
                        ? $"  {Ansi.Accent}{Ansi.Bold}{Ansi.Arrow} {Ansi.Reset}{Ansi.Text}{Ansi.Bold}{opts[i]}{Ansi.Reset}"
                        : $"    {Ansi.Muted}{opts[i]}{Ansi.Reset}";
                }
                else
                {
                    string numCol = i == 0 ? Ansi.Accent : Ansi.Muted;
                    line = $"  {numCol}{i + 1}.{Ansi.Reset} {Ansi.Text}{opts[i]}{Ansi.Reset}";
                }
                Console.WriteLine($"{line}{Ansi.ClearLine}");
            }

            while (true)
            {
                ConsoleKeyInfo k = Console.ReadKey(true);
                if (k.Key == ConsoleKey.Escape) return 1;
                if (!_cfg.UseArrowNavigation)
                {
                    if (TryGetMenuDigitKey(k, opts.Length, out int dIdx, lastIsZero: false))
                    {
                        return dIdx;
                    }
                    if (k.KeyChar == '0') return 1;
                    continue;
                }
                if (k.Key == ConsoleKey.UpArrow || k.Key == ConsoleKey.DownArrow)
                {
                    sel = 1 - sel;
                    Console.SetCursorPosition(0, Math.Max(0, Console.CursorTop - 2));
                    break;
                }
                if (k.Key == ConsoleKey.Enter) return sel;
            }
        }
    }

    private string? PromptInputLine(string title, string hint, string initialValue)
    {
        Ansi.WriteFullFrame(string.Empty, fullClear: true);
        Console.WriteLine();
        Console.WriteLine($"  {Ansi.Text}{Ansi.Bold}{title}{Ansi.Reset}");
        Console.WriteLine($"  {Ansi.Muted}{hint}{Ansi.Reset}");
        Console.WriteLine($"  {Ansi.Line}{new string('─', 68)}{Ansi.Reset}");
        Console.WriteLine();
        Console.Write($"  {Ansi.Accent}{Ansi.Arrow} {Ansi.Reset}");

        var sb = new StringBuilder(initialValue ?? string.Empty);
        Console.Write(sb.ToString());
        Ansi.SetCursorVisibleSafe(true);

        try
        {
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Escape)
                {
                    return null;
                }

                if (key.Key == ConsoleKey.Enter)
                {
                    return sb.ToString();
                }

                if (key.Key == ConsoleKey.Backspace)
                {
                    if (sb.Length > 0)
                    {
                        sb.Remove(sb.Length - 1, 1);
                        Console.Write("\b \b");
                    }
                    continue;
                }

                if (!char.IsControl(key.KeyChar))
                {
                    sb.Append(key.KeyChar);
                    Console.Write(key.KeyChar);
                }
            }
        }
        finally
        {
            Ansi.SetCursorVisibleSafe(false);
        }
    }

    private static async Task<bool> CopyTextToClipboardAsync(string text)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "clip.exe",
                    RedirectStandardInput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardInputEncoding = new UTF8Encoding(false)
                }
            };
            if (!proc.Start())
            {
                return false;
            }

            await proc.StandardInput.WriteAsync(text).ConfigureAwait(false);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync().ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void AppendFrameLine(StringBuilder sb, string content)
    {
        sb.Append(content).Append(Ansi.ClearLine).AppendLine();
    }

    public void Dispose()
    {
        _engine.Dispose();
    }
}

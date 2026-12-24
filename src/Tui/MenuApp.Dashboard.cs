using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ZapretFK.Cli.Core;

namespace ZapretFK.Cli.Tui;

public sealed partial class MenuApp
{
    private static readonly string DashboardTitle = "ZapretFK";

    private void DrawMainDashboard(
        ZapretStatus st,
        TgProxyServiceStatus tg,
        WarpStatus warp,
        (string Label, Func<Task<bool>> Action)[] items,
        int selected,
        bool fullClear,
        bool? lockOpenOverride = null)
    {
        (int winW, _) = GetConsoleSize();
        int maxLineLen = Math.Max(30, winW - 3);
        const int lockW = 14;
        bool showLock = winW >= 74;
        int tableInnerW = showLock
            ? Math.Clamp(winW - 24, 50, 62)
            : Math.Clamp(winW - 6, 54, 62);
        int lockGap = showLock
            ? Math.Max(3, maxLineLen - 2 - lockW - (tableInnerW + 2))
            : 0;

        string border = Ansi.SupportsAnsi ? Ansi.Rgb(98, 128, 158) : Ansi.Line;
        string dimPipe = Ansi.Muted;
        string reset = Ansi.Reset;

        string stratRaw = (string.IsNullOrWhiteSpace(st.InstalledStrategy) ||
                           CliConfig.StrategyNamesEqual(st.InstalledStrategy, _cfg.ActiveStrategy))
            ? _cfg.ActiveStrategy
            : $"{CliConfig.FormatStrategyDisplayName(_cfg.ActiveStrategy)} ({CliConfig.FormatStrategyDisplayName(st.InstalledStrategy)})";
        string stratDisplay = CliConfig.FormatStrategyDisplayName(stratRaw);

        bool zapretOn = st.ServiceRunning || st.WinwsRunning;
        bool lockOpen = lockOpenOverride ?? zapretOn;
        string statusWord = zapretOn
            ? $"{Ansi.Ok}{T("активен", "active")}{reset}"
            : $"{Ansi.Err}{T("остановлен", "stopped")}{reset}";

        bool tgOn = tg.ServiceRunning || tg.PortListening;
        string proxyState = tgOn
            ? $"{Ansi.Ok}{T("вкл", "on")}{reset}"
            : $"{Ansi.Err}{T("выкл", "off")}{reset}";

        string warpState;
        if (warp.UsqueServiceRunning)
        {
            warpState = $"{Ansi.Ok}{T("вкл (CF)", "on (CF)")}{reset}";
        }
        else if (warp.AmneziaServiceRunning)
        {
            warpState = $"{Ansi.Ok}{T("вкл (AWG)", "on (AWG)")}{reset}";
        }
        else if (st.WarpActive)
        {
            warpState = $"{Ansi.Ok}{T("вкл", "on")}{reset}";
        }
        else
        {
            warpState = $"{Ansi.Err}{T("выкл", "off")}{reset}";
        }

        int rowLeftW = Math.Max(25, tableInnerW - 25);
        int rowRightW = Math.Max(18, tableInnerW - 4 - rowLeftW - 2);

        string FormatStatusRow(string leftText, string rightText)
        {
            string l = Ansi.PadRightVisible(leftText, rowLeftW);
            string r = Ansi.PadRightVisible(rightText, rowRightW);
            return Ansi.PadRightVisible($"  {l}  {r}", tableInnerW);
        }

        string titleVer = $"{Ansi.Text}{Ansi.Bold}{DashboardTitle} {UpdatesService.CurrentAppVersion}{reset}";
        string slashSep = $"  {dimPipe}/{reset}  ";
        int maxStratW = Math.Max(6, rowLeftW - Ansi.VisibleLength(titleVer) - Ansi.VisibleLength(slashSep));
        string stratShown = Ansi.TruncateVisible(stratDisplay, maxStratW);
        string headerLine = FormatStatusRow(
            $"{titleVer}{slashSep}{Ansi.Text}{stratShown}{reset}",
            $"{Ansi.Muted}{T("Статус", "Status"),-6} :{reset} {statusWord}");

        string row1 = FormatStatusRow(
            $"{Ansi.Muted}{"Game Filter",-12} :{reset} {Ansi.Text}{_cfg.GameFilterLabel}{reset}",
            $"{Ansi.Muted}{T("Прокси", "Proxy"),-6} :{reset} {proxyState}");
        string row2 = FormatStatusRow(
            $"{Ansi.Muted}{"IPSet Filter",-12} :{reset} {Ansi.Text}{_cfg.IpSetLabel}{reset}",
            $"{Ansi.Muted}{"WARP",-6} :{reset} {warpState}");

        string ulStart = Ansi.SupportsAnsi ? "\x1b[4m" : string.Empty;
        string ulEnd = Ansi.SupportsAnsi ? "\x1b[24m" : string.Empty;
        string socialRow1 = $"  {Ansi.Muted}{"Telegram",-8} :{reset} {Ansi.Text}{ulStart}t.me/fordikchannel{ulEnd}{reset}";
        string socialRow2 = $"  {Ansi.Muted}{"YouTube",-8} :{reset} {Ansi.Text}{ulStart}youtube.com/@fordik130{ulEnd}{reset}";

        string topFrame = $"{border}┌{new string('─', tableInnerW)}┐{reset}";
        string midFrame = $"{border}├{new string('─', tableInnerW)}┤{reset}";
        string botFrame = $"{border}└{new string('─', tableInnerW)}┘{reset}";

        string TableLine(string innerContent) =>
            $"{border}│{reset}{Ansi.PadRightVisible(innerContent, tableInnerW)}{border}│{reset}";

        string[] tableRows =
        [
            topFrame,
            TableLine(headerLine),
            TableLine(row1),
            TableLine(row2),
            midFrame,
            TableLine(socialRow1),
            TableLine(socialRow2),
            botFrame
        ];

        string[] lockLines = showLock
            ? PixelLogo.RenderLines(isOpen: lockOpen)
            : [];

        var sb = new StringBuilder();
        sb.AppendLine(Ansi.ClearLine);
        string gapStr = new string(' ', lockGap);
        string emptyLock = new string(' ', lockW);
        for (int r = 0; r < tableRows.Length; r++)
        {
            if (showLock)
            {
                string lockCell = r < lockLines.Length ? lockLines[r] : emptyLock;
                sb.AppendLine(Ansi.TruncateVisible($"  {lockCell}{gapStr}{tableRows[r]}", maxLineLen) + Ansi.ClearLine);
            }
            else
            {
                sb.AppendLine(Ansi.TruncateVisible($"  {tableRows[r]}", maxLineLen) + Ansi.ClearLine);
            }
        }

        string noticeIndent = showLock ? new string(' ', 2 + lockW + lockGap) : "  ";
        int maxNoticeLen = showLock ? Math.Max(30, winW - noticeIndent.Length - 2) : maxLineLen;

        if (st.ForeignZapret)
        {
            sb.AppendLine(Ansi.TruncateVisible($"{noticeIndent}{Ansi.Warn}! {T("Запущен сторонний Zapret — нажмите Y, чтобы перехватить", "Another Zapret is active — press Y to take over")}{reset}", maxLineLen) + Ansi.ClearLine);
        }

        if (st.VpnActive)
        {
            string vpnClean = (st.VpnReason ?? string.Empty).Replace("\r", "").Replace("\n", " ");
            string conflictText = Ansi.TruncateVisible($"! {T($"Активен VPN ({vpnClean}) — возможны сбои обхода", $"VPN active ({vpnClean}) — bypass may fail")}", maxNoticeLen);
            sb.AppendLine(Ansi.TruncateVisible($"{noticeIndent}{Ansi.Warn}{conflictText}{reset}", maxLineLen) + Ansi.ClearLine);
        }

        if (_startupAppUpdate is { HasUpdate: true } upd)
        {
            sb.AppendLine(Ansi.TruncateVisible(
                $"{noticeIndent}{Ansi.Muted}↑ {T($"Обновление {upd.LatestVersion} — откройте «Обновления»", $"Update {upd.LatestVersion} — open Updates")}{reset}",
                maxLineLen) + Ansi.ClearLine);
        }

        sb.AppendLine(Ansi.ClearLine);
        const int settingsStart = 3;
        const int systemStart = settingsStart + 4;
        string middleGroupTitle = T("НАСТРОЙКИ И ТУННЕЛИ", "SETTINGS & TUNNELS");

        var leftRows = new List<string>(items.Length + 5);
        for (int i = 0; i < items.Length; i++)
        {
            if (i == 0)
            {
                leftRows.Add($"  {Ansi.Text}:: {T("СЛУЖБА", "SERVICE")}{reset}");
            }
            else if (i == settingsStart)
            {
                leftRows.Add(string.Empty);
                leftRows.Add($"  {Ansi.Text}:: {middleGroupTitle}{reset}");
            }
            else if (i == systemStart)
            {
                leftRows.Add(string.Empty);
                leftRows.Add($"  {Ansi.Text}:: {T("СИСТЕМА", "SYSTEM")}{reset}");
            }

            leftRows.Add(FormatMenuRow(items[i].Label, i, items.Length, i == selected, indent: "     "));
        }

        bool showLogs = winW >= 76;
        int logCol = Math.Max(34, showLock ? 2 + lockW + lockGap : 35);
        int rightLogMaxW = Math.Max(20, maxLineLen - logCol);
        List<string> logSnapshot;
        lock (_recentLogs)
        {
            int maxLogRows = Math.Max(1, leftRows.Count - 1);
            int skip = Math.Max(0, _recentLogs.Count - maxLogRows);
            logSnapshot = _recentLogs.Skip(skip).ToList();
        }

        for (int r = 0; r < leftRows.Count; r++)
        {
            if (showLogs)
            {
                string rightText = string.Empty;
                if (r == 0)
                {
                    rightText = $"{Ansi.Text}:: {T("ЛОГИ", "LOGS")}{reset}";
                }
                else if (r - 1 < logSnapshot.Count)
                {
                    rightText = Ansi.TruncateVisible(logSnapshot[r - 1], rightLogMaxW);
                }

                if (!string.IsNullOrEmpty(rightText))
                {
                    string leftCell = Ansi.PadRightVisible(Ansi.TruncateVisible(leftRows[r], logCol - 2), logCol);
                    sb.AppendLine(Ansi.TruncateVisible($"{leftCell}{rightText}", maxLineLen) + Ansi.ClearLine);
                    continue;
                }
            }

            sb.AppendLine(Ansi.TruncateVisible(leftRows[r], maxLineLen) + Ansi.ClearLine);
        }

        sb.AppendLine(Ansi.ClearLine);
        string mainFooter = _cfg.UseArrowNavigation
            ? T("↑/↓ Выбор   Enter Открыть   Esc Выход   R Обновить   X Перезапуск   C Очистить логи", "↑/↓ Select   Enter Open   Esc Exit   R Refresh   X Restart   C Clear logs")
            : T($"1-{items.Length} Выбор   Esc Выход   R Обновить   X Перезапуск   C Очистить логи", $"1-{items.Length} Select   Esc Exit   R Refresh   X Restart   C Clear logs");
        if (st.ForeignZapret)
        {
            mainFooter += T("   Y Перехват", "   Y Takeover");
        }
        AppendFooter(sb, winW, mainFooter);
        Ansi.WriteFullFrame(sb.ToString(), fullClear || !Ansi.SupportsAnsi);
    }

    private void RedrawMainMenuSelection(
        ZapretStatus st,
        WarpStatus warp,
        (string Label, Func<Task<bool>> Action)[] items,
        int prevSelected,
        int newSelected)
    {
        if (Console.IsOutputRedirected || prevSelected == newSelected) return;

        int rowBase = 12 + GetTopNoticeLinesCount(st, warp);
        const int settingsStart = 3;
        const int systemStart = settingsStart + 4;
        int RowForIndex(int idx)
        {
            int r = rowBase;
            for (int k = 0; k <= idx; k++)
            {
                if (k == settingsStart || k == systemStart) r += 2;
                if (k < idx) r++;
            }
            return r;
        }

        (int winW, int winH) = GetConsoleSize();
        int maxLineLen = Math.Max(30, winW - 3);
        bool showLogs = winW >= 76;
        int leftLimit = showLogs ? 33 : maxLineLen;
        string FormatItem(int idx, bool sel)
        {
            string line = Ansi.TruncateVisible(FormatMenuRow(items[idx].Label, idx, items.Length, sel, indent: "     "), leftLimit);
            if (showLogs)
            {
                return Ansi.PadRightVisible(line, leftLimit);
            }
            return Ansi.SupportsAnsi ? line + Ansi.ClearLine : line.PadRight(maxLineLen);
        }

        int rPrev = RowForIndex(prevSelected);
        int rNew = RowForIndex(newSelected);
        if (rPrev < 1 || rNew < 1 || rPrev > winH || rNew > winH) return;
        if (Ansi.SupportsAnsi)
        {
            Console.Write($"{Ansi.SyncStart}{Ansi.HideCursor}\x1b[{rPrev};1H{FormatItem(prevSelected, false)}\x1b[{rNew};1H{FormatItem(newSelected, true)}\x1b[1;1H{Ansi.HideCursor}{Ansi.SyncEnd}");
        }
        else
        {
            Ansi.WriteAtRow(rPrev, FormatItem(prevSelected, false));
            Ansi.WriteAtRow(rNew, FormatItem(newSelected, true));
        }
    }

    private async Task AnimateLockTransitionAsync(bool opening)
    {
        if (Console.IsOutputRedirected || !Ansi.SupportsAnsi) return;
        (int winW, _) = GetConsoleSize();
        if (winW < 74) return;

        const int totalFrames = 18;
        const int frameMs = 18;
        var sw = Stopwatch.StartNew();

        for (int f = 0; f <= totalFrames; f++)
        {
            double u = f / (double)totalFrames;
            double eased = u < 0.5
                ? 4.0 * u * u * u
                : 1.0 - Math.Pow(-2.0 * u + 2.0, 3) / 2.0;
            double progress = opening ? eased : (1.0 - eased);

            string[] logo = PixelLogo.RenderSmoothLatch(progress);
            var sb = new StringBuilder(Ansi.SyncStart).Append(Ansi.HideCursor);
            for (int i = 0; i < logo.Length; i++)
            {
                sb.Append($"\x1b[{i + 2};3H").Append(logo[i]);
            }
            sb.Append($"\x1b[1;1H{Ansi.HideCursor}").Append(Ansi.SyncEnd);
            Console.Write(sb.ToString());

            long targetMs = (f + 1) * (long)frameMs;
            while (sw.ElapsedMilliseconds < targetMs)
            {
                int rem = (int)(targetMs - sw.ElapsedMilliseconds);
                if (rem > 2) await Task.Delay(rem - 1).ConfigureAwait(false);
                else Thread.SpinWait(100);
            }
        }
    }

    private async Task TakeoverForeignAsync()
    {
        Log(T("Перехват управления...", "Taking control..."), LogLevel.Info);
        (bool ok, string msg) = await _engine.TakeoverForeignZapretAsync().ConfigureAwait(false);
        Log(ok ? T("Управление перехвачено", "Control taken") : msg, ok ? LogLevel.Success : LogLevel.Error);
    }

    private async Task ToggleServiceAsync(ZapretStatus st, TgProxyServiceStatus tg, WarpStatus warp)
    {
        if (!ProcessHelper.IsAdministrator())
        {
            Log(T("Нужны права Администратора", "Administrator rights required"), LogLevel.Warning);
            return;
        }

        if (st.ForeignZapret)
        {
            Ansi.WriteFullFrame(string.Empty, fullClear: true);
            int ans = PickYesNo(
                T("Сейчас запущен сторонний Zapret (например, Flowseal). Остановить его и запустить ZapretFK?",
                  "Another Zapret process/service is active. Stop it and start ZapretFK?"),
                T("Да, перехватить и запустить", "Yes, take over and start"),
                T("Нет, оставить как есть", "No, keep running"));
            if (ans == 0)
            {
                await TakeoverForeignAsync().ConfigureAwait(false);
                (bool startOk, string startMsg) = await _engine.StartAsync(_cfg, asService: true).ConfigureAwait(false);
                string disp = CliConfig.FormatStrategyDisplayName(_cfg.ActiveStrategy);
                Log(startOk ? $"{T("Zapret запущен", "Zapret started")} ({disp})" : startMsg, startOk ? LogLevel.Success : LogLevel.Error);
            }
            else
            {
                Log(T("Запуск отменён: активен сторонний Zapret (Y — перехват)", "Start cancelled: foreign Zapret active (Y to take over)"), LogLevel.Warning);
            }
            return;
        }

        string stratDisp = CliConfig.FormatStrategyDisplayName(_cfg.ActiveStrategy);

        if (st.ServiceRunning || st.WinwsRunning || st.ServiceInstalled)
        {
            Log(T("Остановка Zapret...", "Stopping Zapret..."), LogLevel.Info);
            DrawMainDashboard(st, tg, warp, BuildMainMenuItems(st, tg, warp), _mainSelected, fullClear: false);
            (bool ok, string msg) = await _engine.StopAsync(removeService: true).ConfigureAwait(false);
            string stopLog = !string.IsNullOrWhiteSpace(msg)
                ? msg
                : T("Zapret остановлен", "Zapret stopped");
            Log(stopLog, ok ? LogLevel.Warning : LogLevel.Error);
        }
        else
        {
            EnvironmentHealthReport env = await SystemNetworkService.InspectEnvironmentAsync(checkDefender: false).ConfigureAwait(false);
            if (env.MissingCoreFile != null)
            {
                Ansi.WriteFullFrame(string.Empty, fullClear: true);
                int recChoice = PickYesNo(
                    T($"Отсутствует файл ядра bin\\{env.MissingCoreFile} (возможно, удалил антивирус). Восстановить ядро с GitHub?",
                      $"Missing core file bin\\{env.MissingCoreFile} (antivirus may have removed it). Restore core from GitHub?"),
                    T("Да, восстановить ядро и запустить", "Yes, restore core and start"),
                    T("Нет, вернуться в меню", "No, return to menu"));
                if (recChoice == 0)
                {
                    DefenderExclusionState defState = await SystemNetworkService.GetDefenderExclusionStateAsync().ConfigureAwait(false);
                    if (defState == DefenderExclusionState.NotIncluded)
                    {
                        await SystemNetworkService.AddDefenderExclusionAsync(CliPaths.RootDir, Log, IsEn).ConfigureAwait(false);
                    }
                    Log(T("Восстановление ядра Zapret...", "Restoring Zapret core..."), LogLevel.Info);
                    (bool updOk, string? _, string updMsg) = await UpdatesService.UpdateCoreAsync(_engine, _cfg, Log).ConfigureAwait(false);
                    if (!updOk)
                    {
                        Log(updMsg, LogLevel.Error);
                        return;
                    }
                }
                else
                {
                    Log(SystemNetworkService.FormatBlockingReason(env, IsEn) ?? T("Не хватает файлов ядра", "Missing core files"), LogLevel.Error);
                    return;
                }
            }

            Log($"{T("Запуск Zapret", "Starting Zapret")} ({stratDisp})...", LogLevel.Info);
            DrawMainDashboard(st, tg, warp, BuildMainMenuItems(st, tg, warp), _mainSelected, fullClear: false);
            (bool ok, string msg) = await _engine.StartAsync(_cfg, asService: true).ConfigureAwait(false);
            Log(ok ? $"{T("Zapret запущен", "Zapret started")} ({stratDisp})" : msg, ok ? LogLevel.Success : LogLevel.Error);
        }
    }

    private async Task RestartZapretAsync(ZapretStatus st, TgProxyServiceStatus tg, WarpStatus warp)
    {
        if (!ProcessHelper.IsAdministrator())
        {
            Log(T("Нужны права Администратора", "Administrator rights required"), LogLevel.Warning);
            return;
        }

        if (st.ForeignZapret)
        {
            Log(T("Сначала заберите управление клавишей Y", "Take control with Y first"), LogLevel.Warning);
            return;
        }

        string stratDisp = CliConfig.FormatStrategyDisplayName(_cfg.ActiveStrategy);
        Log($"{T("Перезапуск Zapret", "Restarting Zapret")} ({stratDisp})...", LogLevel.Info);
        DrawMainDashboard(st, tg, warp, BuildMainMenuItems(st, tg, warp), _mainSelected, fullClear: false);

        (bool ok, string msg) = await _engine.StartAsync(_cfg, asService: true).ConfigureAwait(false);
        Log(ok ? $"{T("Zapret перезапущен", "Zapret restarted")} ({stratDisp})" : msg, ok ? LogLevel.Success : LogLevel.Error);
    }
}

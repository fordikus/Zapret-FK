using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using ZapretFK.Cli.Core;

namespace ZapretFK.Cli.Tui;

public sealed partial class MenuApp
{
    private async Task WarpScreenAsync()
    {
        int sel = string.Equals(_cfg.WarpEngineMode, "awg", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        string? notice = null;
        bool noticeOk = true;

        string[] cfLogo = PixelLogo.RenderCloudflareWarpLogo();
        string[] awgLogo = PixelLogo.RenderAmneziaWgLogo();

        static string PadCentered(string styledText, int width)
        {
            int vis = Ansi.VisibleLength(styledText);
            if (vis >= width) return styledText;
            int left = (width - vis) / 2;
            int right = width - vis - left;
            return new string(' ', left) + styledText + new string(' ', right);
        }

        void RenderScreen(WarpStatus wst, string? statusOverride = null)
        {
            (int winW, _) = GetConsoleSize();
            int maxLineLen = Math.Max(30, winW - 3);
            int divLen = Math.Min(64, Math.Max(32, winW - 6));
            int colW = 29;
            int gap = 9;

            var sb = new StringBuilder();
            sb.AppendLine(Ansi.ClearLine);
            sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Text}{Ansi.Bold}WARP{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
            sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Muted}{T("Управление туннелями", "Tunnel management")}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
            sb.AppendLine($"  {Ansi.Line}{new string('─', divLen)}{Ansi.Reset}{Ansi.ClearLine}");

            if (!string.IsNullOrEmpty(statusOverride))
            {
                sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Text}{statusOverride}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
            }
            else if (!string.IsNullOrEmpty(notice))
            {
                string col = noticeOk ? Ansi.Ok : Ansi.Warn;
                string mark = noticeOk ? Ansi.Check : "!";
                sb.AppendLine(Ansi.TruncateVisible($"  {col}{mark} {notice}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
            }
            else
            {
                sb.AppendLine(Ansi.ClearLine);
            }

            sb.AppendLine(Ansi.ClearLine);

            int logoRows = Math.Max(cfLogo.Length, awgLogo.Length);
            for (int r = 0; r < logoRows; r++)
            {
                string l1 = r < cfLogo.Length ? PadCentered(cfLogo[r], colW) : new string(' ', colW);
                string l2 = r < awgLogo.Length ? PadCentered(awgLogo[r], colW) : new string(' ', colW);
                sb.AppendLine(Ansi.TruncateVisible($"  {l1}{new string(' ', gap)}{l2}", maxLineLen) + Ansi.ClearLine);
            }

            sb.AppendLine(Ansi.ClearLine);

            string cfTitle = $"{Ansi.Text}{Ansi.Bold}Cloudflare WARP{Ansi.Reset}";
            string awgTitle = $"{Ansi.Text}{Ansi.Bold}AmneziaWG{Ansi.Reset}";
            sb.AppendLine(Ansi.TruncateVisible($"  {PadCentered(cfTitle, colW)}{new string(' ', gap)}{PadCentered(awgTitle, colW)}", maxLineLen) + Ansi.ClearLine);
            sb.AppendLine(Ansi.ClearLine);

            string FormatColBtn(int idx, bool running)
            {
                string actionWord = running ? T("Остановить", "Stop") : T("Запустить", "Start");
                if (_cfg.UseArrowNavigation)
                {
                    return idx == sel
                        ? $"{Ansi.Accent}{Ansi.Bold}[ {actionWord} ]{Ansi.Reset}"
                        : $"{Ansi.Text}  {actionWord}  {Ansi.Reset}";
                }
                return $"{Ansi.Accent}{idx + 1}.{Ansi.Reset} {Ansi.Text}{actionWord}{Ansi.Reset}";
            }

            string b1 = PadCentered(FormatColBtn(0, wst.UsqueServiceRunning), colW);
            string b2 = PadCentered(FormatColBtn(1, wst.AmneziaServiceRunning), colW);
            sb.AppendLine(Ansi.TruncateVisible($"  {b1}{new string(' ', gap)}{b2}", maxLineLen) + Ansi.ClearLine);

            sb.AppendLine(Ansi.ClearLine);
            string footer = _cfg.UseArrowNavigation
                ? T("←/→ Выбор   Enter Применить   Esc Назад", "←/→ Select   Enter Apply   Esc Back")
                : T("1-2 Выбор   Esc Назад", "1-2 Select   Esc Back");
            AppendFooter(sb, winW, footer);
            Ansi.WriteFullFrame(sb.ToString(), fullClear: true);
        }

        while (true)
        {
            WarpStatus wst = await _warpManager.GetStatusAsync().ConfigureAwait(false);
            RenderScreen(wst);

            if (Console.IsInputRedirected)
            {
                return;
            }

            int pick = -1;
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Escape) return;

                if (key.KeyChar == '1' || key.Key == ConsoleKey.D1 || key.Key == ConsoleKey.NumPad1)
                {
                    sel = 0;
                    pick = 0;
                    break;
                }
                if (key.KeyChar == '2' || key.Key == ConsoleKey.D2 || key.Key == ConsoleKey.NumPad2)
                {
                    sel = 1;
                    pick = 1;
                    break;
                }

                if (_cfg.UseArrowNavigation)
                {
                    if (key.Key is ConsoleKey.LeftArrow or ConsoleKey.UpArrow)
                    {
                        sel = 0;
                        RenderScreen(wst);
                        continue;
                    }
                    if (key.Key is ConsoleKey.RightArrow or ConsoleKey.DownArrow)
                    {
                        sel = 1;
                        RenderScreen(wst);
                        continue;
                    }
                    if (key.Key == ConsoleKey.Enter)
                    {
                        pick = sel;
                        break;
                    }
                }
            }

            notice = null;
            if (pick == 0)
            {
                if (wst.UsqueServiceRunning)
                {
                    RenderScreen(wst, T("Остановка Cloudflare WARP...", "Stopping Cloudflare WARP..."));
                    (bool ok, string msg) = await _warpManager.StopCloudflareWarpAsync(_cfg, Log).ConfigureAwait(false);
                    notice = msg;
                    noticeOk = ok;
                }
                else
                {
                    await PromptStopZapretBeforeWarpIfRunningAsync().ConfigureAwait(false);
                    RenderScreen(wst, T("Запуск Cloudflare WARP...", "Starting Cloudflare WARP..."));
                    (bool ok, string msg) = await _warpManager.StartCloudflareWarpAsync(
                        _cfg,
                        Log,
                        progress => RenderScreen(wst, progress)).ConfigureAwait(false);
                    notice = msg;
                    noticeOk = ok;
                    if (ok)
                    {
                        await WarnIfZapretRunningAlongsideWarpAsync().ConfigureAwait(false);
                    }
                }
            }
            else if (pick == 1)
            {
                if (wst.AmneziaServiceRunning)
                {
                    RenderScreen(wst, T("Остановка AmneziaWG...", "Stopping AmneziaWG..."));
                    (bool ok, string msg) = await _warpManager.StopAmneziaWgAsync(_cfg, Log).ConfigureAwait(false);
                    notice = msg;
                    noticeOk = ok;
                }
                else
                {
                    await PromptStopZapretBeforeWarpIfRunningAsync().ConfigureAwait(false);
                    RenderScreen(wst, T("Запуск AmneziaWG и подбор лучшего узла...", "Starting AmneziaWG and picking best endpoint..."));
                    (bool ok, string msg) = await _warpManager.StartAmneziaWgAsync(
                        _cfg,
                        Log,
                        progress => RenderScreen(wst, progress)).ConfigureAwait(false);
                    notice = msg;
                    noticeOk = ok;
                    if (ok)
                    {
                        await WarnIfZapretRunningAlongsideWarpAsync().ConfigureAwait(false);
                    }
                }
            }
        }
    }

    private async Task PromptStopZapretBeforeWarpIfRunningAsync()
    {
        ZapretStatus st = await _engine.GetStatusAsync().ConfigureAwait(false);
        if (!st.ServiceRunning && !st.WinwsRunning)
        {
            return;
        }

        Ansi.WriteFullFrame(string.Empty, fullClear: true);
        int choice = PickYesNo(
            T("Zapret сейчас активен. Остановить Zapret на время работы WARP? (Иначе сайты внутри WARP могут сбоить)",
              "Zapret is currently running. Stop Zapret while using WARP? (Otherwise sites inside WARP may break)"),
            T("Да, остановить Zapret (рекомендуется)", "Yes, stop Zapret (recommended)"),
            T("Нет, оставить оба включёнными", "No, keep both running"));
        if (choice == 0)
        {
            await _engine.StopAsync(removeService: true).ConfigureAwait(false);
            Log(T("Zapret остановлен на время WARP", "Zapret stopped for WARP"), LogLevel.Info);
        }
    }

    private async Task WarnIfZapretRunningAlongsideWarpAsync()
    {
        ZapretStatus st = await _engine.GetStatusAsync().ConfigureAwait(false);
        if (st.ServiceRunning || st.WinwsRunning)
        {
            Log(T(
                "WARP включён вместе с Zapret — при сбоях сайтов остановите Zapret",
                "WARP active alongside Zapret — stop Zapret if websites break"),
                LogLevel.Warning);
        }
    }

    private async Task TgProxyScreenAsync()
    {
        int sel = 0;
        string? notice = null;
        bool noticeOk = true;

        while (true)
        {
            TgProxyServiceStatus st = await _tgManager.GetStatusAsync(_cfg).ConfigureAwait(false);

            bool tgOn = st.ServiceRunning || st.PortListening;
            bool svcRunning = st.ServiceRunning;
            string statusLine = tgOn
                ? $"{Ansi.Ok}{Ansi.DotOn} {T("Прокси включён", "Proxy active")}{Ansi.Reset}  {Ansi.Line}·{Ansi.Reset}  {Ansi.Muted}{st.Host}:{st.Port}{Ansi.Reset}"
                : $"{Ansi.Err}{Ansi.DotOff} {T("Прокси выключен", "Proxy stopped")}{Ansi.Reset}  {Ansi.Line}·{Ansi.Reset}  {Ansi.Muted}{st.Host}:{st.Port}{Ansi.Reset}";
            string subtitle = string.IsNullOrEmpty(notice)
                ? statusLine
                : (noticeOk
                    ? $"{Ansi.Ok}{Ansi.Check} {notice}{Ansi.Reset}"
                    : $"{Ansi.Warn}! {notice}{Ansi.Reset}");

            int choice = PickArrowMenu(
                "TELEGRAM PROXY · MTPROTO WS",
                subtitle,
                () =>
                [
                    FormatAlignedOption(T("Служба прокси", "Proxy service"), 16, svcRunning ? T("остановить", "stop") : T("запустить", "start"), svcRunning ? Ansi.Err : Ansi.Ok, 12, svcRunning ? T("Остановить фоновую службу прокси", "Stop background proxy service") : T("Запустить фоновую службу прокси", "Start background proxy service")),
                    FormatAlignedOption(T("Открыть Telegram", "Open Telegram"), 16, T("подключить", "connect"), Ansi.Text, 12, T("Применить прокси в Telegram Desktop", "Apply proxy in Telegram Desktop")),
                    FormatAlignedOption(T("Ссылка tg://", "Link tg://"), 16, T("скопировать", "copy"), Ansi.Text, 12, T("Копировать ссылку в буфер обмена", "Copy link to clipboard")),
                    FormatAlignedOption(T("Автозапуск Win", "Win Autostart"), 16, _cfg.TgAutoStart ? T("вкл", "on") : T("выкл", "off"), _cfg.TgAutoStart ? Ansi.Ok : Ansi.Err, 12, T("Автостарт фоновой службы с Windows", "Start proxy service with Windows")),
                    FormatAlignedOption(T("Порт прокси", "Proxy port"), 16, _cfg.TgPort.ToString(), Ansi.Text, 12, T("Локальный порт (по умолч. 1443)", "Local port (default 1443)"))
                ],
                sel);

            if (choice < 0) return;
            sel = choice;
            notice = null;

            if (choice == 0)
            {
                if (svcRunning)
                {
                    _cfg.TgEnabled = false;
                    _cfg.Save();
                    (bool ok, string msg) = await _tgManager.StopAsync(disableAutostart: false).ConfigureAwait(false);
                    notice = msg;
                    noticeOk = ok;
                    Log(msg, ok ? LogLevel.Info : LogLevel.Warning);
                }
                else
                {
                    _cfg.TgEnabled = true;
                    _cfg.Save();
                    (bool ok, string msg) = await _tgManager.StartAsync(_cfg).ConfigureAwait(false);
                    notice = msg;
                    noticeOk = ok;
                    Log(msg, ok ? LogLevel.Success : LogLevel.Warning);
                }
            }
            else if (choice == 1)
            {
                string link = _cfg.BuildTgLink();
                await CopyTextToClipboardAsync(link).ConfigureAwait(false);
                bool launched = false;
                try
                {
                    Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                    launched = true;
                }
                catch
                {
                }

                if (launched)
                {
                    notice = T("Открываем в Telegram (ссылка также скопирована в буфер).", "Opening in Telegram (link copied to clipboard).");
                    noticeOk = true;
                    Log(T("ТГ Прокси открыт в Telegram", "Opened in Telegram"), LogLevel.Info);
                }
                else
                {
                    notice = T("Ссылка tg:// скопирована — вставьте её в Telegram.", "tg:// link copied — paste it into Telegram.");
                    noticeOk = true;
                }
            }
            else if (choice == 2)
            {
                string link = _cfg.BuildTgLink();
                bool copied = await CopyTextToClipboardAsync(link).ConfigureAwait(false);
                notice = copied
                    ? $"{T("Скопировано", "Copied")}: {link}"
                    : $"{T("Ссылка", "Link")}: {link}";
                noticeOk = copied;
                if (copied) Log(T("Ссылка ТГ Прокси скопирована", "TG Proxy link copied"), LogLevel.Success);
            }
            else if (choice == 3)
            {
                _cfg.TgAutoStart = !_cfg.TgAutoStart;
                _cfg.Save();

                (bool ok, string msg) = await _tgManager.SyncAutostartAsync(_cfg.TgAutoStart).ConfigureAwait(false);
                Log(msg, ok ? LogLevel.Info : LogLevel.Warning);
                notice = msg;
                noticeOk = ok;
            }
            else if (choice == 4)
            {
                string? rawPort = PromptInputLine(
                    T("ПОРТ TELEGRAM ПРОКСИ", "TELEGRAM PROXY PORT"),
                    T("Введите порт (1..65535, стандартно 1443)", "Enter port (1..65535, default 1443)"),
                    _cfg.TgPort.ToString());
                if (rawPort != null)
                {
                    if (int.TryParse(rawPort.Trim(), out int newPort) && newPort is >= 1 and <= 65535)
                    {
                        _cfg.TgPort = newPort;
                        _cfg.Save();
                        (bool ok, string msg) = (_cfg.TgAutoStart && _cfg.TgEnabled)
                            ? (st.ServiceRunning
                                ? await _tgManager.RestartIfRunningAsync(_cfg).ConfigureAwait(false)
                                : await _tgManager.StartAsync(_cfg).ConfigureAwait(false))
                            : await _tgManager.RestartIfRunningAsync(_cfg).ConfigureAwait(false);
                        notice = $"{T("Порт", "Port")} {newPort}: {msg}";
                        noticeOk = ok;
                        Log(notice, ok ? LogLevel.Success : LogLevel.Warning);
                    }
                    else
                    {
                        notice = T("Некорректный порт: укажите число от 1 до 65535.", "Invalid port: enter a number from 1 to 65535.");
                        noticeOk = false;
                    }
                }
            }
        }
    }
}

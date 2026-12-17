using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using ZapretFK.Cli.Core;

namespace ZapretFK.Cli.Tui;

public sealed partial class MenuApp
{
    private async Task FiltersScreenAsync()
    {
        int sel = 0;
        while (true)
        {
            ZapretStatus st = await _engine.GetStatusAsync().ConfigureAwait(false);
            bool win11Opt = await SystemNetworkService.IsWinDivertNetworkOptimizationActiveAsync().ConfigureAwait(false);
            DnsStatusInfo dnsInfo = await DnsService.GetActiveDnsInfoAsync(!IsEn).ConfigureAwait(false);
            bool ytWsOn = !string.Equals(_cfg.YoutubeWsLabel, "disabled", StringComparison.OrdinalIgnoreCase);
            int choice = PickArrowMenu(
                T("ФИЛЬТРЫ И СЕТЬ", "FILTERS & NETWORK"),
                PickHint("Нажмите Enter для переключения", "Press Enter to toggle", "Нажмите цифру для переключения", "Press a digit to toggle"),
                () =>
                [
                    FormatAlignedOption("Game Filter", 15, _cfg.GameFilterLabel, Ansi.Text, 10, T("Обход для онлайн-игр", "Bypass for online games")),
                    FormatAlignedOption("IPSet Filter", 15, _cfg.IpSetLabel, Ansi.Text, 10, T("Обход по базе IP или всех сайтов", "IP list or all-traffic filtering")),
                    FormatAlignedOption("YouTube WS", 15, ytWsOn ? T("вкл", "on") : T("выкл", "off"), ytWsOn ? Ansi.Ok : Ansi.Err, 10, T($"Ускорение видео YouTube ({_cfg.YoutubeWsLabel})", $"YouTube video boost ({_cfg.YoutubeWsLabel})")),
                    FormatAlignedOption(T("Блокировка QUIC", "Block QUIC"), 15, st.QuicBlocked ? T("включена", "enabled") : T("выключена", "disabled"), st.QuicBlocked ? Ansi.Ok : Ansi.Err, 10, T("Помогает, если тормозит YouTube", "Helps if YouTube buffers")),
                    FormatAlignedOption(T("Сброс кэша DNS", "Flush DNS"), 15, _cfg.FlushDnsOnStart ? T("вкл", "on") : T("выкл", "off"), _cfg.FlushDnsOnStart ? Ansi.Ok : Ansi.Err, 10, T("Очистка сетевого кэша при запуске", "Clear DNS cache on start")),
                    FormatAlignedOption(T("Фикс сети Win11", "Win11 Net Fix"), 15, win11Opt ? T("включён", "enabled") : T("выкл", "off"), win11Opt ? Ansi.Ok : Ansi.Muted, 10, T("Стабильная работа драйвера Win 11", "Stable WinDivert on Win 11")),
                    FormatAlignedOption(T("DNS сервер", "DNS Server"), 15, dnsInfo.DisplayName, dnsInfo.IsDhcp ? Ansi.Text : Ansi.Ok, 10, T("Смена DNS и проверка пинга", "Change DNS & ping check"))
                ],
                sel);

            if (choice < 0) return;
            sel = choice;

            if (choice == 0)
            {
                int mode = PickArrowMenu(
                    "GAME FILTER",
                    T("Выберите режим обхода для онлайн-игр", "Select bypass mode for online games"),
                    () =>
                    [
                        $"{("disabled"),-12} : {Ansi.Muted}{T("Отключён", "Disabled")}{Ansi.Reset}{(_cfg.GameFilterMode == 0 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}",
                        $"{("TCP+UDP"),-12} : {Ansi.Muted}{T("Для всех онлайн-игр", "All online games")}{Ansi.Reset}{(_cfg.GameFilterMode == 1 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}",
                        $"{("TCP"),-12} : {Ansi.Muted}{T("Только игровой TCP-трафик", "Game TCP traffic only")}{Ansi.Reset}{(_cfg.GameFilterMode == 2 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}",
                        $"{("UDP"),-12} : {Ansi.Muted}{T("Только игровой UDP и голос", "Game UDP and voice only")}{Ansi.Reset}{(_cfg.GameFilterMode == 3 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}"
                    ],
                    _cfg.GameFilterMode);
                if (mode >= 0 && mode < 4 && mode != _cfg.GameFilterMode)
                {
                    _cfg.GameFilterMode = mode;
                    _cfg.Save();
                    _engine.GenerateFlowsealBatchFiles(_cfg);
                    Log($"{T("Игровой фильтр", "Game Filter")}: {_cfg.GameFilterLabel}", LogLevel.Info);
                    if (st.ServiceRunning || st.WinwsRunning)
                    {
                        await _engine.StartAsync(_cfg, asService: true).ConfigureAwait(false);
                    }
                }
            }
            else if (choice == 1)
            {
                int mode = PickArrowMenu(
                    "IPSET FILTER",
                    T("Выберите режим фильтрации по IP-адресам", "Select IP address filtering mode"),
                    () =>
                    [
                        $"{("none"),-12} : {Ansi.Muted}{T("Только сайты из списков", "Listed domains only")}{Ansi.Reset}{(_cfg.IpSetMode == 0 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}",
                        $"{("loaded"),-12} : {Ansi.Muted}{T("Сайты и база IP-адресов", "Domains + IP database")}{Ansi.Reset}{(_cfg.IpSetMode == 1 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}",
                        $"{("any"),-12} : {Ansi.Muted}{T("Весь трафик без списка IP", "All traffic without IP list")}{Ansi.Reset}{(_cfg.IpSetMode == 2 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}"
                    ],
                    _cfg.IpSetMode);
                if (mode >= 0 && mode < 3 && mode != _cfg.IpSetMode)
                {
                    _cfg.IpSetMode = mode;
                    ZapretEngine.ApplyIpSetMode(_cfg.IpSetMode);
                    _cfg.Save();
                    Log($"{T("IPSet фильтр", "IPSet Filter")}: {_cfg.IpSetLabel}", LogLevel.Info);
                    if (st.ServiceRunning || st.WinwsRunning)
                    {
                        await _engine.StartAsync(_cfg, asService: true).ConfigureAwait(false);
                    }
                }
            }
            else if (choice == 2)
            {
                string[] ytModes = ["ws-disorder", "ws-disorder2", "ws-fake", "disabled"];
                int curIdx = Math.Max(0, Array.IndexOf(ytModes, _cfg.YoutubeWsLabel));
                int mode = PickArrowMenu(
                    "YOUTUBE WS · GOOGLEVIDEO",
                    T("Выберите режим wssize-обхода видеосерверов YouTube", "Select YouTube video wssize bypass mode"),
                    () =>
                    [
                        $"{"ws-disorder",-12} : {Ansi.Muted}{T("Рекомендуемый режим Flowseal 2.0", "Recommended Flowseal 2.0 mode")}{Ansi.Reset}{(curIdx == 0 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}",
                        $"{"ws-disorder2",-12} : {Ansi.Muted}{T("Расширенный multidisorder", "Extended multidisorder")}{Ansi.Reset}{(curIdx == 1 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}",
                        $"{"ws-fake",-12} : {Ansi.Muted}{T("Fake-пакет + multidisorder", "Fake packet + multidisorder")}{Ansi.Reset}{(curIdx == 2 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}",
                        $"{"disabled",-12} : {Ansi.Muted}{T("Отключён", "Disabled")}{Ansi.Reset}{(curIdx == 3 ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}"
                    ],
                    curIdx);
                if (mode >= 0 && mode < ytModes.Length && ytModes[mode] != _cfg.YoutubeWsLabel)
                {
                    _cfg.YoutubeWsMode = ytModes[mode];
                    _cfg.Save();
                    _engine.GenerateFlowsealBatchFiles(_cfg);
                    Log($"YouTube WS: {_cfg.YoutubeWsLabel}", LogLevel.Info);
                    if (st.ServiceRunning || st.WinwsRunning)
                    {
                        await _engine.StartAsync(_cfg, asService: true).ConfigureAwait(false);
                    }
                }
            }
            else if (choice == 3)
            {
                _cfg.DisableQuic = !st.QuicBlocked;
                _cfg.Save();
                bool ok = await ZapretEngine.SetQuicFirewallRuleAsync(_cfg.DisableQuic).ConfigureAwait(false);
                Log(ok ? $"QUIC UDP:443 -> {(_cfg.DisableQuic ? "Blocked" : "Open")}" : T("Ошибка настройки правила Брандмауэра QUIC", "Failed to update QUIC firewall rule"), ok ? LogLevel.Info : LogLevel.Error);
            }
            else if (choice == 4)
            {
                _cfg.FlushDnsOnStart = !_cfg.FlushDnsOnStart;
                _cfg.Save();
            }
            else if (choice == 5)
            {
                Console.WriteLine($"\n  {Ansi.Muted}{T("Применяю параметры сети Windows (LSO/RSC и TCP)...", "Applying Windows network parameters (LSO/RSC & TCP)...")}{Ansi.Reset}");
                bool ok = await SystemNetworkService.ApplyWinDivertNetworkOptimizationAsync(!win11Opt, Log).ConfigureAwait(false);
                if (!ok)
                {
                    Log(T("Не удалось изменить параметры сети.", "Failed to modify network settings."), LogLevel.Error);
                }
            }
            else if (choice == 6)
            {
                await DnsScreenAsync().ConfigureAwait(false);
            }
        }
    }

    private string FormatDnsPingBadge(string id, IReadOnlyDictionary<string, (string Text, int PingMs)> pings)
    {
        if (!pings.TryGetValue(id, out var p))
        {
            return $"{Ansi.Muted}{"...",8}{Ansi.Reset}";
        }

        string col = p.PingMs switch
        {
            <= 0 => Ansi.Err,
            < 50 => Ansi.Ok,
            < 150 => Ansi.Warn,
            _ => Ansi.Err
        };
        return $"{col}{p.Text,8}{Ansi.Reset}";
    }

    private string RenderDnsScreenFrame(
        DnsStatusInfo info,
        IReadOnlyDictionary<string, (string Text, int PingMs)> pings,
        int sel,
        string? notice,
        bool noticeOk,
        string? statusOverride = null)
    {
        (int winW, _) = GetConsoleSize();
        int maxLineLen = Math.Max(30, winW - 3);
        int divLen = Math.Min(64, Math.Max(32, winW - 6));
        int subDivLen = Math.Min(48, divLen);

        string curDnsDetail = info.Servers.Length > 0
            ? $"{info.DisplayName} ({info.Servers[0]})"
            : info.DisplayName;

        var sb = new StringBuilder();
        sb.AppendLine(Ansi.ClearLine);
        sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Text}{Ansi.Bold}{T("DNS СЕРВЕР И ПИНГ", "DNS SERVER & PING")}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
        sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Muted}{T("Адаптер", "Adapter")}: {info.AdapterName}  {Ansi.Line}·{Ansi.Reset}  {Ansi.Muted}{T("Текущий", "Current")}: {curDnsDetail}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
        sb.AppendLine($"  {Ansi.Line}{new string('─', divLen)}{Ansi.Reset}{Ansi.ClearLine}");

        if (!string.IsNullOrEmpty(statusOverride))
        {
            sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Muted}{statusOverride}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
        }
        else if (!string.IsNullOrEmpty(notice))
        {
            string col = noticeOk ? Ansi.Ok : Ansi.Err;
            string mark = noticeOk ? Ansi.Check : "!";
            sb.AppendLine(Ansi.TruncateVisible($"  {col}{mark} {notice}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
        }
        else
        {
            sb.AppendLine(Ansi.ClearLine);
        }

        string FormatItemRow(int idx, string content)
        {
            if (_cfg.UseArrowNavigation)
            {
                string prefix = idx == sel ? $"{Ansi.Accent}{Ansi.Arrow} {Ansi.Reset}" : "  ";
                return Ansi.TruncateVisible($"  {prefix}{idx + 1}. {content}", maxLineLen) + Ansi.ClearLine;
            }
            return Ansi.TruncateVisible($"   {Ansi.Accent}{idx + 1}.{Ansi.Reset} {Ansi.Text}{content}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine;
        }

        string dhcpStatus = info.IsDhcp
            ? $"{Ansi.Ok}{Ansi.DotOn} {T("активен", "active")}{Ansi.Reset}"
            : string.Empty;
        sb.AppendLine(FormatItemRow(0, $"{T("По умолчанию (DHCP)", "Default (DHCP)"),-20} : {Ansi.Muted}{T("автоматический", "automatic"),-14}{Ansi.Reset}  {dhcpStatus}"));
        sb.AppendLine($"  {Ansi.Line}{new string('─', subDivLen)}{Ansi.Reset}{Ansi.ClearLine}");

        for (int pIdx = 0; pIdx < DnsService.Presets.Length; pIdx++)
        {
            DnsPresetInfo preset = DnsService.Presets[pIdx];
            string name = IsEn ? preset.NameEn : preset.NameRu;
            bool isActive = !info.IsDhcp && string.Equals(info.PresetId, preset.Id, StringComparison.OrdinalIgnoreCase);
            string activeMark = isActive ? $"  {Ansi.Ok}{Ansi.DotOn} {T("активен", "active")}{Ansi.Reset}" : string.Empty;
            sb.AppendLine(FormatItemRow(pIdx + 1, $"{name,-20} : {Ansi.Text}{preset.Primary,-14}{Ansi.Reset}  {Ansi.Line}·{Ansi.Reset} {FormatDnsPingBadge(preset.Id, pings)}{activeMark}"));
        }

        sb.AppendLine(Ansi.ClearLine);
        int maxNum = DnsService.Presets.Length + 1;
        string footer = _cfg.UseArrowNavigation
            ? T("↑/↓ Выбор   Enter Применить   R Пинг   Esc Назад", "↑/↓ Select   Enter Apply   R Ping   Esc Back")
            : T($"1-{maxNum} Применить   R Пинг   Esc Назад", $"1-{maxNum} Apply   R Ping   Esc Back");
        AppendFooter(sb, winW, footer);
        return sb.ToString();
    }

    private async Task DnsScreenAsync()
    {
        int sel = 0;
        string? notice = null;
        bool noticeOk = true;
        var pings = new Dictionary<string, (string Text, int PingMs)>(StringComparer.OrdinalIgnoreCase);

        DnsStatusInfo curInfo = await DnsService.GetActiveDnsInfoAsync(!IsEn).ConfigureAwait(false);
        Ansi.WriteFullFrame(RenderDnsScreenFrame(curInfo, pings, sel, notice, noticeOk, T("Замеряю пинг DNS-серверов...", "Measuring DNS server pings...")), fullClear: true);
        pings = await DnsService.MeasurePresetsPingAsync(!IsEn).ConfigureAwait(false);

        int totalItems = DnsService.Presets.Length + 1;
        while (true)
        {
            curInfo = await DnsService.GetActiveDnsInfoAsync(!IsEn).ConfigureAwait(false);
            Ansi.WriteFullFrame(RenderDnsScreenFrame(curInfo, pings, sel, notice, noticeOk), fullClear: true);

            if (Console.IsInputRedirected) return;

            int pick = -1;
            bool refreshPing = false;
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Escape) return;

                if (IsRefreshKey(key))
                {
                    refreshPing = true;
                    break;
                }

                if (_cfg.UseArrowNavigation)
                {
                    if (key.Key == ConsoleKey.UpArrow)
                    {
                        sel = (sel - 1 + totalItems) % totalItems;
                        Ansi.WriteFullFrame(RenderDnsScreenFrame(curInfo, pings, sel, notice, noticeOk), fullClear: true);
                    }
                    else if (key.Key == ConsoleKey.DownArrow)
                    {
                        sel = (sel + 1) % totalItems;
                        Ansi.WriteFullFrame(RenderDnsScreenFrame(curInfo, pings, sel, notice, noticeOk), fullClear: true);
                    }
                    else if (key.Key == ConsoleKey.Enter)
                    {
                        pick = sel;
                        break;
                    }
                }
                else if (TryGetMenuDigitKey(key, totalItems, out int num))
                {
                    pick = num - 1;
                    sel = pick;
                    break;
                }
            }

            if (refreshPing)
            {
                Ansi.WriteFullFrame(RenderDnsScreenFrame(curInfo, pings, sel, notice, noticeOk, T("Перемеряю пинг DNS-серверов...", "Re-measuring DNS pings...")), fullClear: true);
                pings = await DnsService.MeasurePresetsPingAsync(!IsEn).ConfigureAwait(false);
                notice = T("Пинг обновлён.", "Pings updated.");
                noticeOk = true;
                continue;
            }

            if (pick == 0)
            {
                Ansi.WriteFullFrame(RenderDnsScreenFrame(curInfo, pings, sel, notice, noticeOk, T("Сброс DNS на DHCP...", "Resetting DNS to DHCP...")), fullClear: true);
                (bool ok, string adapter, string? err) = await DnsService.ResetToDhcpAsync(curInfo.AdapterName).ConfigureAwait(false);
                noticeOk = ok;
                notice = ok
                    ? T($"DNS сброшен на DHCP ({adapter}).", $"DNS reset to DHCP ({adapter}).")
                    : (err ?? T("Не удалось сбросить DNS.", "Failed to reset DNS."));
                Log(notice, ok ? LogLevel.Success : LogLevel.Error);
            }
            else if (pick >= 1 && pick <= DnsService.Presets.Length)
            {
                DnsPresetInfo preset = DnsService.Presets[pick - 1];
                string presetName = IsEn ? preset.NameEn : preset.NameRu;
                Ansi.WriteFullFrame(RenderDnsScreenFrame(curInfo, pings, sel, notice, noticeOk, T($"Применяю DNS {presetName}...", $"Applying {presetName} DNS...")), fullClear: true);
                (bool ok, string adapter, string? err) = await DnsService.ApplyDnsAsync(preset.Primary, preset.Secondary, curInfo.AdapterName, preset.DohTemplate).ConfigureAwait(false);
                noticeOk = ok;
                string dohSuffix = DnsService.IsWindows11OrNewer() && !string.IsNullOrWhiteSpace(preset.DohTemplate) ? " + DoH" : string.Empty;
                notice = ok
                    ? T($"DNS: {presetName} ({preset.Primary}{dohSuffix}) на {adapter}", $"DNS: {presetName} ({preset.Primary}{dohSuffix}) on {adapter}")
                    : (err ?? T("Не удалось применить DNS.", "Failed to apply DNS."));
                Log(notice, ok ? LogLevel.Success : LogLevel.Error);
            }
        }
    }

    private void ListsScreen()
    {
        (string FileName, string Desc)[] listEntries =
        [
            ("list-general-user.txt", T("Свои сайты для обхода", "Custom bypass domains")),
            ("list-exclude-user.txt", T("Свои сайты без обхода", "Custom excluded domains")),
            ("ipset-exclude-user.txt", T("Свои IP без обхода", "Custom excluded IPs")),
            ("list-general.txt", T("Общий список сайтов", "General domain list"))
        ];
        int sel = 0;
        while (true)
        {
            int choice = PickArrowMenu(
                T("СПИСКИ ДОМЕНОВ И IP", "DOMAIN & IP LISTS"),
                PickHint("Нажмите Enter, чтобы открыть файл в Блокноте", "Press Enter to open file in Notepad", "Нажмите цифру, чтобы открыть файл в Блокноте", "Press a digit to open file in Notepad"),
                () =>
                {
                    var items = new List<string>();
                    foreach ((string f, string desc) in listEntries)
                    {
                        items.Add($"{f,-23} : {Ansi.Muted}{desc}{Ansi.Reset}");
                    }
                    items.Add($"{"hosts",-23} : {Ansi.Muted}{T("Системный файл Windows", "Windows system file")}{Ansi.Reset}");
                    return items.ToArray();
                },
                sel);

            if (choice < 0) return;
            sel = choice;

            if (choice < 4)
            {
                string fileName = listEntries[choice].FileName;
                string p = Path.Combine(CliPaths.ListsDir, fileName);
                if (!File.Exists(p)) File.WriteAllText(p, string.Empty, new UTF8Encoding(false));
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{p}\"") { UseShellExecute = true });
                Log($"{T("Открыт список", "Opened list")}: {fileName}", LogLevel.Info);
            }
            else if (choice == 4)
            {
                string hostsPath = CliPaths.HostsFilePath;
                if (File.Exists(hostsPath))
                {
                    Process.Start(new ProcessStartInfo("notepad.exe", $"\"{hostsPath}\"") { UseShellExecute = true });
                    Log($"{T("Открыт список", "Opened list")}: hosts", LogLevel.Info);
                }
                else
                {
                    Log(T("Системный файл hosts не найден.", "System hosts file not found."), LogLevel.Warning);
                }
            }
        }
    }
}

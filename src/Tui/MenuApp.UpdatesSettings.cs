using System;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using ZapretFK.Cli.Core;

namespace ZapretFK.Cli.Tui;

public sealed partial class MenuApp
{
    private string RenderSettingsScreenFrame(DefenderExclusionState? defState, int selected)
    {
        string langDisplay = IsEn ? "English" : "Русский";
        (string defLabel, string defColor, string defDesc) = defState switch
        {
            null => (T("проверка...", "checking..."), Ansi.Muted, T("Проверяю исключения Defender...", "Checking Defender exclusions...")),
            DefenderExclusionState.Included => (T("добавлено", "included"), Ansi.Ok, T("Папка в исключениях Defender", "Folder excluded in Defender")),
            DefenderExclusionState.NotIncluded => (T("не добавлено", "missing"), Ansi.Warn, T("Добавить папку в исключения Defender", "Add folder to Defender exclusions")),
            DefenderExclusionState.DefenderDisabled => (T("отключён", "off"), Ansi.Muted, T("Служба Defender не активна", "Defender service inactive")),
            _ => (T("добавить", "add"), Ansi.Text, T("Добавить папку в исключения Defender", "Add folder to Defender exclusions"))
        };

        string[] items =
        [
            FormatAlignedOption(T("Язык интерфейса", "Language"), 17, langDisplay, Ansi.Text, 13, T("Русский / English", "Russian / English")),
            FormatAlignedOption(
                T("Упр. стрелочками", "Arrow controls"),
                17,
                _cfg.UseArrowNavigation ? T("вкл", "on") : T("выкл", "off"),
                _cfg.UseArrowNavigation ? Ansi.Ok : Ansi.Muted,
                13,
                _cfg.UseArrowNavigation
                    ? T("Выбор стрелками ↑/↓ и Enter", "Navigate with ↑/↓ and Enter")
                    : T("Выбор цифрами (по умолчанию)", "Navigate with digits (default)")),
            FormatAlignedOption(T("Автозапуск Zapret", "Zapret Autostart"), 17, _cfg.AutostartService ? T("вкл", "on") : T("выкл", "off"), _cfg.AutostartService ? Ansi.Ok : Ansi.Muted, 13, T("Автостарт службы zapret с Windows", "Start zapret service with Windows")),
            FormatAlignedOption(T("Автопроверка обн.", "Startup Updates"), 17, _cfg.CheckUpdatesOnStart ? T("вкл", "on") : T("выкл", "off"), _cfg.CheckUpdatesOnStart ? Ansi.Ok : Ansi.Muted, 13, T("Искать обновления при открытии", "Check for updates on launch")),
            FormatAlignedOption(T("Искл. Defender", "Defender Excl."), 17, defLabel, defColor, 13, defDesc),
            FormatAlignedOption(T("Сброс настроек", "Reset Defaults"), 17, T("выполнить", "reset"), Ansi.Muted, 13, T("Вернуть стандартные параметры", "Restore default settings"))
        ];

        (int winW, _) = GetConsoleSize();
        int maxLineLen = Math.Max(30, winW - 3);
        int divLen = Math.Min(74, Math.Max(10, winW - 4));
        string subtitle = PickHint("Нажмите Enter для изменения параметра", "Press Enter to change setting", "Нажмите цифру для изменения параметра", "Press a digit to change setting");

        var sb = new StringBuilder();
        sb.AppendLine(Ansi.ClearLine);
        sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Text}{Ansi.Bold}{T("НАСТРОЙКИ", "SETTINGS")}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
        sb.AppendLine(Ansi.TruncateVisible($"  {Ansi.Muted}{subtitle}{Ansi.Reset}", maxLineLen) + Ansi.ClearLine);
        sb.AppendLine($"  {Ansi.Line}{new string('─', divLen)}{Ansi.Reset}{Ansi.ClearLine}");
        sb.AppendLine(Ansi.ClearLine);

        for (int i = 0; i < items.Length; i++)
        {
            string row = Ansi.TruncateVisible(FormatMenuRow(items[i], i, items.Length, i == selected), maxLineLen);
            sb.AppendLine(Ansi.SupportsAnsi ? row + Ansi.ClearLine : row.PadRight(maxLineLen));
        }

        sb.AppendLine(Ansi.ClearLine);
        string footer = _cfg.UseArrowNavigation
            ? T("↑/↓ Выбор   Enter Применить   Esc Назад", "↑/↓ Select   Enter Apply   Esc Back")
            : T($"1-{items.Length} Выбор   Esc Назад", $"1-{items.Length} Select   Esc Back");
        AppendFooter(sb, winW, footer);
        return sb.ToString();
    }

    private async Task SettingsScreenAsync()
    {
        int sel = 0;
        const int totalItems = 6;
        var stateLock = new object();
        DefenderExclusionState? defState = SystemNetworkService.CachedDefenderExclusionState;
        bool checkingDefender = false;
        bool dirty = true;

        void StartDefenderProbeIfNeeded()
        {
            lock (stateLock)
            {
                if (defState.HasValue || checkingDefender) return;
                checkingDefender = true;
            }

            _ = Task.Run(async () =>
            {
                DefenderExclusionState probed = await SystemNetworkService.GetDefenderExclusionStateAsync().ConfigureAwait(false);
                lock (stateLock)
                {
                    defState = probed;
                    checkingDefender = false;
                    dirty = true;
                }
            });
        }

        while (true)
        {
            DefenderExclusionState? snapDef;
            bool needDraw;
            lock (stateLock)
            {
                snapDef = defState;
                needDraw = dirty;
                dirty = false;
            }

            if (needDraw)
            {
                Ansi.WriteFullFrame(RenderSettingsScreenFrame(snapDef, sel), fullClear: true);
            }

            if (Console.IsInputRedirected) return;
            StartDefenderProbeIfNeeded();

            int choice = -1;
            while (true)
            {
                bool bgUpdated;
                lock (stateLock)
                {
                    bgUpdated = dirty;
                }
                if (bgUpdated) break;

                if (!Console.KeyAvailable)
                {
                    await Task.Delay(40).ConfigureAwait(false);
                    continue;
                }

                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Escape) return;

                if (_cfg.UseArrowNavigation)
                {
                    if (key.Key == ConsoleKey.UpArrow)
                    {
                        sel = (sel - 1 + totalItems) % totalItems;
                        lock (stateLock) dirty = true;
                        break;
                    }
                    if (key.Key == ConsoleKey.DownArrow)
                    {
                        sel = (sel + 1) % totalItems;
                        lock (stateLock) dirty = true;
                        break;
                    }
                    if (key.Key == ConsoleKey.Enter)
                    {
                        choice = sel;
                        break;
                    }
                }
                else if (TryGetMenuDigitKey(key, totalItems, out int num))
                {
                    choice = num;
                    sel = num;
                    break;
                }
            }

            if (choice < 0) continue;
            lock (stateLock) dirty = true;

            if (choice == 0)
            {
                int langChoice = PickArrowMenu(
                    T("ЯЗЫК ИНТЕРФЕЙСА", "INTERFACE LANGUAGE"),
                    T("Выберите язык меню", "Choose menu language"),
                    () =>
                    [
                        $"{"Русский",-10} : {Ansi.Muted}Интерфейс на русском языке{Ansi.Reset}{(!IsEn ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}",
                        $"{"English",-10} : {Ansi.Muted}English interface{Ansi.Reset}{(IsEn ? $"  {Ansi.Ok}{Ansi.DotOn}{Ansi.Reset}" : "")}"
                    ],
                    IsEn ? 1 : 0);

                if (langChoice is 0 or 1)
                {
                    string nextLang = langChoice == 1 ? "en" : "ru";
                    if (!string.Equals(_cfg.Language, nextLang, StringComparison.OrdinalIgnoreCase))
                    {
                        _cfg.Language = nextLang;
                        _cfg.Save();
                        string msg = nextLang == "en" ? "Language: English" : "Язык: Русский";
                        Log(msg, LogLevel.Success);
                    }
                }
            }
            else if (choice == 1)
            {
                _cfg.UseArrowNavigation = !_cfg.UseArrowNavigation;
                _cfg.Save();
                Log($"{T("Управление", "Controls")}: {(_cfg.UseArrowNavigation ? T("стрелочками", "arrow keys") : T("цифрами", "digits"))}", LogLevel.Info);
            }
            else if (choice == 2)
            {
                _cfg.AutostartService = !_cfg.AutostartService;
                _cfg.Save();
                ZapretStatus st = await _engine.GetStatusAsync().ConfigureAwait(false);
                if (st.ServiceInstalled && ProcessHelper.IsAdministrator())
                {
                    WindowsServiceHelper.SetServiceAutoStart(ZapretEngine.ServiceName, _cfg.AutostartService);
                }
                Log($"{T("Автозапуск", "Autostart")}: {(_cfg.AutostartService ? "auto" : "demand")}", LogLevel.Info);
            }
            else if (choice == 3)
            {
                _cfg.CheckUpdatesOnStart = !_cfg.CheckUpdatesOnStart;
                _cfg.Save();
                Log($"{T("Автопроверка обновлений", "Startup update check")}: {(_cfg.CheckUpdatesOnStart ? T("вкл", "on") : T("выкл", "off"))}", LogLevel.Info);
            }
            else if (choice == 4)
            {
                DefenderExclusionState? curDef;
                lock (stateLock) curDef = defState;
                if (curDef == DefenderExclusionState.DefenderDisabled)
                {
                    Log(T("Windows Defender не активен.", "Windows Defender service is inactive."), LogLevel.Info);
                }
                else
                {
                    Console.WriteLine($"\n  {Ansi.Muted}{T("Добавляю папку ZapretFK в исключения Defender...", "Adding ZapretFK folder to Defender exclusions...")}{Ansi.Reset}");
                    (bool ok, _) = await SystemNetworkService.AddDefenderExclusionAsync(CliPaths.RootDir, Log, IsEn).ConfigureAwait(false);
                    DefenderExclusionState nextDef = ok
                        ? DefenderExclusionState.Included
                        : await SystemNetworkService.GetDefenderExclusionStateAsync(forceRefresh: true).ConfigureAwait(false);
                    lock (stateLock)
                    {
                        defState = nextDef;
                        dirty = true;
                    }
                }
            }
            else if (choice == 5)
            {
                Ansi.WriteFullFrame(string.Empty, fullClear: true);
                int ans = PickYesNo(
                    T("Сбросить настройки на значения по умолчанию?", "Reset settings to default values?"),
                    T("Да, сбросить", "Yes, reset"),
                    T("Нет, отмена", "No, cancel"));
                if (ans == 0)
                {
                    _cfg.ResetDefaults();
                    ZapretEngine.ApplyIpSetMode(_cfg.IpSetMode);
                    _cfg.Save();
                    _engine.GenerateFlowsealBatchFiles(_cfg);
                    string msg = T("Настройки сброшены", "Settings reset");
                    Log(msg, LogLevel.System);
                }
            }
        }
    }

    private async Task<bool> UpdatesScreenAsync()
    {
        UpdateCheckOutcome? flowseal = null;
        UpdateCheckOutcome? core = null;
        UpdateCheckOutcome? tgProxy = null;
        WarpUpdateCheckOutcome? warpUpd = null;
        UpdateCheckOutcome? app = null;

        bool busyFlowseal = true;
        bool busyCore = true;
        bool busyTgProxy = true;
        bool busyWarp = true;
        bool busyApp = true;
        string? customFlowsealMsg = null;
        string? customCoreMsg = null;
        string? customTgProxyMsg = null;
        string? customWarpMsg = null;
        string? customAppMsg = null;

        var stateLock = new object();
        bool dirty = true;
        int selected = 0;
        bool appUpdateExitRequested = false;
        bool completionLogged = false;

        void StartCheckAll()
        {
            lock (stateLock)
            {
                completionLogged = false;
                busyFlowseal = true;
                busyCore = true;
                busyTgProxy = true;
                busyWarp = true;
                busyApp = true;
                customFlowsealMsg = null;
                customCoreMsg = null;
                customTgProxyMsg = null;
                customWarpMsg = null;
                customAppMsg = null;
                dirty = true;
            }

            _ = Task.Run(async () =>
            {
                UpdateCheckOutcome res = await UpdatesService.CheckFlowsealAsync(_cfg.InstalledFlowsealVersion, en: IsEn).ConfigureAwait(false);
                lock (stateLock) { flowseal = res; busyFlowseal = false; dirty = true; }
            });

            _ = Task.Run(async () =>
            {
                bool useV2 = _engine.IsCurrentEngineV2();
                string coreVer = useV2 ? _cfg.InstalledCore2Version : _cfg.InstalledCoreVersion;
                UpdateCheckOutcome res = await UpdatesService.CheckCoreAsync(coreVer, useV2, en: IsEn).ConfigureAwait(false);
                lock (stateLock) { core = res; busyCore = false; dirty = true; }
            });

            _ = Task.Run(async () =>
            {
                UpdateCheckOutcome res = await UpdatesService.CheckTgProxyAsync(_cfg.InstalledTgProxyVersion, en: IsEn).ConfigureAwait(false);
                lock (stateLock) { tgProxy = res; busyTgProxy = false; dirty = true; }
            });

            _ = Task.Run(async () =>
            {
                WarpUpdateCheckOutcome res = await UpdatesService.CheckWarpCombinedAsync(_cfg, en: IsEn).ConfigureAwait(false);
                lock (stateLock) { warpUpd = res; busyWarp = false; dirty = true; }
            });

            _ = Task.Run(async () =>
            {
                UpdateCheckOutcome res = await UpdatesService.CheckAppUpdateAsync(en: IsEn).ConfigureAwait(false);
                _startupAppUpdate = res;
                lock (stateLock) { app = res; busyApp = false; dirty = true; }
            });
        }

        StartCheckAll();

        Ansi.WriteFullFrame(string.Empty, fullClear: true);
        Ansi.SetCursorVisibleSafe(false);

        int spinnerIdx = 0;
        string[] spinnerChars = Ansi.Spinners;

        try
        {
            while (true)
            {
                bool shouldDraw;
                bool anyBusy;
                bool logComplete = false;
                lock (stateLock)
                {
                    anyBusy = busyFlowseal || busyCore || busyTgProxy || busyWarp || busyApp;
                    shouldDraw = dirty || anyBusy;
                    dirty = false;
                    if (!anyBusy && !completionLogged)
                    {
                        completionLogged = true;
                        logComplete = true;
                    }
                }
                if (logComplete)
                {
                    Log(T("Обновления проверены", "Updates checked"), LogLevel.Success);
                }

                if (shouldDraw)
                {
                    string frame = RenderUpdatesFrame(
                        stateLock,
                        flowseal, core, tgProxy, warpUpd, app,
                        busyFlowseal, busyCore, busyTgProxy, busyWarp, busyApp,
                        customFlowsealMsg, customCoreMsg, customTgProxyMsg, customWarpMsg, customAppMsg,
                        selected,
                        spinnerChars[spinnerIdx % spinnerChars.Length]);
                    Ansi.WriteFullFrame(frame, fullClear: !Ansi.SupportsAnsi);
                }

                bool exitRequested;
                lock (stateLock)
                {
                    exitRequested = appUpdateExitRequested;
                }
                if (exitRequested)
                {
                    return true;
                }

                if (Console.IsInputRedirected)
                {
                    return false;
                }

                if (Console.KeyAvailable)
                {
                    ConsoleKeyInfo key = Console.ReadKey(true);
                    if (key.Key == ConsoleKey.Escape) return false;

                    bool activate = false;
                    if (_cfg.UseArrowNavigation)
                    {
                        if (key.Key == ConsoleKey.UpArrow)
                        {
                            selected = (selected - 1 + 6) % 6;
                            lock (stateLock) { dirty = true; }
                            continue;
                        }

                        if (key.Key == ConsoleKey.DownArrow)
                        {
                            selected = (selected + 1) % 6;
                            lock (stateLock) { dirty = true; }
                            continue;
                        }

                        if (key.Key == ConsoleKey.Enter)
                        {
                            activate = true;
                        }
                    }
                    else if (TryGetMenuDigitKey(key, 6, out int digitIdx))
                    {
                        selected = digitIdx;
                        activate = true;
                    }

                    if (activate)
                    {
                        if (selected == 5)
                        {
                            StartCheckAll();
                            continue;
                        }

                        if (selected == 0 && !busyFlowseal)
                        {
                            bool hasUpdate = flowseal?.HasUpdate == true;
                            if (hasUpdate)
                            {
                                lock (stateLock) { busyFlowseal = true; customFlowsealMsg = T("Скачивание стратегий и списков...", "Downloading strategies and lists..."); dirty = true; }
                                _ = Task.Run(async () =>
                                {
                                    (bool ok, string? newVer, string msg) = await UpdatesService.UpdateFlowsealAsync(_engine, Log).ConfigureAwait(false);
                                    if (ok && !string.IsNullOrEmpty(newVer))
                                    {
                                        _cfg.InstalledFlowsealVersion = newVer;
                                        _cfg.Save();
                                        _engine.GenerateFlowsealBatchFiles(_cfg);
                                        ZapretStatus st = await _engine.GetStatusAsync().ConfigureAwait(false);
                                        if (st.ServiceRunning || st.WinwsRunning)
                                        {
                                            await _engine.StartAsync(_cfg, asService: true).ConfigureAwait(false);
                                        }
                                        lock (stateLock)
                                        {
                                            flowseal = new UpdateCheckOutcome(true, false, newVer, newVer, T($"Установлена последняя версия ({newVer})", $"Latest version installed ({newVer})"), flowseal?.ReleaseUrl);
                                            busyCore = true;
                                            dirty = true;
                                        }
                                        _ = Task.Run(async () =>
                                        {
                                            bool useV2 = _engine.IsCurrentEngineV2();
                                            string coreVer = useV2 ? _cfg.InstalledCore2Version : _cfg.InstalledCoreVersion;
                                            UpdateCheckOutcome res = await UpdatesService.CheckCoreAsync(coreVer, useV2, en: IsEn).ConfigureAwait(false);
                                            lock (stateLock) { core = res; busyCore = false; dirty = true; }
                                        });
                                    }
                                    lock (stateLock) { busyFlowseal = false; customFlowsealMsg = ok ? null : msg; dirty = true; }
                                });
                            }
                            else
                            {
                                lock (stateLock) { busyFlowseal = true; customFlowsealMsg = null; dirty = true; }
                                _ = Task.Run(async () =>
                                {
                                    UpdateCheckOutcome res = await UpdatesService.CheckFlowsealAsync(_cfg.InstalledFlowsealVersion, en: IsEn).ConfigureAwait(false);
                                    lock (stateLock) { flowseal = res; busyFlowseal = false; dirty = true; }
                                });
                            }
                            continue;
                        }

                        if (selected == 1 && !busyCore)
                        {
                            bool hasUpdate = core?.HasUpdate == true;
                            if (hasUpdate)
                            {
                                lock (stateLock) { busyCore = true; customCoreMsg = T("Загрузка и замена winws / WinDivert...", "Downloading and replacing winws / WinDivert..."); dirty = true; }
                                _ = Task.Run(async () =>
                                {
                                    (bool ok, string? newVer, string msg) = await UpdatesService.UpdateCoreAsync(_engine, _cfg, Log).ConfigureAwait(false);
                                    if (ok && !string.IsNullOrEmpty(newVer))
                                    {
                                        lock (stateLock)
                                        {
                                            core = new UpdateCheckOutcome(true, false, newVer, newVer, T($"Установлена последняя версия ({newVer})", $"Latest version installed ({newVer})"), core?.ReleaseUrl);
                                        }
                                    }
                                    lock (stateLock) { busyCore = false; customCoreMsg = ok ? null : msg; dirty = true; }
                                });
                            }
                            else
                            {
                                lock (stateLock) { busyCore = true; customCoreMsg = null; dirty = true; }
                                _ = Task.Run(async () =>
                                {
                                    bool useV2 = _engine.IsCurrentEngineV2();
                                    string coreVer = useV2 ? _cfg.InstalledCore2Version : _cfg.InstalledCoreVersion;
                                    UpdateCheckOutcome res = await UpdatesService.CheckCoreAsync(coreVer, useV2, en: IsEn).ConfigureAwait(false);
                                    lock (stateLock) { core = res; busyCore = false; dirty = true; }
                                });
                            }
                            continue;
                        }

                        if (selected == 2 && !busyTgProxy)
                        {
                            if (tgProxy.HasValue && tgProxy.Value.HasUpdate && !string.IsNullOrWhiteSpace(tgProxy.Value.ReleaseUrl))
                            {
                                try
                                {
                                    Process.Start(new ProcessStartInfo(tgProxy.Value.ReleaseUrl) { UseShellExecute = true });
                                }
                                catch { }
                            }

                            lock (stateLock) { busyTgProxy = true; customTgProxyMsg = null; dirty = true; }
                            _ = Task.Run(async () =>
                            {
                                UpdateCheckOutcome res = await UpdatesService.CheckTgProxyAsync(_cfg.InstalledTgProxyVersion, en: IsEn).ConfigureAwait(false);
                                lock (stateLock) { tgProxy = res; busyTgProxy = false; dirty = true; }
                            });
                            continue;
                        }

                        if (selected == 3 && !busyWarp)
                        {
                            bool shouldDownload = warpUpd.HasValue && warpUpd.Value.HasUpdateOrMissing;
                            if (shouldDownload)
                            {
                                lock (stateLock) { busyWarp = true; customWarpMsg = T("Загрузка Cloudflare WARP / AmneziaWG...", "Downloading Cloudflare WARP / AmneziaWG..."); dirty = true; }
                                _ = Task.Run(async () =>
                                {
                                    (bool ok, string msg) = await UpdatesService.UpdateWarpComponentsAsync(_cfg, warpUpd, Log).ConfigureAwait(false);
                                    WarpUpdateCheckOutcome refreshed = await UpdatesService.CheckWarpCombinedAsync(_cfg, en: IsEn).ConfigureAwait(false);
                                    lock (stateLock)
                                    {
                                        warpUpd = refreshed;
                                        busyWarp = false;
                                        customWarpMsg = ok ? null : msg;
                                        dirty = true;
                                    }
                                });
                            }
                            else
                            {
                                lock (stateLock) { busyWarp = true; customWarpMsg = null; dirty = true; }
                                _ = Task.Run(async () =>
                                {
                                    WarpUpdateCheckOutcome res = await UpdatesService.CheckWarpCombinedAsync(_cfg, en: IsEn).ConfigureAwait(false);
                                    lock (stateLock) { warpUpd = res; busyWarp = false; dirty = true; }
                                });
                            }
                            continue;
                        }

                        if (selected == 4 && !busyApp)
                        {
                            if (app.HasValue && app.Value.HasUpdate)
                            {
                                UpdateCheckOutcome curApp = app.Value;
                                if (!string.IsNullOrWhiteSpace(curApp.AssetDownloadUrl))
                                {
                                    Ansi.WriteFullFrame(string.Empty, fullClear: true);
                                    Console.WriteLine();
                                    Console.WriteLine($"  {Ansi.Text}{Ansi.Bold}{T("ОБНОВЛЕНИЕ ZAPRET FK", "ZAPRET FK UPDATE")}{Ansi.Reset}");
                                    Console.WriteLine($"  {Ansi.Muted}{T("Текущая", "Current")}: {UpdatesService.CurrentAppVersion}  ->  {T("Новая", "Latest")}: {curApp.LatestVersion}{Ansi.Reset}");
                                    int ans = PickYesNo(
                                        T($"Установить обновление {curApp.LatestVersion}?", $"Install update {curApp.LatestVersion}?"),
                                        T("Да, скачать и перезапустить", "Yes, download and restart"),
                                        T("Нет, отмена", "No, cancel"));
                                    if (ans == 0)
                                    {
                                        lock (stateLock) { busyApp = true; customAppMsg = T("Скачивание обновления...", "Downloading update..."); dirty = true; }
                                        _ = Task.Run(async () =>
                                        {
                                            (bool ok, string msg) = await UpdatesService.DownloadAndScheduleAppUpdateAsync(
                                                curApp,
                                                _engine,
                                                Log,
                                                onStage: stage => { lock (stateLock) { customAppMsg = stage; dirty = true; } }).ConfigureAwait(false);
                                            if (ok)
                                            {
                                                lock (stateLock) { appUpdateExitRequested = true; dirty = true; }
                                                return;
                                            }
                                            lock (stateLock) { busyApp = false; customAppMsg = msg; dirty = true; }
                                        });
                                        Console.Write(Ansi.ClearScreen);
                                        lock (stateLock) { dirty = true; }
                                        continue;
                                    }
                                    Console.Write(Ansi.ClearScreen);
                                    lock (stateLock) { dirty = true; }
                                }
                                else if (!string.IsNullOrWhiteSpace(curApp.ReleaseUrl))
                                {
                                    try
                                    {
                                        Process.Start(new ProcessStartInfo(curApp.ReleaseUrl) { UseShellExecute = true });
                                    }
                                    catch { }
                                }
                            }
                            else
                            {
                                lock (stateLock) { busyApp = true; customAppMsg = null; dirty = true; }
                                _ = Task.Run(async () =>
                                {
                                    UpdateCheckOutcome res = await UpdatesService.CheckAppUpdateAsync(en: IsEn).ConfigureAwait(false);
                                    _startupAppUpdate = res;
                                    lock (stateLock) { app = res; busyApp = false; dirty = true; }
                                });
                            }
                            continue;
                        }
                    }
                }

                spinnerIdx++;
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        finally
        {
            Ansi.SetCursorVisibleSafe(false);
        }
    }

    private string RenderUpdatesFrame(
        object stateLock,
        UpdateCheckOutcome? flowseal,
        UpdateCheckOutcome? core,
        UpdateCheckOutcome? tgProxy,
        WarpUpdateCheckOutcome? warpUpd,
        UpdateCheckOutcome? app,
        bool busyFlowseal,
        bool busyCore,
        bool busyTgProxy,
        bool busyWarp,
        bool busyApp,
        string? customFlowsealMsg,
        string? customCoreMsg,
        string? customTgProxyMsg,
        string? customWarpMsg,
        string? customAppMsg,
        int selected,
        string spin)
    {
        UpdateCheckOutcome? f, c, tp, a;
        WarpUpdateCheckOutcome? wu;
        bool bf, bc, btp, bw, ba;
        string? cfMsg, ccMsg, ctpMsg, cwMsg, caMsg;
        lock (stateLock)
        {
            f = flowseal; c = core; tp = tgProxy; wu = warpUpd; a = app;
            bf = busyFlowseal; bc = busyCore; btp = busyTgProxy; bw = busyWarp; ba = busyApp;
            cfMsg = customFlowsealMsg; ccMsg = customCoreMsg; ctpMsg = customTgProxyMsg; cwMsg = customWarpMsg; caMsg = customAppMsg;
        }

        string FormatComponentLine(int idx, string name, UpdateCheckOutcome? outcome, bool busy, string? customMsg, string defVer)
        {
            string curVer = outcome.HasValue && !string.IsNullOrWhiteSpace(outcome.Value.CurrentVersion)
                ? outcome.Value.CurrentVersion
                : defVer;
            string verCol = Ansi.Text;
            string desc;
            if (busy)
            {
                verCol = Ansi.Accent;
                desc = $"{Ansi.Accent}{spin} {customMsg ?? T("проверка...", "checking...")}{Ansi.Reset}";
            }
            else if (!string.IsNullOrEmpty(customMsg))
            {
                verCol = Ansi.Warn;
                desc = $"{Ansi.Warn}{customMsg}{Ansi.Reset}";
            }
            else if (!outcome.HasValue)
            {
                desc = T("ожидание...", "pending...");
            }
            else if (outcome.Value.HasUpdate)
            {
                verCol = Ansi.Ok;
                string act = _cfg.UseArrowNavigation ? T("Enter — обновить", "Enter — update") : T("обновить", "update");
                desc = $"{Ansi.Ok}{Ansi.DotOn} {T("доступно", "available")} {outcome.Value.LatestVersion} ({act}){Ansi.Reset}";
            }
            else if (!outcome.Value.Success)
            {
                verCol = Ansi.Warn;
                desc = $"{Ansi.Warn}{T("ошибка проверки", "check failed")}{Ansi.Reset}";
            }
            else
            {
                desc = $"{Ansi.Ok}{Ansi.Check}{Ansi.Reset} {Ansi.Muted}{T("актуально", "up to date")}{Ansi.Reset}";
            }

            string aligned = FormatAlignedOption(name, 21, curVer, verCol, 14, string.Empty);
            int dashIdx = aligned.IndexOf("·", StringComparison.Ordinal);
            string basePart = dashIdx >= 0 ? aligned[..dashIdx].TrimEnd() : aligned;
            string rowText = $"{basePart}  {Ansi.Muted}·{Ansi.Reset}  {desc}";
            return FormatMenuRow(rowText, idx, 6, idx == selected);
        }

        string FormatWarpLine(int idx)
        {
            string cfVer = wu.HasValue && !string.IsNullOrWhiteSpace(wu.Value.Usque.CurrentVersion)
                ? wu.Value.Usque.CurrentVersion
                : UpdatesService.DefaultUsqueVersion;
            string awgVer = wu.HasValue && !string.IsNullOrWhiteSpace(wu.Value.AmneziaWg.CurrentVersion)
                ? wu.Value.AmneziaWg.CurrentVersion
                : UpdatesService.DefaultAmneziaWgVersion;
            string verPair = $"{cfVer.TrimStart('v')} / {awgVer.TrimStart('v')}";
            string verCol = Ansi.Text;
            string desc;
            if (bw)
            {
                verCol = Ansi.Accent;
                desc = $"{Ansi.Accent}{spin} {cwMsg ?? T("проверка...", "checking...")}{Ansi.Reset}";
            }
            else if (!string.IsNullOrEmpty(cwMsg))
            {
                verCol = Ansi.Warn;
                desc = $"{Ansi.Warn}{cwMsg}{Ansi.Reset}";
            }
            else if (!wu.HasValue)
            {
                desc = T("ожидание...", "pending...");
            }
            else if (wu.Value.HasUpdateOrMissing)
            {
                verCol = Ansi.Ok;
                string act = _cfg.UseArrowNavigation ? T("Enter — обновить", "Enter — update") : T("обновить", "update");
                desc = $"{Ansi.Ok}{Ansi.DotOn} {T("доступно обновление", "update available")} ({act}){Ansi.Reset}";
            }
            else if (!wu.Value.Success)
            {
                verCol = Ansi.Warn;
                desc = $"{Ansi.Warn}{T("ошибка проверки", "check failed")}{Ansi.Reset}";
            }
            else
            {
                desc = $"{Ansi.Ok}{Ansi.Check}{Ansi.Reset} {Ansi.Muted}{T("актуально", "up to date")}{Ansi.Reset}";
            }

            string aligned = FormatAlignedOption(T("WARP (CF + AWG)", "WARP (CF + AWG)"), 21, verPair, verCol, 14, string.Empty);
            int dashIdx = aligned.IndexOf("·", StringComparison.Ordinal);
            string basePart = dashIdx >= 0 ? aligned[..dashIdx].TrimEnd() : aligned;
            string rowText = $"{basePart}  {Ansi.Muted}·{Ansi.Reset}  {desc}";
            return FormatMenuRow(rowText, idx, 6, idx == selected);
        }

        (int winW, _) = GetConsoleSize();
        string updDivider = $"  {Ansi.Line}{new string('─', Math.Min(74, Math.Max(10, winW - 4)))}{Ansi.Reset}";
        var sb = new StringBuilder();
        sb.AppendLine(Ansi.ClearLine);
        AppendFrameLine(sb, $"  {Ansi.Text}{Ansi.Bold}{T("КОМПОНЕНТЫ И ОБНОВЛЕНИЯ", "COMPONENTS & UPDATES")}{Ansi.Reset}");
        AppendFrameLine(sb, $"  {Ansi.Muted}{T("Проверка и установка обновлений с GitHub", "Check and install updates from GitHub")}{Ansi.Reset}");
        AppendFrameLine(sb, updDivider);
        AppendFrameLine(sb, string.Empty);

        AppendFrameLine(sb, FormatComponentLine(0, T("Списки и стратегии", "Rules & strategies"), f, bf, cfMsg, UpdatesService.DefaultFlowsealVersion));
        bool isV2Core = _engine.IsCurrentEngineV2();
        AppendFrameLine(sb, FormatComponentLine(1, isV2Core ? T("Движок winws2", "winws2 engine") : T("Движок winws", "winws engine"),
            c, bc, ccMsg, isV2Core ? UpdatesService.DefaultCore2Version : UpdatesService.DefaultCoreVersion));
        AppendFrameLine(sb, FormatComponentLine(2, T("Telegram Прокси", "Telegram Proxy"), tp, btp, ctpMsg, UpdatesService.DefaultTgProxyVersion));
        AppendFrameLine(sb, FormatWarpLine(3));
        AppendFrameLine(sb, FormatComponentLine(4, T("Приложение ZapretFK", "ZapretFK App"), a, ba, caMsg, UpdatesService.CurrentAppVersion));

        AppendFrameLine(sb, string.Empty);
        AppendFrameLine(sb, updDivider);
        AppendFrameLine(sb, FormatMenuRow(T("Проверить все обновления", "Check all updates"), 5, 6, selected == 5));

        AppendFrameLine(sb, string.Empty);
        string updFooter = _cfg.UseArrowNavigation
            ? T("↑/↓ Выбор   Enter Проверить / Обновить   Esc Назад", "↑/↓ Select   Enter Check / Update   Esc Back")
            : T("1-6 Выбор / Обновить   Esc Назад", "1-6 Select / Update   Esc Back");
        AppendFooter(sb, winW, updFooter);
        return sb.ToString();
    }
}

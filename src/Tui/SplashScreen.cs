using System;
using System.Text;
using System.Threading;
using ZapretFK.Cli.Core;

namespace ZapretFK.Cli.Tui;

/// <summary>
/// Smooth pixel-drop startup animation: builds the closed/open pixel lock logo matching Zapret state.
/// </summary>
public static class SplashScreen
{
    public static void Play(CliConfig cfg, bool isOpen = false)
    {
        if (!cfg.ShowAnimations || !Ansi.SupportsAnsi || Console.IsOutputRedirected || Console.IsInputRedirected)
        {
            return;
        }

        bool isEn = string.Equals(cfg.Language, "en", StringComparison.OrdinalIgnoreCase);
        string fullTitle = $"ZapretFK {UpdatesService.CurrentAppVersion.TrimStart('v', 'V')}";
        string[] steps = isEn
            ? ["Initializing...", $"Strategy: {cfg.ActiveStrategy}", "Ready"]
            : ["Инициализация...", $"Стратегия: {cfg.ActiveStrategy}", "Готово"];
        string[] spinners = Ansi.Spinners;

        Ansi.SetCursorVisibleSafe(false);
        Console.Write(Ansi.ClearScreen + Ansi.HideCursor);
        Thread.Sleep(25);

        try
        {
            const int totalFrames = 22;
            for (int tick = 0; tick < totalFrames; tick++)
            {
                double progress = tick * 1.08;
                int shimmer = tick >= 15 ? (tick - 15) : -1;
                string[] logo = PixelLogo.RenderDropLines(progress, shimmer, isOpen);

                int revealLen = Math.Min(fullTitle.Length, (int)Math.Floor(tick * 1.25));
                string titleShown = fullTitle[..revealLen];

                int ruleLen = Math.Min(64, Math.Max(4, (int)Math.Round((tick / 18.0) * 64.0)));
                string statusLine = tick < 8 ? steps[0] : (tick < 16 ? steps[1] : steps[2]);
                string spinner = spinners[(tick / 2) % spinners.Length];

                var sb = new StringBuilder(Ansi.SyncStart);
                sb.Append(Ansi.Home);
                sb.AppendLine(Ansi.ClearLine);
                sb.AppendLine($"   {logo[0]}     {Ansi.Text}{Ansi.Bold}{titleShown}{Ansi.Reset}{Ansi.ClearLine}");
                sb.AppendLine($"   {logo[1]}{Ansi.ClearLine}");
                sb.AppendLine($"   {logo[2]}{Ansi.ClearLine}");
                sb.AppendLine($"   {logo[3]}     {Ansi.Muted}{cfg.ActiveStrategy}{Ansi.Reset}{Ansi.ClearLine}");
                sb.AppendLine($"   {logo[4]}     {Ansi.Muted}{statusLine} {Ansi.Accent}{spinner}{Ansi.Reset}{Ansi.ClearLine}");
                sb.AppendLine($"   {logo[5]}{Ansi.ClearLine}");
                sb.AppendLine(Ansi.ClearLine);
                sb.AppendLine($"  {Ansi.Line}{new string('─', ruleLen)}{Ansi.Reset}{Ansi.ClearLine}");
                sb.Append(Ansi.HideCursor).Append(Ansi.SyncEnd);

                Console.Write(sb.ToString());

                if (Console.KeyAvailable)
                {
                    while (Console.KeyAvailable) Console.ReadKey(true);
                    break;
                }

                Thread.Sleep(18);
            }
        }
        finally
        {
            Console.Write(Ansi.Reset);
            Ansi.SetCursorVisibleSafe(false);
        }
    }
}

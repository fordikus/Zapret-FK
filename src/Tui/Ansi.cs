using System;
using System.Runtime.InteropServices;
using System.Text;

namespace ZapretFK.Cli.Tui;

public static class Ansi
{
    public static bool SupportsAnsi { get; private set; } = true;
    public static bool IsWindowsTerminal { get; private set; }
    public static bool IsLegacyConsole => !IsWindowsTerminal;

    public static string Reset => SupportsAnsi ? "\x1b[0m" : string.Empty;
    public static string Bold => SupportsAnsi ? "\x1b[1m" : string.Empty;
    public static string ClearLine => SupportsAnsi ? "\x1b[K" : string.Empty;
    public static string ClearScreen => SupportsAnsi ? "\x1b[2J\x1b[3J\x1b[H" : string.Empty;
    public static string Home => SupportsAnsi ? "\x1b[H" : string.Empty;
    public static string ClearToEnd => SupportsAnsi ? "\x1b[J" : string.Empty;
    public static string EnterAltScreen => SupportsAnsi ? "\x1b[?1049h" : string.Empty;
    public static string ExitAltScreen => SupportsAnsi ? "\x1b[?1049l" : string.Empty;
    public static string HideCursor => SupportsAnsi ? "\x1b[?25l" : string.Empty;
    public static string ShowCursor => SupportsAnsi ? "\x1b[?25h" : string.Empty;
    public static string SyncStart => SupportsAnsi ? "\x1b[?2026h" : string.Empty;
    public static string SyncEnd => SupportsAnsi ? "\x1b[?2026l" : string.Empty;

    // Safe glyphs: Windows Terminal renders full Unicode; legacy conhost (Consolas/Lucida Console) lacks ❯, ✓, Braille, ●
    public static string Arrow => IsLegacyConsole ? ">" : "❯";
    public static string Check => IsLegacyConsole ? "+" : "✓";
    public static string Cross => "×";
    public static string DotOn => IsLegacyConsole ? "•" : "●";
    public static string DotOff => IsLegacyConsole ? "o" : "○";
    public static string Bullet => IsLegacyConsole ? "-" : "•";
    public static string[] Spinners => IsLegacyConsole
        ? ["|", "/", "-", "\\"]
        : ["⠋", "⠙", "⠹", "⠸", "⠼", "⠴", "⠦", "⠧", "⠇", "⠏"];

    // Clean, high-contrast GitHub-Dark palette (1-2 restrained accents, no circus)
    public static string Accent => Rgb(245, 247, 250);    // pure white (#F5F7FA)
    public static string Text => Rgb(245, 247, 250);      // pure white (#F5F7FA)
    public static string Muted => Rgb(245, 247, 250);     // pure white (#F5F7FA)
    public static string Line => Rgb(105, 118, 134);      // subtle border/divider
    public static string Ok => Rgb(63, 185, 80);          // clean green (#3FB950)
    public static string Warn => Rgb(210, 153, 34);       // clean amber (#D29922)
    public static string Err => Rgb(248, 81, 73);         // clean red (#F85149)

    public static string Rgb(int r, int g, int b) => SupportsAnsi ? $"\x1b[38;2;{r};{g};{b}m" : string.Empty;
    public static string BgRgb(int r, int g, int b) => SupportsAnsi ? $"\x1b[48;2;{r};{g};{b}m" : string.Empty;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

    public static void InitConsole()
    {
        try
        {
            Console.InputEncoding = Encoding.UTF8;
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
        }

        IsWindowsTerminal = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WT_SESSION"));

        try
        {
            const int STD_OUTPUT_HANDLE = -11;
            const uint ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x0004;
            IntPtr handle = GetStdHandle(STD_OUTPUT_HANDLE);
            if (handle != IntPtr.Zero && GetConsoleMode(handle, out uint mode))
            {
                if ((mode & ENABLE_VIRTUAL_TERMINAL_PROCESSING) != 0)
                {
                    SupportsAnsi = true;
                }
                else
                {
                    SupportsAnsi = SetConsoleMode(handle, mode | ENABLE_VIRTUAL_TERMINAL_PROCESSING);
                }
            }
            else if (Console.IsOutputRedirected)
            {
                SupportsAnsi = true;
            }
            else
            {
                SupportsAnsi = false;
            }
        }
        catch
        {
            SupportsAnsi = IsWindowsTerminal;
        }
    }

    public static void SetDefaultWindowSize(int cols = 94, int rows = 30)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            return;
        }

        if (IsWindowsTerminal)
        {
            if (SupportsAnsi)
            {
                try
                {
                    Console.Write($"\x1b[8;{rows};{cols}t");
                    System.Threading.Thread.Sleep(40);
                }
                catch
                {
                }
            }
            return;
        }

        try
        {
            int maxW = Math.Max(40, Console.LargestWindowWidth);
            int maxH = Math.Max(20, Console.LargestWindowHeight);
            int targetCols = Math.Clamp(cols, 40, maxW);
            int targetRows = Math.Clamp(rows, 20, maxH);

            int curWinW = Math.Max(1, Console.WindowWidth);
            int curWinH = Math.Max(1, Console.WindowHeight);
            int tempWinW = Math.Min(curWinW, targetCols);
            int tempWinH = Math.Min(curWinH, targetRows);

            if (curWinW != tempWinW || curWinH != tempWinH)
            {
                Console.SetWindowSize(tempWinW, tempWinH);
            }

            int targetBufH = Math.Max(targetRows, Console.BufferHeight);
            if (Console.BufferWidth != targetCols || Console.BufferHeight != targetBufH)
            {
                Console.SetBufferSize(targetCols, targetBufH);
            }

            if (Console.WindowWidth != targetCols || Console.WindowHeight != targetRows)
            {
                Console.SetWindowSize(targetCols, targetRows);
            }

            Console.SetWindowPosition(0, 0);
        }
        catch
        {
        }
    }

    public static void SetCursorVisibleSafe(bool visible)
    {
        try
        {
            if (SupportsAnsi && !Console.IsOutputRedirected)
            {
                Console.Write(visible ? ShowCursor : HideCursor);
            }
            if (!Console.IsOutputRedirected)
            {
                Console.CursorVisible = visible;
            }
        }
        catch
        {
        }
    }

    public static void WriteFullFrame(string content, bool fullClear)
    {
        if (SupportsAnsi)
        {
            Console.Write($"{SyncStart}{(fullClear ? ClearScreen : Home)}{content}{ClearToEnd}{HideCursor}{SyncEnd}");
            return;
        }

        try
        {
            if (fullClear) Console.Clear();
            else Console.SetCursorPosition(0, 0);
        }
        catch
        {
        }
        Console.Write(content);
    }

    public static void WriteAtRow(int row1Based, string content)
    {
        if (SupportsAnsi)
        {
            Console.Write($"\x1b[{row1Based};1H{content}");
            return;
        }

        try
        {
            Console.SetCursorPosition(0, Math.Max(0, row1Based - 1));
        }
        catch
        {
        }
        Console.Write(content);
    }

    /// <summary>
    /// Truncates a string to at most maxVisibleChars display columns without breaking ANSI escape sequences.
    /// </summary>
    public static string TruncateVisible(string? input, int maxVisibleChars)
    {
        if (string.IsNullOrEmpty(input) || maxVisibleChars <= 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        int visible = 0;
        bool hasAnsi = false;
        bool truncated = false;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '\x1b' && i + 1 < input.Length && input[i + 1] == '[')
            {
                hasAnsi = true;
                int end = i + 2;
                while (end < input.Length && input[end] is not (>= '@' and <= '~'))
                {
                    end++;
                }
                if (end < input.Length)
                {
                    sb.Append(input, i, end - i + 1);
                    i = end;
                    continue;
                }
            }

            if (char.IsControl(c))
            {
                continue;
            }

            if (visible >= maxVisibleChars)
            {
                truncated = true;
                break;
            }

            sb.Append(c);
            visible++;
        }

        if (truncated && hasAnsi && SupportsAnsi)
        {
            sb.Append(Reset);
        }

        return sb.ToString();
    }

    public static int VisibleLength(string? input)
    {
        if (string.IsNullOrEmpty(input)) return 0;

        int visible = 0;
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '\x1b' && i + 1 < input.Length && input[i + 1] == '[')
            {
                int end = i + 2;
                while (end < input.Length && input[end] is not (>= '@' and <= '~'))
                {
                    end++;
                }
                if (end < input.Length)
                {
                    i = end;
                    continue;
                }
            }
            if (!char.IsControl(c)) visible++;
        }
        return visible;
    }

    public static string PadRightVisible(string? input, int totalWidth)
    {
        string text = input ?? string.Empty;
        int len = VisibleLength(text);
        if (len > totalWidth)
        {
            text = TruncateVisible(text, totalWidth);
            len = VisibleLength(text);
        }
        return len < totalWidth ? text + new string(' ', totalWidth - len) : text;
    }
}

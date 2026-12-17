using System;
using System.Text;

namespace ZapretFK.Cli.Tui;

/// <summary>
/// Renders the compact half-block pixel lock logo (open when Zapret is running, closed when stopped).
/// </summary>
public static class PixelLogo
{
    // 7 terminal rows x 14 cols rendered using solid background-colored spaces (zero ClearType fringes)
    private static readonly string[] OpenLockMask =
    [
        "....SSSSSS....",
        "....SSSSSS....",
        "..SS......SS..",
        "..SS......SS..",
        "..........SS..",
        "..........SS..",
        "..##########..",
        "..##########..",
        ".#####..#####.",
        ".#####..#####.",
        ".#####..#####.",
        ".#####..#####.",
        "..##########..",
        "..##########.."
    ];

    private static readonly string[] ClosedLockMask =
    [
        "....SSSSSS....",
        "....SSSSSS....",
        "..SS......SS..",
        "..SS......SS..",
        "..SS......SS..",
        "..SS......SS..",
        "..##########..",
        "..##########..",
        ".#####..#####.",
        ".#####..#####.",
        ".#####..#####.",
        ".#####..#####.",
        "..##########..",
        "..##########.."
    ];

    private static readonly string[] BodyOnlyMask =
    [
        "..............",
        "..............",
        "..............",
        "..............",
        "..............",
        "..............",
        "..##########..",
        "..##########..",
        ".#####..#####.",
        ".#####..#####.",
        ".#####..#####.",
        ".#####..#####.",
        "..##########..",
        "..##########.."
    ];

    /// <summary>
    /// Smooth 7-row lock latch animation using solid background-colored spaces (no glyph edges / zero ClearType color bars).
    /// openProgress = 0.0 (closed) .. 1.0 (open).
    /// </summary>
    public static string[] RenderSmoothLatch(double openProgress, int shackleFlash = 0)
    {
        double t = Math.Clamp(openProgress, 0.0, 1.0);
        const int termRows = 7;
        const int cols = 14;
        var result = new string[termRows];

        // Shackle latch leg sits on tr=2 (half-rows 4..5), cols 2..3.
        double leftLegAlpha = 1.0 - t;

        for (int tr = 0; tr < termRows; tr++)
        {
            int rTop = tr * 2;
            var sb = new StringBuilder();

            for (int c = 0; c < cols; c++)
            {
                char ch = ClosedLockMask[rTop][c];
                if (ch == '.')
                {
                    sb.Append(' ');
                    continue;
                }

                // Left latch leg (tr == 2, cols 2..3) smoothly fades in/out during transition
                if (ch == 'S' && tr == 2 && c <= 4)
                {
                    if (leftLegAlpha < 0.08)
                    {
                        sb.Append(' ');
                        continue;
                    }

                    (int lr, int lg, int lb) = GetPixelColor(rTop, c, 'S', shimmerOffset: -1, flashBoost: 0);
                    const double bg = 12.0;
                    int rr = (int)Math.Round(bg + (lr - bg) * leftLegAlpha);
                    int gg = (int)Math.Round(bg + (lg - bg) * leftLegAlpha);
                    int bb = (int)Math.Round(bg + (lb - bg) * leftLegAlpha);
                    sb.Append(Ansi.BgRgb(rr, gg, bb)).Append(' ').Append(Ansi.Reset);
                    continue;
                }

                (int r1, int g1, int b1) = GetPixelColor(rTop, c, ch, shimmerOffset: -1, flashBoost: 0);
                sb.Append(Ansi.BgRgb(r1, g1, b1)).Append(' ').Append(Ansi.Reset);
            }

            result[tr] = sb.ToString();
        }

        return result;
    }

    public static string[] RenderLines(int shimmerOffset = -1, int revealRows = 14, bool isOpen = false)
    {
        string[] mask = isOpen ? OpenLockMask : ClosedLockMask;
        return RenderLinesFromMask(mask, shimmerOffset, revealRows, flashBoost: 0);
    }

    private static string[] RenderLinesFromMask(string[] mask, int shimmerOffset, int revealRows, int flashBoost)
    {
        int rows = mask.Length;
        int cols = mask[0].Length;
        int termRows = rows / 2;
        var result = new string[termRows];

        for (int tr = 0; tr < termRows; tr++)
        {
            int rTop = tr * 2;
            int rBot = tr * 2 + 1;
            var sb = new StringBuilder();

            for (int c = 0; c < cols; c++)
            {
                char chTop = rTop < revealRows ? mask[rTop][c] : '.';
                char chBot = rBot < revealRows ? mask[rBot][c] : '.';
                bool topOn = chTop != '.';
                bool botOn = chBot != '.';

                if (!topOn && !botOn)
                {
                    sb.Append(' ');
                    continue;
                }

                (int r1, int g1, int b1) = topOn ? GetPixelColor(rTop, c, chTop, shimmerOffset, flashBoost) : default;
                (int r2, int g2, int b2) = botOn ? GetPixelColor(rBot, c, chBot, shimmerOffset, flashBoost) : default;

                if (topOn && botOn)
                {
                    if (r1 == r2 && g1 == g2 && b1 == b2)
                    {
                        sb.Append(Ansi.BgRgb(r1, g1, b1)).Append(' ').Append(Ansi.Reset);
                    }
                    else
                    {
                        sb.Append(Ansi.Rgb(r1, g1, b1)).Append(Ansi.BgRgb(r2, g2, b2)).Append('▀').Append(Ansi.Reset);
                    }
                }
                else if (topOn)
                {
                    sb.Append(Ansi.Rgb(r1, g1, b1)).Append('▀').Append(Ansi.Reset);
                }
                else
                {
                    sb.Append(Ansi.Rgb(r2, g2, b2)).Append('▄').Append(Ansi.Reset);
                }
            }

            result[tr] = sb.ToString();
        }

        return result;
    }

    /// <summary>
    /// Smooth pixel-drop startup frame: lock pixels rain down and lock bottom-to-top into half-blocks.
    /// </summary>
    public static string[] RenderDropLines(double progress, int shimmerOffset = -1, bool isOpen = false)
    {
        string[] mask = isOpen ? OpenLockMask : ClosedLockMask;
        int rows = mask.Length;
        int cols = mask[0].Length;
        int termRows = rows / 2;
        var result = new string[termRows];

        for (int tr = 0; tr < termRows; tr++)
        {
            int rTop = tr * 2;
            int rBot = tr * 2 + 1;
            var sb = new StringBuilder();

            for (int c = 0; c < cols; c++)
            {
                char chTop = mask[rTop][c];
                char chBot = mask[rBot][c];
                bool tMaskOn = chTop != '.';
                bool bMaskOn = chBot != '.';

                if (!tMaskOn && !bMaskOn)
                {
                    sb.Append(' ');
                    continue;
                }

                double colDelay = ((c * 5 + 3) % 6) * 0.85;
                double dTop = (colDelay + (11.0 - rTop) * 1.1) - progress;
                double dBot = (colDelay + (11.0 - rBot) * 1.1) - progress;
                bool tLanded = tMaskOn && dTop <= 0.0;
                bool bLanded = bMaskOn && dBot <= 0.0;

                if (tLanded || bLanded)
                {
                    (int r1, int g1, int b1) = tLanded ? GetSettledColor(rTop, c, chTop, dTop, shimmerOffset) : default;
                    (int r2, int g2, int b2) = bLanded ? GetSettledColor(rBot, c, chBot, dBot, shimmerOffset) : default;

                    if (tLanded && bLanded)
                    {
                        if (r1 == r2 && g1 == g2 && b1 == b2)
                        {
                            sb.Append(Ansi.Rgb(r1, g1, b1)).Append('█').Append(Ansi.Reset);
                        }
                        else
                        {
                            sb.Append(Ansi.Rgb(r1, g1, b1)).Append(Ansi.BgRgb(r2, g2, b2)).Append('▀').Append(Ansi.Reset);
                        }
                    }
                    else if (tLanded)
                    {
                        sb.Append(Ansi.Rgb(r1, g1, b1)).Append('▀').Append(Ansi.Reset);
                    }
                    else
                    {
                        sb.Append(Ansi.Rgb(r2, g2, b2)).Append('▄').Append(Ansi.Reset);
                    }
                    continue;
                }

                double minD = Math.Min(tMaskOn ? dTop : 99.0, bMaskOn ? dBot : 99.0);
                if (minD > 3.8)
                {
                    sb.Append(' ');
                    continue;
                }

                char kind = tMaskOn ? chTop : chBot;
                double fade = 1.0 - Math.Clamp(minD / 3.8, 0.0, 1.0);
                char trail = minD < 1.6 ? (Ansi.IsLegacyConsole ? '+' : '▫') : '·';

                if (kind == 'S')
                {
                    int v = (int)Math.Round(80 + 120 * fade);
                    sb.Append(Ansi.Rgb(v, v + 5, v + 10)).Append(trail).Append(Ansi.Reset);
                }
                else
                {
                    int gr = (int)Math.Round(28 + 38 * fade);
                    int gg = (int)Math.Round(95 + 115 * fade);
                    int gb = (int)Math.Round(135 + 110 * fade);
                    sb.Append(Ansi.Rgb(gr, gg, gb)).Append(trail).Append(Ansi.Reset);
                }
            }

            result[tr] = sb.ToString();
        }

        return result;
    }

    private static (int R, int G, int B) GetSettledColor(int r, int c, char kind, double diff, int shimmerOffset)
    {
        (int red, int green, int blue) = GetPixelColor(r, c, kind, shimmerOffset);
        if (diff > -3.5)
        {
            int glow = (int)Math.Round(45.0 * Math.Exp(diff * 0.65));
            red = Math.Min(255, red + glow);
            green = Math.Min(255, green + glow);
            blue = Math.Min(255, blue + (int)(glow * 0.85));
        }
        return (red, green, blue);
    }

    private static (int R, int G, int B) GetPixelColor(int r, int c, char kind, int shimmerOffset, int flashBoost = 0)
    {
        int red;
        int green;
        int blue;

        int rBand = (r / 2) * 2;
        if (kind == 'S')
        {
            // Metallic silver-gray shackle
            double ts = Math.Clamp((rBand + c * 0.45) / 10.0, 0.0, 1.0);
            red = (int)Math.Round(228 - 72 * ts);
            green = (int)Math.Round(233 - 70 * ts);
            blue = (int)Math.Round(240 - 65 * ts);
            if (flashBoost > 0)
            {
                red = Math.Min(255, red + flashBoost);
                green = Math.Min(255, green + flashBoost);
                blue = Math.Min(255, blue + flashBoost);
            }
        }
        else
        {
            // Warm golden-yellow gradient body matching winws2.exe icon
            double t = Math.Clamp(((rBand - 5) + c * 0.65) / 14.5, 0.0, 1.0);
            red = (int)Math.Round(255 + (224 - 255) * t);
            green = (int)Math.Round(224 + (152 - 224) * t);
            blue = (int)Math.Round(96 + (24 - 96) * t);
            if (flashBoost > 0)
            {
                red = Math.Min(255, red + flashBoost);
                green = Math.Min(255, green + (int)Math.Round(flashBoost * 0.8));
                blue = Math.Min(255, blue + (int)Math.Round(flashBoost * 0.4));
            }
        }

        if (shimmerOffset >= 0)
        {
            int dist = Math.Abs((r + c) - shimmerOffset);
            if (dist <= 1)
            {
                red = Math.Min(255, red + 55);
                green = Math.Min(255, green + 55);
                blue = Math.Min(255, blue + 45);
            }
        }

        return (red, green, blue);
    }

    private static readonly string[] CloudflareCloudMask =
    [
        "...........................",
        "...........................",
        "...........................",
        "............#####..........",
        "..........#########........",
        ".........###########.......",
        "........#############......",
        ".....################......",
        ".....################.gg...",
        "....################.gggg..",
        "..#################..ggggg.",
        ".#######............gggg...",
        "##################..ggggggg",
        "##################..ggggggg",
        "...........................",
        "..........................."
    ];

    private static readonly string[] AmneziaShieldMask =
    [
        ".....g#######g.....",
        "...g###########g...",
        "..###.........###..",
        ".###.....#.....###.",
        ".##.....###.....##.",
        "g##....##.##....##g",
        "##....##...##....##",
        "##....#.....#....##",
        "##...#########...##",
        "##...##.....##...##",
        "g##.##.......##.##g",
        ".##.#.........#.##.",
        ".###...........###.",
        "..###.........###..",
        "...g###########g...",
        ".....g#######g....."
    ];

    public static string[] RenderCloudflareWarpLogo() => RenderMonochromeMask(CloudflareCloudMask);

    public static string[] RenderAmneziaWgLogo() => RenderMonochromeMask(AmneziaShieldMask);

    private static string[] RenderMonochromeMask(string[] mask)
    {
        int rows = mask.Length;
        int cols = mask[0].Length;
        int termRows = rows / 2;
        var result = new string[termRows];

        (int r, int g, int b) ColorFor(char ch) => ch switch
        {
            '#' => (242, 244, 248),
            'g' => (158, 166, 178),
            _ => (0, 0, 0)
        };

        for (int tr = 0; tr < termRows; tr++)
        {
            int rTop = tr * 2;
            int rBot = tr * 2 + 1;
            var sb = new StringBuilder();

            for (int c = 0; c < cols; c++)
            {
                char top = mask[rTop][c];
                char bot = mask[rBot][c];
                bool on1 = top != '.';
                bool on2 = bot != '.';

                if (!on1 && !on2)
                {
                    sb.Append(' ');
                    continue;
                }

                (int r1, int g1, int b1) = ColorFor(top);
                (int r2, int g2, int b2) = ColorFor(bot);

                if (on1 && on2)
                {
                    if (r1 == r2 && g1 == g2 && b1 == b2)
                    {
                        sb.Append(Ansi.BgRgb(r1, g1, b1)).Append(' ').Append(Ansi.Reset);
                    }
                    else
                    {
                        sb.Append(Ansi.Rgb(r1, g1, b1)).Append(Ansi.BgRgb(r2, g2, b2)).Append('▀').Append(Ansi.Reset);
                    }
                }
                else if (on1)
                {
                    sb.Append(Ansi.Rgb(r1, g1, b1)).Append('▀').Append(Ansi.Reset);
                }
                else
                {
                    sb.Append(Ansi.Rgb(r2, g2, b2)).Append('▄').Append(Ansi.Reset);
                }
            }

            result[tr] = sb.ToString();
        }

        return result;
    }
}

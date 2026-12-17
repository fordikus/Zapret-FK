using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ZapretFK.Cli.Core;

/// <summary>
/// Resolves project root and runtime directories (bin, lists, data, strategies)
/// and seeds required defaults on first run.
/// </summary>
public static class CliPaths
{
    private static bool _initialized;
    private static readonly object InitLock = new();

    public static string RootDir { get; } = ResolveRootDir();
    public static string BinDir => Path.Combine(RootDir, "bin");
    public static string ListsDir => Path.Combine(RootDir, "lists");
    public static string LuaDir => Path.Combine(RootDir, "lua");
    public static string DataDir => Path.Combine(RootDir, "data");
    public static string StrategiesDir => Path.Combine(RootDir, "strategies");
    public static string StrategiesJsonPath => Path.Combine(DataDir, "flowseal-strategies.json");
    public static string ConfigPath => Path.Combine(DataDir, "zfk-cli-config.json");
    public static string LegacyConfigPath => Path.Combine(RootDir, "zfk-cli-config.json");
    public static string WinwsExePath => Path.Combine(BinDir, "winws.exe");
    public static string Winws2ExePath => Path.Combine(BinDir, "winws2.exe");
    public static bool HasAnyWinwsEngine => File.Exists(Winws2ExePath) || File.Exists(WinwsExePath);
    public static string WarpBinDir => Path.Combine(BinDir, "warp");
    public static string UsqueDir => Path.Combine(WarpBinDir, "usque");
    public static string UsqueExePath => Path.Combine(UsqueDir, "usque.exe");
    public static string AmneziaWgDir => Path.Combine(WarpBinDir, "amneziawg");
    public static string AmneziaWgExePath => Path.Combine(AmneziaWgDir, "amneziawg.exe");
    public static string WarpDataDir => Path.Combine(DataDir, "warp");
    public static string WarpUsqueConfigPath => Path.Combine(WarpDataDir, "usque-config.json");
    public static string WarpAmneziaConfigPath => Path.Combine(WarpDataDir, "ZapretFK_AWG.conf");
    public static string AwsGameIpsetPath => Path.Combine(ListsDir, "ipset-aws-game.txt");
    public static string HostsFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "System32", "drivers", "etc", "hosts");

    private static string ResolveRootDir()
    {
        string?[] candidates =
        [
            AppContext.BaseDirectory,
            Environment.CurrentDirectory
        ];

        foreach (string? candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate)) continue;
            DirectoryInfo? dir = new(Path.GetFullPath(candidate));
            for (int depth = 0; depth < 6 && dir != null; depth++)
            {
                if (File.Exists(Path.Combine(dir.FullName, "data", "flowseal-strategies.json")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "bin")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
        }

        return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static void EnsureDirectories() => EnsureRuntimeEnvironment();

    public static void EnsureWarpDirectories()
    {
        Directory.CreateDirectory(WarpBinDir);
        Directory.CreateDirectory(UsqueDir);
        Directory.CreateDirectory(AmneziaWgDir);
        Directory.CreateDirectory(WarpDataDir);
    }

    public static void EnsureRuntimeEnvironment(Action<string, LogLevel>? log = null)
    {
        lock (InitLock)
        {
            if (_initialized) return;

            try
            {
                Directory.CreateDirectory(BinDir);
                Directory.CreateDirectory(ListsDir);
                Directory.CreateDirectory(LuaDir);
                Directory.CreateDirectory(DataDir);
                Directory.CreateDirectory(StrategiesDir);

                SeedDefaultListsIfMissing();
                EnsureFakeBins();

                _initialized = true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"Ошибка инициализации среды выполнения: {ex.Message}", LogLevel.Warning);
            }
        }
    }

    public static void EnsureFakeBins()
    {
        byte[] tlsHello = [0x16, 0x03, 0x01, 0x02, 0x00, 0x01, 0x00, 0x01, 0xFC, 0x03, 0x03];
        var defaults = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["quic_initial_www_google_com.bin"] = new byte[620],
            ["tls_clienthello_www_google_com.bin"] = tlsHello,
            ["tls_clienthello_max_ru.bin"] = tlsHello,
            ["tls_clienthello_4pda_to.bin"] = tlsHello,
            ["ACTIVE_DISCORD_UDP.bin"] = new byte[1200],
            ["ACTIVE_GAME_UDP.bin"] = new byte[1250],
            ["stun.bin"] = new byte[100],
            ["stun2.bin"] = new byte[120]
        };

        foreach ((string name, byte[] payload) in defaults)
        {
            string target = Path.Combine(BinDir, name);
            if (!File.Exists(target))
            {
                try { File.WriteAllBytes(target, payload); } catch { }
            }
        }
    }

    private const string DefaultCuratedExtraDomains =
        "fortnite.com\namazonaws.com\nawsglobalaccelerator.com\ncloudfront.net\n" +
        "eac-cdn.com\neasy.ac\neasyanticheat.net\n" +
        "epicgames-download1.akamaized.net\nepicgames-download2.akamaized.net\n" +
        "epicgames-download3.akamaized.net\nepicgames-download4.akamaized.net\n" +
        "fortnite-vod.akamaized.net\n" +
        "cloudflarewarp.com\ncloudflare-quic.com\none.one.one.one\n" +
        "dns.adguard-dns.com\ndns.adguard.com\nookla.com\nspeed.cloudflare.com\n" +
        "rutracker.org\nrutracker.net\nrutracker.nl\nt-ru.org\nrutor.info\nrutor.is\n" +
        "tenor.com\ngiphy.com\nttvnw.net\nroblox.com\nrbxcdn.com\nrocketleague.com\n";

    private const string DefaultAwsGameIpsetContent =
        "# AWS EC2 & GameLift EU / Global Accelerator subnets (Fortnite Match & Beacon UDP)\n" +
        "18.156.0.0/14\n18.184.0.0/15\n18.192.0.0/14\n" +
        "3.64.0.0/12\n3.120.0.0/13\n35.156.0.0/14\n" +
        "52.28.0.0/14\n52.57.0.0/16\n52.58.0.0/15\n54.93.0.0/16\n" +
        "13.36.0.0/14\n13.53.0.0/16\n15.160.0.0/15\n16.16.0.0/14\n" +
        "18.130.0.0/15\n51.20.0.0/15\n52.16.0.0/14\n52.47.0.0/16\n" +
        "99.80.0.0/15\n166.117.0.0/16\n";

    private static void SeedDefaultListsIfMissing()
    {
        var fallbackDefaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["list-general-user.txt"] = "# Never leave this file empty\ndomain.example.abc\n",
            ["list-exclude-user.txt"] = "domain.example.abc\n",
            ["ipset-all.txt"] = "203.0.113.113/32\n",
            ["ipset-aws-game.txt"] = DefaultAwsGameIpsetContent,
            ["ipset-exclude-user.txt"] = "203.0.113.113/32\n",
            ["list-general.txt"] =
                "discord.com\ndiscord.gg\ndiscordapp.com\ndiscordapp.net\ndiscord.media\ndis.gd\n" +
                "youtube.com\nyoutu.be\ngooglevideo.com\nytimg.com\nggpht.com\n" +
                "cloudflareclient.com\ncloudflare-dns.com\n" +
                DefaultCuratedExtraDomains +
                "speedtest.net\nwww.speedtest.net\nc.speedtest.net\ncdnst.net\nooklaserver.net\nspeedtestcustom.com\nusbrowserspeed.com\n",
            ["list-exclude.txt"] = "*.ru\n*.su\n*.xn--p1ai\nyandex.ru\nvk.com\nmail.ru\nepicgames.com\nepicgames.dev\nsteampowered.com\nsteamcommunity.com\nsteamstatic.com\n",
            ["ipset-exclude.txt"] = "127.0.0.0/8\n10.0.0.0/8\n172.16.0.0/12\n192.168.0.0/16\n"
        };

        foreach ((string file, string content) in fallbackDefaults)
        {
            string dst = Path.Combine(ListsDir, file);
            if (!File.Exists(dst) || (file == "list-general-user.txt" && new FileInfo(dst).Length == 0))
            {
                File.WriteAllText(dst, content);
            }
        }

        string generalListPath = Path.Combine(ListsDir, "list-general.txt");
        if (File.Exists(generalListPath))
        {
            try
            {
                string currentGeneral = File.ReadAllText(generalListPath);
                if (!currentGeneral.Contains("cdnst.net", StringComparison.OrdinalIgnoreCase))
                {
                    MergeMissingLinesIntoFile(
                        generalListPath,
                        "speedtest.net\nwww.speedtest.net\nc.speedtest.net\ncdnst.net\nooklaserver.net\nspeedtestcustom.com\nusbrowserspeed.com\n");
                }
                if (!currentGeneral.Contains("rutracker.org", StringComparison.OrdinalIgnoreCase))
                {
                    MergeMissingLinesIntoFile(generalListPath, DefaultCuratedExtraDomains);
                }
            }
            catch
            {
            }
        }

        if (File.Exists(AwsGameIpsetPath))
        {
            try
            {
                string currentAwsIpset = File.ReadAllText(AwsGameIpsetPath);
                if (!currentAwsIpset.Contains("18.156.0.0/14", StringComparison.OrdinalIgnoreCase))
                {
                    MergeMissingLinesIntoFile(AwsGameIpsetPath, DefaultAwsGameIpsetContent);
                }
            }
            catch
            {
            }
        }
    }

    public static int MergeMissingLinesIntoFile(string targetFile, string sourceContent)
    {
        if (string.IsNullOrWhiteSpace(sourceContent)) return 0;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            string existingRaw = File.Exists(targetFile) ? File.ReadAllText(targetFile) : string.Empty;
            var existing = new HashSet<string>(
                existingRaw.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !l.StartsWith('#')),
                StringComparer.OrdinalIgnoreCase);

            var added = new List<string>();
            foreach (string rawLine in sourceContent.Split(["\r\n", "\r", "\n"], StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (existing.Add(line)) added.Add(line);
            }

            if (added.Count == 0) return 0;

            string prefix = existingRaw.Length == 0 || existingRaw.EndsWith('\n') ? string.Empty : "\n";
            File.AppendAllText(targetFile, prefix + string.Join("\n", added) + "\n");
            return added.Count;
        }
        catch
        {
            return 0;
        }
    }
}

using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace ZapretFK.Cli.Core;

public sealed class CliConfig
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    public string ActiveStrategy { get; set; } = "general (ALT11)";
    public int GameFilterMode { get; set; } = 0;   // 0=disabled, 1=all, 2=tcp, 3=udp
    public int IpSetMode { get; set; } = 0;        // 0=none, 1=loaded, 2=any
    public string YoutubeWsMode { get; set; } = "ws-disorder"; // disabled, ws-disorder, ws-disorder2, ws-fake
    public bool AutostartService { get; set; } = true;
    public bool FlushDnsOnStart { get; set; } = true;
    public bool DisableQuic { get; set; } = true;
    public string Language { get; set; } = "ru";   // ru, en
    public bool UseArrowNavigation { get; set; } = false;
    public bool ShowAnimations { get; set; } = true;
    public bool CheckUpdatesOnStart { get; set; } = true;
    public string InstalledFlowsealVersion { get; set; } = UpdatesService.DefaultFlowsealVersion;
    public string InstalledCoreVersion { get; set; } = UpdatesService.DefaultCoreVersion;
    public string InstalledCore2Version { get; set; } = UpdatesService.DefaultCore2Version;
    public string InstalledTgProxyVersion { get; set; } = UpdatesService.DefaultTgProxyVersion;
    public bool WarpBetaEnabled { get; set; } = true;
    public string WarpEngineMode { get; set; } = "cf"; // cf, awg
    public string InstalledUsqueVersion { get; set; } = UpdatesService.DefaultUsqueVersion;
    public string InstalledAmneziaWgVersion { get; set; } = UpdatesService.DefaultAmneziaWgVersion;

    public bool TgEnabled { get; set; } = false;
    public bool TgAutoStart { get; set; } = false;
    public bool TgCfProxyFallback { get; set; } = true;
    public string TgHost { get; set; } = "127.0.0.1";
    public int TgPort { get; set; } = 1443;
    public string TgSecret { get; set; } = "fbe0ef2d648014f07fb6f0e41aa2ec03";
    public string TgDcIps { get; set; } = "2:149.154.167.220, 4:149.154.167.220";
    public int TgPoolSize { get; set; } = 8;
    public int TgBufferKb { get; set; } = 512;
    public string TgFakeTlsDomain { get; set; } = string.Empty;

    public TgProxyConfig ToTgProxyConfig()
    {
        int port = TgPort is >= 1 and <= 65535 ? TgPort : 1443;
        string host = string.IsNullOrWhiteSpace(TgHost) ? "127.0.0.1" : TgHost.Trim();
        string secret = TgWsProxyService.NormalizeRaw32Secret(TgSecret);
        if (string.IsNullOrWhiteSpace(secret))
        {
            secret = "fbe0ef2d648014f07fb6f0e41aa2ec03";
        }

        string dcIps = string.IsNullOrWhiteSpace(TgDcIps)
            ? "2:149.154.167.220, 4:149.154.167.220"
            : TgDcIps.Trim();

        return new TgProxyConfig
        {
            Host = host,
            Port = port,
            Secret = secret,
            DcIps = dcIps,
            PoolSize = TgPoolSize is >= 1 and <= 32 ? TgPoolSize : 8,
            BufferKb = TgBufferKb is >= 16 and <= 2048 ? TgBufferKb : 512,
            CfProxyFallback = TgCfProxyFallback,
            FakeTlsDomain = (TgFakeTlsDomain ?? string.Empty).Trim()
        };
    }

    public string BuildTgLink()
    {
        TgProxyConfig c = ToTgProxyConfig();
        return TgWsProxyService.BuildTgLink(c.Host, c.Port, c.Secret, c.FakeTlsDomain);
    }

    public void ResetTgDefaults()
    {
        TgEnabled = false;
        TgAutoStart = false;
        TgCfProxyFallback = true;
        TgHost = "127.0.0.1";
        TgPort = 1443;
        TgSecret = "fbe0ef2d648014f07fb6f0e41aa2ec03";
        TgDcIps = "2:149.154.167.220, 4:149.154.167.220";
        TgPoolSize = 8;
        TgBufferKb = 512;
        TgFakeTlsDomain = string.Empty;
    }

    public static string StripStrategyParens(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "general ALT11";
        }

        string cleaned = name
            .Replace("(", string.Empty, StringComparison.Ordinal)
            .Replace(")", string.Empty, StringComparison.Ordinal);

        while (cleaned.Contains("  ", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("  ", " ", StringComparison.Ordinal);
        }

        cleaned = cleaned.Trim();
        return cleaned.Length == 0 ? "general ALT11" : cleaned;
    }

    public static bool StrategyNamesEqual(string? a, string? b) =>
        string.Equals(StripStrategyParens(a), StripStrategyParens(b), StringComparison.OrdinalIgnoreCase);

    public static string NormalizeStrategyName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "general (ALT11)";
        }

        string cleaned = name.Trim();
        while (cleaned.Contains("  ", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("  ", " ", StringComparison.Ordinal);
        }

        return cleaned.Length == 0 ? "general (ALT11)" : cleaned;
    }

    public static string FormatStrategyDisplayName(string? name)
    {
        string normalized = NormalizeStrategyName(name);
        if (string.Equals(StripStrategyParens(normalized), "general", StringComparison.OrdinalIgnoreCase))
        {
            return "general";
        }

        string work = normalized;
        if (work.StartsWith("general ", StringComparison.OrdinalIgnoreCase) ||
            work.StartsWith("general_", StringComparison.OrdinalIgnoreCase) ||
            work.StartsWith("general-", StringComparison.OrdinalIgnoreCase))
        {
            work = work["general ".Length..].Trim();
        }

        string cleaned = work
            .Replace("(", string.Empty, StringComparison.Ordinal)
            .Replace(")", string.Empty, StringComparison.Ordinal);
        while (cleaned.Contains("  ", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("  ", " ", StringComparison.Ordinal);
        }

        cleaned = cleaned.Trim();
        return cleaned.Length > 0 ? cleaned : normalized;
    }

    public void ResetDefaults()
    {
        GameFilterMode = 0;
        IpSetMode = 0;
        YoutubeWsMode = "ws-disorder";
        AutostartService = true;
        FlushDnsOnStart = true;
        DisableQuic = true;
        ShowAnimations = true;
        UseArrowNavigation = false;
        CheckUpdatesOnStart = true;
        WarpBetaEnabled = true;
        WarpEngineMode = "cf";
        Language = "ru";
    }

    public static CliConfig Load()
    {
        try
        {
            if (!File.Exists(CliPaths.ConfigPath) && File.Exists(CliPaths.LegacyConfigPath))
            {
                try
                {
                    CliPaths.EnsureDirectories();
                    File.Move(CliPaths.LegacyConfigPath, CliPaths.ConfigPath, overwrite: false);
                }
                catch
                {
                    try { File.Copy(CliPaths.LegacyConfigPath, CliPaths.ConfigPath, overwrite: false); } catch { }
                }
            }

            if (File.Exists(CliPaths.ConfigPath))
            {
                string json = File.ReadAllText(CliPaths.ConfigPath, Encoding.UTF8);
                CliConfig? cfg = JsonSerializer.Deserialize<CliConfig>(json, JsonOpts);
                if (cfg != null)
                {
                    string normalizedStrat = NormalizeStrategyName(cfg.ActiveStrategy);
                    string normalizedLang = string.Equals(cfg.Language?.Trim(), "en", StringComparison.OrdinalIgnoreCase)
                        ? "en"
                        : "ru";
                    int clampedGameFilter = cfg.GameFilterMode is >= 0 and <= 3 ? cfg.GameFilterMode : 0;
                    int clampedIpSet = cfg.IpSetMode is >= 0 and <= 2 ? cfg.IpSetMode : 0;
                    int clampedPort = cfg.TgPort is >= 1 and <= 65535 ? cfg.TgPort : 1443;
                    string normalizedWarpMode = string.Equals(cfg.WarpEngineMode?.Trim(), "awg", StringComparison.OrdinalIgnoreCase)
                        ? "awg"
                        : "cf";
                    bool changed = !string.Equals(cfg.ActiveStrategy, normalizedStrat, StringComparison.Ordinal) ||
                                   !string.Equals(cfg.Language, normalizedLang, StringComparison.Ordinal) ||
                                   !string.Equals(cfg.WarpEngineMode, normalizedWarpMode, StringComparison.Ordinal) ||
                                   cfg.GameFilterMode != clampedGameFilter ||
                                   cfg.IpSetMode != clampedIpSet ||
                                   cfg.TgPort != clampedPort;
                    cfg.ActiveStrategy = normalizedStrat;
                    cfg.Language = normalizedLang;
                    cfg.WarpEngineMode = normalizedWarpMode;
                    cfg.GameFilterMode = clampedGameFilter;
                    cfg.IpSetMode = clampedIpSet;
                    cfg.TgPort = clampedPort;
                    if (changed)
                    {
                        cfg.Save();
                    }
                    return cfg;
                }
            }
        }
        catch
        {
        }

        var fresh = new CliConfig();
        fresh.Save();
        return fresh;
    }

    public void Save()
    {
        try
        {
            CliPaths.EnsureDirectories();
            string json = JsonSerializer.Serialize(this, JsonOpts);
            File.WriteAllText(CliPaths.ConfigPath, json, new UTF8Encoding(false));
        }
        catch
        {
        }
    }

    public string GameFilterLabel => GameFilterMode switch
    {
        1 => "TCP+UDP",
        2 => "TCP",
        3 => "UDP",
        _ => "disabled"
    };

    public string IpSetLabel => IpSetMode switch
    {
        1 => "loaded",
        2 => "any",
        _ => "none"
    };

    public string YoutubeWsLabel => (YoutubeWsMode ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "disabled" => "disabled",
        "ws-fake" => "ws-fake",
        "ws-disorder2" => "ws-disorder2",
        _ => "ws-disorder"
    };
}

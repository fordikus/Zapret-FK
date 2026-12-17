using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ZapretFK.Cli.Core;

public readonly record struct DnsPresetInfo(
    string Id,
    string NameRu,
    string NameEn,
    string Primary,
    string Secondary,
    string DohTemplate = "");

public readonly record struct DnsStatusInfo(
    string AdapterName,
    bool IsDhcp,
    string[] Servers,
    string PresetId,
    string DisplayName);

/// <summary>
/// Windows IPv4 DNS reader/writer (via NetworkInterface + netsh), Windows 11 DoH configurator,
/// resolver cache flusher, and multi-protocol DNS ping measurer (TCP:53 / UDP:53 / DoT:853).
/// </summary>
public static class DnsService
{
    public static readonly DnsPresetInfo[] Presets =
    [
        new("cloudflare", "Cloudflare", "Cloudflare", "1.1.1.1", "1.0.0.1", "https://cloudflare-dns.com/dns-query"),
        new("google", "Google", "Google", "8.8.8.8", "8.8.4.4", "https://dns.google/dns-query"),
        new("yandex", "Яндекс", "Yandex", "77.88.8.8", "77.88.8.1", "https://common.dot.dns.yandex.net/dns-query"),
        new("quad9", "Quad9", "Quad9", "9.9.9.9", "149.112.112.112", "https://dns.quad9.net/dns-query"),
        new("adguard", "AdGuard", "AdGuard", "94.140.14.14", "94.140.15.15", "https://dns.adguard-dns.com/dns-query")
    ];

    private static readonly Regex VirtualNicSkipRegex = new(
        @"hyper-v|vethernet|vmware|virtualbox|vbox|loopback|teredo|isatap|wan miniport|bluetooth|npcap|radmin|zerotier|tap|tun|wintun|wireguard|amnezia",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern uint DnsFlushResolverCacheNative();

    public static async Task<DnsStatusInfo> GetActiveDnsInfoAsync(bool russianUi = true)
    {
        string adapterName = DetectPrimaryAdapterName();
        string[] servers = ReadAdapterIpv4DnsServers(adapterName);

        bool isDhcp = false;
        if (!string.IsNullOrEmpty(adapterName))
        {
            if (TryReadAdapterDhcpFromRegistry(adapterName, out bool regDhcp))
            {
                isDhcp = regDhcp;
            }
            else
            {
                string safeAdapter = SanitizeAdapterName(adapterName);
                CmdResult netshRes = await ProcessHelper.RunHiddenAsync(
                    "netsh.exe",
                    $"interface ipv4 show dnsservers name=\"{safeAdapter}\"",
                    2500).ConfigureAwait(false);
                isDhcp = netshRes.StdOut.Contains("DHCP", StringComparison.OrdinalIgnoreCase);
            }
        }

        bool isRouterOrLocalDns = servers.Length == 0 || servers.Any(static s =>
            s.StartsWith("192.168.", StringComparison.Ordinal) ||
            s.StartsWith("10.", StringComparison.Ordinal) ||
            s.StartsWith("172.16.", StringComparison.Ordinal) ||
            s.StartsWith("127.", StringComparison.Ordinal));

        if (isDhcp || isRouterOrLocalDns)
        {
            return new DnsStatusInfo(adapterName, true, servers, "dhcp", russianUi ? "По умолчанию" : "Default");
        }

        string primary = servers[0];
        foreach (DnsPresetInfo preset in Presets)
        {
            if (servers.Contains(preset.Primary, StringComparer.OrdinalIgnoreCase) ||
                servers.Contains(preset.Secondary, StringComparer.OrdinalIgnoreCase))
            {
                return new DnsStatusInfo(adapterName, false, servers, preset.Id, russianUi ? preset.NameRu : preset.NameEn);
            }
        }

        return new DnsStatusInfo(adapterName, false, servers, "custom", primary);
    }

    public static async Task<(bool Success, string AdapterName, string? Error)> ApplyDnsAsync(
        string primary,
        string? secondary = null,
        string? adapterName = null,
        string? dohTemplate = null)
    {
        string p = (primary ?? string.Empty).Trim();
        if (!IPAddress.TryParse(p, out IPAddress? pAddr) || pAddr.AddressFamily != AddressFamily.InterNetwork)
        {
            return (false, string.Empty, "Некорректный IPv4 DNS-адрес.");
        }

        string s = (secondary ?? string.Empty).Trim();
        bool hasSecondary = !string.IsNullOrWhiteSpace(s) &&
                            IPAddress.TryParse(s, out IPAddress? sAddr) &&
                            sAddr.AddressFamily == AddressFamily.InterNetwork;

        string targetAdapter = SanitizeAdapterName(string.IsNullOrWhiteSpace(adapterName) ? DetectPrimaryAdapterName() : adapterName);
        string setCmd = $"interface ipv4 set dnsservers name=\"{targetAdapter}\" source=static address={p} register=primary validate=no";
        string? addCmd = hasSecondary
            ? $"interface ipv4 add dnsservers name=\"{targetAdapter}\" address={s} index=2 validate=no"
            : null;

        List<string> dohCmds = BuildWindows11DohCommands(p, hasSecondary ? s : null, dohTemplate);

        if (ProcessHelper.IsAdministrator())
        {
            var batch = new List<string> { setCmd };
            if (addCmd != null) batch.Add(addCmd);
            bool batchOk = await RunNetshBatchAsync(batch.ToArray()).ConfigureAwait(false);

            if (batchOk)
            {
                if (dohCmds.Count > 0)
                {
                    await RunBestEffortNetshCommandsAsync(dohCmds).ConfigureAwait(false);
                }
                await FlushDnsAsync().ConfigureAwait(false);
                return (true, targetAdapter, null);
            }
        }

        CmdResult res = await ProcessHelper.RunHiddenAsync("netsh.exe", setCmd, 4000).ConfigureAwait(false);
        if (!res.Ok)
        {
            var parts = new List<string> { $"netsh {setCmd}" };
            if (addCmd != null) parts.Add($"netsh {addCmd}");
            foreach (string dc in dohCmds)
            {
                parts.Add($"netsh {dc}");
            }
            parts.Add("ipconfig /flushdns");
            string fullCmd = "/c " + string.Join(" & ", parts);
            bool elevatedOk = await ProcessHelper.RunElevatedAsync("cmd.exe", fullCmd).ConfigureAwait(false);
            return elevatedOk
                ? (true, targetAdapter, null)
                : (false, targetAdapter, string.IsNullOrEmpty(res.StdErr) ? res.StdOut : res.StdErr);
        }

        if (addCmd != null)
        {
            await ProcessHelper.RunHiddenAsync("netsh.exe", addCmd, 4000).ConfigureAwait(false);
        }

        if (dohCmds.Count > 0)
        {
            await RunBestEffortNetshCommandsAsync(dohCmds).ConfigureAwait(false);
        }

        await FlushDnsAsync().ConfigureAwait(false);
        return (true, targetAdapter, null);
    }

    public static bool IsWindows11OrNewer() =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public static List<string> BuildWindows11DohCommands(string primaryIp, string? secondaryIp, string? dohTemplate)
    {
        var cmds = new List<string>();
        if (!IsWindows11OrNewer() || string.IsNullOrWhiteSpace(dohTemplate))
        {
            return cmds;
        }

        string safeUrl = Regex.Replace(dohTemplate.Trim(), "[\"`$&|<>^;\\s]", string.Empty);
        if (!safeUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return cmds;
        }

        cmds.Add($"dns add encryption server={primaryIp} dohtemplate={safeUrl} autoupgrade=yes udpfallback=yes");
        cmds.Add($"dns set encryption server={primaryIp} dohtemplate={safeUrl} autoupgrade=yes udpfallback=yes");
        if (!string.IsNullOrWhiteSpace(secondaryIp))
        {
            cmds.Add($"dns add encryption server={secondaryIp} dohtemplate={safeUrl} autoupgrade=yes udpfallback=yes");
            cmds.Add($"dns set encryption server={secondaryIp} dohtemplate={safeUrl} autoupgrade=yes udpfallback=yes");
        }
        return cmds;
    }

    private static async Task RunBestEffortNetshCommandsAsync(IEnumerable<string> cmds)
    {
        foreach (string cmd in cmds)
        {
            await ProcessHelper.RunHiddenAsync("netsh.exe", cmd, 2500).ConfigureAwait(false);
        }
    }

    public static async Task<(bool Success, string AdapterName, string? Error)> ResetToDhcpAsync(string? adapterName = null)
    {
        string targetAdapter = SanitizeAdapterName(string.IsNullOrWhiteSpace(adapterName) ? DetectPrimaryAdapterName() : adapterName);
        string dhcpCmd = $"interface ipv4 set dnsservers name=\"{targetAdapter}\" source=dhcp";
        CmdResult res = await ProcessHelper.RunHiddenAsync("netsh.exe", dhcpCmd, 4000).ConfigureAwait(false);

        if (!res.Ok)
        {
            bool elevatedOk = await ProcessHelper.RunElevatedAsync("cmd.exe", $"/c netsh {dhcpCmd} && ipconfig /flushdns").ConfigureAwait(false);
            return elevatedOk
                ? (true, targetAdapter, null)
                : (false, targetAdapter, string.IsNullOrEmpty(res.StdErr) ? res.StdOut : res.StdErr);
        }

        await FlushDnsAsync().ConfigureAwait(false);
        return (true, targetAdapter, null);
    }

    public static async Task<bool> FlushDnsAsync()
    {
        try
        {
            if (DnsFlushResolverCacheNative() != 0)
            {
                return true;
            }
        }
        catch
        {
        }

        CmdResult res = await ProcessHelper.RunHiddenAsync("ipconfig.exe", "/flushdns", 2500).ConfigureAwait(false);
        return res.Ok;
    }

    public static async Task<(string Text, int PingMs)> MeasureDnsPingWithMsAsync(
        string ip,
        bool russianUi = true,
        CancellationToken ct = default)
    {
        if (!IPAddress.TryParse(ip, out IPAddress? addr))
        {
            return (russianUi ? "Таймаут" : "Timeout", -1);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(1200);

        int? tcpMs = await ProbeTcpDnsAsync(addr, 53, cts.Token).ConfigureAwait(false);
        if (tcpMs.HasValue)
        {
            return ($"{tcpMs.Value} ms", tcpMs.Value);
        }

        int? udpMs = await ProbeUdpDnsQueryAsync(addr, cts.Token).ConfigureAwait(false);
        if (udpMs.HasValue)
        {
            return ($"{udpMs.Value} ms", udpMs.Value);
        }

        return (russianUi ? "Таймаут" : "Timeout", -1);
    }

    public static async Task<Dictionary<string, (string Text, int PingMs)>> MeasurePresetsPingAsync(
        bool russianUi = true,
        CancellationToken ct = default)
    {
        var tasks = Presets.Select(async preset =>
        {
            (string text, int ms) = await MeasureDnsPingWithMsAsync(preset.Primary, russianUi, ct).ConfigureAwait(false);
            return (preset.Id, text, ms);
        });

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var dict = new Dictionary<string, (string Text, int PingMs)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, text, ms) in results)
        {
            dict[id] = (text, ms);
        }
        return dict;
    }

    public static string DetectPrimaryAdapterName()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(static n =>
                    n.OperationalStatus == OperationalStatus.Up &&
                    n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                    n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .ToList();

            var physical = candidates
                .Where(n => !VirtualNicSkipRegex.IsMatch($"{n.Name} {n.Description}"))
                .ToList();

            var ordered = physical.Count > 0 ? physical.Concat(candidates.Except(physical)) : candidates;

            foreach (NetworkInterface nic in ordered)
            {
                try
                {
                    IPInterfaceProperties props = nic.GetIPProperties();
                    if (props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                                        !IPAddress.Any.Equals(g.Address)))
                    {
                        return nic.Name;
                    }
                }
                catch
                {
                }
            }

            if (candidates.Count > 0)
            {
                return candidates[0].Name;
            }
        }
        catch
        {
        }

        return "Ethernet";
    }

    public static string SanitizeAdapterName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Ethernet";
        }
        return Regex.Replace(name, "[\"`$&|<>^;]", string.Empty).Trim();
    }

    private static string[] ReadAdapterIpv4DnsServers(string adapterName)
    {
        try
        {
            NetworkInterface? nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => string.Equals(n.Name, adapterName, StringComparison.OrdinalIgnoreCase));
            if (nic == null) return [];

            return nic.GetIPProperties().DnsAddresses
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString())
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static bool TryReadAdapterDhcpFromRegistry(string adapterName, out bool isDhcp)
    {
        isDhcp = false;
        try
        {
            NetworkInterface? nic = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => string.Equals(n.Name, adapterName, StringComparison.OrdinalIgnoreCase));
            if (nic == null || string.IsNullOrWhiteSpace(nic.Id)) return false;

            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{nic.Id}");
            if (key == null) return false;

            string staticNs = (key.GetValue("NameServer")?.ToString() ?? string.Empty).Trim();
            isDhcp = string.IsNullOrEmpty(staticNs);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> RunNetshBatchAsync(string[] commands)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo("netsh.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            if (!proc.Start()) return false;

            foreach (string cmd in commands)
            {
                await proc.StandardInput.WriteLineAsync(cmd).ConfigureAwait(false);
            }
            await proc.StandardInput.WriteLineAsync("bye").ConfigureAwait(false);
            proc.StandardInput.Close();

            using var cts = new CancellationTokenSource(4000);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<int?> ProbeTcpDnsAsync(IPAddress addr, int port, CancellationToken ct)
    {
        try
        {
            using var sock = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            var sw = Stopwatch.StartNew();
            await sock.ConnectAsync(addr, port, ct).ConfigureAwait(false);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<int?> ProbeUdpDnsQueryAsync(IPAddress addr, CancellationToken ct)
    {
        try
        {
            byte[] dnsQuery =
            [
                0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x06, (byte)'g', (byte)'o', (byte)'o', (byte)'g', (byte)'l', (byte)'e',
                0x03, (byte)'c', (byte)'o', (byte)'m', 0x00,
                0x00, 0x01, 0x00, 0x01
            ];

            using var udp = new UdpClient(addr.AddressFamily);
            var endpoint = new IPEndPoint(addr, 53);
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(dnsQuery, endpoint, ct).ConfigureAwait(false);
            _ = await udp.ReceiveAsync(ct).ConfigureAwait(false);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch
        {
            return null;
        }
    }
}

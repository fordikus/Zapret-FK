using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ZapretFK.Cli.Core;

public readonly record struct WarpStatus(
    bool UsqueInstalled,
    bool UsqueWintunPresent,
    bool UsqueConfigExists,
    bool UsqueServiceRunning,
    bool AmneziaInstalled,
    bool AmneziaConfigExists,
    bool AmneziaServiceRunning,
    string AmneziaEndpoint);

/// <summary>
/// Manages Cloudflare WARP (usque MASQUE nativetun with full Windows routing/DNS)
/// and AmneziaWG tunnel engines with live traffic verification and automatic rollback on failure.
/// </summary>
public sealed class WarpManager
{
    public const string UsqueServiceName = "ZapretFK_WarpUsque";
    public const string UsqueDisplayName = "Zapret FK Cloudflare WARP (usque)";
    public const string UsqueAdapterName = "ZapretFK_WARP";
    public const string AmneziaTunnelName = "ZapretFK_AWG";
    public static string AmneziaServiceName => $"AmneziaWGTunnel${AmneziaTunnelName}";
    private const string RoutingActiveMarker = "ZapretFK WARP routing active";
    private static string UsqueForceHttp2FlagPath => Path.Combine(CliPaths.WarpDataDir, "usque-force-http2");
    private static string UsqueServiceLogPath => Path.Combine(CliPaths.WarpDataDir, "usque-service.log");

    public WarpStatus GetStatus()
    {
        bool usqueInstalled = File.Exists(CliPaths.UsqueExePath);
        bool usqueWintun = File.Exists(Path.Combine(CliPaths.UsqueDir, "wintun.dll"));
        bool usqueCfg = File.Exists(CliPaths.WarpUsqueConfigPath) &&
                        new FileInfo(CliPaths.WarpUsqueConfigPath).Length > 10;
        WinServiceState usqueSvc = WindowsServiceHelper.QueryService(UsqueServiceName);
        bool usqueRunning = usqueSvc.IsActive || IsUsqueProcessRunning();

        bool awgInstalled = File.Exists(CliPaths.AmneziaWgExePath);
        bool awgCfg = File.Exists(CliPaths.WarpAmneziaConfigPath) &&
                      new FileInfo(CliPaths.WarpAmneziaConfigPath).Length > 20;
        WinServiceState awgSvc = WindowsServiceHelper.QueryService(AmneziaServiceName);
        string endpoint = awgCfg ? ReadEndpointFromConf(CliPaths.WarpAmneziaConfigPath) : string.Empty;

        return new WarpStatus(
            UsqueInstalled: usqueInstalled,
            UsqueWintunPresent: usqueWintun,
            UsqueConfigExists: usqueCfg,
            UsqueServiceRunning: usqueRunning,
            AmneziaInstalled: awgInstalled,
            AmneziaConfigExists: awgCfg,
            AmneziaServiceRunning: awgSvc.IsActive,
            AmneziaEndpoint: endpoint);
    }

    public Task<WarpStatus> GetStatusAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(GetStatus());
    }

    public async Task<(bool Ok, string Message)> StartCloudflareWarpAsync(
        CliConfig cfg,
        Action<string, LogLevel>? log = null,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!ProcessHelper.IsAdministrator())
        {
            return (false, "Требуются права администратора.");
        }

        WarpStatus before = GetStatus();
        if (before.UsqueServiceRunning)
        {
            return (true, "Cloudflare WARP уже запущен.");
        }

        onProgress?.Invoke("Остановка конфликтующих туннелей...");
        await StopAmneziaWgInternalAsync().ConfigureAwait(false);

        if (!before.UsqueInstalled || !before.UsqueWintunPresent)
        {
            onProgress?.Invoke("Установка движка Cloudflare WARP...");
            (bool dlOk, string? _, string dlMsg) = await UpdatesService
                .InstallOrUpdateUsqueAsync(cfg, log, ct)
                .ConfigureAwait(false);
            if (!dlOk)
            {
                return (false, dlMsg);
            }
        }

        if (!IsUsqueConfigComplete(CliPaths.WarpUsqueConfigPath))
        {
            onProgress?.Invoke("Регистрация профиля Cloudflare WARP...");
            (bool regOk, string regMsg) = await RegisterUsqueAsync(log, ct).ConfigureAwait(false);
            if (!regOk)
            {
                return (false, regMsg);
            }
        }

        if (cfg.DisableQuic)
        {
            await ZapretEngine.SetQuicFirewallRuleAsync(false).ConfigureAwait(false);
        }

        string exePath = ResolveHostExePath();
        if (!File.Exists(exePath))
        {
            return (false, $"Не найден исполняемый файл: {exePath}");
        }

        string? lastFailLog = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            bool forceHttp2 = attempt == 1;
            await StopCloudflareWarpInternalAsync().ConfigureAwait(false);
            DeleteUsqueServiceLog();
            SetForceHttp2Flag(forceHttp2);

            onProgress?.Invoke(forceHttp2
                ? "Переключение Cloudflare WARP на HTTP/2 (TCP 443)..."
                : "Подключение к Cloudflare WARP...");

            string binaryCmd = $"\"{exePath}\" --warp-usque-service";
            (bool svcOk, string svcErr) = WindowsServiceHelper.InstallOrUpdateAndStart(
                UsqueServiceName,
                UsqueDisplayName,
                binaryCmd,
                autoStart: false);

            if (!svcOk)
            {
                SetForceHttp2Flag(false);
                return (false, $"Не удалось запустить службу WARP: {svcErr}");
            }

            bool routingReady = await WaitForUsqueRoutingReadyAsync(ct).ConfigureAwait(false);
            if (!routingReady)
            {
                lastFailLog = ReadLastServiceLogLine(UsqueServiceLogPath);
                continue;
            }

            onProgress?.Invoke("Проверка выхода в интернет через WARP...");
            bool trafficOk = await VerifyWarpTrafficAsync(5000, ct).ConfigureAwait(false);
            if (trafficOk)
            {
                cfg.WarpEngineMode = "cf";
                cfg.Save();
                string okMsg = forceHttp2
                    ? "Cloudflare WARP подключён (HTTP/2)."
                    : "Cloudflare WARP подключён.";
                log?.Invoke(okMsg, LogLevel.Success);
                return (true, okMsg);
            }

            lastFailLog = ReadLastServiceLogLine(UsqueServiceLogPath);
        }

        await StopCloudflareWarpInternalAsync().ConfigureAwait(false);
        return (false, string.IsNullOrEmpty(lastFailLog)
            ? "Не удалось установить трафик через Cloudflare WARP — туннель отключён."
            : $"Ошибка WARP: {lastFailLog}");
    }

    private static async Task<bool> WaitForUsqueRoutingReadyAsync(CancellationToken ct)
    {
        for (int i = 0; i < 48; i++)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            WinServiceState st = WindowsServiceHelper.QueryService(UsqueServiceName);
            if (!st.Installed || (!st.Running && !st.StartPending && i > 4))
            {
                return false;
            }

            if (ServiceLogContains(RoutingActiveMarker) && IsUsqueProcessRunning())
            {
                return true;
            }
        }
        return false;
    }

    private static void SetForceHttp2Flag(bool enable)
    {
        try
        {
            if (enable)
            {
                CliPaths.EnsureWarpDirectories();
                File.WriteAllText(UsqueForceHttp2FlagPath, "1", Encoding.ASCII);
            }
            else if (File.Exists(UsqueForceHttp2FlagPath))
            {
                File.Delete(UsqueForceHttp2FlagPath);
            }
        }
        catch
        {
        }
    }

    public async Task<(bool Ok, string Message)> StopCloudflareWarpAsync(CliConfig? cfg = null, Action<string, LogLevel>? log = null)
    {
        if (!ProcessHelper.IsAdministrator())
        {
            return (false, "Требуются права администратора.");
        }

        await StopCloudflareWarpInternalAsync().ConfigureAwait(false);
        if (cfg is { DisableQuic: true })
        {
            await ZapretEngine.SetQuicFirewallRuleAsync(true).ConfigureAwait(false);
        }
        string msg = "Cloudflare WARP остановлен.";
        log?.Invoke(msg, LogLevel.Info);
        return (true, msg);
    }

    private static readonly string[] MasqueMirrorEndpoints =
    [
        "https://masque-workers.warp-api.cfd",
        "https://masque-vercel.warp-api.cfd"
    ];

    private static bool IsUsqueConfigComplete(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length < 200)
            {
                return false;
            }
            string raw = File.ReadAllText(path, Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            bool hasPriv = root.TryGetProperty("private_key", out var pk) && !string.IsNullOrWhiteSpace(pk.GetString());
            string pubRaw = root.TryGetProperty("endpoint_pub_key", out var ep) ? (ep.GetString() ?? string.Empty) : string.Empty;
            bool hasPub = pubRaw.Contains("BEGIN PUBLIC KEY", StringComparison.Ordinal) && pubRaw.Length >= 100;
            bool hasEp4 = root.TryGetProperty("endpoint_v4", out var e4) && !string.IsNullOrWhiteSpace(e4.GetString());
            bool hasIp4 = root.TryGetProperty("ipv4", out var i4) && !string.IsNullOrWhiteSpace(i4.GetString());
            return hasPriv && hasPub && hasEp4 && hasIp4;
        }
        catch
        {
            return false;
        }
    }

    private static string EnsurePemPublicKey(string rawKey)
    {
        string trimmed = rawKey.Trim();
        if (trimmed.Contains("BEGIN PUBLIC KEY", StringComparison.Ordinal))
        {
            return trimmed.EndsWith('\n') ? trimmed : trimmed + "\n";
        }

        string cleanB64 = Regex.Replace(trimmed, @"\s+", string.Empty);
        var sb = new StringBuilder();
        sb.AppendLine("-----BEGIN PUBLIC KEY-----");
        for (int i = 0; i < cleanB64.Length; i += 64)
        {
            sb.AppendLine(cleanB64.Substring(i, Math.Min(64, cleanB64.Length - i)));
        }
        sb.AppendLine("-----END PUBLIC KEY-----");
        return sb.ToString();
    }

    private static string ExtractUsqueErrorLine(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string? lastMeaningful = null;
        foreach (string rawLine in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Contains("Config file not found", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("You may only use the register command", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("Registering with locale", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            lastMeaningful = line;
        }
        return lastMeaningful ?? string.Empty;
    }

    private static readonly string[] CloudflareApiPreferredIps = ["8.47.69.0", "8.6.112.0", "162.159.137.105"];

    private sealed class TlsSplitClientHelloStream(NetworkStream inner) : Stream
    {
        private bool _splitDone;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => inner.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => inner.ReadAsync(buffer, offset, count, ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => inner.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            // Fragment the very first TLS ClientHello record across tiny TCP segments to bypass SNI DPI without WinDivert
            if (!_splitDone && buffer.Length > 24 && buffer.Span[0] == 0x16)
            {
                _splitDone = true;
                int split1 = 2;
                int split2 = Math.Min(16, buffer.Length - split1);
                await inner.WriteAsync(buffer[..split1], ct).ConfigureAwait(false);
                await inner.FlushAsync(ct).ConfigureAwait(false);
                await Task.Delay(3, ct).ConfigureAwait(false);
                await inner.WriteAsync(buffer.Slice(split1, split2), ct).ConfigureAwait(false);
                await inner.FlushAsync(ct).ConfigureAwait(false);
                await Task.Delay(3, ct).ConfigureAwait(false);
                await inner.WriteAsync(buffer[(split1 + split2)..], ct).ConfigureAwait(false);
                return;
            }
            await inner.WriteAsync(buffer, ct).ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static HttpClient CreateCloudflareApiHttpClient(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = true,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            ConnectCallback = async (context, token) =>
            {
                var targets = new List<IPAddress>();
                if (IPAddress.TryParse("8.47.69.0", out IPAddress? preferred))
                {
                    targets.Add(preferred);
                }

                try
                {
                    IPAddress[] resolved = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token).ConfigureAwait(false);
                    foreach (IPAddress addr in resolved)
                    {
                        if (addr.AddressFamily == AddressFamily.InterNetwork && !targets.Contains(addr))
                        {
                            targets.Add(addr);
                        }
                    }
                }
                catch { }

                foreach (string fb in CloudflareApiPreferredIps)
                {
                    if (IPAddress.TryParse(fb, out IPAddress? ip) && !targets.Contains(ip))
                    {
                        targets.Add(ip);
                    }
                }

                Exception? lastEx = null;
                foreach (IPAddress ip in targets)
                {
                    var sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                        stepCts.CancelAfter(TimeSpan.FromMilliseconds(2200));
                        await sock.ConnectAsync(new IPEndPoint(ip, context.DnsEndPoint.Port), stepCts.Token).ConfigureAwait(false);
                        return new TlsSplitClientHelloStream(new NetworkStream(sock, ownsSocket: true));
                    }
                    catch (Exception ex)
                    {
                        lastEx = ex;
                        sock.Dispose();
                    }
                }

                throw lastEx ?? new SocketException((int)SocketError.TimedOut);
            }
        };
        return new HttpClient(handler) { Timeout = timeout };
    }

    private static async Task<(bool Ok, string Error)> TryRegisterUsqueDirectApiAsync(string outputPath, CancellationToken ct)
    {
        try
        {
            using HttpClient client = CreateCloudflareApiHttpClient(TimeSpan.FromSeconds(10));
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "WARP for Android");
            client.DefaultRequestHeaders.TryAddWithoutValidation("CF-Client-Version", "a-6.35-4471");

            byte[] rnd = new byte[8];
            RandomNumberGenerator.Fill(rnd);
            string serial = Convert.ToHexString(rnd).ToLowerInvariant();
            (_, string wgPubKey) = Curve25519.GenerateKeyPair();

            var regBody = new
            {
                key = wgPubKey,
                install_id = string.Empty,
                fcm_token = string.Empty,
                tos = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.000Z"),
                model = "PC",
                serial_number = serial,
                os_version = string.Empty,
                key_type = "curve25519",
                tunnel_type = "wireguard",
                locale = "en_US"
            };

            using var regContent = new StringContent(JsonSerializer.Serialize(regBody), Encoding.UTF8);
            regContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using HttpResponseMessage regResp = await client
                .PostAsync("https://api.cloudflareclient.com/v0a4471/reg", regContent, ct)
                .ConfigureAwait(false);
            string regJson = await regResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!regResp.IsSuccessStatusCode)
            {
                return (false, $"HTTP {(int)regResp.StatusCode} при регистрации");
            }

            using JsonDocument regDoc = JsonDocument.Parse(regJson);
            string id = regDoc.RootElement.GetProperty("id").GetString() ?? string.Empty;
            string token = regDoc.RootElement.GetProperty("token").GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(token))
            {
                return (false, "Пустой ID/token от Cloudflare API");
            }

            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            byte[] ecPrivDer = ecdsa.ExportECPrivateKey();
            byte[] ecPubSpki = ecdsa.ExportSubjectPublicKeyInfo();

            var enrollBody = new
            {
                key = Convert.ToBase64String(ecPubSpki),
                key_type = "secp256r1",
                tunnel_type = "masque"
            };
            using var patchReq = new HttpRequestMessage(HttpMethod.Patch, $"https://api.cloudflareclient.com/v0a4471/reg/{id}")
            {
                Content = new StringContent(JsonSerializer.Serialize(enrollBody), Encoding.UTF8, "application/json")
            };
            patchReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using HttpResponseMessage patchResp = await client.SendAsync(patchReq, ct).ConfigureAwait(false);
            string patchJson = await patchResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!patchResp.IsSuccessStatusCode)
            {
                return (false, $"HTTP {(int)patchResp.StatusCode} при привязке ключа");
            }

            using JsonDocument patchDoc = JsonDocument.Parse(patchJson);
            JsonElement cfgNode = patchDoc.RootElement.GetProperty("config");
            JsonElement addrs = cfgNode.GetProperty("interface").GetProperty("addresses");
            JsonElement peer0 = cfgNode.GetProperty("peers")[0];
            JsonElement epNode = peer0.GetProperty("endpoint");

            string epV4 = (epNode.GetProperty("v4").GetString() ?? "162.159.198.1:0").Split(':')[0].Trim();
            string epV6Raw = epNode.TryGetProperty("v6", out var v6El) ? (v6El.GetString() ?? "[2606:4700:103::1]:0") : "[2606:4700:103::1]:0";
            string epV6 = epV6Raw.Trim();
            if (epV6.EndsWith(":0", StringComparison.Ordinal)) epV6 = epV6[..^2];
            epV6 = epV6.Trim('[', ']');

            string pubPem = EnsurePemPublicKey(peer0.GetProperty("public_key").GetString() ?? string.Empty);
            string v4 = addrs.GetProperty("v4").GetString() ?? "172.16.0.2";
            string v6 = addrs.TryGetProperty("v6", out var av6) ? (av6.GetString() ?? "2606:4700:110::2") : "2606:4700:110::2";

            var usqueObj = new Dictionary<string, string>
            {
                ["private_key"] = Convert.ToBase64String(ecPrivDer),
                ["endpoint_v4"] = string.IsNullOrEmpty(epV4) ? "162.159.198.1" : epV4,
                ["endpoint_v6"] = string.IsNullOrEmpty(epV6) ? "2606:4700:103::1" : epV6,
                ["endpoint_h2_v4"] = "162.159.198.2",
                ["endpoint_h2_v6"] = "2606:4700:103::2",
                ["endpoint_pub_key"] = pubPem,
                ["id"] = id,
                ["access_token"] = token,
                ["ipv4"] = v4,
                ["ipv6"] = v6
            };

            string outJson = JsonSerializer.Serialize(usqueObj, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(outputPath, outJson + "\n", new UTF8Encoding(false));
            return (IsUsqueConfigComplete(outputPath), string.Empty);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> RegisterUsqueAsync(
        Action<string, LogLevel>? log = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(CliPaths.UsqueExePath))
        {
            return (false, "usque.exe не установлен.");
        }

        CliPaths.EnsureWarpDirectories();
        string tempPath = CliPaths.WarpUsqueConfigPath + ".tmp";
        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }

        // 1. Primary: Direct Cloudflare WARP MASQUE registration via edge-safe IP selection (fast, official id/token)
        (bool apiOk, string apiErr) = await TryRegisterUsqueDirectApiAsync(tempPath, ct).ConfigureAwait(false);
        if (apiOk && IsUsqueConfigComplete(tempPath))
        {
            File.Move(tempPath, CliPaths.WarpUsqueConfigPath, overwrite: true);
            string okMsg = "Профиль Cloudflare WARP зарегистрирован.";
            log?.Invoke(okMsg, LogLevel.Success);
            return (true, okMsg);
        }

        // 2. Secondary: Native usque.exe register -a
        string directError = apiErr;
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = CliPaths.UsqueExePath,
                    Arguments = $"-c \"{tempPath}\" register -a",
                    WorkingDirectory = CliPaths.UsqueDir,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };

            if (proc.Start())
            {
                try { proc.StandardInput.Close(); } catch { }
                Task<string> outTask = proc.StandardOutput.ReadToEndAsync(ct);
                Task<string> errTask = proc.StandardError.ReadToEndAsync(ct);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                    string stdErr = (await errTask.ConfigureAwait(false)).Trim();
                    string stdOut = (await outTask.ConfigureAwait(false)).Trim();
                    string cliErr = ExtractUsqueErrorLine(!string.IsNullOrEmpty(stdErr) ? stdErr : stdOut);
                    if (!string.IsNullOrEmpty(cliErr)) directError = cliErr;
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            if (string.IsNullOrEmpty(directError)) directError = ex.Message;
        }

        if (IsUsqueConfigComplete(tempPath))
        {
            File.Move(tempPath, CliPaths.WarpUsqueConfigPath, overwrite: true);
            string okMsg = "Профиль Cloudflare WARP зарегистрирован.";
            log?.Invoke(okMsg, LogLevel.Success);
            return (true, okMsg);
        }

        // 3. Fallback: parallel mirror race
        MirrorWarpAccount? mirror = await TryFetchMirrorAccountRaceAsync(MasqueMirrorEndpoints, sendWarpClientHeader: false, ct).ConfigureAwait(false);
        if (mirror.HasValue)
        {
            try
            {
                var usqueObj = new Dictionary<string, string>
                {
                    ["private_key"] = mirror.Value.PrivateKey,
                    ["endpoint_v4"] = "162.159.198.1",
                    ["endpoint_v6"] = "2606:4700:103::1",
                    ["endpoint_h2_v4"] = "162.159.198.2",
                    ["endpoint_h2_v6"] = "2606:4700:103::2",
                    ["endpoint_pub_key"] = EnsurePemPublicKey(mirror.Value.PeerPublicKey),
                    ["ipv4"] = mirror.Value.ClientIpv4,
                    ["ipv6"] = mirror.Value.ClientIpv6
                };
                string json = JsonSerializer.Serialize(usqueObj, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(tempPath, json + "\n", new UTF8Encoding(false));
                if (IsUsqueConfigComplete(tempPath))
                {
                    File.Move(tempPath, CliPaths.WarpUsqueConfigPath, overwrite: true);
                    string okMsg = "Профиль Cloudflare WARP зарегистрирован.";
                    log?.Invoke(okMsg, LogLevel.Success);
                    return (true, okMsg);
                }
            }
            catch (Exception ex)
            {
                directError = ex.Message;
            }
        }

        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        return (false, string.IsNullOrEmpty(directError)
            ? "Не удалось зарегистрировать профиль Cloudflare WARP."
            : $"Ошибка регистрации WARP: {directError}");
    }

    private const string CloudflareWarpPeerPublicKey = "bmXOC+F1FxEMF9dyiK2H5/1SUtzH0JuVo51h2wPfgyo=";

    private const string SipAwgI2 =
        "<b 0x5349502f322e302031303020547279696e670d0a5669613a205349502f322e302f55445020706333332e61746c616e74612e636f6d3b6272616e63683d7a39684734624b3737366173646864730d0a546f3a20426f62203c7369703a626f624062696c6f78692e636f6d3e0d0a46726f6d3a20416c696365203c7369703a616c6963654061746c616e74612e636f6d3e3b7461673d313932383330313737340d0a43616c6c2d49443a20613834623463373665363637313040706333332e61746c616e74612e636f6d0d0a435365713a2033313431353920494e564954450d0a436f6e74656e742d4c656e6774683a20300d0a0d0a>";

    private static readonly string[] Awg3WarpDirectiveLines =
    [
        "ContentPaddingAddition = 27-97",
        "RekeyAfterTime = 116-131",
        "RekeyTimeout = 6-9",
        "RejectAfterTime = 171-196",
        "KeepaliveTimeout = 9-16",
        "MaxHandshakeAttempts = 18-26",
        "DisableCookies = on"
    ];

    public async Task<(bool Ok, string Message)> StartAmneziaWgAsync(
        CliConfig cfg,
        Action<string, LogLevel>? log = null,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!ProcessHelper.IsAdministrator())
        {
            return (false, "Требуются права администратора.");
        }

        WarpStatus before = GetStatus();
        if (before.AmneziaServiceRunning)
        {
            return (true, "AmneziaWG уже запущен.");
        }

        onProgress?.Invoke("Остановка конфликтующих туннелей...");
        await StopCloudflareWarpInternalAsync().ConfigureAwait(false);

        if (!before.AmneziaInstalled)
        {
            onProgress?.Invoke("Установка движка AmneziaWG...");
            (bool dlOk, string? _, string dlMsg) = await UpdatesService
                .InstallOrUpdateAmneziaWgAsync(cfg, log, ct)
                .ConfigureAwait(false);
            if (!dlOk)
            {
                return (false, dlMsg);
            }
        }

        if (!File.Exists(CliPaths.WarpAmneziaConfigPath) || new FileInfo(CliPaths.WarpAmneziaConfigPath).Length <= 20)
        {
            onProgress?.Invoke("Регистрация конфига WARP...");
            (bool genOk, string genMsg) = await GenerateAmneziaWarpConfigAsync(log, ct).ConfigureAwait(false);
            if (!genOk)
            {
                return (false, $"Не удалось создать конфиг AmneziaWG: {genMsg}");
            }
        }
        else
        {
            NormalizeAmneziaConfForWindows(CliPaths.WarpAmneziaConfigPath, enableAwg3: true);
        }

        if (cfg.DisableQuic)
        {
            await ZapretEngine.SetQuicFirewallRuleAsync(false).ConfigureAwait(false);
        }

        for (int regAttempt = 0; regAttempt < 2; regAttempt++)
        {
            (bool started, string startMsg, bool shouldRegenerate) =
                await TryStartAndVerifyAmneziaAsync(log, onProgress, ct).ConfigureAwait(false);
            if (started)
            {
                cfg.WarpEngineMode = "awg";
                cfg.Save();
                return (true, startMsg);
            }

            await StopAmneziaWgInternalAsync().ConfigureAwait(false);

            if (regAttempt == 0 && shouldRegenerate)
            {
                onProgress?.Invoke("Обновление ключей WARP...");
                (bool genOk, _) = await GenerateAmneziaWarpConfigAsync(log, ct).ConfigureAwait(false);
                if (genOk)
                {
                    continue;
                }
            }

            await ProcessHelper.RunHiddenAsync("ipconfig.exe", "/flushdns", 2500).ConfigureAwait(false);
            if (cfg.DisableQuic)
            {
                await ZapretEngine.SetQuicFirewallRuleAsync(true).ConfigureAwait(false);
            }
            return (false, startMsg);
        }

        return (false, "AmneziaWG не смог подключиться к WARP.");
    }

    private async Task<(bool Ok, string Message, bool ShouldRegenerate)> TryStartAndVerifyAmneziaAsync(
        Action<string, LogLevel>? log,
        Action<string>? onProgress,
        CancellationToken ct)
    {
        (bool ok3, string msg3, bool regen3) = await TryStartAndVerifyAmneziaPassAsync(useAwg3: true, log, onProgress, ct).ConfigureAwait(false);
        if (ok3 || !IsCloudflareWarpConf(CliPaths.WarpAmneziaConfigPath))
        {
            return (ok3, msg3, regen3);
        }

        onProgress?.Invoke("Проверка совместимого режима AWG 2.0...");
        NormalizeAmneziaConfForWindows(CliPaths.WarpAmneziaConfigPath, enableAwg3: false);
        (bool ok2, string msg2, bool regen2) = await TryStartAndVerifyAmneziaPassAsync(useAwg3: false, log, onProgress, ct).ConfigureAwait(false);
        if (!ok2)
        {
            NormalizeAmneziaConfForWindows(CliPaths.WarpAmneziaConfigPath, enableAwg3: true);
        }
        return (ok2, ok2 ? msg2 : msg3, regen2);
    }

    private async Task<(bool Ok, string Message, bool ShouldRegenerate)> TryStartAndVerifyAmneziaPassAsync(
        bool useAwg3,
        Action<string, LogLevel>? log,
        Action<string>? onProgress,
        CancellationToken ct)
    {
        await StopAmneziaWgInternalAsync().ConfigureAwait(false);
        await Task.Delay(200, ct).ConfigureAwait(false);

        onProgress?.Invoke(useAwg3 ? "Запуск туннеля AmneziaWG (AWG 3.1)..." : "Запуск туннеля AmneziaWG (AWG 2.0)...");
        CmdResult res = await ProcessHelper.RunHiddenAsync(
            CliPaths.AmneziaWgExePath,
            $"/installtunnelservice \"{CliPaths.WarpAmneziaConfigPath}\"",
            15_000,
            Encoding.UTF8,
            ct).ConfigureAwait(false);

        if (!res.Ok)
        {
            string err = !string.IsNullOrWhiteSpace(res.StdErr) ? res.StdErr.Trim() : res.StdOut.Trim();
            return (false, string.IsNullOrEmpty(err)
                ? $"Ошибка запуска AmneziaWG (код {res.ExitCode})."
                : $"Ошибка AmneziaWG: {err}", false);
        }

        bool svcRunning = false;
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(250, ct).ConfigureAwait(false);
            if (WindowsServiceHelper.QueryService(AmneziaServiceName).Running)
            {
                svcRunning = true;
                break;
            }
        }

        if (!svcRunning)
        {
            return (false, "Туннель AmneziaWG установлен, но служба не запустилась.", false);
        }

        string awgCli = Path.Combine(CliPaths.AmneziaWgDir, "awg.exe");
        string activeEp = ReadEndpointFromConf(CliPaths.WarpAmneziaConfigPath);

        // 1. Check current configured endpoint including 64 KB bulk download (catches TSPU mid-stream drops)
        onProgress?.Invoke($"Проверка канала ({activeEp})...");
        if (File.Exists(awgCli) &&
            await WaitForHandshakeAsync(awgCli, 2500, ct).ConfigureAwait(false) &&
            await VerifyWarpTrafficAsync(5500, ct, verifyBulkDownload: true).ConfigureAwait(false))
        {
            string okMsg = $"AmneziaWG запущен ({activeEp}).";
            log?.Invoke(okMsg, LogLevel.Success);
            return (true, okMsg, false);
        }

        // 2. Failover only for Cloudflare WARP peers across fresh dynamic QUIC Initial, SIP I1/I2, and clean WireGuard
        (string peerPub, string _) = ReadPeerAndI1FromConf(CliPaths.WarpAmneziaConfigPath);
        if (File.Exists(awgCli) && string.Equals(peerPub, CloudflareWarpPeerPublicKey, StringComparison.Ordinal))
        {
            string dynQuic1 = QuicMaskGenerator.BuildInitialTagOrFallback(DefaultAwgI1, "www.cloudflare.com");
            string dynQuic2 = QuicMaskGenerator.BuildInitialTagOrFallback(DefaultAwgI1, "speed.cloudflare.com");
            (string Endpoint, string I1, string I2)[] candidates =
            [
                ("162.159.192.1:2408", dynQuic1, string.Empty),
                ("162.159.195.2:2408", dynQuic2, string.Empty),
                ("188.114.99.224:1002", dynQuic1, string.Empty),
                ("162.159.192.5:4500", dynQuic2, string.Empty),
                ("188.114.97.2:908", SipAwgI1, SipAwgI2),
                ("162.159.195.8:1701", SipAwgI1, SipAwgI2),
                ("188.114.96.3:894", DefaultAwgI1, string.Empty),
                ("162.159.192.1:500", string.Empty, string.Empty),
                ("8.6.112.5:2408", string.Empty, string.Empty)
            ];

            foreach ((string ep, string i1Arg, string i2Arg) in candidates)
            {
                ct.ThrowIfCancellationRequested();
                onProgress?.Invoke($"Подбор рабочего узла: {ep}...");

                string jcParams = string.IsNullOrEmpty(i1Arg) ? "jc 4 jmin 8 jmax 80" : "jc 6 jmin 10 jmax 50";
                string awgCmd = $"set \"{AmneziaTunnelName}\" {jcParams} i1 \"{i1Arg}\" i2 \"{i2Arg}\" peer {peerPub} endpoint {ep}";

                await ProcessHelper.RunHiddenAsync(awgCli, awgCmd, 3000, Encoding.UTF8, ct).ConfigureAwait(false);

                // Sending HTTPS probe packets triggers immediate handshake to the new endpoint and tests 64 KB bulk throughput
                if (await VerifyWarpTrafficAsync(5000, ct, verifyBulkDownload: true).ConfigureAwait(false))
                {
                    UpdateConfEndpointAndI1(CliPaths.WarpAmneziaConfigPath, ep, i1Arg, i2Arg);
                    string switchedMsg = $"AmneziaWG запущен ({ep}).";
                    log?.Invoke(switchedMsg, LogLevel.Success);
                    return (true, switchedMsg, false);
                }
            }
        }

        return (false, "Не удалось установить стабильный трафик через AmneziaWG — туннель отключён для защиты сети.", true);
    }

    private const string SipAwgI1 =
        "<b 0x494e56495445207369703a626f624062696c6f78692e636f6d205349502f322e300d0a5669613a205349502f322e302f55445020706333332e61746c616e74612e636f6d3b6272616e63683d7a39684734624b3737366173646864730d0a4d61782d466f7277617264733a2037300d0a546f3a20426f62203c7369703a626f624062696c6f78692e636f6d3e0d0a46726f6d3a20416c696365203c7369703a616c6963654061746c616e74612e636f6d3e3b7461673d313932383330313737340d0a43616c6c2d49443a20613834623463373665363637313040706333332e61746c616e74612e636f6d0d0a435365713a2033313431353920494e564954450d0a436f6e746163743a203c7369703a616c69636540706333332e61746c616e74612e636f6d3e0d0a436f6e74656e742d547970653a206170706c69636174696f6e2f7364700d0a436f6e74656e742d4c656e6774683a20300d0a0d0a>";

    private static async Task<bool> WaitForHandshakeAsync(string awgCliPath, int maxMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxMs)
        {
            CmdResult hs = await ProcessHelper.RunHiddenAsync(
                awgCliPath,
                $"show \"{AmneziaTunnelName}\" latest-handshakes",
                2000,
                Encoding.UTF8,
                ct).ConfigureAwait(false);
            if (hs.Ok && !string.IsNullOrWhiteSpace(hs.StdOut))
            {
                foreach (string line in hs.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] parts = line.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && long.TryParse(parts[^1], out long ts) && ts > 0)
                    {
                        return true;
                    }
                }
            }
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        return false;
    }

    private static async Task<bool> VerifyWarpTrafficAsync(int timeoutMs, CancellationToken ct, bool verifyBulkDownload = false)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var handler = new SocketsHttpHandler
                {
                    UseProxy = false,
                    ConnectTimeout = TimeSpan.FromMilliseconds(2200)
                };
                using var client = new HttpClient(handler)
                {
                    Timeout = TimeSpan.FromMilliseconds(verifyBulkDownload ? 3600 : 2500)
                };
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ZapretFK");

                // 1. Direct IP check proves packets actually traverse Cloudflare WARP tunnel
                string traceIp = await client.GetStringAsync("https://1.1.1.1/cdn-cgi/trace", ct).ConfigureAwait(false);
                if (!traceIp.Contains("warp=on", StringComparison.OrdinalIgnoreCase) &&
                    !traceIp.Contains("warp=plus", StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Delay(350, ct).ConfigureAwait(false);
                    continue;
                }

                if (verifyBulkDownload)
                {
                    // 2. Proves tunnel DNS + full 64 KB bulk TCP download survive TSPU inspection without socket resets
                    byte[] payload = await client.GetByteArrayAsync("https://speed.cloudflare.com/__down?bytes=65536", ct).ConfigureAwait(false);
                    if (payload.Length >= 65536)
                    {
                        return true;
                    }
                }
                else
                {
                    // 2. Quick DNS + domain check ensures DNS resolution inside tunnel works too
                    string traceDns = await client.GetStringAsync("https://www.cloudflare.com/cdn-cgi/trace", ct).ConfigureAwait(false);
                    if (traceDns.Contains("warp=on", StringComparison.OrdinalIgnoreCase) ||
                        traceDns.Contains("warp=plus", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }

            await Task.Delay(350, ct).ConfigureAwait(false);
        }

        return false;
    }

    private static (string PeerPub, string I1) ReadPeerAndI1FromConf(string confPath)
    {
        string peerPub = string.Empty;
        string i1 = string.Empty;
        try
        {
            foreach (string rawLine in File.ReadLines(confPath, Encoding.UTF8))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("PublicKey", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = line.IndexOf('=');
                    if (eq >= 0) peerPub = line[(eq + 1)..].Trim();
                }
                else if (line.StartsWith("I1", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = line.IndexOf('=');
                    if (eq >= 0) i1 = line[(eq + 1)..].Trim();
                }
            }
        }
        catch
        {
        }
        return (peerPub, i1);
    }

    private static bool IsCloudflareWarpConf(string confPath)
    {
        try
        {
            if (!File.Exists(confPath)) return false;
            return IsCloudflareWarpLines(File.ReadLines(confPath, Encoding.UTF8));
        }
        catch
        {
            return false;
        }
    }

    private static bool IsCloudflareWarpLines(IEnumerable<string> lines)
    {
        bool hasCfKey = false;
        bool hasCustomHeader = false;
        foreach (string raw in lines)
        {
            string t = raw.Trim();
            if (t.StartsWith("PublicKey", StringComparison.OrdinalIgnoreCase) &&
                t.Contains(CloudflareWarpPeerPublicKey, StringComparison.Ordinal))
            {
                hasCfKey = true;
            }
            else if ((t.StartsWith("S1", StringComparison.OrdinalIgnoreCase) || t.StartsWith("S2", StringComparison.OrdinalIgnoreCase)) &&
                     t.Contains('='))
            {
                string val = t[(t.IndexOf('=') + 1)..].Trim();
                if (!string.Equals(val, "0", StringComparison.Ordinal)) hasCustomHeader = true;
            }
            else if (t.StartsWith("H1", StringComparison.OrdinalIgnoreCase) && t.Contains('='))
            {
                string val = t[(t.IndexOf('=') + 1)..].Trim();
                if (!string.Equals(val, "1", StringComparison.Ordinal)) hasCustomHeader = true;
            }
        }
        return hasCfKey && !hasCustomHeader;
    }

    private static readonly string[] Awg3DirectivePrefixes =
    [
        "ContentPaddingAddition",
        "RekeyAfterTime",
        "RekeyTimeout",
        "RejectAfterTime",
        "KeepaliveTimeout",
        "MaxHandshakeAttempts",
        "DisableCookies",
        "RandomTrailers"
    ];

    public static void NormalizeAmneziaConfForWindows(string confPath, bool enableAwg3 = true)
    {
        try
        {
            if (!File.Exists(confPath)) return;
            var lines = File.ReadAllLines(confPath, Encoding.UTF8).ToList();
            bool isCfWarp = IsCloudflareWarpLines(lines);
            bool changed = false;

            for (int i = 0; i < lines.Count; i++)
            {
                string t = lines[i].Trim();
                if (t.StartsWith("Address", StringComparison.OrdinalIgnoreCase) && t.Contains(','))
                {
                    int eq = t.IndexOf('=');
                    if (eq >= 0)
                    {
                        string v4Only = t[(eq + 1)..].Split(',')[0].Trim();
                        if (!string.IsNullOrEmpty(v4Only))
                        {
                            lines[i] = $"Address = {v4Only}";
                            changed = true;
                        }
                    }
                }
                else if (t.StartsWith("AllowedIPs", StringComparison.OrdinalIgnoreCase) &&
                         t.Contains("::/0", StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = "AllowedIPs = 0.0.0.0/0";
                    changed = true;
                }
                else if (isCfWarp && t.StartsWith("RandomTrailers", StringComparison.OrdinalIgnoreCase))
                {
                    // Stock Cloudflare WARP drops packets with external AWG 3.1 trailers
                    lines[i] = string.Empty;
                    changed = true;
                }
            }

            if (isCfWarp)
            {
                if (!enableAwg3)
                {
                    for (int i = lines.Count - 1; i >= 0; i--)
                    {
                        string t = lines[i].Trim();
                        if (Awg3DirectivePrefixes.Any(p => t.StartsWith(p, StringComparison.OrdinalIgnoreCase) && t.Contains('=')))
                        {
                            lines.RemoveAt(i);
                            changed = true;
                        }
                    }
                }
                else
                {
                    int peerIdx = lines.FindIndex(l => l.Trim().Equals("[Peer]", StringComparison.OrdinalIgnoreCase));
                    if (peerIdx > 0)
                    {
                        foreach (string directive in Awg3WarpDirectiveLines)
                        {
                            string key = directive[..directive.IndexOf('=')].Trim();
                            bool exists = lines.Take(peerIdx).Any(l =>
                                l.Trim().StartsWith(key, StringComparison.OrdinalIgnoreCase) && l.Contains('='));
                            if (!exists)
                            {
                                lines.Insert(peerIdx++, directive);
                                changed = true;
                            }
                        }
                    }
                }
            }

            if (changed)
            {
                var cleaned = lines.Where((l, idx) =>
                    !(string.IsNullOrWhiteSpace(l) && idx > 0 && string.IsNullOrWhiteSpace(lines[idx - 1])));
                File.WriteAllText(confPath, string.Join("\n", cleaned) + "\n", new UTF8Encoding(false));
            }
        }
        catch
        {
        }
    }

    private static void UpdateConfEndpointAndI1(string confPath, string newEndpoint, string newI1, string newI2 = "")
    {
        try
        {
            var lines = File.ReadAllLines(confPath, Encoding.UTF8).ToList();
            bool hasI1Line = false;
            bool hasI2Line = false;
            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.StartsWith("Endpoint", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
                {
                    lines[i] = $"Endpoint = {newEndpoint}";
                }
                else if (trimmed.StartsWith("I1", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
                {
                    hasI1Line = true;
                    lines[i] = string.IsNullOrEmpty(newI1) ? string.Empty : $"I1 = {newI1}";
                }
                else if (trimmed.StartsWith("I2", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
                {
                    hasI2Line = true;
                    lines[i] = string.IsNullOrEmpty(newI2) ? string.Empty : $"I2 = {newI2}";
                }
            }

            int peerIdx = lines.FindIndex(l => l.Trim().Equals("[Peer]", StringComparison.OrdinalIgnoreCase));
            if (peerIdx > 0)
            {
                if (!hasI1Line && !string.IsNullOrEmpty(newI1))
                {
                    lines.Insert(peerIdx++, $"I1 = {newI1}");
                }
                if (!hasI2Line && !string.IsNullOrEmpty(newI2))
                {
                    lines.Insert(peerIdx, $"I2 = {newI2}");
                }
            }

            var cleaned = lines.Where((l, idx) =>
                !(string.IsNullOrWhiteSpace(l) && idx > 0 && string.IsNullOrWhiteSpace(lines[idx - 1])));
            File.WriteAllText(confPath, string.Join("\n", cleaned) + "\n", new UTF8Encoding(false));
        }
        catch
        {
        }
    }

    public Task<(bool Ok, string Message)> StopAmneziaWgAsync(Action<string, LogLevel>? log = null) =>
        StopAmneziaWgAsync(null, log);

    public async Task<(bool Ok, string Message)> StopAmneziaWgAsync(CliConfig? cfg, Action<string, LogLevel>? log = null)
    {
        if (!ProcessHelper.IsAdministrator())
        {
            return (false, "Требуются права администратора.");
        }

        await StopAmneziaWgInternalAsync().ConfigureAwait(false);
        await ProcessHelper.RunHiddenAsync("ipconfig.exe", "/flushdns", 2500).ConfigureAwait(false);
        if (cfg is { DisableQuic: true })
        {
            await ZapretEngine.SetQuicFirewallRuleAsync(true).ConfigureAwait(false);
        }
        string msg = "AmneziaWG остановлен.";
        log?.Invoke(msg, LogLevel.Info);
        return (true, msg);
    }

    private readonly record struct MirrorWarpAccount(string PrivateKey, string PeerPublicKey, string ClientIpv4, string ClientIpv6);

    private static async Task<MirrorWarpAccount?> TryFetchMirrorAccountRaceAsync(
        string[] endpoints,
        bool sendWarpClientHeader,
        CancellationToken ct)
    {
        using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        raceCts.CancelAfter(TimeSpan.FromSeconds(4));

        var tasks = endpoints.Select(async url =>
        {
            using var handler = new SocketsHttpHandler
            {
                UseProxy = true,
                AllowAutoRedirect = true,
                ConnectTimeout = TimeSpan.FromSeconds(3),
                ConnectCallback = async (ctx, token) =>
                {
                    IPAddress[] addrs = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, AddressFamily.InterNetwork, token).ConfigureAwait(false);
                    var sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await sock.ConnectAsync(addrs[0], ctx.DnsEndPoint.Port, token).ConfigureAwait(false);
                        return new TlsSplitClientHelloStream(new NetworkStream(sock, ownsSocket: true));
                    }
                    catch
                    {
                        sock.Dispose();
                        throw;
                    }
                }
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ZapretFK");
            if (sendWarpClientHeader)
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("X-Client", "WARP");
            }

            using HttpResponseMessage resp = await client.GetAsync(url, raceCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (MirrorWarpAccount?)null;

            string body = await resp.Content.ReadAsStringAsync(raceCts.Token).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;

            string? privKey = root.TryGetProperty("privKey", out var pk) ? pk.GetString() : null;
            string? peerPub = root.TryGetProperty("peer_pub", out var pp) ? pp.GetString() : null;
            string? v4 = root.TryGetProperty("client_ipv4", out var ip4) ? ip4.GetString() : null;
            string? v6 = root.TryGetProperty("client_ipv6", out var ip6) ? ip6.GetString() : null;

            if (!string.IsNullOrWhiteSpace(privKey) &&
                !string.IsNullOrWhiteSpace(peerPub) &&
                !string.IsNullOrWhiteSpace(v4))
            {
                return new MirrorWarpAccount(
                    privKey.Trim(),
                    peerPub.Trim(),
                    v4.Trim(),
                    string.IsNullOrWhiteSpace(v6) ? "2606:4700:110::2" : v6.Trim());
            }
            return null;
        }).ToList();

        while (tasks.Count > 0)
        {
            Task<MirrorWarpAccount?> finished = await Task.WhenAny(tasks).ConfigureAwait(false);
            tasks.Remove(finished);
            try
            {
                MirrorWarpAccount? result = await finished.ConfigureAwait(false);
                if (result.HasValue)
                {
                    raceCts.Cancel();
                    return result;
                }
            }
            catch
            {
            }
        }

        return null;
    }

    private static readonly string[] WarpMirrorEndpoints =
    [
        "https://warp-workers.warp-api.cfd",
        "https://warp-sub.warp-api.cfd",
        "https://warp-vercel-chi.warp-api.cfd",
        "https://warp-vercel-murex.warp-api.cfd",
        "https://warp-netlify.warp-api.cfd"
    ];

    private static readonly string[] DefaultWarpEndpointPrefixes =
    [
        "162.159.192.", "162.159.195.", "188.114.96.", "188.114.97.", "188.114.98.", "188.114.99."
    ];

    private static readonly int[] DefaultWarpPorts =
    [
        2408, 500, 854, 859, 864, 878, 880, 890, 891, 894, 903, 908, 1701, 4500
    ];

    public async Task<(bool Ok, string Message)> GenerateAmneziaWarpConfigAsync(
        Action<string, LogLevel>? log = null,
        CancellationToken ct = default)
    {
        CliPaths.EnsureWarpDirectories();
        string fallbackEndpoint = PickRandomWarpEndpoint();

        // 1. Primary: Official Cloudflare registration API (fast 1-2s, fresh legitimate key)
        (string localPrivKey, string localPubKey) = Curve25519.GenerateKeyPair();
        string installId = GenerateRandomAlphaNum(22);
        string fcmToken = $"{installId}:APA91b{GenerateRandomAlphaNum(134)}";
        var payload = new
        {
            key = localPubKey,
            install_id = installId,
            fcm_token = fcmToken,
            tos = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.000Z"),
            model = "PC",
            type = "Android",
            locale = "en_US"
        };

        string directErr = string.Empty;
        try
        {
            using HttpClient client = CreateCloudflareApiHttpClient(TimeSpan.FromSeconds(5));
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "okhttp/3.12.1");
            client.DefaultRequestHeaders.TryAddWithoutValidation("CF-Client-Version", "a-6.10-2158");

            using var reqContent = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8);
            reqContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            using HttpResponseMessage resp = await client
                .PostAsync("https://api.cloudflareclient.com/v0a2158/reg", reqContent, ct)
                .ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement cfgNode = doc.RootElement.GetProperty("config");
                JsonElement addrs = cfgNode.GetProperty("interface").GetProperty("addresses");
                string v4 = addrs.GetProperty("v4").GetString() ?? "172.16.0.2";
                string v6 = addrs.GetProperty("v6").GetString() ?? "2606:4700:110::2";

                JsonElement peer0 = cfgNode.GetProperty("peers")[0];
                string peerPubKey = peer0.GetProperty("public_key").GetString()
                                    ?? "bmXOC+F1FxEMF9dyiK2H5/1SUtzH0JuVo51h2wPfgyo=";

                string resolvedEndpoint = ExtractCleanWarpEndpoint(peer0);
                if (resolvedEndpoint.Contains("engage.cloudflareclient.com", StringComparison.OrdinalIgnoreCase))
                {
                    resolvedEndpoint = fallbackEndpoint;
                }
                string conf = BuildAmneziaWarpConfText(localPrivKey, v4, v6, peerPubKey, resolvedEndpoint);
                File.WriteAllText(CliPaths.WarpAmneziaConfigPath, conf, new UTF8Encoding(false));

                string okMsg = $"Конфиг WARP для AmneziaWG создан ({resolvedEndpoint}).";
                log?.Invoke(okMsg, LogLevel.Success);
                return (true, okMsg);
            }
            directErr = $"HTTP {(int)resp.StatusCode}";
        }
        catch (Exception ex)
        {
            directErr = ex.Message;
        }

        // 2. Fallback: fast parallel mirror race if Cloudflare registration API was unreachable
        MirrorWarpAccount? mirror = await TryFetchMirrorAccountRaceAsync(WarpMirrorEndpoints, sendWarpClientHeader: true, ct).ConfigureAwait(false);
        if (mirror.HasValue)
        {
            string conf = BuildAmneziaWarpConfText(mirror.Value.PrivateKey, mirror.Value.ClientIpv4, mirror.Value.ClientIpv6, mirror.Value.PeerPublicKey, fallbackEndpoint);
            File.WriteAllText(CliPaths.WarpAmneziaConfigPath, conf, new UTF8Encoding(false));

            string okMsg = $"Конфиг WARP для AmneziaWG создан ({fallbackEndpoint}).";
            log?.Invoke(okMsg, LogLevel.Success);
            return (true, okMsg);
        }

        return (false, string.IsNullOrEmpty(directErr)
            ? "Не удалось создать конфиг WARP."
            : $"Ошибка генерации конфига WARP: {directErr}");
    }

    private static string PickRandomWarpEndpoint()
    {
        string prefix = DefaultWarpEndpointPrefixes[RandomNumberGenerator.GetInt32(DefaultWarpEndpointPrefixes.Length)];
        int octet = RandomNumberGenerator.GetInt32(1, 11);
        int port = DefaultWarpPorts[RandomNumberGenerator.GetInt32(DefaultWarpPorts.Length)];
        return $"{prefix}{octet}:{port}";
    }

    private const string DefaultAwgI1 =
        "<b 0xc5000000010826d86f66ad7ce163000044d0281711d7710685a10bafa4d241fe2c9bf06b04d70fe08bf8179abba90d0b6a9669fe8afae5600934c2da89bcbd3c5546914323abe59e17963d18214487c24351a70f9e249d46481879825301cd0e271277d7461827f2237b6ddfda7becd1402ab7520c61bf00089f5539dea5080f287906faa23ca79ed139baa90ca7362038477e9947194c2e7285e649bd4072f5caad7a09e18ccac98a8e5d128ceb389274ec4ec83ad2df56c7bcf6f31ac46915a7d793983af1a09e7c14857efcd67f66b7c6c7caec9bfb94ce69eda984acf7d03418ffde28dfc83564b0fbd9c87da81a7c3a7d92aefb99ce6b839fb034c68f35b5c9a1c65d14e1db5d8431224f4fc46f2ff65805c69d4e6fd63b7980a938f6338ab4f5716b17730e718128fd03023cbe67e8a2333a65b9136a1a546070f62e202cd65b000fa46d8c78161fc13d231c336116bc13bcc6af8b1bce505cb47541b0b4e92ba9bc6fc1e33be808d39c97d21722cb6d13a24ab2438c6527495bded7173337a96db10e7c7cb0dff3855dba80665ff5a8f371d4d4dcb8bfbc5d51c9c882b21381c0c18b95e5372138a4c21d52255528ce197fbeb16e2d582a47cc9e19bdb50ac8df0c8984a0b302bb6e3076c26532d264a73bd3fb169d16b0ce290ed1ccb0b7b8f9030e6631ddeb5f26c69a115c89535bdacb2ce8b452d1ced9f9a89c36592bfabf4d7d037f7ed1acc846e42a7649d2abe188b10a8f3bd5b85b22b0509cb4f5ce0d43895ce52b4ca13828210ef6cf71f6cd3b6372a54ee2a49c7eee576b79f9dec4547fe91fc156d57ab0ccbfd727ebe0a825e22ce4c1a002b148481e9654db6cd53b1c24a690772e23dcf5a4c5a4fb955adfc0532d7ca36ab577929db56865b1ecb89667f5289ff0a9824d4c28045b95c06edae09429d80d2d2badc30a19acbe7e82a56ba99fb3e3238ee1e72a2445910be5d28b59337194b29256288c3ad2808f435dd46bebd9b0ccd1e7c4d0f8df811c80baa0d2f6b351e793308498bc30e5dbcab406e23776e22d97ce4ab5e963d0676e376baa13ae43d25c0d3bea1b4798afabadd78709768b9de5deba8217d744f5958d44cacf42d7ea3733375df16cded5701c6c8e8db8416c440aa1cb5db684a1a4f39e24038b90ddd35b1e5fa2c10a79180023c81b4e6bdcce0ed63357005e180b1312e5d4b33d292ca2e9bdbbae747ba15b4fc17e79d01b0c9329d201d5a64f7967832b67a8c673ca8f125c12be31d4fc22104f3e0621fa50ccc228d6bb688c3d2deb56ce547a700100b010d84d90878dc51fe67247e732ec6db944c6cec4b1608d71b0f8d471772bde6a153768fe53c9d2bf5a33630e8bdddffe8ae90ce852fb5263bd6a61df140b0fe114cca39a292e82ef0a7e4f4638b999e465e22c875bbd0310e275bb70e4f66d8da235d93011208d7dec3ead4e826d53518b53b600d30fc40ba74ebff0f6e5b99756f594827b4c18fa54d7840156b485d1c4246a78fea594fad626fb6fb7a40ecb6e3a4957a051a43bdd34ffb576dea0c55b7227df74bdd71ad9f2e28b24bee3aaafe8123f1794e7b9d67093fc1bea931f54453d9e8ceec8d568052d99a1cb2ab051ff496eaa4122156a8dd261a9da2db64c0e9555ac657794c9ff46e6c3eb7ea57dfd762033fc094e2449baf2ae5772829d0cadd95565c74015ced5bc1d559c99ec28e2799e47f0a53589cc936ce094f5e18fccd7c97ad8cff05346cf5588cbb7afa1e3>";

    public static string BuildAmneziaWarpConfText(
        string privateKey,
        string v4Address,
        string v6Address,
        string peerPublicKey,
        string endpoint,
        bool enableAwg3 = true)
    {
        _ = v6Address;
        string i1Tag = QuicMaskGenerator.BuildInitialTagOrFallback(DefaultAwgI1);
        var lines = new List<string>
        {
            "[Interface]",
            $"PrivateKey = {privateKey}",
            $"Address = {v4Address}/32",
            "DNS = 1.1.1.1, 1.0.0.1",
            "MTU = 1280",
            "S1 = 0",
            "S2 = 0",
            "S3 = 0",
            "S4 = 0",
            "Jc = 6",
            "Jmin = 10",
            "Jmax = 50",
            "H1 = 1",
            "H2 = 2",
            "H3 = 3",
            "H4 = 4",
            $"I1 = {i1Tag}"
        };

        if (enableAwg3)
        {
            lines.AddRange(Awg3WarpDirectiveLines);
        }

        lines.Add(string.Empty);
        lines.Add("[Peer]");
        lines.Add($"PublicKey = {peerPublicKey}");
        lines.Add("AllowedIPs = 0.0.0.0/0");
        lines.Add($"Endpoint = {endpoint}");
        lines.Add("PersistentKeepalive = 25");
        lines.Add(string.Empty);

        return string.Join("\n", lines);
    }

    internal static async Task StopCloudflareWarpInternalAsync()
    {
        SetForceHttp2Flag(false);
        await StopAndDeleteServiceAsync(UsqueServiceName).ConfigureAwait(false);
        KillProcessesUnderDir(CliPaths.UsqueDir, "usque");
        await CleanupUsqueRoutesAsync(null, null).ConfigureAwait(false);
        await Task.Delay(120).ConfigureAwait(false);
    }

    internal static async Task StopAmneziaWgInternalAsync()
    {
        if (File.Exists(CliPaths.AmneziaWgExePath) && WindowsServiceHelper.QueryService(AmneziaServiceName).Installed)
        {
            await ProcessHelper.RunHiddenAsync(
                CliPaths.AmneziaWgExePath,
                $"/uninstalltunnelservice \"{AmneziaTunnelName}\"",
                8000).ConfigureAwait(false);
        }

        await StopAndDeleteServiceAsync(AmneziaServiceName).ConfigureAwait(false);
        for (int i = 0; i < 20; i++)
        {
            if (!WindowsServiceHelper.QueryService(AmneziaServiceName).Installed) break;
            await Task.Delay(200).ConfigureAwait(false);
        }
    }

    private static async Task StopAndDeleteServiceAsync(string serviceName)
    {
        WinServiceState st = WindowsServiceHelper.QueryService(serviceName);
        if (!st.Installed) return;

        if (st.IsActive)
        {
            await ProcessHelper.RunHiddenAsync("sc.exe", $"stop \"{serviceName}\"", 8000).ConfigureAwait(false);
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(150).ConfigureAwait(false);
                if (!WindowsServiceHelper.QueryService(serviceName).IsActive) break;
            }
        }

        await ProcessHelper.RunHiddenAsync("sc.exe", $"delete \"{serviceName}\"", 5000).ConfigureAwait(false);
    }

    internal static async Task StopAllBuiltInWarpAsync()
    {
        await StopCloudflareWarpInternalAsync().ConfigureAwait(false);
        await StopAmneziaWgInternalAsync().ConfigureAwait(false);
    }

    internal static async Task RunUsqueServiceLoopAsync(CancellationToken ct)
    {
        CliPaths.EnsureWarpDirectories();
        if (!File.Exists(CliPaths.UsqueExePath))
        {
            throw new FileNotFoundException("usque.exe not found", CliPaths.UsqueExePath);
        }

        if (!File.Exists(CliPaths.WarpUsqueConfigPath))
        {
            throw new FileNotFoundException("usque-config.json not found", CliPaths.WarpUsqueConfigPath);
        }

        string logPath = Path.Combine(CliPaths.WarpDataDir, "usque-service.log");
        (int physIfIndex, string physGw) = GetPrimaryPhysicalGateway();
        (string epV4, string epH2V4) = ReadUsqueEndpoints(CliPaths.WarpUsqueConfigPath);

        bool forceHttp2 = File.Exists(UsqueForceHttp2FlagPath);
        (bool UseHttp2, string? Sni, int TimeoutSec)[] attempts = forceHttp2
            ? [
                (true, "www.cloudflare.com", 6),
                (true, "4pda.to", 6),
                (true, null, 6)
              ]
            : [
                (false, "www.cloudflare.com", 4),
                (false, "4pda.to", 4),
                (false, null, 4),
                (true, "www.cloudflare.com", 6),
                (true, "4pda.to", 6)
              ];

        string? lastError = null;
        try
        {
            foreach (var (useHttp2, sni, timeoutSec) in attempts)
            {
                if (ct.IsCancellationRequested) break;
                (bool handledCleanly, string? err) = await RunUsqueProcessModeAsync(
                    useHttp2, sni, timeoutSec, physIfIndex, physGw, epV4, epH2V4, logPath, ct).ConfigureAwait(false);
                if (handledCleanly || ct.IsCancellationRequested)
                {
                    return;
                }
                lastError = err;
                await CleanupUsqueRoutesAsync(epV4, epH2V4).ConfigureAwait(false);
            }

            throw new InvalidOperationException(lastError ?? "usque failed to connect");
        }
        finally
        {
            await CleanupUsqueRoutesAsync(epV4, epH2V4).ConfigureAwait(false);
        }
    }

    private static async Task<(bool Handled, string? Error)> RunUsqueProcessModeAsync(
        bool useHttp2,
        string? sniHost,
        int connectTimeoutSec,
        int physIfIndex,
        string physGw,
        string epV4,
        string epH2V4,
        string logPath,
        CancellationToken ct)
    {
        string modeFlag = useHttp2 ? " --http2" : string.Empty;
        string sniFlag = string.IsNullOrWhiteSpace(sniHost) ? string.Empty : $" -s {sniHost}";
        string args = $"-c \"{CliPaths.WarpUsqueConfigPath}\" nativetun --always-reconnect -S -n \"{UsqueAdapterName}\"{sniFlag}{modeFlag}";

        var connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var logLock = new object();
        var logTail = new List<string>();

        void WriteSvcLog(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            lock (logLock)
            {
                logTail.Add(line.Trim());
                if (logTail.Count > 40) logTail.RemoveAt(0);
                try
                {
                    File.AppendAllText(logPath, $"{DateTime.Now:HH:mm:ss} {line.Trim()}{Environment.NewLine}", Encoding.UTF8);
                }
                catch { }
            }
            if (line.Contains("Connected to MASQUE server", StringComparison.OrdinalIgnoreCase))
            {
                connectedTcs.TrySetResult(true);
            }
        }

        WriteSvcLog($"Starting usque nativetun (http2={useHttp2}, sni={sniHost ?? "default"})...");
        using var child = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = CliPaths.UsqueExePath,
                Arguments = args,
                WorkingDirectory = CliPaths.UsqueDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };

        child.OutputDataReceived += (_, e) => { if (e.Data != null) WriteSvcLog(e.Data); };
        child.ErrorDataReceived += (_, e) => { if (e.Data != null) WriteSvcLog(e.Data); };

        if (!child.Start())
        {
            return (false, "Failed to start usque.exe nativetun");
        }
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();

        try
        {
            Task waitConnected = connectedTcs.Task;
            Task timeoutTask = Task.Delay(TimeSpan.FromSeconds(connectTimeoutSec), ct);
            Task exitTask = child.WaitForExitAsync(ct);

            Task first = await Task.WhenAny(waitConnected, timeoutTask, exitTask).ConfigureAwait(false);
            if (first != waitConnected)
            {
                string errLine;
                lock (logLock) { errLine = logTail.LastOrDefault() ?? "handshake timed out"; }
                WriteSvcLog($"MASQUE attempt skipped (http2={useHttp2}, sni={sniHost ?? "default"}): {errLine}");
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
                return (false, errLine);
            }

            await ConfigureUsqueWindowsRoutingAsync(physIfIndex, physGw, epV4, epH2V4, WriteSvcLog, ct).ConfigureAwait(false);
            WriteSvcLog(RoutingActiveMarker);

            await exitTask.ConfigureAwait(false);
            string exitReason;
            lock (logLock) { exitReason = logTail.LastOrDefault() ?? $"usque exited ({child.ExitCode})"; }
            throw new InvalidOperationException(exitReason);
        }
        catch (OperationCanceledException)
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
            return (true, null);
        }
        finally
        {
            try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
        }
    }

    private static async Task ConfigureUsqueWindowsRoutingAsync(
        int physIfIndex,
        string physGw,
        string epV4,
        string epH2V4,
        Action<string> writeLog,
        CancellationToken ct)
    {
        // Wait up to 4s for Wintun adapter "ZapretFK_WARP" to acquire its 172.16.x.x IP
        int tunIdx = -1;
        for (int i = 0; i < 20; i++)
        {
            tunIdx = FindInterfaceIndexByName(UsqueAdapterName);
            if (tunIdx > 0) break;
            await Task.Delay(200, ct).ConfigureAwait(false);
        }

        if (physIfIndex > 0 && !string.IsNullOrEmpty(physGw))
        {
            if (IPAddress.TryParse(epV4, out _))
            {
                await ProcessHelper.RunHiddenAsync("netsh.exe",
                    $"interface ipv4 add route prefix={epV4}/32 interface={physIfIndex} nexthop={physGw} metric=1 store=active",
                    3000, ct: ct).ConfigureAwait(false);
            }
            if (IPAddress.TryParse(epH2V4, out _))
            {
                await ProcessHelper.RunHiddenAsync("netsh.exe",
                    $"interface ipv4 add route prefix={epH2V4}/32 interface={physIfIndex} nexthop={physGw} metric=1 store=active",
                    3000, ct: ct).ConfigureAwait(false);
            }
        }

        string ifaceRef = tunIdx > 0 ? tunIdx.ToString() : $"\"{UsqueAdapterName}\"";
        await ProcessHelper.RunHiddenAsync("netsh.exe",
            $"interface ipv4 set interface \"{UsqueAdapterName}\" metric=2", 3000, ct: ct).ConfigureAwait(false);
        await ProcessHelper.RunHiddenAsync("netsh.exe",
            $"interface ipv4 set subinterface \"{UsqueAdapterName}\" mtu=1280 store=active", 3000, ct: ct).ConfigureAwait(false);
        await ProcessHelper.RunHiddenAsync("netsh.exe",
            $"interface ipv4 set dnsservers name=\"{UsqueAdapterName}\" static 1.1.1.1 validate=no", 3000, ct: ct).ConfigureAwait(false);
        await ProcessHelper.RunHiddenAsync("netsh.exe",
            $"interface ipv4 add dnsservers name=\"{UsqueAdapterName}\" 1.0.0.1 index=2 validate=no", 3000, ct: ct).ConfigureAwait(false);

        CmdResult r1 = await ProcessHelper.RunHiddenAsync("netsh.exe",
            $"interface ipv4 add route prefix=0.0.0.0/1 interface={ifaceRef} metric=2 store=active",
            3000, ct: ct).ConfigureAwait(false);
        CmdResult r2 = await ProcessHelper.RunHiddenAsync("netsh.exe",
            $"interface ipv4 add route prefix=128.0.0.0/1 interface={ifaceRef} metric=2 store=active",
            3000, ct: ct).ConfigureAwait(false);

        if (!r1.Ok || !r2.Ok)
        {
            writeLog($"route setup status r1={r1.ExitCode} r2={r2.ExitCode}");
        }

        await ProcessHelper.RunHiddenAsync("ipconfig.exe", "/flushdns", 2500, ct: ct).ConfigureAwait(false);
    }

    private static async Task CleanupUsqueRoutesAsync(string? epV4, string? epH2V4)
    {
        try
        {
            (string cfgEp4, string cfgEpH2) = string.IsNullOrEmpty(epV4)
                ? ReadUsqueEndpoints(CliPaths.WarpUsqueConfigPath)
                : (epV4, epH2V4 ?? string.Empty);

            var tasks = new List<Task>
            {
                ProcessHelper.RunHiddenAsync("route.exe", "delete 0.0.0.0 mask 128.0.0.0", 2500),
                ProcessHelper.RunHiddenAsync("route.exe", "delete 128.0.0.0 mask 128.0.0.0", 2500),
                ProcessHelper.RunHiddenAsync("netsh.exe", $"interface ipv4 delete route prefix=0.0.0.0/1 interface=\"{UsqueAdapterName}\" store=active", 2500),
                ProcessHelper.RunHiddenAsync("netsh.exe", $"interface ipv4 delete route prefix=128.0.0.0/1 interface=\"{UsqueAdapterName}\" store=active", 2500)
            };

            if (IPAddress.TryParse(cfgEp4, out _))
            {
                tasks.Add(ProcessHelper.RunHiddenAsync("route.exe", $"delete {cfgEp4}", 2500));
            }
            if (IPAddress.TryParse(cfgEpH2, out _))
            {
                tasks.Add(ProcessHelper.RunHiddenAsync("route.exe", $"delete {cfgEpH2}", 2500));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
            await ProcessHelper.RunHiddenAsync("ipconfig.exe", "/flushdns", 2500).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static (int IfIndex, string Gateway) GetPrimaryPhysicalGateway()
    {
        try
        {
            int bestMetric = int.MaxValue;
            int bestIf = -1;
            string bestGw = string.Empty;

            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                string combined = $"{nic.Name} {nic.Description}";
                if (combined.Contains("ZapretFK", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("Amnezia", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("Wintun", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("usque", StringComparison.OrdinalIgnoreCase) ||
                    combined.Contains("Loopback", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                IPInterfaceProperties ipProps = nic.GetIPProperties();
                GatewayIPAddressInformation? gw = ipProps.GatewayAddresses
                    .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                         !IPAddress.IsLoopback(g.Address) &&
                                         !g.Address.Equals(IPAddress.Any));
                if (gw == null) continue;

                IPv4InterfaceProperties v4Props = ipProps.GetIPv4Properties();
                int idx = v4Props.Index;
                // Prefer Ethernet / Wi-Fi real NICs
                int rank = nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? 0 : 10;
                if (rank < bestMetric)
                {
                    bestMetric = rank;
                    bestIf = idx;
                    bestGw = gw.Address.ToString();
                }
            }

            return (bestIf, bestGw);
        }
        catch
        {
            return (-1, string.Empty);
        }
    }

    private static int FindInterfaceIndexByName(string adapterName)
    {
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!string.Equals(nic.Name, adapterName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                IPv4InterfaceProperties v4 = nic.GetIPProperties().GetIPv4Properties();
                bool hasV4 = nic.GetIPProperties().UnicastAddresses
                    .Any(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                if (hasV4 && v4.Index > 0)
                {
                    return v4.Index;
                }
            }
        }
        catch
        {
        }
        return -1;
    }

    private static (string EpV4, string EpH2V4) ReadUsqueEndpoints(string configPath)
    {
        try
        {
            if (!File.Exists(configPath)) return ("162.159.198.1", "162.159.198.2");
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(configPath, Encoding.UTF8));
            string ep4 = doc.RootElement.TryGetProperty("endpoint_v4", out var e4) ? (e4.GetString() ?? "162.159.198.1") : "162.159.198.1";
            string eph2 = doc.RootElement.TryGetProperty("endpoint_h2_v4", out var eh) ? (eh.GetString() ?? "162.159.198.2") : "162.159.198.2";
            return (ep4.Trim(), eph2.Trim());
        }
        catch
        {
            return ("162.159.198.1", "162.159.198.2");
        }
    }

    private static void DeleteUsqueServiceLog()
    {
        try
        {
            string logPath = Path.Combine(CliPaths.WarpDataDir, "usque-service.log");
            if (File.Exists(logPath)) File.Delete(logPath);
        }
        catch { }
    }

    private static bool ServiceLogContains(string marker)
    {
        try
        {
            string logPath = Path.Combine(CliPaths.WarpDataDir, "usque-service.log");
            if (!File.Exists(logPath)) return false;
            return File.ReadAllText(logPath, Encoding.UTF8).Contains(marker, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string ExtractCleanWarpEndpoint(JsonElement peer0)
    {
        if (peer0.TryGetProperty("endpoint", out JsonElement epNode))
        {
            string? v4 = epNode.TryGetProperty("v4", out JsonElement v4El) ? v4El.GetString() : null;
            if (!string.IsNullOrWhiteSpace(v4))
            {
                string trimmed = v4.Trim();
                if (trimmed.EndsWith(":0", StringComparison.Ordinal))
                {
                    trimmed = trimmed[..^2] + ":2408";
                }
                else if (!trimmed.Contains(':', StringComparison.Ordinal))
                {
                    trimmed += ":2408";
                }
                return trimmed;
            }

            string? host = epNode.TryGetProperty("host", out JsonElement hostEl) ? hostEl.GetString() : null;
            if (!string.IsNullOrWhiteSpace(host))
            {
                return host.Trim();
            }
        }

        return "162.159.193.5:2408";
    }

    private static string ReadEndpointFromConf(string confPath)
    {
        try
        {
            foreach (string line in File.ReadLines(confPath, Encoding.UTF8))
            {
                Match m = Regex.Match(line.Trim(), @"^Endpoint\s*=\s*(.+)$", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    return m.Groups[1].Value.Trim();
                }
            }
        }
        catch
        {
        }
        return string.Empty;
    }

    private static bool IsUsqueProcessRunning()
    {
        try
        {
            foreach (Process p in Process.GetProcessesByName("usque"))
            {
                p.Dispose();
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    private static void KillProcessesUnderDir(string dirPath, string procName)
    {
        try
        {
            string normalizedDir = Path.GetFullPath(dirPath).TrimEnd('\\') + "\\";
            foreach (Process p in Process.GetProcessesByName(procName))
            {
                try
                {
                    string? path = p.MainModule?.FileName;
                    if (string.IsNullOrEmpty(path) ||
                        path.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
        }
    }

    private static string ReadLastServiceLogLine(string path)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            return File.ReadLines(path, Encoding.UTF8).LastOrDefault()?.Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string GenerateRandomAlphaNum(int length)
    {
        const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        var sb = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            sb.Append(chars[RandomNumberGenerator.GetInt32(chars.Length)]);
        }
        return sb.ToString();
    }

    private static string ResolveHostExePath()
    {
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
        {
            return exePath;
        }
        return Path.Combine(AppContext.BaseDirectory, "ZapretFK.exe");
    }
}

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;

namespace TrafficMonitor.Services.Net;

public sealed record LanDnsClientStat(string ClientIp, long Queries, long Blocked, DateTime LastSeenUtc);

public sealed record LanDnsServerStatus(
    bool Running,
    string BindIp,
    int Port,
    string UpstreamDns,
    long TotalQueries,
    long BlockedQueries,
    long CachedHits,
    List<LanDnsClientStat> Clients,
    string LastError,
    string UpstreamMode = "UDP",
    long EncryptedQueries = 0);

/// <summary>
/// Butun uy tarmog'i uchun LAN DNS Ad-Shield Server (Telefon, Planshet, Smart TV — UDP:53):
/// - Router DNS sifatida ushbu kompyuter LAN IP sini ko'rsatganda, uydagi barcha telefon va televizorlar
///   reklama, banner, Smart TV reklama va qimor domenlaridan 0ms da himoyalanadi.
/// - NetMeter 7.1: Shifrlangan Upstream DNS qo'llovi — DoH (RFC 8484 HTTPS), DoT (RFC 7858 TLS:853)
///   va avtomatik UDP:53 zaxira fallback bilan ISP DNS hijacking/DPI dan himoya qiladi.
/// </summary>
public sealed class LanDnsServerService : IDisposable
{
    public const int DefaultPort = 53;
    public const string DefaultDohUrl = "https://cloudflare-dns.com/dns-query";
    public const string AdGuardDohUrl = "https://dns.adguard-dns.com/dns-query";
    public const string Quad9DohUrl = "https://dns.quad9.net/dns-query";

    private const int MaxCacheEntries = 2048;
    private const int MaxClients = 256;

    private static readonly HttpClient DohHttp = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(2)
    })
    {
        Timeout = TimeSpan.FromMilliseconds(2600)
    };

    private sealed class ClientCounter
    {
        public long Queries;
        public long Blocked;
        public long LastSeenTicks;
    }

    private sealed record CacheEntry(byte[] Payload, DateTime ExpiresUtc);

    private readonly DnsShieldEngine _shield;
    private readonly int _requestedPort;
    private readonly SemaphoreSlim _gate = new(128, 128);
    private readonly ConcurrentDictionary<string, ClientCounter> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lifecycleLock = new();

    private UdpClient? _server;
    private CancellationTokenSource? _cts;
    private int _boundPort;
    private string _bindIp = "127.0.0.1";
    private string _lastError = "";

    private long _totalQueries;
    private long _blockedQueries;
    private long _cachedHits;
    private long _encryptedQueries;

    public IPEndPoint UpstreamPrimary { get; set; } = new(IPAddress.Parse("1.1.1.1"), 53);
    public IPEndPoint UpstreamFallback { get; set; } = new(IPAddress.Parse("8.8.8.8"), 53);
    /// <summary>Upstream protokoli: "UDP" | "DoH" (HTTPS RFC 8484) | "DoT" (TLS:853 RFC 7858).</summary>
    public string UpstreamMode { get; set; } = "UDP";
    public string DohEndpointUrl { get; set; } = DefaultDohUrl;
    public string DotHost { get; set; } = "1.1.1.1";
    public string DotServerName { get; set; } = "cloudflare-dns.com";
    public int DotPort { get; set; } = 853;

    public bool SkipFirewallRule { get; set; }
    public bool IsRunning => _server != null && _cts != null && !_cts.IsCancellationRequested;
    public int BoundPort => _boundPort;

    public LanDnsServerService(DnsShieldEngine shield, int port = DefaultPort)
    {
        _shield = shield;
        _requestedPort = port;
    }

    public void ConfigureUpstream(string mode, string? dohUrl = null, string? dotHost = null, string? dotSni = null)
    {
        string m = (mode ?? "UDP").Trim();
        UpstreamMode = m.Equals("DoH", StringComparison.OrdinalIgnoreCase) ? "DoH"
            : m.Equals("DoT", StringComparison.OrdinalIgnoreCase) ? "DoT"
            : "UDP";
        if (!string.IsNullOrWhiteSpace(dohUrl)) DohEndpointUrl = dohUrl.Trim();
        if (!string.IsNullOrWhiteSpace(dotHost)) DotHost = dotHost.Trim();
        if (!string.IsNullOrWhiteSpace(dotSni)) DotServerName = dotSni.Trim();
    }

    public LanDnsServerStatus GetStatus()
    {
        string lanIp = IsRunning ? _bindIp : (GetPrimaryLanIpv4() ?? "127.0.0.1");
        var clients = _clients
            .Select(kv => new LanDnsClientStat(
                kv.Key,
                Interlocked.Read(ref kv.Value.Queries),
                Interlocked.Read(ref kv.Value.Blocked),
                new DateTime(Interlocked.Read(ref kv.Value.LastSeenTicks), DateTimeKind.Utc)))
            .OrderByDescending(c => c.Queries)
            .Take(20)
            .ToList();

        string upstreamLabel = UpstreamMode switch
        {
            "DoH" => $"DoH ({DohEndpointUrl})",
            "DoT" => $"DoT ({DotServerName}:{DotPort})",
            _ => UpstreamPrimary.Address.ToString()
        };

        return new LanDnsServerStatus(
            IsRunning,
            lanIp,
            IsRunning ? _boundPort : _requestedPort,
            upstreamLabel,
            Interlocked.Read(ref _totalQueries),
            Interlocked.Read(ref _blockedQueries),
            Interlocked.Read(ref _cachedHits),
            clients,
            _lastError,
            UpstreamMode,
            Interlocked.Read(ref _encryptedQueries));
    }

    public (bool Ok, string Message) Start()
    {
        lock (_lifecycleLock)
        {
            if (IsRunning) return (true, $"LAN DNS ishlamoqda ({_bindIp}:{_boundPort})");
            _lastError = "";

            try
            {
                var udp = new UdpClient(new IPEndPoint(IPAddress.Any, _requestedPort));
                // Windows ICMP Port Unreachable (SIO_UDP_CONNRESET) xatosi receive loopni to'xtatmasligi uchun
                try { udp.Client.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }

                _server = udp;
                _boundPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
                _bindIp = GetPrimaryLanIpv4() ?? "127.0.0.1";
                _cts = new CancellationTokenSource();

                if (!SkipFirewallRule && _boundPort == DefaultPort)
                    EnsureFirewallRuleSafe();

                _ = Task.Run(() => ReceiveLoopAsync(udp, _cts.Token));
                return (true, $"LAN DNS Ad-Shield yoqildi ({UpstreamMode}) — Router DNS: {_bindIp}");
            }
            catch (SocketException sex)
            {
                _lastError = sex.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? "53-port band (boshqa DNS xizmati yoki ICS ishlamoqda)."
                    : (sex.SocketErrorCode == SocketError.AccessDenied
                        ? "53-port uchun Administrator huquqi kerak."
                        : sex.Message);
                StopInternal();
                return (false, _lastError);
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                StopInternal();
                return (false, ex.Message);
            }
        }
    }

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            StopInternal();
        }
    }

    private void StopInternal()
    {
        try { _cts?.Cancel(); } catch { }
        try { _server?.Close(); _server?.Dispose(); } catch { }
        _server = null;
    }

    private async Task ReceiveLoopAsync(UdpClient server, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var res = await server.ReceiveAsync(ct).ConfigureAwait(false);
                _ = HandleQueryAsync(server, res.Buffer, res.RemoteEndPoint, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch
            {
                try { await Task.Delay(25, ct).ConfigureAwait(false); }
                catch { break; }
            }
        }
    }

    private async Task HandleQueryAsync(UdpClient server, byte[] queryBytes, IPEndPoint remote, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false))
            return;

        try
        {
            if (!DnsPacketCodec.TryExtractQuery(queryBytes, out var q)) return;

            string clientIp = remote.Address.IsIPv4MappedToIPv6
                ? remote.Address.MapToIPv4().ToString()
                : remote.Address.ToString();

            Interlocked.Increment(ref _totalQueries);
            var cc = GetOrAddClient(clientIp);
            Interlocked.Increment(ref cc.Queries);
            Interlocked.Exchange(ref cc.LastSeenTicks, DateTime.UtcNow.Ticks);

            // 1) DnsShieldEngine orqali tekshirish va bloklash (Ads, AppAds/SmartTV, Gambling, Malware, Adult, Hunter)
            var dec = _shield.Evaluate(q.Domain, $"LAN:{clientIp}", DnsPacketCodec.QueryTypeName(q.QueryType), "LAN-DNS");
            if (dec.Blocked)
            {
                Interlocked.Increment(ref _blockedQueries);
                Interlocked.Increment(ref cc.Blocked);
                if (DnsPacketCodec.TryBuildBlockedDnsPayload(queryBytes, out byte[] blockedResp))
                    await server.SendAsync(blockedResp, remote, ct).ConfigureAwait(false);
                return;
            }

            // 2) SafeSearch majburiy IPv4 VIP
            if (_shield.TryGetSafeSearchIp(q.Domain, out var vip) &&
                DnsPacketCodec.TryBuildFixedIpv4DnsPayload(queryBytes, vip.A, vip.B, vip.C, vip.D, isBlockMode: false, out byte[] safeResp))
            {
                await server.SendAsync(safeResp, remote, ct).ConfigureAwait(false);
                return;
            }

            // 3) 60 soniyalik lokal DNS kesh
            string cacheKey = $"{q.Domain}|{q.QueryType}|{q.QueryClass}";
            if (_cache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTime.UtcNow && cached.Payload.Length >= 12)
            {
                Interlocked.Increment(ref _cachedHits);
                byte[] reply = (byte[])cached.Payload.Clone();
                BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(0, 2), q.TransactionId);
                await server.SendAsync(reply, remote, ct).ConfigureAwait(false);
                return;
            }

            // 4) Upstream DNS (DoH / DoT shifrlangan kanal -> avtomatik UDP fallback)
            byte[]? upstreamResp = null;
            if (string.Equals(UpstreamMode, "DoH", StringComparison.OrdinalIgnoreCase))
            {
                upstreamResp = await ForwardToDohAsync(queryBytes, DohEndpointUrl, ct).ConfigureAwait(false);
                if (upstreamResp != null) Interlocked.Increment(ref _encryptedQueries);
            }
            else if (string.Equals(UpstreamMode, "DoT", StringComparison.OrdinalIgnoreCase))
            {
                upstreamResp = await ForwardToDotAsync(queryBytes, DotHost, DotPort, DotServerName, ct).ConfigureAwait(false);
                if (upstreamResp != null) Interlocked.Increment(ref _encryptedQueries);
            }

            upstreamResp ??= await ForwardToUpstreamAsync(queryBytes, UpstreamPrimary, ct).ConfigureAwait(false)
                          ?? await ForwardToUpstreamAsync(queryBytes, UpstreamFallback, ct).ConfigureAwait(false);

            if (upstreamResp != null && upstreamResp.Length >= 12)
            {
                // Transaction ID ni mijoz so'rovinikiga moslashtiramiz (DoH/DoT serveri 0 qaytarishi mumkin)
                BinaryPrimitives.WriteUInt16BigEndian(upstreamResp.AsSpan(0, 2), q.TransactionId);
                if (_cache.Count >= MaxCacheEntries) _cache.Clear();
                _cache[cacheKey] = new CacheEntry(upstreamResp, DateTime.UtcNow.AddSeconds(60));
                await server.SendAsync(upstreamResp, remote, ct).ConfigureAwait(false);
            }
        }
        catch { }
        finally
        {
            _gate.Release();
        }
    }

    private ClientCounter GetOrAddClient(string clientIp)
    {
        if (_clients.TryGetValue(clientIp, out var existing)) return existing;
        if (_clients.Count >= MaxClients) _clients.Clear();
        return _clients.GetOrAdd(clientIp, _ => new ClientCounter());
    }

    /// <summary>RFC 8484 DNS-over-HTTPS (binary application/dns-message POST).</summary>
    public static async Task<byte[]?> ForwardToDohAsync(byte[] query, string endpointUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(endpointUrl) || query.Length < 12) return null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
            var content = new ByteArrayContent(query);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
            req.Content = content;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(2400));
            using var resp = await DohHttp.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            byte[] body = await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            return body.Length >= 12 ? body : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>RFC 7858 DNS-over-TLS (TLS:853, 2-bayt uzunlik prefiksli DNS xabari).</summary>
    public static async Task<byte[]?> ForwardToDotAsync(byte[] query, string host, int port, string serverName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host) || query.Length < 12 || query.Length > 4096) return null;
        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(2400));
            await tcp.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);

            await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = string.IsNullOrWhiteSpace(serverName) ? host : serverName
            }, timeoutCts.Token).ConfigureAwait(false);

            byte[] framed = new byte[2 + query.Length];
            BinaryPrimitives.WriteUInt16BigEndian(framed.AsSpan(0, 2), (ushort)query.Length);
            query.CopyTo(framed, 2);
            await ssl.WriteAsync(framed, timeoutCts.Token).ConfigureAwait(false);
            await ssl.FlushAsync(timeoutCts.Token).ConfigureAwait(false);

            byte[] lenBuf = new byte[2];
            if (!await ReadExactAsync(ssl, lenBuf, timeoutCts.Token).ConfigureAwait(false)) return null;
            int respLen = BinaryPrimitives.ReadUInt16BigEndian(lenBuf);
            if (respLen is < 12 or > 8192) return null;

            byte[] resp = new byte[respLen];
            if (!await ReadExactAsync(ssl, resp, timeoutCts.Token).ConfigureAwait(false)) return null;
            return resp;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool> ReadExactAsync(System.IO.Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (n <= 0) return false;
            offset += n;
        }
        return true;
    }

    private static async Task<byte[]?> ForwardToUpstreamAsync(byte[] query, IPEndPoint upstream, CancellationToken ct)
    {
        try
        {
            using var cli = new UdpClient(upstream.AddressFamily);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(2200));
            await cli.SendAsync(query, upstream, timeoutCts.Token).ConfigureAwait(false);
            var resp = await cli.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            return resp.Buffer;
        }
        catch
        {
            return null;
        }
    }

    private static void EnsureFirewallRuleSafe()
    {
        try
        {
            var psi = new ProcessStartInfo("netsh", "advfirewall firewall add rule name=\"NetMeter LAN DNS Server\" dir=in action=allow protocol=UDP localport=53")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(2500);
        }
        catch { }
    }

    public static string? GetPrimaryLanIpv4()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = ni.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue;
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch { }
        return null;
    }

    public void Dispose()
    {
        Stop();
        try { _cts?.Dispose(); } catch { }
        _gate.Dispose();
    }
}

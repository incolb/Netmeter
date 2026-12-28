using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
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
    string LastError);

/// <summary>
/// Butun uy tarmog'i uchun LAN DNS Ad-Shield Server (Telefon, Planshet, Smart TV — UDP:53):
/// - Router DNS sifatida ushbu kompyuter LAN IP sini ko'rsatganda, uydagi barcha telefon va televizorlar
///   reklama, banner, Smart TV reklama va qimor domenlaridan 0ms da himoyalanadi.
/// - Bloklanmagan so'rovlarni 60s tezkor kesh va Upstream DNS (1.1.1.1 / 8.8.8.8) orqali uzatadi.
/// </summary>
public sealed class LanDnsServerService : IDisposable
{
    public const int DefaultPort = 53;
    private const int MaxCacheEntries = 2048;
    private const int MaxClients = 256;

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

    public IPEndPoint UpstreamPrimary { get; set; } = new(IPAddress.Parse("1.1.1.1"), 53);
    public IPEndPoint UpstreamFallback { get; set; } = new(IPAddress.Parse("8.8.8.8"), 53);
    public bool SkipFirewallRule { get; set; }
    public bool IsRunning => _server != null && _cts != null && !_cts.IsCancellationRequested;
    public int BoundPort => _boundPort;

    public LanDnsServerService(DnsShieldEngine shield, int port = DefaultPort)
    {
        _shield = shield;
        _requestedPort = port;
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

        return new LanDnsServerStatus(
            IsRunning,
            lanIp,
            IsRunning ? _boundPort : _requestedPort,
            UpstreamPrimary.Address.ToString(),
            Interlocked.Read(ref _totalQueries),
            Interlocked.Read(ref _blockedQueries),
            Interlocked.Read(ref _cachedHits),
            clients,
            _lastError);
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
                return (true, $"LAN DNS Ad-Shield yoqildi — Router DNS: {_bindIp}");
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

            // 4) Upstream DNS (1.1.1.1 -> fallback 8.8.8.8) ga so'rov yuborish
            byte[]? upstreamResp = await ForwardToUpstreamAsync(queryBytes, UpstreamPrimary, ct).ConfigureAwait(false)
                                ?? await ForwardToUpstreamAsync(queryBytes, UpstreamFallback, ct).ConfigureAwait(false);

            if (upstreamResp != null && upstreamResp.Length >= 12)
            {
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

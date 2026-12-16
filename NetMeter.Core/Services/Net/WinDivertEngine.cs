using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace TrafficMonitor.Services.Net;

/// <summary>
/// WinDivert 2.2 dvigateli:
/// 1) FLOW qatlamidan 5-tuple (proto, localPort, remoteIp, remotePort) -> PID/App xaritasini yig'adi (big-endian portlar to'g'ri ochiladi).
/// 2) Oldindan ochiq ulanishlarni ham ActiveConnectionsService orqali darhol bog'laydi (ketayotgan yuklab olishni ham cheklaydi).
/// 3) 443-port TCP TLS ClientHello SNI ni sniff qilib DnsMap ga yozadi.
/// 4) Faol NetLimiter/KillSwitch/Blocklist/Ask qoidalari bo'lganda dinamik NETWORK qatlamida silliq pacing + drop bilan cheklaydi.
/// </summary>
public sealed class WinDivertEngine : IDisposable
{
    private readonly PacketShaper _shaper;
    private readonly DnsMap _dns;
    private readonly DnsShieldEngine? _shield;
    private readonly ConcurrentDictionary<string, string> _flowApp = new();
    private readonly ConcurrentDictionary<string, string> _localPortApp = new();
    private readonly ConcurrentDictionary<int, (string Name, long SeenTick)> _pidName = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private const int MaxFlowEntries = 20_000;
    private const int MaxPortEntries = 10_000;
    private const long PidCacheTtlMs = 60_000;

    private CancellationTokenSource? _cts;
    private IntPtr _flowHandle = IntPtr.Zero;
    private IntPtr _sniHandle = IntPtr.Zero;
    private IntPtr _netHandle = IntPtr.Zero;
    private IntPtr _dnsHandle = IntPtr.Zero;
    private bool _dnsHandleQuic;

    public bool IsRunning { get; private set; }
    public string? Error { get; private set; }

    public WinDivertEngine(PacketShaper shaper, DnsMap dns, DnsShieldEngine? shield = null)
    {
        _shaper = shaper;
        _dns = dns;
        _shield = shield;
    }

    public bool Start()
    {
        if (IsRunning) return true;
        if (!EtwNetworkMonitor.IsElevated) { Error = "admin"; return false; }
        if (!WinDivertNative.EnsureLoaded()) { Error = "WinDivert.dll topilmadi"; return false; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _flowHandle = WinDivertNative.Open("true", WinDivertLayer.Flow, 0, WinDivertFlags.Sniff | WinDivertFlags.RecvOnly);
        if (_flowHandle == IntPtr.Zero || _flowHandle == new IntPtr(-1))
        {
            Error = "WinDivert Flow ochilmadi";
            Stop();
            return false;
        }

        _sniHandle = WinDivertNative.Open("outbound and tcp.DstPort == 443 and tcp.PayloadLength > 0",
            WinDivertLayer.Network, -100, WinDivertFlags.Sniff | WinDivertFlags.RecvOnly);

        IsRunning = true;
        Error = null;

        Task.Run(() => FlowLoop(_flowHandle, ct), ct);
        if (_sniHandle != IntPtr.Zero && _sniHandle != new IntPtr(-1))
            Task.Run(() => SniLoop(_sniHandle, ct), ct);
        Task.Run(() => DynamicNetworkSupervisor(ct), ct);

        return true;
    }

    private unsafe void FlowLoop(IntPtr h, CancellationToken ct)
    {
        byte[] buf = new byte[512];
        fixed (byte* p = buf)
        {
            while (!ct.IsCancellationRequested)
            {
                if (!WinDivertNative.Recv(h, p, (uint)buf.Length, out _, out var addr)) break;
                int pid = (int)addr.FlowProcessId;
                string app = ResolvePidName(pid);
                (string fullKey, string portKey) = FlowKeys(ref addr);

                if (addr.Event == WinDivertEvent.FlowEstablished)
                {
                    _flowApp[fullKey] = app;
                    _localPortApp[portKey] = app;
                }
                else if (addr.Event == WinDivertEvent.FlowDeleted)
                {
                    _flowApp.TryRemove(fullKey, out _);
                }
            }
        }
    }

    private unsafe void SniLoop(IntPtr h, CancellationToken ct)
    {
        byte[] buf = new byte[65535];
        fixed (byte* p = buf)
        {
            while (!ct.IsCancellationRequested)
            {
                if (!WinDivertNative.Recv(h, p, (uint)buf.Length, out uint len, out _)) break;
                var span = new ReadOnlySpan<byte>(buf, 0, (int)len);
                if (TlsSniParser.TryParsePacket(span, out var pkt) && pkt.PayloadLength > 0)
                {
                    if (TlsSniParser.TryExtractSni(span.Slice(pkt.PayloadOffset, pkt.PayloadLength), out string sni))
                        _dns.Add(pkt.DstIp, sni);
                }
            }
        }
    }

    private void DynamicNetworkSupervisor(CancellationToken ct)
    {
        int loops = 0;
        while (!ct.IsCancellationRequested)
        {
            bool needNet = _shaper.HasActiveRules;
            if (needNet)
            {
                // Faol qoidalar bor paytda mavjud ochiq ulanishlarni ham (allaqachon ketayotgan yuklab olishlarni) yangilab turamiz
                if (loops % 3 == 0 || _netHandle == IntPtr.Zero)
                    RefreshExistingConnections();

                if (_netHandle == IntPtr.Zero)
                {
                    var h = WinDivertNative.Open("ip or ipv6", WinDivertLayer.Network, 0, WinDivertFlags.None);
                    if (h != IntPtr.Zero && h != new IntPtr(-1))
                    {
                        _netHandle = h;
                        Task.Run(() => NetworkShapeLoop(h, ct), ct);
                    }
                }
            }
            else if (_netHandle != IntPtr.Zero)
            {
                CloseHandle(ref _netHandle);
            }

            bool needDns = _shield?.IsEnabled == true;
            bool wantQuic = _shield?.BlockQuic == true;
            if (needDns && _dnsHandle != IntPtr.Zero && _dnsHandleQuic != wantQuic)
                CloseHandle(ref _dnsHandle);

            if (needDns && _dnsHandle == IntPtr.Zero)
            {
                // DNS (UDP:53) + TLS ClientHello (TCP:443, 0x16 0x03) + ixtiyoriy QUIC (UDP:443 -> brauzer TCP:443 ga silliq o'tadi)
                string quicPart = wantQuic ? " or udp.DstPort == 443" : "";
                var dh = WinDivertNative.Open(
                    $"outbound and ((udp.DstPort == 53 and udp.PayloadLength >= 17) or (tcp.DstPort == 443 and tcp.PayloadLength >= 43 and tcp.Payload[0] == 0x16 and tcp.Payload[1] == 0x03){quicPart})",
                    WinDivertLayer.Network, 200, WinDivertFlags.None);
                if (dh == IntPtr.Zero || dh == new IntPtr(-1))
                {
                    dh = WinDivertNative.Open(
                        $"outbound and ((udp.DstPort == 53 and udp.PayloadLength >= 17){quicPart})",
                        WinDivertLayer.Network, 200, WinDivertFlags.None);
                }
                if (dh != IntPtr.Zero && dh != new IntPtr(-1))
                {
                    _dnsHandle = dh;
                    _dnsHandleQuic = wantQuic;
                    Task.Run(() => DnsShieldLoop(dh, ct), ct);
                }
            }
            else if (!needDns && _dnsHandle != IntPtr.Zero)
            {
                CloseHandle(ref _dnsHandle);
            }

            loops++;
            // Har ~60 soniyada xotira va qayta ishlatilgan PID keshini tozalaymiz
            if (loops % 120 == 0)
                PruneCaches();

            ct.WaitHandle.WaitOne(500);
        }
    }

    private void PruneCaches()
    {
        long now = Environment.TickCount64;
        foreach (var kv in _pidName)
        {
            if (now - kv.Value.SeenTick > PidCacheTtlMs)
                _pidName.TryRemove(kv.Key, out _);
        }
        if (_flowApp.Count > MaxFlowEntries) _flowApp.Clear();
        if (_localPortApp.Count > MaxPortEntries) _localPortApp.Clear();
    }

    private void RefreshExistingConnections()
    {
        try
        {
            var conns = ActiveConnectionsService.GetActiveConnections();
            foreach (var c in conns)
            {
                if (string.IsNullOrEmpty(c.ProcessName) || c.ProcessName.StartsWith("PID ", StringComparison.Ordinal))
                    continue;
                byte proto = c.Protocol.StartsWith("TCP", StringComparison.Ordinal) ? TlsSniParser.ProtoTcp
                           : c.Protocol.StartsWith("UDP", StringComparison.Ordinal) ? TlsSniParser.ProtoUdp
                           : (byte)0;
                if (proto == 0 || c.LocalPort <= 0) continue;

                _localPortApp[$"{proto}:{c.LocalPort}"] = c.ProcessName;
                if (c.RemotePort > 0 && c.RemoteAddress != "*")
                    _flowApp[$"{proto}:{c.LocalPort}:{c.RemoteAddress}:{c.RemotePort}"] = c.ProcessName;
            }
        }
        catch { }
    }

    private unsafe void NetworkShapeLoop(IntPtr h, CancellationToken ct)
    {
        byte[] buf = new byte[65535];
        fixed (byte* p = buf)
        {
            while (!ct.IsCancellationRequested)
            {
                if (!WinDivertNative.Recv(h, p, (uint)buf.Length, out uint len, out var addr)) break;
                var span = new ReadOnlySpan<byte>(buf, 0, (int)len);
                string app = "";
                string remoteIp = "";
                int remotePort = 0;
                string proto = "Any";

                if (TlsSniParser.TryParsePacket(span, out var pkt))
                {
                    proto = pkt.Protocol == TlsSniParser.ProtoTcp ? "TCP" :
                            pkt.Protocol == TlsSniParser.ProtoUdp ? "UDP" : "Other";
                    int localPort = addr.Outbound ? pkt.SrcPort : pkt.DstPort;
                    remoteIp = addr.Outbound ? pkt.DstIp : pkt.SrcIp;
                    remotePort = addr.Outbound ? pkt.DstPort : pkt.SrcPort;

                    string fullKey = $"{pkt.Protocol}:{localPort}:{remoteIp}:{remotePort}";
                    if (_flowApp.TryGetValue(fullKey, out var found) ||
                        _localPortApp.TryGetValue($"{pkt.Protocol}:{localPort}", out found))
                    {
                        app = found;
                    }
                }

                var decision = _shaper.EvaluatePaced(app, remoteIp, remotePort, proto, addr.Outbound, (int)len, _clock.Elapsed.TotalSeconds);
                if (decision.Verdict == PacketVerdict.Allow)
                {
                    if (decision.DelayMs > 0) Thread.Sleep(decision.DelayMs);
                    WinDivertNative.Send(h, p, len, out _, ref addr);
                }
            }
        }
    }

    private unsafe void DnsShieldLoop(IntPtr h, CancellationToken ct)
    {
        var shield = _shield;
        if (shield == null) return;
        byte[] buf = new byte[65535];
        fixed (byte* p = buf)
        {
            while (!ct.IsCancellationRequested)
            {
                if (!WinDivertNative.Recv(h, p, (uint)buf.Length, out uint len, out var addr)) break;
                var span = new ReadOnlySpan<byte>(buf, 0, (int)len);

                if (TlsSniParser.TryParsePacket(span, out var pkt) && pkt.PayloadLength > 0)
                {
                    var payload = span.Slice(pkt.PayloadOffset, pkt.PayloadLength);
                    string app = "";
                    string fullKey = $"{pkt.Protocol}:{pkt.SrcPort}:{pkt.DstIp}:{pkt.DstPort}";
                    if (_flowApp.TryGetValue(fullKey, out var found) ||
                        _localPortApp.TryGetValue($"{pkt.Protocol}:{pkt.SrcPort}", out found))
                    {
                        app = found;
                    }

                    // 1) DNS UDP:53 so'rovlarini tekshirish va 0ms da bloklash
                    if (pkt.Protocol == TlsSniParser.ProtoUdp && pkt.DstPort == 53 &&
                        DnsPacketCodec.TryExtractQuery(payload, out var q))
                    {
                        var dec = shield.Evaluate(q.Domain, app, DnsPacketCodec.QueryTypeName(q.QueryType), "DNS");
                        if (dec.Blocked)
                        {
                            if (DnsPacketCodec.TryBuildBlockedResponse(span, out byte[] resp))
                            {
                                var replyAddr = addr;
                                replyAddr.Outbound = false;
                                fixed (byte* rp = resp)
                                {
                                    WinDivertNative.Send(h, rp, (uint)resp.Length, out _, ref replyAddr);
                                }
                            }
                            continue; // Asl DNS so'rovni tashqariga yubormaymiz
                        }
                    }
                    // 2) QUIC (UDP:443) ni to'xtatish -> brauzerlar (Yandex/Chrome/Edge) 1ms da TCP:443 ga o'tadi va SNI to'liq ko'rinadi
                    else if (pkt.Protocol == TlsSniParser.ProtoUdp && pkt.DstPort == 443 && shield.BlockQuic)
                    {
                        continue;
                    }
                    // 3) HTTPS TCP:443 TLS ClientHello SNI bloklash + 0.1ms da TCP RST+ACK javobi
                    else if (pkt.Protocol == TlsSniParser.ProtoTcp && pkt.DstPort == 443 &&
                             TlsSniParser.TryExtractSni(payload, out string sni))
                    {
                        _dns.Add(pkt.DstIp, sni);
                        if (shield.BlockTlsSni && shield.CheckOnly(sni).Blocked)
                        {
                            shield.Evaluate(sni, app, "HTTPS", "SNI");
                            if (DnsPacketCodec.TryBuildTcpReset(span, out byte[] rst))
                            {
                                var rstAddr = addr;
                                rstAddr.Outbound = false;
                                fixed (byte* rp = rst)
                                {
                                    WinDivertNative.Send(h, rp, (uint)rst.Length, out _, ref rstAddr);
                                }
                            }
                            continue;
                        }
                    }
                }

                WinDivertNative.Send(h, p, len, out _, ref addr);
            }
        }
    }

    /// <summary>WinDivert 2.2 FLOW manzilidan (big-endian portlar!) host-order 5-tuple kalitini quradi.</summary>
    public static ushort HostPort(ushort networkOrderPort) => BinaryPrimitives.ReverseEndianness(networkOrderPort);

    private static unsafe (string FullKey, string LocalPortKey) FlowKeys(ref WinDivertAddress addr)
    {
        Span<byte> rbytes = stackalloc byte[addr.IPv6 ? 16 : 4];
        if (addr.IPv6)
        {
            for (int i = 0; i < 4; i++)
                BitConverter.TryWriteBytes(rbytes.Slice(i * 4, 4), addr.FlowRemoteAddr[i]);
        }
        else
        {
            BitConverter.TryWriteBytes(rbytes, addr.FlowRemoteAddr[0]);
        }
        string ip = new IPAddress(rbytes).ToString();
        ushort localPort = HostPort(addr.FlowLocalPort);
        ushort remotePort = HostPort(addr.FlowRemotePort);
        return ($"{addr.FlowProtocol}:{localPort}:{ip}:{remotePort}", $"{addr.FlowProtocol}:{localPort}");
    }

    private string ResolvePidName(int pid)
    {
        if (pid <= 0) return "System";
        long now = Environment.TickCount64;
        if (_pidName.TryGetValue(pid, out var cached) && now - cached.SeenTick <= PidCacheTtlMs)
            return cached.Name;
        try
        {
            using var p = Process.GetProcessById(pid);
            string n = p.ProcessName;
            _pidName[pid] = (n, now);
            return n;
        }
        catch
        {
            _pidName.TryRemove(pid, out _);
            return "Unknown";
        }
    }

    private static void CloseHandle(ref IntPtr h)
    {
        if (h != IntPtr.Zero && h != new IntPtr(-1))
        {
            try { WinDivertNative.Shutdown(h, 3); } catch { }
            try { WinDivertNative.Close(h); } catch { }
        }
        h = IntPtr.Zero;
    }

    public void Stop()
    {
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        CloseHandle(ref _dnsHandle);
        CloseHandle(ref _netHandle);
        CloseHandle(ref _sniHandle);
        CloseHandle(ref _flowHandle);
    }

    public void Dispose() => Stop();
}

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
    private readonly PacketPipeline _pipeline = new();
    private readonly ConcurrentDictionary<string, string> _flowApp = new();
    private readonly ConcurrentDictionary<string, string> _localPortApp = new();
    private readonly ConcurrentDictionary<int, (string Name, long SeenTick)> _pidName = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly AutoResetEvent _wakeSupervisor = new(false);
    private const int MaxFlowEntries = 20_000;
    private const int MaxPortEntries = 10_000;
    private const long PidCacheTtlMs = 60_000;

    private CancellationTokenSource? _cts;
    private IntPtr _flowHandle = IntPtr.Zero;
    private IntPtr _socketHandle = IntPtr.Zero;
    private IntPtr _sniHandle = IntPtr.Zero;
    private IntPtr _netHandle = IntPtr.Zero;
    private IntPtr _dnsHandle = IntPtr.Zero;
    private string _dnsFilterSig = "";
    private long _lastFastRefreshTick;
    private int _fastRefreshBusy;

    public bool IsRunning { get; private set; }
    public string? Error { get; private set; }
    public PacketPipeline Pipeline => _pipeline;

    /// <summary>Qoidalar o'zgarganda Network supervisor ni 500ms kutmasdan 1ms ichida uyg'otadi.</summary>
    public void NotifyRulesChanged()
    {
        try { _wakeSupervisor.Set(); } catch { }
    }

    public WinDivertEngine(PacketShaper shaper, DnsMap dns, DnsShieldEngine? shield = null, GeoFirewallService? geo = null)
    {
        _shaper = shaper;
        _dns = dns;
        _shield = shield;
        if (_shield != null)
        {
            _pipeline.Register(new DnsShieldPacketInspector(_shield));
            _pipeline.Register(new WebAdTerminatorInspector(_shield, _dns));
        }
        if (geo != null)
            _pipeline.Register(new GeoFirewallPacketInspector(geo));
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
            int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            Error = err switch
            {
                5 => "WinDivert: Administrator huquqi talab qilinadi (kod 5)",
                577 or 1275 => "WinDivert drayveri bloklangan (Core Isolation / Antivirus, kod " + err + ")",
                2 => "WinDivert64.sys topilmadi (kod 2)",
                _ => $"WinDivert Flow ochilmadi (kod {err})"
            };
            Stop();
            return false;
        }

        _sniHandle = WinDivertNative.Open("outbound and tcp.DstPort == 443 and tcp.PayloadLength > 0",
            WinDivertLayer.Network, -100, WinDivertFlags.Sniff | WinDivertFlags.RecvOnly);

        // SOCKET qatlami: ilova connect()/bind() qilgan 0.01ms lahzada (1-paketdan OLDIN!) port -> ilova xaritasini yozadi
        _socketHandle = WinDivertNative.Open("true", WinDivertLayer.Socket, 0, WinDivertFlags.Sniff | WinDivertFlags.RecvOnly);

        IsRunning = true;
        Error = null;

        // Dasturdan oldin ochilgan barcha mavjud TCP/UDP ulanishlarni darhol xaritaga kiritamiz
        RefreshExistingConnections();

        Task.Run(() => FlowLoop(_flowHandle, ct), ct);
        if (_socketHandle != IntPtr.Zero && _socketHandle != new IntPtr(-1))
            Task.Run(() => SocketLoop(_socketHandle, ct), ct);
        if (_sniHandle != IntPtr.Zero && _sniHandle != new IntPtr(-1))
            Task.Run(() => SniLoop(_sniHandle, ct), ct);
        Task.Run(() => DynamicNetworkSupervisor(ct), ct);

        return true;
    }

    private unsafe void SocketLoop(IntPtr h, CancellationToken ct)
    {
        byte[] buf = new byte[512];
        fixed (byte* p = buf)
        {
            while (!ct.IsCancellationRequested)
            {
                if (!WinDivertNative.Recv(h, p, (uint)buf.Length, out _, out var addr)) break;
                if (addr.Event is not (WinDivertEvent.SocketBind or WinDivertEvent.SocketConnect or WinDivertEvent.SocketAccept))
                    continue;
                int pid = (int)addr.FlowProcessId;
                string app = ResolvePidName(pid);
                if (string.IsNullOrEmpty(app) || app == "Unknown") continue;

                (string fullKey, string portKey) = FlowKeys(ref addr);
                if (addr.FlowLocalPort > 0)
                    _localPortApp[portKey] = app;
                if (addr.FlowLocalPort > 0 && addr.FlowRemotePort > 0)
                    _flowApp[fullKey] = app;
            }
        }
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
                    if (!string.IsNullOrEmpty(app) && app != "Unknown")
                    {
                        _flowApp[fullKey] = app;
                        if (addr.FlowLocalPort > 0)
                            _localPortApp[portKey] = app;
                    }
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
                // Faol qoidalar bor paytda mavjud ochiq ulanishlarni har 1 soniyada yangilab turamiz (yangi TCP oqimlar qochib ketmasin!)
                if (loops % 2 == 0 || _netHandle == IntPtr.Zero)
                    RefreshExistingConnections();

                if (_netHandle == IntPtr.Zero)
                {
                    // !loopback: lokal 127.0.0.1 / ::1 IPC va proksi trafikiga tegmasdan barcha tashqi IPv4/IPv6 paketlarni qat'iy ushlaymiz
                    var h = WinDivertNative.Open("!loopback and (ip or ipv6)", WinDivertLayer.Network, 0, WinDivertFlags.None);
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
            bool wantDoh = _shield?.BlockDohBypass == true;
            bool wantCname = _shield?.BlockCnameCloaking == true;
            bool wantHttp = _shield?.BlockHttpAds == true;
            string sig = $"{wantQuic}:{wantDoh}:{wantCname}:{wantHttp}";

            if (needDns && _dnsHandle != IntPtr.Zero && _dnsFilterSig != sig)
                CloseHandle(ref _dnsHandle);

            if (needDns && _dnsHandle == IntPtr.Zero)
            {
                // 6-vektorli Terminator kernel filtri (faqat sarlavha/handshake paketlari — tezlikka ta'sir 0%):
                // 1) Outbound UDP:53 (DNS)
                // 2) Inbound UDP:53 (CNAME Cloaking inspektori)
                // 3) Outbound TCP:443 TLS ClientHello (SNI + DoH IP killer)
                // 4) Outbound TCP:80 HTTP GET/POST/HEAD (Host header killer)
                // 5) Outbound UDP:443 (QUIC -> TCP:443 fallback)
                // 6) Outbound TCP/UDP:853 (DoT/DoQ bypass killer)
                var outParts = new List<string>
                {
                    "(udp.DstPort == 53 and udp.PayloadLength >= 17)",
                    "(tcp.DstPort == 443 and tcp.PayloadLength >= 43 and tcp.Payload[0] == 0x16 and tcp.Payload[1] == 0x03)"
                };
                if (wantHttp)
                    outParts.Add("(tcp.DstPort == 80 and tcp.PayloadLength >= 16 and (tcp.Payload[0] == 0x47 or tcp.Payload[0] == 0x50 or tcp.Payload[0] == 0x48))");
                if (wantQuic)
                    outParts.Add("udp.DstPort == 443");
                if (wantDoh)
                    outParts.Add("(tcp.DstPort == 853 or udp.DstPort == 853)");

                string filter = $"(outbound and ({string.Join(" or ", outParts)}))";
                if (wantCname)
                    filter = $"{filter} or (inbound and udp.SrcPort == 53 and udp.PayloadLength >= 24)";

                var dh = WinDivertNative.Open(filter, WinDivertLayer.Network, 200, WinDivertFlags.None);
                if (dh == IntPtr.Zero || dh == new IntPtr(-1))
                {
                    // Zaxira filtr (ba'zi eski WinDivert tizimlari uchun payload[0] siz)
                    string fallback = wantQuic
                        ? "(outbound and (udp.DstPort == 53 or udp.DstPort == 443 or tcp.DstPort == 853 or udp.DstPort == 853)) or (inbound and udp.SrcPort == 53)"
                        : "outbound and udp.DstPort == 53 and udp.PayloadLength >= 17";
                    dh = WinDivertNative.Open(fallback, WinDivertLayer.Network, 200, WinDivertFlags.None);
                }
                if (dh != IntPtr.Zero && dh != new IntPtr(-1))
                {
                    _dnsHandle = dh;
                    _dnsFilterSig = sig;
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

            WaitHandle.WaitAny(new[] { ct.WaitHandle, _wakeSupervisor }, 500);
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
                string norm = PacketShaper.NormalizeAppKey(c.ProcessName);
                if (string.IsNullOrEmpty(norm)) continue;
                byte proto = c.Protocol.StartsWith("TCP", StringComparison.Ordinal) ? TlsSniParser.ProtoTcp
                           : c.Protocol.StartsWith("UDP", StringComparison.Ordinal) ? TlsSniParser.ProtoUdp
                           : (byte)0;
                if (proto == 0 || c.LocalPort <= 0) continue;

                _localPortApp[$"{proto}:{c.LocalPort}"] = norm;
                if (c.RemotePort > 0 && c.RemoteAddress != "*")
                    _flowApp[$"{proto}:{c.LocalPort}:{c.RemoteAddress}:{c.RemotePort}"] = norm;
            }
        }
        catch { }
    }

    private void TryTriggerFastConnRefresh()
    {
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastFastRefreshTick) < 250) return;
        if (Interlocked.Exchange(ref _fastRefreshBusy, 1) != 0) return;
        Volatile.Write(ref _lastFastRefreshTick, now);
        _ = Task.Run(() =>
        {
            try { RefreshExistingConnections(); }
            finally { Volatile.Write(ref _fastRefreshBusy, 0); }
        });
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
                int payloadLen = (int)len;
                bool isTcp = false;
                bool isTcpRst = false;

                if (TlsSniParser.TryParsePacket(span, out var pkt))
                {
                    isTcp = pkt.Protocol == TlsSniParser.ProtoTcp;
                    proto = isTcp ? "TCP" :
                            pkt.Protocol == TlsSniParser.ProtoUdp ? "UDP" : "Other";
                    payloadLen = pkt.PayloadLength;
                    int localPort = addr.Outbound ? pkt.SrcPort : pkt.DstPort;
                    remoteIp = addr.Outbound ? pkt.DstIp : pkt.SrcIp;
                    remotePort = addr.Outbound ? pkt.DstPort : pkt.SrcPort;

                    if (isTcp)
                    {
                        int ipHdrLen = pkt.IpVersion == 4 ? (span[0] & 0x0F) * 4 : 40;
                        isTcpRst = span.Length >= ipHdrLen + 14 && (span[ipHdrLen + 13] & 0x04) != 0;
                    }

                    string fullKey = $"{pkt.Protocol}:{localPort}:{remoteIp}:{remotePort}";
                    if (_flowApp.TryGetValue(fullKey, out var found) ||
                        _localPortApp.TryGetValue($"{pkt.Protocol}:{localPort}", out found))
                    {
                        app = found;
                    }
                    else if (localPort > 0)
                    {
                        // Noma'lum port (dasturdan oldin ochilgan soket): darhol fon yangilashini ishga tushiramiz
                        TryTriggerFastConnRefresh();
                    }
                }

                var decision = _shaper.EvaluateStrict(app, remoteIp, remotePort, proto, addr.Outbound, (int)len, payloadLen, _clock.Elapsed.TotalSeconds);
                if (decision.Verdict == PacketVerdict.Allow)
                {
                    WinDivertNative.Send(h, p, len, out _, ref addr);
                }
                else if (decision.HardBlock && isTcp && !isTcpRst && addr.Outbound)
                {
                    // Bloklangan ilovaning chiqayotgan TCP paketiga 0.1ms ichida RST+ACK qaytarib ulanishni darhol uzamiz!
                    if (DnsPacketCodec.TryBuildTcpReset(span, out byte[] rstBytes))
                    {
                        var replyAddr = addr;
                        replyAddr.Outbound = false;
                        fixed (byte* rp = rstBytes)
                        {
                            WinDivertNative.Send(h, rp, (uint)rstBytes.Length, out _, ref replyAddr);
                        }
                    }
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
                    int localPort = addr.Outbound ? pkt.SrcPort : pkt.DstPort;
                    string remoteIp = addr.Outbound ? pkt.DstIp : pkt.SrcIp;
                    int remotePort = addr.Outbound ? pkt.DstPort : pkt.SrcPort;

                    string app = "";
                    string fullKey = $"{pkt.Protocol}:{localPort}:{remoteIp}:{remotePort}";
                    if (_flowApp.TryGetValue(fullKey, out var found) ||
                        _localPortApp.TryGetValue($"{pkt.Protocol}:{localPort}", out found))
                    {
                        app = found;
                    }

                    var ctx = new PacketContext
                    {
                        RawPacket = span,
                        Parsed = pkt,
                        Payload = payload,
                        Outbound = addr.Outbound,
                        App = app
                    };

                    var act = _pipeline.Execute(in ctx);
                    if (act.Kind == PacketActionKind.Drop)
                        continue;

                    if (act.Kind == PacketActionKind.InjectReply && act.ReplyPacket is { Length: > 0 } replyBytes)
                    {
                        var replyAddr = addr;
                        if (act.FlipDirection) replyAddr.Outbound = !addr.Outbound;
                        fixed (byte* rp = replyBytes)
                        {
                            WinDivertNative.Send(h, rp, (uint)replyBytes.Length, out _, ref replyAddr);
                        }
                        continue;
                    }
                }

                WinDivertNative.Send(h, p, len, out _, ref addr);
            }
        }
    }

    /// <summary>Tarmoq bayt tartibidagi 16-bit portni host tartibiga o'girish (faqat xom paket sarlavhalari uchun).</summary>
    public static ushort HostPort(ushort networkOrderPort) => BinaryPrimitives.ReverseEndianness(networkOrderPort);

    /// <summary>
    /// WinDivert 2.2 FLOW/SOCKET qatlamidagi 128-bitli host-order manzilni (IPv4, IPv4-mapped IPv6 yoki IPv6)
    /// standart IP satriga to'g'ri o'giradi (rasmiy windivert_helper.c: WinDivertFormatIPv6Addr / WinDivertByteSwap128 ga 100% mos).
    /// </summary>
    public static string DecodeFlowIp(bool isIpv6, uint w0, uint w1, uint w2, uint w3)
    {
        bool isIpv4 = !isIpv6 || (w3 == 0 && w2 == 0 && (w1 == 0x0000FFFFu || w1 == 0));
        if (isIpv4)
        {
            Span<byte> b4 = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(b4, w0);
            return new IPAddress(b4).ToString();
        }

        Span<byte> b16 = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(b16.Slice(0, 4), w3);
        BinaryPrimitives.WriteUInt32BigEndian(b16.Slice(4, 4), w2);
        BinaryPrimitives.WriteUInt32BigEndian(b16.Slice(8, 4), w1);
        BinaryPrimitives.WriteUInt32BigEndian(b16.Slice(12, 4), w0);
        return new IPAddress(b16).ToString();
    }

    /// <summary>
    /// WinDivert 2.2 WINDIVERT_DATA_FLOW / SOCKET portlari ALLAQACHON host bayt tartibida keladi (flowtrack.c ga mos — bayt almashtirilmaydi!).
    /// </summary>
    public static (string FullKey, string LocalPortKey) BuildFlowKeys(
        byte protocol, bool isIpv6, uint r0, uint r1, uint r2, uint r3, ushort localPort, ushort remotePort)
    {
        string ip = DecodeFlowIp(isIpv6, r0, r1, r2, r3);
        return ($"{protocol}:{localPort}:{ip}:{remotePort}", $"{protocol}:{localPort}");
    }

    public static unsafe (string FullKey, string LocalPortKey) FlowKeys(ref WinDivertAddress addr) =>
        BuildFlowKeys(addr.FlowProtocol, addr.IPv6,
            addr.FlowRemoteAddr[0], addr.FlowRemoteAddr[1], addr.FlowRemoteAddr[2], addr.FlowRemoteAddr[3],
            addr.FlowLocalPort, addr.FlowRemotePort);

    private string ResolvePidName(int pid)
    {
        if (pid <= 0 || pid == 4) return "System";
        long now = Environment.TickCount64;
        if (_pidName.TryGetValue(pid, out var cached) && now - cached.SeenTick <= PidCacheTtlMs)
            return cached.Name;
        try
        {
            using var p = Process.GetProcessById(pid);
            string n = PacketShaper.NormalizeAppKey(p.ProcessName);
            if (!string.IsNullOrEmpty(n))
            {
                _pidName[pid] = (n, now);
                return n;
            }
            return "Unknown";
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
        try { _wakeSupervisor.Set(); } catch { }
        CloseHandle(ref _dnsHandle);
        CloseHandle(ref _netHandle);
        CloseHandle(ref _sniHandle);
        CloseHandle(ref _socketHandle);
        CloseHandle(ref _flowHandle);
    }

    public void Dispose() => Stop();
}

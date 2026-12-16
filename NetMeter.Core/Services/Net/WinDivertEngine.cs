using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace TrafficMonitor.Services.Net;

/// <summary>
/// WinDivert 2.2 dvigateli:
/// 1) FLOW qatlamidan PID <-> 5-tuple xaritasini yig'adi.
/// 2) 443-port TCP TLS ClientHello SNI ni sniff qilib DnsMap ga yozadi.
/// 3) Faol NetLimiter/KillSwitch/Ask qoidalari bo'lganda dinamik NETWORK qatlamida paketlarni filtrlaydi/cheklaydi.
/// </summary>
public sealed class WinDivertEngine : IDisposable
{
    private readonly PacketShaper _shaper;
    private readonly DnsMap _dns;
    private readonly ConcurrentDictionary<string, string> _flowApp = new();
    private readonly ConcurrentDictionary<int, string> _pidName = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private CancellationTokenSource? _cts;
    private IntPtr _flowHandle = IntPtr.Zero;
    private IntPtr _sniHandle = IntPtr.Zero;
    private IntPtr _netHandle = IntPtr.Zero;

    public bool IsRunning { get; private set; }
    public string? Error { get; private set; }

    public WinDivertEngine(PacketShaper shaper, DnsMap dns)
    {
        _shaper = shaper;
        _dns = dns;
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
                string key = FlowKey(ref addr);
                if (addr.Event == WinDivertEvent.FlowEstablished)
                    _flowApp[key] = app;
                else if (addr.Event == WinDivertEvent.FlowDeleted)
                    _flowApp.TryRemove(key, out _);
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
        while (!ct.IsCancellationRequested)
        {
            bool needNet = _shaper.HasActiveRules;
            if (needNet && _netHandle == IntPtr.Zero)
            {
                var h = WinDivertNative.Open("ip or ipv6", WinDivertLayer.Network, 0, WinDivertFlags.None);
                if (h != IntPtr.Zero && h != new IntPtr(-1))
                {
                    _netHandle = h;
                    Task.Run(() => NetworkShapeLoop(h, ct), ct);
                }
            }
            else if (!needNet && _netHandle != IntPtr.Zero)
            {
                CloseHandle(ref _netHandle);
            }
            Thread.Sleep(500);
        }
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
                    remoteIp = addr.Outbound ? pkt.DstIp : pkt.SrcIp;
                    remotePort = addr.Outbound ? pkt.DstPort : pkt.SrcPort;
                    string fKey = $"{pkt.Protocol}:{remoteIp}:{remotePort}";
                    if (_flowApp.TryGetValue(fKey, out var found)) app = found;
                }

                var verdict = _shaper.Evaluate(app, remoteIp, remotePort, proto, addr.Outbound, (int)len, _clock.Elapsed.TotalSeconds);
                if (verdict == PacketVerdict.Allow)
                    WinDivertNative.Send(h, p, len, out _, ref addr);
            }
        }
    }

    private static unsafe string FlowKey(ref WinDivertAddress addr)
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
        return $"{addr.FlowProtocol}:{ip}:{addr.FlowRemotePort}";
    }

    private string ResolvePidName(int pid)
    {
        if (pid <= 0) return "System";
        if (_pidName.TryGetValue(pid, out var cached)) return cached;
        try
        {
            using var p = Process.GetProcessById(pid);
            string n = p.ProcessName;
            _pidName[pid] = n;
            return n;
        }
        catch { return "Unknown"; }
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
        CloseHandle(ref _netHandle);
        CloseHandle(ref _sniHandle);
        CloseHandle(ref _flowHandle);
    }

    public void Dispose() => Stop();
}

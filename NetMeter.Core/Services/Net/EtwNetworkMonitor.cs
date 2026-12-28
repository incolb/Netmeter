using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Security.Principal;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace TrafficMonitor.Services.Net;

/// <summary>
/// Windows ETW (yadro tarmoq hodisalari) orqali har bir jarayonning yuborgan/qabul qilgan baytlarini kuzatadi
/// va DNS-Client hodisalaridan IP -> domen xaritasini quradi. Administrator huquqi talab qilinadi.
/// </summary>
public sealed class EtwNetworkMonitor : IDisposable
{
    private static readonly Guid DnsClientProvider = new("1C95126E-7EEA-49A9-A3FE-A378B03DDB4D");

    private TraceEventSession? _netSession;
    private TraceEventSession? _dnsSession;
    private volatile HashSet<string> _localIps = new();
    private DateTime _localIpsAt = DateTime.MinValue;

    public DnsMap Dns { get; } = new();
    public AppTrafficAggregator Aggregator { get; }
    public bool IsRunning { get; private set; }
    public string? Error { get; private set; }
    public bool CountLanTraffic { get; set; } = true;

    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public EtwNetworkMonitor()
    {
        Aggregator = new AppTrafficAggregator(ResolveProcess, ip => Dns.TryGet(ip));
    }

    public bool Start()
    {
        if (IsRunning) return true;
        if (!IsElevated)
        {
            Error = "admin";
            return false;
        }

        try
        {
            // Eski crash/reboot dan qolib ketgan osilgan ETW sessiyalarini avval xavfsiz tozalaymiz (Win10/11 barqarorligi)
            try { TraceEventSession.GetActiveSession("NetMeterNetwork")?.Stop(true); } catch { }
            try { TraceEventSession.GetActiveSession("NetMeterDns")?.Stop(true); } catch { }

            _netSession = new TraceEventSession("NetMeterNetwork") { StopOnDispose = true };
            _netSession.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            _netSession.Source.Kernel.All += OnKernelEvent;
            var net = _netSession;
            Task.Run(() => RunSession(net));

            try
            {
                // DNS javoblari: IP -> domen. Ixtiyoriy: ishlamasa ham ilova statistikasi ishlaydi (saytlar IP bilan ko'rinadi).
                _dnsSession = new TraceEventSession("NetMeterDns") { StopOnDispose = true };
                _dnsSession.EnableProvider(DnsClientProvider);
                _dnsSession.Source.Dynamic.All += OnDnsEvent;
                var dns = _dnsSession;
                Task.Run(() => RunSession(dns));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _dnsSession?.Dispose();
                _dnsSession = null;
            }

            IsRunning = true;
            Error = null;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Error = ex.Message;
            Stop();
            return false;
        }
    }

    private void RunSession(TraceEventSession session)
    {
        try { session.Source.Process(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex.Message; }
        finally
        {
            if (ReferenceEquals(session, _netSession))
                IsRunning = false;
        }
    }

    public void Stop()
    {
        IsRunning = false;
        try { _netSession?.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        try { _dnsSession?.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        _netSession = null;
        _dnsSession = null;
    }

    public void Dispose() => Stop();

    // ---------- hodisalar ----------

    private void OnKernelEvent(TraceEvent e)
    {
        string name = e.EventName ?? "";
        if (!name.StartsWith("TcpIp", StringComparison.Ordinal) && !name.StartsWith("UdpIp", StringComparison.Ordinal)) return;

        bool send = name.Contains("Send", StringComparison.Ordinal);
        bool recv = name.Contains("Recv", StringComparison.Ordinal);
        if (!send && !recv) return; // Connect, Accept, Retransmit va h.k. baytlarni hisobga olmaydi

        int size = ToInt(e.PayloadByName("size"));
        if (size <= 0) return;

        int pid = ToInt(e.PayloadByName("PID"));
        if (pid <= 0) pid = ToInt(e.PayloadByName("ProcessID"));
        if (pid <= 0) pid = e.ProcessID;

        string? remote = RemoteOf(e.PayloadByName("daddr")?.ToString(), e.PayloadByName("saddr")?.ToString());
        if (remote == null || IsLoopback(remote)) return;
        if (!CountLanTraffic && NetInfo.IsLanOrLoopback(remote)) return;

        Aggregator.Record(pid, download: recv, size, remote);
    }

    private void OnDnsEvent(TraceEvent e)
    {
        if (e.ProviderGuid != DnsClientProvider) return;
        int id = (int)e.ID;
        if (id != 3008 && id != 3020) return; // so'rov yakunlandi / javob keldi

        string? name = e.PayloadByName("QueryName")?.ToString();
        string? results = e.PayloadByName("QueryResults")?.ToString();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(results)) return;

        foreach (string ip in DnsMap.ParseAddresses(results)) Dns.Add(ip, name);
    }

    /// <summary>Paketning ikki manzilidan mahalliy bo'lmaganini (masofadagi tomonni) tanlaydi.</summary>
    private string? RemoteOf(string? a, string? b)
    {
        if (DateTime.UtcNow - _localIpsAt > TimeSpan.FromSeconds(30)) RefreshLocalIps();
        string? na = a == null ? null : DnsMap.Normalize(a);
        string? nb = b == null ? null : DnsMap.Normalize(b);
        var locals = _localIps;
        if (na != null && !locals.Contains(na)) return na;
        if (nb != null && !locals.Contains(nb)) return nb;
        return na ?? nb;
    }

    private void RefreshLocalIps()
    {
        var set = new HashSet<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    set.Add(DnsMap.Normalize(ua.Address.ToString()));
        }
        catch (NetworkInformationException) { }
        _localIps = set;
        _localIpsAt = DateTime.UtcNow;
    }

    private static bool IsLoopback(string ip) => ip == "127.0.0.1" || ip == "::1" || ip.StartsWith("127.", StringComparison.Ordinal);

    private static int ToInt(object? o) => o switch
    {
        null => 0,
        int i => i,
        uint u => (int)u,
        long l => (int)l,
        ulong ul => (int)ul,
        ushort us => us,
        short s => s,
        _ => int.TryParse(o.ToString(), out int v) ? v : 0
    };

    private static ProcInfo ResolveProcess(int pid)
    {
        if (pid == 0) return new ProcInfo("System Idle", null);
        if (pid == 4) return new ProcInfo("System", null);

        using var p = Process.GetProcessById(pid); // jarayon tugagan bo'lsa ArgumentException (aggregator ushlaydi)
        string? path = null;
        try { path = p.MainModule?.FileName; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
        return new ProcInfo(p.ProcessName, path);
    }
}

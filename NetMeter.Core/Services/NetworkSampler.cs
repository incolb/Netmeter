using System.Diagnostics;
using System.Net.NetworkInformation;

namespace TrafficMonitor.Services;

public readonly record struct Sample(long DownBytes, long UpBytes, double DownBps, double UpBps);
public sealed record AdapterEntry(string Id, string Name, string Description, bool IsVirtual);

/// <summary>
/// Tarmoq interfeyslarining baytlar hisoblagichlarini o'qiydi va AdapterFilterMode bo'yicha filtrlaydi.
/// </summary>
public sealed class NetworkSampler
{
    private readonly Dictionary<string, (long Rx, long Tx)> _last = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastTime;
    private bool _first = true;

    public AdapterFilterMode Mode { get; set; } = AdapterFilterMode.AllPhysical;
    public string SelectedAdapterId { get; set; } = "";

    private static readonly string[] VirtualMarkers =
    {
        "virtual", "vmware", "virtualbox", "hyper-v", "vethernet", "loopback",
        "pseudo", "bluetooth", "wi-fi direct", "wan miniport", "npcap"
    };

    private static bool IsVirtualAdapter(NetworkInterface ni)
    {
        if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) return true;
        string text = (ni.Description + " " + ni.Name).ToLowerInvariant();
        foreach (var m in VirtualMarkers)
            if (text.Contains(m)) return true;
        return false;
    }

    public static List<AdapterEntry> AvailableAdapters()
    {
        var list = new List<AdapterEntry>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                list.Add(new AdapterEntry(ni.Id, ni.Name, ni.Description, IsVirtualAdapter(ni)));
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    private bool IsCountable(NetworkInterface ni)
    {
        if (ni.OperationalStatus != OperationalStatus.Up) return false;
        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) return false;

        return Mode switch
        {
            AdapterFilterMode.SelectedOnly => !string.IsNullOrEmpty(SelectedAdapterId)
                ? string.Equals(ni.Id, SelectedAdapterId, StringComparison.OrdinalIgnoreCase)
                : !IsVirtualAdapter(ni),
            AdapterFilterMode.AllIncludingVirtual => true,
            _ => !IsVirtualAdapter(ni)
        };
    }

    public Sample Take()
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _lastTime;

        long downDelta = 0, upDelta = 0;
        var seen = new HashSet<string>();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!IsCountable(ni)) continue;

            long rx, tx;
            try
            {
                var s = ni.GetIPStatistics();
                rx = s.BytesReceived;
                tx = s.BytesSent;
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            seen.Add(ni.Id);

            if (_last.TryGetValue(ni.Id, out var prev) && !_first)
            {
                if (rx >= prev.Rx) downDelta += rx - prev.Rx;
                if (tx >= prev.Tx) upDelta += tx - prev.Tx;
            }
            _last[ni.Id] = (rx, tx);
        }

        foreach (var id in _last.Keys.Where(k => !seen.Contains(k)).ToList())
            _last.Remove(id);

        _lastTime = now;

        if (_first || dt <= 0)
        {
            _first = false;
            return new Sample(0, 0, 0, 0);
        }

        return new Sample(downDelta, upDelta, downDelta / dt, upDelta / dt);
    }
}

using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace TrafficMonitor.Services.Net;

public sealed record FleetPeerSummary(
    string MachineName,
    DateTime UpdatedUtc,
    long TodayDownBytes,
    long TodayUpBytes,
    long MonthDownBytes,
    long MonthUpBytes,
    long ShieldBlockedToday,
    string? IpAddress = null,
    double DownBps = 0,
    double UpBps = 0,
    string Profile = "Normal");

public sealed record FleetAggregateSnapshot(
    long TotalToday,
    long TotalMonth,
    long TotalBlocked,
    int PeerCount,
    bool DiscoveryRunning,
    List<FleetPeerSummary> Peers);

/// <summary>
/// NetMeter 7.1 — Bulutsiz LAN Fleet Statistika Sinxronizatsiyasi:
/// Uy/ofis kompyuterlarining kunlik va oylik sarfini JSON eksport/import hamda jonli UDP Discovery orqali jamlaydi.
/// </summary>
public static class LanFleetSyncService
{
    public static string ExportSummaryJson(FleetPeerSummary self) =>
        JsonSerializer.Serialize(self, new JsonSerializerOptions { WriteIndented = true });

    public static void SaveSummaryToFile(string path, FleetPeerSummary self)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, ExportSummaryJson(self), new UTF8Encoding(false));
    }

    public static (long TotalToday, long TotalMonth, long TotalBlocked, int PeerCount, List<FleetPeerSummary> Peers)
        AggregatePeers(IEnumerable<FleetPeerSummary> peers)
    {
        var dedup = peers
            .Where(p => !string.IsNullOrWhiteSpace(p.MachineName))
            .GroupBy(p => p.MachineName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(x => x.UpdatedUtc).First())
            .OrderByDescending(x => x.TodayDownBytes + x.TodayUpBytes)
            .ToList();

        return (
            dedup.Sum(p => p.TodayDownBytes + p.TodayUpBytes),
            dedup.Sum(p => p.MonthDownBytes + p.MonthUpBytes),
            dedup.Sum(p => p.ShieldBlockedToday),
            dedup.Count,
            dedup);
    }

    public static List<FleetPeerSummary> LoadFromDirectory(string dir)
    {
        var list = new List<FleetPeerSummary>();
        if (!Directory.Exists(dir)) return list;
        foreach (string f in Directory.EnumerateFiles(dir, "*.nmfleet.json"))
        {
            try
            {
                var p = JsonSerializer.Deserialize<FleetPeerSummary>(File.ReadAllText(f));
                if (p != null) list.Add(p);
            }
            catch { }
        }
        return list;
    }
}

/// <summary>
/// NetMeter 7.1 — Avtomatik LAN Fleet UDP Discovery &amp; Live Sync (Bulutsiz, Zero-Config):
/// Bitta Wi-Fi / LAN tarmog'idagi barcha NetMeter kompyuterlarini UDP:47826 orqali avtomatik topadi
/// va ularning jonli tezligi, kunlik/oylik sarfi hamda DNS Shield bloklarini bitta jadvalda jamlaydi.
/// </summary>
public sealed class LanFleetDiscoveryService : IDisposable
{
    public const int DefaultPort = 47826;
    private const string Magic = "NM_FLEET_V1";
    private const string ProbeToken = "NM_FLEET_PING";

    private sealed record WireBeacon(string Magic, FleetPeerSummary Summary);

    private readonly Func<FleetPeerSummary> _buildSelf;
    private readonly int _port;
    private readonly ConcurrentDictionary<string, FleetPeerSummary> _peers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;

    public bool IsRunning => _udp != null && _cts != null && !_cts.IsCancellationRequested;

    public LanFleetDiscoveryService(Func<FleetPeerSummary> buildSelf, int port = DefaultPort)
    {
        _buildSelf = buildSelf;
        _port = port;
    }

    public bool Start()
    {
        lock (_lock)
        {
            if (IsRunning) return true;
            try
            {
                var udp = new UdpClient();
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.EnableBroadcast = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, _port));
                try { udp.Client.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }

                _udp = udp;
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;
                _ = Task.Run(() => ReceiveLoopAsync(udp, ct), ct);
                _ = Task.Run(() => BroadcastLoopAsync(udp, ct), ct);
                return true;
            }
            catch
            {
                StopInternal();
                return false;
            }
        }
    }

    public void Stop()
    {
        lock (_lock) StopInternal();
    }

    private void StopInternal()
    {
        try { _cts?.Cancel(); } catch { }
        try { _udp?.Close(); _udp?.Dispose(); } catch { }
        _udp = null;
    }

    public void SendDiscoveryProbe()
    {
        try
        {
            var udp = _udp;
            if (udp == null) return;
            byte[] probe = Encoding.UTF8.GetBytes(ProbeToken);
            udp.Send(probe, probe.Length, new IPEndPoint(IPAddress.Broadcast, _port));
            SendBeaconOnce(udp, new IPEndPoint(IPAddress.Broadcast, _port));
        }
        catch { }
    }

    public void IngestImportedPeers(IEnumerable<FleetPeerSummary> peers)
    {
        foreach (var p in peers)
        {
            if (!string.IsNullOrWhiteSpace(p.MachineName))
                _peers[p.MachineName] = p;
        }
    }

    public FleetAggregateSnapshot GetSnapshot()
    {
        var self = _buildSelf();
        var cutoff = DateTime.UtcNow.AddMinutes(-15);
        var active = new List<FleetPeerSummary> { self };
        foreach (var kv in _peers)
        {
            if (kv.Value.UpdatedUtc >= cutoff || string.IsNullOrEmpty(kv.Value.IpAddress))
                active.Add(kv.Value);
        }
        var agg = LanFleetSyncService.AggregatePeers(active);
        return new FleetAggregateSnapshot(agg.TotalToday, agg.TotalMonth, agg.TotalBlocked, agg.PeerCount, IsRunning, agg.Peers);
    }

    private async Task BroadcastLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                SendBeaconOnce(udp, new IPEndPoint(IPAddress.Broadcast, _port));
                await Task.Delay(TimeSpan.FromSeconds(18), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { try { await Task.Delay(5000, ct).ConfigureAwait(false); } catch { break; } }
        }
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var res = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                string text = Encoding.UTF8.GetString(res.Buffer);
                if (text == ProbeToken)
                {
                    SendBeaconOnce(udp, new IPEndPoint(res.RemoteEndPoint.Address, _port));
                    continue;
                }
                if (!text.Contains(Magic, StringComparison.Ordinal)) continue;
                var beacon = JsonSerializer.Deserialize<WireBeacon>(text);
                if (beacon?.Magic == Magic && beacon.Summary != null && !string.IsNullOrWhiteSpace(beacon.Summary.MachineName))
                {
                    var peer = beacon.Summary with
                    {
                        IpAddress = string.IsNullOrWhiteSpace(beacon.Summary.IpAddress)
                            ? res.RemoteEndPoint.Address.ToString()
                            : beacon.Summary.IpAddress,
                        UpdatedUtc = DateTime.UtcNow
                    };
                    _peers[peer.MachineName] = peer;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { try { await Task.Delay(50, ct).ConfigureAwait(false); } catch { break; } }
        }
    }

    private void SendBeaconOnce(UdpClient udp, IPEndPoint target)
    {
        try
        {
            var payload = new WireBeacon(Magic, _buildSelf());
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
            if (bytes.Length < 1400)
                udp.Send(bytes, bytes.Length, target);
        }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        try { _cts?.Dispose(); } catch { }
    }
}

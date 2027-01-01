using System.IO;
using System.Text.Json;

namespace TrafficMonitor.Services.Net;

public sealed record FleetPeerSummary(
    string MachineName,
    DateTime UpdatedUtc,
    long TodayDownBytes,
    long TodayUpBytes,
    long MonthDownBytes,
    long MonthUpBytes,
    long ShieldBlockedToday);

/// <summary>
/// NetMeter 7.0 — Bulutsiz LAN Fleet Statistika Sinxronizatsiyasi:
/// Uy/ofis kompyuterlarining kunlik va oylik sarfini bitta umumiy JSON paketda eksport/import qilib jamlaydi.
/// </summary>
public static class LanFleetSyncService
{
    public static string ExportSummaryJson(FleetPeerSummary self) =>
        JsonSerializer.Serialize(self, new JsonSerializerOptions { WriteIndented = true });

    public static void SaveSummaryToFile(string path, FleetPeerSummary self)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, ExportSummaryJson(self));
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

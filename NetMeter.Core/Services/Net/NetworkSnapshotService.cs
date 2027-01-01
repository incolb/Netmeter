using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;

namespace TrafficMonitor.Services.Net;

public sealed record NetworkSnapshotSummary(string Id, string Label, DateTime CreatedUtc, int DnsAdapterCount, bool HasHostsBackup);
public sealed record NetworkSnapshotPayload(
    string Id,
    string Label,
    DateTime CreatedUtc,
    string SettingsJson,
    string HostsContent,
    Dictionary<string, string[]> AdapterDns,
    Dictionary<string, bool>? AdapterDnsIsDhcp = null);
public sealed record NetworkSnapshotOpResult(bool Ok, string Message, string? SnapshotId = null);

/// <summary>
/// NetMeter 7.0 — Tarmoq Sozlamalari Snapshot &amp; 1-Klik Rollback:
/// DNS, Windows hosts fayli va NetMeter settings.json holatini SQLite da saqlaydi
/// va kerak bo'lganda 1 klikda avvalgi holatga qaytaradi.
/// </summary>
public sealed class NetworkSnapshotService
{
    private readonly NetMeterDb _db;
    private readonly string _settingsPath;
    private readonly string _hostsPath;

    public NetworkSnapshotService(NetMeterDb? db = null, string? settingsPath = null, string? hostsPath = null)
    {
        _db = db ?? NetMeterDb.Default;
        _settingsPath = settingsPath ?? AppPaths.SettingsFile;
        _hostsPath = hostsPath ?? Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
    }

    public List<NetworkSnapshotSummary> List()
    {
        var list = new List<NetworkSnapshotSummary>();
        try
        {
            _db.Query(conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT id, label, created_utc, payload_json FROM network_snapshots ORDER BY created_utc DESC LIMIT 20;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string id = r.GetString(0);
                    string label = r.GetString(1);
                    DateTime dt = DateTime.TryParse(r.GetString(2), out var d) ? d : DateTime.UtcNow;
                    int dnsCount = 0;
                    bool hasHosts = false;
                    try
                    {
                        var p = JsonSerializer.Deserialize<NetworkSnapshotPayload>(r.GetString(3));
                        if (p != null) { dnsCount = p.AdapterDns.Count; hasHosts = !string.IsNullOrEmpty(p.HostsContent); }
                    }
                    catch { }
                    list.Add(new NetworkSnapshotSummary(id, label, dt, dnsCount, hasHosts));
                }
                return 0;
            });
        }
        catch { }
        return list;
    }

    public NetworkSnapshotOpResult CreateSnapshot(string label)
    {
        try
        {
            string id = Guid.NewGuid().ToString("N")[..10];
            string cleanLabel = string.IsNullOrWhiteSpace(label) ? $"Snapshot {DateTime.Now:dd.MM HH:mm}" : label.Trim();
            string settingsJson = File.Exists(_settingsPath) ? File.ReadAllText(_settingsPath) : "{}";
            string hostsContent = File.Exists(_hostsPath) ? File.ReadAllText(_hostsPath) : "";
            var (dns, dnsIsDhcp) = CaptureAdapterDns();

            var payload = new NetworkSnapshotPayload(id, cleanLabel, DateTime.UtcNow, settingsJson, hostsContent, dns, dnsIsDhcp);
            string json = JsonSerializer.Serialize(payload);

            _db.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO network_snapshots (id, label, created_utc, payload_json) VALUES ($i, $l, $t, $p);";
                cmd.Parameters.AddWithValue("$i", id);
                cmd.Parameters.AddWithValue("$l", cleanLabel);
                cmd.Parameters.AddWithValue("$t", payload.CreatedUtc.ToString("O"));
                cmd.Parameters.AddWithValue("$p", json);
                cmd.ExecuteNonQuery();
            });
            return new NetworkSnapshotOpResult(true, $"✓ '{cleanLabel}' nuqtasi saqlandi ({dns.Count} adapter).", id);
        }
        catch (Exception ex)
        {
            return new NetworkSnapshotOpResult(false, "Snapshot xatosi: " + ex.Message);
        }
    }

    public NetworkSnapshotOpResult RestoreSnapshot(string id, bool applySystemChanges = true)
    {
        try
        {
            string? json = _db.Query(conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT payload_json FROM network_snapshots WHERE id = $i;";
                cmd.Parameters.AddWithValue("$i", id);
                return cmd.ExecuteScalar() as string;
            });
            if (string.IsNullOrEmpty(json))
                return new NetworkSnapshotOpResult(false, "Snapshot topilmadi.");

            var payload = JsonSerializer.Deserialize<NetworkSnapshotPayload>(json);
            if (payload == null)
                return new NetworkSnapshotOpResult(false, "Snapshot buzilgan.");

            var restored = new List<string>();
            if (!string.IsNullOrWhiteSpace(payload.SettingsJson))
            {
                string? dir = Path.GetDirectoryName(_settingsPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_settingsPath, payload.SettingsJson, new UTF8Encoding(false));
                restored.Add("settings.json");
            }

            var warnings = new List<string>();
            if (applySystemChanges)
            {
                if (!string.IsNullOrEmpty(payload.HostsContent))
                {
                    try
                    {
                        File.WriteAllText(_hostsPath, payload.HostsContent, new UTF8Encoding(false));
                        restored.Add("hosts");
                    }
                    catch { warnings.Add("hosts (Admin kerak)"); }
                }
                if (payload.AdapterDns.Count > 0 || (payload.AdapterDnsIsDhcp?.Count ?? 0) > 0)
                {
                    var (ok, failed) = ApplyAdapterDns(payload.AdapterDns, payload.AdapterDnsIsDhcp);
                    if (ok > 0) restored.Add($"DNS ({ok} adapter)");
                    if (failed > 0) warnings.Add($"DNS xato ({failed} adapter — Admin kerak bo'lishi mumkin)");
                }
            }

            string warnText = warnings.Count > 0 ? $" · ⚠ {string.Join(", ", warnings)}" : "";
            return new NetworkSnapshotOpResult(true, $"✓ '{payload.Label}' tiklandi: {string.Join(", ", restored)}{warnText}.", id);
        }
        catch (Exception ex)
        {
            return new NetworkSnapshotOpResult(false, "Tiklash xatosi: " + ex.Message);
        }
    }

    public void Delete(string id)
    {
        try
        {
            _db.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM network_snapshots WHERE id = $i;";
                cmd.Parameters.AddWithValue("$i", id);
                cmd.ExecuteNonQuery();
            });
        }
        catch { }
    }

    private static (Dictionary<string, string[]> Dns, Dictionary<string, bool> IsDhcp) CaptureAdapterDns()
    {
        var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var dhcpMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                bool isDhcp = IsAdapterDnsDhcp(ni.Id);
                var addrs = ni.GetIPProperties().DnsAddresses
                    .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    .Select(a => a.ToString())
                    .Distinct()
                    .ToArray();
                if (addrs.Length > 0 || isDhcp)
                {
                    map[ni.Name] = addrs;
                    dhcpMap[ni.Name] = isDhcp;
                }
            }
        }
        catch { }
        return (map, dhcpMap);
    }

    private static bool IsAdapterDnsDhcp(string interfaceGuid)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{interfaceGuid}");
            string? staticNs = key?.GetValue("NameServer") as string;
            return string.IsNullOrWhiteSpace(staticNs);
        }
        catch { return false; }
    }

    private static (int Applied, int Failed) ApplyAdapterDns(Dictionary<string, string[]> dnsMap, Dictionary<string, bool>? dhcpMap)
    {
        int applied = 0, failed = 0;
        var allNames = dnsMap.Keys.Union(dhcpMap?.Keys ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (string rawName in allNames)
        {
            string name = rawName.Replace("\"", "");
            bool isDhcp = dhcpMap != null && dhcpMap.TryGetValue(rawName, out bool d) && d;
            try
            {
                if (isDhcp)
                {
                    if (RunNetsh($"interface ip set dns name=\"{name}\" source=dhcp")) applied++;
                    else failed++;
                }
                else if (dnsMap.TryGetValue(rawName, out var servers) && servers.Length > 0)
                {
                    if (RunNetsh($"interface ip set dns name=\"{name}\" static {servers[0]}"))
                    {
                        for (int i = 1; i < Math.Min(servers.Length, 2); i++)
                            RunNetsh($"interface ip add dns name=\"{name}\" {servers[i]} index={i + 1}");
                        applied++;
                    }
                    else failed++;
                }
            }
            catch { failed++; }
        }
        return (applied, failed);
    }

    private static bool RunNetsh(string args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netsh", args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        });
        if (p == null) return false;
        p.WaitForExit(3500);
        return p.HasExited && p.ExitCode == 0;
    }
}

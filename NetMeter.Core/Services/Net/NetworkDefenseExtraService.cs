using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace TrafficMonitor.Services.Net;

// ==================== #19 Plaintext HTTP & TLS Audit ====================

public sealed record EncryptionAuditItem(string App, string Remote, int Port, string Protocol, string Risk);
public sealed record EncryptionAuditReport(int TotalConnections, int EncryptedCount, int PlaintextCount, int HygieneScore, List<EncryptionAuditItem> InsecureItems);

public static class EncryptionAuditService
{
    public static EncryptionAuditReport Evaluate(IEnumerable<ActiveConnection> connections)
    {
        var list = connections.Where(c => c.RemotePort > 0 && !c.RemoteAddress.StartsWith("127.") && c.RemoteAddress != "::1").ToList();
        var insecure = new List<EncryptionAuditItem>();
        int enc = 0;

        foreach (var c in list)
        {
            if (c.RemotePort is 80 or 8080 or 21 or 23 or 110 or 143)
            {
                string proto = c.RemotePort switch
                {
                    80 or 8080 => "HTTP (ochiq)",
                    21 => "FTP (ochiq)",
                    23 => "Telnet (xavfli)",
                    110 => "POP3 (ochiq)",
                    143 => "IMAP (ochiq)",
                    _ => "Ochiq"
                };
                insecure.Add(new EncryptionAuditItem(c.ProcessName, $"{c.RemoteAddress}:{c.RemotePort}", c.RemotePort, proto, c.RemotePort is 21 or 23 ? "Yuqori" : "O'rtacha"));
            }
            else if (c.RemotePort is 443 or 8443 or 993 or 995 or 465 or 22 or 853)
            {
                enc++;
            }
        }

        int total = list.Count;
        int score = total == 0 ? 100 : Math.Clamp((int)Math.Round(100.0 - (double)insecure.Count / Math.Max(1, total) * 100.0), 0, 100);
        return new EncryptionAuditReport(total, enc, insecure.Count, score, insecure.Take(40).ToList());
    }
}

// ==================== #22 ARP Spoofing & Wi-Fi Evil Twin Guard ====================

public sealed record ArpGuardStatus(bool Safe, string GatewayIp, string GatewayMac, string ActiveSsid, string ActiveBssid, string AlertMessage, DateTime CheckedUtc);

public sealed class ArpGuardService
{
    private string _knownGatewayIp = "";
    private string _knownGatewayMac = "";
    private string _knownSsid = "";
    private string _knownBssid = "";
    private readonly object _lock = new();

    public ArpGuardStatus CheckNow()
    {
        string gwIp = GetDefaultGatewayIp() ?? "";
        string gwMac = string.IsNullOrEmpty(gwIp) ? "" : LookupArpMac(gwIp);
        var (ssid, bssid, duplicateBssids) = QueryActiveWifi();

        lock (_lock)
        {
            string alert = "";
            bool safe = true;

            if (!string.IsNullOrEmpty(gwIp) && !string.IsNullOrEmpty(gwMac))
            {
                if (!string.IsNullOrEmpty(_knownGatewayIp) &&
                    _knownGatewayIp == gwIp &&
                    !string.IsNullOrEmpty(_knownGatewayMac) &&
                    !string.Equals(_knownGatewayMac, gwMac, StringComparison.OrdinalIgnoreCase))
                {
                    safe = false;
                    alert = $"ARP Spoofing xavfi! Router ({gwIp}) MAC manzili o'zgardi: {_knownGatewayMac} -> {gwMac}";
                }
                else if (string.IsNullOrEmpty(_knownGatewayMac) || _knownGatewayIp != gwIp)
                {
                    _knownGatewayIp = gwIp;
                    _knownGatewayMac = gwMac;
                }
            }

            if (safe && !string.IsNullOrEmpty(ssid) && !string.IsNullOrEmpty(bssid))
            {
                if (!string.IsNullOrEmpty(_knownSsid) && _knownSsid == ssid &&
                    !string.IsNullOrEmpty(_knownBssid) && !string.Equals(_knownBssid, bssid, StringComparison.OrdinalIgnoreCase) &&
                    duplicateBssids > 2)
                {
                    safe = false;
                    alert = $"Wi-Fi Evil Twin ogohlantirishi: '{ssid}' tarmog'ida yangi BSSID ({bssid}) aniqlandi.";
                }
                else
                {
                    _knownSsid = ssid;
                    _knownBssid = bssid;
                }
            }

            if (string.IsNullOrEmpty(alert))
                alert = string.IsNullOrEmpty(gwIp) ? "Gateway topilmadi" : "Himoyalangan — ARP va Wi-Fi barqaror";

            return new ArpGuardStatus(safe, gwIp, gwMac, ssid, bssid, alert, DateTime.UtcNow);
        }
    }

    public void ResetBaseline()
    {
        lock (_lock)
        {
            _knownGatewayIp = "";
            _knownGatewayMac = "";
            _knownSsid = "";
            _knownBssid = "";
        }
    }

    public static string? GetDefaultGatewayIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var gw = ni.GetIPProperties().GatewayAddresses
                    .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                if (gw != null) return gw.Address.ToString();
            }
        }
        catch { }
        return null;
    }

    private static string LookupArpMac(string ip)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("arp", $"-a {ip}")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            });
            string outStr = p?.StandardOutput.ReadToEnd() ?? "";
            p?.WaitForExit(1500);
            var m = Regex.Match(outStr, @"([0-9a-fA-F]{2}[:-]){5}[0-9a-fA-F]{2}");
            return m.Success ? m.Value.Replace('-', ':').ToUpperInvariant() : "";
        }
        catch { return ""; }
    }

    private static (string Ssid, string Bssid, int BssidCount) QueryActiveWifi()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            });
            string text = p?.StandardOutput.ReadToEnd() ?? "";
            p?.WaitForExit(1500);
            string ssid = Regex.Match(text, @"^\s*SSID\s*:\s*(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
            string bssid = Regex.Match(text, @"^\s*BSSID\s*:\s*([0-9a-fA-F:]+)", RegexOptions.Multiline).Groups[1].Value.Trim().ToUpperInvariant();
            return (ssid, bssid, string.IsNullOrEmpty(bssid) ? 0 : 1);
        }
        catch { return ("", "", 0); }
    }
}

// ==================== #24 Per-App Daily GB Quota ====================

public sealed record AppQuotaRule(string App, long DailyLimitBytes, string Action, long ThrottleBps, bool Enabled);

public sealed class AppQuotaStore
{
    private readonly NetMeterDb _db;
    private readonly Dictionary<string, AppQuotaRule> _rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public AppQuotaStore(NetMeterDb db) => _db = db;

    public void Load()
    {
        lock (_lock)
        {
            _rules.Clear();
            try
            {
                using var conn = _db.OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT app, daily_limit_bytes, action, throttle_bps, enabled FROM app_quotas;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var q = new AppQuotaRule(r.GetString(0), r.GetInt64(1), r.GetString(2), r.GetInt64(3), r.GetInt32(4) != 0);
                    _rules[q.App] = q;
                }
            }
            catch { }
        }
    }

    public List<AppQuotaRule> GetAll() { lock (_lock) return _rules.Values.OrderBy(r => r.App).ToList(); }

    public AppQuotaRule? Get(string app) { lock (_lock) return _rules.TryGetValue(app, out var r) ? r : null; }

    public void Upsert(AppQuotaRule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.App)) return;
        lock (_lock) _rules[rule.App] = rule;
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO app_quotas(app, daily_limit_bytes, action, throttle_bps, enabled) VALUES($a,$l,$ac,$t,$e)
                ON CONFLICT(app) DO UPDATE SET daily_limit_bytes=excluded.daily_limit_bytes, action=excluded.action, throttle_bps=excluded.throttle_bps, enabled=excluded.enabled;
                """;
            cmd.Parameters.AddWithValue("$a", rule.App);
            cmd.Parameters.AddWithValue("$l", Math.Max(0, rule.DailyLimitBytes));
            cmd.Parameters.AddWithValue("$ac", string.IsNullOrWhiteSpace(rule.Action) ? "Throttle" : rule.Action);
            cmd.Parameters.AddWithValue("$t", Math.Max(64 * 1024, rule.ThrottleBps));
            cmd.Parameters.AddWithValue("$e", rule.Enabled ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
        catch { }
    }

    public void Remove(string app)
    {
        lock (_lock) _rules.Remove(app);
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM app_quotas WHERE LOWER(app)=LOWER($a);";
            cmd.Parameters.AddWithValue("$a", app);
            cmd.ExecuteNonQuery();
        }
        catch { }
    }
}

// ==================== #27 Multi-Target Live Ping & Jitter ====================

public sealed record MultiPingSample(string Label, string Host, double LastMs, double AvgMs, double JitterMs, double LossPercent, List<double> HistoryMs);

public sealed class MultiPingService
{
    private readonly Dictionary<string, (string Host, List<double> Samples, int Sent, int Lost)> _targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public MultiPingService()
    {
        string gw = ArpGuardService.GetDefaultGatewayIp() ?? "192.168.1.1";
        _targets["Router"] = (gw, new(), 0, 0);
        _targets["Cloudflare"] = ("1.1.1.1", new(), 0, 0);
        _targets["Google"] = ("8.8.8.8", new(), 0, 0);
        _targets["Telegram"] = ("149.154.167.50", new(), 0, 0);
    }

    public void SetCustomTarget(string label, string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        lock (_lock) _targets[string.IsNullOrWhiteSpace(label) ? host : label] = (host.Trim(), new(), 0, 0);
    }

    public async Task<List<MultiPingSample>> ProbeOnceAsync(CancellationToken ct = default)
    {
        List<(string Label, string Host)> snap;
        lock (_lock) snap = _targets.Select(kv => (kv.Key, kv.Value.Host)).ToList();

        var tasks = snap.Select(async t =>
        {
            double ms = -1;
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(t.Host, 1200).ConfigureAwait(false);
                if (reply.Status == IPStatus.Success) ms = reply.RoundtripTime;
            }
            catch { }
            return (t.Label, t.Host, ms);
        });

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var output = new List<MultiPingSample>();

        lock (_lock)
        {
            foreach (var (label, host, ms) in results)
            {
                if (!_targets.TryGetValue(label, out var st)) continue;
                st.Sent++;
                if (ms < 0) st.Lost++;
                else
                {
                    st.Samples.Add(ms);
                    if (st.Samples.Count > 30) st.Samples.RemoveAt(0);
                }
                _targets[label] = st;

                double avg = st.Samples.Count > 0 ? st.Samples.Average() : 0;
                double jitter = 0;
                if (st.Samples.Count >= 2)
                {
                    double sumDiff = 0;
                    for (int i = 1; i < st.Samples.Count; i++)
                        sumDiff += Math.Abs(st.Samples[i] - st.Samples[i - 1]);
                    jitter = sumDiff / (st.Samples.Count - 1);
                }
                double loss = st.Sent > 0 ? (double)st.Lost / st.Sent * 100.0 : 0;
                output.Add(new MultiPingSample(label, host, ms < 0 ? 0 : ms, Math.Round(avg, 1), Math.Round(jitter, 1), Math.Round(loss, 1), new List<double>(st.Samples)));
            }
        }
        return output;
    }
}

// ==================== #28 VPN Speed & Route Comparator ====================

public sealed record VpnBenchmarkRecord(long Id, DateTime TestedUtc, bool VpnActive, string VpnName, double DownMbps, double UpMbps, double PingMs, string ExternalIp);
public sealed record VpnComparisonSummary(VpnBenchmarkRecord? OffTest, VpnBenchmarkRecord? OnTest, double DownDeltaPct, double PingDeltaMs, string Summary);

public sealed class VpnCompareStore
{
    private readonly NetMeterDb _db;
    public VpnCompareStore(NetMeterDb db) => _db = db;

    public void Save(bool vpnActive, string vpnName, double downMbps, double upMbps, double pingMs, string externalIp)
    {
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO vpn_benchmarks(tested_utc, vpn_active, vpn_name, down_mbps, up_mbps, ping_ms, external_ip) VALUES($t,$v,$n,$d,$u,$p,$ip);";
            cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$v", vpnActive ? 1 : 0);
            cmd.Parameters.AddWithValue("$n", vpnName ?? "");
            cmd.Parameters.AddWithValue("$d", downMbps);
            cmd.Parameters.AddWithValue("$u", upMbps);
            cmd.Parameters.AddWithValue("$p", pingMs);
            cmd.Parameters.AddWithValue("$ip", externalIp ?? "");
            cmd.ExecuteNonQuery();
        }
        catch { }
    }

    public VpnComparisonSummary GetLatestComparison()
    {
        VpnBenchmarkRecord? offRec = null, onRec = null;
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, tested_utc, vpn_active, vpn_name, down_mbps, up_mbps, ping_ms, external_ip FROM vpn_benchmarks ORDER BY id DESC LIMIT 30;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                DateTime.TryParse(r.GetString(1), null, DateTimeStyles.RoundtripKind, out var dt);
                var rec = new VpnBenchmarkRecord(r.GetInt64(0), dt, r.GetInt32(2) != 0, r.GetString(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetString(7));
                if (rec.VpnActive && onRec == null) onRec = rec;
                else if (!rec.VpnActive && offRec == null) offRec = rec;
                if (onRec != null && offRec != null) break;
            }
        }
        catch { }

        if (offRec == null || onRec == null)
            return new VpnComparisonSummary(offRec, onRec, 0, 0, "Taqqoslash uchun VPN o'chiq va VPN yoqiq holatda test saqlang.");

        double downDelta = offRec.DownMbps > 0 ? (onRec.DownMbps - offRec.DownMbps) / offRec.DownMbps * 100.0 : 0;
        double pingDelta = onRec.PingMs - offRec.PingMs;
        string msg = $"VPN ta'siri: tezlik {downDelta:+0.#;-0.#;0}% · ping {pingDelta:+0.#;-0.#;0} ms";
        return new VpnComparisonSummary(offRec, onRec, Math.Round(downDelta, 1), Math.Round(pingDelta, 1), msg);
    }
}

// ==================== #29 Router / Modem UPnP Gateway Info ====================

public sealed record UpnpPortMapping(string Protocol, int ExternalPort, string InternalClient, int InternalPort, string Description);
public sealed record GatewayRouterInfo(bool Found, string GatewayIp, string ModelName, string ExternalIp, string ConnectionStatus, long UptimeSeconds, List<UpnpPortMapping> PortMappings, string Note);

public static class GatewayInfoService
{
    public static async Task<GatewayRouterInfo> QueryAsync(CancellationToken ct = default)
    {
        string gwIp = ArpGuardService.GetDefaultGatewayIp() ?? "";
        if (string.IsNullOrEmpty(gwIp))
            return new GatewayRouterInfo(false, "", "", "", "Topilmadi", 0, new(), "Faol router gateway aniqlanmadi.");

        try
        {
            string? descUrl = await DiscoverIgdLocationAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(descUrl))
                return new GatewayRouterInfo(true, gwIp, "Standart Router", "", "Onlayn (UPnP yopiq)", 0, new(), "Router topildi, lekin UPnP IGD o'chirilgan.");

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            string xmlText = await http.GetStringAsync(descUrl, ct).ConfigureAwait(false);
            var doc = XDocument.Parse(xmlText);

            string model = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "friendlyName")?.Value
                           ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "modelName")?.Value
                           ?? "UPnP Router";

            var svc = doc.Descendants().FirstOrDefault(e =>
                e.Name.LocalName == "service" &&
                (e.Elements().FirstOrDefault(x => x.Name.LocalName == "serviceType")?.Value.Contains("WANIPConnection", StringComparison.OrdinalIgnoreCase) == true ||
                 e.Elements().FirstOrDefault(x => x.Name.LocalName == "serviceType")?.Value.Contains("WANPPPConnection", StringComparison.OrdinalIgnoreCase) == true));

            if (svc == null)
                return new GatewayRouterInfo(true, gwIp, model, "", "Onlayn", 0, new(), "UPnP topildi, WAN xizmati mavjud emas.");

            string svcType = svc.Elements().First(x => x.Name.LocalName == "serviceType").Value;
            string ctrlPath = svc.Elements().First(x => x.Name.LocalName == "controlURL").Value;
            var baseUri = new Uri(descUrl);
            var ctrlUri = new Uri(baseUri, ctrlPath);

            string extIp = await SoapCallFieldAsync(http, ctrlUri, svcType, "GetExternalIPAddress", "NewExternalIPAddress", ct).ConfigureAwait(false) ?? "";
            string status = await SoapCallFieldAsync(http, ctrlUri, svcType, "GetStatusInfo", "NewConnectionStatus", ct).ConfigureAwait(false) ?? "Connected";
            string upStr = await SoapCallFieldAsync(http, ctrlUri, svcType, "GetStatusInfo", "NewUptime", ct).ConfigureAwait(false) ?? "0";
            long.TryParse(upStr, out long uptime);

            var mappings = new List<UpnpPortMapping>();
            for (int i = 0; i < 8; i++)
            {
                string? resp = await SoapRawAsync(http, ctrlUri, svcType, "GetGenericPortMappingEntry", $"<NewPortMappingIndex>{i}</NewPortMappingIndex>", ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(resp)) break;
                try
                {
                    var rd = XDocument.Parse(resp);
                    string proto = rd.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewProtocol")?.Value ?? "TCP";
                    int.TryParse(rd.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewExternalPort")?.Value, out int extP);
                    int.TryParse(rd.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewInternalPort")?.Value, out int intP);
                    string client = rd.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewInternalClient")?.Value ?? "";
                    string desc = rd.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewPortMappingDescription")?.Value ?? "";
                    if (extP > 0) mappings.Add(new UpnpPortMapping(proto, extP, client, intP, desc));
                }
                catch { break; }
            }

            return new GatewayRouterInfo(true, gwIp, model, extIp, status, uptime, mappings, "UPnP IGD ulandi");
        }
        catch (Exception ex)
        {
            return new GatewayRouterInfo(true, gwIp, "Router", "", "Onlayn", 0, new(), $"Gateway: {gwIp} ({ex.Message})");
        }
    }

    private static async Task<string?> DiscoverIgdLocationAsync(CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient();
            udp.Client.ReceiveTimeout = 1500;
            string req = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n";
            byte[] bytes = Encoding.ASCII.GetBytes(req);
            await udp.SendAsync(bytes, bytes.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900)).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(1500);
            var res = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            string resp = Encoding.UTF8.GetString(res.Buffer);
            var m = Regex.Match(resp, @"LOCATION:\s*(\S+)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }
        catch { return null; }
    }

    private static async Task<string?> SoapCallFieldAsync(HttpClient http, Uri uri, string svcType, string action, string field, CancellationToken ct)
    {
        string? xml = await SoapRawAsync(http, uri, svcType, action, "", ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(xml)) return null;
        try { return XDocument.Parse(xml).Descendants().FirstOrDefault(e => e.Name.LocalName == field)?.Value; }
        catch { return null; }
    }

    private static async Task<string?> SoapRawAsync(HttpClient http, Uri uri, string svcType, string action, string innerArgs, CancellationToken ct)
    {
        try
        {
            string body = $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{action} xmlns:u=\"{svcType}\">{innerArgs}</u:{action}></s:Body></s:Envelope>";
            using var req = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
            req.Headers.Add("SOAPAction", $"\"{svcType}#{action}\"");
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch { return null; }
    }
}

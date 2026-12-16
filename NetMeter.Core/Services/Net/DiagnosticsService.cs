using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TrafficMonitor.Services.Net;

public sealed record TracerouteHop(int Hop, string Ip, string Hostname, int PingMs, bool TimedOut);
public sealed record DoctorStepResult(string Step, bool Ok, string Detail, int LatencyMs = -1);
public sealed record GameServerPingResult(string Game, string Region, string Host, int PingMs, int JitterMs, int LossPercent, bool IsBest);
public sealed record VpnStatusInfo(bool IsConnected, string AdapterName, string VpnIp, bool IsMetered, string WifiSsid);

/// <summary>
/// Pro Tarmoq Diagnostikasi:
/// - Visual Multi-Hop Traceroute (TTL=1..18)
/// - 1-Klik Network Doctor (Adapter -> Gateway -> DNS -> Internet + DNS flush / IP renew)
/// - Game Server Ping Radar (CS2, Dota 2, Valorant, PUBG, Fortnite, Telegram — Best Server Finder)
/// - VPN & Hotspot (Metered SSID) detektori
/// </summary>
public static class DiagnosticsService
{
    public static async Task<List<TracerouteHop>> RunTracerouteAsync(string target, int maxHops = 16, CancellationToken ct = default)
    {
        var hops = new List<TracerouteHop>();
        IPAddress? destIp;
        try
        {
            if (!IPAddress.TryParse(target.Trim(), out destIp))
                destIp = (await Dns.GetHostAddressesAsync(target.Trim(), ct).ConfigureAwait(false))
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        }
        catch { return hops; }
        if (destIp == null) return hops;

        byte[] buf = new byte[32];
        for (int ttl = 1; ttl <= maxHops && !ct.IsCancellationRequested; ttl++)
        {
            using var ping = new Ping();
            var opts = new PingOptions(ttl, dontFragment: true);
            try
            {
                var sw = Stopwatch.StartNew();
                var rep = await ping.SendPingAsync(destIp, 900, buf, opts).ConfigureAwait(false);
                sw.Stop();
                if (rep.Status is IPStatus.Success or IPStatus.TtlExpired)
                {
                    string ip = rep.Address?.ToString() ?? "*";
                    string host = "";
                    try
                    {
                        var he = await Dns.GetHostEntryAsync(ip).WaitAsync(TimeSpan.FromMilliseconds(220), ct).ConfigureAwait(false);
                        if (he.HostName != ip) host = he.HostName;
                    }
                    catch { }
                    hops.Add(new TracerouteHop(ttl, ip, host, Math.Max(1, (int)sw.ElapsedMilliseconds), false));
                    if (rep.Status == IPStatus.Success || ip == destIp.ToString()) break;
                }
                else
                {
                    hops.Add(new TracerouteHop(ttl, "*", "", -1, true));
                }
            }
            catch
            {
                hops.Add(new TracerouteHop(ttl, "*", "", -1, true));
            }
        }
        return hops;
    }

    public static async Task<List<DoctorStepResult>> RunNetworkDoctorAsync(CancellationToken ct = default)
    {
        var steps = new List<DoctorStepResult>();

        // 1. Faol adapter
        var up = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up
                              && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));
        steps.Add(up != null
            ? new DoctorStepResult("Adapter", true, $"{up.Name} ({up.Speed / 1_000_000} Mbps)")
            : new DoctorStepResult("Adapter", false, "No active network adapter"));

        // 2. Router / Gateway
        string? gw = up?.GetIPProperties().GatewayAddresses
            .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
        if (!string.IsNullOrEmpty(gw))
        {
            int gwMs = await PingOnceMsAsync(gw, 1000).ConfigureAwait(false);
            steps.Add(gwMs > 0
                ? new DoctorStepResult("Router", true, $"{gw} ({gwMs} ms)", gwMs)
                : new DoctorStepResult("Router", false, $"{gw} unreachable"));
        }
        else
        {
            steps.Add(new DoctorStepResult("Router", false, "No default gateway"));
        }

        // 3. DNS Resolution
        var swDns = Stopwatch.StartNew();
        try
        {
            var addrs = await Dns.GetHostAddressesAsync("cloudflare.com", ct).WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            swDns.Stop();
            steps.Add(addrs.Length > 0
                ? new DoctorStepResult("DNS", true, $"OK ({swDns.ElapsedMilliseconds} ms)", (int)swDns.ElapsedMilliseconds)
                : new DoctorStepResult("DNS", false, "Empty DNS response"));
        }
        catch (Exception ex)
        {
            steps.Add(new DoctorStepResult("DNS", false, ex.Message));
        }

        // 4. Internet (1.1.1.1)
        int inetMs = await PingOnceMsAsync("1.1.1.1", 1500).ConfigureAwait(false);
        steps.Add(inetMs > 0
            ? new DoctorStepResult("Internet", true, $"1.1.1.1 ({inetMs} ms)", inetMs)
            : new DoctorStepResult("Internet", false, "1.1.1.1 unreachable"));

        return steps;
    }

    public static string RepairNetworkQuick()
    {
        DnsSwitcherService.FlushWindowsDnsCacheAsync();
        try
        {
            using var p = Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(3000);
            return "DNS cache flushed";
        }
        catch (Exception ex) { return ex.Message; }
    }

    private static readonly (string Game, string Region, string Host)[] GameServers =
    {
        ("CS2 / Steam", "Europe (Frankfurt)", "155.133.226.68"),
        ("CS2 / Steam", "Russia (Stockholm)", "155.133.252.66"),
        ("CS2 / Steam", "Dubai (UAE)", "185.25.183.1"),
        ("Dota 2", "Europe East (Vienna)", "146.66.155.1"),
        ("Dota 2", "Russia", "146.66.156.1"),
        ("Valorant", "Europe (Frankfurt)", "162.249.72.1"),
        ("Valorant", "Turkey (Istanbul)", "162.249.72.15"),
        ("PUBG", "Europe (Frankfurt)", "3.120.0.1"),
        ("PUBG", "Singapore", "13.228.0.1"),
        ("Telegram", "DC2 (Amsterdam)", "149.154.167.51"),
        ("Telegram", "DC4 (Europe)", "149.154.167.91"),
        ("Cloudflare", "Nearest Edge", "1.1.1.1"),
    };

    public static async Task<List<GameServerPingResult>> ScanGameServersAsync(CancellationToken ct = default)
    {
        var tasks = GameServers.Select(async s =>
        {
            var samples = new List<int>(3);
            for (int i = 0; i < 3 && !ct.IsCancellationRequested; i++)
            {
                int ms = await PingOnceMsAsync(s.Host, 900).ConfigureAwait(false);
                if (ms > 0) samples.Add(ms);
            }
            int loss = (int)Math.Round((3 - samples.Count) * 100.0 / 3.0);
            int avg = samples.Count > 0 ? (int)Math.Round(samples.Average()) : -1;
            int jitter = samples.Count >= 2 ? samples.Max() - samples.Min() : 0;
            return new GameServerPingResult(s.Game, s.Region, s.Host, avg, jitter, loss, false);
        });

        var raw = (await Task.WhenAll(tasks).ConfigureAwait(false)).ToList();
        var bestPerGame = raw.Where(r => r.PingMs > 0)
            .GroupBy(r => r.Game)
            .ToDictionary(g => g.Key, g => g.MinBy(x => x.PingMs)!.Region);

        return raw.Select(r => r with
        {
            IsBest = bestPerGame.TryGetValue(r.Game, out var bestReg) && bestReg == r.Region && r.PingMs > 0
        }).ToList();
    }

    private static readonly string[] VpnKeywords =
    {
        "wireguard", "openvpn", "wintun", "tap-windows", "nordlynx", "proton", "mullvad",
        "amnezia", "tailscale", "zerotier", "expressvpn", "surfshark", "outline", "v2ray",
        "clash", "sing-box", "vpn", "fortinet", "anyconnect", "cisco", "ppp"
    };

    public static VpnStatusInfo DetectVpnAndNetwork()
    {
        bool vpn = false;
        string vpnName = "";
        string vpnIp = "";
        string ssid = "";
        bool metered = false;

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                string combined = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                    VpnKeywords.Any(k => combined.Contains(k, StringComparison.Ordinal)))
                {
                    var ip = ni.GetIPProperties().UnicastAddresses
                        .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "";
                    if (!string.IsNullOrEmpty(ip))
                    {
                        vpn = true;
                        vpnName = ni.Name;
                        vpnIp = ip;
                        break;
                    }
                }
            }
        }
        catch { }

        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            });
            if (p != null)
            {
                string outp = p.StandardOutput.ReadToEnd();
                p.WaitForExit(1500);
                var m = System.Text.RegularExpressions.Regex.Match(outp, @"^\s*SSID\s*:\s*(.+)$", System.Text.RegularExpressions.RegexOptions.Multiline);
                if (m.Success) ssid = m.Groups[1].Value.Trim();
            }
            if (!string.IsNullOrEmpty(ssid))
            {
                string low = ssid.ToLowerInvariant();
                if (low.Contains("iphone") || low.Contains("android") || low.Contains("redmi") ||
                    low.Contains("galaxy") || low.Contains("hotspot") || low.Contains("poco") || low.Contains("pixel"))
                    metered = true;
            }
        }
        catch { }

        return new VpnStatusInfo(vpn, vpnName, vpnIp, metered, ssid);
    }

    private static async Task<int> PingOnceMsAsync(string host, int timeoutMs)
    {
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync(host, timeoutMs).ConfigureAwait(false);
            return r.Status == IPStatus.Success ? Math.Max(1, (int)r.RoundtripTime) : -1;
        }
        catch { return -1; }
    }
}

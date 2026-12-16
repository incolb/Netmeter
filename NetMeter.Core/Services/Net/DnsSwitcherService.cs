using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TrafficMonitor.Services.Net;

public sealed record DnsPreset(
    string Id,
    string Name,
    string Tagline,
    string Primary,
    string Secondary,
    bool BlocksAds,
    bool BlocksMalware);

public sealed record DnsBenchmarkResult(
    string Id,
    string Name,
    string Tagline,
    string Primary,
    string Secondary,
    bool BlocksAds,
    bool BlocksMalware,
    int LatencyMs);

/// <summary>
/// Tizim bo'ylab DNS serverini sinash (real UDP:53 so'rov kechikishi) va 1 klikda almashtirish.
/// </summary>
public static class DnsSwitcherService
{
    public static readonly IReadOnlyList<DnsPreset> Presets = new List<DnsPreset>
    {
        new("adguard", "AdGuard DNS", "Reklama + Treker bloklash", "94.140.14.14", "94.140.15.15", true, true),
        new("adguard-family", "AdGuard Family", "Reklama + 18+ himoya", "94.140.14.15", "94.140.15.16", true, true),
        new("cloudflare", "Cloudflare 1.1.1.1", "Eng tezkor global DNS", "1.1.1.1", "1.0.0.1", false, false),
        new("cloudflare-sec", "Cloudflare Security", "Zararli saytlardan himoya", "1.1.1.2", "1.0.0.2", false, true),
        new("quad9", "Quad9", "Xavfsizlik + Maxfiylik", "9.9.9.9", "149.112.112.112", false, true),
        new("google", "Google DNS", "Barqaror universal DNS", "8.8.8.8", "8.8.4.4", false, false),
        new("auto", "Automatic (DHCP)", "Provayder DNS", "", "", false, false),
    };

    public static async Task<List<DnsBenchmarkResult>> BenchmarkAllAsync(CancellationToken ct = default)
    {
        var tasks = Presets.Select(async p =>
        {
            int ms = string.IsNullOrEmpty(p.Primary)
                ? -1
                : await ProbeDnsLatencyMsAsync(p.Primary, ct).ConfigureAwait(false);
            return new DnsBenchmarkResult(p.Id, p.Name, p.Tagline, p.Primary, p.Secondary, p.BlocksAds, p.BlocksMalware, ms);
        });
        var res = await Task.WhenAll(tasks).ConfigureAwait(false);
        return res.ToList();
    }

    private static async Task<int> ProbeDnsLatencyMsAsync(string serverIp, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient();
            var ep = new IPEndPoint(IPAddress.Parse(serverIp), 53);
            byte[] query = DnsPacketCodec.BuildSimpleQuery("example.com", (ushort)Random.Shared.Next(1000, 60000));

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(1200);

            var sw = Stopwatch.StartNew();
            await udp.SendAsync(query, query.Length, ep).ConfigureAwait(false);
            await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            return Math.Max(1, (int)Math.Round(sw.Elapsed.TotalMilliseconds));
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>Tanlangan DNS presetini barcha faol tarmoq interfeyslariga qo'llaydi (LocalSystem yoki Admin huquqida).</summary>
    public static (bool Ok, string Message) ApplyPreset(string presetId)
    {
        var preset = Presets.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset == null) return (false, "Unknown DNS preset");

        var activeNames = NetworkInterface.GetAllNetworkInterfaces()
            .Where(ni => ni.OperationalStatus == OperationalStatus.Up
                      && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback
                      && ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
            .Select(ni => ni.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (activeNames.Count == 0)
            return (false, "No active network adapter");

        int applied = 0;
        foreach (string iface in activeNames)
        {
            string escaped = iface.Replace("\"", "");
            if (string.IsNullOrEmpty(preset.Primary))
            {
                if (RunCmd("netsh", $"interface ip set dns name=\"{escaped}\" source=dhcp"))
                    applied++;
            }
            else
            {
                if (RunCmd("netsh", $"interface ip set dns name=\"{escaped}\" static {preset.Primary} primary"))
                {
                    if (!string.IsNullOrEmpty(preset.Secondary))
                        RunCmd("netsh", $"interface ip add dns name=\"{escaped}\" {preset.Secondary} index=2");
                    applied++;
                }
            }
        }

        FlushWindowsDnsCacheAsync();
        return applied > 0
            ? (true, $"{preset.Name} ({applied} adapter)")
            : (false, "Administrator / Service permission required");
    }

    public static void FlushWindowsDnsCacheAsync()
    {
        _ = Task.Run(() => RunCmd("ipconfig", "/flushdns"));
    }

    private static bool RunCmd(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p == null) return false;
            return p.WaitForExit(4000) && p.ExitCode == 0;
        }
        catch { return false; }
    }
}

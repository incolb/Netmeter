using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace TrafficMonitor.Services.Net;

public sealed class LanDeviceInfo
{
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Hostname { get; set; } = "";
    public string Vendor { get; set; } = "Unknown";
    public string CustomName { get; set; } = "";
    public bool IsGateway { get; set; }
    public bool IsSelf { get; set; }
    public bool Trusted { get; set; }
    public bool IsOnline { get; set; } = true;
    public int PingMs { get; set; } = -1;
    public int Ttl { get; set; } = -1;
    public string OsGuess { get; set; } = "";
    public string DeviceType { get; set; } = "Unknown"; // Router, PC, Phone, IoT, Unknown
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
    public string DisplayName => !string.IsNullOrWhiteSpace(CustomName) ? CustomName
        : (!string.IsNullOrWhiteSpace(Hostname) ? Hostname : (Vendor != "Unknown" && !Vendor.StartsWith("Shaxsiy MAC") ? $"{Vendor} ({Ip.Split('.').LastOrDefault()})" : Ip));
    public string BadgeLine => $"{DeviceType}" + (string.IsNullOrEmpty(OsGuess) ? "" : $" · {OsGuess}") + (PingMs >= 0 ? $" · {PingMs} ms" : "");
}

public sealed record WifiChannelInfo(string Ssid, string Bssid, int SignalPercent, int Channel, string Band);
public sealed record WifiScanSummary(string CurrentSsid, int CurrentChannel, string RecommendedChannel, List<WifiChannelInfo> Networks);

/// <summary>
/// LAN Radar & Wi-Fi Spektr Analizatori:
/// - ARP jadvali + parallel /24 subnet ping sweep + MAC OUI vendor aniqlash
/// - Ishonchli qurilmalar (SQLite) va begona qurilma (Intruder) nazorati
/// - Wake-on-LAN (Magic Packet) va tezkor TCP port skaneri
/// - Wi-Fi kanal bandligi va eng bo'sh kanal tavsiyasi
/// </summary>
public sealed class LanRadarService
{
    private static readonly Dictionary<string, string> OuiVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["00:1A:2B"] = "Cisco", ["00:50:56"] = "VMware", ["00:0C:29"] = "VMware",
        ["08:00:27"] = "VirtualBox", ["B8:27:EB"] = "Raspberry Pi", ["DC:A6:32"] = "Raspberry Pi",
        ["E4:5F:01"] = "Raspberry Pi", ["28:CD:C1"] = "Raspberry Pi",
        ["00:17:F2"] = "Apple", ["3C:15:C2"] = "Apple", ["A4:83:E7"] = "Apple", ["F0:18:98"] = "Apple",
        ["AC:BC:32"] = "Apple", ["DC:A9:04"] = "Apple", ["60:F8:1D"] = "Apple", ["D0:E1:40"] = "Apple",
        ["00:12:47"] = "Samsung", ["5C:0A:5B"] = "Samsung", ["A8:06:00"] = "Samsung", ["CC:07:AB"] = "Samsung",
        ["84:25:DB"] = "Samsung", ["E4:7C:F9"] = "Samsung", ["24:4B:81"] = "Samsung",
        ["64:09:80"] = "Xiaomi", ["28:6C:07"] = "Xiaomi", ["78:11:DC"] = "Xiaomi", ["50:8F:4C"] = "Xiaomi",
        ["AC:C1:EE"] = "Xiaomi", ["F8:A4:5F"] = "Xiaomi", ["04:CF:8C"] = "Xiaomi",
        ["00:E0:FC"] = "Huawei", ["20:F3:A3"] = "Huawei", ["48:46:FB"] = "Huawei", ["70:72:3C"] = "Huawei",
        ["50:C7:BF"] = "TP-Link", ["C0:25:E9"] = "TP-Link", ["14:CC:20"] = "TP-Link", ["EC:08:6B"] = "TP-Link",
        ["98:DA:C4"] = "TP-Link", ["B0:4E:26"] = "TP-Link", ["D8:0D:17"] = "TP-Link",
        ["04:D4:C4"] = "ASUS", ["2C:FD:A1"] = "ASUS", ["70:8B:CD"] = "ASUS", ["F0:2F:74"] = "ASUS",
        ["4C:5E:0C"] = "MikroTik", ["64:D1:54"] = "MikroTik", ["CC:2D:E0"] = "MikroTik", ["D4:CA:6D"] = "MikroTik",
        ["00:1B:21"] = "Intel", ["3C:A9:F4"] = "Intel", ["8C:8D:28"] = "Intel", ["A4:C3:F0"] = "Intel",
        ["D8:F2:CA"] = "Intel", ["00:E0:4C"] = "Realtek", ["52:54:00"] = "QEMU/KVM",
        ["18:D6:C7"] = "TP-Link", ["74:DA:38"] = "Edimax", ["B4:B0:24"] = "TP-Link",
        ["10:FE:ED"] = "TP-Link", ["E8:DE:27"] = "TP-Link", ["00:26:5A"] = "D-Link",
        ["00:14:BF"] = "Linksys", ["C0:56:27"] = "Belkin", ["00:1E:58"] = "D-Link",
        ["30:B5:C2"] = "TP-Link", ["7C:8B:CA"] = "TP-Link", ["F4:F2:6D"] = "TP-Link",
        ["A0:F3:C1"] = "TP-Link", ["D4:6E:0E"] = "TP-Link", ["84:16:F9"] = "TP-Link",
        ["90:9A:4A"] = "TP-Link", ["60:32:B1"] = "TP-Link", ["34:60:F9"] = "TP-Link",
        ["50:FF:20"] = "Keenetic", ["E8:28:C1"] = "Keenetic", ["28:28:5D"] = "Keenetic",
        ["C8:3A:35"] = "Tenda", ["D8:32:14"] = "Tenda", ["04:95:E6"] = "Tenda",
        ["24:6F:28"] = "Espressif IoT", ["30:AE:A4"] = "Espressif IoT", ["A4:CF:12"] = "Espressif IoT",
        ["44:19:B6"] = "Hikvision", ["C0:56:E3"] = "Hikvision", ["BC:AD:28"] = "Hikvision",
        ["3C:EF:8C"] = "Dahua", ["90:02:A9"] = "Dahua", ["A0:BD:1D"] = "Dahua",
        ["FC:EC:DA"] = "Ubiquiti", ["78:8A:20"] = "Ubiquiti", ["24:5A:4C"] = "Ubiquiti",
        ["D4:3D:7E"] = "MSI", ["4C:CC:6A"] = "MSI", ["2C:F0:5D"] = "MSI",
        ["E0:D5:5E"] = "Gigabyte", ["18:C0:4D"] = "Gigabyte", ["74:D4:35"] = "Gigabyte",
        ["F4:8E:38"] = "Dell", ["B8:AC:6F"] = "Dell", ["34:17:EB"] = "Dell",
        ["3C:D9:2B"] = "HP", ["D4:C9:EF"] = "HP", ["10:60:4B"] = "HP",
        ["54:EE:75"] = "Lenovo", ["98:FA:9B"] = "Lenovo", ["C8:5B:76"] = "Lenovo",
        ["48:B0:2D"] = "NVIDIA", ["00:04:4B"] = "NVIDIA",
        ["AC:37:43"] = "HTC/Mobile", ["40:4E:36"] = "OPPO/Realme", ["94:87:E0"] = "Xiaomi",
        ["34:CE:00"] = "Xiaomi", ["8C:BE:BE"] = "Xiaomi", ["C4:0B:CB"] = "Xiaomi",
        ["6C:AD:F8"] = "Google", ["F4:F5:D8"] = "Google", ["3C:5A:B4"] = "Google",
        ["A8:51:AB"] = "Apple", ["88:66:A5"] = "Apple", ["14:98:77"] = "Apple",
        ["BC:72:B1"] = "Samsung", ["78:47:1D"] = "Samsung", ["94:35:0A"] = "Samsung",
        ["00:1E:75"] = "LG Smart TV", ["A8:23:FE"] = "LG Smart TV", ["CC:2D:8C"] = "LG Smart TV",
        ["FC:F1:52"] = "Sony", ["D8:D4:3C"] = "Sony", ["00:24:BE"] = "Sony"
    };

    private readonly NetMeterDb? _db;
    private readonly object _lock = new();
    private readonly Dictionary<string, (string Name, bool Trusted)> _known = new(StringComparer.OrdinalIgnoreCase);
    private List<LanDeviceInfo> _lastScan = new();

    public LanRadarService(NetMeterDb? db = null) => _db = db;

    public void Load()
    {
        if (_db == null) return;
        try
        {
            _db.Query(conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT mac, custom_name, trusted FROM lan_devices;";
                using var r = cmd.ExecuteReader();
                lock (_lock)
                {
                    _known.Clear();
                    while (r.Read())
                        _known[r.GetString(0)] = (r.IsDBNull(1) ? "" : r.GetString(1), r.GetInt32(2) == 1);
                }
                return 0;
            });
        }
        catch { }
    }

    public List<LanDeviceInfo> GetLastDevices() { lock (_lock) return _lastScan.ToList(); }

    public void SetDeviceTrust(string mac, string customName, bool trusted)
    {
        string clean = NormalizeMac(mac);
        if (string.IsNullOrEmpty(clean)) return;
        lock (_lock)
        {
            _known[clean] = (customName ?? "", trusted);
            foreach (var d in _lastScan.Where(x => string.Equals(x.Mac, clean, StringComparison.OrdinalIgnoreCase)))
            {
                d.CustomName = customName ?? "";
                d.Trusted = trusted;
            }
        }
        if (_db != null)
        {
            try
            {
                _db.Execute((conn, tx) =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT OR REPLACE INTO lan_devices (mac, custom_name, trusted) VALUES ($m, $n, $t);";
                    cmd.Parameters.AddWithValue("$m", clean);
                    cmd.Parameters.AddWithValue("$n", customName ?? "");
                    cmd.Parameters.AddWithValue("$t", trusted ? 1 : 0);
                    cmd.ExecuteNonQuery();
                });
            }
            catch { }
        }
    }

    public async Task<List<LanDeviceInfo>> ScanAsync(CancellationToken ct = default)
    {
        var (localIp, gatewayIp, localMac) = GetPrimaryLanInfo();
        if (!string.IsNullOrEmpty(localIp))
        {
            string prefix = localIp[..(localIp.LastIndexOf('.') + 1)];
            // Tezkor parallel ping sweep (ARP keshini to'ldirish uchun)
            using var sem = new SemaphoreSlim(48);
            var tasks = Enumerable.Range(1, 254).Select(async i =>
            {
                await sem.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    using var ping = new Ping();
                    await ping.SendPingAsync(prefix + i, 240).ConfigureAwait(false);
                }
                catch { }
                finally { sem.Release(); }
            });
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { }
        }

        var devices = ParseArpTable(localIp, gatewayIp, localMac);

        // Ping + TTL OS Fingerprint + Hostname + DeviceType boyitish
        var enrich = devices.Select(async d =>
        {
            try
            {
                using var ping = new Ping();
                var rep = await ping.SendPingAsync(d.Ip, 450).ConfigureAwait(false);
                if (rep.Status == IPStatus.Success)
                {
                    d.PingMs = Math.Max(1, (int)rep.RoundtripTime);
                    d.IsOnline = true;
                    if (rep.Options != null) d.Ttl = rep.Options.Ttl;
                }
            }
            catch { }
            try
            {
                var entry = await Dns.GetHostEntryAsync(d.Ip).WaitAsync(TimeSpan.FromMilliseconds(380), ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(entry.HostName) && entry.HostName != d.Ip)
                    d.Hostname = entry.HostName.Split('.')[0];
            }
            catch { }
            ClassifyDevice(d);
        });
        try { await Task.WhenAll(enrich).ConfigureAwait(false); } catch { }

        lock (_lock)
        {
            foreach (var d in devices)
            {
                if (_known.TryGetValue(d.Mac, out var k))
                {
                    d.CustomName = k.Name;
                    d.Trusted = k.Trusted;
                }
                if (d.IsSelf || d.IsGateway) d.Trusted = true;
            }
            _lastScan = devices.OrderByDescending(d => d.IsGateway).ThenByDescending(d => d.IsSelf).ThenBy(d => d.Ip, StringComparer.Ordinal).ToList();
            return _lastScan.ToList();
        }
    }

    public static void ClassifyDevice(LanDeviceInfo d)
    {
        if (d.IsGateway)
        {
            d.DeviceType = "Router";
            d.OsGuess = string.IsNullOrEmpty(d.OsGuess) ? "Router / Gateway" : d.OsGuess;
            return;
        }
        string hn = (d.Hostname ?? "").ToLowerInvariant();
        string vn = (d.Vendor ?? "").ToLowerInvariant();

        if (d.Ttl > 0)
        {
            if (d.Ttl is >= 100 and <= 132) d.OsGuess = "Windows";
            else if (d.Ttl is >= 50 and <= 68) d.OsGuess = vn.Contains("apple") ? "iOS / macOS" : vn.Contains("shaxsiy mac") ? "iOS / Android" : "Linux / Mobile";
            else if (d.Ttl > 200) d.OsGuess = "Network OS";
        }

        if (d.IsSelf || hn.StartsWith("desktop-") || hn.StartsWith("laptop-") || hn.Contains("pc") || d.OsGuess == "Windows" ||
            vn.Contains("intel") || vn.Contains("realtek") || vn.Contains("msi") || vn.Contains("gigabyte") || vn.Contains("dell") || vn.Contains("hp") || vn.Contains("lenovo") || vn.Contains("asus"))
        {
            d.DeviceType = "PC";
            if (string.IsNullOrEmpty(d.OsGuess)) d.OsGuess = "Windows / PC";
        }
        else if (vn.Contains("shaxsiy mac") || vn.Contains("xiaomi") || vn.Contains("samsung") || vn.Contains("apple") || vn.Contains("huawei") || vn.Contains("oppo") || vn.Contains("mobile") ||
                 hn.Contains("iphone") || hn.Contains("ipad") || hn.Contains("android") || hn.Contains("redmi") || hn.Contains("poco") || hn.Contains("galaxy"))
        {
            d.DeviceType = "Telefon";
            if (string.IsNullOrEmpty(d.OsGuess)) d.OsGuess = vn.Contains("apple") || hn.Contains("iphone") ? "iOS" : "Android / iOS";
        }
        else if (vn.Contains("hikvision") || vn.Contains("dahua") || vn.Contains("espressif") || vn.Contains("raspberry"))
        {
            d.DeviceType = "IoT";
        }
        else if (vn.Contains("lg") || vn.Contains("sony") || hn.Contains("tv"))
        {
            d.DeviceType = "TV";
        }
        else if (vn.Contains("tp-link") || vn.Contains("mikrotik") || vn.Contains("keenetic") || vn.Contains("tenda") || vn.Contains("ubiquiti"))
        {
            d.DeviceType = "Router";
        }
        else
        {
            d.DeviceType = "Qurilma";
        }
    }

    public static string LookupVendor(string mac)
    {
        string clean = NormalizeMac(mac);
        if (clean.Length < 8) return "Unknown";
        string oui = clean[..8];
        if (OuiVendors.TryGetValue(oui, out var v)) return v;
        // Locally administered (randomized phone MAC)
        if (byte.TryParse(clean[..2], System.Globalization.NumberStyles.HexNumber, null, out byte b0) && (b0 & 0x02) != 0)
            return "Shaxsiy MAC (iOS/Android)";
        return "Unknown";
    }

    public static string NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return "";
        string hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12) return mac.Trim().ToUpperInvariant();
        return $"{hex[0..2]}:{hex[2..4]}:{hex[4..6]}:{hex[6..8]}:{hex[8..10]}:{hex[10..12]}";
    }

    /// <summary>Wake-on-LAN (Magic Packet — UDP broadcast 9-port).</summary>
    public static bool SendWakeOnLan(string mac)
    {
        try
        {
            string hex = new string((mac ?? "").Where(Uri.IsHexDigit).ToArray());
            if (hex.Length != 12) return false;
            byte[] macBytes = Enumerable.Range(0, 6).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
            byte[] packet = new byte[6 + 16 * 6];
            for (int i = 0; i < 6; i++) packet[i] = 0xFF;
            for (int i = 0; i < 16; i++) Buffer.BlockCopy(macBytes, 0, packet, 6 + i * 6, 6);

            using var udp = new UdpClient { EnableBroadcast = true };
            udp.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
            return true;
        }
        catch { return false; }
    }

    /// <summary>Tezkor TCP port skaneri (asosiy 8 ta port).</summary>
    public static async Task<List<int>> QuickPortScanAsync(string ip, CancellationToken ct = default)
    {
        int[] ports = { 22, 53, 80, 443, 445, 3389, 5900, 8080 };
        var open = new List<int>();
        var tasks = ports.Select(async p =>
        {
            try
            {
                using var tcp = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(380);
                await tcp.ConnectAsync(ip, p, cts.Token).ConfigureAwait(false);
                lock (open) open.Add(p);
            }
            catch { }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        open.Sort();
        return open;
    }

    /// <summary>Wi-Fi atrofidagi tarmoqlar va kanal bandligini tahlil qiladi.</summary>
    public static WifiScanSummary ScanWifiChannels()
    {
        var list = new List<WifiChannelInfo>();
        string curSsid = "";
        int curCh = 0;
        try
        {
            string ifaceOut = RunProcess("netsh", "wlan show interfaces");
            var mSsid = Regex.Match(ifaceOut, @"^\s*SSID\s*:\s*(.+)$", RegexOptions.Multiline);
            if (mSsid.Success) curSsid = mSsid.Groups[1].Value.Trim();
            var mCh = Regex.Match(ifaceOut, @"(?:Channel|Канал)\s*:\s*(\d+)", RegexOptions.IgnoreCase);
            if (mCh.Success) int.TryParse(mCh.Groups[1].Value, out curCh);

            string netOut = RunProcess("netsh", "wlan show networks mode=bssid");
            string ssid = "";
            string bssid = "";
            int sig = 0;
            foreach (string rawLine in netOut.Split('\n'))
            {
                string line = rawLine.Trim();
                var ms = Regex.Match(line, @"^SSID\s+\d+\s*:\s*(.*)$");
                if (ms.Success) { ssid = ms.Groups[1].Value.Trim(); continue; }
                var mb = Regex.Match(line, @"^BSSID\s+\d+\s*:\s*([0-9a-fA-F:]+)");
                if (mb.Success) { bssid = mb.Groups[1].Value.Trim(); continue; }
                var mg = Regex.Match(line, @"(\d+)%");
                if (mg.Success && (line.Contains("Signal", StringComparison.OrdinalIgnoreCase) || line.Contains("Сигнал", StringComparison.OrdinalIgnoreCase)))
                { int.TryParse(mg.Groups[1].Value, out sig); continue; }
                var mc = Regex.Match(line, @"(?:Channel|Канал)\s*:\s*(\d+)", RegexOptions.IgnoreCase);
                if (mc.Success && int.TryParse(mc.Groups[1].Value, out int ch))
                {
                    string band = ch <= 14 ? "2.4 GHz" : "5 GHz";
                    list.Add(new WifiChannelInfo(string.IsNullOrEmpty(ssid) ? "(Hidden)" : ssid, bssid, sig, ch, band));
                }
            }
        }
        catch { }

        // 2.4 GHz da eng kam band non-overlapping kanal (1, 6, 11)
        int[] best24 = { 1, 6, 11 };
        int rec = best24.OrderBy(c => list.Count(n => Math.Abs(n.Channel - c) <= 2)).First();
        return new WifiScanSummary(curSsid, curCh, $"Ch {rec} (2.4 GHz)", list);
    }

    private static (string LocalIp, string GatewayIp, string LocalMac) GetPrimaryLanInfo()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var ipProps = ni.GetIPProperties();
            var gw = ipProps.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
            var ipv4 = ipProps.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
            if (!string.IsNullOrEmpty(gw) && !string.IsNullOrEmpty(ipv4))
            {
                string mac = NormalizeMac(BitConverter.ToString(ni.GetPhysicalAddress().GetAddressBytes()));
                return (ipv4, gw, mac);
            }
        }
        return ("", "", "");
    }

    private static List<LanDeviceInfo> ParseArpTable(string localIp, string gatewayIp, string localMac)
    {
        var map = new Dictionary<string, LanDeviceInfo>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(localIp))
        {
            map[localIp] = new LanDeviceInfo
            {
                Ip = localIp,
                Mac = localMac,
                Hostname = Environment.MachineName,
                Vendor = "This PC",
                IsSelf = true,
                Trusted = true,
                PingMs = 0
            };
        }

        string arpOut = RunProcess("arp", "-a");
        foreach (string line in arpOut.Split('\n'))
        {
            var m = Regex.Match(line, @"(\d+\.\d+\.\d+\.\d+)\s+([0-9a-fA-F]{2}(?:-[0-9a-fA-F]{2}){5})");
            if (!m.Success) continue;
            string ip = m.Groups[1].Value;
            string mac = NormalizeMac(m.Groups[2].Value);
            if (mac is "FF:FF:FF:FF:FF:FF" or "00:00:00:00:00:00") continue;
            if (ip.StartsWith("224.") || ip.StartsWith("239.") || ip.EndsWith(".255")) continue;
            if (map.ContainsKey(ip)) continue;

            bool isGw = string.Equals(ip, gatewayIp, StringComparison.Ordinal);
            map[ip] = new LanDeviceInfo
            {
                Ip = ip,
                Mac = mac,
                Vendor = isGw ? $"Router ({LookupVendor(mac)})" : LookupVendor(mac),
                IsGateway = isGw,
                Trusted = isGw
            };
        }
        return map.Values.ToList();
    }

    private static string RunProcess(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            });
            if (p == null) return "";
            string s = p.StandardOutput.ReadToEnd();
            p.WaitForExit(4000);
            return s;
        }
        catch { return ""; }
    }
}

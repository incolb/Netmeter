using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace TrafficMonitor.Services.Net;

public sealed record LocalNetInfo(string? Ip, string? Interface, string? Gateway, string? Kind);

public sealed record GlobalIpInfo(string Ip, string? Country, string? City, string? Isp, double? Lat = null, double? Lon = null);

/// <summary>Mahalliy (LAN) va tashqi (global) IP manzil ma'lumotlari.</summary>
public static class NetInfo
{
    public static bool IsLanOrLoopback(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return true;
        if (!IPAddress.TryParse(ip, out var addr)) return false;
        if (IPAddress.IsLoopback(addr)) return true;

        if (addr.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = addr.GetAddressBytes();
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            if (b[0] == 169 && b[1] == 254) return true; // link-local
            if (b[0] == 127) return true;
            return false;
        }
        if (addr.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (addr.IsIPv6LinkLocal || addr.IsIPv6SiteLocal || addr.IsIPv6UniqueLocal) return true;
            byte[] b = addr.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true; // fc00::/7 ULA
        }
        return false;
    }

    /// <summary>Standart shlyuzi bor faol IPv4 interfeys (odatda Wi-Fi yoki Ethernet).</summary>
    public static LocalNetInfo GetLocal()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var props = ni.GetIPProperties();
                var gw = props.GatewayAddresses.FirstOrDefault(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                var ip = props.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
                if (gw == null || ip == null) continue;

                string kind = ni.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet => "Ethernet",
                    _ => ni.NetworkInterfaceType.ToString()
                };
                return new LocalNetInfo(ip.Address.ToString(), ni.Name, gw.Address.ToString(), kind);
            }
        }
        catch (NetworkInformationException) { }
        return new LocalNetInfo(null, null, null, null);
    }

    /// <summary>ipwho.is javobini o'qiydi: {"success":true,"ip":"..","country":"..","city":"..","connection":{"isp":".."}}.</summary>
    public static GlobalIpInfo? ParseIpWho(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False) return null;
            if (!root.TryGetProperty("ip", out var ipEl) || ipEl.ValueKind != JsonValueKind.String) return null;

            string? Str(JsonElement e, string name) =>
                e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            string? isp = null;
            if (root.TryGetProperty("connection", out var conn) && conn.ValueKind == JsonValueKind.Object)
                isp = Str(conn, "isp");
            double? Num(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
            return new GlobalIpInfo(ipEl.GetString()!, Str(root, "country"), Str(root, "city"), isp, Num("latitude"), Num("longitude"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Istalgan ochiq IP manzilning joylashuvi (ipwho.is/{ip}): ping tafsilotlaridagi mamlakat va masofa uchun.</summary>
    public static async Task<GlobalIpInfo?> LookupAsync(HttpClient http, string ip, CancellationToken ct)
    {
        if (!IPAddress.TryParse(ip, out _)) return null;
        try
        {
            string json = await http.GetStringAsync("https://ipwho.is/" + Uri.EscapeDataString(ip), ct).ConfigureAwait(false);
            return ParseIpWho(json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Ikki nuqta orasidagi taxminiy masofa (kilometr), katta aylana bo'ylab (haversine).</summary>
    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371.0;
        static double Rad(double d) => d * Math.PI / 180.0;
        double dLat = Rad(lat2 - lat1), dLon = Rad(lon2 - lon1);
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>Tashqi IP: avval ipwho.is (mamlakat va provayder bilan), bo'lmasa ipify (faqat IP).</summary>
    public static async Task<GlobalIpInfo?> GetGlobalAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            string json = await http.GetStringAsync("https://ipwho.is/", ct).ConfigureAwait(false);
            var info = ParseIpWho(json);
            if (info != null) return info;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException) { }

        try
        {
            string ip = (await http.GetStringAsync("https://api.ipify.org", ct).ConfigureAwait(false)).Trim();
            return IPAddress.TryParse(ip, out _) ? new GlobalIpInfo(ip, null, null, null) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
    }
}

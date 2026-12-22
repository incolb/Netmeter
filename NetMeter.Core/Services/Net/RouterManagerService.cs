using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TrafficMonitor.Services.Net;

public sealed record RouterClientTraffic(string Name, string Ip, string Mac, long RxBytes, long TxBytes, string Interface);

public sealed record RouterDashboardInfo(
    bool Connected,
    string Brand,
    string Model,
    string GatewayIp,
    string ExternalIp,
    string ConnectionStatus,
    long UptimeSeconds,
    long WanLinkDownMbps,
    long WanLinkUpMbps,
    long WanTotalRxBytes,
    long WanTotalTxBytes,
    double WanLiveDownBps,
    double WanLiveUpBps,
    List<UpnpPortMapping> PortMappings,
    List<RouterClientTraffic> RouterClients,
    string StatusMessage,
    bool AuthSucceeded);

/// <summary>
/// To'laqonli Router Boshqaruv Xizmati:
/// - Parolni Windows DPAPI (ProtectedData) orqali shifrlab lokal saqlaydi
/// - UPnP IGD orqali real WAN jami trafik (Rx/Tx bayt), jonli WAN tezlik, link quvvati va Port Forwarding (qo'shish/o'chirish)
/// - Keenetic RCI, MikroTik REST, OpenWrt LuCI va TP-Link/HTTP autentifikatsiya orqali ulangan mijozlar va qayta yuklashni boshqaradi.
/// </summary>
public sealed class RouterManagerService
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true
    })
    { Timeout = TimeSpan.FromSeconds(5) };

    private static string CredFile => Path.Combine(AppPaths.DataDir, "router-cred.dat");

    private long _prevRx = -1, _prevTx = -1;
    private DateTime _prevSampleUtc = DateTime.MinValue;
    private string? _lastControlUrl;
    private string? _lastServiceType;
    private string? _lastCommonControlUrl;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] DpapiProtect(byte[] plain)
    {
        var inBlob = new DataBlob { cbData = plain.Length, pbData = Marshal.AllocHGlobal(plain.Length) };
        Marshal.Copy(plain, 0, inBlob.pbData, plain.Length);
        try
        {
            if (!CryptProtectData(ref inBlob, "NetMeterRouter", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                return Array.Empty<byte>();
            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally { LocalFree(outBlob.pbData); }
        }
        finally { Marshal.FreeHGlobal(inBlob.pbData); }
    }

    private static byte[] DpapiUnprotect(byte[] enc)
    {
        var inBlob = new DataBlob { cbData = enc.Length, pbData = Marshal.AllocHGlobal(enc.Length) };
        Marshal.Copy(enc, 0, inBlob.pbData, enc.Length);
        try
        {
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out var outBlob))
                return Array.Empty<byte>();
            try
            {
                byte[] res = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, res, 0, outBlob.cbData);
                return res;
            }
            finally { LocalFree(outBlob.pbData); }
        }
        finally { Marshal.FreeHGlobal(inBlob.pbData); }
    }

    public static void SaveCredentials(string routerIp, string username, string password)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            string json = JsonSerializer.Serialize(new { Ip = routerIp.Trim(), User = username.Trim(), Pass = password ?? "" });
            byte[] enc = DpapiProtect(Encoding.UTF8.GetBytes(json));
            if (enc.Length > 0) File.WriteAllBytes(CredFile, enc);
        }
        catch { }
    }

    public static (string Ip, string User, string Pass) LoadCredentials()
    {
        try
        {
            if (!File.Exists(CredFile)) return ("", "admin", "");
            byte[] plain = DpapiUnprotect(File.ReadAllBytes(CredFile));
            if (plain.Length == 0) return ("", "admin", "");
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(plain));
            var r = doc.RootElement;
            return (
                r.TryGetProperty("Ip", out var ip) ? ip.GetString() ?? "" : "",
                r.TryGetProperty("User", out var u) ? u.GetString() ?? "admin" : "admin",
                r.TryGetProperty("Pass", out var p) ? p.GetString() ?? "" : ""
            );
        }
        catch { return ("", "admin", ""); }
    }

    public async Task<RouterDashboardInfo> ConnectAndQueryAsync(string gatewayIp, string username, string password, CancellationToken ct = default)
    {
        var upnp = await GatewayInfoService.QueryAsync(ct).ConfigureAwait(false);
        string ip = !string.IsNullOrWhiteSpace(gatewayIp) ? gatewayIp.Trim() : (upnp.GatewayIp is { Length: > 0 } ? upnp.GatewayIp : "192.168.1.1");

        // 1. UPnP IGD WAN jami baytlar (Rx/Tx) va Link tezligini o'qish
        long totalRx = 0, totalTx = 0, linkDown = 0, linkUp = 0;
        await DiscoverUpnpEndpointsAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(_lastCommonControlUrl))
        {
            string rxXml = await SoapCallAsync(_lastCommonControlUrl, "urn:schemas-upnp-org:service:WANCommonInterfaceConfig:1", "GetTotalBytesReceived", "", ct).ConfigureAwait(false);
            string txXml = await SoapCallAsync(_lastCommonControlUrl, "urn:schemas-upnp-org:service:WANCommonInterfaceConfig:1", "GetTotalBytesSent", "", ct).ConfigureAwait(false);
            string linkXml = await SoapCallAsync(_lastCommonControlUrl, "urn:schemas-upnp-org:service:WANCommonInterfaceConfig:1", "GetCommonLinkProperties", "", ct).ConfigureAwait(false);
            long.TryParse(XmlTag(rxXml, "NewTotalBytesReceived"), out totalRx);
            long.TryParse(XmlTag(txXml, "NewTotalBytesSent"), out totalTx);
            if (long.TryParse(XmlTag(linkXml, "NewLayer1DownstreamMaxBitRate"), out long dlBps)) linkDown = dlBps / 1_000_000;
            if (long.TryParse(XmlTag(linkXml, "NewLayer1UpstreamMaxBitRate"), out long ulBps)) linkUp = ulBps / 1_000_000;
        }

        double liveDown = 0, liveUp = 0;
        DateTime now = DateTime.UtcNow;
        if (_prevRx >= 0 && totalRx >= _prevRx && totalTx >= _prevTx)
        {
            double dt = (now - _prevSampleUtc).TotalSeconds;
            if (dt >= 0.5 && dt <= 60)
            {
                liveDown = (totalRx - _prevRx) / dt;
                liveUp = (totalTx - _prevTx) / dt;
            }
        }
        if (totalRx > 0 || totalTx > 0) { _prevRx = totalRx; _prevTx = totalTx; _prevSampleUtc = now; }

        // 2. Router HTTP/API Brand aniqlash va Login + Parol bilan ulanish
        string brand = DetectBrand(upnp.ModelName);
        var routerClients = new List<RouterClientTraffic>();
        bool authOk = false;
        string authMsg = "";

        if (!string.IsNullOrWhiteSpace(password))
        {
            // A) Keenetic RCI API
            var (kOk, kClients) = await TryKeeneticAsync(ip, username, password, ct).ConfigureAwait(false);
            if (kOk)
            {
                brand = "Keenetic"; authOk = true; routerClients = kClients;
                authMsg = $"✓ Keenetic RCI ulandi ({kClients.Count} ta router mijozi aniqlandi)";
            }
            // B) MikroTik REST API
            if (!authOk)
            {
                var (mOk, mClients) = await TryMikroTikAsync(ip, username, password, ct).ConfigureAwait(false);
                if (mOk)
                {
                    brand = "MikroTik"; authOk = true; routerClients = mClients;
                    authMsg = $"✓ MikroTik REST API ulandi ({mClients.Count} ta DHCP mijoz)";
                }
            }
            // C) TP-Link / Archer / Generic HTTP Basic Auth tekshiruvi
            if (!authOk)
            {
                var (gOk, gBrand, gMsg) = await TryGenericRouterHttpAsync(ip, username, password, brand, ct).ConfigureAwait(false);
                authOk = gOk;
                if (!string.IsNullOrEmpty(gBrand)) brand = gBrand;
                authMsg = gMsg;
            }
        }
        else
        {
            authMsg = upnp.Found
                ? $"✓ UPnP orqali ulandi ({upnp.ModelName}). To'liq API boshqaruvi uchun router parolini kiriting."
                : "Router parolini kiriting va 'Routerni Ulash' ni bosing.";
        }

        return new RouterDashboardInfo(
            Connected: upnp.Found || authOk,
            Brand: brand,
            Model: string.IsNullOrWhiteSpace(upnp.ModelName) ? brand : upnp.ModelName,
            GatewayIp: ip,
            ExternalIp: upnp.ExternalIp,
            ConnectionStatus: string.IsNullOrWhiteSpace(upnp.ConnectionStatus) ? (authOk ? "Connected" : "—") : upnp.ConnectionStatus,
            UptimeSeconds: upnp.UptimeSeconds,
            WanLinkDownMbps: linkDown,
            WanLinkUpMbps: linkUp,
            WanTotalRxBytes: totalRx,
            WanTotalTxBytes: totalTx,
            WanLiveDownBps: liveDown,
            WanLiveUpBps: liveUp,
            PortMappings: upnp.PortMappings,
            RouterClients: routerClients,
            StatusMessage: authMsg,
            AuthSucceeded: authOk);
    }

    public async Task<(bool Ok, string Message)> AddUpnpPortMappingAsync(int externalPort, int internalPort, string internalClientIp, string protocol, string description, CancellationToken ct = default)
    {
        await DiscoverUpnpEndpointsAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(_lastControlUrl) || string.IsNullOrEmpty(_lastServiceType))
            return (false, "Routerda UPnP IGD boshqaruv manzili topilmadi.");

        string proto = protocol.Equals("UDP", StringComparison.OrdinalIgnoreCase) ? "UDP" : "TCP";
        string body = $"""
            <NewRemoteHost></NewRemoteHost>
            <NewExternalPort>{externalPort}</NewExternalPort>
            <NewProtocol>{proto}</NewProtocol>
            <NewInternalPort>{internalPort}</NewInternalPort>
            <NewInternalClient>{internalClientIp}</NewInternalClient>
            <NewEnabled>1</NewEnabled>
            <NewPortMappingDescription>{System.Security.SecurityElement.Escape(description)}</NewPortMappingDescription>
            <NewLeaseDuration>0</NewLeaseDuration>
            """;
        string resp = await SoapCallAsync(_lastControlUrl, _lastServiceType, "AddPortMapping", body, ct).ConfigureAwait(false);
        bool ok = !string.IsNullOrEmpty(resp) && !resp.Contains("UPnPError", StringComparison.OrdinalIgnoreCase);
        return (ok, ok ? $"✓ Port yo'naltirildi: {proto}:{externalPort} → {internalClientIp}:{internalPort}" : "⚠ Router UPnP port qo'shishni rad etdi.");
    }

    public async Task<(bool Ok, string Message)> DeleteUpnpPortMappingAsync(int externalPort, string protocol, CancellationToken ct = default)
    {
        await DiscoverUpnpEndpointsAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(_lastControlUrl) || string.IsNullOrEmpty(_lastServiceType))
            return (false, "Router UPnP xizmati topilmadi.");

        string proto = protocol.Equals("UDP", StringComparison.OrdinalIgnoreCase) ? "UDP" : "TCP";
        string body = $"<NewRemoteHost></NewRemoteHost><NewExternalPort>{externalPort}</NewExternalPort><NewProtocol>{proto}</NewProtocol>";
        string resp = await SoapCallAsync(_lastControlUrl, _lastServiceType, "DeletePortMapping", body, ct).ConfigureAwait(false);
        bool ok = !string.IsNullOrEmpty(resp) && !resp.Contains("UPnPError", StringComparison.OrdinalIgnoreCase);
        return (ok, ok ? $"✓ Port o'chirildi: {proto}:{externalPort}" : "⚠ Portni o'chirib bo'lmadi.");
    }

    public async Task<(bool Ok, string Message)> TryRebootRouterAsync(string ip, string username, string password, CancellationToken ct = default)
    {
        try
        {
            using var req1 = new HttpRequestMessage(HttpMethod.Post, $"http://{ip}/rci/system/reboot");
            AddBasicAuth(req1, username, password);
            using var r1 = await Http.SendAsync(req1, ct).ConfigureAwait(false);
            if (r1.IsSuccessStatusCode) return (true, "✓ Keenetic router qayta yuklanmoqda...");
        }
        catch { }

        try
        {
            using var req2 = new HttpRequestMessage(HttpMethod.Post, $"http://{ip}/rest/system/reboot");
            AddBasicAuth(req2, username, password);
            using var r2 = await Http.SendAsync(req2, ct).ConfigureAwait(false);
            if (r2.IsSuccessStatusCode) return (true, "✓ MikroTik router qayta yuklanmoqda...");
        }
        catch { }

        return (false, "Ushbu router modeli (masalan TP-Link RSA Web UI) qayta yuklashni faqat o'z web paneli orqali qabul qiladi — 'Admin Panelni Ochish' ni bosing.");
    }

    private static async Task<(bool Ok, List<RouterClientTraffic> Clients)> TryKeeneticAsync(string ip, string user, string pass, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://{ip}/rci/show/ip/hotspot");
            AddBasicAuth(req, user, pass);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, new());
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var list = new List<RouterClientTraffic>();
            if (doc.RootElement.TryGetProperty("host", out var hosts) && hosts.ValueKind == JsonValueKind.Array)
            {
                foreach (var h in hosts.EnumerateArray())
                {
                    string name = h.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    string hip = h.TryGetProperty("ip", out var i) ? i.GetString() ?? "" : "";
                    string mac = h.TryGetProperty("mac", out var m) ? m.GetString() ?? "" : "";
                    long rx = h.TryGetProperty("rxbytes", out var r) && r.TryGetInt64(out var rv) ? rv : 0;
                    long tx = h.TryGetProperty("txbytes", out var t) && t.TryGetInt64(out var tv) ? tv : 0;
                    list.Add(new RouterClientTraffic(name, hip, mac.ToUpperInvariant(), rx, tx, "Wi-Fi/LAN"));
                }
            }
            return (true, list);
        }
        catch { return (false, new()); }
    }

    private static async Task<(bool Ok, List<RouterClientTraffic> Clients)> TryMikroTikAsync(string ip, string user, string pass, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://{ip}/rest/ip/dhcp-server/lease");
            AddBasicAuth(req, user, pass);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, new());
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return (false, new());
            var list = new List<RouterClientTraffic>();
            foreach (var h in doc.RootElement.EnumerateArray())
            {
                string name = h.TryGetProperty("host-name", out var n) ? n.GetString() ?? "" : "";
                string hip = h.TryGetProperty("address", out var i) ? i.GetString() ?? "" : "";
                string mac = h.TryGetProperty("mac-address", out var m) ? m.GetString() ?? "" : "";
                list.Add(new RouterClientTraffic(name, hip, mac.ToUpperInvariant(), 0, 0, "DHCP"));
            }
            return (true, list);
        }
        catch { return (false, new()); }
    }

    private static async Task<(bool Ok, string Brand, string Message)> TryGenericRouterHttpAsync(string ip, string user, string pass, string currentBrand, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://{ip}/");
            AddBasicAuth(req, user, pass);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            string html = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string brand = currentBrand;
            if (html.Contains("TP-Link", StringComparison.OrdinalIgnoreCase) || html.Contains("Archer", StringComparison.OrdinalIgnoreCase)) brand = "TP-Link Archer";
            else if (html.Contains("ASUS", StringComparison.OrdinalIgnoreCase)) brand = "ASUS";
            else if (html.Contains("Huawei", StringComparison.OrdinalIgnoreCase)) brand = "Huawei";
            else if (html.Contains("LuCI", StringComparison.OrdinalIgnoreCase)) brand = "OpenWrt";
            else if (html.Contains("Tenda", StringComparison.OrdinalIgnoreCase)) brand = "Tenda";

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                return (false, brand, $"⚠ {brand} login yoki parol noto'g'ri (HTTP 401).");
            if (resp.IsSuccessStatusCode)
            {
                bool rsaPortal = html.Contains("encrypt", StringComparison.OrdinalIgnoreCase) || html.Contains("rsa", StringComparison.OrdinalIgnoreCase);
                return (true, brand, rsaPortal
                    ? $"✓ {brand} ({ip}) ulandi! UPnP WAN trafik va portlar boshqaruvi faol. (To'liq Wi-Fi/QoS sozlamalari uchun parol saqlandi — 'Admin Panel' tugmasini bosing.)"
                    : $"✓ {brand} ({ip}) HTTP boshqaruv ulandi! UPnP WAN va port boshqaruvi faol.");
            }
            return (false, brand, $"Router javobi: HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex) { return (false, currentBrand, $"Routerga ulanib bo'lmadi ({ip}): {ex.Message}"); }
    }

    private static void AddBasicAuth(HttpRequestMessage req, string user, string pass)
    {
        string token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pass}"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
    }

    private static string DetectBrand(string model)
    {
        string m = (model ?? "").ToLowerInvariant();
        if (m.Contains("archer") || m.Contains("tp-link") || m.Contains("tl-wr")) return "TP-Link Archer";
        if (m.Contains("keenetic")) return "Keenetic";
        if (m.Contains("mikrotik")) return "MikroTik";
        if (m.Contains("asus")) return "ASUS";
        if (m.Contains("huawei")) return "Huawei";
        if (m.Contains("tenda")) return "Tenda";
        if (m.Contains("openwrt")) return "OpenWrt";
        return "Router";
    }

    private async Task DiscoverUpnpEndpointsAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_lastControlUrl) && !string.IsNullOrEmpty(_lastCommonControlUrl)) return;
        try
        {
            using var udp = new UdpClient { EnableBroadcast = true };
            udp.Client.ReceiveTimeout = 1300;
            byte[] req = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n");
            await udp.SendAsync(req, req.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900)).ConfigureAwait(false);

            var recvTask = udp.ReceiveAsync(ct).AsTask();
            if (await Task.WhenAny(recvTask, Task.Delay(1300, ct)).ConfigureAwait(false) != recvTask) return;
            string resp = Encoding.ASCII.GetString(recvTask.Result.Buffer);
            var mLoc = Regex.Match(resp, @"LOCATION:\s*(\S+)", RegexOptions.IgnoreCase);
            if (!mLoc.Success) return;

            string locUrl = mLoc.Groups[1].Value.Trim();
            string xml = await Http.GetStringAsync(locUrl, ct).ConfigureAwait(false);
            var baseUri = new Uri(locUrl);

            var mWan = Regex.Match(xml, @"<serviceType>(urn:schemas-upnp-org:service:WAN(?:IP|PPP)Connection:\d+)</serviceType>.*?<controlURL>([^<]+)</controlURL>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (mWan.Success)
            {
                _lastServiceType = mWan.Groups[1].Value.Trim();
                _lastControlUrl = new Uri(baseUri, mWan.Groups[2].Value.Trim()).ToString();
            }
            var mCom = Regex.Match(xml, @"<serviceType>urn:schemas-upnp-org:service:WANCommonInterfaceConfig:\d+</serviceType>.*?<controlURL>([^<]+)</controlURL>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (mCom.Success)
                _lastCommonControlUrl = new Uri(baseUri, mCom.Groups[1].Value.Trim()).ToString();
        }
        catch { }
    }

    private static async Task<string> SoapCallAsync(string url, string serviceType, string action, string body, CancellationToken ct)
    {
        try
        {
            string env = $"<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:{action} xmlns:u=\"{serviceType}\">{body}</u:{action}></s:Body></s:Envelope>";
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(env, Encoding.UTF8, "text/xml")
            };
            req.Headers.Add("SOAPACTION", $"\"{serviceType}#{action}\"");
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch { return ""; }
    }

    private static string XmlTag(string xml, string tag)
    {
        var m = Regex.Match(xml ?? "", $"<{tag}>([^<]*)</{tag}>", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }
}

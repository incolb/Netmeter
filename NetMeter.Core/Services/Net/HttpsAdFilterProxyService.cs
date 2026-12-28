using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TrafficMonitor.Services.Net;

public sealed record HttpsProxyStatus(
    bool Running,
    int Port,
    bool CertInstalled,
    string CertThumbprint,
    long RequestsInspected,
    long AdsBlocked,
    long VideoAdsStripped,
    long HtmlInjected,
    long BypassedTunnels,
    string LastError);

/// <summary>
/// HTTPS / HTTP kontent darajasidagi reklama tozalagich (YouTube JSON, HLS .m3u8, DASH .mpd, VAST/IMA, HTML Cosmetic).
/// Lokal HTTPS Proxy va unit testlar tomonidan ishlatiladi.
/// </summary>
public static partial class AdContentFilter
{
    private const string EmptyVastXml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><VAST version=\"3.0\"></VAST>";

    private const string InjectedCosmeticStyle =
        "<style data-nm-shield=\"1\">" +
        "ins.adsbygoogle,[id^=\"google_ads_\"],[id^=\"div-gpt-ad\"],[id*=\"yandex_rtb\"],[class*=\"yandex_rtb\"]," +
        "[id*=\"adfox_\"],[class*=\"adfox\"],[id*=\"mgid_\"],[class*=\"mgid\"],.AdvBanner,.serp-adv,.direct-banner," +
        ".yap-layout,.ya-partner,yatag,[data-fast-name=\"direct\"],.ima-ad-container,#ima-ad-container," +
        "ytd-ad-slot-renderer,ytd-in-feed-ad-layout-renderer,ytd-promoted-sparkles-web-renderer," +
        "ytd-banner-promo-renderer,ytd-enforcement-message-view-model,#masthead-ad,#player-ads,.ytp-ad-overlay-container" +
        "{display:none!important;visibility:hidden!important;height:0!important;pointer-events:none!important;}</style>";

    // Bank, to'lov, davlat xizmatlari, login, email va cert-pinned ilovalar HECH QACHON shifrdan ochilmaydi!
    private static readonly string[] StrictBypassSuffixes =
    {
        "gov.uz", "my.gov.uz", "soliq.uz", "lex.uz", "payme.uz", "click.uz", "uzcard.uz", "humo.uz",
        "uzum.uz", "uzum.market", "uzumbank.uz", "anorbank.uz", "tbc.uz", "tbcbank.uz", "ipakbank.uz",
        "nbu.uz", "sqb.uz", "asakabank.uz", "agrobank.uz", "hamkorbank.uz", "kapitalbank.uz", "infinbank.com",
        "paypal.com", "stripe.com", "visa.com", "mastercard.com", "wise.com", "revolut.com",
        "sberbank.ru", "tbank.ru", "tinkoff.ru", "alfabank.ru", "vtb.ru",
        "accounts.google.com", "mail.google.com", "drive.google.com", "play.google.com",
        "login.microsoftonline.com", "login.live.com", "windowsupdate.com", "update.microsoft.com",
        "appleid.apple.com", "icloud.com", "apple.com", "mzstatic.com",
        "github.com", "githubusercontent.com", "gitlab.com", "bitbucket.org",
        "telegram.org", "web.telegram.org", "whatsapp.com", "web.whatsapp.com", "discord.com",
        "openai.com", "chatgpt.com", "anthropic.com", "claude.ai",
        "steam.com", "steampowered.com", "steamcommunity.com", "autodesk.com", "adobe.com",
        "localhost", "local", "lan", "internal"
    };

    [GeneratedRegex(@"(\/vast|\/vpaid|\/vmap|preroll|pre-roll|midroll|postroll|ima3\.js|\/youtubei\/v1\/ad_break|\/pagead\/|\/get_midroll_info|\/api\/stats\/ads|\/ptracking|adtag|ad_tag|video_ad|videoad)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex VideoAdPathRx();

    [GeneratedRegex(@"(doubleclick|googlesyndication|yabs\.yandex|an\.yandex|strm-rad\.yandex|adfox|buzzoola|nativeroll|videonow|pladform|stitched[-_]?ad|ad[-_]?segment|preroll|pre-roll|midroll|\/ads\/|\/ad_|1xbet|mostbet|melbet|betwinner|promo\.ts|advert)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex HlsAdSegmentRx();

    [GeneratedRegex(@"<Period\b[^>]*\b(?:id|class)=[""'][^""']*(?:ad|preroll|midroll|vast|sponsor|bumper)[^""']*[""'][^>]*>[\s\S]*?</Period>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DashAdPeriodRx();

    /// <summary>Bank, davlat, login, to'lov va mahalliy IP manzillar uchun TLS passthrough (shifrdan ochilmaydi).</summary>
    public static bool IsBypassHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return true;
        string clean = DnsShieldEngine.NormalizeDomain(host);
        if (string.IsNullOrEmpty(clean) || !clean.Contains('.')) return true;
        if (IPAddress.TryParse(clean, out _)) return true;
        if (clean.Contains("bank", StringComparison.OrdinalIgnoreCase)
            || clean.Contains("pay", StringComparison.OrdinalIgnoreCase) && (clean.EndsWith(".uz", StringComparison.OrdinalIgnoreCase) || clean.Contains("wallet", StringComparison.OrdinalIgnoreCase))
            || clean.StartsWith("auth.", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("sso.", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("login.", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("id.", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith("mail.", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (string sfx in StrictBypassSuffixes)
        {
            if (clean.Equals(sfx, StringComparison.OrdinalIgnoreCase) ||
                clean.EndsWith("." + sfx, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool IsVideoAdEndpoint(string host, string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        return VideoAdPathRx().IsMatch(path);
    }

    public static (string ContentType, string Body) BuildSyntheticAdResponse(string path)
    {
        if (path.Contains("youtubei", StringComparison.OrdinalIgnoreCase) || path.Contains(".json", StringComparison.OrdinalIgnoreCase))
            return ("application/json; charset=utf-8", "{}");
        if (path.Contains("vast", StringComparison.OrdinalIgnoreCase) || path.Contains("vmap", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("vpaid", StringComparison.OrdinalIgnoreCase) || path.Contains("preroll", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("midroll", StringComparison.OrdinalIgnoreCase) || path.Contains("adtag", StringComparison.OrdinalIgnoreCase))
            return ("application/xml; charset=utf-8", EmptyVastXml);
        return ("text/plain; charset=utf-8", "");
    }

    /// <summary>YouTube /youtubei/v1/player va /next JSON javoblaridan adPlacements / playerAds / adSlots ni kesadi.</summary>
    public static (string Cleaned, int StrippedCount) ScrubYouTubePlayerJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (json, 0);
        if (!json.Contains("adPlacements", StringComparison.Ordinal) &&
            !json.Contains("playerAds", StringComparison.Ordinal) &&
            !json.Contains("adSlots", StringComparison.Ordinal) &&
            !json.Contains("enforcementMessageViewModel", StringComparison.Ordinal))
            return (json, 0);

        try
        {
            var root = JsonNode.Parse(json);
            if (root is not JsonObject obj) return (json, 0);
            int hits = StripYouTubeNode(obj, 0);
            return hits > 0 ? (obj.ToJsonString(), hits) : (json, 0);
        }
        catch
        {
            return (json, 0);
        }
    }

    private static int StripYouTubeNode(JsonObject obj, int depth)
    {
        if (depth > 5) return 0;
        int hits = 0;

        foreach (string key in new[] { "adPlacements", "playerAds", "adSlots" })
        {
            if (obj[key] is JsonArray arr && arr.Count > 0)
            {
                obj[key] = new JsonArray();
                hits++;
            }
        }
        if (obj.Remove("adBreakHeartbeatParams")) hits++;
        if (obj["auxiliaryUi"] is JsonObject aux &&
            aux["messageRenderers"] is JsonObject mr &&
            mr.Remove("enforcementMessageViewModel"))
            hits++;

        if (obj["playerResponse"] is JsonObject pr)
            hits += StripYouTubeNode(pr, depth + 1);

        return hits;
    }

    /// <summary>HLS (.m3u8) oqimidan #EXT-X-CUE-OUT..IN, SCTE35 / Twitch / Yandex DATERANGE va ad-CDN segmentlarini kesadi.</summary>
    public static (string Cleaned, int StrippedCount) ScrubHlsPlaylist(string m3u8)
    {
        if (string.IsNullOrEmpty(m3u8) || !m3u8.Contains("#EXTM3U", StringComparison.Ordinal))
            return (m3u8, 0);

        string[] lines = m3u8.Replace("\r\n", "\n").Split('\n');
        var outLines = new List<string>(lines.Length);
        bool inCueAd = false;
        int removed = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trim = line.Trim();

            if (trim.StartsWith("#EXT-X-CUE-OUT", StringComparison.OrdinalIgnoreCase) ||
                (trim.StartsWith("#EXT-X-DATERANGE:", StringComparison.OrdinalIgnoreCase) &&
                 (trim.Contains("SCTE35-OUT", StringComparison.OrdinalIgnoreCase) ||
                  trim.Contains("twitch-stitched-ad", StringComparison.OrdinalIgnoreCase) ||
                  trim.Contains("X-TV-AD", StringComparison.OrdinalIgnoreCase) ||
                  trim.Contains("YANDEX", StringComparison.OrdinalIgnoreCase))))
            {
                inCueAd = true;
                removed++;
                continue;
            }

            if (trim.StartsWith("#EXT-X-CUE-IN", StringComparison.OrdinalIgnoreCase))
            {
                inCueAd = false;
                continue;
            }

            if (inCueAd)
            {
                if (trim.StartsWith("#EXT-X-DISCONTINUITY", StringComparison.OrdinalIgnoreCase))
                    inCueAd = false;
                continue;
            }

            if (trim.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < lines.Length &&
                HlsAdSegmentRx().IsMatch(lines[i + 1]))
            {
                removed++;
                i++;
                continue;
            }

            if (!trim.StartsWith('#') && !string.IsNullOrEmpty(trim) && HlsAdSegmentRx().IsMatch(trim))
            {
                removed++;
                continue;
            }

            outLines.Add(line);
        }

        return removed > 0 ? (string.Join("\n", outLines), removed) : (m3u8, 0);
    }

    /// <summary>DASH (.mpd) XML manifestdan reklama Period bloklarini olib tashlaydi.</summary>
    public static (string Cleaned, int StrippedCount) ScrubDashManifest(string xml)
    {
        if (string.IsNullOrEmpty(xml) || !xml.Contains("<MPD", StringComparison.OrdinalIgnoreCase))
            return (xml, 0);

        int hits = 0;
        string cleaned = DashAdPeriodRx().Replace(xml, _ => { hits++; return ""; });
        return (cleaned, hits);
    }

    /// <summary>HTML sahifaga yengil cosmetic banner-yashiruvchi style kiritadi (desktop WebView2 / Electron ilovalar uchun ham ishlaydi).</summary>
    public static (string Result, bool Modified) InjectCosmeticCssIntoHtml(string html)
    {
        if (string.IsNullOrEmpty(html) || html.Contains("data-nm-shield", StringComparison.Ordinal))
            return (html, false);

        int idx = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
            return (html.Insert(idx, InjectedCosmeticStyle), true);

        idx = html.IndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
            return (html.Insert(idx, InjectedCosmeticStyle), true);

        return (html, false);
    }
}

/// <summary>
/// Ixtiyoriy (Opt-In) Lokal HTTPS Ad-Filter Proxy (AdGuard Desktop modeli):
/// - Faqat foydalanuvchi ruxsati bilan lokal CA sertifikat o'rnatib yoqiladi (standart holatda O'CHIQ).
/// - Bank, gov.uz, payme, click, login, github, telegram kabi saytlarni 100% passthrough qiladi (shifrdan ochmaydi).
/// - Brauzer kengaytmasisiz ham desktop/Electron/WebView2 ilovalarda reklama domenlari, YouTube JSON adPlacements,
///   HLS .m3u8 / DASH .mpd pre-roll segmentlar va HTML bannerlarni real vaqtda tozalaydi.
/// - Stop() / Dispose() da Windows tizim proxy sozlamalarini asl holatiga xavfsiz qaytaradi.
/// </summary>
public sealed class HttpsAdFilterProxyService : IDisposable
{
    public const int DefaultPort = 47880;
    private const string CaSubject = "CN=NetMeter Local Ad-Filter CA, O=NetMeter Security";
    private const int MaxInspectBodyBytes = 4 * 1024 * 1024; // 4 MB (video/download oqimlar hech qachon buferlanmaydi)

    private readonly DnsShieldEngine _shield;
    private readonly string _certsDir;
    private readonly int _requestedPort;
    private readonly SemaphoreSlim _connGate = new(96, 96);
    private readonly ConcurrentDictionary<string, X509Certificate2> _leafCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lifecycleLock = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private X509Certificate2? _rootCa;
    private string _lastError = "";
    private int _boundPort;
    private bool _systemProxyApplied;
    private int _prevProxyEnable;
    private string? _prevProxyServer;
    private string? _prevProxyOverride;

    private long _requestsInspected;
    private long _adsBlocked;
    private long _videoAdsStripped;
    private long _htmlInjected;
    private long _bypassedTunnels;

    public bool SkipSystemProxy { get; set; }
    public bool IsRunning => _listener != null && _cts != null && !_cts.IsCancellationRequested;
    public int BoundPort => _boundPort;

    public HttpsAdFilterProxyService(DnsShieldEngine shield, string? certsDir = null, int port = DefaultPort)
    {
        _shield = shield;
        _certsDir = certsDir ?? Path.Combine(AppPaths.DataDir, "certs");
        _requestedPort = port;
    }

    public HttpsProxyStatus GetStatus()
    {
        bool installed = IsRootCertificateInstalled(out string thumb);
        return new HttpsProxyStatus(
            IsRunning,
            IsRunning ? _boundPort : _requestedPort,
            installed,
            thumb,
            Interlocked.Read(ref _requestsInspected),
            Interlocked.Read(ref _adsBlocked),
            Interlocked.Read(ref _videoAdsStripped),
            Interlocked.Read(ref _htmlInjected),
            Interlocked.Read(ref _bypassedTunnels),
            _lastError);
    }

    private X509Certificate2 EnsureRootCaLoaded()
    {
        if (_rootCa != null && _rootCa.HasPrivateKey && _rootCa.NotAfter > DateTime.UtcNow.AddDays(30))
            return _rootCa;

        Directory.CreateDirectory(_certsDir);
        string pfxPath = Path.Combine(_certsDir, "netmeter-ca.pfx");
        if (File.Exists(pfxPath))
        {
            try
            {
                var loaded = new X509Certificate2(pfxPath, (string?)null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
                if (loaded.HasPrivateKey && loaded.NotAfter > DateTime.UtcNow.AddDays(30))
                {
                    _rootCa = loaded;
                    return _rootCa;
                }
                loaded.Dispose();
            }
            catch { }
        }

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(CaSubject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));

        var now = DateTimeOffset.UtcNow;
        using var created = req.CreateSelfSigned(now.AddDays(-1), now.AddYears(5));
        byte[] pfxBytes = created.Export(X509ContentType.Pfx);
        File.WriteAllBytes(pfxPath, pfxBytes);
        File.WriteAllBytes(Path.Combine(_certsDir, "netmeter-ca.cer"), created.Export(X509ContentType.Cert));

        _rootCa = new X509Certificate2(pfxBytes, (string?)null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        return _rootCa;
    }

    public bool IsRootCertificateInstalled(out string thumbprint)
    {
        thumbprint = "";
        try
        {
            using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly);
            foreach (var c in store.Certificates)
            {
                if (c.Subject.Contains("CN=NetMeter Local Ad-Filter CA", StringComparison.OrdinalIgnoreCase))
                {
                    thumbprint = c.Thumbprint ?? "";
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    public (bool Ok, string Message) InstallRootCertificate()
    {
        try
        {
            var ca = EnsureRootCaLoaded();
            using var publicOnly = new X509Certificate2(ca.Export(X509ContentType.Cert));
            using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            // Eski nusxalar bo'lsa tozalaymiz
            foreach (var old in store.Certificates.Cast<X509Certificate2>()
                .Where(c => c.Subject.Contains("CN=NetMeter Local Ad-Filter CA", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                if (!string.Equals(old.Thumbprint, publicOnly.Thumbprint, StringComparison.OrdinalIgnoreCase))
                    store.Remove(old);
            }
            if (!store.Certificates.Find(X509FindType.FindByThumbprint, publicOnly.Thumbprint, false).OfType<X509Certificate2>().Any())
                store.Add(publicOnly);
            _lastError = "";
            return (true, $"CA sertifikat o'rnatildi ({publicOnly.Thumbprint[..Math.Min(12, publicOnly.Thumbprint.Length)]}...)");
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            return (false, $"Sertifikat o'rnatish bekor qilindi yoki xato: {ex.Message}");
        }
    }

    public (bool Ok, string Message) UninstallRootCertificate()
    {
        try
        {
            Stop();
            int removed = 0;
            using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            foreach (var cert in store.Certificates.Cast<X509Certificate2>()
                .Where(c => c.Subject.Contains("CN=NetMeter Local Ad-Filter CA", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                store.Remove(cert);
                removed++;
            }
            ClearLeafCache();
            return (true, removed > 0 ? $"Sertifikat o'chirildi ({removed})" : "Sertifikat topilmadi");
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            return (false, ex.Message);
        }
    }

    public (bool Ok, string Message) Start()
    {
        lock (_lifecycleLock)
        {
            if (IsRunning) return (true, $"Proxy ishlamoqda (127.0.0.1:{_boundPort})");
            _lastError = "";

            try
            {
                EnsureRootCaLoaded();
                var listener = new TcpListener(IPAddress.Loopback, _requestedPort);
                listener.Start();
                _listener = listener;
                _boundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                _cts = new CancellationTokenSource();
                _ = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));

                if (!SkipSystemProxy)
                    ApplyWindowsSystemProxy(_boundPort);

                return (true, $"HTTPS Ad-Filter Proxy yoqildi (127.0.0.1:{_boundPort})");
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                StopInternal();
                return (false, ex.Message);
            }
        }
    }

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            StopInternal();
        }
    }

    private void StopInternal()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        if (_systemProxyApplied)
            RestoreWindowsSystemProxy();
    }

    private X509Certificate2 GetOrCreateLeafCert(string host)
    {
        if (_leafCache.TryGetValue(host, out var cached)) return cached;
        if (_leafCache.Count >= 256) ClearLeafCache();

        var ca = EnsureRootCaLoaded();
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={host}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(host);
        req.CertificateExtensions.Add(san.Build());

        Span<byte> serial = stackalloc byte[16];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;

        var now = DateTimeOffset.UtcNow;
        using var signed = req.Create(ca, now.AddHours(-2), now.AddDays(90), serial);
        using var withKey = signed.CopyWithPrivateKey(rsa);
        // Windows SChannel private keyni to'g'ridan-to'g'ri o'qiy olishi uchun PFX dan qayta yuklaymiz
        var ready = new X509Certificate2(withKey.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
        _leafCache[host] = ready;
        return ready;
    }

    private void ClearLeafCache()
    {
        foreach (var kv in _leafCache)
        {
            if (_leafCache.TryRemove(kv.Key, out var c))
            {
                try { c.Dispose(); } catch { }
            }
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.NoDelay = true;
                _ = HandleClientAsync(client, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { await Task.Delay(50, ct).ConfigureAwait(false); }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        if (!await _connGate.WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false))
        {
            client.Dispose();
            return;
        }

        using (client)
        {
            try
            {
                using var clientStream = client.GetStream();
                var reqHead = await ReadHttpHeadAsync(clientStream, ct).ConfigureAwait(false);
                if (reqHead == null) return;

                string[] parts = reqHead.StartLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return;
                string method = parts[0].ToUpperInvariant();
                string target = parts[1];

                if (method == "CONNECT")
                {
                    await HandleConnectAsync(clientStream, target, ct).ConfigureAwait(false);
                }
                else
                {
                    await HandlePlainHttpAsync(clientStream, reqHead, method, target, ct).ConfigureAwait(false);
                }
            }
            catch { }
            finally
            {
                _connGate.Release();
            }
        }
    }

    private async Task HandleConnectAsync(NetworkStream clientStream, string target, CancellationToken ct)
    {
        string host = target;
        int port = 443;
        int colon = target.LastIndexOf(':');
        if (colon > 0 && int.TryParse(target[(colon + 1)..], out int parsedPort))
        {
            host = target[..colon];
            port = parsedPort;
        }
        host = host.Trim('[', ']');
        Interlocked.Increment(ref _requestsInspected);

        // 1) Domen darajasida 0ms bloklash (reklama / qimor / zararli domenlar)
        var domDec = _shield.Evaluate(host, "HTTPS-Proxy", "CONNECT", "Proxy-TLS");
        if (domDec.Blocked)
        {
            Interlocked.Increment(ref _adsBlocked);
            await WriteRawAsync(clientStream, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct).ConfigureAwait(false);
            return;
        }

        // 2) Bank, davlat, login, to'lov yoki CA o'rnatilmagan bo'lsa -> 100% TLS passthrough (shifrdan ochilmaydi!)
        bool canMitm = port == 443 && !AdContentFilter.IsBypassHost(host) && (SkipSystemProxy || IsRootCertificateInstalled(out _));
        if (!canMitm)
        {
            Interlocked.Increment(ref _bypassedTunnels);
            await RelayRawTunnelAsync(clientStream, host, port, ct).ConfigureAwait(false);
            return;
        }

        // 3) Reklama tozalash uchun HTTPS MITM (HTTP/1.1 ALPN)
        await WriteRawAsync(clientStream, "HTTP/1.1 200 Connection Established\r\n\r\n", ct).ConfigureAwait(false);

        using var upstreamTcp = new TcpClient { NoDelay = true };
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connCts.CancelAfter(TimeSpan.FromSeconds(10));
        await upstreamTcp.ConnectAsync(host, port, connCts.Token).ConfigureAwait(false);

        using var clientSsl = new SslStream(clientStream, leaveInnerStreamOpen: true);
        var leafCert = GetOrCreateLeafCert(host);
        await clientSsl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = leafCert,
            ClientCertificateRequired = false,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 }
        }, connCts.Token).ConfigureAwait(false);

        using var upSsl = new SslStream(upstreamTcp.GetStream(), leaveInnerStreamOpen: false);
        await upSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http11 }
        }, connCts.Token).ConfigureAwait(false);

        // Keep-alive HTTP/1.1 so'rovlarni bitta TLS kanal ichida qayta ishlash
        for (int reqIdx = 0; reqIdx < 64 && !ct.IsCancellationRequested; reqIdx++)
        {
            var req = await ReadHttpHeadAsync(clientSsl, ct).ConfigureAwait(false);
            if (req == null) break;
            bool keepAlive = await ProxySingleHttpExchangeAsync(clientSsl, upSsl, host, req, ct).ConfigureAwait(false);
            if (!keepAlive) break;
        }
    }

    private async Task HandlePlainHttpAsync(NetworkStream clientStream, HttpHead req, string method, string target, CancellationToken ct)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri))
        {
            string hostHdr = req.GetHeader("Host") ?? "";
            if (!Uri.TryCreate($"http://{hostHdr}{target}", UriKind.Absolute, out uri)) return;
        }

        string host = uri.Host;
        int port = uri.IsDefaultPort ? 80 : uri.Port;
        string relPath = uri.PathAndQuery;
        Interlocked.Increment(ref _requestsInspected);

        var urlDec = _shield.EvaluateUrl(host, relPath, "HTTP-Proxy");
        if (urlDec.Blocked || AdContentFilter.IsVideoAdEndpoint(host, relPath))
        {
            Interlocked.Increment(ref _adsBlocked);
            var (ctType, body) = AdContentFilter.BuildSyntheticAdResponse(relPath);
            await WriteSyntheticResponseAsync(clientStream, ctType, body, keepAlive: false, ct).ConfigureAwait(false);
            return;
        }

        using var upTcp = new TcpClient { NoDelay = true };
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connCts.CancelAfter(TimeSpan.FromSeconds(10));
        await upTcp.ConnectAsync(host, port, connCts.Token).ConfigureAwait(false);
        using var upStream = upTcp.GetStream();

        var rewrittenReq = new HttpHead($"{method} {relPath} HTTP/1.1", req.Headers, req.ExtraBytes);
        await ProxySingleHttpExchangeAsync(clientStream, upStream, host, rewrittenReq, ct).ConfigureAwait(false);
    }

    private async Task<bool> ProxySingleHttpExchangeAsync(Stream clientStream, Stream upStream, string host, HttpHead req, CancellationToken ct)
    {
        string[] parts = req.StartLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string method = parts.Length > 0 ? parts[0].ToUpperInvariant() : "GET";
        string path = parts.Length > 1 ? parts[1] : "/";
        Interlocked.Increment(ref _requestsInspected);

        // Request tanasini o'qib olamiz (POST/PUT bo'lsa)
        byte[] reqBody = await ReadRequestBodyAsync(clientStream, req, ct).ConfigureAwait(false);

        // 1) URL/Video-Ad darajasida 0ms bloklash (VAST, VPAID, YouTube ad_break, /ads/, /preroll...)
        var urlDec = _shield.EvaluateUrl(host, path, "HTTPS-Proxy");
        if (urlDec.Blocked || AdContentFilter.IsVideoAdEndpoint(host, path))
        {
            Interlocked.Increment(ref _adsBlocked);
            if (AdContentFilter.IsVideoAdEndpoint(host, path))
                Interlocked.Increment(ref _videoAdsStripped);

            var (ctType, body) = AdContentFilter.BuildSyntheticAdResponse(path);
            await WriteSyntheticResponseAsync(clientStream, ctType, body, keepAlive: true, ct).ConfigureAwait(false);
            return true;
        }

        // 2) Upstream ga HTTP/1.1 so'rovni yuborish
        var sb = new StringBuilder();
        sb.Append(req.StartLine).Append("\r\n");
        foreach (var h in req.Headers)
        {
            if (h.Key.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase)) continue;
            if (h.Key.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                // gzip/deflate ni qo'llab-quvvatlaymiz (zstd kabi qo'shimcha dekoder talab qilmaydi)
                sb.Append("Accept-Encoding: gzip, deflate\r\n");
                continue;
            }
            sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
        }
        sb.Append("\r\n");
        byte[] headBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await upStream.WriteAsync(headBytes, ct).ConfigureAwait(false);
        if (reqBody.Length > 0)
            await upStream.WriteAsync(reqBody, ct).ConfigureAwait(false);
        await upStream.FlushAsync(ct).ConfigureAwait(false);

        // 3) Upstream javob sarlavhasini o'qish
        var resp = await ReadHttpHeadAsync(upStream, ct).ConfigureAwait(false);
        if (resp == null) return false;

        string contentType = (resp.GetHeader("Content-Type") ?? "").ToLowerInvariant();
        string contentEnc = (resp.GetHeader("Content-Encoding") ?? "").ToLowerInvariant();
        long contentLen = long.TryParse(resp.GetHeader("Content-Length"), out long cl) ? cl : -1;
        bool isChunked = (resp.GetHeader("Transfer-Encoding") ?? "").Contains("chunked", StringComparison.OrdinalIgnoreCase);
        bool isYouTubeApi = host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase) &&
                            (path.Contains("/youtubei/v1/player", StringComparison.OrdinalIgnoreCase) || path.Contains("/youtubei/v1/next", StringComparison.OrdinalIgnoreCase));
        bool isHls = contentType.Contains("mpegurl") || path.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
        bool isDash = contentType.Contains("dash+xml") || path.Contains(".mpd", StringComparison.OrdinalIgnoreCase);
        bool isHtml = contentType.Contains("text/html");
        bool isInspectable = (isYouTubeApi && contentType.Contains("json")) || isHls || isDash || isHtml;
        bool encSupported = string.IsNullOrEmpty(contentEnc) || contentEnc == "identity" || contentEnc == "gzip" || contentEnc == "deflate";
        bool noBodyStatus = method == "HEAD" || resp.StartLine.Contains(" 204 ") || resp.StartLine.Contains(" 304 ") || resp.StartLine.Contains(" 101 ");

        if (!noBodyStatus && isInspectable && encSupported && (contentLen < 0 || contentLen <= MaxInspectBodyBytes))
        {
            byte[]? rawBody = await ReadBoundedResponseBodyAsync(upStream, resp, contentLen, isChunked, MaxInspectBodyBytes, ct).ConfigureAwait(false);
            if (rawBody != null)
            {
                byte[] plain = DecompressIfNeeded(rawBody, contentEnc);
                string text = Encoding.UTF8.GetString(plain);
                bool modified = false;

                if (isYouTubeApi)
                {
                    var (cleaned, hits) = AdContentFilter.ScrubYouTubePlayerJson(text);
                    if (hits > 0) { text = cleaned; modified = true; Interlocked.Add(ref _videoAdsStripped, hits); Interlocked.Add(ref _adsBlocked, hits); }
                }
                else if (isHls)
                {
                    var (cleaned, hits) = AdContentFilter.ScrubHlsPlaylist(text);
                    if (hits > 0) { text = cleaned; modified = true; Interlocked.Add(ref _videoAdsStripped, hits); Interlocked.Add(ref _adsBlocked, hits); }
                }
                else if (isDash)
                {
                    var (cleaned, hits) = AdContentFilter.ScrubDashManifest(text);
                    if (hits > 0) { text = cleaned; modified = true; Interlocked.Add(ref _videoAdsStripped, hits); Interlocked.Add(ref _adsBlocked, hits); }
                }
                else if (isHtml)
                {
                    var (injected, mod) = AdContentFilter.InjectCosmeticCssIntoHtml(text);
                    if (mod) { text = injected; modified = true; Interlocked.Increment(ref _htmlInjected); }
                }

                byte[] outBytes = modified ? Encoding.UTF8.GetBytes(text) : plain;
                await WriteRewrittenResponseAsync(clientStream, resp, outBytes, ct).ConfigureAwait(false);
                return !IsConnectionClose(req, resp);
            }
        }

        // Katta video/fayl/rasm/WebSocket oqimlar -> nol-bufer to'g'ridan-to'g'ri oqim!
        await WriteRawHeadAsync(clientStream, resp, ct).ConfigureAwait(false);
        if (noBodyStatus) return !IsConnectionClose(req, resp);

        if (isChunked)
        {
            await ForwardChunkedAsync(upStream, clientStream, resp.ExtraBytes, ct).ConfigureAwait(false);
            return !IsConnectionClose(req, resp);
        }
        if (contentLen >= 0)
        {
            await ForwardExactAsync(upStream, clientStream, resp.ExtraBytes, contentLen, ct).ConfigureAwait(false);
            return !IsConnectionClose(req, resp);
        }

        if (resp.ExtraBytes.Length > 0)
            await clientStream.WriteAsync(resp.ExtraBytes, ct).ConfigureAwait(false);
        await upStream.CopyToAsync(clientStream, 16384, ct).ConfigureAwait(false);
        return false;
    }

    private static async Task RelayRawTunnelAsync(NetworkStream clientStream, string host, int port, CancellationToken ct)
    {
        using var upTcp = new TcpClient { NoDelay = true };
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connCts.CancelAfter(TimeSpan.FromSeconds(10));
        await upTcp.ConnectAsync(host, port, connCts.Token).ConfigureAwait(false);

        await WriteRawAsync(clientStream, "HTTP/1.1 200 Connection Established\r\n\r\n", ct).ConfigureAwait(false);
        using var upStream = upTcp.GetStream();

        var c2u = clientStream.CopyToAsync(upStream, 32768, ct);
        var u2c = upStream.CopyToAsync(clientStream, 32768, ct);
        await Task.WhenAny(c2u, u2c).ConfigureAwait(false);
    }

    // ---- HTTP/1.1 Framings & Compression Helpers ----

    private sealed record HttpHead(string StartLine, List<KeyValuePair<string, string>> Headers, byte[] ExtraBytes)
    {
        public string? GetHeader(string name)
        {
            foreach (var h in Headers)
                if (h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) return h.Value;
            return null;
        }
    }

    private static async Task<HttpHead?> ReadHttpHeadAsync(Stream s, CancellationToken ct)
    {
        using var ms = new MemoryStream(1024);
        byte[] buf = new byte[4096];
        int headerEnd = -1;

        while (ms.Length < 65536)
        {
            int n = await s.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n <= 0) return null;
            ms.Write(buf, 0, n);
            headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
            if (headerEnd >= 0) break;
        }
        if (headerEnd < 0) return null;

        byte[] all = ms.ToArray();
        string headStr = Encoding.ASCII.GetString(all, 0, headerEnd);
        int extraStart = headerEnd + 4;
        byte[] extra = extraStart < all.Length ? all[extraStart..] : Array.Empty<byte>();

        string[] lines = headStr.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0])) return null;

        var headers = new List<KeyValuePair<string, string>>(lines.Length);
        for (int i = 1; i < lines.Length; i++)
        {
            int c = lines[i].IndexOf(':');
            if (c > 0)
                headers.Add(new(lines[i][..c].Trim(), lines[i][(c + 1)..].Trim()));
        }
        return new HttpHead(lines[0].Trim(), headers, extra);
    }

    private static int FindHeaderEnd(byte[] buf, int len)
    {
        for (int i = 0; i <= len - 4; i++)
            if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                return i;
        return -1;
    }

    private static async Task<byte[]> ReadRequestBodyAsync(Stream s, HttpHead req, CancellationToken ct)
    {
        if (!long.TryParse(req.GetHeader("Content-Length"), out long cl) || cl <= 0)
            return Array.Empty<byte>();
        if (cl > MaxInspectBodyBytes) cl = MaxInspectBodyBytes;

        byte[] body = new byte[cl];
        int copied = Math.Min(req.ExtraBytes.Length, body.Length);
        if (copied > 0) Buffer.BlockCopy(req.ExtraBytes, 0, body, 0, copied);
        while (copied < body.Length)
        {
            int n = await s.ReadAsync(body.AsMemory(copied, body.Length - copied), ct).ConfigureAwait(false);
            if (n <= 0) break;
            copied += n;
        }
        return body;
    }

    private static async Task<byte[]?> ReadBoundedResponseBodyAsync(Stream s, HttpHead resp, long contentLen, bool isChunked, int maxBytes, CancellationToken ct)
    {
        if (contentLen >= 0)
        {
            if (contentLen > maxBytes) return null;
            byte[] body = new byte[contentLen];
            int got = Math.Min(resp.ExtraBytes.Length, body.Length);
            if (got > 0) Buffer.BlockCopy(resp.ExtraBytes, 0, body, 0, got);
            while (got < body.Length)
            {
                int n = await s.ReadAsync(body.AsMemory(got, body.Length - got), ct).ConfigureAwait(false);
                if (n <= 0) break;
                got += n;
            }
            return body;
        }

        if (isChunked)
        {
            using var raw = new MemoryStream();
            if (resp.ExtraBytes.Length > 0) raw.Write(resp.ExtraBytes);
            using var decoded = new MemoryStream();
            var reader = new PrefixedStream(resp.ExtraBytes, s);
            while (decoded.Length <= maxBytes)
            {
                string? lenLine = await ReadAsciiLineAsync(reader, ct).ConfigureAwait(false);
                if (lenLine == null) break;
                int semi = lenLine.IndexOf(';');
                string hex = (semi >= 0 ? lenLine[..semi] : lenLine).Trim();
                if (!int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int chunkSize))
                    return null;
                if (chunkSize == 0)
                {
                    await ReadAsciiLineAsync(reader, ct).ConfigureAwait(false); // trailing CRLF
                    return decoded.ToArray();
                }
                if (decoded.Length + chunkSize > maxBytes) return null;
                byte[] chunk = new byte[chunkSize];
                int got = 0;
                while (got < chunkSize)
                {
                    int n = await reader.ReadAsync(chunk.AsMemory(got, chunkSize - got), ct).ConfigureAwait(false);
                    if (n <= 0) return decoded.ToArray();
                    got += n;
                }
                decoded.Write(chunk, 0, got);
                await ReadAsciiLineAsync(reader, ct).ConfigureAwait(false); // CRLF after chunk
            }
            return null;
        }

        // Content-Length ham, chunked ham yo'q -> EOF gacha cheklangan o'qish
        using var ms = new MemoryStream();
        if (resp.ExtraBytes.Length > 0) ms.Write(resp.ExtraBytes);
        byte[] tmp = new byte[8192];
        while (ms.Length <= maxBytes)
        {
            int n = await s.ReadAsync(tmp, ct).ConfigureAwait(false);
            if (n <= 0) return ms.ToArray();
            ms.Write(tmp, 0, n);
        }
        return null;
    }

    private static byte[] DecompressIfNeeded(byte[] raw, string enc)
    {
        try
        {
            if (enc == "gzip")
            {
                using var src = new MemoryStream(raw);
                using var gz = new GZipStream(src, CompressionMode.Decompress);
                using var dst = new MemoryStream();
                gz.CopyTo(dst);
                return dst.ToArray();
            }
            if (enc == "deflate")
            {
                using var src = new MemoryStream(raw);
                using var df = new DeflateStream(src, CompressionMode.Decompress);
                using var dst = new MemoryStream();
                df.CopyTo(dst);
                return dst.ToArray();
            }
        }
        catch { }
        return raw;
    }

    private static async Task WriteRewrittenResponseAsync(Stream client, HttpHead resp, byte[] body, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append(resp.StartLine).Append("\r\n");
        foreach (var h in resp.Headers)
        {
            if (h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase) ||
                h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                continue;
            sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
        }
        sb.Append("Content-Length: ").Append(body.Length).Append("\r\n\r\n");
        await client.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct).ConfigureAwait(false);
        if (body.Length > 0)
            await client.WriteAsync(body, ct).ConfigureAwait(false);
        await client.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WriteSyntheticResponseAsync(Stream client, string contentType, string body, bool keepAlive, CancellationToken ct)
    {
        byte[] data = Encoding.UTF8.GetBytes(body);
        string head =
            "HTTP/1.1 200 OK\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {data.Length}\r\n" +
            "X-NetMeter-Shield: Blocked\r\n" +
            $"Connection: {(keepAlive ? "keep-alive" : "close")}\r\n\r\n";
        await client.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
        if (data.Length > 0)
            await client.WriteAsync(data, ct).ConfigureAwait(false);
        await client.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WriteRawHeadAsync(Stream client, HttpHead resp, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append(resp.StartLine).Append("\r\n");
        foreach (var h in resp.Headers)
            sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
        sb.Append("\r\n");
        await client.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct).ConfigureAwait(false);
    }

    private static async Task ForwardExactAsync(Stream src, Stream dst, byte[] extra, long totalBytes, CancellationToken ct)
    {
        long remaining = totalBytes;
        if (extra.Length > 0)
        {
            int take = (int)Math.Min(extra.Length, remaining);
            await dst.WriteAsync(extra.AsMemory(0, take), ct).ConfigureAwait(false);
            remaining -= take;
        }
        byte[] buf = new byte[16384];
        while (remaining > 0)
        {
            int n = await src.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, remaining)), ct).ConfigureAwait(false);
            if (n <= 0) break;
            await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            remaining -= n;
        }
        await dst.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task ForwardChunkedAsync(Stream src, Stream dst, byte[] extra, CancellationToken ct)
    {
        var reader = new PrefixedStream(extra, src);
        byte[] buf = new byte[16384];
        while (true)
        {
            string? line = await ReadAsciiLineAsync(reader, ct).ConfigureAwait(false);
            if (line == null) break;
            await WriteRawAsync(dst, line + "\r\n", ct).ConfigureAwait(false);
            int semi = line.IndexOf(';');
            string hex = (semi >= 0 ? line[..semi] : line).Trim();
            if (!int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int size)) break;
            if (size == 0)
            {
                string? tail = await ReadAsciiLineAsync(reader, ct).ConfigureAwait(false);
                await WriteRawAsync(dst, (tail ?? "") + "\r\n", ct).ConfigureAwait(false);
                break;
            }
            int left = size + 2; // chunk + CRLF
            while (left > 0)
            {
                int n = await reader.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, left)), ct).ConfigureAwait(false);
                if (n <= 0) return;
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                left -= n;
            }
        }
        await dst.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<string?> ReadAsciiLineAsync(Stream s, CancellationToken ct)
    {
        var sb = new StringBuilder(32);
        byte[] b = new byte[1];
        while (sb.Length < 4096)
        {
            int n = await s.ReadAsync(b, ct).ConfigureAwait(false);
            if (n <= 0) return sb.Length > 0 ? sb.ToString() : null;
            if (b[0] == '\n') break;
            if (b[0] != '\r') sb.Append((char)b[0]);
        }
        return sb.ToString();
    }

    private static bool IsConnectionClose(HttpHead req, HttpHead resp) =>
        string.Equals(req.GetHeader("Connection"), "close", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(resp.GetHeader("Connection"), "close", StringComparison.OrdinalIgnoreCase);

    private static Task WriteRawAsync(Stream s, string ascii, CancellationToken ct)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(ascii);
        return s.WriteAsync(bytes, ct).AsTask();
    }

    private sealed class PrefixedStream : Stream
    {
        private readonly byte[] _prefix;
        private int _pos;
        private readonly Stream _inner;
        public PrefixedStream(byte[] prefix, Stream inner) { _prefix = prefix; _inner = inner; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos < _prefix.Length)
            {
                int n = Math.Min(count, _prefix.Length - _pos);
                Buffer.BlockCopy(_prefix, _pos, buffer, offset, n);
                _pos += n;
                return n;
            }
            return _inner.Read(buffer, offset, count);
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_pos < _prefix.Length)
            {
                int n = Math.Min(buffer.Length, _prefix.Length - _pos);
                _prefix.AsSpan(_pos, n).CopyTo(buffer.Span);
                _pos += n;
                return ValueTask.FromResult(n);
            }
            return _inner.ReadAsync(buffer, cancellationToken);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ---- Windows HKCU System Proxy Registration & Safe Restoration ----

    private const string InternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int InternetOptionSettingsChanged = 39;
    private const int InternetOptionRefresh = 37;

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    private void ApplyWindowsSystemProxy(int port)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true);
            if (key == null) return;
            _prevProxyEnable = key.GetValue("ProxyEnable") is int i ? i : 0;
            _prevProxyServer = key.GetValue("ProxyServer") as string;
            _prevProxyOverride = key.GetValue("ProxyOverride") as string;

            key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
            key.SetValue("ProxyServer", $"127.0.0.1:{port}", RegistryValueKind.String);
            key.SetValue("ProxyOverride", "<local>;localhost;127.0.0.1;*.gov.uz;*.payme.uz;*.click.uz;*.uzcard.uz;*.humo.uz", RegistryValueKind.String);
            _systemProxyApplied = true;
            NotifyWinInetChanged();
        }
        catch (Exception ex) { _lastError = ex.Message; }
    }

    private void RestoreWindowsSystemProxy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true);
            if (key != null)
            {
                key.SetValue("ProxyEnable", _prevProxyEnable, RegistryValueKind.DWord);
                if (_prevProxyServer != null) key.SetValue("ProxyServer", _prevProxyServer, RegistryValueKind.String);
                else key.DeleteValue("ProxyServer", throwOnMissingValue: false);
                if (_prevProxyOverride != null) key.SetValue("ProxyOverride", _prevProxyOverride, RegistryValueKind.String);
                else key.DeleteValue("ProxyOverride", throwOnMissingValue: false);
                NotifyWinInetChanged();
            }
        }
        catch { }
        finally { _systemProxyApplied = false; }
    }

    private static void NotifyWinInetChanged()
    {
        try
        {
            InternetSetOption(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
        }
        catch { }
    }

    public void Dispose()
    {
        Stop();
        ClearLeafCache();
        try { _rootCa?.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _connGate.Dispose();
    }
}

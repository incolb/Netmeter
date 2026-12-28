using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficMonitor.Services.Net;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ShieldCategory
{
    Ads,
    Trackers,
    Malware,
    Telemetry,
    Social,
    Adult,
    Gambling,
    AppAds,
    Custom,
    Hunter,
    DoHBypass,
    UrlFilter
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProtectionLevel
{
    Light,
    Balanced,
    Terminator,
    Family
}

public sealed class ShieldConfig
{
    public bool Enabled { get; set; } = true;
    public ProtectionLevel Level { get; set; } = ProtectionLevel.Terminator;
    public ShieldMode Mode { get; set; } = ShieldMode.Terminator;
    public bool BlockAds { get; set; } = true;
    public bool BlockCisAds { get; set; } = true;
    public bool BlockDesktopAppAds { get; set; } = true;
    public bool AntiBanner { get; set; } = true;
    public bool SponsorBlockEnabled { get; set; } = true;
    public bool UrlFilterEnabled { get; set; } = true;
    public bool BlockTrackers { get; set; } = true;
    public bool BlockMalware { get; set; } = true;
    public bool BlockTelemetry { get; set; } = true;
    public bool BlockSocial { get; set; }
    public bool BlockAdult { get; set; }
    public bool BlockGambling { get; set; } = true;
    public bool SmartAntiPorn { get; set; }
    public bool EnforceSafeSearch { get; set; } = true;
    public bool BlockTlsSni { get; set; } = true;
    public bool BlockQuic { get; set; } = false;
    public bool BlockDohBypass { get; set; } = true;
    public bool BlockCnameCloaking { get; set; } = true;
    public bool BlockHttpAds { get; set; } = true;
    public bool HttpsProxyEnabled { get; set; }
    public bool LanDnsServerEnabled { get; set; }
    public string ActiveDnsPreset { get; set; } = "auto";

    /// <summary>1-klik Himoya Darajasini barcha texnik sozlamalarga avtomatik qo'llaydi.</summary>
    public void ApplyLevel(ProtectionLevel level)
    {
        Level = level;
        Enabled = true;
        switch (level)
        {
            case ProtectionLevel.Light:
                Mode = ShieldMode.Standard;
                BlockAds = true; BlockCisAds = true; BlockDesktopAppAds = true; AntiBanner = true; SponsorBlockEnabled = true; UrlFilterEnabled = false;
                BlockTrackers = false; BlockMalware = true; BlockGambling = true; BlockTelemetry = false;
                BlockAdult = false; SmartAntiPorn = false;
                BlockTlsSni = true; BlockQuic = false; BlockDohBypass = false;
                BlockCnameCloaking = false; BlockHttpAds = true;
                break;
            case ProtectionLevel.Balanced:
                Mode = ShieldMode.Strict;
                BlockAds = true; BlockCisAds = true; BlockDesktopAppAds = true; AntiBanner = true; SponsorBlockEnabled = true; UrlFilterEnabled = true;
                BlockTrackers = true; BlockMalware = true; BlockGambling = true; BlockTelemetry = true;
                BlockAdult = false; SmartAntiPorn = false;
                BlockTlsSni = true; BlockQuic = false; BlockDohBypass = false;
                BlockCnameCloaking = true; BlockHttpAds = true;
                break;
            case ProtectionLevel.Terminator:
                Mode = ShieldMode.Terminator;
                BlockAds = true; BlockCisAds = true; BlockDesktopAppAds = true; AntiBanner = true; SponsorBlockEnabled = true; UrlFilterEnabled = true;
                BlockTrackers = true; BlockMalware = true; BlockGambling = true; BlockTelemetry = true;
                BlockAdult = false; SmartAntiPorn = false;
                BlockTlsSni = true; BlockQuic = false; BlockDohBypass = true;
                BlockCnameCloaking = true; BlockHttpAds = true;
                break;
            case ProtectionLevel.Family:
                Mode = ShieldMode.Terminator;
                BlockAds = true; BlockCisAds = true; BlockDesktopAppAds = true; AntiBanner = true; SponsorBlockEnabled = true; UrlFilterEnabled = true;
                BlockTrackers = true; BlockMalware = true; BlockGambling = true; BlockTelemetry = true;
                BlockAdult = true; SmartAntiPorn = true; EnforceSafeSearch = true;
                BlockTlsSni = true; BlockQuic = false; BlockDohBypass = true;
                BlockCnameCloaking = true; BlockHttpAds = true;
                break;
        }
    }

    public ShieldConfig Clone() => new()
    {
        Enabled = Enabled,
        Level = Level,
        Mode = Mode,
        BlockAds = BlockAds,
        BlockCisAds = BlockCisAds,
        BlockDesktopAppAds = BlockDesktopAppAds,
        AntiBanner = AntiBanner,
        SponsorBlockEnabled = SponsorBlockEnabled,
        UrlFilterEnabled = UrlFilterEnabled,
        BlockTrackers = BlockTrackers,
        BlockMalware = BlockMalware,
        BlockTelemetry = BlockTelemetry,
        BlockSocial = BlockSocial,
        BlockAdult = BlockAdult,
        BlockGambling = BlockGambling,
        SmartAntiPorn = SmartAntiPorn,
        EnforceSafeSearch = EnforceSafeSearch,
        BlockTlsSni = BlockTlsSni,
        BlockQuic = BlockQuic,
        BlockDohBypass = BlockDohBypass,
        BlockCnameCloaking = BlockCnameCloaking,
        BlockHttpAds = BlockHttpAds,
        HttpsProxyEnabled = HttpsProxyEnabled,
        LanDnsServerEnabled = LanDnsServerEnabled,
        ActiveDnsPreset = ActiveDnsPreset ?? "auto"
    };
}

public sealed record ShieldDomainTestResult(string Domain, bool Blocked, string Engine, int Score, string Reason);

public sealed class UrlFilterRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Pattern { get; set; } = "";
    public string Category { get; set; } = "AntiBanner";
    public bool Enabled { get; set; } = true;
}

public sealed class CustomFilterSource
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Category { get; set; } = "Ads";
    public bool Enabled { get; set; } = true;
    public int RuleCount { get; set; }
    public DateTime? LastUpdatedUtc { get; set; }
}

public sealed record ShieldDailyPoint(string Day, long Queries, long Blocked, long AntiBanner, long UrlBlocked, long AntiPorn, long Hunter);
public sealed record ShieldAppStat(string App, long Blocked);

public sealed record DnsQueryLogItem(
    DateTime TimestampUtc,
    string Domain,
    string App,
    string QueryType,
    bool Blocked,
    string Category,
    string Source);

public sealed record ShieldCategoryStat(string Category, int DomainCount, long BlockedToday);

public sealed record ShieldTopDomain(string Domain, string Category, long Hits);

public sealed record ShieldSnapshot(
    ShieldConfig Config,
    int TotalRulesCount,
    long QueriesToday,
    long BlockedToday,
    long SavedBytesToday,
    DateTime? LastListUpdateUtc,
    bool UpdatingLists,
    string UpdateMessage,
    List<ShieldCategoryStat> Categories,
    List<ShieldTopDomain> TopBlocked,
    List<DnsQueryLogItem> RecentQueries,
    List<string> CustomBlock,
    List<string> CustomAllow,
    List<UrlFilterRule>? UrlRules = null,
    List<CustomFilterSource>? CustomFilters = null,
    List<ShieldDailyPoint>? Last7Days = null,
    List<ShieldAppStat>? TopBlockedApps = null,
    long AntiBannerBlockedToday = 0,
    long UrlFilterBlockedToday = 0,
    long AntiPornBlockedToday = 0,
    long HunterBlockedToday = 0);

public sealed record ShieldDecision(bool Blocked, ShieldCategory? Category, string Reason = "");

/// <summary>
/// NetMeter 3.0 Kernel DNS Shield va Reklama/Treker/Telemetriya bloker dvigateli.
/// - Ichki tayyor baza (oflayn holatda 0-soniyadan ishlaydi) + onlayn AdGuard/EasyPrivacy/Phishing ro'yxatlari.
/// - O(labels) tezkor suffix-match (masalan, sub.doubleclick.net -> doubleclick.net).
/// - Shaxsiy Blocklist / Whitelist, jonli DNS/SNI so'rovlar oqimi va kunlik SQLite statistikasi.
/// </summary>
public sealed class DnsShieldEngine
{
    private const long EstimatedBytesPerBlock = 44 * 1024; // ~44 KB o'rtacha reklama/skript/rasm tejalishi
    private const int MaxRecentQueries = 220;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    private readonly NetMeterDb? _db;
    private readonly string _listsDir;
    private readonly ReaderWriterLockSlim _rw = new(LockRecursionPolicy.NoRecursion);
    private readonly object _statsLock = new();

    private ShieldConfig _config = new();
    private volatile ShieldConfig _cfgSnap = new();
    private readonly Dictionary<ShieldCategory, HashSet<string>> _sets = new();
    private readonly HashSet<string> _customBlock = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _customAllow = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cnameCloaked = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<UrlFilterRule> _urlRules = new();
    private readonly List<CustomFilterSource> _customFilters = new();
    private readonly Dictionary<string, long> _appBlockedToday = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, (byte A, byte B, byte C, byte D)> SafeSearchVips = new(StringComparer.OrdinalIgnoreCase)
    {
        ["google.com"] = (216, 239, 38, 120),
        ["www.google.com"] = (216, 239, 38, 120),
        ["google.ru"] = (216, 239, 38, 120),
        ["www.google.ru"] = (216, 239, 38, 120),
        ["google.uz"] = (216, 239, 38, 120),
        ["www.google.uz"] = (216, 239, 38, 120),
        ["bing.com"] = (204, 79, 197, 220),
        ["www.bing.com"] = (204, 79, 197, 220),
        ["duckduckgo.com"] = (52, 149, 246, 39),
        ["www.duckduckgo.com"] = (52, 149, 246, 39),
    };

    private static readonly HashSet<string> DirectDohIps = new(StringComparer.OrdinalIgnoreCase)
    {
        "8.8.8.8", "8.8.4.4", "1.1.1.1", "1.0.0.1", "1.1.1.2", "1.0.0.2", "1.1.1.3", "1.0.0.3",
        "77.88.8.8", "77.88.8.1", "77.88.8.88", "77.88.8.2", "77.88.8.7", "77.88.8.3",
        "9.9.9.9", "149.112.112.112", "208.67.222.222", "208.67.220.220",
        "94.140.14.14", "94.140.15.15", "94.140.14.15", "94.140.15.16",
        "45.90.28.0", "45.90.30.0", "185.228.168.9", "185.228.169.9",
        "2001:4860:4860::8888", "2001:4860:4860::8844", "2606:4700:4700::1111", "2606:4700:4700::1001",
        "2a02:6b8::feed:0ff", "2a02:6b8:0:1::feed:0ff", "2620:fe::fe", "2620:fe::9"
    };

    private readonly LinkedList<DnsQueryLogItem> _recent = new();
    private readonly Dictionary<string, (string Category, long Hits)> _topBlocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _catBlockedToday = new(StringComparer.OrdinalIgnoreCase);
    private string _todayKey = DateTime.Now.ToString("yyyy-MM-dd");
    private long _queriesToday;
    private long _blockedToday;
    private bool _statsDirty;
    private DateTime? _lastListUpdateUtc;
    private bool _updatingLists;
    private string _updateMessage = "";

    // Lock-free hot-path flaglar (har bir paketda lock olmasdan o'qiladi)
    public bool IsEnabled => _cfgSnap.Enabled;
    public bool BlockTlsSni { get { var c = _cfgSnap; return c.Enabled && c.BlockTlsSni; } }
    public bool BlockQuic { get { var c = _cfgSnap; return c.Enabled && c.BlockQuic; } }
    public bool BlockDohBypass { get { var c = _cfgSnap; return c.Enabled && c.BlockDohBypass; } }
    public bool BlockCnameCloaking { get { var c = _cfgSnap; return c.Enabled && c.BlockCnameCloaking; } }
    public bool BlockHttpAds { get { var c = _cfgSnap; return c.Enabled && c.BlockHttpAds; } }

    public static bool IsDirectDohIp(string ip) => !string.IsNullOrEmpty(ip) && DirectDohIps.Contains(ip);

    public bool NeedsAutoUpdate
    {
        get
        {
            lock (_statsLock)
            {
                if (_updatingLists) return false;
                if (!_lastListUpdateUtc.HasValue) return true;
                if ((DateTime.UtcNow - _lastListUpdateUtc.Value).TotalHours >= 24) return true;
            }
            return !Directory.Exists(_listsDir) || !Directory.EnumerateFiles(_listsDir, "*.txt").Any();
        }
    }

    public DnsShieldEngine(NetMeterDb? db = null, string? listsDir = null)
    {
        _db = db;
        _listsDir = listsDir ?? Path.Combine(AppPaths.DataDir, "shield-lists");
        foreach (ShieldCategory cat in Enum.GetValues<ShieldCategory>())
            _sets[cat] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        SeedBuiltInLists();
        SeedDefaultUrlRules();
    }

    private void SeedDefaultUrlRules()
    {
        string[] defaults =
        {
            "*/ads/*", "*/adserver/*", "*/banner/*", "*/banners/*", "*/popunder*",
            "*/clickunder*", "*/teaser/*", "*/tizer/*", "*yandex.ru/clck/*",
            "*yandex.ru/ads/*", "*youtube.com/pagead/*", "*youtube.com/api/stats/ads*",
            "*vk.com/rtrg*", "*/vast*", "*/vpaid*", "*/vmap*", "*/preroll*",
            "*/pre-roll*", "*/midroll*", "*/ima3.js*", "*/adtag*", "*/ad_tag*",
            "*/video_ad*", "*/videoad*", "*/prebid*"
        };
        int idx = 1;
        foreach (string p in defaults)
            _urlRules.Add(new UrlFilterRule { Id = $"def{idx++}", Pattern = p, Category = "AntiBanner", Enabled = true });
    }

    public void Load()
    {
        LoadCachedOnlineLists();
        if (_db == null) return;

        try
        {
            _db.Query(conn =>
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT value FROM shield_meta WHERE key = 'config';";
                    if (cmd.ExecuteScalar() is string cfgJson && !string.IsNullOrWhiteSpace(cfgJson))
                    {
                        var loaded = JsonSerializer.Deserialize<ShieldConfig>(cfgJson, IpcProtocol.Json);
                        if (loaded != null)
                        {
                            _rw.EnterWriteLock();
                            try { _config = loaded; _cfgSnap = loaded.Clone(); }
                            finally { _rw.ExitWriteLock(); }
                        }
                    }
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT value FROM shield_meta WHERE key = 'last_list_update';";
                    if (cmd.ExecuteScalar() is string ts && DateTime.TryParse(ts, out var dt))
                        _lastListUpdateUtc = dt;
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT domain, is_allow FROM shield_custom_rules;";
                    using var r = cmd.ExecuteReader();
                    _rw.EnterWriteLock();
                    try
                    {
                        _customBlock.Clear();
                        _customAllow.Clear();
                        while (r.Read())
                        {
                            string dom = NormalizeDomain(r.GetString(0));
                            if (string.IsNullOrEmpty(dom)) continue;
                            if (r.GetInt32(1) == 1) _customAllow.Add(dom);
                            else _customBlock.Add(dom);
                        }
                    }
                    finally { _rw.ExitWriteLock(); }
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT id, pattern, category, enabled FROM shield_url_rules;";
                    using var r = cmd.ExecuteReader();
                    var dbUrls = new List<UrlFilterRule>();
                    while (r.Read())
                    {
                        dbUrls.Add(new UrlFilterRule
                        {
                            Id = r.GetString(0),
                            Pattern = r.GetString(1),
                            Category = r.IsDBNull(2) ? "AntiBanner" : r.GetString(2),
                            Enabled = r.GetInt32(3) == 1
                        });
                    }
                    if (dbUrls.Count > 0)
                    {
                        _rw.EnterWriteLock();
                        try
                        {
                            _urlRules.Clear();
                            _urlRules.AddRange(dbUrls);
                        }
                        finally { _rw.ExitWriteLock(); }
                    }
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT id, name, url, category, enabled, rule_count, last_updated_utc FROM shield_filter_urls;";
                    using var r = cmd.ExecuteReader();
                    var dbFilters = new List<CustomFilterSource>();
                    while (r.Read())
                    {
                        DateTime? lu = !r.IsDBNull(6) && DateTime.TryParse(r.GetString(6), out var parsedDt) ? parsedDt : null;
                        dbFilters.Add(new CustomFilterSource
                        {
                            Id = r.GetString(0),
                            Name = r.GetString(1),
                            Url = r.GetString(2),
                            Category = r.IsDBNull(3) ? "Ads" : r.GetString(3),
                            Enabled = r.GetInt32(4) == 1,
                            RuleCount = r.GetInt32(5),
                            LastUpdatedUtc = lu
                        });
                    }
                    _rw.EnterWriteLock();
                    try
                    {
                        _customFilters.Clear();
                        _customFilters.AddRange(dbFilters);
                    }
                    finally { _rw.ExitWriteLock(); }
                }

                string today = DateTime.Now.ToString("yyyy-MM-dd");
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT total_queries, blocked_queries, categories_json, top_json FROM shield_daily_stats WHERE day = $d;";
                    cmd.Parameters.AddWithValue("$d", today);
                    using var r = cmd.ExecuteReader();
                    if (r.Read())
                    {
                        lock (_statsLock)
                        {
                            _todayKey = today;
                            _queriesToday = r.GetInt64(0);
                            _blockedToday = r.GetInt64(1);
                            string catJson = r.IsDBNull(2) ? "" : r.GetString(2);
                            string topJson = r.IsDBNull(3) ? "" : r.GetString(3);
                            if (!string.IsNullOrEmpty(catJson))
                            {
                                var map = JsonSerializer.Deserialize<Dictionary<string, long>>(catJson, IpcProtocol.Json);
                                if (map != null)
                                    foreach (var kv in map) _catBlockedToday[kv.Key] = kv.Value;
                            }
                            if (!string.IsNullOrEmpty(topJson))
                            {
                                var top = JsonSerializer.Deserialize<List<ShieldTopDomain>>(topJson, IpcProtocol.Json);
                                if (top != null)
                                    foreach (var item in top) _topBlocked[item.Domain] = (item.Category, item.Hits);
                            }
                        }
                    }
                }
                return 0;
            });
        }
        catch { }
    }

    public ShieldDecision Evaluate(string domain, string app, string queryType, string source)
    {
        string clean = NormalizeDomain(domain);
        if (string.IsNullOrEmpty(clean) || !clean.Contains('.'))
            return new ShieldDecision(false, null);

        ShieldDecision dec = CheckOnly(clean);
        RecordEvent(clean, app, queryType, dec.Blocked, dec.Category, string.IsNullOrEmpty(dec.Reason) ? source : $"{source}/{dec.Reason}");
        return dec;
    }

    /// <summary>
    /// Rasmiy ishonchli platformalar himoyasi: YouTube, Google, Telegram, Microsoft, GitHub, UZ davlat/bank
    /// kabi asosiy platformalar avtomatik ro'yxatlar (OISD/HaGeZi/NSFW) yoki evristika tomonidan
    /// HECH QACHON bloklanmaydi! Faqat foydalanuvchi o'zi Personal Blocklist ga kiritsa bloklanadi.
    /// (Alohida reklama/treker subdomenlari, masalan ads.youtube.com, an.yandex.ru bundan mustasno.)
    /// </summary>
    private static readonly HashSet<string> OfficialProtectedDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com", "studio.youtube.com",
        "youtu.be", "youtube-nocookie.com", "googlevideo.com", "ytimg.com", "i.ytimg.com",
        "s.ytimg.com", "ggpht.com", "yt3.ggpht.com", "youtubei.googleapis.com",
        "google.com", "www.google.com", "google.uz", "google.ru", "googleapis.com", "gstatic.com",
        "googleusercontent.com", "drive.google.com", "docs.google.com", "mail.google.com", "play.google.com",
        "accounts.google.com", "translate.google.com", "maps.google.com",
        "telegram.org", "web.telegram.org", "t.me", "telesco.pe", "tdesktop.com",
        "github.com", "githubusercontent.com", "raw.githubusercontent.com", "githubassets.com",
        "microsoft.com", "windowsupdate.com", "office.com", "live.com", "login.microsoftonline.com",
        "apple.com", "icloud.com", "discord.com", "discordapp.com", "discord.gg",
        "zoom.us", "openai.com", "chatgpt.com", "anthropic.com", "claude.ai",
        "wikipedia.org", "wikimedia.org", "stackoverflow.com",
        "steamcommunity.com", "steampowered.com", "steamstatic.com", "autodesk.com",
        "yandex.ru", "yandex.uz", "ya.ru", "yastatic.net", "disk.yandex.ru", "mail.yandex.ru",
        "spotify.com", "netflix.com", "twitch.tv", "whatsapp.com", "web.whatsapp.com",
        "figma.com", "notion.so", "canva.com", "dropbox.com", "linkedin.com",
        "kun.uz", "daryo.uz", "gazeta.uz", "uzum.uz", "uzum.market", "payme.uz", "click.uz",
        "gov.uz", "my.gov.uz", "soliq.uz", "uztelecom.uz", "olx.uz"
    };

    private static readonly string[] ExplicitAdSubdomainMarkers =
    {
        "ads.", "ad.", "adservice.", "pagead", "doubleclick", "googlesyndication", "googleadservices",
        "analytics.", "google-analytics", "partnerad", "imasdk.", "ogads", "ad-creatives",
        "androidtvchannels-pa.", "androidtvwatsonfe-pa.", "firebaselogging-pa.",
        "an.yandex", "yabs.yandex", "mc.yandex", "adfox.", "telemetry.", "vortex.data.",
        "beacons", "pixel.", "metrics.", "metrica.", "appmetrica.", "fundingchoices",
        "s2.youtube.com", "fcmatch.youtube.com"
    };

    public static bool IsOfficialProtectedDomain(string cleanDomain)
    {
        if (string.IsNullOrEmpty(cleanDomain)) return false;
        foreach (string marker in ExplicitAdSubdomainMarkers)
            if (cleanDomain.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return false;

        if (OfficialProtectedDomains.Contains(cleanDomain)) return true;

        // YouTube, Google (jumladan youtube-ui.l.google.com, jnn-pa.googleapis.com CNAME/API), Telegram, GitHub subdomenlari
        if (cleanDomain.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".ytimg.com", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".ggpht.com", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".l.google.com", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".googleapis.com", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".google.com", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".googleusercontent.com", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".gstatic.com", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".telegram.org", StringComparison.OrdinalIgnoreCase)
            || cleanDomain.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    /// <summary>Faqat tekshirish (statistikaga yozmasdan — test, SNI, CNAME va HTTP tezkor tekshiruv uchun).</summary>
    public ShieldDecision CheckOnly(string domain)
    {
        string clean = NormalizeDomain(domain);
        if (string.IsNullOrEmpty(clean) || !clean.Contains('.'))
            return new ShieldDecision(false, null);

        _rw.EnterReadLock();
        try
        {
            if (!_config.Enabled) return new ShieldDecision(false, null);
            if (MatchesSet(_customAllow, clean)) return new ShieldDecision(false, null);
            // Foydalanuvchi o'zi qo'shgan Personal Blocklist HAR DOIM ustun (hatto YouTube kiritilgan bo'lsa ham!)
            if (MatchesSet(_customBlock, clean)) return new ShieldDecision(true, ShieldCategory.Custom, "Custom");

            // Rasmiy ishonchli platformalarni avtomatik blok-ro'yxatlar, CNAME va evristikadan himoyalaymiz
            if (IsOfficialProtectedDomain(clean))
                return new ShieldDecision(false, null);

            if (_config.BlockCnameCloaking && _cnameCloaked.Contains(clean))
                return new ShieldDecision(true, ShieldCategory.Trackers, "CNAME-Cloak");

            var cat = FindCategoryMatchLocked(clean);
            if (cat.HasValue) return new ShieldDecision(true, cat.Value);

            // Qimor, bukmeker, kazino va firibgarlik saytlariga qarshi Zero-Day himoya
            if (_config.BlockGambling || _config.BlockMalware)
            {
                var gambV = AdHunterHeuristics.AnalyzeGamblingAndScam(clean);
                if (gambV.IsThreat)
                    return new ShieldDecision(true, ShieldCategory.Gambling, gambV.Reason);
            }

            // Aqlli Anti-Porn Zero-Day evristikasi (.xxx, .porn, cam/hentai/adult tokenlar)
            if (_config.SmartAntiPorn || _config.BlockAdult)
            {
                var adultV = AdHunterHeuristics.AnalyzeAdult(clean);
                if (adultV.IsThreat)
                    return new ShieldDecision(true, ShieldCategory.Adult, adultV.Reason);
            }

            // Ad-Hunter Zero-Day Evristika (Strict / Terminator rejimi)
            if ((_config.BlockAds || _config.AntiBanner) && _config.Mode != ShieldMode.Standard)
            {
                var verdict = AdHunterHeuristics.Analyze(clean, _config.Mode);
                if (verdict.IsThreat)
                    return new ShieldDecision(true, ShieldCategory.Hunter, verdict.Reason);
            }
            return new ShieldDecision(false, null);
        }
        finally { _rw.ExitReadLock(); }
    }

    /// <summary>Aqlli Anti-Porn SafeSearch majburiy IPv4 VIP ni qaytaradi (Google, Bing, DuckDuckGo).</summary>
    public bool TryGetSafeSearchIp(string domain, out (byte A, byte B, byte C, byte D) vip)
    {
        vip = default;
        string clean = NormalizeDomain(domain);
        if (string.IsNullOrEmpty(clean)) return false;

        _rw.EnterReadLock();
        try
        {
            if (!_config.Enabled || !(_config.SmartAntiPorn || _config.BlockAdult) || !_config.EnforceSafeSearch)
                return false;
            return SafeSearchVips.TryGetValue(clean, out vip);
        }
        finally { _rw.ExitReadLock(); }
    }

    /// <summary>HTTP (TCP:80) so'rovlari uchun ham domen, ham URL-filtr qoidalarini (*/ads/*, */banner/*...) tekshiradi.</summary>
    public ShieldDecision EvaluateUrl(string host, string path, string app)
    {
        string cleanHost = NormalizeDomain(host);
        if (string.IsNullOrEmpty(cleanHost)) return new ShieldDecision(false, null);

        var domDec = CheckOnly(cleanHost);
        if (domDec.Blocked)
        {
            RecordEvent(cleanHost, app, "HTTP", true, domDec.Category, string.IsNullOrEmpty(domDec.Reason) ? "HTTP" : $"HTTP/{domDec.Reason}");
            return domDec;
        }

        string full = cleanHost + (string.IsNullOrEmpty(path) ? "/" : path);
        string? matchedPattern = null;
        _rw.EnterReadLock();
        try
        {
            if (_config.Enabled && _config.UrlFilterEnabled && !MatchesSet(_customAllow, cleanHost))
            {
                foreach (var rule in _urlRules)
                {
                    if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.Pattern)) continue;
                    if (AdHunterHeuristics.MatchesUrlPattern(full, rule.Pattern))
                    {
                        matchedPattern = rule.Pattern;
                        break;
                    }
                }
            }
        }
        finally { _rw.ExitReadLock(); }

        if (matchedPattern != null)
        {
            RecordEvent(cleanHost, app, "URL", true, ShieldCategory.UrlFilter, $"URL:{matchedPattern}");
            return new ShieldDecision(true, ShieldCategory.UrlFilter, $"URL:{matchedPattern}");
        }
        return new ShieldDecision(false, null);
    }

    /// <summary>CNAME Cloaking topilganda yashirin alias domenni tezkor xotiraga o'rganadi va statistikaga yozadi.</summary>
    public void RecordCnameCloakBlock(string queryDomain, string matchedTarget, string app)
    {
        string clean = NormalizeDomain(queryDomain);
        if (string.IsNullOrEmpty(clean)) return;
        _rw.EnterWriteLock();
        try
        {
            if (_cnameCloaked.Count < 10_000) _cnameCloaked.Add(clean);
        }
        finally { _rw.ExitWriteLock(); }

        RecordEvent(clean, app, "CNAME", true, ShieldCategory.Trackers, $"CNAME→{matchedTarget}");
    }

    /// <summary>Sandbox tester: foydalanuvchi kiritgan istalgan domenni tekshirib natija beradi.</summary>
    public ShieldDomainTestResult TestDomain(string rawDomain)
    {
        string clean = NormalizeDomain(rawDomain);
        if (string.IsNullOrEmpty(clean) || !clean.Contains('.'))
            return new ShieldDomainTestResult(rawDomain, false, "Invalid", 0, "");

        ShieldMode mode;
        _rw.EnterReadLock();
        try { mode = _config.Mode; }
        finally { _rw.ExitReadLock(); }

        var dec = CheckOnly(clean);
        var hv = AdHunterHeuristics.Analyze(clean, mode == ShieldMode.Standard ? ShieldMode.Terminator : mode);
        if (dec.Blocked)
        {
            string eng = dec.Category == ShieldCategory.Hunter ? "Ad-Hunter" : dec.Category?.ToString() ?? "Shield";
            int sc = dec.Category == ShieldCategory.Hunter ? hv.Score : 100;
            string reason = !string.IsNullOrEmpty(dec.Reason) ? dec.Reason : $"Blocklist ({eng})";
            return new ShieldDomainTestResult(clean, true, eng, sc, reason);
        }
        return new ShieldDomainTestResult(clean, false, "Safe", hv.Score, "Clean");
    }

    private ShieldCategory? FindCategoryMatchLocked(string domain)
    {
        if (_config.BlockMalware && MatchesSet(_sets[ShieldCategory.Malware], domain)) return ShieldCategory.Malware;
        if (_config.BlockGambling && MatchesSet(_sets[ShieldCategory.Gambling], domain)) return ShieldCategory.Gambling;
        if (_config.BlockDohBypass && MatchesSet(_sets[ShieldCategory.DoHBypass], domain)) return ShieldCategory.DoHBypass;
        if (_config.BlockDesktopAppAds && MatchesSet(_sets[ShieldCategory.AppAds], domain)) return ShieldCategory.AppAds;
        if ((_config.BlockAds || _config.AntiBanner || _config.BlockCisAds) && MatchesSet(_sets[ShieldCategory.Ads], domain)) return ShieldCategory.Ads;
        if (_config.BlockTrackers && MatchesSet(_sets[ShieldCategory.Trackers], domain)) return ShieldCategory.Trackers;
        if (_config.BlockTelemetry && MatchesSet(_sets[ShieldCategory.Telemetry], domain)) return ShieldCategory.Telemetry;
        if (_config.BlockSocial && MatchesSet(_sets[ShieldCategory.Social], domain)) return ShieldCategory.Social;
        if ((_config.BlockAdult || _config.SmartAntiPorn) && MatchesSet(_sets[ShieldCategory.Adult], domain)) return ShieldCategory.Adult;
        return null;
    }

    private static bool MatchesSet(HashSet<string> set, string domain)
    {
        if (set.Count == 0) return false;
        if (set.Contains(domain)) return true;

        int dot = domain.IndexOf('.');
        while (dot > 0 && dot + 1 < domain.Length)
        {
            string parent = domain[(dot + 1)..];
            if (!parent.Contains('.')) break;
            if (set.Contains(parent)) return true;
            dot = domain.IndexOf('.', dot + 1);
        }
        return false;
    }

    private void RecordEvent(string domain, string app, string queryType, bool blocked, ShieldCategory? cat, string source)
    {
        string catName = cat?.ToString() ?? "";
        string today = DateTime.Now.ToString("yyyy-MM-dd");

        lock (_statsLock)
        {
            if (_todayKey != today)
            {
                _todayKey = today;
                _queriesToday = 0;
                _blockedToday = 0;
                _catBlockedToday.Clear();
                _topBlocked.Clear();
                _appBlockedToday.Clear();
            }

            _queriesToday++;
            if (blocked)
            {
                _blockedToday++;
                _catBlockedToday[catName] = _catBlockedToday.TryGetValue(catName, out long c) ? c + 1 : 1;
                string appKey = string.IsNullOrWhiteSpace(app) ? "System" : app;
                _appBlockedToday[appKey] = _appBlockedToday.TryGetValue(appKey, out long ac) ? ac + 1 : 1;
                if (_topBlocked.TryGetValue(domain, out var prev))
                    _topBlocked[domain] = (catName, prev.Hits + 1);
                else if (_topBlocked.Count < 500)
                    _topBlocked[domain] = (catName, 1);
            }
            _statsDirty = true;

            _recent.AddFirst(new DnsQueryLogItem(DateTime.UtcNow, domain, string.IsNullOrEmpty(app) ? "System" : app, queryType, blocked, catName, source));
            while (_recent.Count > MaxRecentQueries)
                _recent.RemoveLast();
        }
    }

    public void UpdateConfig(ShieldConfig cfg)
    {
        bool needNsfwDownload = false;
        _rw.EnterWriteLock();
        try
        {
            _config = cfg.Clone();
            if (_config.SmartAntiPorn) _config.BlockAdult = true;
            _cfgSnap = _config.Clone();
            if ((_config.SmartAntiPorn || _config.BlockAdult) && _sets[ShieldCategory.Adult].Count < 500)
                needNsfwDownload = true;
        }
        finally { _rw.ExitWriteLock(); }

        SaveMeta("config", JsonSerializer.Serialize(_config, IpcProtocol.Json));
        SyncBrowserExtensionSafe();
        DnsSwitcherService.FlushWindowsDnsCacheAsync();
        if (needNsfwDownload)
            _ = Task.Run(() => DownloadNsfwListAsync());
    }

    public void UpsertUrlRule(UrlFilterRule rule)
    {
        if (rule == null || string.IsNullOrWhiteSpace(rule.Pattern)) return;
        string cleanPat = rule.Pattern.Trim();
        if (string.IsNullOrWhiteSpace(rule.Id)) rule.Id = Guid.NewGuid().ToString("N")[..8];
        rule.Pattern = cleanPat;
        if (string.IsNullOrWhiteSpace(rule.Category)) rule.Category = "AntiBanner";

        _rw.EnterWriteLock();
        try
        {
            int idx = _urlRules.FindIndex(r => r.Id == rule.Id || string.Equals(r.Pattern, cleanPat, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) _urlRules[idx] = rule;
            else _urlRules.Insert(0, rule);
        }
        finally { _rw.ExitWriteLock(); }

        PersistUrlRules();
        SyncBrowserExtensionSafe();
    }

    public void RemoveUrlRule(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _rw.EnterWriteLock();
        try { _urlRules.RemoveAll(r => r.Id == id); }
        finally { _rw.ExitWriteLock(); }

        PersistUrlRules();
        SyncBrowserExtensionSafe();
    }

    private void PersistUrlRules()
    {
        if (_db == null) return;
        List<UrlFilterRule> copy;
        _rw.EnterReadLock();
        try { copy = _urlRules.Select(r => new UrlFilterRule { Id = r.Id, Pattern = r.Pattern, Category = r.Category, Enabled = r.Enabled }).ToList(); }
        finally { _rw.ExitReadLock(); }

        try
        {
            _db.Execute((conn, tx) =>
            {
                using (var del = conn.CreateCommand())
                {
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM shield_url_rules;";
                    del.ExecuteNonQuery();
                }
                foreach (var r in copy)
                {
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT OR REPLACE INTO shield_url_rules (id, pattern, category, enabled) VALUES ($i, $p, $c, $e);";
                    ins.Parameters.AddWithValue("$i", r.Id);
                    ins.Parameters.AddWithValue("$p", r.Pattern);
                    ins.Parameters.AddWithValue("$c", r.Category);
                    ins.Parameters.AddWithValue("$e", r.Enabled ? 1 : 0);
                    ins.ExecuteNonQuery();
                }
            });
        }
        catch { }
    }

    public CustomFilterSource? AddCustomFilterUrl(string name, string url, string category = "Ads")
    {
        string cleanUrl = (url ?? "").Trim();
        if (!Uri.TryCreate(cleanUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;

        var src = new CustomFilterSource
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = string.IsNullOrWhiteSpace(name) ? uri.Host : name.Trim(),
            Url = cleanUrl,
            Category = Enum.TryParse<ShieldCategory>(category, true, out var sc) ? sc.ToString() : "Ads",
            Enabled = true
        };

        _rw.EnterWriteLock();
        try { _customFilters.Add(src); }
        finally { _rw.ExitWriteLock(); }

        SaveCustomFilterRow(src);
        _ = Task.Run(() => DownloadSingleCustomFilterAsync(src));
        return src;
    }

    public void RemoveCustomFilterUrl(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _rw.EnterWriteLock();
        try { _customFilters.RemoveAll(f => f.Id == id); }
        finally { _rw.ExitWriteLock(); }

        if (_db != null)
        {
            try
            {
                _db.Execute((conn, tx) =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "DELETE FROM shield_filter_urls WHERE id = $i;";
                    cmd.Parameters.AddWithValue("$i", id);
                    cmd.ExecuteNonQuery();
                });
            }
            catch { }
        }
        try
        {
            string file = Path.Combine(_listsDir, $"custom-{id}.txt");
            if (File.Exists(file)) File.Delete(file);
        }
        catch { }
    }

    public void ToggleCustomFilterUrl(string id, bool enabled)
    {
        CustomFilterSource? target = null;
        _rw.EnterWriteLock();
        try
        {
            target = _customFilters.FirstOrDefault(f => f.Id == id);
            if (target != null) target.Enabled = enabled;
        }
        finally { _rw.ExitWriteLock(); }

        if (target != null)
        {
            SaveCustomFilterRow(target);
            if (enabled) _ = Task.Run(() => DownloadSingleCustomFilterAsync(target));
        }
    }

    private void SaveCustomFilterRow(CustomFilterSource src)
    {
        if (_db == null) return;
        try
        {
            _db.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT OR REPLACE INTO shield_filter_urls (id, name, url, category, enabled, rule_count, last_updated_utc)
                    VALUES ($i, $n, $u, $c, $e, $rc, $lu);
                    """;
                cmd.Parameters.AddWithValue("$i", src.Id);
                cmd.Parameters.AddWithValue("$n", src.Name);
                cmd.Parameters.AddWithValue("$u", src.Url);
                cmd.Parameters.AddWithValue("$c", src.Category);
                cmd.Parameters.AddWithValue("$e", src.Enabled ? 1 : 0);
                cmd.Parameters.AddWithValue("$rc", src.RuleCount);
                cmd.Parameters.AddWithValue("$lu", src.LastUpdatedUtc.HasValue ? src.LastUpdatedUtc.Value.ToString("O") : (object)DBNull.Value);
                cmd.ExecuteNonQuery();
            });
        }
        catch { }
    }

    private async Task<int> DownloadSingleCustomFilterAsync(CustomFilterSource src, CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(_listsDir);
            using var req = new HttpRequestMessage(HttpMethod.Get, src.Url);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 NetMeter/3.2");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return 0;

            string raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = ParseBlocklistText(raw);
            if (parsed.Count == 0) return 0;

            string file = Path.Combine(_listsDir, $"custom-{src.Id}.txt");
            await File.WriteAllLinesAsync(file, parsed, ct).ConfigureAwait(false);

            var cat = Enum.TryParse<ShieldCategory>(src.Category, true, out var sc) ? sc : ShieldCategory.Ads;
            _rw.EnterWriteLock();
            try
            {
                var set = _sets[cat];
                foreach (string d in parsed) set.Add(d);
                src.RuleCount = parsed.Count;
                src.LastUpdatedUtc = DateTime.UtcNow;
            }
            finally { _rw.ExitWriteLock(); }

            SaveCustomFilterRow(src);
            DnsSwitcherService.FlushWindowsDnsCacheAsync();
            return parsed.Count;
        }
        catch { return 0; }
    }

    private const string NsfwListUrl = "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/nsfw-onlydomains.txt";

    private async Task<int> DownloadNsfwListAsync(CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(_listsDir);
            using var req = new HttpRequestMessage(HttpMethod.Get, NsfwListUrl);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 NetMeter/3.2");
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return 0;

            string raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = ParseBlocklistText(raw);
            if (parsed.Count == 0) return 0;

            string file = Path.Combine(_listsDir, "adult-hagezi-nsfw.txt");
            await File.WriteAllLinesAsync(file, parsed, ct).ConfigureAwait(false);

            _rw.EnterWriteLock();
            try
            {
                var set = _sets[ShieldCategory.Adult];
                foreach (string d in parsed) set.Add(d);
            }
            finally { _rw.ExitWriteLock(); }
            DnsSwitcherService.FlushWindowsDnsCacheAsync();
            return parsed.Count;
        }
        catch { return 0; }
    }

    public List<string> GetExtensionAdDomains(int maxCount = 4500)
    {
        var list = new List<string>(Math.Min(maxCount, 4500));
        _rw.EnterReadLock();
        try
        {
            foreach (string d in _sets[ShieldCategory.Ads])
            {
                if (list.Count >= maxCount) break;
                list.Add(d);
            }
            foreach (string d in _sets[ShieldCategory.AppAds])
            {
                if (list.Count >= maxCount) break;
                list.Add(d);
            }
            foreach (string d in _sets[ShieldCategory.Gambling])
            {
                if (list.Count >= maxCount) break;
                list.Add(d);
            }
        }
        finally { _rw.ExitReadLock(); }
        return list;
    }

    public int SyncBrowserExtensionAndCount()
    {
        SyncBrowserExtensionSafe();
        return BrowserTerminatorService.CountGeneratedRules();
    }

    private void SyncBrowserExtensionSafe()
    {
        try
        {
            ShieldConfig cfg;
            List<UrlFilterRule> urls;
            List<string> customBlk;
            _rw.EnterReadLock();
            try
            {
                cfg = _config.Clone();
                urls = _urlRules.Where(r => r.Enabled).Select(r => new UrlFilterRule { Id = r.Id, Pattern = r.Pattern, Category = r.Category, Enabled = r.Enabled }).ToList();
                customBlk = _customBlock.ToList();
            }
            finally { _rw.ExitReadLock(); }

            var extraDomains = GetExtensionAdDomains(4500);
            BrowserTerminatorService.EnsureExtensionGenerated(config: cfg, urlRules: urls, customBlockedDomains: customBlk, extraAdDomains: extraDomains);
        }
        catch { }
    }

    public void AddCustomRule(string domain, bool isAllow)
    {
        string clean = NormalizeDomain(domain);
        if (string.IsNullOrEmpty(clean) || !clean.Contains('.')) return;

        _rw.EnterWriteLock();
        try
        {
            if (isAllow)
            {
                _customBlock.Remove(clean);
                _customAllow.Add(clean);
            }
            else
            {
                _customAllow.Remove(clean);
                _customBlock.Add(clean);
            }
        }
        finally { _rw.ExitWriteLock(); }

        if (_db != null)
        {
            try
            {
                _db.Execute((conn, tx) =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT OR REPLACE INTO shield_custom_rules (domain, is_allow) VALUES ($d, $a);";
                    cmd.Parameters.AddWithValue("$d", clean);
                    cmd.Parameters.AddWithValue("$a", isAllow ? 1 : 0);
                    cmd.ExecuteNonQuery();
                });
            }
            catch { }
        }
        DnsSwitcherService.FlushWindowsDnsCacheAsync();
    }

    public void RemoveCustomRule(string domain)
    {
        string clean = NormalizeDomain(domain);
        if (string.IsNullOrEmpty(clean)) return;

        _rw.EnterWriteLock();
        try
        {
            _customBlock.Remove(clean);
            _customAllow.Remove(clean);
        }
        finally { _rw.ExitWriteLock(); }

        if (_db != null)
        {
            try
            {
                _db.Execute((conn, tx) =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "DELETE FROM shield_custom_rules WHERE domain = $d;";
                    cmd.Parameters.AddWithValue("$d", clean);
                    cmd.ExecuteNonQuery();
                });
            }
            catch { }
        }
        DnsSwitcherService.FlushWindowsDnsCacheAsync();
    }

    public void ClearTodayStats()
    {
        lock (_statsLock)
        {
            _queriesToday = 0;
            _blockedToday = 0;
            _catBlockedToday.Clear();
            _topBlocked.Clear();
            _recent.Clear();
            _statsDirty = true;
        }
        SaveStats();
    }

    public void SaveStats()
    {
        if (_db == null) return;
        string day, catJson, topJson;
        long totalQ, blockedQ;

        lock (_statsLock)
        {
            if (!_statsDirty) return;
            _statsDirty = false;
            day = _todayKey;
            totalQ = _queriesToday;
            blockedQ = _blockedToday;
            catJson = JsonSerializer.Serialize(_catBlockedToday, IpcProtocol.Json);
            var top = _topBlocked.OrderByDescending(kv => kv.Value.Hits).Take(30)
                .Select(kv => new ShieldTopDomain(kv.Key, kv.Value.Category, kv.Value.Hits)).ToList();
            topJson = JsonSerializer.Serialize(top, IpcProtocol.Json);
        }

        try
        {
            _db.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO shield_daily_stats (day, total_queries, blocked_queries, categories_json, top_json)
                    VALUES ($d, $tq, $bq, $cj, $tj)
                    ON CONFLICT(day) DO UPDATE SET
                        total_queries = excluded.total_queries,
                        blocked_queries = excluded.blocked_queries,
                        categories_json = excluded.categories_json,
                        top_json = excluded.top_json;
                    """;
                cmd.Parameters.AddWithValue("$d", day);
                cmd.Parameters.AddWithValue("$tq", totalQ);
                cmd.Parameters.AddWithValue("$bq", blockedQ);
                cmd.Parameters.AddWithValue("$cj", catJson);
                cmd.Parameters.AddWithValue("$tj", topJson);
                cmd.ExecuteNonQuery();
            });
        }
        catch { }
    }

    public void PruneOldStats(int keepDays = 90)
    {
        if (_db == null) return;
        string cutoff = DateTime.Now.Date.AddDays(-Math.Max(7, keepDays)).ToString("yyyy-MM-dd");
        try
        {
            _db.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM shield_daily_stats WHERE day < $c;";
                cmd.Parameters.AddWithValue("$c", cutoff);
                cmd.ExecuteNonQuery();
            });
        }
        catch { }
    }

    public ShieldSnapshot GetSnapshot()
    {
        ShieldConfig cfg;
        List<string> customBlock, customAllow;
        List<UrlFilterRule> urlRules;
        List<CustomFilterSource> customFilters;
        var catCounts = new Dictionary<ShieldCategory, int>();
        int totalRules = 0;

        _rw.EnterReadLock();
        try
        {
            cfg = _config.Clone();
            foreach (var kv in _sets)
            {
                catCounts[kv.Key] = kv.Value.Count;
                totalRules += kv.Value.Count;
            }
            totalRules += _customBlock.Count + _urlRules.Count(r => r.Enabled);
            customBlock = _customBlock.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            customAllow = _customAllow.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            urlRules = _urlRules.Select(r => new UrlFilterRule { Id = r.Id, Pattern = r.Pattern, Category = r.Category, Enabled = r.Enabled }).ToList();
            customFilters = _customFilters.Select(f => new CustomFilterSource
            {
                Id = f.Id, Name = f.Name, Url = f.Url, Category = f.Category,
                Enabled = f.Enabled, RuleCount = f.RuleCount, LastUpdatedUtc = f.LastUpdatedUtc
            }).ToList();
        }
        finally { _rw.ExitReadLock(); }

        long qToday, bToday;
        long antiBannerToday, urlToday, antiPornToday, hunterToday;
        List<ShieldCategoryStat> cats;
        List<ShieldTopDomain> top;
        List<DnsQueryLogItem> recent;
        List<ShieldAppStat> topApps;
        bool updating;
        string updMsg;
        DateTime? lastUpd;

        lock (_statsLock)
        {
            qToday = _queriesToday;
            bToday = _blockedToday;
            updating = _updatingLists;
            updMsg = _updateMessage;
            lastUpd = _lastListUpdateUtc;

            _catBlockedToday.TryGetValue("Ads", out long adsB);
            _catBlockedToday.TryGetValue("AppAds", out long appAdsB);
            _catBlockedToday.TryGetValue("UrlFilter", out urlToday);
            _catBlockedToday.TryGetValue("Adult", out antiPornToday);
            _catBlockedToday.TryGetValue("Hunter", out hunterToday);
            antiBannerToday = adsB + appAdsB + urlToday;

            ShieldCategory[] uiCats =
            {
                ShieldCategory.Ads, ShieldCategory.AppAds, ShieldCategory.Trackers, ShieldCategory.Malware,
                ShieldCategory.Gambling, ShieldCategory.Telemetry, ShieldCategory.Social, ShieldCategory.Adult
            };
            cats = uiCats.Select(c =>
            {
                string key = c.ToString();
                _catBlockedToday.TryGetValue(key, out long hit);
                return new ShieldCategoryStat(key, catCounts.TryGetValue(c, out int cnt) ? cnt : 0, hit);
            }).ToList();

            top = _topBlocked.OrderByDescending(kv => kv.Value.Hits).Take(12)
                .Select(kv => new ShieldTopDomain(kv.Key, kv.Value.Category, kv.Value.Hits)).ToList();
            recent = _recent.Take(120).ToList();
            topApps = _appBlockedToday.OrderByDescending(kv => kv.Value).Take(8)
                .Select(kv => new ShieldAppStat(kv.Key, kv.Value)).ToList();
        }

        var last7 = LoadLast7Days(qToday, bToday, antiBannerToday, urlToday, antiPornToday, hunterToday);

        return new ShieldSnapshot(
            cfg, totalRules, qToday, bToday, bToday * EstimatedBytesPerBlock,
            lastUpd, updating, updMsg, cats, top, recent, customBlock, customAllow,
            urlRules, customFilters, last7, topApps,
            antiBannerToday, urlToday, antiPornToday, hunterToday);
    }

    private List<ShieldDailyPoint> LoadLast7Days(long todayQ, long todayB, long todayBanner, long todayUrl, long todayPorn, long todayHunter)
    {
        var map = new Dictionary<string, ShieldDailyPoint>(StringComparer.Ordinal);
        string todayKey = DateTime.Now.ToString("yyyy-MM-dd");
        string minDay = DateTime.Now.Date.AddDays(-6).ToString("yyyy-MM-dd");

        if (_db != null)
        {
            try
            {
                _db.Query(conn =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT day, total_queries, blocked_queries, categories_json FROM shield_daily_stats WHERE day >= $m ORDER BY day ASC;";
                    cmd.Parameters.AddWithValue("$m", minDay);
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        string d = r.GetString(0);
                        long tq = r.GetInt64(1);
                        long bq = r.GetInt64(2);
                        long ads = 0, url = 0, porn = 0, hunt = 0;
                        string cj = r.IsDBNull(3) ? "" : r.GetString(3);
                        if (!string.IsNullOrEmpty(cj))
                        {
                            var cm = JsonSerializer.Deserialize<Dictionary<string, long>>(cj, IpcProtocol.Json);
                            if (cm != null)
                            {
                                cm.TryGetValue("Ads", out ads);
                                cm.TryGetValue("UrlFilter", out url);
                                cm.TryGetValue("Adult", out porn);
                                cm.TryGetValue("Hunter", out hunt);
                            }
                        }
                        map[d] = new ShieldDailyPoint(d, tq, bq, ads + url, url, porn, hunt);
                    }
                    return 0;
                });
            }
            catch { }
        }

        map[todayKey] = new ShieldDailyPoint(todayKey, todayQ, todayB, todayBanner, todayUrl, todayPorn, todayHunter);
        var list = new List<ShieldDailyPoint>(7);
        for (int i = 6; i >= 0; i--)
        {
            string k = DateTime.Now.Date.AddDays(-i).ToString("yyyy-MM-dd");
            list.Add(map.TryGetValue(k, out var pt) ? pt : new ShieldDailyPoint(k, 0, 0, 0, 0, 0, 0));
        }
        return list;
    }

    private static readonly (ShieldCategory Category, string FileName, string Url)[] OnlineSources =
    {
        (ShieldCategory.Ads, "ads-adguard.txt", "https://adguardteam.github.io/AdGuardSDNSFilter/Filters/filter.txt"),
        (ShieldCategory.Ads, "ads-adguard-ru-cis.txt", "https://filters.adtidy.org/extension/ublock/filters/1.txt"),
        (ShieldCategory.Ads, "ads-ruadlist.txt", "https://easylist-downloads.adblockplus.org/advblock.txt"),
        (ShieldCategory.Ads, "ads-hagezi-proplus.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/pro.plus-onlydomains.txt"),
        (ShieldCategory.Ads, "ads-hagezi-popup.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/popupads-onlydomains.txt"),
        (ShieldCategory.AppAds, "appads-hagezi-smarttv.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/native.samsung-onlydomains.txt"),
        (ShieldCategory.AppAds, "appads-hagezi-lg.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/native.lgwebos-onlydomains.txt"),
        (ShieldCategory.Trackers, "trackers-oisd-big.txt", "https://big.oisd.nl/domainswild2"),
        (ShieldCategory.Trackers, "trackers-pgl.txt", "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=hosts&showintro=0&mimetype=plaintext"),
        (ShieldCategory.Malware, "malware-hagezi-tif.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/tif.mini-onlydomains.txt"),
        (ShieldCategory.Malware, "malware-hagezi-fake.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/fake-onlydomains.txt"),
        (ShieldCategory.Malware, "malware-phishing.txt", "https://phishing.army/download/phishing_army_blocklist.txt"),
        (ShieldCategory.Gambling, "gambling-hagezi.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/gambling-onlydomains.txt"),
        (ShieldCategory.Telemetry, "telemetry-hagezi-win.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/native.winoffice-onlydomains.txt"),
        (ShieldCategory.DoHBypass, "doh-hagezi.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/doh-onlydomains.txt"),
    };

    /// <summary>Barcha 9 ta Terminator onlayn filtr ro'yxatini parallel yuklab keshlaydi (~400k+ domen).</summary>
    public async Task<(bool Ok, int AddedDomains, string Message)> UpdateOnlineListsAsync(CancellationToken ct = default)
    {
        lock (_statsLock)
        {
            if (_updatingLists) return (false, 0, "Already updating");
            _updatingLists = true;
            _updateMessage = "Downloading 9 Terminator lists...";
        }

        int totalLoaded = 0;
        int okSources = 0;
        try
        {
            Directory.CreateDirectory(_listsDir);
            var tasks = OnlineSources.Select(async src =>
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, src.Url);
                    req.Headers.UserAgent.ParseAdd("Mozilla/5.0 NetMeter/3.1");
                    using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) return (src.Category, List: (List<string>?)null);

                    string raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    var parsed = ParseBlocklistText(raw);
                    if (parsed.Count == 0) return (src.Category, List: (List<string>?)null);

                    string file = Path.Combine(_listsDir, src.FileName);
                    await File.WriteAllLinesAsync(file, parsed, ct).ConfigureAwait(false);
                    return (src.Category, List: (List<string>?)parsed);
                }
                catch { return (src.Category, List: (List<string>?)null); }
            }).ToArray();

            var results = await Task.WhenAll(tasks).ConfigureAwait(false);

            _rw.EnterWriteLock();
            try
            {
                foreach (var r in results)
                {
                    if (r.List == null) continue;
                    var set = _sets[r.Category];
                    foreach (string d in r.List) set.Add(d);
                    totalLoaded += r.List.Count;
                    okSources++;
                }
            }
            finally { _rw.ExitWriteLock(); }

            // Aqlli Anti-Porn yoniq bo'lsa HaGeZi NSFW 85k+ ro'yxatini ham yuklaymiz
            bool wantNsfw;
            List<CustomFilterSource> customEnabled;
            _rw.EnterReadLock();
            try
            {
                wantNsfw = _config.SmartAntiPorn || _config.BlockAdult;
                customEnabled = _customFilters.Where(f => f.Enabled).ToList();
            }
            finally { _rw.ExitReadLock(); }

            if (wantNsfw)
            {
                int nsfwCnt = await DownloadNsfwListAsync(ct).ConfigureAwait(false);
                if (nsfwCnt > 0) { totalLoaded += nsfwCnt; okSources++; }
            }

            foreach (var cf in customEnabled)
            {
                int cfCnt = await DownloadSingleCustomFilterAsync(cf, ct).ConfigureAwait(false);
                if (cfCnt > 0) { totalLoaded += cfCnt; okSources++; }
            }

            if (okSources > 0)
            {
                DateTime now = DateTime.UtcNow;
                lock (_statsLock)
                {
                    _lastListUpdateUtc = now;
                    _updateMessage = $"+{totalLoaded:N0} rules ({okSources}/{OnlineSources.Length})";
                }
                SaveMeta("last_list_update", now.ToString("O"));
                SyncBrowserExtensionSafe();
                DnsSwitcherService.FlushWindowsDnsCacheAsync();
                return (true, totalLoaded, _updateMessage);
            }
            else
            {
                lock (_statsLock) _updateMessage = "Offline — built-in + Hunter active";
                return (false, 0, "Offline");
            }
        }
        finally
        {
            lock (_statsLock) _updatingLists = false;
        }
    }

    private void LoadCachedOnlineLists()
    {
        if (!Directory.Exists(_listsDir)) return;
        foreach (var src in OnlineSources)
        {
            LoadCachedFile(Path.Combine(_listsDir, src.FileName), src.Category);
        }
        LoadCachedFile(Path.Combine(_listsDir, "adult-hagezi-nsfw.txt"), ShieldCategory.Adult);

        // Foydalanuvchi qo'shgan Custom Filter URL kesh fayllarini yuklash
        try
        {
            foreach (string cf in Directory.EnumerateFiles(_listsDir, "custom-*.txt"))
                LoadCachedFile(cf, ShieldCategory.Ads);
        }
        catch { }
    }

    private void LoadCachedFile(string file, ShieldCategory cat)
    {
        if (!File.Exists(file)) return;
        try
        {
            var lines = File.ReadLines(file);
            _rw.EnterWriteLock();
            try
            {
                var set = _sets[cat];
                foreach (string line in lines)
                {
                    string d = NormalizeDomain(line);
                    if (!string.IsNullOrEmpty(d) && d.Contains('.')) set.Add(d);
                }
            }
            finally { _rw.ExitWriteLock(); }
        }
        catch { }
    }

    /// <summary>Hosts (0.0.0.0 dom), AdGuard (||dom^ / @@||dom^), wildcard (*.dom) va oddiy domen ro'yxatlarini pars qiladi.</summary>
    public static List<string> ParseBlocklistText(string text)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exceptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var sr = new StringReader(text);
        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            var span = line.AsSpan().Trim();
            if (span.IsEmpty) continue;
            char first = span[0];
            if (first is '#' or '!' or '[' or '/') continue;

            // AdGuard/ABP istisno qoidasi: @@||good.com^
            if (span.StartsWith("@@||"))
            {
                if (TryExtractPureAdblockDomain(span.Slice(4), out string exc))
                    exceptions.Add(exc);
                continue;
            }
            if (first == '@') continue;

            // Adblock / AdGuard formati: faqat toza domen qoidalari (||doubleclick.net^), yo'l (/path) qoidalarisiz!
            if (span.StartsWith("||"))
            {
                if (TryExtractPureAdblockDomain(span.Slice(2), out string d))
                    result.Add(d);
                continue;
            }

            // Izohni kesish
            int hash = span.IndexOf('#');
            if (hash >= 0) span = span.Slice(0, hash).Trim();
            if (span.IsEmpty) continue;

            // Hosts formati: 0.0.0.0 example.com yoki 127.0.0.1 example.com
            int ws = span.IndexOfAny(' ', '\t');
            string candidate;
            if (ws > 0)
            {
                var rest = span.Slice(ws + 1).Trim();
                int ws2 = rest.IndexOfAny(' ', '\t');
                candidate = (ws2 > 0 ? rest.Slice(0, ws2) : rest).ToString();
            }
            else
            {
                candidate = span.ToString();
            }

            if (candidate.StartsWith("*.", StringComparison.Ordinal))
                candidate = candidate[2..];

            string clean = NormalizeDomain(candidate);
            if (IsValidBlockDomain(clean)) result.Add(clean);
        }

        if (exceptions.Count > 0)
            result.ExceptWith(exceptions);
        return result.ToList();
    }

    private static bool TryExtractPureAdblockDomain(ReadOnlySpan<char> body, out string domain)
    {
        domain = "";
        int caret = body.IndexOf('^');
        if (caret <= 0) return false;
        // Agar domen va ^ orasida / yoki * bo'lsa, u URL-yo'l qoidasi (butun saytni bloklamaymiz!)
        var domSpan = body.Slice(0, caret);
        if (domSpan.IndexOfAny('/', '*', '?') >= 0) return false;
        // ^ dan keyin / kelsa ham URL-yo'l qoidasi (masalan ||yandex.ru^/ads)
        if (caret + 1 < body.Length && body[caret + 1] == '/') return false;

        string d = NormalizeDomain(domSpan.ToString());
        if (!IsValidBlockDomain(d)) return false;
        domain = d;
        return true;
    }

    public static string NormalizeDomain(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim().Trim('.').ToLowerInvariant();
        if (s.StartsWith("http://", StringComparison.Ordinal)) s = s[7..];
        else if (s.StartsWith("https://", StringComparison.Ordinal)) s = s[8..];
        int slash = s.IndexOf('/');
        if (slash >= 0) s = s[..slash];
        int colon = s.IndexOf(':');
        if (colon >= 0) s = s[..colon];
        return s.Trim('.');
    }

    private static bool IsValidBlockDomain(string d)
    {
        if (d.Length < 4 || d.Length > 253 || !d.Contains('.')) return false;
        if (d is "localhost" or "localhost.localdomain" or "local" or "broadcasthost" or "0.0.0.0") return false;
        foreach (char c in d)
            if (!(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-' or '_'))
                return false;
        return true;
    }

    private void SaveMeta(string key, string value)
    {
        if (_db == null) return;
        try
        {
            _db.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR REPLACE INTO shield_meta (key, value) VALUES ($k, $v);";
                cmd.Parameters.AddWithValue("$k", key);
                cmd.Parameters.AddWithValue("$v", value);
                cmd.ExecuteNonQuery();
            });
        }
        catch { }
    }

    private void SeedBuiltInLists()
    {
        AddBuiltIn(ShieldCategory.Ads, new[]
        {
            "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com",
            "pagead2.googlesyndication.com", "tpc.googlesyndication.com", "ads.youtube.com", "partnerad.l.google.com",
            "2mdn.net", "adnxs.com", "criteo.com", "criteo.net", "taboola.com", "outbrain.com",
            "rubiconproject.com", "pubmatic.com", "openx.net", "amazon-adsystem.com", "aax.amazon-adsystem.com",
            "an.yandex.ru", "adfox.yandex.ru", "ads.yandex.ru", "yandexadexchange.net", "bs.yandex.ru",
            "ads.vk.com", "target.my.com", "ad.mail.ru", "r.mail.ru", "adriver.ru", "begun.ru",
            "marketgid.com", "mgid.com", "rtbhouse.com", "propellerads.com", "popads.net", "popcash.net",
            "exoclick.com", "revcontent.com", "media.net", "casalemedia.com", "smartadserver.com",
            "serving-sys.com", "moatads.com", "advertising.com", "bidswitch.net", "sharethrough.com",
            "indexww.com", "lijit.com", "yieldmo.com", "triplelift.com", "teads.tv", "spotxchange.com",
            "springserve.com", "adform.net", "flashtalking.com", "sizmek.com", "carbonads.net",
            "buysellads.com", "adroll.com", "adzerk.net", "inmobi.com", "smaato.net", "ironsrc.com",
            "tapjoy.com", "fyber.com", "kargo.com", "gumgum.com", "nativo.com", "undertone.com",
            "conversantmedia.com", "doubleverify.com", "adsafeprotected.com", "33across.com",
            "sonobi.com", "sovrn.com", "rhythmone.com", "contextweb.com", "zemanta.com", "dianomi.com",
            "ads.tiktok.com", "ads.facebook.com", "ads.twitter.com", "ads.reddit.com", "ads.pinterest.com",
            "ads.linkedin.com", "ads.snapchat.com", "adcolony.com", "applovin.com", "unityads.unity3d.com",
            "vungle.com", "chartboost.com", "mopub.com", "startappservice.com", "admob.com",
            "ads.google.com", "afs.googlesyndication.com", "imasdk.googleapis.com", "fundingchoicesmessages.google.com",
            "ads.yahoo.com", "gemini.yahoo.com", "ads.msn.com", "adnxs-simple.com", "pubads.g.doubleclick.net",
            "securepubads.g.doubleclick.net", "googleads.g.doubleclick.net", "static.ads-twitter.com",
            "adclick.g.doubleclick.net", "ad.doubleclick.net", "cm.g.doubleclick.net", "mediavisor.doubleclick.net",
            "adserver.adtechus.com", "adtech.de", "zedo.com", "chitika.net", "infolinks.com", "clicksor.com",
            "adsterra.com", "highperformanceformat.com", "a-ads.com", "coinzilla.com", "trafficjunky.net",
            "juicyads.com", "plugrush.com", "hilltopads.net", "adcash.com", "clickadu.com", "richpush.co",
            "evadav.com", "pushground.com", "zeropark.com", "voluum.com", "directadvert.ru", "tizerlady.ru",
            // MDH / Yandex / RTB / SSP / Popunder reklama tarmoqlari
            "yabs.yandex.ru", "yabs.yandex.com", "yabs.yandex.uz", "yabs.yandex.kz", "yabs.yandex.by",
            "an.yandex.com", "an.yandex.uz", "an.yandex.kz", "an.yandex.by",
            "awaps.yandex.ru", "awaps.yandex.net", "kiks.yandex.ru", "bs-meta.yandex.ru",
            "dsp.yandex.ru", "ssp.yandex.ru", "rtb.yandex.ru", "strm-rad.yandex.ru",
            "adfox.ru", "ads.adfox.ru", "banners.adfox.ru", "content.adfox.ru", "matchid.adfox.yandex.ru",
            "pugovka.cc", "onetarget.ru", "admatic.com.tr", "adhigh.net", "admon.pro",
            "weborama-tech.ru", "weborama.fr", "dynotech.io", "intent.ai", "uuidksinc.net",
            "rmp.rakuten.com", "rtb.mts.ru", "linkssp.ru", "al-adtech.com", "dsp.nt.technology",
            "adsp.io", "bumlam.com", "otm-r.com", "gonet-ads.com", "upravel.com", "adx.opera.com",
            "rtbwave.com", "ttarget.ru", "aidata.io", "rutarget.ru", "betweendigital.com", "betweenx.com",
            "buzzoola.com", "nativeroll.tv", "viqeo.tv", "soloway.ru", "segmento.ru",
            "dsp-rambler.ru", "ad.rambler.ru", "kraken.rambler.ru", "sync.rambler.ru",
            "relap.io", "smi2.ru", "24smi.info", "lentainform.com", "gnezdo.ru", "trafmag.com",
            "hybrid.ai", "astralab.ru", "amberdata.ru", "getintent.com", "rtmark.net", "pushprofit.ru",
            "tovarro.com", "idealmedia.io", "rs.mail.ru", "use-application-dns.net",
            // Video / Translyatsiya Pre-Roll (VAST/VPAID) reklama tarmoqlari
            "videonow.ru", "uniontraff.com", "beseed.ru", "seedr.com", "boeseed.com", "viboom.com",
            "adskeeper.co.uk", "adskeeper.com", "moevideo.biz", "playstream.media", "videoroll.net",
            "vidigital.ru", "gpt.mail.ru", "r.mradx.net", "cdn.exosrv.com", "syndication.exoclick.com",
            "a.realsrv.com", "a.magsrv.com", "tsyndicate.com", "adspyglass.com", "asg.vid",
            "alexametrics.com", "clksite.com", "advombat.ru", "mixadvert.com", "advertur.ru",
            "redtram.com", "actionteaser.ru", "teaser.net", "tizer.net", "rtb-media.ru",
            "adbetnet.com", "kcdn.click", "pladform.ru",
            // Qo'shimcha MDH / O'zbekiston / Rutube / Sber / Ozon / Wildberries / Kino reklamalari
            "sberads.ru", "ads.ozon.ru", "ad.rutube.ru", "ads.rutube.ru", "a.wb.ru", "ads.wildberries.ru",
            "adv.uz", "banner.uz", "ads.mover.uz", "ad.tas-ix.uz", "reklama.uz",
            "getadmiral.com", "blockadblock.com", "fuckadblock.com", "adblockanalytics.com"
        });

        // Windows 11 Start/Widgets/Spotlight, Spotify, Viber, Skype, uTorrent va Smart TV ilova reklamalari
        AddBuiltIn(ShieldCategory.AppAds, new[]
        {
            // Spotify Desktop Audio/Banner reklamalari (musiqa oqimiga tegmasdan!)
            "ads-fa.spotify.com", "adeventtracker.spotify.com", "analytics.spotify.com",
            "log.spotify.com", "log2.spotify.com", "pixel.spotify.com", "crashdump.spotify.com",
            // Windows 11 Start / Lockscreen / Widgets / MSN / Skype / Bing reklamalari
            "ads.msn.com", "ads1.msn.com", "ads2.msn.com", "a.ads1.msn.com", "a.ads2.msn.com",
            "ac3.msn.com", "rad.msn.com", "flex.msn.com", "arc.msn.com", "c.msn.com",
            "ris.api.iris.microsoft.com", "ads.skype.com", "adnexus.net", "ads.bing.com",
            // Desktop & Electron / uTorrent / Viber / Smart TV (Samsung/LG/Android TV) reklamalari
            "ads.viber.com", "ads.aws.viber.com", "ads.utorrent.com", "ads.bittorrent.com",
            "samsungads.com", "ad.samsungadhub.com", "config.samsungads.com", "gpm.samsungqbe.com",
            "lgad.cjpowercast.com", "ngfts.lge.com", "ad.lgappstv.com", "yumenetworks.com",
            "ads.roku.com", "display.ravm.tv", "ads.flurry.com"
        });

        AddBuiltIn(ShieldCategory.Trackers, new[]
        {
            "google-analytics.com", "analytics.google.com", "ssl.google-analytics.com", "www.google-analytics.com",
            "googletagmanager.com", "googletagservices.com", "hotjar.com", "hotjar.io", "mixpanel.com",
            "segment.io", "segment.com", "amplitude.com", "fullstory.com", "mouseflow.com", "crazyegg.com",
            "clarity.ms", "newrelic.com", "nr-data.net", "bam.nr-data.net", "bugsnag.com", "branch.io",
            "appsflyer.com", "adjust.com", "kochava.com", "singular.net", "braze.com", "clevertap.com",
            "onesignal.com", "hs-analytics.net", "hs-scripts.com", "hsforms.net", "marketo.net", "mktoresp.com",
            "pardot.com", "omtrdc.net", "demdex.net", "krxd.net", "bluekai.com", "exelator.com", "rlcdn.com",
            "tapad.com", "liveramp.com", "lotame.com", "crwdcntrl.net", "quantserve.com", "scorecardresearch.com",
            "pixel.facebook.com", "an.facebook.com", "tr.snapchat.com", "analytics.tiktok.com",
            "mon.tiktokv.com", "log.tiktokv.com", "bat.bing.com", "analytics.twitter.com", "pixel.wp.com",
            "stats.wp.com", "mc.yandex.ru", "mc.yandex.com", "metrica.yandex.com", "appmetrica.yandex.ru",
            "top-fwz1.mail.ru", "top.mail.ru", "counter.yadro.ru", "counter.rambler.ru", "vk-analytics.ru",
            "log.pinterest.com", "ct.pinterest.com", "px.ads.linkedin.com", "snap.licdn.com",
            "chartbeat.com", "chartbeat.net", "parsely.com", "kissmetrics.com", "heap.io", "heapanalytics.com",
            "optimizely.com", "vwo.com", "visualwebsiteoptimizer.com", "pingdom.net", "rum-static.pingdom.net",
            "matomo.cloud", "plausible.io", "fathomdns.com", "snowplowanalytics.com", "mparticle.com",
            "tealiumiq.com", "tiqcdn.com", "ensighten.com", "adobedtm.com", "2o7.net", "everesttech.net",
            "agkn.com", "eyeota.net", "mookie1.com", "rfihub.com", "simpli.fi", "mathtag.com", "turn.com",
            "w55c.net", "bidr.io", "adsymptotic.com", "stickyadstv.com", "narrative.io", "permutive.com",
            "mc.yandex.uz", "mc.yandex.kz", "mc.yandex.by", "smartcallback.ru", "tns-counter.ru",
            "beacons.gvt2.com", "beacons2.gvt2.com", "beacons3.gvt2.com", "beacons4.gvt2.com", "beacons5.gvt2.com",
            "beacons.gcp.gvt2.com", "b1.nel.goog", "dr.yandex.net"
        });

        AddBuiltIn(ShieldCategory.Telemetry, new[]
        {
            "vortex.data.microsoft.com", "vortex-win.data.microsoft.com", "telecommand.telemetry.microsoft.com",
            "oca.telemetry.microsoft.com", "sqm.telemetry.microsoft.com", "watson.telemetry.microsoft.com",
            "watson.ppe.telemetry.microsoft.com", "settings-win.data.microsoft.com", "self.events.data.microsoft.com",
            "v10.events.data.microsoft.com", "v20.events.data.microsoft.com", "umwatsonc.events.data.microsoft.com",
            "browser.events.data.msn.com", "telemetry.microsoft.com", "diagnostics.support.microsoft.com",
            "statsfe2.ws.microsoft.com", "compatexchange.cloudapp.net", "feedback.windows.com",
            "feedback.microsoft-hohm.com", "ceuswatcab01.blob.core.windows.net", "ceuswatcab02.blob.core.windows.net",
            "eaus2watcab01.blob.core.windows.net", "eaus2watcab02.blob.core.windows.net",
            "telemetry.nvidia.com", "events.gfe.nvidia.com", "gfwsl.geforce.com", "services.gfe.nvidia.com",
            "telemetry.dropbox.com", "metrics.icloud.com", "xp.apple.com", "securemetrics.apple.com",
            "data.mistat.xiaomi.com", "tracking.miui.com", "ad.xiaomi.com", "sdkconfig.ad.xiaomi.com",
            "metrics.data.hicloud.com", "logservice.hicloud.com", "logbak.hicloud.com",
            "telemetry.mozilla.org", "incoming.telemetry.mozilla.org", "shavar.services.mozilla.com",
            "metrics.opera.com", "sitecheck2.opera.com", "cc-api-data.adobe.io", "prod.adobegenuine.com",
            "telemetry.avast.com", "analytics.ff.avast.com", "telemetry.appex.bing.net",
            "mobile.events.data.microsoft.com", "functional.events.data.microsoft.com", "aria.microsoft.com",
            "pipe.aria.microsoft.com", "nexusrules.officeapps.live.com", "nexus.officeapps.live.com",
            "telemetry.sdk.qcloud.com", "app-measurement.com", "firebaselogging-pa.googleapis.com"
        });

        AddBuiltIn(ShieldCategory.Malware, new[]
        {
            "coinhive.com", "coin-hive.com", "authedmine.com", "cryptoloot.pro", "crypto-loot.com",
            "minero.cc", "webminepool.com", "jsecoin.com", "mineralt.io", "deepminer.net", "ppoi.org",
            "monerominer.rocks", "ad-maven.com", "admaven.com", "pushame.com", "pushwelcome.com",
            "onclickalgo.com", "onclickclear.com", "reimageplus.com", "mackeeper.com",
            "pc-cleaner.com", "cleanmypc.com", "driver-booster-pro.com", "malware-check.disconnect.me",
            "testsafebrowsing.appspot.com", "eicar.org", "phishing.testcategory.com", "webmine.cz",
            "cryptonight.wasm", "papoto.com", "load.jsecoin.com", "browsermine.com", "bmst.pw",
            "coinnebula.com", "minr.pw", "afminer.com", "coinerra.com", "ad-score.com", "onclickmax.com",
            "onclkds.com", "deloplen.com", "propu.sh", "pushwhy.com", "pushno.com", "notifpush.com"
        });

        AddBuiltIn(ShieldCategory.Social, new[]
        {
            "tiktok.com", "tiktokv.com", "tiktokcdn.com", "instagram.com", "cdninstagram.com",
            "facebook.com", "fbcdn.net", "fb.com", "messenger.com", "twitter.com", "x.com", "twimg.com",
            "reddit.com", "redd.it", "redditmedia.com", "snapchat.com", "sc-cdn.net",
            "pinterest.com", "pinimg.com", "vk.com", "vk.me", "ok.ru", "twitch.tv", "threads.net"
        });

        AddBuiltIn(ShieldCategory.Adult, new[]
        {
            "pornhub.com", "phncdn.com", "xvideos.com", "xnxx.com", "xhamster.com", "redtube.com",
            "youporn.com", "tube8.com", "spankbang.com", "chaturbate.com", "onlyfans.com",
            "stripchat.com", "bongacams.com", "livejasmin.com", "cam4.com", "eporner.com",
            "beeg.com", "brazzers.com", "realitykings.com", "naughtyamerica.com", "rule34.xxx"
        });

        // Qimor, bukmeker, kazino, stavka va firibgar/shubhali saytlar bazasi
        AddBuiltIn(ShieldCategory.Gambling, new[]
        {
            "1xbet.com", "1xbet.uz", "1xbet.kz", "1xstavka.ru", "mostbet.com", "mostbet.uz",
            "melbet.com", "melbet.ru", "melbet.uz", "linebet.com", "pin-up.com", "pin-up.casino",
            "pinup.bet", "parimatch.com", "parimatch.ru", "fonbet.ru", "fonbet.com", "winline.ru",
            "betwinner.com", "bet365.com", "1win.pro", "1win.xyz", "1win.com", "olimp.bet",
            "olimpbet.kz", "betboom.ru", "ligastavok.ru", "marathonbet.com", "betcity.ru",
            "favbet.com", "leon.ru", "leonbets.com", "vavada.com", "azino777.com", "joycasino.com",
            "casino-x.com", "vulkanvegas.com", "vulkan.bet", "playfortuna.com", "pokerstars.com",
            "ggpoker.com", "pokerdom.com", "stake.com", "bc.game", "roobet.com", "rollbit.com",
            "888casino.com", "888sport.com", "unibet.com", "bwin.com", "williamhill.com",
            "draftkings.com", "fanduel.com", "csgoroll.com", "csgoempire.com", "hellcase.com",
            "forcedrop.gg", "key-drop.com", "skin.club", "sol.casino", "fresh.casino", "rox.casino",
            "jet.casino", "riobet.com", "catcasino.com", "daddy.casino", "gama.casino"
        });

        // Brauzerlar (Yandex, Chrome, Edge, Firefox) DNS Qalqonni DoH orqali aylanib o'tmasligi uchun
        AddBuiltIn(ShieldCategory.DoHBypass, new[]
        {
            "use-application-dns.net", "mask.icloud.com", "mask-h2.icloud.com",
            "dns.google", "dns.google.com", "cloudflare-dns.com", "chrome.cloudflare-dns.com",
            "mozilla.cloudflare-dns.com", "one.one.one.one", "security.cloudflare-dns.com",
            "dns.yandex.ru", "common.dot.dns.yandex.net", "safe.dot.dns.yandex.net",
            "family.dot.dns.yandex.net", "doh.opendns.com", "dns.quad9.net", "dns9.quad9.net",
            "dns.adguard.com", "dns.adguard-dns.com", "dns.nextdns.io", "doh.dns.sb",
            "dns.alidns.com", "doh.pub", "dns.switch.ch", "doh.cleanbrowsing.org",
            "freedns.controld.com", "sky.rethinkdns.com", "doh.mullvad.net", "dns.mullvad.net"
        });
    }

    private void AddBuiltIn(ShieldCategory cat, IEnumerable<string> domains)
    {
        var set = _sets[cat];
        foreach (string d in domains)
        {
            string clean = NormalizeDomain(d);
            if (!string.IsNullOrEmpty(clean)) set.Add(clean);
        }
    }
}

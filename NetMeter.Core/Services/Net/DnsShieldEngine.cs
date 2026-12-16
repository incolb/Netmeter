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
    Custom
}

public sealed class ShieldConfig
{
    public bool Enabled { get; set; } = true;
    public bool BlockAds { get; set; } = true;
    public bool BlockTrackers { get; set; } = true;
    public bool BlockMalware { get; set; } = true;
    public bool BlockTelemetry { get; set; } = true;
    public bool BlockSocial { get; set; }
    public bool BlockAdult { get; set; }
    public bool BlockTlsSni { get; set; } = true;
    public bool BlockQuic { get; set; } = true;
    public string ActiveDnsPreset { get; set; } = "auto";

    public ShieldConfig Clone() => new()
    {
        Enabled = Enabled,
        BlockAds = BlockAds,
        BlockTrackers = BlockTrackers,
        BlockMalware = BlockMalware,
        BlockTelemetry = BlockTelemetry,
        BlockSocial = BlockSocial,
        BlockAdult = BlockAdult,
        BlockTlsSni = BlockTlsSni,
        BlockQuic = BlockQuic,
        ActiveDnsPreset = ActiveDnsPreset ?? "auto"
    };
}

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
    List<string> CustomAllow);

public sealed record ShieldDecision(bool Blocked, ShieldCategory? Category);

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
    private readonly Dictionary<ShieldCategory, HashSet<string>> _sets = new();
    private readonly HashSet<string> _customBlock = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _customAllow = new(StringComparer.OrdinalIgnoreCase);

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

    public bool IsEnabled
    {
        get
        {
            _rw.EnterReadLock();
            try { return _config.Enabled; }
            finally { _rw.ExitReadLock(); }
        }
    }

    public bool BlockTlsSni
    {
        get
        {
            _rw.EnterReadLock();
            try { return _config.Enabled && _config.BlockTlsSni; }
            finally { _rw.ExitReadLock(); }
        }
    }

    public bool BlockQuic
    {
        get
        {
            _rw.EnterReadLock();
            try { return _config.Enabled && _config.BlockQuic; }
            finally { _rw.ExitReadLock(); }
        }
    }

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
                            try { _config = loaded; }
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

        ShieldCategory? matchedCat = null;
        bool blocked = false;
        bool shieldOn;

        _rw.EnterReadLock();
        try
        {
            shieldOn = _config.Enabled;
            if (shieldOn)
            {
                if (MatchesSet(_customAllow, clean))
                {
                    blocked = false;
                }
                else if (MatchesSet(_customBlock, clean))
                {
                    blocked = true;
                    matchedCat = ShieldCategory.Custom;
                }
                else
                {
                    matchedCat = FindCategoryMatchLocked(clean);
                    blocked = matchedCat.HasValue;
                }
            }
        }
        finally { _rw.ExitReadLock(); }

        RecordEvent(clean, app, queryType, blocked, matchedCat, source);
        return new ShieldDecision(blocked, matchedCat);
    }

    /// <summary>Faqat tekshirish (statistikaga yozmasdan — test va SNI tezkor tekshiruv uchun).</summary>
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
            if (MatchesSet(_customBlock, clean)) return new ShieldDecision(true, ShieldCategory.Custom);
            var cat = FindCategoryMatchLocked(clean);
            return new ShieldDecision(cat.HasValue, cat);
        }
        finally { _rw.ExitReadLock(); }
    }

    private ShieldCategory? FindCategoryMatchLocked(string domain)
    {
        if (_config.BlockMalware && MatchesSet(_sets[ShieldCategory.Malware], domain)) return ShieldCategory.Malware;
        if (_config.BlockAds && MatchesSet(_sets[ShieldCategory.Ads], domain)) return ShieldCategory.Ads;
        if (_config.BlockTrackers && MatchesSet(_sets[ShieldCategory.Trackers], domain)) return ShieldCategory.Trackers;
        if (_config.BlockTelemetry && MatchesSet(_sets[ShieldCategory.Telemetry], domain)) return ShieldCategory.Telemetry;
        if (_config.BlockSocial && MatchesSet(_sets[ShieldCategory.Social], domain)) return ShieldCategory.Social;
        if (_config.BlockAdult && MatchesSet(_sets[ShieldCategory.Adult], domain)) return ShieldCategory.Adult;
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
            }

            _queriesToday++;
            if (blocked)
            {
                _blockedToday++;
                _catBlockedToday[catName] = _catBlockedToday.TryGetValue(catName, out long c) ? c + 1 : 1;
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
        _rw.EnterWriteLock();
        try { _config = cfg.Clone(); }
        finally { _rw.ExitWriteLock(); }

        SaveMeta("config", JsonSerializer.Serialize(_config, IpcProtocol.Json));
        DnsSwitcherService.FlushWindowsDnsCacheAsync();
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

    public ShieldSnapshot GetSnapshot()
    {
        ShieldConfig cfg;
        List<string> customBlock, customAllow;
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
            totalRules += _customBlock.Count;
            customBlock = _customBlock.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            customAllow = _customAllow.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }
        finally { _rw.ExitReadLock(); }

        long qToday, bToday;
        List<ShieldCategoryStat> cats;
        List<ShieldTopDomain> top;
        List<DnsQueryLogItem> recent;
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

            ShieldCategory[] uiCats =
            {
                ShieldCategory.Ads, ShieldCategory.Trackers, ShieldCategory.Malware,
                ShieldCategory.Telemetry, ShieldCategory.Social, ShieldCategory.Adult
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
        }

        return new ShieldSnapshot(
            cfg, totalRules, qToday, bToday, bToday * EstimatedBytesPerBlock,
            lastUpd, updating, updMsg, cats, top, recent, customBlock, customAllow);
    }

    private static readonly (ShieldCategory Category, string FileName, string Url)[] OnlineSources =
    {
        (ShieldCategory.Ads, "ads-adguard.txt", "https://adguardteam.github.io/AdGuardSDNSFilter/Filters/filter.txt"),
        (ShieldCategory.Ads, "ads-hagezi-pro.txt", "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/pro-onlydomains.txt"),
        (ShieldCategory.Trackers, "trackers-oisd-big.txt", "https://big.oisd.nl/domainswild2"),
        (ShieldCategory.Trackers, "trackers-pgl.txt", "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=hosts&showintro=0&mimetype=plaintext"),
        (ShieldCategory.Malware, "malware-phishing.txt", "https://phishing.army/download/phishing_army_blocklist.txt"),
    };

    /// <summary>Onlayn AdGuard / EasyPrivacy / Phishing blok-ro'yxatlarini yuklab keshlaydi.</summary>
    public async Task<(bool Ok, int AddedDomains, string Message)> UpdateOnlineListsAsync(CancellationToken ct = default)
    {
        lock (_statsLock)
        {
            if (_updatingLists) return (false, 0, "Already updating");
            _updatingLists = true;
            _updateMessage = "Downloading filter lists...";
        }

        int totalLoaded = 0;
        int okSources = 0;
        try
        {
            Directory.CreateDirectory(_listsDir);
            foreach (var src in OnlineSources)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, src.Url);
                    req.Headers.UserAgent.ParseAdd("NetMeter/3.0");
                    using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) continue;

                    string raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    var parsed = ParseBlocklistText(raw);
                    if (parsed.Count == 0) continue;

                    string file = Path.Combine(_listsDir, src.FileName);
                    await File.WriteAllLinesAsync(file, parsed, ct).ConfigureAwait(false);

                    _rw.EnterWriteLock();
                    try
                    {
                        var set = _sets[src.Category];
                        foreach (string d in parsed) set.Add(d);
                    }
                    finally { _rw.ExitWriteLock(); }

                    totalLoaded += parsed.Count;
                    okSources++;
                }
                catch { }
            }

            if (okSources > 0)
            {
                DateTime now = DateTime.UtcNow;
                lock (_statsLock)
                {
                    _lastListUpdateUtc = now;
                    _updateMessage = $"+{totalLoaded:N0} domains ({okSources}/{OnlineSources.Length})";
                }
                SaveMeta("last_list_update", now.ToString("O"));
                DnsSwitcherService.FlushWindowsDnsCacheAsync();
                return (true, totalLoaded, _updateMessage);
            }
            else
            {
                lock (_statsLock) _updateMessage = "Offline — using built-in lists";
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
            string file = Path.Combine(_listsDir, src.FileName);
            if (!File.Exists(file)) continue;
            try
            {
                var lines = File.ReadLines(file);
                _rw.EnterWriteLock();
                try
                {
                    var set = _sets[src.Category];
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
            "pagead2.googlesyndication.com", "tpc.googlesyndication.com", "ads.youtube.com",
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
            "tovarro.com", "idealmedia.io", "rs.mail.ru", "use-application-dns.net"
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

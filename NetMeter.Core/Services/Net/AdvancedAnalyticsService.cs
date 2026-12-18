using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace TrafficMonitor.Services.Net;

// ==================== DTOs & Models ====================

public sealed record CategoryUsageSlice(string Category, long Bytes, List<(string App, long Bytes)> TopApps);
public sealed record DownloadHistoryItem(long Id, string App, string Site, long Bytes, double DurationSec, double AvgBps, DateTime FinishedUtc);
public sealed record IdleUsageItem(string App, long DownBytes, long UpBytes) { public long Total => DownBytes + UpBytes; }
public sealed record StreamReadinessInfo(bool Ready4kHdr, bool Ready1080p60, bool ReadyZoomHd, bool ReadyCloudGaming, string Summary, double DownMbps, double UpMbps, double PingMs);
public sealed record WrappedSummary(string MonthLabel, long TotalBytes, long DownBytes, long UpBytes, string PeakDay, long PeakDayBytes, List<(string Name, long Bytes)> Top3Apps, long AdsBlocked, double SavedMb, double SavedMinutes);
public sealed record ShieldSavingsInfo(long BlockedQueries, double SavedMb, double SavedMinutes);
public sealed record AppBehaviorPassport(string App, string Category, DateTime? FirstSeenDate, int ActiveDays, long TotalBytes, List<string> TopDomains, List<int> ActivePorts, int PlaintextHttpCount, string RiskLevel, string RiskReason);
public sealed record TrackerGraphLink(string SourceAppOrSite, string TrackerNetwork, long HitsOrBytes);
public sealed record IspQualityPassport(string IspName, double PromisedDownMbps, double PromisedUpMbps, double ActualAvgDownMbps, double ActualAvgUpMbps, double AvgPingMs, double UptimePercent30d, int OutageCount30d, int SampleCount, double DeliveryRatioPct, string Grade, string Verdict);
public sealed record SmartInsightItem(string Id, string Severity, string Title, string Detail, string ActionLabel, string ActionKind, string Target);

/// <summary>#11 Ilovalarni avtomatik toifalarga ajratish (Sunburst & Pasport).</summary>
public static class AppCategoryCatalog
{
    private static readonly (string Category, string[] Tokens)[] Rules =
    {
        ("Brauzerlar", new[] { "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "browser", "yandex", "safari", "waterfox", "tor" }),
        ("Video & Strim", new[] { "vlc", "mpv", "obs", "obs64", "spotify", "netflix", "twitch", "potplayer", "kodi", "stremio", "plex", "youtube" }),
        ("O'yinlar", new[] { "steam", "epicgames", "riot", "valorant", "cs2", "dota2", "gta", "minecraft", "javaw", "battle.net", "eaapp", "ubisoft", "roblox", "pubg", "warthunder", "worldoftanks", "origin" }),
        ("Messenjer", new[] { "telegram", "discord", "whatsapp", "slack", "teams", "zoom", "skype", "viber", "signal", "element" }),
        ("Ish & Bulut", new[] { "code", "devenv", "rider", "git", "dotnet", "node", "python", "docker", "onedrive", "dropbox", "googledrive", "megasync", "figma", "notion", "postman", "antigravity", "cursor", "claude", "revit", "acad", "blender" }),
        ("Tizim", new[] { "svchost", "system", "windows", "searchhost", "msmpeng", "tiworker", "wuauclt", "delivery", "background", "spoolsv", "lsass", "ntoskrnl", "wininit", "netmeter" })
    };

    public static string Categorize(string? appName)
    {
        if (string.IsNullOrWhiteSpace(appName)) return "Boshqa";
        string n = appName.Trim().ToLowerInvariant();
        foreach (var (cat, tokens) in Rules)
            foreach (string t in tokens)
                if (n.Contains(t, StringComparison.Ordinal)) return cat;
        return "Boshqa";
    }

    public static List<CategoryUsageSlice> GroupForSunburst(IEnumerable<UsageItem> rows)
    {
        var map = new Dictionary<string, List<(string App, long Bytes)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            long tot = r.Down + r.Up;
            if (tot <= 0) continue;
            string cat = Categorize(r.Name);
            if (!map.TryGetValue(cat, out var list)) map[cat] = list = new();
            list.Add((r.Name, tot));
        }
        return map
            .Select(kv => new CategoryUsageSlice(
                kv.Key,
                kv.Value.Sum(x => x.Bytes),
                kv.Value.OrderByDescending(x => x.Bytes).Take(6).ToList()))
            .OrderByDescending(x => x.Bytes)
            .ToList();
    }
}

/// <summary>#12 Trafik -> Pul xarajat kalkulyatori.</summary>
public static class TrafficCostCalculator
{
    public static double Calculate(long bytes, double pricePerGb)
    {
        if (bytes <= 0 || pricePerGb <= 0) return 0;
        return (bytes / (1024.0 * 1024.0 * 1024.0)) * pricePerGb;
    }

    public static string FormatCost(long bytes, double pricePerGb, string currency)
    {
        if (pricePerGb <= 0) return "";
        double v = Calculate(bytes, pricePerGb);
        string cur = string.IsNullOrWhiteSpace(currency) ? "UZS" : currency.Trim();
        if (v >= 1000) return $"{v:N0} {cur}";
        if (v >= 1) return $"{v:0.##} {cur}";
        return $"{v:0.###} {cur}";
    }
}

/// <summary>#13 Katta yuklamalar (50 MB+) jurnali.</summary>
public sealed class DownloadHistoryStore
{
    private readonly NetMeterDb _db;
    private readonly Dictionary<string, (long Bytes, DateTime StartUtc, DateTime LastUtc, string Site)> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    public const long MinRecordBytes = 50L * 1024 * 1024;

    public DownloadHistoryStore(NetMeterDb db) => _db = db;

    public DownloadHistoryItem? TrackTick(string app, string? site, long downBytesThisSec, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(app)) return null;
        lock (_lock)
        {
            if (downBytesThisSec >= 256 * 1024) // >= 256 KB/s faol yuklash
            {
                if (_active.TryGetValue(app, out var cur))
                {
                    string s = !string.IsNullOrWhiteSpace(site) ? site : cur.Site;
                    _active[app] = (cur.Bytes + downBytesThisSec, cur.StartUtc, utcNow, s);
                }
                else
                {
                    _active[app] = (downBytesThisSec, utcNow, utcNow, site ?? "");
                }
                return null;
            }

            if (_active.TryGetValue(app, out var fin) && (utcNow - fin.LastUtc).TotalSeconds >= 5)
            {
                _active.Remove(app);
                if (fin.Bytes >= MinRecordBytes)
                {
                    double dur = Math.Max(1, (fin.LastUtc - fin.StartUtc).TotalSeconds);
                    var item = new DownloadHistoryItem(0, app, fin.Site, fin.Bytes, dur, fin.Bytes / dur, utcNow);
                    Save(item);
                    return item;
                }
            }
            return null;
        }
    }

    public List<DownloadHistoryItem> FlushCompleted(DateTime utcNow)
    {
        var completed = new List<DownloadHistoryItem>();
        lock (_lock)
        {
            foreach (var kv in _active.ToList())
            {
                if ((utcNow - kv.Value.LastUtc).TotalSeconds >= 5)
                {
                    _active.Remove(kv.Key);
                    if (kv.Value.Bytes >= MinRecordBytes)
                    {
                        double dur = Math.Max(1, (kv.Value.LastUtc - kv.Value.StartUtc).TotalSeconds);
                        var item = new DownloadHistoryItem(0, kv.Key, kv.Value.Site, kv.Value.Bytes, dur, kv.Value.Bytes / dur, utcNow);
                        Save(item);
                        completed.Add(item);
                    }
                }
            }
        }
        return completed;
    }

    public void Save(DownloadHistoryItem item)
    {
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO download_history(app, site, bytes, duration_sec, avg_bps, finished_utc) VALUES($a,$s,$b,$d,$v,$t);";
            cmd.Parameters.AddWithValue("$a", item.App);
            cmd.Parameters.AddWithValue("$s", item.Site ?? "");
            cmd.Parameters.AddWithValue("$b", item.Bytes);
            cmd.Parameters.AddWithValue("$d", item.DurationSec);
            cmd.Parameters.AddWithValue("$v", item.AvgBps);
            cmd.Parameters.AddWithValue("$t", item.FinishedUtc.ToString("O"));
            cmd.ExecuteNonQuery();
        }
        catch { }
    }

    public List<DownloadHistoryItem> GetRecent(int limit = 50)
    {
        var list = new List<DownloadHistoryItem>();
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, app, site, bytes, duration_sec, avg_bps, finished_utc FROM download_history ORDER BY id DESC LIMIT $n;";
            cmd.Parameters.AddWithValue("$n", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                DateTime.TryParse(r.GetString(6), null, DateTimeStyles.RoundtripKind, out var dt);
                list.Add(new DownloadHistoryItem(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetDouble(4), r.GetDouble(5), dt));
            }
        }
        catch { }
        return list;
    }
}

/// <summary>#15 Qarovsiz holatda (Idle) fon trafik auditi.</summary>
public sealed class IdleUsageStore
{
    private readonly NetMeterDb _db;
    public IdleUsageStore(NetMeterDb db) => _db = db;

    public void Record(DateTime localNow, string app, long down, long up)
    {
        if ((down <= 0 && up <= 0) || string.IsNullOrWhiteSpace(app)) return;
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO idle_daily_usage(day, app, down_bytes, up_bytes) VALUES($day,$app,$d,$u)
                ON CONFLICT(day, app) DO UPDATE SET down_bytes = down_bytes + excluded.down_bytes, up_bytes = up_bytes + excluded.up_bytes;
                """;
            cmd.Parameters.AddWithValue("$day", localNow.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("$app", app);
            cmd.Parameters.AddWithValue("$d", down);
            cmd.Parameters.AddWithValue("$u", up);
            cmd.ExecuteNonQuery();
        }
        catch { }
    }

    public List<IdleUsageItem> GetRange(DateTime from, DateTime to)
    {
        var list = new List<IdleUsageItem>();
        try
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT app, SUM(down_bytes), SUM(up_bytes) FROM idle_daily_usage
                WHERE day >= $f AND day <= $t
                GROUP BY app ORDER BY SUM(down_bytes + up_bytes) DESC LIMIT 30;
                """;
            cmd.Parameters.AddWithValue("$f", from.ToString("yyyy-MM-dd"));
            cmd.Parameters.AddWithValue("$t", to.ToString("yyyy-MM-dd"));
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new IdleUsageItem(r.GetString(0), r.GetInt64(1), r.GetInt64(2)));
        }
        catch { }
        return list;
    }
}

/// <summary>
/// #14 Strim tayyorligi, #16 NetMeter Wrapped, #17 Shield tejash, #20 Ilova pasporti,
/// #21 Treker grafigi, #36 HTML hisobot, #37 ISP Pasporti va #38 Aqlli Maslahatchi.
/// </summary>
public static class AdvancedAnalyticsService
{
    public static StreamReadinessInfo EvaluateStreamReadiness(double downMbps, double upMbps, double pingMs)
    {
        bool r4k = downMbps >= 25 && (pingMs <= 0 || pingMs <= 120);
        bool r1080 = downMbps >= 8 && (pingMs <= 0 || pingMs <= 150);
        bool rZoom = downMbps >= 4 && upMbps >= 2.5 && (pingMs <= 0 || pingMs <= 100);
        bool rCloud = downMbps >= 20 && upMbps >= 5 && pingMs > 0 && pingMs <= 45;

        string summary = r4k && rCloud ? "Ultra — 4K HDR & Cloud Gaming"
            : r4k ? "A'lo — 4K HDR & Zoom HD"
            : r1080 && rZoom ? "Yaxshi — 1080p60 & Zoom HD"
            : r1080 ? "O'rtacha — 1080p Strim"
            : "Past — faqat oddiy ko'rish";

        return new StreamReadinessInfo(r4k, r1080, rZoom, rCloud, summary, downMbps, upMbps, pingMs);
    }

    public static ShieldSavingsInfo EstimateShieldSavings(long blockedQueries)
    {
        long b = Math.Max(0, blockedQueries);
        double savedMb = b * 0.038;       // ~38 KB o'rtacha reklama/skript/rasm
        double savedMinutes = (b * 0.14) / 60.0; // ~140 ms yuklanish tejash
        return new ShieldSavingsInfo(b, Math.Round(savedMb, 1), Math.Round(savedMinutes, 1));
    }

    public static WrappedSummary BuildMonthlyWrapped(UsageStore usage, AppUsageStore appUsage, long adsBlockedMonth, DateTime now)
    {
        DateTime from = new(now.Year, now.Month, 1);
        DateTime to = now.Date;
        var days = usage.Daily(60).Where(d => d.Start >= from && d.Start <= to).ToList();
        long down = days.Sum(d => d.Down);
        long up = days.Sum(d => d.Up);
        var peak = days.OrderByDescending(d => d.Down + d.Up).FirstOrDefault();
        var top3 = appUsage.Range(from, to).Apps.OrderByDescending(a => a.Down + a.Up).Take(3)
            .Select(a => (a.Name, a.Down + a.Up)).ToList();
        var savings = EstimateShieldSavings(adsBlockedMonth);

        return new WrappedSummary(
            now.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
            down + up, down, up,
            peak?.Start.ToString("dd.MM.yyyy") ?? "—",
            peak != null ? peak.Down + peak.Up : 0,
            top3, adsBlockedMonth, savings.SavedMb, savings.SavedMinutes);
    }

    public static AppBehaviorPassport BuildAppPassport(NetMeterDb db, string app, IEnumerable<ActiveConnection> liveConns)
    {
        DateTime? firstSeen = null;
        int activeDays = 0;
        long totalBytes = 0;
        var topDomains = new List<string>();
        try
        {
            using var conn = db.OpenConnection();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT MIN(day), COUNT(DISTINCT day), COALESCE(SUM(down_bytes + up_bytes),0) FROM app_daily_usage WHERE LOWER(app)=LOWER($a);";
                cmd.Parameters.AddWithValue("$a", app);
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    if (!r.IsDBNull(0) && DateTime.TryParse(r.GetString(0), out var d)) firstSeen = d;
                    activeDays = r.IsDBNull(1) ? 0 : r.GetInt32(1);
                    totalBytes = r.IsDBNull(2) ? 0 : r.GetInt64(2);
                }
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT site, SUM(down_bytes + up_bytes) AS t FROM app_site_daily_usage WHERE LOWER(app)=LOWER($a) GROUP BY site ORDER BY t DESC LIMIT 8;";
                cmd.Parameters.AddWithValue("$a", app);
                using var r = cmd.ExecuteReader();
                while (r.Read()) topDomains.Add(r.GetString(0));
            }
        }
        catch { }

        var appConns = liveConns.Where(c => string.Equals(c.ProcessName, app, StringComparison.OrdinalIgnoreCase)).ToList();
        var ports = appConns.Select(c => c.RemotePort).Where(p => p > 0).Distinct().OrderBy(p => p).Take(10).ToList();
        int httpCount = appConns.Count(c => c.RemotePort == 80 || c.RemotePort == 21 || c.RemotePort == 23);

        string risk = "Past";
        string reason = "Odatiy faollik";
        if (ports.Any(p => p is 4444 or 5555 or 6667 or 1337 or 31337))
        {
            risk = "Yuqori";
            reason = "Shubhali port aniqlandi";
        }
        else if (httpCount > 0)
        {
            risk = "O'rtacha";
            reason = $"{httpCount} ta shifrlanmagan HTTP/ochiq ulanish";
        }
        else if (activeDays <= 1 && totalBytes > 500L * 1024 * 1024)
        {
            risk = "O'rtacha";
            reason = "Yangi ilova katta hajm sarflamoqda";
        }

        return new AppBehaviorPassport(app, AppCategoryCatalog.Categorize(app), firstSeen, activeDays, totalBytes, topDomains, ports, httpCount, risk, reason);
    }

    private static readonly (string Network, string[] Tokens)[] TrackerFamilies =
    {
        ("Google Ads / Analytics", new[] { "doubleclick", "googlesyndication", "google-analytics", "googletagmanager", "adservice.google", "googleadservices", "pagead" }),
        ("Yandex Metrika / Direct", new[] { "mc.yandex", "an.yandex", "yabs.yandex", "bs.yandex", "ads.yandex", "metrica" }),
        ("Meta / Facebook Pixel", new[] { "connect.facebook", "graph.facebook", "pixel.facebook", "fbcdn", "instagram.com/logging" }),
        ("Microsoft Telemetry", new[] { "telemetry.microsoft", "vortex.data.microsoft", "watson.telemetry", "pipe.aria.microsoft", "clarity.ms" }),
        ("ByteDance / TikTok", new[] { "analytics.tiktok", "mon.tiktokv", "byteoversea", "ibytedtos", "snssdk" }),
        ("AdTech / RTB Networks", new[] { "criteo", "taboola", "outbrain", "pubmatic", "rubiconproject", "adnxs", "openx", "popads", "exoclick", "adroll", "appsflyer", "adjust.com", "mixpanel", "amplitude", "hotjar" })
    };

    public static List<TrackerGraphLink> BuildTrackerGraph(NetMeterDb db, IEnumerable<DnsQueryLogItem>? liveShieldEvents = null)
    {
        var links = new Dictionary<(string Src, string Net), long>(EqualityComparer<(string, string)>.Default);

        static string? MatchTracker(string domain)
        {
            string d = domain.ToLowerInvariant();
            foreach (var (net, tokens) in TrackerFamilies)
                foreach (string t in tokens)
                    if (d.Contains(t, StringComparison.Ordinal)) return net;
            return null;
        }

        try
        {
            using var conn = db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT app, site, SUM(down_bytes + up_bytes) FROM app_site_daily_usage WHERE day >= $d GROUP BY app, site LIMIT 400;";
            cmd.Parameters.AddWithValue("$d", DateTime.Today.AddDays(-7).ToString("yyyy-MM-dd"));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string app = r.GetString(0);
                string site = r.GetString(1);
                long bytes = Math.Max(1, r.GetInt64(2));
                string? net = MatchTracker(site);
                if (net != null)
                {
                    var key = (app, net);
                    links[key] = links.GetValueOrDefault(key) + bytes;
                }
            }
        }
        catch { }

        if (liveShieldEvents != null)
        {
            foreach (var ev in liveShieldEvents)
            {
                string? net = MatchTracker(ev.Domain);
                if (net == null && ev.Blocked) net = ev.Category switch
                {
                    "Trackers" => "AdTech / RTB Networks",
                    "Telemetry" => "Microsoft Telemetry",
                    _ => "AdTech / RTB Networks"
                };
                if (net != null)
                {
                    string src = string.IsNullOrWhiteSpace(ev.App) || ev.App == "?" ? PlatformCatalog.RegistrableDomain(ev.Domain) : ev.App;
                    var key = (src, net);
                    links[key] = links.GetValueOrDefault(key) + 1024;
                }
            }
        }

        return links
            .OrderByDescending(kv => kv.Value)
            .Take(24)
            .Select(kv => new TrackerGraphLink(kv.Key.Src, kv.Key.Net, kv.Value))
            .ToList();
    }

    public static IspQualityPassport BuildIspPassport(string ispName, double promisedDown, double promisedUp, List<SpeedTestRecord> tests30d, double uptimePct30d, int outages30d)
    {
        double avgDown = tests30d.Count > 0 ? tests30d.Average(t => t.DownMbps) : 0;
        double avgUp = tests30d.Count > 0 ? tests30d.Average(t => t.UpMbps) : 0;
        double avgPing = tests30d.Count > 0 ? tests30d.Average(t => t.PingMs) : 0;
        double ratio = promisedDown > 0 && tests30d.Count > 0 ? Math.Min(150, avgDown / promisedDown * 100.0) : 0;

        string grade;
        string verdict;
        if (tests30d.Count == 0)
        {
            grade = "—";
            verdict = "Baholash uchun kamida 1 ta tezlik testi o'tkazing.";
        }
        else if (ratio >= 90 && uptimePct30d >= 99)
        {
            grade = "A+";
            verdict = "Provayder va'da qilingan tezlik va barqarorlikni to'liq bermoqda.";
        }
        else if (ratio >= 75 && uptimePct30d >= 97)
        {
            grade = "B";
            verdict = "Qoniqarli, lekin yuklama soatlarida biroz pasayish bor.";
        }
        else if (ratio >= 55)
        {
            grade = "C";
            verdict = $"Va'da qilingan tezlikning faqat {ratio:0}% qismi olinmoqda.";
        }
        else
        {
            grade = "D";
            verdict = $"Jiddiy past tezlik ({ratio:0}%) — ISP ga shikoyat hisoboti tayyor.";
        }

        return new IspQualityPassport(
            string.IsNullOrWhiteSpace(ispName) ? (tests30d.FirstOrDefault()?.Isp ?? "ISP") : ispName,
            promisedDown, promisedUp,
            Math.Round(avgDown, 1), Math.Round(avgUp, 1), Math.Round(avgPing, 1),
            Math.Round(uptimePct30d, 2), outages30d, tests30d.Count,
            Math.Round(ratio, 1), grade, verdict);
    }

    public static List<SmartInsightItem> GenerateSmartInsights(
        BackendSnapshot snap,
        List<UsageItem> todayApps,
        List<IdleUsageItem> idleItems,
        AppSettings settings)
    {
        var list = new List<SmartInsightItem>();

        // 1. Background high uploader
        var heavyUp = (snap.LiveApps ?? new()).Where(a => a.UpBps > 512 * 1024 && !a.Blocked)
            .OrderByDescending(a => a.UpBps).FirstOrDefault();
        if (heavyUp != null)
        {
            list.Add(new SmartInsightItem(
                "high-up", "Warning",
                $"{heavyUp.Name} upload kanalini band qilmoqda",
                $"Hozir {Format.Speed(heavyUp.UpBps, settings.SpeedUnit)} tezlikda yubormoqda — 1 MB/s ga cheklash pingni yaxshilaydi.",
                "1 MB/s cheklash", "Throttle1M", heavyUp.Name));
        }

        // 2. Idle drain
        var topIdle = idleItems.FirstOrDefault(x => x.Total >= 150L * 1024 * 1024);
        if (topIdle != null)
        {
            list.Add(new SmartInsightItem(
                "idle-drain", "Info",
                $"Qarovsiz holatda {topIdle.App} trafik sarfladi",
                $"Kompyuter bo'sh turganda {Format.Volume(topIdle.Total, settings.StatsUnit)} ishlatgan.",
                "NetLimiter da ochish", "OpenLimiter", topIdle.App));
        }

        // 3. Shield disabled
        if (snap.Shield is { Enabled: false })
        {
            list.Add(new SmartInsightItem(
                "shield-off", "Warning",
                "DNS Qalqon o'chiq",
                "Reklama va trekerlarni yadro darajasida bloklab trafik va vaqtni tejang.",
                "Qalqonni yoqish", "EnableShield", ""));
        }

        // 4. Anti-bufferbloat recommendation
        if (!settings.AntiBufferbloatEnabled && (snap.DownBps / 125_000.0) > settings.LinkCapacityDownMbps * 0.75)
        {
            list.Add(new SmartInsightItem(
                "bufferbloat", "Info",
                "Kanal yuqori yuklamada",
                "Avto-Balanser (Anti-Bufferbloat) ni yoqsangiz, o'yin va qo'ng'iroq pingi barqaror qoladi.",
                "Avto-Balanserni yoqish", "EnableAntiBufferbloat", ""));
        }

        // 5. Top consumer today
        var topToday = todayApps.OrderByDescending(a => a.Down + a.Up).FirstOrDefault();
        if (topToday != null && (topToday.Down + topToday.Up) > 1024L * 1024 * 1024)
        {
            string cost = TrafficCostCalculator.FormatCost(topToday.Down + topToday.Up, settings.PricePerGb, settings.CurrencySymbol);
            string extra = string.IsNullOrEmpty(cost) ? "" : $" (~{cost})";
            list.Add(new SmartInsightItem(
                "top-today", "Info",
                $"Bugungi yetakchi: {topToday.Name}",
                $"Bugun {Format.Volume(topToday.Down + topToday.Up, settings.StatsUnit)}{extra} sarfladi.",
                "Ilovani ko'rish", "OpenApps", topToday.Name));
        }

        if (list.Count == 0)
        {
            list.Add(new SmartInsightItem(
                "all-good", "Ok",
                "Tarmoq muvozanatda ishlamoqda",
                "Anomaliya yoki ortiqcha fon yuklamasi aniqlanmadi.",
                "Jonli jadval", "OpenLiveTable", ""));
        }

        return list;
    }

    /// <summary>#36 Standalone interaktiv HTML hisobot (brauzerda Print -> PDF qilinadi).</summary>
    public static string GenerateHtmlReport(
        DateTime now,
        List<UsageRow> days,
        List<UsageItem> apps,
        double uptimePct,
        List<OutageRecord> outages,
        ShieldSavingsInfo shieldSavings,
        IspQualityPassport isp,
        AppSettings settings)
    {
        long totalDown = days.Sum(d => d.Down);
        long totalUp = days.Sum(d => d.Up);
        long maxDay = Math.Max(1, days.Select(d => d.Down + d.Up).DefaultIfEmpty(1).Max());

        var sb = new StringBuilder(8192);
        sb.Append("""
            <!doctype html><html lang="uz"><head><meta charset="utf-8">
            <title>NetMeter Hisoboti</title>
            <style>
            :root{--bg:#0b0d12;--card:#131722;--border:#232a3b;--fg:#f3f4f6;--mut:#9ca3af;--acc:#38bdf8;--up:#fb923c;--ok:#10b981;}
            *{box-sizing:border-box}body{margin:0;padding:28px;font-family:'Segoe UI',system-ui,sans-serif;background:var(--bg);color:var(--fg);}
            .wrap{max-width:980px;margin:0 auto}.hdr{display:flex;justify-content:space-between;align-items:center;margin-bottom:20px}
            .btn{background:#1f2937;color:#fff;border:1px solid var(--border);padding:8px 14px;border-radius:10px;cursor:pointer;font-weight:600}
            .grid{display:grid;grid-template-columns:repeat(4,1fr);gap:12px;margin-bottom:18px}
            .card{background:var(--card);border:1px solid var(--border);border-radius:14px;padding:16px}
            .k{font-size:12px;color:var(--mut)}.v{font-size:22px;font-weight:700;margin-top:6px}
            table{width:100%;border-collapse:collapse;font-size:13px}th,td{padding:9px 10px;border-bottom:1px solid var(--border);text-align:left}
            th{color:var(--mut);font-weight:600}.bar{height:8px;background:#1e293b;border-radius:4px;overflow:hidden}.fill{height:100%;background:linear-gradient(90deg,var(--acc),var(--ok))}
            @media print{body{background:#fff;color:#111}.card{border-color:#ddd;background:#fafafa}.btn{display:none}}
            </style></head><body><div class="wrap">
            """);
        sb.Append($"<div class='hdr'><div><h1 style='margin:0'>NetMeter Tarmoq Hisoboti</h1><div class='k'>Yaratildi: {now:dd.MM.yyyy HH:mm} · ISP: {WebEscape(isp.IspName)} (Baho: {isp.Grade})</div></div><button class='btn' onclick='window.print()'>PDF saqlash / Chop etish</button></div>");
        sb.Append("<div class='grid'>");
        sb.Append($"<div class='card'><div class='k'>Jami trafik</div><div class='v'>{Format.Volume(totalDown + totalUp, settings.StatsUnit)}</div><div class='k'>↓ {Format.Volume(totalDown, settings.StatsUnit)} · ↑ {Format.Volume(totalUp, settings.StatsUnit)}</div></div>");
        sb.Append($"<div class='card'><div class='k'>Internet barqarorligi</div><div class='v'>{uptimePct:0.0}%</div><div class='k'>Uzilishlar: {outages.Count} marta</div></div>");
        sb.Append($"<div class='card'><div class='k'>DNS Qalqon tejashi</div><div class='v'>{shieldSavings.SavedMb:0.#} MB</div><div class='k'>{shieldSavings.BlockedQueries:N0} reklama · ~{shieldSavings.SavedMinutes:0.#} daq</div></div>");
        sb.Append($"<div class='card'><div class='k'>ISP Sifat Pasporti</div><div class='v'>{isp.Grade} ({isp.DeliveryRatioPct:0}%)</div><div class='k'>{isp.ActualAvgDownMbps:0.#}/{isp.PromisedDownMbps:0.#} Mbps · {isp.AvgPingMs:0.#} ms</div></div>");
        sb.Append("</div>");

        // Inline SVG bar chart
        sb.Append("<div class='card' style='margin-bottom:18px'><h3 style='margin:0 0 12px'>Kunlik trafik grafigi</h3><svg viewBox='0 0 900 180' style='width:100%;height:170px'>");
        int n = Math.Min(30, days.Count);
        var slice = days.TakeLast(n).ToList();
        double bw = n > 0 ? 860.0 / Math.Max(1, n) : 20;
        for (int i = 0; i < slice.Count; i++)
        {
            long tot = slice[i].Down + slice[i].Up;
            double h = Math.Max(3, (double)tot / maxDay * 140.0);
            double x = 20 + i * bw + 2;
            double y = 155 - h;
            sb.Append($"<rect x='{x:0.#}' y='{y:0.#}' width='{Math.Max(4, bw - 5):0.#}' height='{h:0.#}' rx='3' fill='#38bdf8'><title>{slice[i].Start:dd.MM}: {Format.Volume(tot, settings.StatsUnit)}</title></rect>");
        }
        sb.Append("</svg></div>");

        // Top apps table
        long topMax = Math.Max(1, apps.Select(a => a.Down + a.Up).DefaultIfEmpty(1).Max());
        sb.Append("<div class='card' style='margin-bottom:18px'><h3 style='margin:0 0 12px'>Top ilovalar</h3><table><thead><tr><th>Ilova</th><th>Toifa</th><th>Yuklab olish</th><th>Yuborish</th><th>Jami</th><th style='width:160px'>Ulush</th></tr></thead><tbody>");
        foreach (var a in apps.Take(15))
        {
            long tot = a.Down + a.Up;
            double pct = (double)tot / topMax * 100.0;
            sb.Append($"<tr><td><b>{WebEscape(a.Name)}</b></td><td>{WebEscape(AppCategoryCatalog.Categorize(a.Name))}</td><td>{Format.Volume(a.Down, settings.StatsUnit)}</td><td>{Format.Volume(a.Up, settings.StatsUnit)}</td><td><b>{Format.Volume(tot, settings.StatsUnit)}</b></td><td><div class='bar'><div class='fill' style='width:{pct:0.#}%'></div></div></td></tr>");
        }
        sb.Append("</tbody></table></div>");

        sb.Append("</div></body></html>");
        return sb.ToString();
    }

    private static string WebEscape(string s) => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}

/// <summary>#39 1-faylli AES-256-GCM shifrlangan zaxira (.nmbackup).</summary>
public sealed class BackupBundlePayload
{
    public int FormatVersion { get; set; } = 1;
    public DateTime ExportedUtc { get; set; } = DateTime.UtcNow;
    public AppSettings? Settings { get; set; }
    public List<LimitRule>? LimitRules { get; set; }
    public List<ScheduleRule>? Schedules { get; set; }
    public List<AutomationRule>? Automations { get; set; }
    public List<string>? BlockedCountries { get; set; }
    public List<UrlFilterRule>? UrlFilterRules { get; set; }
}

public static class BackupBundleService
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("NMBAK1");

    public static byte[] Encrypt(BackupBundlePayload payload, string password)
    {
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Parol bo'sh bo'lmasligi kerak.");
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions { WriteIndented = false });
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[16];

        using (var aes = new AesGcm(key, 16))
            aes.Encrypt(nonce, plain, cipher, tag);

        using var ms = new MemoryStream();
        ms.Write(Magic);
        ms.Write(salt);
        ms.Write(nonce);
        ms.Write(tag);
        ms.Write(cipher);
        return ms.ToArray();
    }

    public static BackupBundlePayload Decrypt(byte[] data, string password)
    {
        if (data.Length < Magic.Length + 16 + 12 + 16 + 2)
            throw new InvalidDataException("Zaxira fayli buzilgan.");
        for (int i = 0; i < Magic.Length; i++)
            if (data[i] != Magic[i]) throw new InvalidDataException("Noto'g'ri .nmbackup formati.");

        int o = Magic.Length;
        byte[] salt = data[o..(o + 16)]; o += 16;
        byte[] nonce = data[o..(o + 12)]; o += 12;
        byte[] tag = data[o..(o + 16)]; o += 16;
        byte[] cipher = data[o..];

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
        byte[] plain = new byte[cipher.Length];
        using (var aes = new AesGcm(key, 16))
            aes.Decrypt(nonce, cipher, tag, plain);

        return JsonSerializer.Deserialize<BackupBundlePayload>(plain)
               ?? throw new InvalidDataException("Zaxira ma'lumotlarini o'qib bo'lmadi.");
    }
}

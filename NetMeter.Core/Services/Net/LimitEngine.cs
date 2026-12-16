using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficMonitor.Services.Net;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LimitPeriod { Day, Week, Month }

public sealed class LimitRule
{
    public string App { get; set; } = "";
    public string? ExePath { get; set; }
    public LimitPeriod Period { get; set; } = LimitPeriod.Day;
    /// <summary>Davr uchun jami (yuklab olish + yuborish) kvota, baytda. 0 = kvota yo'q.</summary>
    public long QuotaBytes { get; set; }
    /// <summary>Eski versiya maydoni (KB/s): yuklanganda UploadCapBps ga ko'chiriladi.</summary>
    public int UploadCapKBps { get; set; }
    /// <summary>Yuborish (upload) tezligi chegarasi, bayt/s. 0 = chegara yo'q. QoS orqali, aniq.</summary>
    public double UploadCapBps { get; set; }
    /// <summary>Yuklab olish (download) tezligi chegarasi, bayt/s. 0 = chegara yo'q. Taxminiy (ilovani qisqa to'xtatish orqali).</summary>
    public double DownloadCapBps { get; set; }
    /// <summary>Qoida shu vaqtda o'zi o'chadi ("Apply timer"). null = doimiy.</summary>
    public DateTime? ExpiresAt { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Blocklist: ilova foydalanuvchi qo'lda bloklagan (davr yoki kvotaga bog'liq emas), u o'zi ochmaguncha bloklangan turadi.</summary>
    public bool ManualBlock { get; set; }
    /// <summary>Ilova qaysi davr uchun bloklangan (null = bloklanmagan).</summary>
    public string? BlockedPeriodKey { get; set; }
    /// <summary>Hozir tizimga qo'llangan upload chegarasi (KB/s), 0 = qo'llanmagan.</summary>
    public int AppliedCapKBps { get; set; }
}

/// <summary>Windows Firewall / QoS ustida amallar. Testlarda soxta nusxa bilan almashtiriladi.</summary>
public interface IFirewall
{
    bool Block(string app, string exePath);
    bool Unblock(string app);
    bool SetUploadCap(string app, string exePath, int kbps);
    bool ClearUploadCap(string app);
}

/// <summary>
/// Cheklov qoidalari: davrlik kvota (oshsa ilova firewall orqali bloklanadi, yangi davrda ochiladi)
/// va upload tezlik chegarasi (QoS). Download tezligini cheklash drayversiz mumkin emas.
/// </summary>
public sealed class LimitEngine
{
    private readonly IFirewall _fw;
    private readonly Func<string, DateTime, DateTime, long> _usage;
    private readonly NetMeterDb? _db;
    private readonly string _path;
    private readonly object _lock = new();
    private List<LimitRule> _rules = new();
    public bool SkipQosCaps { get; set; }

    public LimitEngine(IFirewall fw, Func<string, DateTime, DateTime, long> usage, string? path = null, NetMeterDb? db = null)
    {
        _fw = fw;
        _usage = usage;
        _db = db;
        _path = path ?? AppPaths.LimitsFile;
    }

    public List<LimitRule> Rules
    {
        get { lock (_lock) return _rules.Select(Clone).ToList(); }
    }

    public LimitRule? Find(string app)
    {
        lock (_lock) return _rules.FirstOrDefault(r => Same(r.App, app)) is { } r ? Clone(r) : null;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static LimitRule Clone(LimitRule r) => new()
    {
        App = r.App, ExePath = r.ExePath, Period = r.Period, QuotaBytes = r.QuotaBytes, UploadCapKBps = r.UploadCapKBps,
        UploadCapBps = r.UploadCapBps, DownloadCapBps = r.DownloadCapBps, ExpiresAt = r.ExpiresAt,
        Enabled = r.Enabled, ManualBlock = r.ManualBlock, BlockedPeriodKey = r.BlockedPeriodKey, AppliedCapKBps = r.AppliedCapKBps
    };

    // ---------- davr hisobi ----------

    public static string PeriodKey(DateTime now, LimitPeriod p) => p switch
    {
        LimitPeriod.Week => $"{ISOWeek.GetYear(now)}-W{ISOWeek.GetWeekOfYear(now):00}",
        LimitPeriod.Month => now.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        _ => now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
    };

    public static (DateTime From, DateTime To) PeriodRange(DateTime now, LimitPeriod p)
    {
        DateTime today = now.Date;
        return p switch
        {
            LimitPeriod.Week => (today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), today),
            LimitPeriod.Month => (new DateTime(today.Year, today.Month, 1), today),
            _ => (today, today)
        };
    }

    public long Used(LimitRule r, DateTime now)
    {
        var (from, to) = PeriodRange(now, r.Period);
        return _usage(r.App, from, to);
    }

    // ---------- boshqaruv ----------

    /// <summary>Qoidani qo'shadi yoki yangilaydi; upload chegarasi darhol qo'llanadi.</summary>
    public void Upsert(LimitRule rule, DateTime now)
    {
        lock (_lock)
        {
            var existing = _rules.FirstOrDefault(r => Same(r.App, rule.App));
            if (existing == null) _rules.Add(existing = Clone(rule));
            else
            {
                existing.ExePath = rule.ExePath ?? existing.ExePath;
                existing.Period = rule.Period;
                existing.QuotaBytes = rule.QuotaBytes;
                existing.UploadCapBps = rule.UploadCapBps;
                existing.DownloadCapBps = rule.DownloadCapBps;
                existing.ExpiresAt = rule.ExpiresAt;
                existing.ManualBlock = rule.ManualBlock;
                existing.Enabled = rule.Enabled;
                // Davr yoki kvota o'zgargan bo'lsa, qayta baholash uchun blokni olib tashlaymiz
                if (existing.BlockedPeriodKey != null && existing.BlockedPeriodKey != PeriodKey(now, existing.Period))
                    Unblock(existing);
            }
            Apply(existing, now);
            SaveNoLock();
        }
    }

    public void Remove(string app)
    {
        lock (_lock)
        {
            var r = _rules.FirstOrDefault(x => Same(x.App, app));
            if (r == null) return;
            Unblock(r);
            if (r.AppliedCapKBps > 0 && _fw.ClearUploadCap(r.App)) r.AppliedCapKBps = 0;
            _rules.Remove(r);
            SaveNoLock();
        }
    }

    /// <summary>Qo'lda blokni olib tashlash (kvota hali oshgan bo'lsa ham, shu davr oxirigacha qayta bloklanmaydi).</summary>
    public void ManualUnblock(string app, DateTime now)
    {
        lock (_lock)
        {
            var r = _rules.FirstOrDefault(x => Same(x.App, app));
            if (r == null) return;
            r.ManualBlock = false;
            Unblock(r);
            r.QuotaBytes = 0; // foydalanuvchi blokni olib tashladi: kvotani o'chiramiz, qayta bloklanmasin
            SaveNoLock();
        }
    }

    /// <summary>Har soniya/daqiqada chaqiriladi: kvotani tekshiradi, bloklaydi, yangi davrda ochadi.</summary>
    public void Evaluate(DateTime now)
    {
        lock (_lock)
        {
            bool changed = false;

            // "Apply timer": muddati tugagan qoidalar to'liq olib tashlanadi (blok va chegaralar bilan birga)
            foreach (var expired in _rules.Where(x => x.ExpiresAt is DateTime e && now >= e).ToList())
            {
                Unblock(expired);
                if (expired.AppliedCapKBps > 0 && _fw.ClearUploadCap(expired.App)) expired.AppliedCapKBps = 0;
                _rules.Remove(expired);
                changed = true;
            }

            foreach (var r in _rules)
            {
                string key = PeriodKey(now, r.Period);
                bool before = r.BlockedPeriodKey != null;
                int capBefore = r.AppliedCapKBps;

                if (!r.Enabled)
                {
                    Unblock(r);
                }
                else
                {
                    if (r.BlockedPeriodKey != null && r.BlockedPeriodKey != key && !r.ManualBlock) Unblock(r); // yangi davr
                    if (r.ManualBlock && r.BlockedPeriodKey == null)
                    {
                        bool blocked = !string.IsNullOrEmpty(r.ExePath) ? _fw.Block(r.App, r.ExePath!) : SkipQosCaps;
                        if (blocked) r.BlockedPeriodKey = "manual";
                    }
                    if (r.BlockedPeriodKey == null && r.QuotaBytes > 0 && Used(r, now) >= r.QuotaBytes)
                    {
                        bool blocked = !string.IsNullOrEmpty(r.ExePath) ? _fw.Block(r.App, r.ExePath!) : SkipQosCaps;
                        if (blocked) r.BlockedPeriodKey = key;
                    }
                }
                Apply(r, now);
                if (before != (r.BlockedPeriodKey != null) || capBefore != r.AppliedCapKBps) changed = true;
            }
            if (changed) SaveNoLock();
        }
    }

    /// <summary>QoS siyosatlari qayta ishga tushirilganda yo'qoladi: dastur boshlanganda qaytadan qo'llanishi uchun.</summary>
    public void ResetApplied()
    {
        lock (_lock)
            foreach (var r in _rules) r.AppliedCapKBps = 0;
    }

    public static int ToKbps(double bytesPerSec) => bytesPerSec <= 0 ? 0 : Math.Max(1, (int)Math.Round(bytesPerSec / 1024.0));

    /// <summary>Yuklab olish chegarasi qo'yilgan faol ilovalar (nom -> bayt/s). DownloadThrottler shuni oladi.</summary>
    public Dictionary<string, double> DownloadCaps(DateTime now)
    {
        lock (_lock)
            return _rules.Where(r => r.Enabled && r.DownloadCapBps > 0 && !(r.ExpiresAt is DateTime e && now >= e))
                         .ToDictionary(r => r.App, r => r.DownloadCapBps, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>PacketShaper (WinDivert 2.2) uchun faol Download va Upload chegaralari.</summary>
    public Dictionary<string, (double DownBps, double UpBps)> ShaperCaps(DateTime now)
    {
        lock (_lock)
        {
            var dict = new Dictionary<string, (double, double)>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in _rules)
            {
                if (!r.Enabled || (r.ExpiresAt is DateTime e && now >= e)) continue;
                if (r.DownloadCapBps <= 0 && r.UploadCapBps <= 0) continue;
                dict[r.App] = (r.DownloadCapBps, r.UploadCapBps);
            }
            return dict;
        }
    }

    /// <summary>Hozir bloklangan (ManualBlock yoki kvota oshgan) ilovalar — WinDivert darajasida ham darhol bloklash uchun.</summary>
    public HashSet<string> BlockedApps(DateTime now)
    {
        lock (_lock)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in _rules)
            {
                if (!r.Enabled || (r.ExpiresAt is DateTime e && now >= e)) continue;
                if (r.ManualBlock || r.BlockedPeriodKey != null) set.Add(r.App);
            }
            return set;
        }
    }

    /// <summary>Tezkor profillar: Normal, Gaming, Work, Strict.</summary>
    public void ApplyProfile(LimiterProfile profile, DateTime now)
    {
        lock (_lock)
        {
            switch (profile)
            {
                case LimiterProfile.Normal:
                    foreach (var r in _rules)
                    {
                        if (r.App.Equals("OneDrive", StringComparison.OrdinalIgnoreCase) ||
                            r.App.Equals("steam", StringComparison.OrdinalIgnoreCase) ||
                            r.App.Equals("utorrent", StringComparison.OrdinalIgnoreCase) ||
                            r.App.Equals("qbittorrent", StringComparison.OrdinalIgnoreCase))
                        {
                            r.DownloadCapBps = 0;
                            r.UploadCapBps = 0;
                        }
                    }
                    break;
                case LimiterProfile.Gaming:
                    UpsertProfileRule("OneDrive", 256 * 1024, 128 * 1024, now);
                    UpsertProfileRule("qbittorrent", 128 * 1024, 64 * 1024, now);
                    UpsertProfileRule("utorrent", 128 * 1024, 64 * 1024, now);
                    break;
                case LimiterProfile.Work:
                    UpsertProfileRule("steam", 512 * 1024, 256 * 1024, now);
                    UpsertProfileRule("EpicGamesLauncher", 512 * 1024, 256 * 1024, now);
                    UpsertProfileRule("qbittorrent", 256 * 1024, 128 * 1024, now);
                    break;
                case LimiterProfile.Strict:
                    UpsertProfileRule("steam", 128 * 1024, 64 * 1024, now);
                    UpsertProfileRule("qbittorrent", 64 * 1024, 32 * 1024, now);
                    UpsertProfileRule("OneDrive", 128 * 1024, 64 * 1024, now);
                    break;
            }
            SaveNoLock();
        }
    }

    private void UpsertProfileRule(string app, double downBps, double upBps, DateTime now)
    {
        var r = _rules.FirstOrDefault(x => Same(x.App, app));
        if (r == null)
        {
            r = new LimitRule { App = app, Enabled = true, DownloadCapBps = downBps, UploadCapBps = upBps };
            _rules.Add(r);
        }
        else
        {
            r.Enabled = true;
            r.DownloadCapBps = downBps;
            r.UploadCapBps = upBps;
        }
        Apply(r, now);
    }

    public static TimeSpan? Remaining(LimitRule r, DateTime now) =>
        r.ExpiresAt is DateTime e ? (e > now ? e - now : TimeSpan.Zero) : null;

    private void Unblock(LimitRule r)
    {
        if (r.BlockedPeriodKey != null && _fw.Unblock(r.App)) r.BlockedPeriodKey = null;
    }

    private void Apply(LimitRule r, DateTime now)
    {
        if (SkipQosCaps)
        {
            if (r.AppliedCapKBps > 0 && _fw.ClearUploadCap(r.App)) r.AppliedCapKBps = 0;
            return;
        }
        int want = r.Enabled ? ToKbps(r.UploadCapBps) : 0;
        if (want == r.AppliedCapKBps || string.IsNullOrEmpty(r.ExePath)) return;

        bool ok = want > 0 ? _fw.SetUploadCap(r.App, r.ExePath!, want) : _fw.ClearUploadCap(r.App);
        if (ok) r.AppliedCapKBps = want;
    }

    // ---------- saqlash ----------

    public void Load()
    {
        lock (_lock)
        {
            try
            {
                if (_db != null)
                {
                    _rules = _db.Query(conn =>
                    {
                        var list = new List<LimitRule>();
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "SELECT json FROM limit_rules";
                        using var r = cmd.ExecuteReader();
                        while (r.Read())
                        {
                            var rule = JsonSerializer.Deserialize<LimitRule>(r.GetString(0));
                            if (rule != null) list.Add(rule);
                        }
                        return list;
                    });
                }
                else if (File.Exists(_path))
                {
                    _rules = JsonSerializer.Deserialize<List<LimitRule>>(File.ReadAllText(_path)) ?? new();
                }

                foreach (var r in _rules)
                {
                    if (r.UploadCapBps == 0 && r.UploadCapKBps > 0) r.UploadCapBps = r.UploadCapKBps * 1024.0;
                    r.UploadCapKBps = 0;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _rules = new();
            }
        }
    }

    private void SaveNoLock()
    {
        try
        {
            if (_db != null)
            {
                var snapshot = _rules.Select(Clone).ToList();
                _db.Execute((conn, tx) =>
                {
                    using (var del = conn.CreateCommand())
                    {
                        del.Transaction = tx;
                        del.CommandText = "DELETE FROM limit_rules";
                        del.ExecuteNonQuery();
                    }
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO limit_rules (app, json) VALUES ($a, $j)";
                    var pA = ins.Parameters.Add("$a", Microsoft.Data.Sqlite.SqliteType.Text);
                    var pJ = ins.Parameters.Add("$j", Microsoft.Data.Sqlite.SqliteType.Text);
                    foreach (var r in snapshot)
                    {
                        pA.Value = r.App;
                        pJ.Value = JsonSerializer.Serialize(r);
                        ins.ExecuteNonQuery();
                    }
                });
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_rules, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Dasturdan chiqishda yoki o'chirishda barcha NetMeter qoidalarini tizimdan olib tashlaydi.</summary>
    public void ClearAllFromSystem()
    {
        lock (_lock)
        {
            foreach (var r in _rules)
            {
                if (r.BlockedPeriodKey != null) _fw.Unblock(r.App);
                if (r.AppliedCapKBps > 0) _fw.ClearUploadCap(r.App);
            }
            _rules.Clear();
            SaveNoLock();
        }
    }
}

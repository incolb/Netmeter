using System.Globalization;
using Microsoft.Data.Sqlite;

namespace TrafficMonitor.Services.Net;

public sealed class Pair
{
    public long Down { get; set; }
    public long Up { get; set; }
}

public sealed class DayApps
{
    public Dictionary<string, Pair> Apps { get; set; } = new();
    public Dictionary<string, Pair> Sites { get; set; } = new();
}

public sealed record UsageItem(string Name, long Down, long Up)
{
    public long Total => Down + Up;
}

/// <summary>Kunlik ilova va sayt bo'yicha sarfni SQLite WAL bazasida saqlaydi.</summary>
public sealed class AppUsageStore
{
    public const int MaxSitesPerDay = 400;
    public const int KeepDays = 400;
    public const string OtherSites = "(boshqa / other)";

    private readonly NetMeterDb _db;
    private readonly object _lock = new();
    private Dictionary<string, DayApps> _days = new();
    private Dictionary<string, string> _paths = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<(string Day, string App), Pair> _pendingApps = new();
    private readonly Dictionary<(string Day, string Site), Pair> _pendingSites = new();
    private readonly Dictionary<string, string> _pendingPaths = new(StringComparer.OrdinalIgnoreCase);
    private bool _dirty;

    public AppUsageStore(NetMeterDb? db = null) => _db = db ?? NetMeterDb.Default;

    public void SetPath(string app, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        lock (_lock)
        {
            if (_paths.TryGetValue(app, out var old) && old == path) return;
            _paths[app] = path;
            _pendingPaths[app] = path;
            _dirty = true;
        }
    }

    public string? GetPath(string app)
    {
        lock (_lock) return _paths.TryGetValue(app, out var p) ? p : null;
    }

    private static string Key(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public void Load()
    {
        var (days, paths) = _db.Query(conn =>
        {
            var d = new Dictionary<string, DayApps>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT day, app, down_bytes, up_bytes FROM app_daily_usage";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string day = r.GetString(0);
                    if (!d.TryGetValue(day, out var da)) d[day] = da = new DayApps();
                    da.Apps[r.GetString(1)] = new Pair { Down = r.GetInt64(2), Up = r.GetInt64(3) };
                }
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT day, site, down_bytes, up_bytes FROM site_daily_usage";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string day = r.GetString(0);
                    if (!d.TryGetValue(day, out var da)) d[day] = da = new DayApps();
                    da.Sites[r.GetString(1)] = new Pair { Down = r.GetInt64(2), Up = r.GetInt64(3) };
                }
            }
            var p = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT app, exe_path FROM app_paths";
                using var r = cmd.ExecuteReader();
                while (r.Read()) p[r.GetString(0)] = r.GetString(1);
            }
            return (d, p);
        });

        lock (_lock)
        {
            _days = days;
            _paths = paths;
            _pendingApps.Clear();
            _pendingSites.Clear();
            _pendingPaths.Clear();
            _dirty = false;
        }
    }

    public void Add(DateTime day, string app, string? site, long down, long up)
    {
        if (down <= 0 && up <= 0) return;
        long dn = Math.Max(0, down), u = Math.Max(0, up);
        lock (_lock)
        {
            string k = Key(day);
            if (!_days.TryGetValue(k, out var d)) _days[k] = d = new DayApps();

            Bump(d.Apps, app, dn, u);
            if (!_pendingApps.TryGetValue((k, app), out var pa)) _pendingApps[(k, app)] = pa = new Pair();
            pa.Down += dn; pa.Up += u;

            if (!string.IsNullOrEmpty(site))
                AddSiteLocked(d, k, site!, dn, u);
            _dirty = true;
        }
    }

    /// <summary>Faqat sayt sarfini qo'shadi (ilova sarfi alohida qo'shilganda ikki marta sanalmasligi uchun).</summary>
    public void AddSiteOnly(DateTime day, string site, long down, long up)
    {
        if (string.IsNullOrEmpty(site) || (down <= 0 && up <= 0)) return;
        long dn = Math.Max(0, down), u = Math.Max(0, up);
        lock (_lock)
        {
            string k = Key(day);
            if (!_days.TryGetValue(k, out var d)) _days[k] = d = new DayApps();
            AddSiteLocked(d, k, site, dn, u);
            _dirty = true;
        }
    }

    private void AddSiteLocked(DayApps d, string dayKey, string site, long dn, long u)
    {
        string name = site;
        if (!d.Sites.ContainsKey(name) && d.Sites.Count >= MaxSitesPerDay) name = OtherSites;
        Bump(d.Sites, name, dn, u);
        if (!_pendingSites.TryGetValue((dayKey, name), out var ps)) _pendingSites[(dayKey, name)] = ps = new Pair();
        ps.Down += dn; ps.Up += u;
    }

    private static void Bump(Dictionary<string, Pair> dict, string name, long down, long up)
    {
        if (!dict.TryGetValue(name, out var p)) dict[name] = p = new Pair();
        p.Down += Math.Max(0, down);
        p.Up += Math.Max(0, up);
    }

    public void Save()
    {
        Dictionary<(string Day, string App), Pair> apps;
        Dictionary<(string Day, string Site), Pair> sites;
        Dictionary<string, string> paths;
        lock (_lock)
        {
            if (!_dirty) return;
            Prune();
            apps = new Dictionary<(string, string), Pair>(_pendingApps);
            sites = new Dictionary<(string, string), Pair>(_pendingSites);
            paths = new Dictionary<string, string>(_pendingPaths, StringComparer.OrdinalIgnoreCase);
            _pendingApps.Clear();
            _pendingSites.Clear();
            _pendingPaths.Clear();
            _dirty = false;
        }

        try
        {
            _db.Execute((conn, tx) =>
            {
                if (apps.Count > 0)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO app_daily_usage (day, app, down_bytes, up_bytes) VALUES ($d, $a, $dn, $up)
                        ON CONFLICT(day, app) DO UPDATE SET
                            down_bytes = down_bytes + excluded.down_bytes,
                            up_bytes = up_bytes + excluded.up_bytes;
                        """;
                    var pD = cmd.Parameters.Add("$d", SqliteType.Text);
                    var pA = cmd.Parameters.Add("$a", SqliteType.Text);
                    var pDn = cmd.Parameters.Add("$dn", SqliteType.Integer);
                    var pUp = cmd.Parameters.Add("$up", SqliteType.Integer);
                    foreach (var ((day, app), val) in apps)
                    {
                        pD.Value = day; pA.Value = app; pDn.Value = val.Down; pUp.Value = val.Up;
                        cmd.ExecuteNonQuery();
                    }
                }
                if (sites.Count > 0)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO site_daily_usage (day, site, down_bytes, up_bytes) VALUES ($d, $s, $dn, $up)
                        ON CONFLICT(day, site) DO UPDATE SET
                            down_bytes = down_bytes + excluded.down_bytes,
                            up_bytes = up_bytes + excluded.up_bytes;
                        """;
                    var pD = cmd.Parameters.Add("$d", SqliteType.Text);
                    var pS = cmd.Parameters.Add("$s", SqliteType.Text);
                    var pDn = cmd.Parameters.Add("$dn", SqliteType.Integer);
                    var pUp = cmd.Parameters.Add("$up", SqliteType.Integer);
                    foreach (var ((day, site), val) in sites)
                    {
                        pD.Value = day; pS.Value = site; pDn.Value = val.Down; pUp.Value = val.Up;
                        cmd.ExecuteNonQuery();
                    }
                }
                if (paths.Count > 0)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO app_paths (app, exe_path) VALUES ($a, $p)
                        ON CONFLICT(app) DO UPDATE SET exe_path = excluded.exe_path;
                        """;
                    var pA = cmd.Parameters.Add("$a", SqliteType.Text);
                    var pP = cmd.Parameters.Add("$p", SqliteType.Text);
                    foreach (var (app, exe) in paths)
                    {
                        pA.Value = app; pP.Value = exe;
                        cmd.ExecuteNonQuery();
                    }
                }
            });
        }
        catch (SqliteException)
        {
            lock (_lock)
            {
                foreach (var (k, v) in apps)
                {
                    if (!_pendingApps.TryGetValue(k, out var cur)) _pendingApps[k] = cur = new Pair();
                    cur.Down += v.Down; cur.Up += v.Up;
                }
                foreach (var (k, v) in sites)
                {
                    if (!_pendingSites.TryGetValue(k, out var cur)) _pendingSites[k] = cur = new Pair();
                    cur.Down += v.Down; cur.Up += v.Up;
                }
                foreach (var (k, v) in paths) _pendingPaths[k] = v;
                _dirty = true;
            }
        }
    }

    private void Prune()
    {
        if (_days.Count <= KeepDays) return;
        foreach (string k in _days.Keys.OrderBy(x => x, StringComparer.Ordinal).Take(_days.Count - KeepDays).ToList())
            _days.Remove(k);
    }

    public void Clear()
    {
        lock (_lock)
        {
            _days = new();
            _pendingApps.Clear();
            _pendingSites.Clear();
            _dirty = false;
        }
        _db.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM app_daily_usage; DELETE FROM site_daily_usage;";
            cmd.ExecuteNonQuery();
        });
    }

    public (List<UsageItem> Apps, List<UsageItem> Sites) Range(DateTime from, DateTime to)
    {
        var apps = new Dictionary<string, Pair>();
        var sites = new Dictionary<string, Pair>();
        string fromKey = Key(from.Date);
        string toKey = Key(to.Date);
        lock (_lock)
        {
            foreach (var (key, day) in _days)
            {
                if (key.Length != 10) continue;
                if (string.CompareOrdinal(key, fromKey) < 0 || string.CompareOrdinal(key, toKey) > 0) continue;
                foreach (var (n, p) in day.Apps) Bump(apps, n, p.Down, p.Up);
                foreach (var (n, p) in day.Sites) Bump(sites, n, p.Down, p.Up);
            }
        }
        return (ToList(apps), ToList(sites));
    }

    public long AppTotal(string app, DateTime from, DateTime to)
    {
        long total = 0;
        string fromKey = Key(from.Date);
        string toKey = Key(to.Date);
        lock (_lock)
        {
            foreach (var (key, day) in _days)
            {
                if (key.Length != 10) continue;
                if (string.CompareOrdinal(key, fromKey) < 0 || string.CompareOrdinal(key, toKey) > 0) continue;
                if (day.Apps.TryGetValue(app, out var p)) total += p.Down + p.Up;
            }
        }
        return total;
    }

    public bool HasApp(string app)
    {
        lock (_lock) return _paths.ContainsKey(app) || _days.Values.Any(d => d.Apps.ContainsKey(app));
    }

    private static List<UsageItem> ToList(Dictionary<string, Pair> d) =>
        d.Select(kv => new UsageItem(kv.Key, kv.Value.Down, kv.Value.Up)).OrderByDescending(i => i.Total).ToList();

    public static List<UsageItem> GroupByPlatform(IEnumerable<UsageItem> sites)
    {
        var g = new Dictionary<string, Pair>();
        foreach (var s in sites)
        {
            string key = PlatformCatalog.Platform(s.Name);
            Bump(g, key, s.Down, s.Up);
        }
        return ToList(g);
    }
}

using System.Globalization;
using Microsoft.Data.Sqlite;

namespace TrafficMonitor.Services;

public sealed class DayUsage
{
    public long Down { get; set; }
    public long Up { get; set; }
}

/// <summary>Davr boshi (kun / haftaning dushanbasi / oyning 1-kuni) va jami sarf.</summary>
public sealed record UsageRow(DateTime Start, long Down, long Up)
{
    public long Total => Down + Up;
}

/// <summary>Kunlik va soatlik jami sarfni SQLite WAL bazasida saqlaydi.</summary>
public sealed class UsageStore
{
    private readonly NetMeterDb _db;
    private readonly object _lock = new();
    private Dictionary<string, DayUsage> _days = new();
    private readonly Dictionary<string, DayUsage> _pendingDays = new();
    private readonly Dictionary<string, DayUsage> _pendingHours = new();
    private bool _dirty;

    public UsageStore(NetMeterDb? db = null) => _db = db ?? NetMeterDb.Default;

    private static string Key(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string HourKey(DateTime d) => d.ToString("yyyy-MM-dd HH", CultureInfo.InvariantCulture);

    private static bool TryParseKey(string key, out DateTime date) =>
        DateTime.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public void Load()
    {
        var loaded = _db.Query(conn =>
        {
            var dict = new Dictionary<string, DayUsage>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT day, down_bytes, up_bytes FROM daily_usage";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                dict[r.GetString(0)] = new DayUsage { Down = r.GetInt64(1), Up = r.GetInt64(2) };
            return dict;
        });

        lock (_lock)
        {
            _days = loaded;
            _pendingDays.Clear();
            _pendingHours.Clear();
            _dirty = false;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _days = new();
            _pendingDays.Clear();
            _pendingHours.Clear();
            _dirty = false;
        }
        _db.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM daily_usage; DELETE FROM hourly_usage;";
            cmd.ExecuteNonQuery();
        });
    }

    public void Add(long down, long up) => AddAt(DateTime.Now, down, up);

    public void AddAt(DateTime localNow, long down, long up)
    {
        if (down <= 0 && up <= 0) return;
        long dn = Math.Max(0, down), u = Math.Max(0, up);
        lock (_lock)
        {
            string k = Key(localNow);
            if (!_days.TryGetValue(k, out var d)) _days[k] = d = new DayUsage();
            d.Down += dn;
            d.Up += u;

            if (!_pendingDays.TryGetValue(k, out var pd)) _pendingDays[k] = pd = new DayUsage();
            pd.Down += dn;
            pd.Up += u;

            string hk = HourKey(localNow);
            if (!_pendingHours.TryGetValue(hk, out var ph)) _pendingHours[hk] = ph = new DayUsage();
            ph.Down += dn;
            ph.Up += u;

            _dirty = true;
        }
    }

    public void Save()
    {
        Dictionary<string, DayUsage> daysToFlush;
        Dictionary<string, DayUsage> hoursToFlush;
        lock (_lock)
        {
            if (!_dirty) return;
            daysToFlush = new Dictionary<string, DayUsage>(_pendingDays);
            hoursToFlush = new Dictionary<string, DayUsage>(_pendingHours);
            _pendingDays.Clear();
            _pendingHours.Clear();
            _dirty = false;
        }

        try
        {
            _db.Execute((conn, tx) =>
            {
                if (daysToFlush.Count > 0)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO daily_usage (day, down_bytes, up_bytes) VALUES ($d, $dn, $up)
                        ON CONFLICT(day) DO UPDATE SET
                            down_bytes = down_bytes + excluded.down_bytes,
                            up_bytes = up_bytes + excluded.up_bytes;
                        """;
                    var pD = cmd.Parameters.Add("$d", SqliteType.Text);
                    var pDn = cmd.Parameters.Add("$dn", SqliteType.Integer);
                    var pUp = cmd.Parameters.Add("$up", SqliteType.Integer);
                    foreach (var (day, val) in daysToFlush)
                    {
                        pD.Value = day; pDn.Value = val.Down; pUp.Value = val.Up;
                        cmd.ExecuteNonQuery();
                    }
                }
                if (hoursToFlush.Count > 0)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO hourly_usage (hour_key, down_bytes, up_bytes) VALUES ($h, $dn, $up)
                        ON CONFLICT(hour_key) DO UPDATE SET
                            down_bytes = down_bytes + excluded.down_bytes,
                            up_bytes = up_bytes + excluded.up_bytes;
                        """;
                    var pH = cmd.Parameters.Add("$h", SqliteType.Text);
                    var pDn = cmd.Parameters.Add("$dn", SqliteType.Integer);
                    var pUp = cmd.Parameters.Add("$up", SqliteType.Integer);
                    foreach (var (hk, val) in hoursToFlush)
                    {
                        pH.Value = hk; pDn.Value = val.Down; pUp.Value = val.Up;
                        cmd.ExecuteNonQuery();
                    }
                }
            });
        }
        catch (SqliteException)
        {
            lock (_lock)
            {
                foreach (var (k, v) in daysToFlush)
                {
                    if (!_pendingDays.TryGetValue(k, out var cur)) _pendingDays[k] = cur = new DayUsage();
                    cur.Down += v.Down; cur.Up += v.Up;
                }
                foreach (var (k, v) in hoursToFlush)
                {
                    if (!_pendingHours.TryGetValue(k, out var cur)) _pendingHours[k] = cur = new DayUsage();
                    cur.Down += v.Down; cur.Up += v.Up;
                }
                _dirty = true;
            }
        }
    }

    private List<(DateTime Date, DayUsage Usage)> Entries()
    {
        var list = new List<(DateTime, DayUsage)>(_days.Count);
        foreach (var kv in _days)
            if (TryParseKey(kv.Key, out var date))
                list.Add((date, kv.Value));
        return list;
    }

    public (long Down, long Up) Range(DateTime from, DateTime to)
    {
        string fromKey = Key(from.Date);
        string toKey = Key(to.Date);
        lock (_lock)
        {
            long d = 0, u = 0;
            foreach (var (key, usage) in _days)
            {
                if (key.Length != 10) continue;
                if (string.CompareOrdinal(key, fromKey) >= 0 && string.CompareOrdinal(key, toKey) <= 0)
                {
                    d += usage.Down;
                    u += usage.Up;
                }
            }
            return (d, u);
        }
    }

    public List<UsageRow> Daily(int max = 400)
    {
        lock (_lock)
            return Entries()
                .OrderByDescending(e => e.Date)
                .Take(max)
                .Select(e => new UsageRow(e.Date, e.Usage.Down, e.Usage.Up))
                .ToList();
    }

    public List<UsageRow> Weekly(int max = 160)
    {
        lock (_lock)
            return Entries()
                .GroupBy(e => (Year: ISOWeek.GetYear(e.Date), Week: ISOWeek.GetWeekOfYear(e.Date)))
                .OrderByDescending(g => g.Key.Year).ThenByDescending(g => g.Key.Week)
                .Take(max)
                .Select(g => new UsageRow(
                    ISOWeek.ToDateTime(g.Key.Year, g.Key.Week, DayOfWeek.Monday),
                    g.Sum(e => e.Usage.Down),
                    g.Sum(e => e.Usage.Up)))
                .ToList();
    }

    public List<UsageRow> Monthly(int max = 120)
    {
        lock (_lock)
            return Entries()
                .GroupBy(e => (e.Date.Year, e.Date.Month))
                .OrderByDescending(g => g.Key.Year).ThenByDescending(g => g.Key.Month)
                .Take(max)
                .Select(g => new UsageRow(
                    new DateTime(g.Key.Year, g.Key.Month, 1),
                    g.Sum(e => e.Usage.Down),
                    g.Sum(e => e.Usage.Up)))
                .ToList();
    }

    public List<UsageRow> Hourly(DateTime day)
    {
        Save();
        string prefix = Key(day) + " ";
        var map = _db.Query(conn =>
        {
            var d = new Dictionary<string, (long Down, long Up)>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT hour_key, down_bytes, up_bytes FROM hourly_usage WHERE hour_key LIKE $p";
            cmd.Parameters.AddWithValue("$p", prefix + "%");
            using var r = cmd.ExecuteReader();
            while (r.Read()) d[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2));
            return d;
        });

        var list = new List<UsageRow>(24);
        for (int h = 0; h < 24; h++)
        {
            var dt = day.Date.AddHours(h);
            map.TryGetValue(HourKey(dt), out var val);
            list.Add(new UsageRow(dt, val.Down, val.Up));
        }
        return list;
    }

    /// <summary>#9 7x24 Haftalik (Dush=0..Yak=6 x 00..23) issiqlik matritsasi.</summary>
    public long[,] WeeklyHourMatrix(int lookbackDays = 28)
    {
        Save();
        var matrix = new long[7, 24];
        string fromKey = Key(DateTime.Today.AddDays(-Math.Max(1, lookbackDays)));
        try
        {
            _db.Query(conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT hour_key, down_bytes, up_bytes FROM hourly_usage WHERE hour_key >= $f;";
                cmd.Parameters.AddWithValue("$f", fromKey);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    string hk = r.GetString(0);
                    if (hk.Length >= 13 &&
                        DateTime.TryParseExact(hk[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) &&
                        int.TryParse(hk.Substring(11, 2), out int hr) && hr >= 0 && hr < 24)
                    {
                        int dow = ((int)d.DayOfWeek + 6) % 7; // Monday=0 .. Sunday=6
                        matrix[dow, hr] += r.GetInt64(1) + r.GetInt64(2);
                    }
                }
                return 0;
            });
        }
        catch { }
        return matrix;
    }
}

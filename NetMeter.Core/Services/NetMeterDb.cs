using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

/// <summary>
/// NetMeter 2.0 SQLite WAL ma'lumotlar bazasi.
/// Barcha jadvallarni boshqaradi va 1.4.1 JSON fayllaridan bir martalik importni amalga oshiradi.
/// </summary>
public sealed class NetMeterDb : IDisposable
{
    private static readonly Lazy<NetMeterDb> _default = new(() =>
    {
        AppPaths.MigrateLegacyData();
        var db = new NetMeterDb(AppPaths.DbFile);
        db.Initialize();
        db.ImportLegacyJsonIfEmpty(AppPaths.DataDir);
        return db;
    });

    public static NetMeterDb Default => _default.Value;

    private readonly string _dbPath;
    private readonly string _connStr;
    private readonly object _lock = new();
    private bool _initialized;

    public string DbPath => _dbPath;

    public NetMeterDb(string? dbPath = null)
    {
        _dbPath = dbPath ?? AppPaths.DbFile;
        _connStr = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 5
        }.ToString();
    }

    public SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connStr);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-8000;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    public void Initialize()
    {
        lock (_lock)
        {
            if (_initialized) return;
            string? dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS daily_usage (
                    day TEXT PRIMARY KEY,
                    down_bytes INTEGER NOT NULL DEFAULT 0,
                    up_bytes INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS hourly_usage (
                    hour_key TEXT PRIMARY KEY,
                    down_bytes INTEGER NOT NULL DEFAULT 0,
                    up_bytes INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS app_daily_usage (
                    day TEXT NOT NULL,
                    app TEXT NOT NULL,
                    down_bytes INTEGER NOT NULL DEFAULT 0,
                    up_bytes INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (day, app)
                );
                CREATE TABLE IF NOT EXISTS site_daily_usage (
                    day TEXT NOT NULL,
                    site TEXT NOT NULL,
                    down_bytes INTEGER NOT NULL DEFAULT 0,
                    up_bytes INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (day, site)
                );
                CREATE TABLE IF NOT EXISTS app_paths (
                    app TEXT PRIMARY KEY,
                    exe_path TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS minute_history (
                    minute_epoch INTEGER PRIMARY KEY,
                    down_bps REAL NOT NULL,
                    up_bps REAL NOT NULL
                );
                CREATE TABLE IF NOT EXISTS outages (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    started_utc TEXT NOT NULL,
                    ended_utc TEXT,
                    target TEXT NOT NULL,
                    duration_sec REAL NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS uptime_daily (
                    day TEXT PRIMARY KEY,
                    checks_ok INTEGER NOT NULL DEFAULT 0,
                    checks_fail INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS limit_rules (
                    app TEXT PRIMARY KEY,
                    json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS network_filters (
                    id TEXT PRIMARY KEY,
                    json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS ask_decisions (
                    app TEXT PRIMARY KEY,
                    allowed INTEGER NOT NULL,
                    updated_utc TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS alerts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    created_utc TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    title TEXT NOT NULL,
                    message TEXT NOT NULL,
                    acknowledged INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS app_site_daily_usage (
                    day TEXT NOT NULL,
                    app TEXT NOT NULL,
                    site TEXT NOT NULL,
                    down_bytes INTEGER NOT NULL DEFAULT 0,
                    up_bytes INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (day, app, site)
                );
                CREATE TABLE IF NOT EXISTS speed_tests (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    tested_utc TEXT NOT NULL,
                    ping_ms REAL NOT NULL,
                    jitter_ms REAL NOT NULL,
                    down_mbps REAL NOT NULL,
                    up_mbps REAL NOT NULL,
                    server TEXT NOT NULL DEFAULT '',
                    isp TEXT NOT NULL DEFAULT ''
                );
                CREATE TABLE IF NOT EXISTS schedule_rules (
                    id TEXT PRIMARY KEY,
                    json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS shield_meta (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS shield_custom_rules (
                    domain TEXT PRIMARY KEY,
                    is_allow INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS shield_daily_stats (
                    day TEXT PRIMARY KEY,
                    total_queries INTEGER NOT NULL DEFAULT 0,
                    blocked_queries INTEGER NOT NULL DEFAULT 0,
                    categories_json TEXT NOT NULL DEFAULT '{}',
                    top_json TEXT NOT NULL DEFAULT '[]'
                );
                CREATE TABLE IF NOT EXISTS shield_url_rules (
                    id TEXT PRIMARY KEY,
                    pattern TEXT NOT NULL,
                    category TEXT NOT NULL DEFAULT 'Banner',
                    enabled INTEGER NOT NULL DEFAULT 1
                );
                CREATE TABLE IF NOT EXISTS shield_filter_urls (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    url TEXT NOT NULL,
                    category TEXT NOT NULL DEFAULT 'Ads',
                    enabled INTEGER NOT NULL DEFAULT 1,
                    rule_count INTEGER NOT NULL DEFAULT 0,
                    last_updated_utc TEXT
                );
                CREATE TABLE IF NOT EXISTS lan_devices (
                    mac TEXT PRIMARY KEY,
                    custom_name TEXT NOT NULL DEFAULT '',
                    trusted INTEGER NOT NULL DEFAULT 0
                );
                CREATE TABLE IF NOT EXISTS geo_blocked_countries (
                    code TEXT PRIMARY KEY
                );
                CREATE TABLE IF NOT EXISTS automation_rules (
                    id TEXT PRIMARY KEY,
                    json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS download_history (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    app TEXT NOT NULL,
                    site TEXT NOT NULL DEFAULT '',
                    bytes INTEGER NOT NULL DEFAULT 0,
                    duration_sec REAL NOT NULL DEFAULT 0,
                    avg_bps REAL NOT NULL DEFAULT 0,
                    finished_utc TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS idle_daily_usage (
                    day TEXT NOT NULL,
                    app TEXT NOT NULL,
                    down_bytes INTEGER NOT NULL DEFAULT 0,
                    up_bytes INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (day, app)
                );
                CREATE TABLE IF NOT EXISTS app_quotas (
                    app TEXT PRIMARY KEY,
                    daily_limit_bytes INTEGER NOT NULL DEFAULT 0,
                    action TEXT NOT NULL DEFAULT 'Throttle',
                    throttle_bps INTEGER NOT NULL DEFAULT 262144,
                    enabled INTEGER NOT NULL DEFAULT 1
                );
                CREATE TABLE IF NOT EXISTS vpn_benchmarks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    tested_utc TEXT NOT NULL,
                    vpn_active INTEGER NOT NULL,
                    vpn_name TEXT NOT NULL DEFAULT '',
                    down_mbps REAL NOT NULL,
                    up_mbps REAL NOT NULL,
                    ping_ms REAL NOT NULL,
                    external_ip TEXT NOT NULL DEFAULT ''
                );
                CREATE TABLE IF NOT EXISTS traffic_sessions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL,
                    started_utc TEXT NOT NULL,
                    ended_utc TEXT NOT NULL,
                    down_bytes INTEGER NOT NULL DEFAULT 0,
                    up_bytes INTEGER NOT NULL DEFAULT 0,
                    top_apps TEXT NOT NULL DEFAULT ''
                );
                CREATE TABLE IF NOT EXISTS app_groups (
                    name TEXT PRIMARY KEY,
                    apps_csv TEXT NOT NULL DEFAULT '',
                    cap_bps INTEGER NOT NULL DEFAULT 0,
                    enabled INTEGER NOT NULL DEFAULT 1
                );
                CREATE TABLE IF NOT EXISTS domain_throttles (
                    domain TEXT PRIMARY KEY,
                    cap_bps INTEGER NOT NULL DEFAULT 0,
                    enabled INTEGER NOT NULL DEFAULT 1
                );
                CREATE TABLE IF NOT EXISTS network_snapshots (
                    id TEXT PRIMARY KEY,
                    label TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    payload_json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS proxy_routes (
                    id TEXT PRIMARY KEY,
                    app TEXT NOT NULL,
                    mode TEXT NOT NULL DEFAULT 'Socks5',
                    host TEXT NOT NULL DEFAULT '127.0.0.1',
                    port INTEGER NOT NULL DEFAULT 1080,
                    enabled INTEGER NOT NULL DEFAULT 1
                );
                CREATE TABLE IF NOT EXISTS wifi_signal_history (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ts_utc TEXT NOT NULL,
                    signal_pct INTEGER NOT NULL,
                    ssid TEXT NOT NULL DEFAULT '',
                    connected INTEGER NOT NULL DEFAULT 1
                );
                """;
            cmd.ExecuteNonQuery();
            EnsureColumnNames(conn);
            _initialized = true;
        }
    }

    private static readonly (string Table, string OldCol, string NewCol)[] ColumnRenames =
    {
        ("daily_usage", "down", "down_bytes"),
        ("daily_usage", "up", "up_bytes"),
        ("hourly_usage", "down", "down_bytes"),
        ("hourly_usage", "up", "up_bytes"),
        ("app_daily_usage", "down", "down_bytes"),
        ("app_daily_usage", "up", "up_bytes"),
        ("site_daily_usage", "down", "down_bytes"),
        ("site_daily_usage", "up", "up_bytes"),
        ("minute_history", "minute_utc", "minute_epoch"),
        ("minute_history", "down", "down_bps"),
        ("minute_history", "up", "up_bps"),
        ("outages", "start_utc", "started_utc"),
        ("outages", "end_utc", "ended_utc"),
        ("uptime_daily", "ok_count", "checks_ok"),
        ("uptime_daily", "fail_count", "checks_fail"),
        ("ask_decisions", "allow", "allowed"),
        ("alerts", "ack", "acknowledged"),
    };

    private static void EnsureColumnNames(SqliteConnection conn)
    {
        var cache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (table, oldCol, newCol) in ColumnRenames)
        {
            if (!cache.TryGetValue(table, out var cols))
            {
                cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var info = conn.CreateCommand();
                info.CommandText = $"PRAGMA table_info({table})";
                using var r = info.ExecuteReader();
                while (r.Read()) cols.Add(r.GetString(1));
                cache[table] = cols;
            }
            if (cols.Contains(oldCol) && !cols.Contains(newCol))
            {
                using var alt = conn.CreateCommand();
                alt.CommandText = $"ALTER TABLE {table} RENAME COLUMN {oldCol} TO {newCol}";
                alt.ExecuteNonQuery();
                cols.Remove(oldCol);
                cols.Add(newCol);
            }
        }
    }

    private sealed record LegacyMinuteEntry(long M, double D, double U);

    /// <summary>
    /// Agar bazadagi tegishli jadvallar bo'sh bo'lsa, 1.4.1 JSON fayllaridan (usage.json, apps.json,
    /// apps.json.paths, history.json, limits.json) barcha tarixiy ma'lumotlarni bir tranzaksiyada import qiladi.
    /// </summary>
    public void ImportLegacyJsonIfEmpty(string? dataDir = null)
    {
        string dir = dataDir ?? Path.GetDirectoryName(_dbPath) ?? AppPaths.DataDir;
        lock (_lock)
        {
            Initialize();
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            // 1. usage.json -> daily_usage
            string usageFile = Path.Combine(dir, "usage.json");
            if (IsTableEmpty(conn, tx, "daily_usage") && File.Exists(usageFile))
            {
                try
                {
                    var dict = JsonSerializer.Deserialize<Dictionary<string, DayUsage>>(File.ReadAllText(usageFile));
                    if (dict != null)
                    {
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT OR IGNORE INTO daily_usage (day, down_bytes, up_bytes) VALUES ($d, $dn, $up)";
                        var pD = ins.Parameters.Add("$d", SqliteType.Text);
                        var pDn = ins.Parameters.Add("$dn", SqliteType.Integer);
                        var pUp = ins.Parameters.Add("$up", SqliteType.Integer);
                        foreach (var (day, u) in dict)
                        {
                            pD.Value = day;
                            pDn.Value = Math.Max(0, u.Down);
                            pUp.Value = Math.Max(0, u.Up);
                            ins.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            }

            // 2. apps.json -> app_daily_usage & site_daily_usage
            string appsFile = Path.Combine(dir, "apps.json");
            if (IsTableEmpty(conn, tx, "app_daily_usage") && File.Exists(appsFile))
            {
                try
                {
                    var dict = JsonSerializer.Deserialize<Dictionary<string, DayApps>>(File.ReadAllText(appsFile));
                    if (dict != null)
                    {
                        using var insApp = conn.CreateCommand();
                        insApp.Transaction = tx;
                        insApp.CommandText = "INSERT OR IGNORE INTO app_daily_usage (day, app, down_bytes, up_bytes) VALUES ($d, $a, $dn, $up)";
                        var paD = insApp.Parameters.Add("$d", SqliteType.Text);
                        var paA = insApp.Parameters.Add("$a", SqliteType.Text);
                        var paDn = insApp.Parameters.Add("$dn", SqliteType.Integer);
                        var paUp = insApp.Parameters.Add("$up", SqliteType.Integer);

                        using var insSite = conn.CreateCommand();
                        insSite.Transaction = tx;
                        insSite.CommandText = "INSERT OR IGNORE INTO site_daily_usage (day, site, down_bytes, up_bytes) VALUES ($d, $s, $dn, $up)";
                        var psD = insSite.Parameters.Add("$d", SqliteType.Text);
                        var psS = insSite.Parameters.Add("$s", SqliteType.Text);
                        var psDn = insSite.Parameters.Add("$dn", SqliteType.Integer);
                        var psUp = insSite.Parameters.Add("$up", SqliteType.Integer);

                        foreach (var (day, data) in dict)
                        {
                            foreach (var (app, p) in data.Apps)
                            {
                                paD.Value = day; paA.Value = app;
                                paDn.Value = Math.Max(0, p.Down); paUp.Value = Math.Max(0, p.Up);
                                insApp.ExecuteNonQuery();
                            }
                            foreach (var (site, p) in data.Sites)
                            {
                                psD.Value = day; psS.Value = site;
                                psDn.Value = Math.Max(0, p.Down); psUp.Value = Math.Max(0, p.Up);
                                insSite.ExecuteNonQuery();
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            }

            // 3. apps.json.paths -> app_paths
            string pathsFile = Path.Combine(dir, "apps.json.paths");
            if (IsTableEmpty(conn, tx, "app_paths") && File.Exists(pathsFile))
            {
                try
                {
                    var paths = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(pathsFile));
                    if (paths != null)
                    {
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT OR IGNORE INTO app_paths (app, exe_path) VALUES ($a, $p)";
                        var pA = ins.Parameters.Add("$a", SqliteType.Text);
                        var pP = ins.Parameters.Add("$p", SqliteType.Text);
                        foreach (var (app, path) in paths)
                        {
                            if (string.IsNullOrWhiteSpace(path)) continue;
                            pA.Value = app; pP.Value = path;
                            ins.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            }

            // 4. history.json -> minute_history
            string histFile = Path.Combine(dir, "history.json");
            if (IsTableEmpty(conn, tx, "minute_history") && File.Exists(histFile))
            {
                try
                {
                    var list = JsonSerializer.Deserialize<List<LegacyMinuteEntry>>(File.ReadAllText(histFile));
                    if (list != null)
                    {
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT OR IGNORE INTO minute_history (minute_epoch, down_bps, up_bps) VALUES ($m, $d, $u)";
                        var pM = ins.Parameters.Add("$m", SqliteType.Integer);
                        var pD = ins.Parameters.Add("$d", SqliteType.Real);
                        var pU = ins.Parameters.Add("$u", SqliteType.Real);
                        foreach (var e in list)
                        {
                            if (e.M <= 0) continue;
                            pM.Value = e.M; pD.Value = e.D; pU.Value = e.U;
                            ins.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            }

            // 5. limits.json -> limit_rules
            string limitsFile = Path.Combine(dir, "limits.json");
            if (IsTableEmpty(conn, tx, "limit_rules") && File.Exists(limitsFile))
            {
                try
                {
                    var rules = JsonSerializer.Deserialize<List<LimitRule>>(File.ReadAllText(limitsFile));
                    if (rules != null)
                    {
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT OR IGNORE INTO limit_rules (app, json) VALUES ($a, $j)";
                        var pA = ins.Parameters.Add("$a", SqliteType.Text);
                        var pJ = ins.Parameters.Add("$j", SqliteType.Text);
                        foreach (var r in rules)
                        {
                            if (string.IsNullOrWhiteSpace(r.App)) continue;
                            pA.Value = r.App;
                            pJ.Value = JsonSerializer.Serialize(r);
                            ins.ExecuteNonQuery();
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            }

            tx.Commit();
        }
    }

    private static bool IsTableEmpty(SqliteConnection conn, SqliteTransaction tx, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT EXISTS(SELECT 1 FROM {table} LIMIT 1)";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 0;
    }

    public void Execute(Action<SqliteConnection, SqliteTransaction> work)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                lock (_lock)
                {
                    Initialize();
                    using var conn = OpenConnection();
                    using var tx = conn.BeginTransaction();
                    work(conn, tx);
                    tx.Commit();
                }
                return;
            }
            catch (SqliteException ex) when ((ex.SqliteErrorCode == 5 || ex.SqliteErrorCode == 6) && attempt < 3)
            {
                Thread.Sleep(attempt == 0 ? 35 : attempt == 1 ? 90 : 200);
            }
        }
    }

    public T Query<T>(Func<SqliteConnection, T> work)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                lock (_lock)
                {
                    Initialize();
                    using var conn = OpenConnection();
                    return work(conn);
                }
            }
            catch (SqliteException ex) when ((ex.SqliteErrorCode == 5 || ex.SqliteErrorCode == 6) && attempt < 3)
            {
                Thread.Sleep(attempt == 0 ? 35 : attempt == 1 ? 90 : 200);
            }
        }
    }

    /// <summary>SQLite WAL ni ixchamlashtiradi va so'rovlar indeksini optimallashtiradi.</summary>
    public void OptimizeAndCheckpoint()
    {
        try
        {
            lock (_lock)
            {
                if (!_initialized) return;
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA optimize; PRAGMA wal_checkpoint(TRUNCATE);";
                cmd.ExecuteNonQuery();
            }
        }
        catch { }
    }

    /// <summary>Jonli ishlayotgan WAL bazadan atomik, buzilmas SQLite nusxasini (online backup) yaratadi.</summary>
    public void ExportSnapshotTo(string destDbPath)
    {
        string? dir = Path.GetDirectoryName(destDbPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(destDbPath)) File.Delete(destDbPath);

        lock (_lock)
        {
            Initialize();
            using var src = OpenConnection();
            var dstCs = new SqliteConnectionStringBuilder { DataSource = destDbPath, Pooling = false }.ToString();
            using var dst = new SqliteConnection(dstCs);
            dst.Open();
            src.BackupDatabase(dst);
        }
    }

    public void Dispose() { }
}

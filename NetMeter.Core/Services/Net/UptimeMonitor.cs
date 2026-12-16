using System.Globalization;
using System.Net.NetworkInformation;
using Microsoft.Data.Sqlite;

namespace TrafficMonitor.Services.Net;

public sealed record OutageRecord(long Id, DateTime StartedUtc, DateTime? EndedUtc, string Target, double DurationSec);

/// <summary>Har 10 soniyada internet mavjudligini tekshiradi va uzilishlarni outages / uptime_daily jadvallariga yozadi.</summary>
public sealed class UptimeMonitor : IDisposable
{
    private readonly NetMeterDb _db;
    private readonly Func<string> _targetProvider;
    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private long? _openOutageId;
    private DateTime _outageStartUtc;

    public bool IsOnline { get; private set; } = true;
    public event Action<bool, OutageRecord?>? StatusChanged;

    public UptimeMonitor(NetMeterDb? db = null, Func<string>? targetProvider = null)
    {
        _db = db ?? NetMeterDb.Default;
        _targetProvider = targetProvider ?? (() => "1.1.1.1");
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                await CheckOnceAsync(ct).ConfigureAwait(false);
                try { await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }, ct);
    }

    public async Task<bool> CheckOnceAsync(CancellationToken ct = default)
    {
        string target = _targetProvider();
        if (string.IsNullOrWhiteSpace(target)) target = "1.1.1.1";

        bool ok = false;
        try
        {
            using var p = new Ping();
            var reply = await p.SendPingAsync(target, 2500).ConfigureAwait(false);
            ok = reply.Status == IPStatus.Success;
        }
        catch { ok = false; }

        RecordCheck(ok, target, DateTime.UtcNow);
        return ok;
    }

    public void RecordCheck(bool ok, string target, DateTime utcNow)
    {
        string day = utcNow.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        OutageRecord? eventRecord = null;
        bool notify = false;

        lock (_lock)
        {
            _db.Execute((conn, tx) =>
            {
                using (var up = conn.CreateCommand())
                {
                    up.Transaction = tx;
                    up.CommandText = """
                        INSERT INTO uptime_daily (day, checks_ok, checks_fail) VALUES ($d, $ok, $fail)
                        ON CONFLICT(day) DO UPDATE SET
                            checks_ok = checks_ok + excluded.checks_ok,
                            checks_fail = checks_fail + excluded.checks_fail;
                        """;
                    up.Parameters.AddWithValue("$d", day);
                    up.Parameters.AddWithValue("$ok", ok ? 1 : 0);
                    up.Parameters.AddWithValue("$fail", ok ? 0 : 1);
                    up.ExecuteNonQuery();
                }

                if (!ok && _openOutageId == null)
                {
                    _outageStartUtc = utcNow;
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO outages (started_utc, target) VALUES ($s, $t); SELECT last_insert_rowid();";
                    ins.Parameters.AddWithValue("$s", utcNow.ToString("O"));
                    ins.Parameters.AddWithValue("$t", target);
                    _openOutageId = Convert.ToInt64(ins.ExecuteScalar(), CultureInfo.InvariantCulture);
                    IsOnline = false;
                    notify = true;
                    eventRecord = new OutageRecord(_openOutageId.Value, utcNow, null, target, 0);
                }
                else if (ok && _openOutageId != null)
                {
                    double dur = Math.Max(0, (utcNow - _outageStartUtc).TotalSeconds);
                    using var cls = conn.CreateCommand();
                    cls.Transaction = tx;
                    cls.CommandText = "UPDATE outages SET ended_utc = $e, duration_sec = $dur WHERE id = $id";
                    cls.Parameters.AddWithValue("$e", utcNow.ToString("O"));
                    cls.Parameters.AddWithValue("$dur", dur);
                    cls.Parameters.AddWithValue("$id", _openOutageId.Value);
                    cls.ExecuteNonQuery();
                    IsOnline = true;
                    notify = true;
                    eventRecord = new OutageRecord(_openOutageId.Value, _outageStartUtc, utcNow, target, dur);
                    _openOutageId = null;
                }
            });
        }

        if (notify) StatusChanged?.Invoke(IsOnline, eventRecord);
    }

    public double TodayUptimePercent(DateTime localNow)
    {
        string day = localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return _db.Query(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT checks_ok, checks_fail FROM uptime_daily WHERE day = $d";
            cmd.Parameters.AddWithValue("$d", day);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return 100.0;
            long ok = r.GetInt64(0), fail = r.GetInt64(1);
            long total = ok + fail;
            return total == 0 ? 100.0 : ok * 100.0 / total;
        });
    }

    public List<OutageRecord> RecentOutages(int max = 20) => _db.Query(conn =>
    {
        var list = new List<OutageRecord>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, started_utc, ended_utc, target, duration_sec FROM outages ORDER BY id DESC LIMIT $m";
        cmd.Parameters.AddWithValue("$m", max);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var start = DateTime.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            DateTime? end = r.IsDBNull(2) ? null : DateTime.Parse(r.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            list.Add(new OutageRecord(r.GetInt64(0), start, end, r.GetString(3), r.GetDouble(4)));
        }
        return list;
    });

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}

using Microsoft.Data.Sqlite;

namespace TrafficMonitor.Services;

/// <summary>
/// Oxirgi 24 soatlik tezlik tarixi (daqiqaga o'rtacha), SQLite WAL bazasida saqlanadi.
/// </summary>
public sealed class MinuteHistory
{
    public const int Capacity = 1440;

    private readonly double[] _down = new double[Capacity];
    private readonly double[] _up = new double[Capacity];
    private readonly long[] _stamp = new long[Capacity];
    private readonly object _lock = new();
    private readonly NetMeterDb _db;
    private readonly Dictionary<long, (double Down, double Up)> _pending = new();

    private long _cur;
    private double _sumD, _sumU;
    private int _n;
    private bool _dirty;

    public MinuteHistory(NetMeterDb? db = null) => _db = db ?? NetMeterDb.Default;

    public static long MinuteOf(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds() / 60;

    public void Add(DateTime utcNow, double downBps, double upBps)
    {
        long m = MinuteOf(utcNow);
        lock (_lock)
        {
            if (m != _cur)
            {
                Flush();
                _cur = m;
            }
            _sumD += downBps;
            _sumU += upBps;
            _n++;
        }
    }

    private void Flush()
    {
        if (_n > 0 && _cur > 0)
        {
            int slot = (int)(_cur % Capacity);
            double d = _sumD / _n;
            double u = _sumU / _n;
            _down[slot] = d;
            _up[slot] = u;
            _stamp[slot] = _cur;
            _pending[_cur] = (d, u);
            _dirty = true;
        }
        _sumD = _sumU = 0;
        _n = 0;
    }

    public (double[] Down, double[] Up) Last(int minutes, DateTime utcNow)
    {
        minutes = Math.Clamp(minutes, 1, Capacity);
        long now = MinuteOf(utcNow);
        var d = new double[minutes];
        var u = new double[minutes];
        lock (_lock)
        {
            for (int i = 0; i < minutes; i++)
            {
                long m = now - (minutes - 1 - i);
                int slot = (int)(((m % Capacity) + Capacity) % Capacity);
                if (m == _cur && _n > 0) { d[i] = _sumD / _n; u[i] = _sumU / _n; }
                else if (_stamp[slot] == m) { d[i] = _down[slot]; u[i] = _up[slot]; }
            }
        }
        return (d, u);
    }

    public (double Peak, double Average) Stats(double[] series)
    {
        if (series.Length == 0) return (0, 0);
        double peak = 0, sum = 0;
        foreach (double v in series) { if (v > peak) peak = v; sum += v; }
        return (peak, sum / series.Length);
    }

    public void Save()
    {
        Dictionary<long, (double Down, double Up)> toWrite;
        long cutoff;
        lock (_lock)
        {
            Flush();
            if (!_dirty || _pending.Count == 0) return;
            toWrite = new Dictionary<long, (double, double)>(_pending);
            cutoff = _cur - Capacity;
            _pending.Clear();
            _dirty = false;
        }

        try
        {
            _db.Execute((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO minute_history (minute_epoch, down_bps, up_bps) VALUES ($m, $d, $u)
                    ON CONFLICT(minute_epoch) DO UPDATE SET down_bps = excluded.down_bps, up_bps = excluded.up_bps;
                    """;
                var pM = cmd.Parameters.Add("$m", SqliteType.Integer);
                var pD = cmd.Parameters.Add("$d", SqliteType.Real);
                var pU = cmd.Parameters.Add("$u", SqliteType.Real);
                foreach (var (m, (d, u)) in toWrite)
                {
                    pM.Value = m; pD.Value = d; pU.Value = u;
                    cmd.ExecuteNonQuery();
                }

                if (cutoff > 0)
                {
                    using var del = conn.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM minute_history WHERE minute_epoch < $c";
                    del.Parameters.AddWithValue("$c", cutoff);
                    del.ExecuteNonQuery();
                }
            });
        }
        catch (SqliteException)
        {
            lock (_lock)
            {
                foreach (var (k, v) in toWrite) _pending[k] = v;
                _dirty = true;
            }
        }
    }

    public void Load(DateTime utcNow)
    {
        long now = MinuteOf(utcNow);
        long minEpoch = now - Capacity + 1;
        var rows = _db.Query(conn =>
        {
            var list = new List<(long M, double D, double U)>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT minute_epoch, down_bps, up_bps FROM minute_history WHERE minute_epoch >= $min AND minute_epoch <= $max";
            cmd.Parameters.AddWithValue("$min", minEpoch);
            cmd.Parameters.AddWithValue("$max", now);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add((r.GetInt64(0), r.GetDouble(1), r.GetDouble(2)));
            return list;
        });

        lock (_lock)
        {
            foreach (var (m, d, u) in rows)
            {
                if (m <= 0 || m > now || now - m >= Capacity) continue;
                int slot = (int)(m % Capacity);
                _down[slot] = d;
                _up[slot] = u;
                _stamp[slot] = m;
            }
        }
    }
}

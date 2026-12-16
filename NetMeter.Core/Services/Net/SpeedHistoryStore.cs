using System.Globalization;
using Microsoft.Data.Sqlite;

namespace TrafficMonitor.Services.Net;

public sealed record SpeedTestRecord(
    long Id,
    DateTime TestedUtc,
    double PingMs,
    double JitterMs,
    double DownMbps,
    double UpMbps,
    string Server = "",
    string Isp = "");

/// <summary>Tezlik testi natijalarini SQLite bazasida saqlaydi va tarixiy solishtirish imkonini beradi.</summary>
public sealed class SpeedHistoryStore
{
    private readonly NetMeterDb _db;

    public SpeedHistoryStore(NetMeterDb? db = null) => _db = db ?? NetMeterDb.Default;

    public void Add(double pingMs, double jitterMs, double downMbps, double upMbps, string server = "", string isp = "", DateTime? utcNow = null)
    {
        var ts = (utcNow ?? DateTime.UtcNow).ToString("O", CultureInfo.InvariantCulture);
        _db.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO speed_tests (tested_utc, ping_ms, jitter_ms, down_mbps, up_mbps, server, isp)
                VALUES ($t, $p, $j, $d, $u, $s, $i);
                """;
            cmd.Parameters.AddWithValue("$t", ts);
            cmd.Parameters.AddWithValue("$p", pingMs);
            cmd.Parameters.AddWithValue("$j", jitterMs);
            cmd.Parameters.AddWithValue("$d", downMbps);
            cmd.Parameters.AddWithValue("$u", upMbps);
            cmd.Parameters.AddWithValue("$s", server ?? "");
            cmd.Parameters.AddWithValue("$i", isp ?? "");
            cmd.ExecuteNonQuery();
        });
    }

    public List<SpeedTestRecord> Recent(int max = 30) => _db.Query(conn =>
    {
        var list = new List<SpeedTestRecord>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, tested_utc, ping_ms, jitter_ms, down_mbps, up_mbps, server, isp FROM speed_tests ORDER BY id DESC LIMIT $m";
        cmd.Parameters.AddWithValue("$m", max);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var dt = DateTime.TryParse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed : DateTime.UtcNow;
            list.Add(new SpeedTestRecord(r.GetInt64(0), dt, r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetString(6), r.GetString(7)));
        }
        return list;
    });

    public void Clear() => _db.Execute((conn, tx) =>
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM speed_tests;";
        cmd.ExecuteNonQuery();
    });
}

using System.Globalization;

namespace TrafficMonitor.Services;

public sealed record AlertItem(long Id, DateTime CreatedUtc, string Kind, string Title, string Message, bool Acknowledged);

/// <summary>Kunlik limit, tarif rejasi (Data Plan), uzilish va yangi ilova ogohlantirishlari.</summary>
public sealed class AlertEngine
{
    private readonly NetMeterDb _db;
    private readonly HashSet<string> _firedKeys = new(StringComparer.OrdinalIgnoreCase);

    public AlertEngine(NetMeterDb? db = null) => _db = db ?? NetMeterDb.Default;

    public event Action<AlertItem>? AlertRaised;

    public void Evaluate(AppSettings settings, long todayTotalBytes, long billingPeriodTotalBytes, DateTime now)
    {
        if (!settings.AlertsEnabled) return;

        string dayKey = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (settings.AlertDailyLimitBytes > 0 && todayTotalBytes >= settings.AlertDailyLimitBytes)
        {
            string k = $"daily:{dayKey}";
            if (_firedKeys.Add(k))
                Raise("DailyLimit", "Daily traffic limit reached",
                    $"{Format.Volume(todayTotalBytes, settings.StatsUnit)} / {Format.Volume(settings.AlertDailyLimitBytes, settings.StatsUnit)}", now.ToUniversalTime());
        }

        if (settings.DataPlanEnabled && settings.PlanLimitBytes > 0)
        {
            double pct = billingPeriodTotalBytes * 100.0 / settings.PlanLimitBytes;
            var (from, _) = settings.BillingPeriodRange(now);
            string cycleKey = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            if (pct >= 100.0 && _firedKeys.Add($"plan100:{cycleKey}"))
            {
                Raise("DataPlan100", "Data plan exceeded",
                    $"{Format.Volume(billingPeriodTotalBytes, settings.StatsUnit)} / {Format.Volume(settings.PlanLimitBytes, settings.StatsUnit)}", now.ToUniversalTime());
            }
            else if (pct >= settings.PlanWarnPercent && _firedKeys.Add($"planWarn:{cycleKey}:{settings.PlanWarnPercent}"))
            {
                Raise("DataPlanWarn", $"Data plan {settings.PlanWarnPercent}% reached",
                    $"{Format.Volume(billingPeriodTotalBytes, settings.StatsUnit)} / {Format.Volume(settings.PlanLimitBytes, settings.StatsUnit)}", now.ToUniversalTime());
            }
        }
    }

    public void Raise(string kind, string title, string message, DateTime? utcNow = null)
    {
        DateTime ts = utcNow ?? DateTime.UtcNow;
        long id = 0;
        _db.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO alerts (created_utc, kind, title, message, acknowledged) VALUES ($c, $k, $t, $m, 0); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$c", ts.ToString("O"));
            cmd.Parameters.AddWithValue("$k", kind);
            cmd.Parameters.AddWithValue("$t", title);
            cmd.Parameters.AddWithValue("$m", message);
            id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        });
        AlertRaised?.Invoke(new AlertItem(id, ts, kind, title, message, false));
    }

    public List<AlertItem> Recent(int max = 50) => _db.Query(conn =>
    {
        var list = new List<AlertItem>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, created_utc, kind, title, message, acknowledged FROM alerts ORDER BY id DESC LIMIT $m";
        cmd.Parameters.AddWithValue("$m", max);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var dt = DateTime.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            list.Add(new AlertItem(r.GetInt64(0), dt, r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5) != 0));
        }
        return list;
    });

    public void AcknowledgeAll() => _db.Execute((conn, tx) =>
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE alerts SET acknowledged = 1 WHERE acknowledged = 0";
        cmd.ExecuteNonQuery();
    });
}

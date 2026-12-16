using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficMonitor.Services.Net;

/// <summary>Vaqtbay avtomatik NetLimiter profili qoidasi (masalan: 09:00-18:00 Work, 23:00-07:00 Normal).</summary>
public sealed class ScheduleRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public int StartHour { get; set; } = 9;
    public int StartMinute { get; set; } = 0;
    public int EndHour { get; set; } = 18;
    public int EndMinute { get; set; } = 0;
    /// <summary>Hafta kunlari bitmaskasi: bit 0 = Yakshanba (DayOfWeek.Sunday), ..., bit 6 = Shanba. 127 = har kuni.</summary>
    public int DaysMask { get; set; } = 127;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LimiterProfile Profile { get; set; } = LimiterProfile.Work;
    public bool Enabled { get; set; } = true;

    public bool Matches(DateTime localNow)
    {
        if (!Enabled) return false;
        int dayBit = 1 << (int)localNow.DayOfWeek;
        if ((DaysMask & dayBit) == 0) return false;

        int cur = localNow.Hour * 60 + localNow.Minute;
        int start = Math.Clamp(StartHour, 0, 23) * 60 + Math.Clamp(StartMinute, 0, 59);
        int end = Math.Clamp(EndHour, 0, 23) * 60 + Math.Clamp(EndMinute, 0, 59);

        if (start == end) return true;
        if (start < end) return cur >= start && cur < end;
        // Tungi oraliq (masalan 23:00 -> 07:00)
        return cur >= start || cur < end;
    }

    public string TimeRangeText => $"{StartHour:00}:{StartMinute:00} – {EndHour:00}:{EndMinute:00}";
}

/// <summary>Vaqtbay profil qoidalarini SQLite bazasida saqlaydi va joriy vaqtga mos profilni aniqlaydi.</summary>
public sealed class ScheduleEngine
{
    private readonly NetMeterDb? _db;
    private readonly object _lock = new();
    private readonly List<ScheduleRule> _rules = new();

    public ScheduleEngine(NetMeterDb? db = null) => _db = db;

    public List<ScheduleRule> Rules
    {
        get { lock (_lock) return _rules.ToList(); }
    }

    public void Load()
    {
        if (_db == null) return;
        var loaded = _db.Query(conn =>
        {
            var list = new List<ScheduleRule>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT json FROM schedule_rules";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var item = JsonSerializer.Deserialize<ScheduleRule>(r.GetString(0));
                if (item != null) list.Add(item);
            }
            return list;
        });

        lock (_lock)
        {
            _rules.Clear();
            _rules.AddRange(loaded);
        }
    }

    public void Upsert(ScheduleRule rule)
    {
        lock (_lock)
        {
            int idx = _rules.FindIndex(r => r.Id == rule.Id);
            if (idx >= 0) _rules[idx] = rule;
            else _rules.Add(rule);
        }
        _db?.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO schedule_rules (id, json) VALUES ($id, $j)";
            cmd.Parameters.AddWithValue("$id", rule.Id);
            cmd.Parameters.AddWithValue("$j", JsonSerializer.Serialize(rule));
            cmd.ExecuteNonQuery();
        });
    }

    public void Remove(string id)
    {
        lock (_lock) _rules.RemoveAll(r => r.Id == id);
        _db?.Execute((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM schedule_rules WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        });
    }

    public LimiterProfile? ActiveProfileAt(DateTime localNow)
    {
        lock (_lock)
        {
            foreach (var r in _rules)
                if (r.Matches(localNow)) return r.Profile;
            return null;
        }
    }
}

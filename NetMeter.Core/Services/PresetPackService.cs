using System.Text.Json;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

public sealed record PresetPackInfo(string Id, string Emoji, string Title, string Description, int RuleCount);
public sealed record PresetApplyResult(bool Ok, string PackId, int AppliedCount, string Message);

/// <summary>
/// NetMeter 7.0 — 1-Klik Tayyor Rejim Preset Paketlari:
/// Bo'sh qoladigan pro jadvallarni (app_groups, app_quotas, schedule_rules, automation_rules, domain_throttles)
/// foydali, real vaqtda ishlaydigan qoidalar bilan to'ldiradi. Barcha yozuvlar "preset_" prefiksi bilan
/// belgilanadi — 1 klikda foydalanuvchining o'z qoidalariga tegmasdan bekor qilish mumkin.
/// </summary>
public static class PresetPackService
{
    public const string Prefix = "preset_";

    public static IReadOnlyList<PresetPackInfo> Catalog { get; } = new[]
    {
        new PresetPackInfo("gaming", "🎮", "O'yinchi (Low Ping)", "Browsers/Updates cheklanadi, o'yin/Discord ustuvor, VPN uzilsa Kill Switch va 19:00–00:00 Gaming jadvali.", 7),
        new PresetPackInfo("work", "💼", "Ish & Fokus", "09:00–18:00 Work jadvali, ijtimoiy tarmoqlarga tezlik/kvota chegarasi, Zoom/Teams/IDE erkin.", 6),
        new PresetPackInfo("family", "👨‍👩‍👧", "Oila / Xavfsiz", "Kechki 23:00–07:00 Strict jadvali, katta oqimlarga kunlik kvota, yuklab olish tugaganda ogohlantirish.", 5),
        new PresetPackInfo("hotspot", "📶", "Hotspot Tejamkor", "Mobil hotspotda Strict profil, Windows Update va Steam/Torrent ga qattiq cheklov, tarif 85% da ogohlantirish.", 6),
    };

    public static PresetApplyResult Apply(string packId, NetMeterDb? db = null)
    {
        string id = (packId ?? "").Trim().ToLowerInvariant();
        if (!Catalog.Any(p => p.Id == id))
            return new PresetApplyResult(false, id, 0, "Noma'lum preset paketi.");

        var target = db ?? NetMeterDb.Default;
        int count = 0;

        try
        {
            target.Execute((conn, tx) =>
            {
                // Avval eski preset yozuvlarini tozalaymiz (foydalanuvchi qoidalariga tegilmaydi!)
                ClearPresetsInternal(conn, tx);

                var ownedQuotas = new List<string>();
                var ownedDomains = new List<string>();

                void AddGroup(string name, string csv, long capBps)
                {
                    using var c = conn.CreateCommand();
                    c.Transaction = tx;
                    c.CommandText = "INSERT OR REPLACE INTO app_groups (name, apps_csv, cap_bps, enabled) VALUES ($n, $c, $b, 1);";
                    c.Parameters.AddWithValue("$n", Prefix + name);
                    c.Parameters.AddWithValue("$c", csv);
                    c.Parameters.AddWithValue("$b", capBps);
                    c.ExecuteNonQuery();
                    count++;
                }

                void AddQuota(string app, long limitBytes, string action, long throttleBps)
                {
                    // Foydalanuvchining mavjud shaxsiy kvotasini ustidan yozmaymiz!
                    using var chk = conn.CreateCommand();
                    chk.Transaction = tx;
                    chk.CommandText = "SELECT COUNT(*) FROM app_quotas WHERE LOWER(app) = LOWER($a);";
                    chk.Parameters.AddWithValue("$a", app);
                    if (Convert.ToInt32(chk.ExecuteScalar()) > 0) return;

                    using var c = conn.CreateCommand();
                    c.Transaction = tx;
                    c.CommandText = "INSERT INTO app_quotas (app, daily_limit_bytes, action, throttle_bps, enabled) VALUES ($a, $l, $ac, $t, 1);";
                    c.Parameters.AddWithValue("$a", app);
                    c.Parameters.AddWithValue("$l", limitBytes);
                    c.Parameters.AddWithValue("$ac", action);
                    c.Parameters.AddWithValue("$t", throttleBps);
                    c.ExecuteNonQuery();
                    ownedQuotas.Add(app);
                    count++;
                }

                void AddDomainThrottle(string domain, long capBps)
                {
                    // Foydalanuvchining mavjud shaxsiy domen chekloviga tegmaymiz!
                    using var chk = conn.CreateCommand();
                    chk.Transaction = tx;
                    chk.CommandText = "SELECT COUNT(*) FROM domain_throttles WHERE LOWER(domain) = LOWER($d);";
                    chk.Parameters.AddWithValue("$d", domain);
                    if (Convert.ToInt32(chk.ExecuteScalar()) > 0) return;

                    using var c = conn.CreateCommand();
                    c.Transaction = tx;
                    c.CommandText = "INSERT INTO domain_throttles (domain, cap_bps, enabled) VALUES ($d, $b, 1);";
                    c.Parameters.AddWithValue("$d", domain);
                    c.Parameters.AddWithValue("$b", capBps);
                    c.ExecuteNonQuery();
                    ownedDomains.Add(domain);
                    count++;
                }

                void AddSchedule(string schedId, int sh, int sm, int eh, int em, LimiterProfile prof)
                {
                    var r = new ScheduleRule { Id = Prefix + schedId, StartHour = sh, StartMinute = sm, EndHour = eh, EndMinute = em, Profile = prof, Enabled = true };
                    using var c = conn.CreateCommand();
                    c.Transaction = tx;
                    c.CommandText = "INSERT OR REPLACE INTO schedule_rules (id, json) VALUES ($i, $j);";
                    c.Parameters.AddWithValue("$i", r.Id);
                    c.Parameters.AddWithValue("$j", JsonSerializer.Serialize(r));
                    c.ExecuteNonQuery();
                    count++;
                }

                void AddAuto(string autoId, string name, AutomationTrigger trig, double thr, AutomationAction act)
                {
                    var r = new AutomationRule { Id = Prefix + autoId, Name = name, Trigger = trig, Threshold = thr, Action = act, Enabled = true };
                    using var c = conn.CreateCommand();
                    c.Transaction = tx;
                    c.CommandText = "INSERT OR REPLACE INTO automation_rules (id, json) VALUES ($i, $j);";
                    c.Parameters.AddWithValue("$i", r.Id);
                    c.Parameters.AddWithValue("$j", JsonSerializer.Serialize(r));
                    c.ExecuteNonQuery();
                    count++;
                }

                const long MB = 1024L * 1024;
                const long GB = 1024L * 1024 * 1024;

                switch (id)
                {
                    case "gaming":
                        AddGroup("Updates", "OneDrive,WindowsUpdate,svchost,TiWorker,EpicGamesLauncher", 128 * 1024);
                        AddGroup("Voice", "Discord,TeamSpeak,Zoom", 0);
                        AddSchedule("gaming_eve", 19, 0, 23, 59, LimiterProfile.Gaming);
                        AddAuto("vpn_ks", "VPN uzilsa Kill Switch", AutomationTrigger.VpnDropped, 0, AutomationAction.EnableKillSwitch);
                        AddAuto("plan_90", "Tarif 90% da ogohlantirish", AutomationTrigger.DataPlanPercent, 90, AutomationAction.Notify);
                        AddDomainThrottle("update.microsoft.com", 128 * 1024);
                        AddDomainThrottle("windowsupdate.com", 128 * 1024);
                        break;

                    case "work":
                        AddGroup("Social", "Telegram,Instagram,TikTok", 512 * 1024);
                        AddGroup("Meetings", "Zoom,ms-teams,Teams,Code,devenv", 0);
                        AddSchedule("work_day", 9, 0, 18, 0, LimiterProfile.Work);
                        AddAuto("dl_done", "Yuklab olish tugaganda bildirish", AutomationTrigger.DownloadFinished, 50, AutomationAction.Notify);
                        AddDomainThrottle("tiktok.com", 256 * 1024);
                        AddDomainThrottle("instagram.com", 512 * 1024);
                        break;

                    case "family":
                        AddGroup("Streaming", "qbittorrent,utorrent,Steam", 2 * MB);
                        AddQuota("qbittorrent", 10 * GB, "Throttle", 512 * 1024);
                        AddSchedule("night_strict", 23, 0, 7, 0, LimiterProfile.Strict);
                        AddAuto("plan_80", "Tarif 80% da ogohlantirish", AutomationTrigger.DataPlanPercent, 80, AutomationAction.Notify);
                        AddDomainThrottle("rutracker.org", 1 * MB);
                        break;

                    case "hotspot":
                        AddGroup("HeavyBg", "OneDrive,Steam,EpicGamesLauncher,qbittorrent,utorrent,DropBox", 64 * 1024);
                        AddQuota("chrome", 2 * GB, "Throttle", 512 * 1024);
                        AddAuto("hs_strict", "Hotspotda Strict rejimi", AutomationTrigger.MeteredHotspot, 0, AutomationAction.ProfileStrict);
                        AddAuto("plan_85", "Tarif 85% da Strict", AutomationTrigger.DataPlanPercent, 85, AutomationAction.ProfileStrict);
                        AddDomainThrottle("windowsupdate.com", 32 * 1024);
                        AddDomainThrottle("steampowered.com", 256 * 1024);
                        break;
                }

                if (ownedQuotas.Count > 0 || ownedDomains.Count > 0)
                {
                    using var metaCmd = conn.CreateCommand();
                    metaCmd.Transaction = tx;
                    metaCmd.CommandText = "INSERT OR REPLACE INTO shield_meta (key, value) VALUES ('preset_owned_keys', $v);";
                    metaCmd.Parameters.AddWithValue("$v", JsonSerializer.Serialize(new PresetOwnedKeys(ownedQuotas, ownedDomains)));
                    metaCmd.ExecuteNonQuery();
                }
            });

            return new PresetApplyResult(true, id, count, $"✓ '{id}' preseti qo'llandi ({count} ta tayyor qoida qo'shildi).");
        }
        catch (Exception ex)
        {
            return new PresetApplyResult(false, id, 0, "Preset qo'llash xatosi: " + ex.Message);
        }
    }

    private sealed record PresetOwnedKeys(List<string> Quotas, List<string> Domains);

    public static int ClearAllPresets(NetMeterDb? db = null)
    {
        int removed = 0;
        (db ?? NetMeterDb.Default).Execute((conn, tx) => removed = ClearPresetsInternal(conn, tx));
        return removed;
    }

    private static int ClearPresetsInternal(Microsoft.Data.Sqlite.SqliteConnection conn, Microsoft.Data.Sqlite.SqliteTransaction tx)
    {
        int n = 0;
        foreach (string sql in new[]
        {
            $"DELETE FROM app_groups WHERE name LIKE '{Prefix}%';",
            $"DELETE FROM schedule_rules WHERE id LIKE '{Prefix}%';",
            $"DELETE FROM automation_rules WHERE id LIKE '{Prefix}%';",
        })
        {
            using var c = conn.CreateCommand();
            c.Transaction = tx;
            c.CommandText = sql;
            n += c.ExecuteNonQuery();
        }

        // Preset qo'shgan app_quotas va domain_throttles ni foydalanuvchi qoidalariga tegmasdan o'chiramiz
        try
        {
            string? raw = null;
            using (var q = conn.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT value FROM shield_meta WHERE key = 'preset_owned_keys';";
                raw = q.ExecuteScalar() as string;
            }
            if (!string.IsNullOrEmpty(raw))
            {
                var owned = JsonSerializer.Deserialize<PresetOwnedKeys>(raw);
                if (owned != null)
                {
                    foreach (string app in owned.Quotas)
                    {
                        using var d = conn.CreateCommand();
                        d.Transaction = tx;
                        d.CommandText = "DELETE FROM app_quotas WHERE LOWER(app) = LOWER($a);";
                        d.Parameters.AddWithValue("$a", app);
                        n += d.ExecuteNonQuery();
                    }
                    foreach (string dom in owned.Domains)
                    {
                        using var d = conn.CreateCommand();
                        d.Transaction = tx;
                        d.CommandText = "DELETE FROM domain_throttles WHERE LOWER(domain) = LOWER($d);";
                        d.Parameters.AddWithValue("$d", dom);
                        n += d.ExecuteNonQuery();
                    }
                }
                using var clr = conn.CreateCommand();
                clr.Transaction = tx;
                clr.CommandText = "DELETE FROM shield_meta WHERE key = 'preset_owned_keys';";
                clr.ExecuteNonQuery();
            }
        }
        catch { }

        return n;
    }
}

using System.Diagnostics;
using System.IO;
using Microsoft.Data.Sqlite;

namespace TrafficMonitor.Services;

public sealed record LegacyFileItem(string Path, string Label, long Bytes, DateTime LastWriteUtc);
public sealed record MaintenanceScanReport(long LegacyBytes, long DbBytes, long WalBytes, long TotalReclaimableBytes, List<LegacyFileItem> Items);
public sealed record MaintenanceCleanReport(bool Ok, long FreedBytes, int PrunedRows, string Summary);
public sealed record ConflictFinding(string Component, string Severity, string Title, string Recommendation);
public sealed record SelfCheckReport(bool Healthy, bool WinDivertPresent, bool ServiceRunning, bool Elevated, List<ConflictFinding> Findings);

/// <summary>
/// NetMeter 7.0 Disk &amp; SQLite DB Parvarishi, Retention va Tizim Self-Check (Safe-Mode) xizmati:
/// - Eski 1.4.x loglarni (masalan %LOCALAPPDATA%\NetMeter\error.log) aniqlash va xavfsiz tozalash
/// - SQLite WAL checkpoint (TRUNCATE), PRAGMA optimize, VACUUM va eski yozuvlarni tozalash
/// - WinDivert / Antivirus / VPN / Proxy konfliktlarini aniqlash
/// </summary>
public static class MaintenanceService
{
    private static readonly (string ProcessName, string Label, string Hint)[] KnownConflicts =
    {
        ("warp-svc", "Cloudflare WARP", "WARP bilan DNS/QUIC konflikti bo'lsa, DNS Shield da DoH/QUIC ni yumshating."),
        ("avp", "Kaspersky", "Kaspersky HTTPS skanerlash lokal Ad-Filter proksi bilan to'qnashishi mumkin."),
        ("ekrn", "ESET", "ESET SSL/TLS filtrlash faol — WinDivert bilan ishlamasa istisnoga qo'shing."),
        ("AdguardSvc", "AdGuard Desktop", "Ikkita DNS/WFP bloker birga ishlaganda kechikish oshadi — bittasini tanlang."),
        ("clash-win64", "Clash Proxy", "Clash TUN rejimi bilan WinDivert portlari to'qnashishi mumkin."),
        ("v2ray", "v2ray / Xray", "TUN rejimidagi proksi faol — Per-App Split-Tunnel bilan moslang."),
        ("wireguard", "WireGuard VPN", "VPN faol — VPN Kill Switch uchun adapter nomini tekshiring."),
        ("tailscaled", "Tailscale", "Mesh VPN faol — lokal 100.64.x.x trafik hisoblanmasligi uchun filtrni tekshiring."),
    };

    public static MaintenanceScanReport Scan(string? dbPath = null, string? legacyLocalDir = null, string? legacyTmDir = null, string? dataDir = null)
    {
        string db = dbPath ?? AppPaths.DbFile;
        string dDir = dataDir ?? AppPaths.DataDir;
        string lDir = legacyLocalDir ?? AppPaths.LegacyLocalAppDataDir;
        string tmDir = legacyTmDir ?? AppPaths.LegacyTrafficMonitorDir;

        var items = new List<LegacyFileItem>();
        void TryAddFile(string path, string label, long minBytes = 0)
        {
            try
            {
                if (!File.Exists(path)) return;
                var fi = new FileInfo(path);
                if (fi.Length > minBytes)
                    items.Add(new LegacyFileItem(path, label, fi.Length, fi.LastWriteTimeUtc));
            }
            catch { }
        }

        // Eski 1.4.x error.log (ba'zan 1+ GB ga shishib ketadi!)
        TryAddFile(Path.Combine(lDir, "error.log"), "Legacy error.log (%LOCALAPPDATA%\\NetMeter)");
        TryAddFile(Path.Combine(lDir, "apps.json"), "Legacy apps.json");
        TryAddFile(Path.Combine(lDir, "history.json"), "Legacy history.json");
        TryAddFile(Path.Combine(lDir, "usage.json"), "Legacy usage.json");
        TryAddFile(Path.Combine(tmDir, "settings.json"), "Legacy TrafficMonitor settings.json");
        TryAddFile(Path.Combine(tmDir, "usage.json"), "Legacy TrafficMonitor usage.json");

        // Joriy data papkadagi eski arxiv log / update qoldiqlari
        TryAddFile(Path.Combine(dDir, "error.log"), "Current error.log (> 1 MB)", minBytes: 1024 * 1024);
        string updDir = Path.Combine(dDir, "updates");
        if (Directory.Exists(updDir))
        {
            try
            {
                foreach (string f in Directory.EnumerateFiles(updDir, "*.zip"))
                    TryAddFile(f, "Cached update archive");
            }
            catch { }
        }

        long dbBytes = SafeFileSize(db);
        long walBytes = SafeFileSize(db + "-wal");
        long legacyBytes = items.Sum(x => x.Bytes);
        return new MaintenanceScanReport(legacyBytes, dbBytes, walBytes, legacyBytes + walBytes, items);
    }

    public static MaintenanceCleanReport CleanLegacyFiles(MaintenanceScanReport? report = null)
    {
        var scan = report ?? Scan();
        long freed = 0;
        int removed = 0;
        foreach (var item in scan.Items)
        {
            try
            {
                if (!File.Exists(item.Path)) continue;
                long len = new FileInfo(item.Path).Length;
                try
                {
                    File.Delete(item.Path);
                }
                catch (IOException)
                {
                    // Agar fayl aktiv xizmat tomonidan band bo'lsa, xavfsiz qisqartiramiz
                    using var fs = new FileStream(item.Path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                    fs.SetLength(0);
                }
                freed += len;
                removed++;
            }
            catch { }
        }
        return new MaintenanceCleanReport(true, freed, removed, $"✓ {removed} ta eski fayl tozalandi ({Format.Volume(freed, StatsUnit.MB)})");
    }

    /// <summary>Katta error.log ni avtomatik rotatsiya qiladi (so'nggi 128 KB ni saqlab qoladi).</summary>
    public static bool RotateErrorLogIfNeeded(string? dataDir = null, long maxBytes = 5L * 1024 * 1024)
    {
        try
        {
            string logPath = Path.Combine(dataDir ?? AppPaths.DataDir, "error.log");
            if (!File.Exists(logPath)) return false;
            var fi = new FileInfo(logPath);
            if (fi.Length <= maxBytes) return false;

            const int keep = 128 * 1024;
            byte[] tail = new byte[Math.Min(keep, fi.Length)];
            using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(-tail.Length, SeekOrigin.End);
                int read = fs.Read(tail, 0, tail.Length);
                if (read < tail.Length) Array.Resize(ref tail, read);
            }
            using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                fs.SetLength(0);
                fs.Write(tail, 0, tail.Length);
            }
            return true;
        }
        catch { return false; }
    }

    public static MaintenanceCleanReport OptimizeAndPruneDb(NetMeterDb? db = null, int retentionDays = 180)
    {
        int days = Math.Clamp(retentionDays, 14, 3650);
        var target = db ?? NetMeterDb.Default;
        int pruned = 0;
        try
        {
            string cutoffDay = DateTime.Today.AddDays(-days).ToString("yyyy-MM-dd");
            string cutoffIso = DateTime.UtcNow.AddDays(-days).ToString("O");
            string wifiCutoffIso = DateTime.UtcNow.AddDays(-Math.Min(days, 30)).ToString("O");
            long cutoffEpoch = DateTimeOffset.UtcNow.AddDays(-Math.Min(days, 30)).ToUnixTimeSeconds() / 60;

            target.Execute((conn, tx) =>
            {
                int Del(string sql, string paramName, object val)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = sql;
                    cmd.Parameters.AddWithValue(paramName, val);
                    return cmd.ExecuteNonQuery();
                }
                pruned += Del("DELETE FROM alerts WHERE created_utc < $c AND acknowledged = 1;", "$c", cutoffIso);
                pruned += Del("DELETE FROM minute_history WHERE minute_epoch < $c;", "$c", cutoffEpoch);
                pruned += Del("DELETE FROM site_daily_usage WHERE day < $c;", "$c", cutoffDay);
                pruned += Del("DELETE FROM app_site_daily_usage WHERE day < $c;", "$c", cutoffDay);
                pruned += Del("DELETE FROM download_history WHERE finished_utc < $c;", "$c", cutoffIso);
                pruned += Del("DELETE FROM outages WHERE started_utc < $c;", "$c", cutoffIso);
                pruned += Del("DELETE FROM wifi_signal_history WHERE ts_utc < $c;", "$c", wifiCutoffIso);
            });

            using (var conn = target.OpenConnection())
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA optimize; VACUUM;";
                cmd.ExecuteNonQuery();
            }

            return new MaintenanceCleanReport(true, 0, pruned, $"✓ Baza optimizatsiya qilindi ({pruned} ta eski yozuv tozalandi, WAL checkpoint + VACUUM)");
        }
        catch (Exception ex)
        {
            return new MaintenanceCleanReport(false, 0, pruned, "DB optimizatsiya xatosi: " + ex.Message);
        }
    }

    public static SelfCheckReport RunSelfCheck()
    {
        var findings = new List<ConflictFinding>();
        bool elevated = false;
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            elevated = new System.Security.Principal.WindowsPrincipal(id)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { }

        string baseDir = AppContext.BaseDirectory;
        bool hasWdSys = File.Exists(Path.Combine(baseDir, "WinDivert64.sys"))
                     || File.Exists(Path.Combine(baseDir, "WinDivert32.sys"))
                     || File.Exists(Path.Combine(Environment.SystemDirectory, "drivers", "WinDivert64.sys"));
        if (!hasWdSys)
            findings.Add(new ConflictFinding("WinDivert", "Warning", "WinDivert64.sys topilmadi",
                "NetLimiter/DNS Shield yadro rejimi uchun WinDivert drayveri o'rnatuvchi papkasida bo'lishi kerak."));

        bool svcRunning = false;
        try
        {
            svcRunning = Process.GetProcessesByName("NetMeter.Service").Length > 0;
        }
        catch { }

        if (!svcRunning && !elevated)
            findings.Add(new ConflictFinding("Privileges", "Warning", "Xizmat to'xtagan va oddiy rejimda ishlamoqda",
                "Per-app monitoring va NetLimiter uchun NetMeter.Service ni ishga tushiring yoki Admin sifatida oching."));

        // Konflikt dasturlar/VPN larni tekshirish
        try
        {
            var running = Process.GetProcesses().Select(p => { try { return p.ProcessName; } catch { return ""; } }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (proc, label, hint) in KnownConflicts)
            {
                if (running.Contains(proc))
                    findings.Add(new ConflictFinding(label, "Info", $"{label} faol aniqlandi", hint));
            }
        }
        catch { }

        // Katta eski error.log tekshiruvi
        long oldLog = SafeFileSize(Path.Combine(AppPaths.LegacyLocalAppDataDir, "error.log"));
        if (oldLog > 50L * 1024 * 1024)
            findings.Add(new ConflictFinding("Disk", "Warning",
                $"Eski error.log juda katta ({Format.Volume(oldLog, StatsUnit.MB)})",
                "Sozlamalar -> Disk & Baza parvarishi -> 'Eski loglarni tozalash' tugmasini bosing."));

        bool healthy = !findings.Any(f => f.Severity == "Critical" || f.Component == "WinDivert");
        return new SelfCheckReport(healthy, hasWdSys, svcRunning, elevated, findings);
    }

    private static long SafeFileSize(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch { return 0; }
    }
}

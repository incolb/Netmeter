using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace TrafficMonitor.Services;

public sealed record BackupManifest(
    string FormatVersion,
    string AppVersion,
    DateTime CreatedUtc,
    string MachineName,
    string DbSha256,
    string SettingsSha256);

public sealed record BackupOpResult(bool Ok, string Message, long Bytes = 0);

/// <summary>
/// 1-Klik Zaxira va Boshqa Kompyuterga Ko'chirish (.nmbackup):
/// - Jonli SQLite WAL bazadan atomik BackupDatabase nusxasi + settings.json + SHA-256 nazorat manifesti.
/// - Tiklash (Restore) dan oldin SHA-256 butunligini tekshiradi va joriy fayllardan avtomatik himoya nusxa oladi.
/// </summary>
public static class BackupRestoreService
{
    public const string FileExtension = ".nmbackup";

    public static BackupOpResult ExportBackup(
        string destZipPath,
        NetMeterDb? db = null,
        string? settingsPath = null)
    {
        if (string.IsNullOrWhiteSpace(destZipPath))
            return new BackupOpResult(false, "Fayl manzili ko'rsatilmagan.");

        string tempDir = Path.Combine(Path.GetTempPath(), "NetMeterBackup_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tempDir);
            string tempDb = Path.Combine(tempDir, "netmeter.db");
            (db ?? NetMeterDb.Default).ExportSnapshotTo(tempDb);

            string srcSettings = settingsPath ?? AppPaths.SettingsFile;
            string tempSettings = Path.Combine(tempDir, "settings.json");
            if (File.Exists(srcSettings))
                File.Copy(srcSettings, tempSettings, overwrite: true);
            else
                File.WriteAllText(tempSettings, "{}", new UTF8Encoding(false));

            var manifest = new BackupManifest(
                "1.0",
                UpdateChecker.CurrentVersion,
                DateTime.UtcNow,
                Environment.MachineName,
                Sha256Hex(tempDb),
                Sha256Hex(tempSettings));

            File.WriteAllText(
                Path.Combine(tempDir, "manifest.json"),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));

            string? outDir = Path.GetDirectoryName(destZipPath);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
            string tmpZip = destZipPath + ".tmp";
            if (File.Exists(tmpZip)) File.Delete(tmpZip);

            ZipFile.CreateFromDirectory(tempDir, tmpZip, CompressionLevel.Optimal, includeBaseDirectory: false);
            File.Move(tmpZip, destZipPath, overwrite: true);

            long sz = new FileInfo(destZipPath).Length;
            return new BackupOpResult(true, $"✓ Zaxira yaratildi ({Format.Volume(sz, StatsUnit.MB)}) — SHA-256 tasdiqlandi", sz);
        }
        catch (Exception ex)
        {
            return new BackupOpResult(false, "Zaxira yaratish xatosi: " + ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public static BackupOpResult RestoreBackup(
        string sourceZipPath,
        string? targetDbPath = null,
        string? targetSettingsPath = null)
    {
        if (string.IsNullOrWhiteSpace(sourceZipPath) || !File.Exists(sourceZipPath))
            return new BackupOpResult(false, "Zaxira fayli topilmadi.");

        string tempDir = Path.Combine(Path.GetTempPath(), "NetMeterRestore_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tempDir);
            ZipFile.ExtractToDirectory(sourceZipPath, tempDir, overwriteFiles: true);

            string manFile = Path.Combine(tempDir, "manifest.json");
            string extDb = Path.Combine(tempDir, "netmeter.db");
            string extSettings = Path.Combine(tempDir, "settings.json");

            if (!File.Exists(manFile) || !File.Exists(extDb))
                return new BackupOpResult(false, "Noto'g'ri .nmbackup fayli (manifest yoki baza yo'q).");

            var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manFile));
            if (manifest == null)
                return new BackupOpResult(false, "Manifest o'qilmadi.");

            if (!string.Equals(Sha256Hex(extDb), manifest.DbSha256, StringComparison.OrdinalIgnoreCase))
                return new BackupOpResult(false, "⚠ Baza SHA-256 tekshiruvidan o'tmadi — fayl buzilgan!");

            if (File.Exists(extSettings) && !string.IsNullOrEmpty(manifest.SettingsSha256) &&
                !string.Equals(Sha256Hex(extSettings), manifest.SettingsSha256, StringComparison.OrdinalIgnoreCase))
                return new BackupOpResult(false, "⚠ Sozlamalar SHA-256 tekshiruvidan o'tmadi — fayl buzilgan!");

            string dstDb = targetDbPath ?? AppPaths.DbFile;
            string dstSettings = targetSettingsPath ?? AppPaths.SettingsFile;
            string dstDir = Path.GetDirectoryName(dstDb) ?? AppPaths.DataDir;
            Directory.CreateDirectory(dstDir);

            // Tiklashdan oldin mavjud ma'lumotlardan xavfsiz zaxira nusxa olamiz
            string safetyDir = Path.Combine(dstDir, "pre-restore-backup");
            Directory.CreateDirectory(safetyDir);
            if (File.Exists(dstDb))
                try { File.Copy(dstDb, Path.Combine(safetyDir, "netmeter.db.bak"), overwrite: true); } catch { }
            if (File.Exists(dstSettings))
                try { File.Copy(dstSettings, Path.Combine(safetyDir, "settings.json.bak"), overwrite: true); } catch { }

            SqliteConnection.ClearAllPools();

            // SQLite online backup orqali jonli bazaga xavfsiz yozamiz (WAL lock bilan ham ishlaydi!)
            using (var srcConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = extDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            using (var dstConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dstDb, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString()))
            {
                srcConn.Open();
                dstConn.Open();
                srcConn.BackupDatabase(dstConn);
            }

            if (File.Exists(extSettings))
                File.Copy(extSettings, dstSettings, overwrite: true);

            return new BackupOpResult(true, $"✓ Zaxira tiklandi ({manifest.MachineName}, {manifest.CreatedUtc.ToLocalTime():dd.MM.yyyy HH:mm}). To'liq kuchga kirishi uchun NetMeter qayta yuklanishi tavsiya etiladi.");
        }
        catch (Exception ex)
        {
            return new BackupOpResult(false, "Tiklash xatosi: " + ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static string Sha256Hex(string file)
    {
        using var fs = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}

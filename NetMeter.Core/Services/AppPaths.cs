using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace TrafficMonitor.Services;

/// <summary>
/// Ma'lumotlar papkasi: %ProgramData%\NetMeter (xizmat va UI bir xil bazadan foydalanishi uchun).
/// Eski %LOCALAPPDATA%\NetMeter va TrafficMonitor papkalaridan bir marta nusxalanadi.
/// </summary>
public static class AppPaths
{
    public const string AppName = "NetMeter";

    public static string DataDir { get; } = ResolveDataDir();

    private static string ResolveDataDir()
    {
        string progData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppName);
        if (IsDirWritable(progData)) return progData;

        // Ba'zi cheklangan korporativ Windows 10/11 kompyuterlarida ProgramData yopiq bo'lsa,
        // dastur yiqilmasligi uchun xavfsiz tarzda %LOCALAPPDATA%\NetMeter ga o'tadi.
        string local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
        try { Directory.CreateDirectory(local); } catch { }
        return local;
    }

    private static bool IsDirWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, $".nm_probe_{Environment.ProcessId}.tmp");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string LegacyLocalAppDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    public static string LegacyTrafficMonitorDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrafficMonitor");

    public static string DbFile => Path.Combine(DataDir, "netmeter.db");
    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string UsageFile => Path.Combine(DataDir, "usage.json");
    public static string AppsFile => Path.Combine(DataDir, "apps.json");
    public static string HistoryFile => Path.Combine(DataDir, "history.json");
    public static string LimitsFile => Path.Combine(DataDir, "limits.json");
    public static string ErrorLog => Path.Combine(DataDir, "error.log");

    private static readonly string[] LegacyFiles =
    {
        "usage.json", "apps.json", "apps.json.paths", "history.json", "limits.json", "settings.json"
    };

    /// <summary>
    /// %ProgramData%\NetMeter papkasiga AuthenticatedUsers uchun Modify huquqi beradi,
    /// shunda oddiy foydalanuvchi (asInvoker) ham sozlamalar va WAL bazani o'qiy/yoza oladi.
    /// </summary>
    public static void EnsureProgramDataAcl(string? dir = null)
    {
        string target = dir ?? DataDir;
        try
        {
            Directory.CreateDirectory(target);
            var info = new DirectoryInfo(target);
            var acl = info.GetAccessControl();
            var sid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            var rule = new FileSystemAccessRule(
                sid,
                FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow);
            acl.AddAccessRule(rule);
            info.SetAccessControl(acl);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Oddiy foydalanuvchi huquqida ACL o'zgartirish mumkin bo'lmasa jim o'tamiz
        }
    }

    /// <summary>
    /// Eski 1.4.1 JSON fayllarini %LOCALAPPDATA%\NetMeter (yoki TrafficMonitor) dan %ProgramData%\NetMeter ga nusxalaydi.
    /// LocalSystem xizmati sifatida ishlaganda foydalanuvchi profillarini (C:\Users\*\AppData\Local\NetMeter) ham tekshiradi.
    /// Asl fayllar hech qachon o'chirilmaydi.
    /// </summary>
    public static void MigrateLegacyData(string? targetDir = null)
    {
        string dest = targetDir ?? DataDir;
        try
        {
            EnsureProgramDataAcl(dest);

            var sources = new List<string> { LegacyLocalAppDataDir, LegacyTrafficMonitorDir };

            // LocalSystem (SYSTEM profili) da %LOCALAPPDATA% foydalanuvchi papkasiga ishora qilmaydi:
            // shu sababli C:\Users\*\AppData\Local\NetMeter va TrafficMonitor ni ham tekshiramiz.
            string usersRoot = Path.Combine(
                Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Users");
            if (Directory.Exists(usersRoot))
            {
                try
                {
                    foreach (string userDir in Directory.EnumerateDirectories(usersRoot))
                    {
                        string local = Path.Combine(userDir, "AppData", "Local");
                        string nm = Path.Combine(local, AppName);
                        string tm = Path.Combine(local, "TrafficMonitor");
                        if (Directory.Exists(nm) && !sources.Contains(nm, StringComparer.OrdinalIgnoreCase))
                            sources.Add(nm);
                        if (Directory.Exists(tm) && !sources.Contains(tm, StringComparer.OrdinalIgnoreCase))
                            sources.Add(tm);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            foreach (string srcDir in sources)
            {
                if (!Directory.Exists(srcDir)) continue;
                if (string.Equals(Path.GetFullPath(srcDir), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (string name in LegacyFiles)
                {
                    string src = Path.Combine(srcDir, name);
                    string dst = Path.Combine(dest, name);
                    if (File.Exists(src) && !File.Exists(dst))
                    {
                        try { File.Copy(src, dst, overwrite: false); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

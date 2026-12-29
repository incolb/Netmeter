using System.Diagnostics;
using System.Text.RegularExpressions;

namespace TrafficMonitor.Services.Net;

/// <summary>netsh (Windows Firewall) va PowerShell NetQoS orqali ilovani bloklaydi / upload tezligini cheklaydi. Administrator huquqi kerak.</summary>
public sealed class WindowsFirewall : IFirewall
{
    private const string Prefix = "NetMeter";

    public static string SafeName(string app) => Regex.Replace(app, @"[^A-Za-z0-9._-]", "_");

    public static string RuleName(string app, string dir) => $"{Prefix}-Block-{SafeName(app)}-{dir}";
    public static string QosName(string app) => $"{Prefix}-Cap-{SafeName(app)}";

    // ---------- buyruq satrlari (sof funksiyalar: testlanadi) ----------

    public static string BlockArgs(string app, string exePath, string dir) =>
        $"advfirewall firewall add rule name=\"{RuleName(app, dir)}\" dir={dir} action=block program=\"{exePath}\" enable=yes";

    public static string UnblockArgs(string app, string dir) =>
        $"advfirewall firewall delete rule name=\"{RuleName(app, dir)}\"";

    private static string PsQuote(string s) => "'" + s.Replace("'", "''") + "'";

    public static string CapCommand(string app, string exePath, int kbps)
    {
        long bits = (long)kbps * 1024 * 8;
        // Path.GetFileName platformaga bog'liq; yo'l har doim Windows yo'li bo'lgani uchun o'zimiz ajratamiz
        string exeName = exePath.Substring(exePath.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        return $"Remove-NetQosPolicy -Name {PsQuote(QosName(app))} -PolicyStore ActiveStore -Confirm:$false -ErrorAction SilentlyContinue; " +
               $"New-NetQosPolicy -Name {PsQuote(QosName(app))} -AppPathNameMatchCondition {PsQuote(exeName)} " +
               $"-ThrottleRateActionBitsPerSecond {bits} -PolicyStore ActiveStore -ErrorAction Stop | Out-Null";
    }

    public static string ClearCapCommand(string app) =>
        $"Remove-NetQosPolicy -Name {PsQuote(QosName(app))} -PolicyStore ActiveStore -Confirm:$false -ErrorAction SilentlyContinue";

    // ---------- bajarish ----------

    private static int Run(string file, string args, int timeoutMs = 15000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return -1;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                return -2;
            }
            return p.ExitCode;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return -1;
        }
    }

    private static int Ps(string command) =>
        Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + command.Replace("\"", "\\\"") + "\"");

    public bool Block(string app, string exePath)
    {
        var paths = ResolveExePaths(app, exePath);
        if (paths.Count == 0) return false;
        // Dublikat qoidalar yig'ilib qolmasligi uchun avval eskisini tozalaymiz
        Run("netsh.exe", UnblockArgs(app, "out"));
        Run("netsh.exe", UnblockArgs(app, "in"));
        bool ok = false;
        foreach (string p in paths)
        {
            bool rOut = Run("netsh.exe", BlockArgs(app, p, "out")) == 0;
            bool rIn = Run("netsh.exe", BlockArgs(app, p, "in")) == 0;
            if (rOut && rIn) ok = true;
        }
        return ok;
    }

    private static List<string> ResolveExePaths(string app, string? knownPath)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(knownPath)) set.Add(knownPath.Trim());
        try
        {
            string procName = PacketShaper.NormalizeAppKey(app);
            if (!string.IsNullOrEmpty(procName))
            {
                foreach (var proc in Process.GetProcessesByName(procName))
                {
                    using (proc)
                    {
                        try
                        {
                            string? full = proc.MainModule?.FileName;
                            if (!string.IsNullOrWhiteSpace(full)) set.Add(full);
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
        return set.ToList();
    }

    public bool Unblock(string app)
    {
        // "topilmadi" holati ham muvaffaqiyat: qoida allaqachon yo'q
        Run("netsh.exe", UnblockArgs(app, "out"));
        Run("netsh.exe", UnblockArgs(app, "in"));
        return true;
    }

    public bool SetUploadCap(string app, string exePath, int kbps) => Ps(CapCommand(app, exePath, kbps)) == 0;

    public bool ClearUploadCap(string app) => Ps(ClearCapCommand(app)) == 0;
}

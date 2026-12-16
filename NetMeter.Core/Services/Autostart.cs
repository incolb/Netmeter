using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace TrafficMonitor.Services;

/// <summary>
/// Windows bilan ishga tushirish. Administrator sifatida ishlayotgan bo'lsa, "eng yuqori huquq" bilan Task Scheduler
/// vazifasi yaratiladi (UAC so'ramasdan, ilova/sayt monitoringi ishlaydi). Aks holda oddiy Run kaliti ishlatiladi.
/// </summary>
public static class Autostart
{
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NetMeter";
    private const string LegacyValueName = "TrafficMonitor";
    public const string TaskName = "NetMeter";

    /// <summary>Avtostartdan ishga tushganda dastur splash oynasini ko'rsatmaydi.</summary>
    public const string AutostartArg = "--autostart";

    /// <summary>O'rnatuvchi yoki "administrator sifatida qayta ishga tushirish" bergan argumentlar.</summary>
    public const string EnableArg = "--enable-autostart";
    public const string RestartedArg = "--restarted";

    // ---------- Task Scheduler XML (sof funksiya: testlanadi) ----------

    public static string BuildTaskXml(string exePath, string userName)
    {
        string exe = SecurityElement.Escape(exePath) ?? "";
        string user = SecurityElement.Escape(userName) ?? "";
        return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>NetMeter: tarmoq trafik monitori</Description></RegistrationInfo>
  <Triggers>
    <LogonTrigger><Enabled>true</Enabled><UserId>{user}</UserId></LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author""><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context=""Author"">
    <Exec><Command>{exe}</Command><Arguments>{AutostartArg}</Arguments></Exec>
  </Actions>
</Task>";
    }

    public static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static int Schtasks(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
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
            return p.WaitForExit(15000) ? p.ExitCode : -2;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return -1;
        }
    }

    private static bool TaskExists() => Schtasks($"/Query /TN \"{TaskName}\"") == 0;

    private static bool RunKeyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public static bool IsEnabled() => RunKeyEnabled() || TaskExists();

    public static bool Set(bool enabled)
    {
        string? exe = Environment.ProcessPath;
        if (enabled && string.IsNullOrEmpty(exe)) return false;

        bool ok = true;
        if (enabled)
        {
            if (IsAdministrator()) ok = CreateTask(exe!) && SetRunKey(false);
            else ok = SetRunKey(true, exe!);
        }
        else
        {
            SetRunKey(false);
            if (TaskExists()) ok = Schtasks($"/Delete /TN \"{TaskName}\" /F") == 0;
        }
        return ok;
    }

    private static bool CreateTask(string exe)
    {
        string xmlPath = Path.Combine(Path.GetTempPath(), "netmeter_task_" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            string user = WindowsIdentity.GetCurrent().Name;
            File.WriteAllText(xmlPath, BuildTaskXml(exe, user), Encoding.Unicode); // schtasks UTF-16 kutadi
            return Schtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F") == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(xmlPath); } catch (IOException) { }
        }
    }

    private static bool SetRunKey(bool enabled, string? exe = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, true) ?? Registry.CurrentUser.CreateSubKey(KeyPath);
            if (enabled) key.SetValue(ValueName, "\"" + exe + "\" " + AutostartArg);
            else key.DeleteValue(ValueName, false);
            key.DeleteValue(LegacyValueName, false);
            return true;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>Eski "TrafficMonitor" avtostart yozuvi bo'lsa, uni yangi nomga ko'chiradi.</summary>
    public static void MigrateLegacy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, true);
            if (key?.GetValue(LegacyValueName) is null) return;
            key.DeleteValue(LegacyValueName, false);
            if (!IsEnabled()) Set(true);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException) { }
    }
}

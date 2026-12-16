using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace TrafficMonitor.Services;

public sealed record UpdateInfo(
    string Version,
    string Url,
    string Notes,
    string? DownloadUrl = null,
    string? UpdateZipUrl = null);

public sealed record UpdateStatusDto(
    string State,
    string CurrentVersion,
    string? AvailableVersion = null,
    string? Notes = null,
    string? Error = null);

/// <summary>
/// GitHub Releases orqali yangi versiyani tekshiradi va ilovani o'chirib qayta o'rnatmasdan
/// (in-place hot-swap: NetMeter-Update.zip -> stage -> robocopy -> restart) yangilaydi.
/// </summary>
public static class UpdateChecker
{
    public static string CurrentVersion
    {
        get
        {
            var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            var v = asm.GetName().Version;
            return v == null ? "2.1.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim().TrimStart('v', 'V');
        int dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];
        int plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];
        return Version.TryParse(s, out version!);
    }

    public static bool IsNewer(string currentRaw, string latestRaw) =>
        TryParseVersion(currentRaw, out var cur) &&
        TryParseVersion(latestRaw, out var lat) &&
        lat > cur;

    public static UpdateInfo? ParseReleaseJson(string json, string currentVersion)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            string url = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : "";
            string body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            if (!IsNewer(currentVersion, tag)) return null;

            string? installerUrl = null;
            string? updateZipUrl = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    string dl = a.TryGetProperty("browser_download_url", out var d) ? d.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(dl)) continue;

                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains("Update", StringComparison.OrdinalIgnoreCase))
                    {
                        updateZipUrl = dl;
                    }
                    else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        installerUrl = dl;
                        if (name.Contains("Installer", StringComparison.OrdinalIgnoreCase))
                            installerUrl = dl;
                    }
                }
            }

            return new UpdateInfo(tag.TrimStart('v', 'V'), url, body, installerUrl, updateZipUrl);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static async Task<UpdateInfo?> CheckAsync(string repo, string currentVersion, HttpClient? http = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/')) return null;
        bool own = http == null;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo.Trim()}/releases/latest");
            req.Headers.UserAgent.ParseAdd("NetMeter/2.1");
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseReleaseJson(json, currentVersion);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (own) http.Dispose();
        }
    }

    /// <summary>Faylni atomar tarzda yuklab oladi (.tmp -> yakuniy fayl).</summary>
    public static async Task<bool> DownloadInstallerAsync(string downloadUrl, string destPath, HttpClient? http = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(downloadUrl)) return false;
        bool own = http == null;
        http ??= new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        string tmp = destPath + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using var req = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            req.Headers.UserAgent.ParseAdd("NetMeter/2.1");
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;

            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = File.Create(tmp))
            {
                await src.CopyToAsync(dst, ct).ConfigureAwait(false);
            }

            if (new FileInfo(tmp).Length < 512 * 1024)
            {
                try { File.Delete(tmp); } catch { }
                return false;
            }

            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(tmp, destPath);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException or OperationCanceledException)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            return false;
        }
        finally
        {
            if (own) http.Dispose();
        }
    }

    /// <summary>
    /// In-place live update: ilovani o'chirib qayta o'rnatmasdan (uninstall/reinstall siz),
    /// ZIP ni fonda staging papkasiga ochadi va 1-2 soniyalik hot-swap skripti bilan fayllarni yangilab qayta ishga tushiradi.
    /// </summary>
    public static bool LaunchInPlaceZipUpdate(string zipPath, string installDir, bool fromService)
    {
        if (!File.Exists(zipPath) || string.IsNullOrWhiteSpace(installDir)) return false;
        try
        {
            string updatesDir = Path.GetDirectoryName(zipPath) ?? Path.Combine(AppPaths.DataDir, "updates");
            string stageDir = Path.Combine(updatesDir, "stage_" + DateTime.UtcNow.Ticks);
            Directory.CreateDirectory(stageDir);
            ZipFile.ExtractToDirectory(zipPath, stageDir, overwriteFiles: true);

            // Xavfsizlik: ZIP ichida NetMeter.exe borligini tekshiramiz
            if (!File.Exists(Path.Combine(stageDir, "NetMeter.exe")))
            {
                try { Directory.Delete(stageDir, true); } catch { }
                return false;
            }

            string scriptPath = Path.Combine(updatesDir, "apply-live-update.ps1");
            string uiRestart = fromService
                ? "schtasks.exe /Run /TN \"NetMeter\" 2>$null | Out-Null"
                : $"Start-Process -FilePath '{Path.Combine(installDir, "NetMeter.exe").Replace("'", "''")}' -ArgumentList '--autostart'";

            string script = $$"""
                $ErrorActionPreference = 'SilentlyContinue'
                $uiWasRunning = [bool](Get-Process -Name NetMeter -ErrorAction SilentlyContinue)
                sc.exe stop NetMeter | Out-Null
                sc.exe stop WinDivert | Out-Null
                Start-Sleep -Milliseconds 600
                taskkill.exe /F /IM NetMeter.exe 2>$null | Out-Null
                taskkill.exe /F /IM NetMeter.Service.exe 2>$null | Out-Null
                Start-Sleep -Milliseconds 400
                robocopy '{{stageDir.Replace("'", "''")}}' '{{installDir.Replace("'", "''")}}' /E /R:6 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
                sc.exe start NetMeter | Out-Null
                Start-Sleep -Milliseconds 500
                if ($uiWasRunning) { {{uiRestart}} }
                Remove-Item '{{stageDir.Replace("'", "''")}}' -Recurse -Force -ErrorAction SilentlyContinue
                Remove-Item '{{zipPath.Replace("'", "''")}}' -Force -ErrorAction SilentlyContinue
                """;
            File.WriteAllText(scriptPath, script, Encoding.UTF8);

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Zaxira usul (NetMeter-Update.zip bo'lmagan eski relizlar uchun): silent installer.</summary>
    public static bool LaunchInstallerSilent(string installerPath)
    {
        if (!File.Exists(installerPath)) return false;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c start \"\" \"{installerPath}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}

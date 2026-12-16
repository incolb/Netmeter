using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TrafficMonitor.Services;

public sealed record UpdateInfo(
    string Version,
    string Url,
    string Notes,
    string? DownloadUrl = null,
    string? UpdateZipUrl = null,
    string? Sha256Url = null);

public sealed record UpdateCheckResult(
    bool Ok,
    UpdateInfo? Info = null,
    string? Error = null);

public sealed record UpdateStatusDto(
    string State,
    string CurrentVersion,
    string? AvailableVersion = null,
    string? Notes = null,
    string? Error = null);

/// <summary>
/// GitHub Releases orqali yangi versiyani tekshiradi, SHA256 tekshiruvi bilan yuklaydi va ilovani
/// o'chirib qayta o'rnatmasdan (in-place hot-swap: NetMeter-Update.zip -> stage -> robocopy -> restart) yangilaydi.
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

    private static string UserAgent => $"NetMeter/{CurrentVersion}";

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
            string? sha256Url = null;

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
                        if (installerUrl == null || name.Contains("Installer", StringComparison.OrdinalIgnoreCase))
                            installerUrl = dl;
                    }
                    else if (name.Equals("SHA256.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        sha256Url = dl;
                    }
                }
            }

            return new UpdateInfo(tag.TrimStart('v', 'V'), url, body, installerUrl, updateZipUrl, sha256Url);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// GitHub API rate-limit (403/429) bo'lganda https://github.com/{repo}/releases/latest redirect manzilidan
    /// (.../releases/tag/vX.Y.Z) versiyani va standart reliz fayllari havolalarini ajratib oladi.
    /// </summary>
    public static UpdateInfo? ParseRedirectLocation(string? location, string repo, string currentVersion)
    {
        if (string.IsNullOrWhiteSpace(location) || string.IsNullOrWhiteSpace(repo)) return null;
        const string marker = "/releases/tag/";
        int idx = location.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;

        string tag = location[(idx + marker.Length)..].Trim().TrimEnd('/');
        int q = tag.IndexOfAny(['?', '#']);
        if (q >= 0) tag = tag[..q];
        if (!IsNewer(currentVersion, tag)) return null;

        string cleanRepo = repo.Trim().Trim('/');
        string tagUrl = $"https://github.com/{cleanRepo}/releases/tag/{tag}";
        string dlBase = $"https://github.com/{cleanRepo}/releases/download/{tag}";
        return new UpdateInfo(
            tag.TrimStart('v', 'V'),
            tagUrl,
            "",
            $"{dlBase}/NetMeter-Installer.exe",
            $"{dlBase}/NetMeter-Update.zip",
            $"{dlBase}/SHA256.txt");
    }

    private static async Task<UpdateCheckResult> CheckViaRedirectAsync(string repo, string currentVersion, CancellationToken ct)
    {
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://github.com/{repo.Trim()}/releases/latest");
            req.Headers.UserAgent.ParseAdd(UserAgent);
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code is >= 300 and < 400 && resp.Headers.Location != null)
            {
                string loc = resp.Headers.Location.IsAbsoluteUri
                    ? resp.Headers.Location.AbsoluteUri
                    : $"https://github.com{resp.Headers.Location}";
                return new UpdateCheckResult(true, ParseRedirectLocation(loc, repo, currentVersion));
            }
            return new UpdateCheckResult(false, Error: $"HTTP {code} ({resp.ReasonPhrase})");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new UpdateCheckResult(false, Error: ex.Message);
        }
    }

    /// <summary>GitHub Releases API orqali yangi versiyani tekshiradi; API rate-limit bo'lsa redirect orqali davom etadi.</summary>
    public static async Task<UpdateCheckResult> CheckDetailedAsync(string repo, string currentVersion, HttpClient? http = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
            return new UpdateCheckResult(false, Error: "Invalid repository");

        bool own = http == null;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo.Trim()}/releases/latest");
            req.Headers.UserAgent.ParseAdd(UserAgent);
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if ((int)resp.StatusCode is 403 or 429 && own)
                return await CheckViaRedirectAsync(repo, currentVersion, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new UpdateCheckResult(false, Error: $"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase})");

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new UpdateCheckResult(true, ParseReleaseJson(json, currentVersion));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new UpdateCheckResult(false, Error: ex.Message);
        }
        finally
        {
            if (own) http.Dispose();
        }
    }

    public static async Task<UpdateInfo?> CheckAsync(string repo, string currentVersion, HttpClient? http = null, CancellationToken ct = default)
    {
        var res = await CheckDetailedAsync(repo, currentVersion, http, ct).ConfigureAwait(false);
        return res.Ok ? res.Info : null;
    }

    /// <summary>SHA256.txt matnidan tegishli fayl hashini o'qib, yuklangan faylni tekshiradi.</summary>
    public static bool VerifySha256(string filePath, string sha256Manifest, string expectedAssetName)
    {
        if (!File.Exists(filePath) || string.IsNullOrWhiteSpace(sha256Manifest)) return false;

        string? expectedHash = null;
        foreach (string rawLine in sha256Manifest.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim().TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            string name = parts[^1].TrimStart('*');
            if (name.Equals(expectedAssetName, StringComparison.OrdinalIgnoreCase))
            {
                expectedHash = parts[0].Trim();
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(expectedHash) || expectedHash.Length != 64) return false;

        using var fs = File.OpenRead(filePath);
        string actualHash = Convert.ToHexString(SHA256.HashData(fs));
        return string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<string?> DownloadTextAsync(string url, HttpClient? http = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        bool own = http == null;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(UserAgent);
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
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
            req.Headers.UserAgent.ParseAdd(UserAgent);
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
            string logPath = Path.Combine(updatesDir, "update.log");
            string exePathEsc = Path.Combine(installDir, "NetMeter.exe").Replace("'", "''");
            string stageEsc = stageDir.Replace("'", "''");
            string installEsc = installDir.Replace("'", "''");
            string zipEsc = zipPath.Replace("'", "''");
            string logEsc = logPath.Replace("'", "''");

            string uiRestartBlock = fromService
                ? $$"""
                    $taskExists = $false
                    schtasks.exe /Query /TN "NetMeter" 2>$null | Out-Null
                    if ($LASTEXITCODE -eq 0) { $taskExists = $true }
                    if ($taskExists) {
                        Log "Restarting UI via scheduled task NetMeter"
                        schtasks.exe /Run /TN "NetMeter" 2>$null | Out-Null
                    } else {
                        $activeUser = (Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue).UserName
                        if ($activeUser) {
                            Log "Restarting UI in interactive session for $activeUser"
                            $tmpTask = "NetMeter_LiveRestart"
                            $xmlPath = Join-Path '{{updatesDir.Replace("'", "''")}}' 'restart-ui.xml'
                            $uEsc = [System.Security.SecurityElement]::Escape($activeUser)
                            $eEsc = [System.Security.SecurityElement]::Escape('{{exePathEsc}}')
                            $xml = '<?xml version="1.0" encoding="UTF-16"?><Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Principals><Principal id="Author"><UserId>' + $uEsc + '</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals><Settings><AllowStartOnDemand>true</AllowStartOnDemand><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><ExecutionTimeLimit>PT1M</ExecutionTimeLimit></Settings><Actions Context="Author"><Exec><Command>' + $eEsc + '</Command><Arguments>--autostart</Arguments></Exec></Actions></Task>'
                            [System.IO.File]::WriteAllText($xmlPath, $xml, [System.Text.Encoding]::Unicode)
                            schtasks.exe /Create /TN $tmpTask /XML $xmlPath /F 2>$null | Out-Null
                            schtasks.exe /Run /TN $tmpTask 2>$null | Out-Null
                            Start-Sleep -Milliseconds 600
                            schtasks.exe /Delete /TN $tmpTask /F 2>$null | Out-Null
                            Remove-Item $xmlPath -Force -ErrorAction SilentlyContinue
                        }
                    }
                    """
                : $"Log 'Restarting UI directly'; Start-Process -FilePath '{exePathEsc}' -ArgumentList '--autostart'";

            string script = $$"""
                $ErrorActionPreference = 'SilentlyContinue'
                function Log([string]$msg) {
                    $line = "[{0}] {1}" -f (Get-Date -Format 'o'), $msg
                    Add-Content -Path '{{logEsc}}' -Value $line -Encoding UTF8
                }
                Log "Live update started (stage='{{stageEsc}}', install='{{installEsc}}')"
                # IPC javobi UI ga yetib borishi uchun qisqa kutish
                Start-Sleep -Milliseconds 1200

                $uiWasRunning = [bool](Get-Process -Name NetMeter -ErrorAction SilentlyContinue)
                sc.exe stop NetMeter | Out-Null
                sc.exe stop WinDivert | Out-Null

                for ($i = 0; $i -lt 20; $i++) {
                    $svc = Get-Service -Name NetMeter -ErrorAction SilentlyContinue
                    if (-not $svc -or $svc.Status -eq 'Stopped') { break }
                    Start-Sleep -Milliseconds 500
                }

                taskkill.exe /F /IM NetMeter.exe 2>$null | Out-Null
                taskkill.exe /F /IM NetMeter.Service.exe 2>$null | Out-Null
                Start-Sleep -Milliseconds 400

                robocopy '{{stageEsc}}' '{{installEsc}}' /E /R:8 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
                $rc = $LASTEXITCODE
                Log "Robocopy exit code: $rc"

                sc.exe start NetMeter | Out-Null
                Start-Sleep -Milliseconds 600
                if ($uiWasRunning) {
                {{uiRestartBlock}}
                }

                if ($rc -lt 8) {
                    Remove-Item '{{stageEsc}}' -Recurse -Force -ErrorAction SilentlyContinue
                    Remove-Item '{{zipEsc}}' -Force -ErrorAction SilentlyContinue
                    Log "Live update completed cleanly"
                } else {
                    Log "Live update copy reported failure ($rc); staging preserved for diagnostics"
                }
                """;
            File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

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

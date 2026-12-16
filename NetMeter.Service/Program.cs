using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TrafficMonitor.Services;

namespace NetMeter.Service;

public sealed class NetMeterWorker : BackgroundService
{
    private LocalBackend? _backend;
    private IpcServer? _ipc;
    private string? _lastAttemptedUpdateVersion;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        AppPaths.MigrateLegacyData();
        NetMeterDb.Default.Initialize();
        NetMeterDb.Default.ImportLegacyJsonIfEmpty(AppPaths.DataDir);

        _backend = new LocalBackend(startLoops: true);
        _ipc = new IpcServer(_backend);
        _ipc.Start();

        _ = Task.Run(() => AutoUpdateLoopAsync(stoppingToken), stoppingToken);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    private async Task AutoUpdateLoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var settings = AppSettings.Load();
                if (settings.AutoCheckUpdates && !string.IsNullOrWhiteSpace(settings.UpdateRepo))
                {
                    var info = await UpdateChecker.CheckAsync(settings.UpdateRepo, UpdateChecker.CurrentVersion, ct: ct).ConfigureAwait(false);
                    if (info != null &&
                        !string.IsNullOrWhiteSpace(info.DownloadUrl) &&
                        !string.Equals(_lastAttemptedUpdateVersion, info.Version, StringComparison.OrdinalIgnoreCase))
                    {
                        _lastAttemptedUpdateVersion = info.Version;
                        string updatesDir = Path.Combine(AppPaths.DataDir, "updates");
                        string installerPath = Path.Combine(updatesDir, $"NetMeter-{info.Version}-Installer.exe");
                        if (await UpdateChecker.DownloadInstallerAsync(info.DownloadUrl, installerPath, ct: ct).ConfigureAwait(false))
                        {
                            UpdateChecker.LaunchInstallerSilent(installerPath);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch { }

            try
            {
                await Task.Delay(TimeSpan.FromHours(6), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _ipc?.Dispose();
        _backend?.Dispose();
        return base.StopAsync(cancellationToken);
    }
}

public static class Program
{
    public static void Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddWindowsService(options => options.ServiceName = "NetMeter");
        builder.Services.AddHostedService<NetMeterWorker>();
        builder.Build().Run();
    }
}

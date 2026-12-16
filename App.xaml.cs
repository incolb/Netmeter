using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;
using TrafficMonitor.Views;

namespace TrafficMonitor;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private bool _ownsMutex;
    private WidgetWindow? _widget;
    private AppWindow? _dashboard;
    private SplashWindow? _splash;
    private DispatcherTimer? _hubTimer;
    private int _hubTicks;
    private int _evalBusy;
    private (UiStyle Style, AppTheme Theme, string Font)? _appliedLook;

    public AppSettings Settings { get; private set; } = null!;
    public UsageStore Store { get; private set; } = null!;
    public LiveHistory History { get; } = new();
    public MinuteHistory Minutes { get; } = new();
    public TrafficHub Hub { get; private set; } = null!;
    public EtwNetworkMonitor Etw { get; private set; } = null!;
    public DownloadThrottler Throttler { get; private set; } = null!;
    public ITrafficBackend Backend { get; private set; } = null!;
    public bool IsRemoteBackend => Backend is RemotePipeBackend;
    private CancellationTokenSource? _throttleCts;

    /// <summary>Ilova/sayt monitoringi holati: ishlayaptimi, administrator huquqi bormi, xato matni.</summary>
    public (bool Active, bool Elevated, string? Error) MonitorStatus =>
        (Etw != null && Etw.IsRunning, EtwNetworkMonitor.IsElevated, Etw?.Error == "admin" ? null : Etw?.Error);

    protected override void OnStartup(StartupEventArgs e)
    {
        // Mutex nomi installer skriptidagi AppMutex bilan bir xil bo'lishi shart
        _singleInstance = new Mutex(true, "NetMeter.SingleInstance", out bool isNew);
        _ownsMutex = isNew;
        if (!isNew && e.Args.Contains(Autostart.RestartedArg))
        {
            // "Administrator sifatida qayta ishga tushirish": eski nusxa yopilishini kutamiz
            try { _ownsMutex = _singleInstance.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { _ownsMutex = true; }
        }
        if (!_ownsMutex)
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        try
        {
            AppPaths.MigrateLegacyData();
            NetMeterDb.Default.Initialize();
            NetMeterDb.Default.ImportLegacyJsonIfEmpty(AppPaths.DataDir);
            Autostart.MigrateLegacy();

            var remote = new RemotePipeBackend();
            if (remote.TryPing())
            {
                Backend = remote;
            }
            else
            {
                Backend = new LocalBackend(startLoops: false);
            }

            Store = Backend is LocalBackend lb ? lb.Usage : new UsageStore();
            if (Backend is RemotePipeBackend) Store.Load();
            Settings = AppSettings.Load();

            Loc.Instance.SetLanguage(Settings.Language);
            ApplyLook();
            Interaction.Register();
            Settings.Changed += OnSettingsChanged;

            Minutes.Load(DateTime.UtcNow);
            StartTrafficMonitoring();

            // Windows bilan avtomatik ishga tushganda splash ko'rsatilmaydi
            bool fromAutostart = e.Args.Contains(Autostart.AutostartArg);
            bool splash = Settings.Animations && !fromAutostart;

            if (splash)
            {
                _splash = new SplashWindow();
                _splash.Show();
            }

            CreateWidget(startTransparent: splash);

            if (splash)
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    _splash?.CloseAnimated();
                    _splash = null;
                    _widget?.FadeIn();
                };
                timer.Start();
            }

            // O'rnatuvchi "Windows bilan ishga tushirish" ni tanlagan bo'lsa
            if (e.Args.Contains(Autostart.EnableArg))
                Task.Run(() => Autostart.Set(true));

            // Xizmat ishlamayotgan bo'lsa (LocalBackend), UI o'zi yangilanishni tekshiradi
            if (!IsRemoteBackend && Settings.AutoCheckUpdates && !string.IsNullOrWhiteSpace(Settings.UpdateRepo))
            {
                string repo = Settings.UpdateRepo;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                        var info = await UpdateChecker.CheckAsync(repo, UpdateChecker.CurrentVersion).ConfigureAwait(false);
                        if (info != null && !string.IsNullOrWhiteSpace(info.DownloadUrl))
                        {
                            string path = Path.Combine(Path.GetTempPath(), $"NetMeter-{info.Version}-Installer.exe");
                            if (await UpdateChecker.DownloadInstallerAsync(info.DownloadUrl, path).ConfigureAwait(false))
                                UpdateChecker.LaunchInstallerSilent(path);
                        }
                    }
                    catch { }
                });
            }
        }
        catch (Exception ex)
        {
            LogError(ex);
            _splash?.Close();
            MessageBox.Show("NetMeter ishga tushmadi / failed to start:\n\n" + ex.Message +
                            "\n\n" + AppPaths.ErrorLog, "NetMeter", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    // ---------- Vidjet ----------

    private void CreateWidget(bool startTransparent)
    {
        _widget = new WidgetWindow(new NetworkSampler(), Store, Settings, startTransparent);
        // explorer.exe qayta ishga tushsa, unga o'rnatilgan oyna yo'q bo'lishi mumkin: yangisini yaratamiz
        _widget.NativeDestroyed += () => Dispatcher.BeginInvoke(new Action(RecreateWidget));
        _widget.Show();
    }

    private void RecreateWidget()
    {
        try { _widget?.Cleanup(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        CreateWidget(startTransparent: false);
    }

    // ---------- Ilova va sayt bo'yicha monitoring ----------

    private void StartTrafficMonitoring()
    {
        Etw = new EtwNetworkMonitor();
        var usage = new AppUsageStore();
        usage.Load();
        var limits = new LimitEngine(new WindowsFirewall(), (app, from, to) => usage.AppTotal(app, from, to));
        limits.Load();
        limits.ResetApplied(); // QoS siyosatlari qayta ishga tushirilganda yo'qoladi: qaytadan qo'llaymiz

        Hub = new TrafficHub(Etw.Aggregator, usage, limits);
        Hub.RowEnrich = row =>
        {
            row.Display = AppInfoCache.Instance.Display(row.Name, row.Path);
            var icon = AppInfoCache.Instance.Icon(row.Name, row.Path);
            if (icon != null)
            {
                row.Icon = icon;
                row.IconSize = icon is System.Windows.Media.Imaging.BitmapSource b && b.PixelWidth < 48 ? 20 : 28;
            }
        };
        Hub.Seed(DateTime.Now);

        Etw.Start(); // administrator huquqi bo'lmasa false: sahifalar tushuntirish va tugma ko'rsatadi

        // Yuklab olish tezligi chegarasi (taxminiy): har 100 ms da fon oqimida
        Throttler = new DownloadThrottler(new WindowsProcessController(), app => Etw.Aggregator.TotalDown(app));
        SyncThrottler();
        _throttleCts = new CancellationTokenSource();
        var token = _throttleCts.Token;
        Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            try
            {
                while (await timer.WaitForNextTickAsync(token))
                {
                    try { Throttler.Step(DateTime.Now); }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { LogError(ex); }
                }
            }
            catch (OperationCanceledException) { }
        }, token);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Throttler.ResumeAll(); // to'xtatilgan ilova qotib qolmasligi uchun
        EvaluateLimitsInBackground();

        _hubTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _hubTimer.Tick += (_, _) =>
        {
            Hub.Tick(DateTime.Now);
            if (++_hubTicks % 5 == 0) EvaluateLimitsInBackground();
            if (_hubTicks % 300 == 0) Task.Run(Minutes.Save);
        };
        _hubTimer.Start();
    }

    /// <summary>Qoidalardagi yuklab olish chegaralarini cheklovchiga uzatadi.</summary>
    public void SyncThrottler() => Throttler?.SetCaps(Hub.Limits.DownloadCaps(DateTime.Now), DateTime.Now);

    /// <summary>netsh/PowerShell sekin bo'lishi mumkin: interfeysni to'xtatmaslik uchun fon oqimida (bir vaqtda bittadan).</summary>
    private void EvaluateLimitsInBackground()
    {
        if (Interlocked.Exchange(ref _evalBusy, 1) != 0) return;
        Task.Run(() =>
        {
            try
            {
                Hub.Limits.Evaluate(DateTime.Now);
                SyncThrottler(); // muddati tugagan qoidalar olib tashlanishi mumkin
            }
            catch (Exception ex) { LogError(ex); }
            finally { Volatile.Write(ref _evalBusy, 0); }
        });
    }

    /// <summary>UAC orqali administrator sifatida qayta ishga tushiradi (UAC rad etilsa, joriy nusxa ishlashda qoladi).</summary>
    public void RestartAsAdmin()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe, Autostart.RestartedArg) { UseShellExecute = true, Verb = "runas" });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return;
        }
        ExitApp();
    }

    // ---------- Sozlamalar, oynalar, chiqish ----------

    /// <summary>Uslub, mavzu yoki interfeys shrifti o'zgargandagina resurslarni qayta yozadi.</summary>
    private void ApplyLook()
    {
        var look = (Settings.Style, Settings.Theme, Settings.UiFontId);
        ThemeManager.ApplyColors(Settings);
        if (_appliedLook == look) return;
        ThemeManager.Apply(Settings);
        _appliedLook = look;
    }

    private void OnSettingsChanged()
    {
        if (Loc.Instance.Language != Settings.Language)
            Loc.Instance.SetLanguage(Settings.Language);
        ApplyLook();
    }

    public void OpenDashboard(DashboardPage page)
    {
        if (_dashboard is null)
        {
            _dashboard = new AppWindow();
            _dashboard.Closed += (_, _) => _dashboard = null;
            _dashboard.Show();
        }
        if (_dashboard.WindowState == WindowState.Minimized)
            _dashboard.WindowState = WindowState.Normal;
        _dashboard.Navigate(page);
        _dashboard.Activate();
    }

    public void ExitApp()
    {
        _hubTimer?.Stop();
        _throttleCts?.Cancel();
        Throttler?.ResumeAll();
        _widget?.Cleanup();
        _dashboard?.CloseImmediately();
        Store?.Save();
        Hub?.Usage.Save();
        Minutes.Save();
        Etw?.Stop();
        Settings?.Save();
        Shutdown();
    }

    private static void LogError(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.AppendAllText(AppPaths.ErrorLog, $"[{DateTime.Now:O}]\n{ex}\n\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private bool _errorShown;

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError(e.Exception);
        e.Handled = true;
        if (_errorShown) return; // taymerdagi xato har soniyada oynani qaytarmasligi uchun
        _errorShown = true;
        MessageBox.Show(e.Exception.Message + "\n\n" + AppPaths.ErrorLog, "NetMeter",
            MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex) _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}

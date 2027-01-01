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
    private TaskbarPillWindow? _taskbarPill;
    private AppWindow? _dashboard;
    private SplashWindow? _splash;
    private GlobalHotkeyService? _hotkeys;
    private DynamicIslandWindow? _island;
    private RadialMenuWindow? _radial;
    private readonly Dictionary<DesktopGadgetKind, DesktopGadgetWindow> _gadgets = new();
    private DispatcherTimer? _hubTimer;
    private int _hubTicks;
    private (UiStyle Style, AppTheme Theme, string Font, bool Custom, string Bg, string Card, string Acc, int Rad)? _appliedLook;

    public AppSettings Settings { get; private set; } = null!;
    public UsageStore Store { get; private set; } = null!;
    public LiveHistory History { get; } = new();
    public MinuteHistory Minutes { get; } = new();
    public TrafficHub Hub { get; private set; } = null!;
    public EtwNetworkMonitor Etw { get; private set; } = null!;
    public DownloadThrottler Throttler { get; private set; } = null!;
    public ITrafficBackend Backend { get; private set; } = null!;
    public FocusBoostEngine FocusBooster { get; private set; } = null!;
    public HttpsAdFilterProxyService HttpsProxy { get; private set; } = null!;
    private DnsShieldEngine? _remoteProxyShield;
    private int _sustainBusy;
    public BackendSnapshot? LatestSnapshot { get; private set; }
    public bool IsRemoteBackend => Backend is RemotePipeBackend;
    private int _snapBusy;
    private readonly HashSet<string> _shownAskApps = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<long> _shownAlertIds = new();

    /// <summary>Ilova/sayt monitoringi holati: ishlayaptimi, administrator huquqi bormi, xato matni.</summary>
    public (bool Active, bool Elevated, string? Error) MonitorStatus
    {
        get
        {
            if (LatestSnapshot is { } s)
                return (s.EtwActive, s.Elevated, s.Error == "admin" ? null : s.Error);
            return (Etw != null && Etw.IsRunning, EtwNetworkMonitor.IsElevated, Etw?.Error == "admin" ? null : Etw?.Error);
        }
    }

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
            bool attached = remote.TryPing();
            if (!attached && IsNetMeterServiceInstalled())
            {
                // Yangi yoki sekin Windows 10/11 qurilmalarda NetMeter xizmati 2-5 soniyada uyg'onadi:
                // darhol huquqsiz lokal rejimga tushib qolmasdan xizmat tayyor bo'lishini kutamiz!
                for (int attempt = 0; attempt < 12 && !attached; attempt++)
                {
                    Thread.Sleep(350);
                    attached = remote.TryPing();
                }
            }

            if (attached)
            {
                Backend = remote;
            }
            else
            {
                Backend = new LocalBackend(startLoops: true);
                if (!EtwNetworkMonitor.IsElevated)
                    StartServiceUpgradeWatcher();
            }

            Store = Backend is LocalBackend lb ? lb.Usage : new UsageStore();
            if (Backend is RemotePipeBackend) Store.Load();
            InitUserHttpsProxy();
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
            SyncTaskbarPill();
            SyncDynamicIsland();
            InitHotkeys();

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

            // Yangi kompyuterda birinchi ishga tushirishda 3 qadamli tezkor sozlash ustasini ko'rsatamiz
            if (!Settings.OnboardingCompleted && !fromAutostart)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    try
                    {
                        var wiz = new OnboardingWindow();
                        wiz.ShowDialog();
                    }
                    catch { }
                }));
            }

            // O'rnatuvchi "Windows bilan ishga tushirish" ni tanlagan bo'lsa
            if (e.Args.Contains(Autostart.EnableArg))
                Task.Run(() => Autostart.Set(true));

            // Xizmat ishlamayotgan bo'lsa (LocalBackend), UI o'zi yangilanishni tekshiradi (in-place live update)
            if (!IsRemoteBackend && Settings.AutoCheckUpdates && !string.IsNullOrWhiteSpace(Settings.UpdateRepo))
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                        var st = Backend.CheckUpdateNow();
                        if (st.State == "Available") Backend.ApplyUpdateNow();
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
        var lb = Backend as LocalBackend;
        Etw = lb?.Etw ?? new EtwNetworkMonitor();
        var usage = lb?.AppUsage ?? new AppUsageStore();
        if (lb == null) usage.Load();
        var limits = lb?.Limits ?? new LimitEngine(new WindowsFirewall(), (app, from, to) => usage.AppTotal(app, from, to), db: NetMeterDb.Default);
        if (lb == null) limits.Load();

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
            else if (row.Icon == null)
            {
                string? dom = IconRules.ResolveDomainForEntity(row.Name) ?? IconRules.ResolveDomainForEntity(row.Display);
                var cached = SiteIconService.Instance.TryGet(dom);
                if (cached != null)
                {
                    row.Icon = cached;
                    row.IconSize = 22;
                }
                else if (!string.IsNullOrEmpty(dom))
                {
                    _ = Task.Run(async () =>
                    {
                        var fetched = await SiteIconService.Instance.GetAsync(dom, allowNetwork: true).ConfigureAwait(false);
                        if (fetched != null)
                            await Dispatcher.InvokeAsync(() => { row.Icon = fetched; row.IconSize = 22; });
                    });
                }
            }
        };
        Hub.Seed(DateTime.Now);
        Throttler = new DownloadThrottler(new WindowsProcessController(), app => Etw.Aggregator.TotalDown(app));
        FocusBooster = new FocusBoostEngine(() => Backend);
        FocusBooster.StateChanged += activeApp =>
        {
            Dispatcher.BeginInvoke(() => Hub?.SetBoostedApp(activeApp));
        };

        // Yagona manba: oyna ochiq bo'lganda 1s, treyda yopiq/yig'ilgan bo'lganda 3s (Zero-Idle CPU tejamkorligi)
        _ = RefreshSnapshotAsync();
        _hubTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _hubTimer.Tick += (_, _) =>
        {
            bool dashVisible = _dashboard != null && _dashboard.IsVisible && _dashboard.WindowState != WindowState.Minimized;
            var targetInterval = dashVisible ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(3);
            if (_hubTimer.Interval != targetInterval) _hubTimer.Interval = targetInterval;

            _ = RefreshSnapshotAsync();
            ++_hubTicks;
            if (FocusBooster.ActiveApp != null && _hubTicks % 2 == 0)
                _ = RunFocusSustainTickAsync();
            if (!IsRemoteBackend && _hubTicks % 300 == 0) Task.Run(Minutes.Save);
        };
        _hubTimer.Start();
    }

    private IReadOnlyList<FocusBoostSnapshot> CaptureFocusRowsOnUi() =>
        Hub?.Rows.Select(r => new FocusBoostSnapshot(r.Name, r.Path, r.DownBps, r.UpBps)).ToList()
        ?? new List<FocusBoostSnapshot>();

    private IReadOnlyList<LimitRule> CaptureExistingRules() =>
        LatestSnapshot?.Rules ?? Hub?.Limits.Rules ?? new List<LimitRule>();

    public async Task<FocusBoostResult> ToggleAppBoostAsync(string appName)
    {
        var rows = CaptureFocusRowsOnUi();
        var rules = CaptureExistingRules();
        bool enabling = !FocusBooster.IsBoosted(appName);
        if (enabling && !Settings.AntiBufferbloatEnabled)
        {
            Settings.AntiBufferbloatEnabled = true;
            Settings.Commit();
        }
        var res = await Task.Run(() => FocusBooster.ToggleBoost(appName, rows, rules));
        Hub?.SetBoostedApp(res.ActiveApp);
        await RefreshSnapshotAsync();
        return res;
    }

    public async Task<FocusBoostResult> StartAppBoostAsync(string appName)
    {
        var rows = CaptureFocusRowsOnUi();
        var rules = CaptureExistingRules();
        if (!Settings.AntiBufferbloatEnabled)
        {
            Settings.AntiBufferbloatEnabled = true;
            Settings.Commit();
        }
        var res = await Task.Run(() => FocusBooster.StartBoost(appName, rows, rules));
        Hub?.SetBoostedApp(res.ActiveApp);
        await RefreshSnapshotAsync();
        return res;
    }

    public async Task<FocusBoostResult> StopAppBoostAsync()
    {
        var res = await Task.Run(() => FocusBooster.StopBoost());
        Hub?.SetBoostedApp(null);
        await RefreshSnapshotAsync();
        return res;
    }

    private async Task RunFocusSustainTickAsync()
    {
        if (Interlocked.Exchange(ref _sustainBusy, 1) != 0) return;
        try
        {
            var rows = CaptureFocusRowsOnUi();
            var rules = CaptureExistingRules();
            int added = await Task.Run(() => FocusBooster.SustainTick(rows, rules)).ConfigureAwait(false);
            if (added > 0) await RefreshSnapshotAsync().ConfigureAwait(false);
        }
        catch { }
        finally { Volatile.Write(ref _sustainBusy, 0); }
    }

    public async Task RefreshSnapshotAsync()
    {
        if (Interlocked.Exchange(ref _snapBusy, 1) != 0) return;
        try
        {
            var snap = await Task.Run(() => Backend.GetSnapshot()).ConfigureAwait(false);
            LatestSnapshot = snap;
            await Dispatcher.InvokeAsync(() =>
            {
                Hub?.SyncFromSnapshot(snap);
                _island?.UpdateFromSnapshot(snap, Settings.SpeedUnit, FocusBooster?.ActiveApp,
                    Settings.DynamicIslandAutoHideFullscreen, Settings.DynamicIslandMonitorIndex);
                SurfaceLivePopups(snap);
            });
        }
        catch { }
        finally
        {
            Volatile.Write(ref _snapBusy, 0);
        }
    }

    private void SurfaceLivePopups(BackendSnapshot snap)
    {
        // #4 Ask-to-Connect jonli ruxsat oynasi
        var activePending = new HashSet<string>(snap.PendingAsks.Select(p => p.App), StringComparer.OrdinalIgnoreCase);
        _shownAskApps.RemoveWhere(a => !activePending.Contains(a));
        foreach (var item in snap.PendingAsks)
        {
            if (!_shownAskApps.Add(item.App)) continue;
            string appName = item.App;
            AlertPopupWindow.ShowAsk(item, (allow, remember) =>
            {
                Task.Run(() => Backend.ResolveAsk(appName, allow, remember));
                _ = RefreshSnapshotAsync();
            });
            break; // bir vaqtda bitta ruxsat oynasi
        }

        // #11 Traffic Spike, Yangi Ilova (NewApp) va Begona Wi-Fi Qurilma (NewLanDevice) jonli kartalari
        if (!Settings.AlertsEnabled) return;
        foreach (var alert in snap.Alerts)
        {
            if (alert.Acknowledged) continue;
            if (alert.Kind is not ("AppSpike" or "NewApp" or "NewLanDevice")) continue;
            if ((DateTime.UtcNow - alert.CreatedUtc).TotalMinutes > 5) { _shownAlertIds.Add(alert.Id); continue; }
            if (!_shownAlertIds.Add(alert.Id)) continue;

            SoundscapeService.Play(alert.Kind == "NewLanDevice" ? SoundCue.Alert : SoundCue.Warning, Settings.SoundAlertsEnabled);

            if (alert.Kind == "NewLanDevice")
            {
                AlertPopupWindow.ShowLanStranger(
                    alert,
                    onOpenRadar: () =>
                    {
                        Task.Run(() => Backend.AcknowledgeAlerts());
                        OpenDashboard(DashboardPage.Radar);
                    },
                    onDismiss: () => Task.Run(() => Backend.AcknowledgeAlerts()));
                break;
            }

            string appName = alert.Title;
            string? path = Hub?.Usage.GetPath(appName);
            if (alert.Kind == "NewApp")
            {
                AlertPopupWindow.ShowNewApp(
                    alert,
                    onAllow: () => Task.Run(() => Backend.AcknowledgeAlerts()),
                    onLimit1Mb: () =>
                    {
                        Task.Run(() =>
                        {
                            Backend.UpsertRule(new LimitRule { App = appName, ExePath = path ?? "", DownloadCapBps = 1024 * 1024, Enabled = true });
                            Backend.AcknowledgeAlerts();
                        });
                        _ = RefreshSnapshotAsync();
                    },
                    onBlock: () =>
                    {
                        Task.Run(() =>
                        {
                            Backend.UpsertRule(new LimitRule { App = appName, ExePath = path ?? "", ManualBlock = true, Enabled = true });
                            Backend.AcknowledgeAlerts();
                        });
                        _ = RefreshSnapshotAsync();
                    });
                break;
            }

            AlertPopupWindow.ShowSpike(
                alert,
                onLimit1Mb: () =>
                {
                    Task.Run(() =>
                    {
                        Backend.UpsertRule(new LimitRule { App = appName, ExePath = path ?? "", DownloadCapBps = 1024 * 1024, Enabled = true });
                        Backend.AcknowledgeAlerts();
                    });
                    _ = RefreshSnapshotAsync();
                },
                onBlock: () =>
                {
                    Task.Run(() =>
                    {
                        Backend.UpsertRule(new LimitRule { App = appName, ExePath = path ?? "", ManualBlock = true, Enabled = true });
                        Backend.AcknowledgeAlerts();
                    });
                    _ = RefreshSnapshotAsync();
                },
                onDismiss: () => Task.Run(() => Backend.AcknowledgeAlerts()));
            break;
        }
    }

    /// <summary>Qoidalardagi yuklab olish chegaralarini cheklovchiga uzatadi (zaxira moslik uchun).</summary>
    public void SyncThrottler() { }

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
        var look = (Settings.Style, Settings.Theme, Settings.UiFontId, Settings.CustomThemeEnabled, Settings.CustomBgHex, Settings.CustomCardHex, Settings.CustomAccentHex, Settings.CustomRadius);
        ThemeManager.ApplyColors(Settings);
        if (_appliedLook == look) return;
        ThemeManager.Apply(Settings);
        _appliedLook = look;
    }

    private void InitHotkeys()
    {
        _hotkeys = new GlobalHotkeyService();
        _hotkeys.KillSwitchPressed += () =>
        {
            Settings.KillSwitch = !Settings.KillSwitch;
            Settings.Commit();
            Task.Run(() => Backend?.SetKillSwitch(Settings.KillSwitch));
            SoundscapeService.Play(Settings.KillSwitch ? SoundCue.Warning : SoundCue.Success, Settings.SoundAlertsEnabled);
        };
        _hotkeys.GamingPressed += () =>
        {
            Settings.ActiveProfile = Settings.ActiveProfile == LimiterProfile.Gaming ? LimiterProfile.Normal : LimiterProfile.Gaming;
            Settings.Commit();
            Task.Run(() => Backend?.ApplyProfile(Settings.ActiveProfile));
            SoundscapeService.Play(SoundCue.Info, Settings.SoundAlertsEnabled);
        };
        _hotkeys.HudPressed += () =>
        {
            Settings.WidgetClickThroughHud = !Settings.WidgetClickThroughHud;
            Settings.Commit();
            ShowIslandEvent(Settings.WidgetClickThroughHud ? "🎯 Gaming HUD: ON" : "🎯 Gaming HUD: OFF", System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8));
            SoundscapeService.Play(SoundCue.Info, Settings.SoundAlertsEnabled);
        };
        _hotkeys.RadialMenuPressed += ToggleRadialMenu;
        _hotkeys.Register(Settings.GlobalHotkeysEnabled, Settings.RadialHotkeyEnabled);
    }

    public void ToggleRadialMenu()
    {
        if (_radial != null)
        {
            try { _radial.Close(); } catch { }
            _radial = null;
            return;
        }
        var win = new RadialMenuWindow();
        win.Closed += (_, _) => _radial = null;
        win.ActionChosen += tag =>
        {
            switch (tag)
            {
                case "ks":
                    Settings.KillSwitch = !Settings.KillSwitch;
                    Settings.Commit();
                    Task.Run(() => Backend?.SetKillSwitch(Settings.KillSwitch));
                    ShowIslandEvent(Settings.KillSwitch ? "⛔ Kill Switch ON" : "✓ Kill Switch OFF",
                        Settings.KillSwitch ? System.Windows.Media.Color.FromRgb(0xEF, 0x44, 0x44) : System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81));
                    break;
                case "gaming":
                    Settings.ActiveProfile = LimiterProfile.Gaming;
                    Settings.Commit();
                    Task.Run(() => Backend?.ApplyProfile(LimiterProfile.Gaming));
                    ShowIslandEvent("🎮 Gaming Mode Active", System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81));
                    break;
                case "work":
                    Settings.ActiveProfile = LimiterProfile.Work;
                    Settings.Commit();
                    Task.Run(() => Backend?.ApplyProfile(LimiterProfile.Work));
                    ShowIslandEvent("💼 Work Mode Active", System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8));
                    break;
                case "shield":
                    OpenDashboard(DashboardPage.Shield);
                    break;
                case "hud":
                    Settings.WidgetClickThroughHud = !Settings.WidgetClickThroughHud;
                    Settings.Commit();
                    ShowIslandEvent(Settings.WidgetClickThroughHud ? "🎯 Gaming HUD: ON" : "🎯 Gaming HUD: OFF", System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8));
                    break;
                case "island":
                    Settings.DynamicIslandEnabled = !Settings.DynamicIslandEnabled;
                    Settings.Commit();
                    break;
                case "home":
                    OpenDashboard(DashboardPage.Home);
                    break;
            }
        };
        _radial = win;
        win.Show();
    }

    public void SyncDynamicIsland()
    {
        if (Settings.DynamicIslandEnabled)
        {
            if (_island == null)
            {
                _island = new DynamicIslandWindow();
                _island.Clicked += () => OpenDashboard(DashboardPage.Home);
                _island.ShieldClicked += () => OpenDashboard(DashboardPage.Shield);
                _island.KillSwitchClicked += () =>
                {
                    Settings.KillSwitch = !Settings.KillSwitch;
                    Settings.Commit();
                    Task.Run(() => Backend?.SetKillSwitch(Settings.KillSwitch));
                    ShowIslandEvent(Settings.KillSwitch ? "⛔ Kill Switch ON" : "✓ Kill Switch OFF",
                        Settings.KillSwitch ? System.Windows.Media.Color.FromRgb(0xEF, 0x44, 0x44) : System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81));
                };
                _island.PositionTopCenter(Settings.DynamicIslandMonitorIndex);
                _island.Show();
            }
            else
            {
                _island.PositionTopCenter(Settings.DynamicIslandMonitorIndex);
            }
        }
        else if (_island != null)
        {
            try { _island.Close(); } catch { }
            _island = null;
        }
    }

    public void ShowIslandEvent(string text, System.Windows.Media.Color color, int seconds = 4)
    {
        if (_island != null) _island.ShowEvent(text, color, seconds);
    }

    public void ToggleDesktopGadget(DesktopGadgetKind kind)
    {
        if (_gadgets.TryGetValue(kind, out var win))
        {
            win.Close();
            _gadgets.Remove(kind);
            return;
        }
        var g = new DesktopGadgetWindow(kind);
        g.Closed += (_, _) => _gadgets.Remove(kind);
        _gadgets[kind] = g;
        g.Show();
    }

    private void OnSettingsChanged()
    {
        if (Loc.Instance.Language != Settings.Language)
            Loc.Instance.SetLanguage(Settings.Language);
        ApplyLook();
        SyncTaskbarPill();
        SyncDynamicIsland();
        _hotkeys?.Register(Settings.GlobalHotkeysEnabled, Settings.RadialHotkeyEnabled);
        Task.Run(() => Backend?.ApplySettings(Settings));
    }

    public void SyncTaskbarPill()
    {
        if (Settings.TaskbarPillEnabled)
        {
            if (_taskbarPill == null)
            {
                _taskbarPill = new TaskbarPillWindow();
                _taskbarPill.Show();
            }
        }
        else if (_taskbarPill != null)
        {
            _taskbarPill.Close();
            _taskbarPill = null;
        }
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

    private static bool IsNetMeterServiceInstalled()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\NetMeter");
            return key != null;
        }
        catch { return false; }
    }

    /// <summary>
    /// Agar dastur NetMeter Windows xizmatidan oldinroq ochilib qolgan bo'lsa (sekin PC/HDD),
    /// fon oqimida xizmat uyg'onishini kuzatib, tayyor bo'lishi bilan avtomatik RemotePipeBackend ga o'tadi.
    /// </summary>
    private void StartServiceUpgradeWatcher()
    {
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 24; i++)
            {
                await Task.Delay(5000).ConfigureAwait(false);
                if (IsRemoteBackend) return;
                var candidate = new RemotePipeBackend();
                if (!candidate.TryPing()) continue;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (IsRemoteBackend) return;
                    var old = Backend;
                    Backend = candidate;
                    Store = new UsageStore();
                    Store.Load();
                    try { old?.Dispose(); } catch { }
                    _ = RefreshSnapshotAsync();
                });
                return;
            }
        });
    }

    private void InitUserHttpsProxy()
    {
        DnsShieldEngine shield;
        if (Backend is LocalBackend lb)
        {
            shield = lb.Shield;
        }
        else
        {
            _remoteProxyShield = new DnsShieldEngine(NetMeterDb.Default);
            _remoteProxyShield.Load();
            shield = _remoteProxyShield;
        }
        HttpsProxy = new HttpsAdFilterProxyService(shield);
        if (shield.GetSnapshot().Config.HttpsProxyEnabled && HttpsProxy.IsRootCertificateInstalled(out _))
            HttpsProxy.Start();
    }

    public void ReloadLocalHttpsShield()
    {
        try { _remoteProxyShield?.Load(); } catch { }
    }

    public void ExitApp()
    {
        _hubTimer?.Stop();
        try { FocusBooster?.StopBoost(); } catch { }
        Throttler?.ResumeAll();
        HttpsProxy?.Dispose();
        _widget?.Cleanup();
        _taskbarPill?.Close();
        try { _island?.Close(); } catch { }
        _island = null;
        try { _radial?.Close(); } catch { }
        _radial = null;
        foreach (var g in _gadgets.Values.ToList()) try { g.Close(); } catch { }
        _gadgets.Clear();
        _hotkeys?.Dispose();
        _dashboard?.CloseImmediately();
        if (!IsRemoteBackend)
        {
            Store?.Save();
            Hub?.Usage.Save();
            Minutes.Save();
        }
        Backend?.Dispose();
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
        try { HttpsProxy?.Dispose(); } catch { }
        if (_ownsMutex) _singleInstance?.ReleaseMutex();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}

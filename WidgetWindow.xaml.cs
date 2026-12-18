using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Views;

namespace TrafficMonitor;

/// <summary>Vazifalar paneli yonidagi realtime vidjet: tezlik + grafik.</summary>
public partial class WidgetWindow : Window
{
    private readonly NetworkSampler _sampler;
    private readonly UsageStore _store;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;

    private System.Windows.Forms.NotifyIcon? _tray;
    private System.Windows.Forms.ContextMenuStrip? _menu;
    private System.Windows.Forms.ToolStripItem? _miHome, _miApps, _miLiveTable, _miSpeed, _miLimiter, _miStats, _miLive, _miConnections, _miKillSwitch, _miHudMode, _miSettings, _miToggle, _miExit;
    private IntPtr _liveTrayIconHandle = IntPtr.Zero;
    private System.Drawing.Icon? _liveTrayIcon;

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private IntPtr _hwnd = IntPtr.Zero;
    private int _tick;
    private bool _dragging;
    private bool _userHidden;
    private bool _floatingPlaced;
    private int _dockBaseX;
    private bool _loaded;
    private bool _holdOpacity;
    private bool _embedded;
    private int _fsTicks;
    private DispatcherTimer? _zTimer;
    private System.Windows.Forms.ToolStripItem? _miPin;

    /// <summary>Oyna dastasi tashqaridan yo'q qilindi (masalan explorer.exe qayta ishga tushdi). App yangi vidjet yaratadi.</summary>
    public event Action? NativeDestroyed;

    // Kengaytirilgan ko'rinish (bir marta bosilganda ochiladigan interaktiv mini-boshqaruv paneli)
    private Popup? _flyout;
    private Border? _flyCard;
    private GraphControl? _flyGraph;
    private TextBlock? _flyDown, _flyUp, _flyToday, _flyTopApps;
    private Button? _flyKillBtn, _flyProfBtn;
    private DateTime _flyOpenedAt;

    public WidgetWindow(NetworkSampler sampler, UsageStore store, AppSettings settings, bool startTransparent = false)
    {
        InitializeComponent();
        _holdOpacity = startTransparent;
        if (startTransparent) Opacity = 0;
        _sampler = sampler;
        _store = store;
        _settings = settings;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;

        BuildTray();
        ApplyAppearance();
        _settings.Changed += OnSettingsChanged;
        Loc.Instance.PropertyChanged += (_, _) => UpdateMenuText();

        _sampler.Take(); // boshlang'ich holatni yozib olish (delta 0)

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
        _timer.Start();

        // Vazifalar paneli bosilganda z-tartibi o'zgaradi: tez-tez qayta tiklab turamiz, shunda vidjet yo'qolmaydi
        _zTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _zTimer.Tick += (_, _) => KeepOnTop();
        _zTimer.Start();
    }

    private void KeepOnTop()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible || _dragging) return;
        if (_embedded) Native.KeepOnTopOfSiblings(_hwnd);
        else Native.KeepTopmost(_hwnd);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyWindowExStyle();
    }

    private void ApplyWindowExStyle()
    {
        if (_hwnd == IntPtr.Zero) return;
        // Alt-Tab'da ko'rinmasin, fokusni olmasin; Gaming HUD yoqilgan bo'lsa click-through (WS_EX_TRANSPARENT)
        int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
        ex |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        if (_settings.WidgetClickThroughHud) ex |= Native.WS_EX_TRANSPARENT;
        else ex &= ~Native.WS_EX_TRANSPARENT;
        Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, ex);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        PositionWindow();
    }

    // ---------- Ko'rinish ----------

    private FontInfo CurrentFont()
    {
        var font = FontCatalog.Find(FontCatalog.Widget, _settings.WidgetFontId);
        return FontResolver.IsAvailable(font)
            ? font
            : FontCatalog.Find(FontCatalog.Widget, FontCatalog.DefaultWidgetId);
    }

    private void ApplyAppearance()
    {
        // Joylashuv, uslub, shrift, rang, yaltirash va kunduz/tun rejimi: hammasi IndicatorView ichida quriladi
        View.Build(_settings);
        SeedGraph();
        UpdateGrips();

        if (_flyCard != null) TextElement.SetFontFamily(_flyCard, FontResolver.Get(CurrentFont()));
        if (!_holdOpacity) Opacity = _settings.WidgetClickThroughHud ? Math.Min(_settings.WidgetOpacity, 0.82) : _settings.WidgetOpacity;
        ApplyWindowExStyle();

        var (downHex, upHex) = ThemeManager.EffectiveSpeedColors(_settings);
        Color down = ColorUtil.Parse(downHex, Color.FromRgb(0x38, 0xBD, 0xF8));
        Color up = ColorUtil.Parse(upHex, Color.FromRgb(0xFB, 0x92, 0x3C));
        _flyGraph?.SetColors(down, up);
        if (_flyGraph != null) _flyGraph.Smooth = _settings.SmoothGraphs;
    }

    /// <summary>Grafikka tarixdagi namunalarni qo'yadi: kengaytirilganda darhol ko'proq vaqt ko'rinadi.</summary>
    private void SeedGraph()
    {
        int cap = View.Graph.Capacity;
        var (down, up) = ((App)Application.Current).History.Last(cap);
        View.Graph.SetSeries(down, up, cap);
    }

    private void UpdateGrips()
    {
        bool can = View.HasGraph && !_settings.WidgetSizeLocked;
        GripL.Visibility = can && _settings.DockToTaskbar ? Visibility.Visible : Visibility.Collapsed;
        GripR.Visibility = can && !_settings.DockToTaskbar ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Grafikni qo'lda cho'zish ----------

    private bool _gripping;
    private bool _gripLeft;
    private double _gripStartScreenX;
    private double _gripStartWidth;

    private void OnGripDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.WidgetSizeLocked || !View.HasGraph) return;
        _gripping = true;
        _gripLeft = ReferenceEquals(sender, GripL);
        _gripStartScreenX = PointToScreen(e.GetPosition(this)).X;
        _gripStartWidth = View.Graph.ActualWidth > 0 ? View.Graph.ActualWidth : View.Graph.Width;
        CloseFlyout();
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void OnGripMove(object sender, MouseEventArgs e)
    {
        if (!_gripping) return;
        double screenX = PointToScreen(e.GetPosition(this)).X;
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        // Chap tutqich chapga surilganda, o'ng tutqich o'ngga surilganda kengayadi. Masshtabni hisobga olamiz.
        double deltaPx = _gripLeft ? _gripStartScreenX - screenX : screenX - _gripStartScreenX;
        double width = GraphMath.Resize(_gripStartWidth, deltaPx / dpi / Math.Max(0.1, Fit.ScaleX), AppSettings.MinGraphWidth, AppSettings.MaxGraphWidth);
        if (Math.Abs(width - _settings.GraphWidth) < 2) return;

        _settings.GraphWidth = width;
        View.Build(_settings);   // raqamlar o'lchami o'zgarmaydi, faqat grafik kengligi va sig'imi
        SeedGraph();
        UpdateLayout();
        PositionWindow();        // panelga yopishgan bo'lsa, chapga qarab kengayadi
        e.Handled = true;
    }

    private void OnGripUp(object sender, MouseButtonEventArgs e)
    {
        if (!_gripping) return;
        _gripping = false;
        ((UIElement)sender).ReleaseMouseCapture();
        _settings.Commit();
        e.Handled = true;
    }

    /// <summary>Splash yopilgach vidjetni silliq paydo qiladi.</summary>
    public void FadeIn()
    {
        _holdOpacity = false;
        Motion.Fade(this, 0, _settings.WidgetOpacity, 450);
    }

    private void OnSettingsChanged()
    {
        ApplyAppearance();
        UpdateMenuText();
        if (_menu != null) TrayTheme.Apply(_menu, _settings);
        _floatingPlaced = false;
        if (_loaded) PositionWindow();
    }

    // ---------- Taymer ----------

    private void OnTick(object? sender, EventArgs e)
    {
        if (_hwnd != IntPtr.Zero && !Native.IsWindow(_hwnd))
        {
            _timer.Stop();
            NativeDestroyed?.Invoke();
            return;
        }
        _tick++;
        var s = _sampler.Take();
        var app = (App)Application.Current;

        // Xizmat (NetMeter.Service) ishlayotganda SQLite yozuvlarini faqat xizmat bajaradi (ikki marta sanalmasligi uchun)
        if (!app.IsRemoteBackend)
        {
            _store.Add(s.DownBytes, s.UpBytes);
            app.Minutes.Add(DateTime.UtcNow, s.DownBps, s.UpBps);
        }

        var unit = _settings.SpeedUnit;
        View.Update(s.DownBps, s.UpBps, unit);
        app.History.Add(s.DownBps, s.UpBps);

        (long d, long u) = app.IsRemoteBackend && app.LatestSnapshot is { } snap && snap.Error != "Service disconnected"
            ? (snap.TodayDown, snap.TodayUp)
            : _store.Range(DateTime.Today, DateTime.Today);
        var su = _settings.StatsUnit;
        Root.ToolTip = $"{Loc.T("today")}: ▼ {Format.Volume(d, su)}   ▲ {Format.Volume(u, su)}";

        UpdateFlyout(s.DownBps, s.UpBps, d, u);
        if (_settings.LiveTrayMeterEnabled && _tray != null)
            UpdateLiveTrayMeter(s.DownBps, s.UpBps);

        if (!app.IsRemoteBackend && _tick % 30 == 0) _store.Save();

        UpdateVisibility();
        if (IsVisible && !_dragging) PositionWindow();
    }

    /// <summary>
    /// Faqat to'liq ekranli o'yin (D3D) yoki taqdimot rejimida vidjet yashirinadi. QUNS_BUSY (2) ishlatilmaydi: u oynalar
    /// almashganda/yopilganda qisqa vaqtga paydo bo'lib, vidjetni sababsiz yo'qotardi. Bir martalik tebranish ham hisobga olinmaydi.
    /// </summary>
    private void UpdateVisibility()
    {
        bool fullscreen = false;
        try
        {
            // 3 = QUNS_RUNNING_D3D_FULL_SCREEN, 4 = QUNS_PRESENTATION_MODE
            if (Native.SHQueryUserNotificationState(out int state) == 0)
                fullscreen = state is 3 or 4;
        }
        catch (EntryPointNotFoundException) { }

        _fsTicks = fullscreen ? _fsTicks + 1 : 0;
        // Gaming Click-Through HUD yoqilgan bo'lsa, to'liq ekranli o'yinlarda ham ko'rinib turadi
        bool wantVisible = !_userHidden && (_settings.WidgetClickThroughHud || _fsTicks < 2);

        if (wantVisible && !IsVisible)
        {
            Show();
            PositionWindow();
            if (!_holdOpacity) Motion.Fade(this, 0, _settings.WidgetOpacity, 220);
        }
        else if (!wantVisible && IsVisible)
        {
            Hide();
        }
    }

    // ---------- Joylashuv ----------

    private void PositionWindow()
    {
        if (_hwnd == IntPtr.Zero || ActualWidth <= 0) return;

        if (_settings.DockToTaskbar && Native.TryGetTaskbar(out var bar, out var notify))
        {
            int barW = bar.Right - bar.Left;
            int barH = bar.Bottom - bar.Top;

            if (barW > barH) // gorizontal panel (pastda yoki tepada)
            {
                _floatingPlaced = false;
                double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;

                // Foydalanuvchi tanlagan masshtab; "avto-moslash" yoqilgan bo'lsa, panelga sig'masa kichraytiriladi
                double natural = Fit.ScaleY > 0 ? ActualHeight / Fit.ScaleY : ActualHeight;
                double target = _settings.WidgetScale;
                if (_settings.AutoFit && natural > 0)
                    target = Math.Min(target, Math.Max(0.4, (barH / scale - 2) / natural));
                ApplyScale(target);

                int w = (int)Math.Ceiling(ActualWidth * scale);
                int h = (int)Math.Ceiling(ActualHeight * scale);
                int gap = (int)(8 * scale);

                // Tray hududi o'ng yarmida bo'lsa, uning chap chetiga yopishamiz; aks holda taxminiy joy.
                bool notifyOk = notify.Right > notify.Left && notify.Left > bar.Left + barW / 2;
                int rightEdge = notifyOk ? notify.Left : bar.Right - (int)(320 * scale);

                _dockBaseX = rightEdge - w - gap;
                int x = Math.Clamp(_dockBaseX - _settings.DockOffsetPx, bar.Left, Math.Max(bar.Left, bar.Right - w));
                int y = bar.Top + Math.Max(0, (barH - h) / 2);

                if (_settings.Pin == PinMode.Embedded && TryEmbed())
                {
                    // Bola oyna: koordinatalar panelning o'ziga nisbatan
                    Native.SetWindowPos(_hwnd, Native.HWND_TOP, x - bar.Left, y - bar.Top, 0, 0,
                        Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                }
                else
                {
                    if (_embedded) Unembed();
                    Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                }
                return;
            }
        }

        // Suzuvchi rejim (yoki panel vertikal / topilmadi)
        if (_embedded) Unembed();
        ApplyScale(_settings.WidgetScale);
        if (!_floatingPlaced)
        {
            PlaceFloating();
            _floatingPlaced = true;
        }
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    private void ApplyScale(double scale)
    {
        if (Math.Abs(scale - Fit.ScaleY) <= 0.005) return;
        Fit.ScaleX = Fit.ScaleY = scale;
        UpdateLayout();
    }

    /// <summary>Ctrl + sichqoncha g'ildiragi: indikator o'lchamini o'zgartiradi (qulflangan bo'lsa, ishlamaydi).</summary>
    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || _settings.WidgetSizeLocked) return;
        double next = Math.Round(_settings.WidgetScale + (e.Delta > 0 ? 0.05 : -0.05), 2);
        _settings.WidgetScale = Math.Clamp(next, AppSettings.MinScale, AppSettings.MaxScale);
        _settings.Commit();
        e.Handled = true;
    }

    /// <summary>Oynani Shell_TrayWnd ning bolasi qiladi. Muvaffaqiyatsiz bo'lsa false (oddiy overlay rejimiga qaytiladi).</summary>
    private bool TryEmbed()
    {
        IntPtr tray = Native.FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return false;
        if (Native.GetParent(_hwnd) == tray)
        {
            _embedded = true;
            return true;
        }

        Topmost = false; // bola oyna "topmost" bo'la olmaydi
        Native.EmbedInto(_hwnd, tray);
        _embedded = Native.GetParent(_hwnd) == tray;
        if (!_embedded)
        {
            Native.Release(_hwnd);
            Topmost = true;
        }
        return _embedded;
    }

    private void Unembed()
    {
        Native.Release(_hwnd);
        _embedded = false;
        Topmost = true;
        _floatingPlaced = false;
    }

    private void PlaceFloating()
    {
        double w = ActualWidth, h = ActualHeight;
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vr = vl + SystemParameters.VirtualScreenWidth, vb = vt + SystemParameters.VirtualScreenHeight;

        if (_settings.Left is double l && _settings.Top is double t &&
            l >= vl && t >= vt && l + w <= vr && t + h <= vb)
        {
            Left = l;
            Top = t;
            return;
        }

        Left = SystemParameters.PrimaryScreenWidth - w - 340;
        Top = SystemParameters.PrimaryScreenHeight - h - 60;
    }

    private Point? _pressPos;

    private void OnLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2)
        {
            _pressPos = null;
            CloseFlyout();
            ((App)Application.Current).OpenDashboard(DashboardPage.Stats);
            return;
        }
        _pressPos = e.GetPosition(this);
    }

    private void OnLeftUp(object sender, MouseButtonEventArgs e)
    {
        bool wasClick = _pressPos != null; // sudrash boshlanmagan: oddiy bosish
        _pressPos = null;
        if (wasClick) ToggleFlyout();
    }

    private void OnMouseMoveWidget(object sender, MouseEventArgs e)
    {
        if (_pressPos == null || e.LeftButton != MouseButtonState.Pressed || _embedded) return;
        Point start = _pressPos.Value;
        Point cur = e.GetPosition(this);
        if (Math.Abs(cur.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(cur.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _pressPos = null;
        BeginDrag();
    }

    private void BeginDrag()
    {
        _dragging = true;
        try { DragMove(); }
        catch (InvalidOperationException) { /* tugma allaqachon qo'yib yuborilgan */ }
        finally { _dragging = false; }

        bool docked = _settings.DockToTaskbar && !_floatingPlaced && _hwnd != IntPtr.Zero;
        if (docked && Native.GetWindowRect(_hwnd, out var r))
        {
            _settings.DockOffsetPx = _dockBaseX - r.Left;
        }
        else
        {
            _settings.Left = Left;
            _settings.Top = Top;
        }
        _settings.Save();
        PositionWindow();
    }

    private void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        _menu?.Show(System.Windows.Forms.Cursor.Position);
    }

    // ---------- Kengaytirilgan ko'rinish (flyout) ----------

    private void ToggleFlyout()
    {
        if (_flyout is { IsOpen: true })
        {
            CloseFlyout();
            return;
        }

        EnsureFlyout();
        var (down, up) = ((App)Application.Current).History.Last(60);
        _flyGraph!.SetSeries(down, up, 60);
        _flyOpenedAt = DateTime.Now;
        _flyout!.IsOpen = true;
        UpdateFlyout(down.Length > 0 ? down[^1] : 0, up.Length > 0 ? up[^1] : 0,
            _store.Range(DateTime.Today, DateTime.Today).Down, _store.Range(DateTime.Today, DateTime.Today).Up);
    }

    private void CloseFlyout()
    {
        if (_flyout != null) _flyout.IsOpen = false;
    }

    private void EnsureFlyout()
    {
        if (_flyout != null) return;

        _flyGraph = new GraphControl { Width = 300, Height = 120, ShowGrid = true, Capacity = 60,
                                       Margin = new Thickness(0, 12, 0, 0) };
        _flyGraph.Formatter = v => Format.Speed(v, _settings.SpeedUnit);
        _flyGraph.Smooth = _settings.SmoothGraphs;
        _flyGraph.SetColors(
            ColorUtil.Parse(_settings.DownloadColor, Colors.DeepSkyBlue),
            ColorUtil.Parse(_settings.UploadColor, Colors.Orange));

        _flyDown = new TextBlock { FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 18, 0) };
        _flyUp = new TextBlock { FontSize = 16, FontWeight = FontWeights.Bold };
        _flyDown.SetResourceReference(TextBlock.ForegroundProperty, "DownBrush");
        _flyUp.SetResourceReference(TextBlock.ForegroundProperty, "UpBrush");
        _flyToday = new TextBlock { FontSize = 12, Margin = new Thickness(0, 10, 0, 0) };
        _flyToday.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        _flyTopApps = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
        _flyTopApps.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

        var pillStyle = (Style)Application.Current.FindResource("PillButton");
        _flyKillBtn = new Button { Style = pillStyle, Padding = new Thickness(10, 5, 10, 5), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
        _flyKillBtn.Click += (_, _) => { ToggleKillSwitch(); RefreshFlyoutControls(); };

        _flyProfBtn = new Button { Style = pillStyle, Padding = new Thickness(10, 5, 10, 5), FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
        _flyProfBtn.Click += (_, _) =>
        {
            var values = Enum.GetValues<LimiterProfile>();
            var next = values[((int)_settings.ActiveProfile + 1) % values.Length];
            _settings.ActiveProfile = next;
            _settings.Commit();
            Task.Run(() => ((App)Application.Current).Backend?.ApplyProfile(next));
            RefreshFlyoutControls();
        };

        var dashBtn = new Button
        {
            Style = pillStyle, Padding = new Thickness(10, 5, 10, 5), FontSize = 11.5,
            Content = Loc.T("fly_dashboard")
        };
        dashBtn.Click += (_, _) => { CloseFlyout(); ((App)Application.Current).OpenDashboard(DashboardPage.Stats); };

        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(_flyKillBtn);
        actions.Children.Add(_flyProfBtn);
        actions.Children.Add(dashBtn);

        var speeds = new StackPanel { Orientation = Orientation.Horizontal };
        speeds.Children.Add(_flyDown);
        speeds.Children.Add(_flyUp);

        var stack = new StackPanel();
        stack.Children.Add(speeds);
        stack.Children.Add(_flyGraph);
        stack.Children.Add(_flyToday);
        stack.Children.Add(_flyTopApps);
        stack.Children.Add(actions);

        _flyCard = new Border { Padding = new Thickness(16), Child = stack, Margin = new Thickness(6), BorderThickness = new Thickness(1), Width = 336 };
        _flyCard.SetResourceReference(Border.BackgroundProperty, "WidgetBg");
        _flyCard.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        _flyCard.SetResourceReference(Border.CornerRadiusProperty, "CardRadius");
        TextElement.SetFontFamily(_flyCard, FontResolver.Get(CurrentFont()));
        RefreshFlyoutControls();

        _flyout = new Popup
        {
            AllowsTransparency = true,
            StaysOpen = true,
            Placement = PlacementMode.Top,
            PlacementTarget = Root,
            PopupAnimation = PopupAnimation.Fade,
            Child = _flyCard
        };
    }

    private void RefreshFlyoutControls()
    {
        if (_flyKillBtn != null)
            _flyKillBtn.Content = "Kill Switch: " + (_settings.KillSwitch ? "ON" : "OFF");
        if (_flyProfBtn != null)
            _flyProfBtn.Content = $"{Loc.T("limiter_profile")}: {_settings.ActiveProfile}";
    }

    private void UpdateFlyout(double downBps, double upBps, long todayDown, long todayUp)
    {
        if (_flyout is not { IsOpen: true }) return;

        _flyGraph!.Push(downBps, upBps);
        _flyDown!.Text = "▼ " + Format.Speed(downBps, _settings.SpeedUnit);
        _flyUp!.Text = "▲ " + Format.Speed(upBps, _settings.SpeedUnit);
        _flyToday!.Text = $"{Loc.T("today")}: ▼ {Format.Volume(todayDown, _settings.StatsUnit)}   ▲ {Format.Volume(todayUp, _settings.StatsUnit)}";

        var app = (App)Application.Current;
        var top3 = app.Hub?.Rows
            .Where(r => r.Rate > 0)
            .OrderByDescending(r => r.Rate)
            .Take(3)
            .Select(r => $"{r.Display}: {Format.Speed(r.Rate, _settings.SpeedUnit)}")
            .ToList();
        if (_flyTopApps != null)
        {
            _flyTopApps.Text = top3 is { Count: > 0 }
                ? $"{Loc.T("fly_top_apps")}: " + string.Join(" · ", top3)
                : "";
            _flyTopApps.Visibility = top3 is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        }
        RefreshFlyoutControls();

        // Unutilib qoldirilsa, 15 soniyadan keyin sichqoncha ustida bo'lmasa yopiladi
        if (!Root.IsMouseOver && (_flyCard == null || !_flyCard.IsMouseOver) && (DateTime.Now - _flyOpenedAt).TotalSeconds > 15) CloseFlyout();
    }

    // ---------- Tray ----------

    private void BuildTray()
    {
        _menu = new System.Windows.Forms.ContextMenuStrip();
        _miHome = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.Home));
        _miStats = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.Stats));
        _miApps = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.Apps));
        _miLiveTable = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.LiveTable));
        _miLive = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.Live));
        _miConnections = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.Connections));
        _miSpeed = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.Speed));
        _miLimiter = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.Limiter));
        _miSettings = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.Settings));
        _menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _miKillSwitch = _menu.Items.Add("", null, (_, _) => ToggleKillSwitch());
        _miHudMode = _menu.Items.Add("", null, (_, _) => ToggleHudMode());
        _miPin = _menu.Items.Add("", null, (_, _) => TogglePinMode());
        _miToggle = _menu.Items.Add("", null, (_, _) => ToggleVisible());
        _menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        _miExit = _menu.Items.Add("", null, (_, _) => ((App)Application.Current).ExitApp());

        System.Drawing.Icon icon = System.Drawing.SystemIcons.Application;
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe != null)
                icon = System.Drawing.Icon.ExtractAssociatedIcon(exe) ?? icon;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException) { }

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = icon,
            Text = "NetMeter",
            ContextMenuStrip = _menu,
            Visible = true
        };
        TrayTheme.Apply(_menu, _settings);
        _tray.DoubleClick += (_, _) => ((App)Application.Current).OpenDashboard(DashboardPage.Home);
        UpdateMenuText();
    }

    private void UpdateMenuText()
    {
        if (_miStats is null) return;
        _miHome!.Text = Loc.T("nav_home");
        _miStats.Text = Loc.T("nav_stats");
        _miApps!.Text = Loc.T("nav_apps");
        _miLiveTable!.Text = Loc.T("nav_live_table");
        _miLive!.Text = Loc.T("nav_live");
        _miConnections!.Text = Loc.T("nav_connections");
        _miSpeed!.Text = Loc.T("nav_speed");
        _miLimiter!.Text = Loc.T("nav_limiter");
        _miKillSwitch!.Text = Loc.T("tray_kill_switch") + (_settings.KillSwitch ? " ✓" : "");
        _miHudMode!.Text = Loc.T("tray_hud_mode") + (_settings.WidgetClickThroughHud ? " ✓" : "");
        _miPin!.Text = Loc.T(_settings.Pin == PinMode.Embedded ? "tray_pin_overlay" : "tray_pin_embed");
        _miSettings!.Text = Loc.T("nav_settings");
        _miToggle!.Text = Loc.T("tray_toggle");
        _miExit!.Text = Loc.T("tray_exit");
    }

    private void ToggleHudMode()
    {
        _settings.WidgetClickThroughHud = !_settings.WidgetClickThroughHud;
        if (_settings.WidgetClickThroughHud) CloseFlyout();
        _settings.Commit();
        ApplyWindowExStyle();
        UpdateMenuText();
    }

    private void ToggleKillSwitch()
    {
        _settings.KillSwitch = !_settings.KillSwitch;
        _settings.Commit();
        ((App)Application.Current).Backend?.SetKillSwitch(_settings.KillSwitch);
        UpdateMenuText();
    }

    /// <summary>Vidjet ko'rinmay qolsa yoki noto'g'ri ishlasa, tray menyusidan pin rejimini almashtirish mumkin.</summary>
    private void TogglePinMode()
    {
        _settings.Pin = _settings.Pin == PinMode.Embedded ? PinMode.Overlay : PinMode.Embedded;
        _settings.Commit();
    }

    private void ToggleVisible()
    {
        _userHidden = !_userHidden;
        UpdateVisibility();
    }

    private void UpdateLiveTrayMeter(double downBps, double upBps)
    {
        if (_tray == null) return;
        try
        {
            double cap = Math.Max(1_000_000, _settings.LinkCapacityDownMbps * 125_000.0);
            int dh = Math.Clamp((int)Math.Ceiling(Math.Sqrt(Math.Clamp(downBps / cap, 0, 1)) * 13), downBps > 512 ? 2 : 1, 14);
            int uh = Math.Clamp((int)Math.Ceiling(Math.Sqrt(Math.Clamp(upBps / cap, 0, 1)) * 13), upBps > 512 ? 2 : 1, 14);
            using var bmp = new System.Drawing.Bitmap(16, 16);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.FromArgb(220, 15, 23, 42));
                using var bDown = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(56, 189, 248));
                using var bUp = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(251, 146, 60));
                g.FillRectangle(bDown, 2, 15 - dh, 5, dh);
                g.FillRectangle(bUp, 9, 15 - uh, 5, uh);
            }
            IntPtr hIcon = bmp.GetHicon();
            var newIcon = System.Drawing.Icon.FromHandle(hIcon);
            var oldIcon = _liveTrayIcon;
            var oldH = _liveTrayIconHandle;
            _liveTrayIcon = newIcon;
            _liveTrayIconHandle = hIcon;
            _tray.Icon = newIcon;
            oldIcon?.Dispose();
            if (oldH != IntPtr.Zero) DestroyIcon(oldH);
        }
        catch { }
    }

    /// <summary>Chiqishda chaqiriladi: taymer va tray ikonkasini to'xtatadi.</summary>
    public void Cleanup()
    {
        _timer.Stop();
        _zTimer?.Stop();
        CloseFlyout();
        _settings.Changed -= OnSettingsChanged;
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        _liveTrayIcon?.Dispose();
        _liveTrayIcon = null;
        if (_liveTrayIconHandle != IntPtr.Zero) { DestroyIcon(_liveTrayIconHandle); _liveTrayIconHandle = IntPtr.Zero; }
        _menu?.Dispose();
    }
}

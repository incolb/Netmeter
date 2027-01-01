using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>Sozlamalar: ixcham, ustiga bosganda ochiladigan bo'limlar (interfeys, indikator, joylashuv, yaltirash, animatsiya, ma'lumotlar, umumiy).</summary>
public partial class SettingsPage : UserControl
{
    private static readonly string[] Palette =
    {
        "#38BDF8", "#22D3EE", "#34D399", "#A3E635", "#FACC15", "#FB923C",
        "#F87171", "#F472B6", "#C084FC", "#818CF8", "#FFFFFF", "#94A3B8"
    };

    private readonly App _app = (App)Application.Current;
    private bool _loading = true;
    private AppTheme? _styleChipsTheme;
    private bool? _widgetChipsNight;
    private AppLanguage? _layoutChipsLang;
    private bool? _cachedAutostart;
    private bool _updateActionActive;

    private AppSettings S => _app.Settings;

    public SettingsPage()
    {
        InitializeComponent();

        BuildSwatches(DownSwatches, "dl");
        BuildSwatches(UpSwatches, "ul");
        BuildGlowSwatches();
        BuildFontChips(UiFontPanel, FontCatalog.Interface, "uifont", "Aa Bb 0123");
        BuildFontChips(WidgetFontPanel, FontCatalog.Widget, "wfont", "12.34 MB/s");

        AboutText.Text = "NetMeter " + (typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0");

        foreach (var sec in Sections()) sec.Opened += OnSectionOpened;

        Loaded += (_, _) =>
        {
            S.Changed -= OnSettingsChanged;
            S.Changed += OnSettingsChanged;
            LoadState();
            _ = RefreshAutostartAsync();
        };
        Unloaded += (_, _) => S.Changed -= OnSettingsChanged;
    }

    private IEnumerable<SectionExpander> Sections() =>
        new[] { SecInterface, SecIndicator, SecPosition, SecGlow, SecAnim, SecData, SecGeneral };

    /// <summary>Bir vaqtda bitta bo'lim ochiq turadi: sahifa ixcham qoladi.</summary>
    private void OnSectionOpened(SectionExpander opened)
    {
        foreach (var sec in Sections())
            if (!ReferenceEquals(sec, opened)) sec.IsExpanded = false;
    }

    // ---------- Boshqaruv elementlarini qurish ----------

    private static Brush HexBrush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private void BuildSwatches(WrapPanel panel, string group)
    {
        var style = (Style)FindResource("Swatch");
        foreach (string hex in Palette)
        {
            var rb = new RadioButton { GroupName = group, Tag = hex, Style = style, Background = HexBrush(hex), ToolTip = hex };
            rb.Checked += OnChipChecked;
            panel.Children.Add(rb);
        }
    }

    /// <summary>Yaltirash rangi: "Avto" (yuklab olish/yuborish rangi) yoki palitradan.</summary>
    private void BuildGlowSwatches()
    {
        var auto = new RadioButton
        {
            GroupName = "glow", Tag = "", Style = (Style)FindResource("FontChip"),
            Content = new TextBlock { Text = Loc.T("glow_auto"), FontWeight = FontWeights.SemiBold, FontSize = 13 },
            Margin = new Thickness(0, 0, 10, 8)
        };
        auto.Checked += OnChipChecked;
        GlowSwatches.Children.Add(auto);
        BuildSwatches(GlowSwatches, "glow");
    }

    private Ellipse Dot(string hex)
    {
        var dot = new Ellipse { Width = 14, Height = 14, Margin = new Thickness(0, 0, 4, 0), Fill = HexBrush(hex), StrokeThickness = 1 };
        dot.SetResourceReference(Shape.StrokeProperty, "CardBorder");
        return dot;
    }

    /// <summary>Interfeys uslubi kartochkalari: 3 ta rangli nuqta + nom. Mavzuga qarab qayta quriladi.</summary>
    private void BuildStyleChips()
    {
        StylePanel.Children.Clear();
        var chipStyle = (Style)FindResource("FontChip");

        foreach (UiStyle st in Enum.GetValues<UiStyle>())
        {
            var tok = StyleCatalog.Get(st, S.Theme);
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            foreach (string hex in new[] { tok.Bg1, tok.Card, tok.Accent }) dots.Children.Add(Dot(hex));

            var content = new StackPanel();
            content.Children.Add(dots);
            content.Children.Add(new TextBlock { Text = StyleCatalog.DisplayName(st), FontSize = 13, FontWeight = FontWeights.SemiBold });

            var rb = new RadioButton { GroupName = "style", Tag = st.ToString(), Style = chipStyle, Content = content };
            rb.Checked += OnChipChecked;
            StylePanel.Children.Add(rb);
        }
        _styleChipsTheme = S.Theme;
    }

    /// <summary>Indikator uslublari (10 ta): fon va ramka ranglari kunduz/tun rejimiga mos ko'rsatiladi.</summary>
    private void BuildWidgetStyleChips()
    {
        WidgetStylePanel.Children.Clear();
        var chipStyle = (Style)FindResource("FontChip");
        bool night = S.WidgetIsNight;

        foreach (WidgetStyle ws in Enum.GetValues<WidgetStyle>())
        {
            var look = WidgetStyleCatalog.Get(ws, night);
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            dots.Children.Add(Dot(look.Bg1));
            if (look.Bg2 != null) dots.Children.Add(Dot(look.Bg2));
            dots.Children.Add(Dot(look.Border));

            var content = new StackPanel();
            content.Children.Add(dots);
            content.Children.Add(new TextBlock { Text = WidgetStyleCatalog.DisplayName(ws), FontSize = 13, FontWeight = FontWeights.SemiBold });

            var rb = new RadioButton { GroupName = "wstyle", Tag = ws.ToString(), Style = chipStyle, Content = content };
            rb.Checked += OnChipChecked;
            WidgetStylePanel.Children.Add(rb);
        }
        _widgetChipsNight = night;
    }

    /// <summary>Indikator ko'rinish turlari (6 ta). Til o'zgarsa, matnlar qayta quriladi.</summary>
    private void BuildLayoutChips()
    {
        LayoutPanel.Children.Clear();
        var chipStyle = (Style)FindResource("FontChip");
        var items = new (IndicatorLayout L, string Key)[]
        {
            (IndicatorLayout.Stacked, "layout_stacked"), (IndicatorLayout.SideBySide, "layout_side"),
            (IndicatorLayout.DownMain, "layout_downmain"), (IndicatorLayout.UpMain, "layout_upmain"),
            (IndicatorLayout.GraphOnly, "layout_graph"), (IndicatorLayout.Gauges, "layout_gauges")
        };
        foreach (var (layout, key) in items)
        {
            var rb = new RadioButton
            {
                GroupName = "layout", Tag = layout.ToString(), Style = chipStyle,
                Content = new TextBlock { Text = Loc.T(key), FontSize = 13, FontWeight = FontWeights.SemiBold }
            };
            rb.Checked += OnChipChecked;
            LayoutPanel.Children.Add(rb);
        }
        _layoutChipsLang = S.Language;
    }

    /// <summary>Har bir shrift o'z shriftida namuna ko'rsatadi. Kompyuterda yo'q shriftlar o'chirib qo'yiladi.</summary>
    private void BuildFontChips(WrapPanel panel, FontInfo[] list, string group, string sample)
    {
        panel.Children.Clear();
        var chipStyle = (Style)FindResource("FontChip");

        foreach (FontInfo f in list)
        {
            bool available = FontResolver.IsAvailable(f);
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = f.Display, FontSize = 12, Opacity = 0.75 });
            content.Children.Add(new TextBlock
            {
                Text = sample, FontSize = 17, FontFamily = FontResolver.Get(f),
                FontWeight = f.Heavy ? FontWeights.Heavy : FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0)
            });

            var rb = new RadioButton
            {
                GroupName = group, Tag = f.Id, Style = chipStyle, Content = content,
                IsEnabled = available, Opacity = available ? 1.0 : 0.45
            };
            if (!available) rb.ToolTip = Loc.T("font_missing");
            rb.Checked += OnChipChecked;
            panel.Children.Add(rb);
        }
    }

    // ---------- Holatni ko'rsatish ----------

    private static IEnumerable<RadioButton> Radios(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is RadioButton rb) yield return rb;
            if (child is DependencyObject d)
                foreach (var inner in Radios(d)) yield return inner;
        }
    }

    private void Select(string group, string tag)
    {
        foreach (var rb in Radios(this).Where(r => r.GroupName == group))
            rb.IsChecked = (rb.Tag as string) == tag;
    }

    private void OnSettingsChanged() => LoadState();

    private void LoadState()
    {
        _loading = true;
        try
        {
            if (_styleChipsTheme != S.Theme) BuildStyleChips();
            if (_widgetChipsNight != S.WidgetIsNight) BuildWidgetStyleChips();
            if (_layoutChipsLang != S.Language) BuildLayoutChips();

            Select("style", S.Style.ToString());
            Select("uifont", S.UiFontId);
            Select("wfont", S.WidgetFontId);
            Select("theme", S.Theme.ToString());
            Select("lang", S.Language.ToString());
            Select("unit", S.SpeedUnit.ToString());
            Select("layout", S.Layout.ToString());
            Select("wstyle", S.IndicatorStyle.ToString());
            Select("wtheme", S.WidgetTheme.ToString());
            Select("sunit", S.StatsUnit.ToString());
            Select("pin", S.Pin.ToString());
            Select("dl", S.DownloadColor.ToUpperInvariant());
            Select("ul", S.UploadColor.ToUpperInvariant());
            Select("glow", (S.GlowColor ?? "").ToUpperInvariant());

            if (!DownHex.IsKeyboardFocused) DownHex.Text = S.DownloadColor.ToUpperInvariant();
            if (!UpHex.IsKeyboardFocused) UpHex.Text = S.UploadColor.ToUpperInvariant();

            SizeText.Text = S.WidgetFontSize.ToString("0", CultureInfo.InvariantCulture) + " px";
            OpacityText.Text = (S.WidgetOpacity * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
            OffsetText.Text = S.DockOffsetPx.ToString(CultureInfo.InvariantCulture) + " px";
            ScaleText.Text = (S.WidgetScale * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
            GlowText.Text = (S.GlowIntensity * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
            ScaleMinus.IsEnabled = ScalePlus.IsEnabled = !S.WidgetSizeLocked; // qulflangan bo'lsa, o'zgartirib bo'lmaydi
            GlowMinus.IsEnabled = GlowPlus.IsEnabled = S.GlowEnabled;

            var mon = _app.MonitorStatus;
            AdminText.Text = Loc.T(mon.Elevated ? "set_admin_on" : "set_admin_off");
            AdminBtn.Visibility = mon.Elevated ? Visibility.Collapsed : Visibility.Visible;

            AnimToggle.IsChecked = S.Animations;
            GraphToggle.IsChecked = S.ShowGraph;
            SmoothToggle.IsChecked = S.SmoothGraphs;
            DockToggle.IsChecked = S.DockToTaskbar;
            LockToggle.IsChecked = S.WidgetSizeLocked;
            FitToggle.IsChecked = S.AutoFit;
            GlowToggle.IsChecked = S.GlowEnabled;
            IconsToggle.IsChecked = S.LoadSiteIcons;
            ServiceToggle.IsChecked = S.UseIconService;
            ServiceToggle.IsEnabled = S.LoadSiteIcons;
            if (_cachedAutostart.HasValue) StartupToggle.IsChecked = _cachedAutostart.Value;
            AutoUpdateToggle.IsChecked = S.AutoCheckUpdates;
            TaskbarPillToggle.IsChecked = S.TaskbarPillEnabled;
            BreathingGlassToggle.IsChecked = S.BreathingGlassEnabled;
            SoundAlertsToggle.IsChecked = S.SoundAlertsEnabled;
            SetModeSimple.IsChecked = !S.IsAdvanced;
            SetModeAdvanced.IsChecked = S.IsAdvanced;
            if (ProGeneralPanel != null) ProGeneralPanel.Visibility = S.IsAdvanced ? Visibility.Visible : Visibility.Collapsed;
            GlobalHotkeysToggle.IsChecked = S.GlobalHotkeysEnabled;
            if (IslandToggle != null) IslandToggle.IsChecked = S.DynamicIslandEnabled;
            if (IslandAutoHideToggle != null) IslandAutoHideToggle.IsChecked = S.DynamicIslandAutoHideFullscreen;
            if (IslandMonitorCombo != null)
            {
                int scCount = Math.Max(1, System.Windows.Forms.Screen.AllScreens.Length);
                if (IslandMonitorCombo.Items.Count != scCount)
                {
                    IslandMonitorCombo.Items.Clear();
                    for (int mi = 0; mi < scCount; mi++)
                        IslandMonitorCombo.Items.Add($"Monitor {mi + 1}" + (System.Windows.Forms.Screen.AllScreens[mi].Primary ? " (Primary)" : ""));
                }
                IslandMonitorCombo.SelectedIndex = Math.Clamp(S.DynamicIslandMonitorIndex, 0, scCount - 1);
            }
            if (RadialToggle != null) RadialToggle.IsChecked = S.RadialHotkeyEnabled;
            LiveTrayMeterToggle.IsChecked = S.LiveTrayMeterEnabled;
            AutoMonthlyArchiveToggle.IsChecked = S.AutoMonthlyReportEnabled;
            if (AlertNewAppToggle != null) AlertNewAppToggle.IsChecked = S.AlertNewApp;
            if (AlertNewLanToggle != null) AlertNewLanToggle.IsChecked = S.AlertNewLanDevice;
            if (VpnBoundAppsBox != null && !VpnBoundAppsBox.IsKeyboardFocused) VpnBoundAppsBox.Text = S.VpnBoundAppsCsv;
            CustomThemeToggle.IsChecked = S.CustomThemeEnabled;
            if (!CustomBgBox.IsKeyboardFocused) CustomBgBox.Text = S.CustomBgHex;
            if (!CustomCardBox.IsKeyboardFocused) CustomCardBox.Text = S.CustomCardHex;
            if (!CustomAccentBox.IsKeyboardFocused) CustomAccentBox.Text = S.CustomAccentHex;
            if (!CustomRadiusBox.IsKeyboardFocused) CustomRadiusBox.Text = S.CustomRadius.ToString(CultureInfo.InvariantCulture);
            WebhookToggle.IsChecked = S.WebhookEnabled;
            if (!TgTokenBox.IsKeyboardFocused) TgTokenBox.Text = S.TelegramBotToken;
            if (!TgChatBox.IsKeyboardFocused) TgChatBox.Text = S.TelegramChatId;
            if (!DiscordUrlBox.IsKeyboardFocused) DiscordUrlBox.Text = S.WebhookUrl;
            if (!PricePerGbBox.IsKeyboardFocused) PricePerGbBox.Text = S.PricePerGb.ToString("0.##", CultureInfo.InvariantCulture);
            if (!CurrencyBox.IsKeyboardFocused) CurrencyBox.Text = S.CurrencySymbol;
            if (!_updateActionActive) RenderUpdateStatus(_app.LatestSnapshot?.Update);
            _ = RefreshSnapshotsAsync();
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task RefreshAutostartAsync()
    {
        bool enabled = await Task.Run(Autostart.IsEnabled).ConfigureAwait(false);
        await Dispatcher.InvokeAsync(() =>
        {
            _cachedAutostart = enabled;
            bool prev = _loading;
            _loading = true;
            try { StartupToggle.IsChecked = enabled; }
            finally { _loading = prev; }
        });
    }

    // ---------- Hodisalar ----------

    private void OnChipChecked(object sender, RoutedEventArgs e)
    {
        var rb = sender as RadioButton;
        if (rb == null || _loading) return;
        var tag = rb.Tag as string;
        if (tag == null) return;

        switch (rb.GroupName)
        {
            case "style": if (Enum.TryParse<UiStyle>(tag, out var style)) S.Style = style; break;
            case "uifont": S.UiFontId = tag; break;
            case "wfont": S.WidgetFontId = tag; break;
            case "theme": S.Theme = tag == "Dark" ? AppTheme.Dark : AppTheme.Light; break;
            case "lang": if (Enum.TryParse<AppLanguage>(tag, out var lang)) S.Language = lang; break;
            case "unit": if (Enum.TryParse<SpeedUnit>(tag, out var unit)) S.SpeedUnit = unit; break;
            case "layout": if (Enum.TryParse<IndicatorLayout>(tag, out var lay)) S.Layout = lay; break;
            case "wstyle": if (Enum.TryParse<WidgetStyle>(tag, out var ws)) S.IndicatorStyle = ws; break;
            case "wtheme": if (Enum.TryParse<WidgetThemeMode>(tag, out var wt)) S.WidgetTheme = wt; break;
            case "sunit": if (Enum.TryParse<StatsUnit>(tag, out var su)) S.StatsUnit = su; break;
            case "pin": S.Pin = tag == "Embedded" ? PinMode.Embedded : PinMode.Overlay; break;
            case "dl": S.DownloadColor = tag; break;
            case "ul": S.UploadColor = tag; break;
            case "glow": S.GlowColor = tag; break;
            case "expmode_set": S.ExperienceMode = tag == "Advanced" ? UiExperienceMode.Advanced : UiExperienceMode.Simple; break;
            default: return;
        }
        S.Commit();
    }

    private void OnToggleClick(object sender, RoutedEventArgs e)
    {
        var box = sender as CheckBox;
        if (box == null || _loading) return;
        bool on = box.IsChecked == true;

        if (ReferenceEquals(box, StartupToggle))
        {
            StartupToggle.IsEnabled = false;
            _ = Task.Run(() =>
            {
                bool ok = Autostart.Set(on);
                bool actual = ok ? on : Autostart.IsEnabled();
                Dispatcher.Invoke(() =>
                {
                    _cachedAutostart = actual;
                    bool prev = _loading;
                    _loading = true;
                    try { StartupToggle.IsChecked = actual; }
                    finally { _loading = prev; StartupToggle.IsEnabled = true; }
                });
            });
            return;
        }

        if (ReferenceEquals(box, AnimToggle)) S.Animations = on;
        else if (ReferenceEquals(box, GraphToggle)) S.ShowGraph = on;
        else if (ReferenceEquals(box, SmoothToggle)) S.SmoothGraphs = on;
        else if (ReferenceEquals(box, DockToggle)) S.DockToTaskbar = on;
        else if (ReferenceEquals(box, LockToggle)) S.WidgetSizeLocked = on;
        else if (ReferenceEquals(box, FitToggle)) S.AutoFit = on;
        else if (ReferenceEquals(box, GlowToggle)) S.GlowEnabled = on;
        else if (ReferenceEquals(box, IconsToggle)) S.LoadSiteIcons = on;
        else if (ReferenceEquals(box, ServiceToggle)) S.UseIconService = on;
        else if (ReferenceEquals(box, AutoUpdateToggle)) S.AutoCheckUpdates = on;
        else if (ReferenceEquals(box, TaskbarPillToggle)) S.TaskbarPillEnabled = on;
        else if (ReferenceEquals(box, BreathingGlassToggle)) S.BreathingGlassEnabled = on;
        else if (ReferenceEquals(box, SoundAlertsToggle)) S.SoundAlertsEnabled = on;
        else if (ReferenceEquals(box, GlobalHotkeysToggle)) S.GlobalHotkeysEnabled = on;
        else if (ReferenceEquals(box, LiveTrayMeterToggle)) S.LiveTrayMeterEnabled = on;
        else if (ReferenceEquals(box, AutoMonthlyArchiveToggle)) S.AutoMonthlyReportEnabled = on;
        else if (ReferenceEquals(box, AlertNewAppToggle)) S.AlertNewApp = on;
        else if (ReferenceEquals(box, AlertNewLanToggle)) S.AlertNewLanDevice = on;
        else if (ReferenceEquals(box, CustomThemeToggle)) S.CustomThemeEnabled = on;
        else if (ReferenceEquals(box, WebhookToggle)) S.WebhookEnabled = on;
        else return;
        S.Commit();
    }

    private void OnSizeMinus(object sender, RoutedEventArgs e) => ChangeSize(-1);
    private void OnSizePlus(object sender, RoutedEventArgs e) => ChangeSize(+1);

    private void ChangeSize(double delta)
    {
        S.WidgetFontSize = Math.Clamp(S.WidgetFontSize + delta, AppSettings.MinFontSize, AppSettings.MaxFontSize);
        S.Commit();
    }

    private void OnOpacityMinus(object sender, RoutedEventArgs e) => ChangeOpacity(-0.05);
    private void OnOpacityPlus(object sender, RoutedEventArgs e) => ChangeOpacity(+0.05);

    private void ChangeOpacity(double delta)
    {
        double v = Math.Clamp(S.WidgetOpacity + delta, AppSettings.MinOpacity, AppSettings.MaxOpacity);
        S.WidgetOpacity = Math.Round(v * 20) / 20; // 5% qadam
        S.Commit();
    }

    private void OnScaleMinus(object sender, RoutedEventArgs e) => ChangeScale(-0.05);
    private void OnScalePlus(object sender, RoutedEventArgs e) => ChangeScale(+0.05);

    private void ChangeScale(double delta)
    {
        if (S.WidgetSizeLocked) return;
        S.WidgetScale = Math.Clamp(Math.Round(S.WidgetScale + delta, 2), AppSettings.MinScale, AppSettings.MaxScale);
        S.Commit();
    }

    private void OnGlowMinus(object sender, RoutedEventArgs e) => ChangeGlow(-0.1);
    private void OnGlowPlus(object sender, RoutedEventArgs e) => ChangeGlow(+0.1);

    private void ChangeGlow(double delta)
    {
        S.GlowIntensity = Math.Clamp(Math.Round(S.GlowIntensity + delta, 1), 0, 1);
        S.Commit();
    }

    private void OnOffsetMinus(object sender, RoutedEventArgs e) => ChangeOffset(-10);
    private void OnOffsetPlus(object sender, RoutedEventArgs e) => ChangeOffset(+10);

    private void ChangeOffset(int delta)
    {
        S.DockOffsetPx = Math.Clamp(S.DockOffsetPx + delta, -400, 4000);
        S.Commit();
    }

    private void OnRestartAdmin(object sender, RoutedEventArgs e) => _app.RestartAsAdmin();

    private void OnResetGraphWidth(object sender, RoutedEventArgs e)
    {
        S.GraphWidth = 0;
        S.Commit();
    }

    private void OnResetPosition(object sender, RoutedEventArgs e)
    {
        S.Left = null;
        S.Top = null;
        S.DockOffsetPx = 0;
        S.Commit();
    }

    private void OnHexLostFocus(object sender, RoutedEventArgs e) => CommitHex((TextBox)sender);

    private void OnHexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Keyboard.ClearFocus(); // LostFocus qiymatni qo'llaydi
    }

    private void CommitHex(TextBox box)
    {
        bool isDown = (box.Tag as string) == "down";
        string text = box.Text.Trim();
        if (!text.StartsWith("#")) text = "#" + text;

        if (!Regex.IsMatch(text, "^#[0-9A-Fa-f]{6}$"))
        {
            box.Text = (isDown ? S.DownloadColor : S.UploadColor).ToUpperInvariant(); // noto'g'ri: eskisini qaytaramiz
            return;
        }

        text = text.ToUpperInvariant();
        if (isDown) S.DownloadColor = text; else S.UploadColor = text;
        box.Text = text;
        S.Commit();
    }

    // ---------- Ma'lumotlar ----------

    private bool Confirm() =>
        MessageBox.Show(Loc.T("set_reset_stats_confirm"), "NetMeter", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
        == MessageBoxResult.Yes;

    private async void OnClearStats(object sender, RoutedEventArgs e)
    {
        if (!Confirm()) return;
        await Task.Run(() => _app.Backend.ClearUsageStats());
        _app.Store.Clear();
        S.Commit(); // ochiq sahifalar (statistika) yangilansin
    }

    private async void OnClearAppStats(object sender, RoutedEventArgs e)
    {
        if (!Confirm()) return;
        await Task.Run(() => _app.Backend.ClearAppStats());
        _app.Hub.Usage.Clear();
        _app.Hub.ResetToday();
        await _app.RefreshSnapshotAsync();
        S.Commit();
    }

    private async void OnClearLimits(object sender, RoutedEventArgs e)
    {
        await Task.Run(() => _app.Backend.ClearAllLimitsFromSystem());
        await _app.RefreshSnapshotAsync();
    }

    private async void OnExportBackupClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "NetMeter zaxira faylini saqlash",
            Filter = "NetMeter Backup (*.nmbackup)|*.nmbackup",
            FileName = $"NetMeter-Backup-{DateTime.Now:yyyyMMdd-HHmm}.nmbackup"
        };
        if (dlg.ShowDialog() != true) return;
        BackupStatusText.Text = "⏳ Atomik zaxira yaratilmoqda...";
        var res = await Task.Run(() => BackupRestoreService.ExportBackup(dlg.FileName));
        BackupStatusText.Text = res.Message;
    }

    private async void OnRestoreBackupClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "NetMeter zaxira faylini tanlang",
            Filter = "NetMeter Backup (*.nmbackup)|*.nmbackup"
        };
        if (dlg.ShowDialog() != true) return;
        if (MessageBox.Show("Mavjud statistika va sozlamalar zaxira faylidagisi bilan almashtiriladi (eski nusxa pre-restore-backup papkasida saqlanadi). Davom etasizmi?",
            "NetMeter Zaxiradan Tiklash", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        BackupStatusText.Text = "⏳ SHA-256 tekshirilmoqda va tiklanmoqda...";
        var res = await Task.Run(() => BackupRestoreService.RestoreBackup(dlg.FileName));
        BackupStatusText.Text = res.Message;
        if (res.Ok)
        {
            _app.Store.Load();
            await _app.RefreshSnapshotAsync();
        }
    }

    private async void OnOptimizeDbCacheClick(object sender, RoutedEventArgs e)
    {
        BackupStatusText.Text = "⏳ SQLite WAL va ikonka keshi optimallashtirilmoqda...";
        var (pruned, ok) = await Task.Run(() =>
        {
            NetMeterDb.Default.OptimizeAndCheckpoint();
            int p = SiteIconService.PruneDiskCache();
            return (p, true);
        });
        BackupStatusText.Text = ok ? $"✓ Baza (WAL checkpoint + PRAGMA optimize) optimallashtirildi · {pruned} ta eski ikonka tozalandi." : "Xato";
    }

    private void OnSaveVpnBoundAppsClick(object sender, RoutedEventArgs e)
    {
        S.VpnBoundAppsCsv = (VpnBoundAppsBox.Text ?? "").Trim();
        S.Commit();
        VpnBoundStatusText.Text = string.IsNullOrWhiteSpace(S.VpnBoundAppsCsv)
            ? "Ilova bo'yicha VPN Kill Switch o'chirildi."
            : $"✓ Saqlandi: {S.VpnBoundAppsCsv} — VPN uzilganda faqat ushbu ilovalar bloklanadi.";
    }

    private void OnOpenOnboardingClick(object sender, RoutedEventArgs e)
    {
        var wiz = new OnboardingWindow { Owner = Window.GetWindow(this) };
        wiz.ShowDialog();
        LoadState();
    }

    // ---- 7.0: Presets, Disk/DB Maintenance, Snapshots/Rollback, Dynamic Island & Radial ----

    private async void OnApplyPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string packId }) return;
        PresetStatusText.Text = "⏳ Qo'llanmoqda...";
        var res = await Task.Run(() => _app.Backend.ApplyPresetPack(packId));
        PresetStatusText.Text = res.Message;
        if (res.Ok)
        {
            S.ActivePresetPack = packId;
            S.Commit();
            _app.ShowIslandEvent($"Preset: {packId}", System.Windows.Media.Color.FromRgb(0x10, 0xB9, 0x81));
        }
    }

    private async void OnClearPresetsClick(object sender, RoutedEventArgs e)
    {
        int n = await Task.Run(() => _app.Backend.ClearPresetPacks());
        S.ActivePresetPack = "";
        S.Commit();
        PresetStatusText.Text = $"✓ {n} ta preset qoidasi olib tashlandi (shaxsiy qoidalaringiz saqlandi).";
    }

    private async void OnScanMaintClick(object sender, RoutedEventArgs e)
    {
        MaintStatusText.Text = "⏳ Tekshirilmoqda...";
        var rep = await Task.Run(() => _app.Backend.ScanMaintenance());
        MaintStatusText.Text = $"DB: {Format.Volume(rep.DbBytes, StatsUnit.MB)} · WAL: {Format.Volume(rep.WalBytes, StatsUnit.MB)} · Eski fayllar ({rep.Items.Count} ta): {Format.Volume(rep.LegacyBytes, StatsUnit.MB)}";
    }

    private async void OnCleanLegacyLogsClick(object sender, RoutedEventArgs e)
    {
        var scan = await Task.Run(() => _app.Backend.ScanMaintenance());
        if (scan.Items.Count == 0) { MaintStatusText.Text = "✓ Eski log yoki keraksiz fayl topilmadi."; return; }
        if (MessageBox.Show($"{scan.Items.Count} ta eski fayl ({Format.Volume(scan.LegacyBytes, StatsUnit.MB)}) o'chiriladi. Davom etasizmi?",
            "NetMeter Maintenance", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var res = await Task.Run(() => _app.Backend.CleanLegacyLogs());
        MaintStatusText.Text = res.Summary;
    }

    private async void OnPruneVacuumDbClick(object sender, RoutedEventArgs e)
    {
        MaintStatusText.Text = "⏳ VACUUM & Retention bajarilmoqda...";
        var res = await Task.Run(() => _app.Backend.OptimizeAndPruneDb(180));
        MaintStatusText.Text = res.Summary;
    }

    private async void OnSelfCheckClick(object sender, RoutedEventArgs e)
    {
        MaintStatusText.Text = "⏳ Tizim self-check bajarilmoqda...";
        var sc = await Task.Run(() => _app.Backend.RunSelfCheck());
        if (sc.Findings.Count == 0)
            MaintStatusText.Text = $"✓ Tizim sog'lom (WinDivert: {(sc.WinDivertPresent ? "OK" : "Yo'q")}, Xizmat: {(sc.ServiceRunning ? "Faol" : "O'chiq")}) — konflikt yo'q!";
        else
            MaintStatusText.Text = string.Join(" · ", sc.Findings.Select(f => $"[{f.Severity}] {f.Title}"));
    }

    private async void OnCreateSnapshotClick(object sender, RoutedEventArgs e)
    {
        string label = (SnapLabelBox?.Text ?? "").Trim();
        var res = await Task.Run(() => _app.Backend.CreateNetworkSnapshot(label));
        SnapStatusText.Text = res.Message;
        await RefreshSnapshotsAsync();
    }

    private async void OnRefreshSnapshotsClick(object sender, RoutedEventArgs e) => await RefreshSnapshotsAsync();

    private async Task RefreshSnapshotsAsync()
    {
        if (SnapshotsList == null) return;
        SnapshotsList.ItemsSource = await Task.Run(() => _app.Backend.ListNetworkSnapshots());
    }

    private async void OnRestoreSnapshotClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        if (MessageBox.Show("Tanlangan tarmoq holati (DNS, hosts, settings.json) tiklansinmi?", "Rollback",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var res = await Task.Run(() => _app.Backend.RestoreNetworkSnapshot(id));
        SnapStatusText.Text = res.Message;
    }

    private async void OnDeleteSnapshotClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        await Task.Run(() => _app.Backend.DeleteNetworkSnapshot(id));
        await RefreshSnapshotsAsync();
    }

    private void OnIslandToggleClick(object sender, RoutedEventArgs e)
    {
        S.DynamicIslandEnabled = IslandToggle.IsChecked == true;
        S.Commit();
    }

    private void OnIslandAutoHideClick(object sender, RoutedEventArgs e)
    {
        S.DynamicIslandAutoHideFullscreen = IslandAutoHideToggle.IsChecked == true;
        S.Commit();
    }

    private void OnIslandMonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IslandMonitorCombo == null || IslandMonitorCombo.SelectedIndex < 0) return;
        S.DynamicIslandMonitorIndex = IslandMonitorCombo.SelectedIndex;
        S.Commit();
    }

    private void OnRadialToggleClick(object sender, RoutedEventArgs e)
    {
        S.RadialHotkeyEnabled = RadialToggle.IsChecked == true;
        S.Commit();
    }

    private void OnTestRadialMenuClick(object sender, RoutedEventArgs e) => _app.ToggleRadialMenu();

    private void OnToggleHudFromSettingsClick(object sender, RoutedEventArgs e)
    {
        S.WidgetClickThroughHud = !S.WidgetClickThroughHud;
        S.Commit();
        _app.ShowIslandEvent(S.WidgetClickThroughHud ? "🎯 Gaming HUD: ON" : "🎯 Gaming HUD: OFF", System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8));
    }

    private void RenderUpdateStatus(UpdateStatusDto? st)
    {
        if (st == null || st.State == "Idle")
        {
            UpdateStatusText.Text = "";
            ApplyUpdateBtn.Visibility = Visibility.Collapsed;
            return;
        }

        UpdateStatusText.Text = st.State switch
        {
            "Checking" => Loc.T("upd_checking"),
            "UpToDate" => $"{Loc.T("upd_uptodate")} (v{st.CurrentVersion})",
            "Available" => $"{Loc.T("upd_available")}: v{st.AvailableVersion}",
            "Downloading" or "Applying" => $"{Loc.T("upd_applying")} (v{st.AvailableVersion})",
            _ => $"{Loc.T("upd_error")}: {st.Error}"
        };
        ApplyUpdateBtn.Visibility = st.State == "Available" ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        _updateActionActive = true;
        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = Loc.T("upd_checking");
        try
        {
            var st = await Task.Run(() => _app.Backend.CheckUpdateNow());
            RenderUpdateStatus(st);
        }
        finally
        {
            _updateActionActive = false;
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private async void OnApplyUpdate(object sender, RoutedEventArgs e)
    {
        _updateActionActive = true;
        ApplyUpdateBtn.IsEnabled = false;
        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = Loc.T("upd_applying");
        try
        {
            bool ok = await Task.Run(() => _app.Backend.ApplyUpdateNow());
            if (!ok)
            {
                await _app.RefreshSnapshotAsync();
                RenderUpdateStatus(_app.LatestSnapshot?.Update ?? new UpdateStatusDto("Error", UpdateChecker.CurrentVersion, Error: "Update failed"));
            }
        }
        finally
        {
            _updateActionActive = false;
            ApplyUpdateBtn.IsEnabled = true;
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private void OnOpenData(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + AppPaths.DataDir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
    }

    // #12 Trafik narxi sozlamalari
    private void OnSaveCostSettings(object sender, RoutedEventArgs e)
    {
        if (double.TryParse((PricePerGbBox.Text ?? "0").Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out double p) && p >= 0)
        {
            S.PricePerGb = p;
            S.CurrencySymbol = string.IsNullOrWhiteSpace(CurrencyBox.Text) ? "UZS" : CurrencyBox.Text.Trim();
            S.Commit();
        }
    }

    // #35 Soundscape test
    private void OnTestSoundClick(object sender, RoutedEventArgs e) => SoundscapeService.Play(SoundCue.Success, true);

    // #39 1-faylli parolli sozlamalar paketi (.nmconfig) Eksport & Import
    private void OnExportBackupBundle(object sender, RoutedEventArgs e)
    {
        var pwd = PromptWindow.Ask(Window.GetWindow(this), "Shifrlangan sozlamalar (.nmconfig)", "Paket uchun parol kiriting:", isPassword: true);
        if (string.IsNullOrWhiteSpace(pwd)) return;
        var dlg = new SaveFileDialog { Filter = "NetMeter Encrypted Config (*.nmconfig)|*.nmconfig", FileName = $"NetMeter-Config-{DateTime.Now:yyyyMMdd}.nmconfig" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var snap = _app.LatestSnapshot;
            var payload = new BackupBundlePayload
            {
                Settings = S,
                LimitRules = snap?.Rules ?? new(),
                Schedules = snap?.Schedules ?? new(),
                Automations = _app.Backend.GetAutomationRules(),
                BlockedCountries = _app.Backend.GetGeoMapPoints().Where(g => g.Blocked).Select(g => g.Code).ToList(),
                UrlFilterRules = _app.Backend.GetShieldSnapshot().UrlRules ?? new()
            };
            File.WriteAllBytes(dlg.FileName, BackupBundleService.Encrypt(payload, pwd));
            MessageBox.Show("Shifrlangan sozlamalar paketi (.nmconfig) saqlandi!", "NetMeter", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "NetMeter", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void OnImportBackupBundle(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "NetMeter Config (*.nmconfig;*.nmbackup)|*.nmconfig;*.nmbackup" };
        if (dlg.ShowDialog() != true) return;
        var pwd = PromptWindow.Ask(Window.GetWindow(this), "Sozlamalarni tiklash", "Fayl parolini kiriting:", isPassword: true);
        if (string.IsNullOrWhiteSpace(pwd)) return;
        try
        {
            var payload = BackupBundleService.Decrypt(File.ReadAllBytes(dlg.FileName), pwd);
            if (payload.LimitRules != null) foreach (var r in payload.LimitRules) _app.Backend.UpsertRule(r);
            if (payload.Schedules != null) foreach (var sc in payload.Schedules) _app.Backend.UpsertSchedule(sc);
            if (payload.Automations != null) foreach (var a in payload.Automations) _app.Backend.UpsertAutomationRule(a);
            if (payload.BlockedCountries != null) foreach (var cc in payload.BlockedCountries) _app.Backend.SetCountryBlocked(cc, true);
            if (payload.UrlFilterRules != null) foreach (var u in payload.UrlFilterRules) _app.Backend.UpsertUrlFilterRule(u);
            if (payload.Settings != null)
            {
                S.PricePerGb = payload.Settings.PricePerGb;
                S.CurrencySymbol = payload.Settings.CurrencySymbol;
                S.AntiBufferbloatEnabled = payload.Settings.AntiBufferbloatEnabled;
                S.SoundAlertsEnabled = payload.Settings.SoundAlertsEnabled;
                S.TaskbarPillEnabled = payload.Settings.TaskbarPillEnabled;
                S.BreathingGlassEnabled = payload.Settings.BreathingGlassEnabled;
                S.Commit();
            }
            MessageBox.Show("Zaxira muvaffaqiyatli tiklandi!", "NetMeter", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show("Parol noto'g'ri yoki fayl buzilgan:\n" + ex.Message, "NetMeter", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // #65 Ish stoli mini-vidjetlari
    private void OnToggleSpeedGadget(object sender, RoutedEventArgs e) => _app.ToggleDesktopGadget(DesktopGadgetKind.Speedometer);
    private void OnToggleShieldGadget(object sender, RoutedEventArgs e) => _app.ToggleDesktopGadget(DesktopGadgetKind.ShieldCounter);
    private void OnToggleTopAppsGadget(object sender, RoutedEventArgs e) => _app.ToggleDesktopGadget(DesktopGadgetKind.TopApps);

    // #66 Maxsus Mavzu Studiyasi (.nmtheme)
    private void OnApplyCustomTheme(object sender, RoutedEventArgs e)
    {
        S.CustomBgHex = CustomBgBox.Text.Trim();
        S.CustomCardHex = CustomCardBox.Text.Trim();
        S.CustomAccentHex = CustomAccentBox.Text.Trim();
        if (int.TryParse(CustomRadiusBox.Text, out int r)) S.CustomRadius = r;
        S.CustomThemeEnabled = true;
        S.Commit();
    }

    private void OnExportThemeFile(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "NetMeter Theme (*.nmtheme)|*.nmtheme", FileName = "my-theme.nmtheme" };
        if (dlg.ShowDialog() != true) return;
        string json = System.Text.Json.JsonSerializer.Serialize(new { Bg = S.CustomBgHex, Card = S.CustomCardHex, Accent = S.CustomAccentHex, Radius = S.CustomRadius });
        File.WriteAllText(dlg.FileName, json);
    }

    private void OnImportThemeFile(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "NetMeter Theme (*.nmtheme)|*.nmtheme" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(dlg.FileName));
            var r = doc.RootElement;
            if (r.TryGetProperty("Bg", out var bg)) S.CustomBgHex = bg.GetString() ?? S.CustomBgHex;
            if (r.TryGetProperty("Card", out var c)) S.CustomCardHex = c.GetString() ?? S.CustomCardHex;
            if (r.TryGetProperty("Accent", out var a)) S.CustomAccentHex = a.GetString() ?? S.CustomAccentHex;
            if (r.TryGetProperty("Radius", out var rad)) S.CustomRadius = rad.GetInt32();
            S.CustomThemeEnabled = true;
            S.Commit();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "NetMeter", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    // #69 Telegram / Discord Webhook saqlash va sinash
    private void OnSaveWebhook(object sender, RoutedEventArgs e)
    {
        S.TelegramBotToken = (TgTokenBox.Text ?? "").Trim();
        S.TelegramChatId = (TgChatBox.Text ?? "").Trim();
        S.WebhookUrl = (DiscordUrlBox.Text ?? "").Trim();
        S.Commit();
        WebhookStatusText.Text = "✓ Webhook sozlamalari saqlandi.";
    }

    private async void OnTestWebhook(object sender, RoutedEventArgs e)
    {
        OnSaveWebhook(sender, e);
        WebhookStatusText.Text = "Test xabar yuborilmoqda...";
        var res = await WebhookNotifierService.SendAsync(S, "Test", "NetMeter bildirishnoma aloqasi faol!", forceTest: true);
        WebhookStatusText.Text = res.Message;
    }
}

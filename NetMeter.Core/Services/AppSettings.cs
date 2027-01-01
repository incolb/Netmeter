using System.Globalization;
using System.IO;
using System.Text.Json;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Services;

public sealed class AppSettings
{
    // ---- Vidjet joylashuvi ----
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool DockToTaskbar { get; set; } = true;
    public PinMode Pin { get; set; } = Environment.OSVersion.Version.Build >= 22000 ? PinMode.Overlay : PinMode.Embedded;
    public int DockOffsetPx { get; set; } = 0;

    // ---- Vidjet ko'rinishi ----
    public SpeedUnit SpeedUnit { get; set; } = SpeedUnit.MBps;
    public string DownloadColor { get; set; } = "#38BDF8";
    public string UploadColor { get; set; } = "#FB923C";
    public string WidgetFontId { get; set; } = FontCatalog.DefaultWidgetId;
    public double WidgetFontSize { get; set; } = 12;
    public double WidgetOpacity { get; set; } = 1.0;
    public bool ShowGraph { get; set; } = true;

    // ---- Trafik indikatori ----
    public IndicatorLayout Layout { get; set; } = IndicatorLayout.Stacked;
    public WidgetStyle IndicatorStyle { get; set; } = WidgetStyle.Glass;
    public WidgetThemeMode WidgetTheme { get; set; } = WidgetThemeMode.FollowInterface;
    public double WidgetScale { get; set; } = 1.0;
    public bool WidgetSizeLocked { get; set; }
    public bool WidgetClickThroughHud { get; set; }
    public bool AutoFit { get; set; } = true;
    public bool GlowEnabled { get; set; }
    public double GlowIntensity { get; set; } = 0.5;
    public string GlowColor { get; set; } = "";

    public bool SmoothGraphs { get; set; } = true;
    public double GraphWidth { get; set; }
    public const double MinGraphWidth = 40, MaxGraphWidth = 1400;

    // ---- Ilovalar / saytlar ----
    public bool LoadSiteIcons { get; set; } = true;
    public bool UseIconService { get; set; } = true;

    // ---- Ping bo'limi ----
    public List<PingTile> PingTiles { get; set; } = PingTile.Defaults();

    // ---- Interfeys ----
    public StatsUnit StatsUnit { get; set; } = StatsUnit.MB;
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    public UiStyle Style { get; set; } = UiStyle.Windows11;
    public string UiFontId { get; set; } = FontCatalog.DefaultUiId;
    public AppLanguage Language { get; set; } = DetectLanguage();
    public bool Animations { get; set; } = true;
    public WindowBackdrop Backdrop { get; set; } = WindowBackdrop.Default;

    // ---- 2.0 Tarmoq, tarif, ogohlantirishlar va NetLimiter ----
    public AdapterFilterMode AdapterMode { get; set; } = AdapterFilterMode.AllPhysical;
    public string AdapterId { get; set; } = "";
    public bool CountLanTraffic { get; set; } = true;

    public bool DataPlanEnabled { get; set; }
    public long PlanLimitBytes { get; set; } = 100L * 1024 * 1024 * 1024;
    public int PlanBillingDay { get; set; } = 1;
    public int PlanWarnPercent { get; set; } = 80;

    public bool AlertsEnabled { get; set; } = true;
    public long AlertDailyLimitBytes { get; set; }
    public long AlertSpikeBytesPerMin { get; set; } = 200L * 1024 * 1024;
    public bool AlertOutage { get; set; } = true;
    public bool AlertNewApp { get; set; } = true;
    public bool AlertNewLanDevice { get; set; } = true;
    public string VpnBoundAppsCsv { get; set; } = "";
    public bool OnboardingCompleted { get; set; } = true;

    public string UptimeTarget { get; set; } = "1.1.1.1";

    public bool AskToConnect { get; set; }
    public bool KillSwitch { get; set; }
    public LimiterProfile ActiveProfile { get; set; } = LimiterProfile.Normal;
    public bool UseWinDivert { get; set; } = true;

    public string UpdateRepo { get; set; } = "incolb/Netmeter";
    public bool AutoCheckUpdates { get; set; } = true;

    // ---- 4.2 / 5.0 Kengaytirilgan tahlil, QoS, vizual va himoya sozlamalari ----
    public double PricePerGb { get; set; } = 0;
    public string CurrencySymbol { get; set; } = "UZS";
    public bool ParanoiaMode { get; set; }
    public bool AntiBufferbloatEnabled { get; set; }
    public double LinkCapacityDownMbps { get; set; } = 100;
    public double LinkCapacityUpMbps { get; set; } = 50;
    public bool TaskbarPillEnabled { get; set; }
    public bool BreathingGlassEnabled { get; set; } = true;
    public string HomeCardOrder { get; set; } = "Health,Modes,Speed,Tachometer,Stream,Insights,Vpn,Focus";
    public string HiddenHomeCards { get; set; } = "";
    public bool SoundAlertsEnabled { get; set; }
    public double IspPromisedDownMbps { get; set; } = 100;
    public double IspPromisedUpMbps { get; set; } = 50;
    public string IspName { get; set; } = "";

    // ---- 6.0 Oddiy / Advanced rejimi + 41..70 Pro sozlamalari ----
    public UiExperienceMode ExperienceMode { get; set; } = UiExperienceMode.Simple;
    public SpeedGaugeStyle GaugeStyle { get; set; } = SpeedGaugeStyle.CyberNeon;
    public bool IsAdvanced => ExperienceMode == UiExperienceMode.Advanced;

    public double SpeedAlarmHighMbps { get; set; } = 0;      // #46 (0 = o'chiq)
    public int SpeedAlarmZeroSec { get; set; } = 0;          // #46
    public bool GeoWhitelistMode { get; set; }               // #48
    public string GeoAllowedCountries { get; set; } = "UZ,DE,NL,US,GB,SG";
    public bool PublicWifiGuardEnabled { get; set; }         // #52
    public string TrustedWifiSsids { get; set; } = "";
    public bool AutoReconnectEnabled { get; set; }           // #58
    public bool AutoMonthlyReportEnabled { get; set; }       // #64
    public bool CustomThemeEnabled { get; set; }             // #66
    public string CustomBgHex { get; set; } = "#0D1117";
    public string CustomCardHex { get; set; } = "#161B22";
    public string CustomAccentHex { get; set; } = "#38BDF8";
    public int CustomRadius { get; set; } = 14;
    public bool GlobalHotkeysEnabled { get; set; } = true;   // #67
    public bool LiveTrayMeterEnabled { get; set; } = true;   // #68
    public bool WebhookEnabled { get; set; }                 // #69
    public string WebhookUrl { get; set; } = "";
    public string TelegramBotToken { get; set; } = "";
    public string TelegramChatId { get; set; } = "";
    public bool LanFleetEnabled { get; set; }                // #70
    public string LanFleetPeers { get; set; } = "";

    // ---- 7.0 / 7.1 Radial Wheel, Dynamic Island v2, DoH/DoT LAN DNS & Auto Fleet ----
    public bool DynamicIslandEnabled { get; set; } = false;
    public bool DynamicIslandAutoHideFullscreen { get; set; } = true;
    public int DynamicIslandMonitorIndex { get; set; } = 0;
    public bool RadialHotkeyEnabled { get; set; } = true;
    public string HudMetricsCsv { get; set; } = "Speed,Ping,Today";
    public string HudCorner { get; set; } = "TopRight";
    public string ActivePresetPack { get; set; } = "";
    public string LanDnsUpstreamMode { get; set; } = "UDP";
    public string LanDnsDohUrl { get; set; } = LanDnsServerService.DefaultDohUrl;
    public bool LanFleetAutoDiscovery { get; set; } = true;

    public const double MinFontSize = 8, MaxFontSize = 32;
    public const double MinScale = 0.5, MaxScale = 3.0;
    public const double MinOpacity = 0.4, MaxOpacity = 1.0;

    public event Action? Changed;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public bool WidgetIsNight => WidgetTheme switch
    {
        WidgetThemeMode.Day => false,
        WidgetThemeMode.Night => true,
        _ => Theme == AppTheme.Dark
    };

    private static AppLanguage DetectLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant() switch
        {
            "uz" => AppLanguage.Uz,
            "ru" => AppLanguage.Ru,
            _ => AppLanguage.En
        };

    /// <summary>PlanBillingDay asosida joriy hisob-kitob davri [From, To] ni qaytaradi.</summary>
    public (DateTime From, DateTime To) BillingPeriodRange(DateTime now)
    {
        int billDay = Math.Clamp(PlanBillingDay, 1, 31);
        DateTime today = now.Date;
        int dim = DateTime.DaysInMonth(today.Year, today.Month);
        int dayThisMonth = Math.Min(billDay, dim);

        DateTime start;
        if (today.Day >= dayThisMonth)
        {
            start = new DateTime(today.Year, today.Month, dayThisMonth);
        }
        else
        {
            var prev = today.AddMonths(-1);
            int pdim = DateTime.DaysInMonth(prev.Year, prev.Month);
            start = new DateTime(prev.Year, prev.Month, Math.Min(billDay, pdim));
        }

        var nextMonth = start.AddMonths(1);
        int ndim = DateTime.DaysInMonth(nextMonth.Year, nextMonth.Month);
        DateTime nextStart = new DateTime(nextMonth.Year, nextMonth.Month, Math.Min(billDay, ndim));
        return (start, nextStart.AddDays(-1));
    }

    public void Normalize()
    {
        WidgetFontSize = double.IsNaN(WidgetFontSize) ? 12 : Math.Clamp(WidgetFontSize, MinFontSize, MaxFontSize);
        WidgetOpacity = double.IsNaN(WidgetOpacity) ? 1.0 : Math.Clamp(WidgetOpacity, MinOpacity, MaxOpacity);
        if (!StyleCatalog.HexRx.IsMatch(DownloadColor ?? "")) DownloadColor = "#38BDF8";
        if (!StyleCatalog.HexRx.IsMatch(UploadColor ?? "")) UploadColor = "#FB923C";
        if (!FontCatalog.Exists(FontCatalog.Widget, WidgetFontId)) WidgetFontId = FontCatalog.DefaultWidgetId;
        if (!FontCatalog.Exists(FontCatalog.Interface, UiFontId)) UiFontId = FontCatalog.DefaultUiId;
        WidgetScale = double.IsNaN(WidgetScale) ? 1.0 : Math.Clamp(Math.Round(WidgetScale, 2), MinScale, MaxScale);
        GlowIntensity = double.IsNaN(GlowIntensity) ? 0.5 : Math.Clamp(GlowIntensity, 0, 1);
        if (!string.IsNullOrEmpty(GlowColor) && !StyleCatalog.HexRx.IsMatch(GlowColor)) GlowColor = "";
        if (!Enum.IsDefined(Layout)) Layout = IndicatorLayout.Stacked;
        if (!Enum.IsDefined(IndicatorStyle)) IndicatorStyle = WidgetStyle.Glass;
        if (!Enum.IsDefined(WidgetTheme)) WidgetTheme = WidgetThemeMode.FollowInterface;
        if (!Enum.IsDefined(SpeedUnit)) SpeedUnit = SpeedUnit.MBps;
        if (!Enum.IsDefined(StatsUnit)) StatsUnit = StatsUnit.MB;
        PingTiles = PingTile.Migrate(PingTiles);
        GraphWidth = double.IsNaN(GraphWidth) || GraphWidth <= 0 ? 0 : Math.Clamp(GraphWidth, MinGraphWidth, MaxGraphWidth);
        if (!Enum.IsDefined(Style)) Style = UiStyle.Windows11;
        if (!Enum.IsDefined(Language)) Language = AppLanguage.En;
        if (!Enum.IsDefined(Backdrop)) Backdrop = WindowBackdrop.Default;
        if (!Enum.IsDefined(AdapterMode)) AdapterMode = AdapterFilterMode.AllPhysical;
        if (!Enum.IsDefined(ActiveProfile)) ActiveProfile = LimiterProfile.Normal;

        AdapterId ??= "";
        PlanLimitBytes = Math.Max(0, PlanLimitBytes);
        PlanBillingDay = Math.Clamp(PlanBillingDay, 1, 31);
        PlanWarnPercent = Math.Clamp(PlanWarnPercent, 50, 99);
        AlertDailyLimitBytes = Math.Max(0, AlertDailyLimitBytes);
        if (string.IsNullOrWhiteSpace(UptimeTarget)) UptimeTarget = "1.1.1.1";
        if (string.IsNullOrWhiteSpace(UpdateRepo)) UpdateRepo = "incolb/Netmeter";
        PricePerGb = double.IsNaN(PricePerGb) ? 0 : Math.Max(0, PricePerGb);
        if (string.IsNullOrWhiteSpace(CurrencySymbol)) CurrencySymbol = "UZS";
        LinkCapacityDownMbps = double.IsNaN(LinkCapacityDownMbps) ? 100 : Math.Clamp(LinkCapacityDownMbps, 1, 10000);
        LinkCapacityUpMbps = double.IsNaN(LinkCapacityUpMbps) ? 50 : Math.Clamp(LinkCapacityUpMbps, 1, 10000);
        IspPromisedDownMbps = double.IsNaN(IspPromisedDownMbps) ? 100 : Math.Clamp(IspPromisedDownMbps, 1, 10000);
        IspPromisedUpMbps = double.IsNaN(IspPromisedUpMbps) ? 50 : Math.Clamp(IspPromisedUpMbps, 1, 10000);
        if (string.IsNullOrWhiteSpace(HomeCardOrder)) HomeCardOrder = "Health,Modes,Speed,Tachometer,Stream,Insights,Vpn,Focus";
        HiddenHomeCards ??= "";
        IspName ??= "";
        if (!Enum.IsDefined(ExperienceMode)) ExperienceMode = UiExperienceMode.Simple;
        if (!Enum.IsDefined(GaugeStyle)) GaugeStyle = SpeedGaugeStyle.CyberNeon;
        SpeedAlarmHighMbps = Math.Max(0, SpeedAlarmHighMbps);
        SpeedAlarmZeroSec = Math.Clamp(SpeedAlarmZeroSec, 0, 600);
        GeoAllowedCountries ??= "UZ,DE,NL,US,GB,SG";
        TrustedWifiSsids ??= "";
        CustomRadius = Math.Clamp(CustomRadius, 4, 24);
        if (!StyleCatalog.HexRx.IsMatch(CustomBgHex ?? "")) CustomBgHex = "#0D1117";
        if (!StyleCatalog.HexRx.IsMatch(CustomCardHex ?? "")) CustomCardHex = "#161B22";
        if (!StyleCatalog.HexRx.IsMatch(CustomAccentHex ?? "")) CustomAccentHex = "#38BDF8";
        WebhookUrl ??= "";
        TelegramBotToken ??= "";
        TelegramChatId ??= "";
        LanFleetPeers ??= "";
        VpnBoundAppsCsv ??= "";
        if (string.IsNullOrWhiteSpace(HudMetricsCsv)) HudMetricsCsv = "Speed,Ping,Today";
        if (string.IsNullOrWhiteSpace(HudCorner)) HudCorner = "TopRight";
        ActivePresetPack ??= "";
        if (LanDnsUpstreamMode is not ("UDP" or "DoH" or "DoT")) LanDnsUpstreamMode = "UDP";
        if (string.IsNullOrWhiteSpace(LanDnsDohUrl)) LanDnsDohUrl = LanDnsServerService.DefaultDohUrl;
        DynamicIslandMonitorIndex = Math.Clamp(DynamicIslandMonitorIndex, 0, 8);
    }

    public static AppSettings Load()
    {
        AppSettings s = new();
        bool existed = File.Exists(AppPaths.SettingsFile);
        try
        {
            if (existed)
                s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), JsonOptions) ?? new();
            else
                s.OnboardingCompleted = false; // Yangi kompyuterda ilk o'rnatish -> 3-qadamli tezkor usta ochiladi
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            s = new();
        }
        s.Normalize();
        return s;
    }

    public void Save()
    {
        try
        {
            AppPaths.EnsureProgramDataAcl(AppPaths.DataDir);
            string json = JsonSerializer.Serialize(this, JsonOptions);
            string tmp = $"{AppPaths.SettingsFile}.{Environment.ProcessId}.{Environment.TickCount64}.tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Commit()
    {
        Normalize();
        Save();
        Changed?.Invoke();
    }
}

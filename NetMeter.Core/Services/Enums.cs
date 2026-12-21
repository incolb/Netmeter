using System.Text.Json.Serialization;

namespace TrafficMonitor.Services;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SpeedUnit { BytesPerSec, KBps, MBps, GBps, Kbit, Mbit, Gbit }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StatsUnit { KB, MB, GB }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppTheme { Dark, Light }

/// <summary>Tartib Loc jadvalidagi massiv indekslariga mos: 0=Uz, 1=Ru, 2=En.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppLanguage { Uz = 0, Ru = 1, En = 2 }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UiStyle { Notion, Figma, Spotify, Windows11, Glass, LiquidGlass, Soft, Neumorphism, Monochrome, Retro, Aurora, Material }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PinMode { Embedded, Overlay }

/// <summary>Indikatorda yuklab olish/yuborish qanday joylashadi.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IndicatorLayout { Stacked, SideBySide, DownMain, UpMain, GraphOnly, Gauges }

/// <summary>Indikatorning kunduz/tun rejimi interfeysdan mustaqil tanlanishi mumkin.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WidgetThemeMode { FollowInterface, Day, Night }

/// <summary>Indikator uchun vizual uslublar (interfeys uslubidan alohida).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WidgetStyle { Glass, LiquidGlass, Solid, Transparent, Pill, Neon, Underline, Terminal, Soft, Neumorphism, Monochrome, Gradient, Outline }

/// <summary>NetLimiter tezlik chegarasi birliklari: kichik "b" = bit, katta "B" = bayt.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RateUnit { Kbit, KBps, Mbit, MBps, Gbit, GBps }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AdapterFilterMode { AllPhysical, SelectedOnly, AllIncludingVirtual }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LimiterProfile { Normal, Gaming, Work, Strict }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WindowBackdrop { Default, Mica, Acrylic }

/// <summary>Interfeys murakkablik darajasi: Oddiy (faqat asosiy trafik ko'rsatkichlari) vs Kengaytirilgan (barcha pro modullar).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UiExperienceMode { Simple, Advanced }

/// <summary>Tezlik testi spidometr vizual uslublar katalogi.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SpeedGaugeStyle { CyberNeon, SportCockpit, LiquidGlass, MinimalRing, DigitalMatrix }

public enum DashboardPage { Home, Stats, Apps, LiveTable, Live, Connections, Shield, Radar, Security, Speed, Doctor, Booster, Limiter, Settings }

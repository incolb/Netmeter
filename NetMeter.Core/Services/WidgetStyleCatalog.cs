namespace TrafficMonitor.Services;

/// <summary>Indikatorning tashqi ko'rinishi (fon, ramka, burchak, soya). Matn ranglari foydalanuvchi sozlamasidan olinadi.</summary>
public sealed record WidgetLook(
    string Bg1, string? Bg2, int Angle,
    string Border, double BorderThickness, bool BottomBorderOnly,
    double Radius, double PadX, double PadY,
    double ShadowBlur, double ShadowOpacity, string ShadowColor,
    bool GlowBorder)
{
    public bool HasGradient => Bg2 != null;
}

public static class WidgetStyleCatalog
{
    public static string DisplayName(WidgetStyle s) => s switch
    {
        WidgetStyle.Glass => "Glass",
        WidgetStyle.LiquidGlass => "Liquid Glass",
        WidgetStyle.Solid => "Solid",
        WidgetStyle.Transparent => "Transparent",
        WidgetStyle.Pill => "Pill",
        WidgetStyle.Neon => "Neon",
        WidgetStyle.Underline => "Underline",
        WidgetStyle.Terminal => "Terminal",
        WidgetStyle.Soft => "Soft",
        WidgetStyle.Neumorphism => "Neumorphism",
        WidgetStyle.Monochrome => "Monochrome",
        WidgetStyle.Gradient => "Gradient",
        _ => "Outline"
    };

    /// <summary>Taskbar rangi taxmini (shaffof uslublarda matn kontrastini hisoblash uchun).</summary>
    public static string Backdrop(bool night) => night ? "#202020" : "#F0F0F0";

    private static WidgetLook L(string bg1, string border, double bt, double radius, double px, double py,
        string? bg2 = null, int angle = 135, bool bottom = false, double blur = 0, double shadowOp = 0,
        string shadowColor = "#000000", bool glow = false) =>
        new(bg1, bg2, angle, border, bt, bottom, radius, px, py, blur, shadowOp, shadowColor, glow);

    public static WidgetLook Get(WidgetStyle style, bool night) => style switch
    {
        WidgetStyle.Glass => night
            ? L("#B01B2236", "#58FFFFFF", 1.25, 12, 9, 3, blur: 18, shadowOp: 0.40)
            : L("#C8FFFFFF", "#80FFFFFF", 1.25, 12, 9, 3, blur: 18, shadowOp: 0.20, shadowColor: "#4B5563"),
        WidgetStyle.LiquidGlass => night
            ? L("#B8121622", "#88FFFFFF", 1.4, 16, 11, 4, bg2: "#A0242B3D", angle: 135, blur: 20, shadowOp: 0.48, shadowColor: "#000000")
            : L("#D8F5F7FA", "#FFFFFFFF", 1.4, 16, 11, 4, bg2: "#C0D7DDE8", angle: 135, blur: 18, shadowOp: 0.22, shadowColor: "#545E70"),
        WidgetStyle.Solid => night
            ? L("#FF14171F", "#FF2A2F3A", 1, 6, 8, 3)
            : L("#FFF4F6FA", "#FFD5DAE3", 1, 6, 8, 3),
        WidgetStyle.Transparent => L("#00000000", "#00000000", 0, 0, 4, 0),
        WidgetStyle.Pill => night
            ? L("#FF1B1F2A", "#FF313847", 1, 22, 14, 3)
            : L("#FFFFFFFF", "#FFD8DDE6", 1, 22, 14, 3, blur: 8, shadowOp: 0.12),
        WidgetStyle.Neon => night
            ? L("#FF0A0C14", "#FF00E5FF", 1.5, 8, 9, 3, blur: 16, shadowOp: 0.7, shadowColor: "#00E5FF", glow: true)
            : L("#FFFFFFFF", "#FF7C3AED", 1.5, 8, 9, 3, blur: 14, shadowOp: 0.4, shadowColor: "#7C3AED", glow: true),
        WidgetStyle.Underline => night
            ? L("#00000000", "#FF38BDF8", 2, 0, 6, 2, bottom: true)
            : L("#00000000", "#FF2563EB", 2, 0, 6, 2, bottom: true),
        WidgetStyle.Terminal => night
            ? L("#FF050805", "#FF1F6F3A", 1, 2, 8, 3)
            : L("#FFF3FBF4", "#FF2E7D32", 1, 2, 8, 3),
        WidgetStyle.Soft => night
            ? L("#FF262B36", "#1AFFFFFF", 1, 14, 10, 4, blur: 14, shadowOp: 0.45)
            : L("#FFE6EBF2", "#FFFFFFFF", 1, 14, 10, 4, blur: 14, shadowOp: 0.22, shadowColor: "#A3B1C6"),
        WidgetStyle.Neumorphism => night
            ? L("#FF242933", "#FF384050", 1.5, 16, 12, 4, blur: 16, shadowOp: 0.55, shadowColor: "#12151B")
            : L("#FFE8EEF5", "#FFFFFFFF", 1.5, 16, 12, 4, blur: 16, shadowOp: 0.32, shadowColor: "#B5C2D4"),
        WidgetStyle.Monochrome => night
            ? L("#FF0C0C0E", "#FF27272A", 1, 8, 10, 3)
            : L("#FFFFFFFF", "#FFD4D4D8", 1, 8, 10, 3, blur: 8, shadowOp: 0.08, shadowColor: "#000000"),
        WidgetStyle.Gradient => night
            ? L("#F01E3A8A", "#1AFFFFFF", 1, 10, 9, 3, bg2: "#F06D28D9")
            : L("#F093C5FD", "#33FFFFFF", 1, 10, 9, 3, bg2: "#F0F9A8D4"),
        _ => night
            ? L("#00000000", "#99FFFFFF", 1, 8, 8, 3)
            : L("#00000000", "#99000000", 1, 8, 8, 3),
    };
}

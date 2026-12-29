using System.Globalization;

namespace TrafficMonitor.Services.Net;

/// <summary>
/// NetLimiter jonli grafiklari va qizil cheklov (limiter) gorizontal chizig'i uchun aniq masshtab va koordinata hisoblagichi.
/// </summary>
public static class LimiterGraphMath
{
    public const double DefaultMinScaleBps = 32 * 1024.0; // 32 KB/s

    /// <summary>
    /// Grafikning Y-o'qi maksimal qiymatini (bayt/soniya) hisoblaydi.
    /// Qizil cheklov chizig'i doim grafik ichida aniq ko'rinadigan balandlikda va real oqim bilan bir xil masshtabda turadi.
    /// </summary>
    public static double ComputeGraphScale(
        double seriesMaxBps,
        double primaryCapBps,
        double secondaryCapBps = 0,
        double minScaleBps = DefaultMinScaleBps)
    {
        double safeMin = minScaleBps > 1 ? minScaleBps : DefaultMinScaleBps;
        double dataCeil = Math.Max(0, seriesMaxBps) * 1.18;
        double maxCap = Math.Max(Math.Max(0, primaryCapBps), Math.Max(0, secondaryCapBps));
        // Cheklov chizig'idan tepada ~25-30% "taqiqlangan qizil hudud" ko'rinib turishi uchun 1.32x beramiz
        double capCeil = maxCap > 0 ? maxCap * 1.32 : 0;
        return Math.Max(safeMin, Math.Max(dataCeil, capCeil));
    }

    /// <summary>
    /// Bayt/soniya qiymatini [topPad .. bottomY] vertikal piksel koordinatasiga o'giradi (0 = pastki chegara, scaleMax = yuqori chegara).
    /// </summary>
    public static double ValueToY(double bps, double scaleMaxBps, double topPad, double bottomY)
    {
        if (bottomY <= topPad) return topPad;
        double safeScale = scaleMaxBps > 0 ? scaleMaxBps : DefaultMinScaleBps;
        double ratio = Math.Clamp(bps / safeScale, 0.0, 1.0);
        return bottomY - ratio * (bottomY - topPad);
    }

    /// <summary>
    /// Qizil cheklov chizig'i ustidagi ixcham yorliq matni (masalan: "≤ 1 MB/s" yoki "▲ ≤ 512 KB/s").
    /// </summary>
    public static string FormatCapTag(double downCapBps, double upCapBps)
    {
        if (downCapBps > 0)
            return "≤ " + CompactRate(downCapBps);
        if (upCapBps > 0)
            return "▲ ≤ " + CompactRate(upCapBps);
        return "";
    }

    public static string CompactRate(double bytesPerSec)
    {
        var (v, u) = RateUnits.Best(bytesPerSec);
        string num = v >= 100 ? v.ToString("0", CultureInfo.InvariantCulture)
                   : v >= 10 ? v.ToString("0.#", CultureInfo.InvariantCulture)
                   : v.ToString("0.##", CultureInfo.InvariantCulture);
        return $"{num} {RateUnits.Label(u)}";
    }
}

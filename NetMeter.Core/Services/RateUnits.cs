namespace TrafficMonitor.Services;

/// <summary>NetLimiter: foydalanuvchi kiritgan qiymat va birlikni baytlar/soniyaga (va teskarisiga) aylantiradi.</summary>
public static class RateUnits
{
    public static string Label(RateUnit u) => u switch
    {
        RateUnit.Kbit => "Kbit/s", RateUnit.KBps => "KB/s", RateUnit.Mbit => "Mbit/s",
        RateUnit.MBps => "MB/s", RateUnit.Gbit => "Gbit/s", _ => "GB/s"
    };

    /// <summary>Bit birliklari o'nlik (1000), bayt birliklari ikkilik (1024), Format.Speed bilan bir xil.</summary>
    public static double ToBytesPerSec(double value, RateUnit u) => u switch
    {
        RateUnit.Kbit => value * 1000.0 / 8.0,
        RateUnit.Mbit => value * 1_000_000.0 / 8.0,
        RateUnit.Gbit => value * 1_000_000_000.0 / 8.0,
        RateUnit.KBps => value * 1024.0,
        RateUnit.MBps => value * 1024.0 * 1024.0,
        _ => value * 1024.0 * 1024.0 * 1024.0
    };

    public static double FromBytesPerSec(double bps, RateUnit u) => bps / ToBytesPerSec(1, u);

    /// <summary>Saqlangan chegara (bayt/s) uchun o'qish oson birlik: qiymat 1 dan 1000 gacha bo'ladigan eng katta birlik.</summary>
    public static (double Value, RateUnit Unit) Best(double bytesPerSec)
    {
        RateUnit[] order = { RateUnit.GBps, RateUnit.MBps, RateUnit.KBps };
        foreach (var u in order)
        {
            double v = FromBytesPerSec(bytesPerSec, u);
            if (v >= 1) return (Math.Round(v, 2), u);
        }
        return (Math.Round(FromBytesPerSec(bytesPerSec, RateUnit.KBps), 3), RateUnit.KBps);
    }
}

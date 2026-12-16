namespace TrafficMonitor.Services;

/// <summary>Indikator grafigi: kenglikka qarab nechta soniya ko'rsatilishi (kengroq grafik = ko'proq vaqt, raqamlar o'lchami o'zgarmaydi).</summary>
public static class GraphMath
{
    public const int MinSamples = 60, MaxSamples = LiveHistory.Capacity;

    /// <summary>Soniyalik namunalar soni: taxminan har 1.1 DIP ga bitta, 60 dan 900 gacha (15 daqiqa).</summary>
    public static int CapacityFor(double widthDip) =>
        Math.Clamp((int)Math.Round(widthDip * 0.9), MinSamples, MaxSamples);

    /// <summary>Sichqoncha siljishidan yangi grafik kengligi (DIP): chegaralar ichida.</summary>
    public static double Resize(double startWidth, double deltaDip, double min, double max) =>
        Math.Clamp(startWidth + deltaDip, min, max);
}

namespace TrafficMonitor.Services;

/// <summary>
/// Spidometr shkalasi: raqamlar tezlik o'zgarganda "o'ynamaydi", faqat pog'ona (tier) almashganda o'zgaradi.
/// 1 Gbit/s gacha: 0 5 10 50 100 250 500 750 1000. Undan oshsa: 10 Gbit/s (hamma raqamlar 10 baravar), keyin 20, 40, 80 ...
/// </summary>
public static class GaugeScale
{
    /// <summary>Asosiy pog'onadagi belgilar (max ning ulushlari): 0, 5, 10, 50, 100, 250, 500, 750, 1000.</summary>
    private static readonly double[] BaseLabels = { 0, 5, 10, 50, 100, 250, 500, 750, 1000 };

    /// <summary>Shkala yuqori chegarasi, Mbit/s: 1000, 10000, 20000, 40000, ...</summary>
    public static double Tier(double mbps)
    {
        if (mbps <= 1000) return 1000;
        if (mbps <= 10000) return 10000;
        double t = 20000;
        while (mbps > t && t < 1e9) t *= 2;
        return t;
    }

    /// <summary>Pog'onaning belgilari, Mbit/s da (9 ta, yoy bo'ylab teng masofada).</summary>
    public static double[] Labels(double tier)
    {
        double k = tier / 1000.0;
        return BaseLabels.Select(v => v * k).ToArray();
    }

    /// <summary>Yoy bo'ylab joylashuv ulushi 0..1: belgilar orasida chiziqli (Speedtest uslubidagi notekis shkala).</summary>
    public static double Fraction(double mbps, double tier)
    {
        var labels = Labels(tier);
        if (mbps <= 0) return 0;
        if (mbps >= labels[^1]) return 1;
        for (int i = 1; i < labels.Length; i++)
        {
            if (mbps <= labels[i])
            {
                double seg = (mbps - labels[i - 1]) / (labels[i] - labels[i - 1]);
                return ((i - 1) + seg) / (labels.Length - 1);
            }
        }
        return 1;
    }

    /// <summary>10 Gbit/s dan boshlab raqamlar Gbit/s da ko'rsatiladi.</summary>
    public static bool UseGbit(double tier) => tier >= 10000;

    /// <summary>Belgi matni: Mbit/s yoki (katta pog'onalarda) Gbit/s.</summary>
    public static string LabelText(double mbps, double tier)
    {
        double v = UseGbit(tier) ? mbps / 1000.0 : mbps;
        return v >= 100 || Math.Abs(v - Math.Round(v)) < 1e-9
            ? Math.Round(v).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    }
}

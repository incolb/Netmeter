using System.Globalization;

namespace TrafficMonitor.Services;

public static class Format
{
    private const double KB = 1024.0;
    private const double MB = 1024.0 * 1024.0;
    private const double GB = 1024.0 * 1024.0 * 1024.0;

    /// <summary>Tezlik tanlangan birlikda (birlik avtomatik o'zgarmaydi).</summary>
    public static string Speed(double bytesPerSec, SpeedUnit unit)
    {
        double v;
        string label;
        int decimals;
        switch (unit)
        {
            case SpeedUnit.BytesPerSec: v = bytesPerSec; label = "B/s"; decimals = 0; break;
            case SpeedUnit.KBps: v = bytesPerSec / KB; label = "KB/s"; decimals = 1; break;
            case SpeedUnit.GBps: v = bytesPerSec / GB; label = "GB/s"; decimals = 3; break;
            case SpeedUnit.Kbit: v = bytesPerSec * 8.0 / 1000.0; label = "Kbit/s"; decimals = 0; break;
            case SpeedUnit.Mbit: v = bytesPerSec * 8.0 / 1_000_000.0; label = "Mbit/s"; decimals = 2; break;
            case SpeedUnit.Gbit: v = bytesPerSec * 8.0 / 1_000_000_000.0; label = "Gbit/s"; decimals = 3; break;
            default: v = bytesPerSec / MB; label = "MB/s"; decimals = 2; break;
        }
        return Number(v, decimals) + " " + label;
    }

    /// <summary>Hajm statistikasi uchun: MB (1 kasr) yoki GB (2 kasr).</summary>
    public static string Volume(long bytes, StatsUnit unit) => unit switch
    {
        StatsUnit.GB => Number(bytes / GB, 2) + " GB",
        StatsUnit.KB => Number(bytes / KB, 0) + " KB",
        _ => Number(bytes / MB, 1) + " MB"
    };

    /// <summary>Faqat qiymat (birliksiz) va birlik yorlig'i alohida: indikatorda katta raqam + kichik birlik uchun.</summary>
    public static (string Value, string Unit) SpeedParts(double bytesPerSec, SpeedUnit unit)
    {
        string s = Speed(bytesPerSec, unit);
        int i = s.LastIndexOf(' ');
        return (s.Substring(0, i), s.Substring(i + 1));
    }

    public static char DecimalSeparator { get; set; } = '.';

    /// <summary>Minglar orasida bo'sh joy, kasr ajratgich tilga qarab ('.' yoki ',').</summary>
    public static string Number(double value, int decimals)
    {
        string fmt = decimals == 0 ? "#,0" : "#,0." + new string('0', decimals);
        return value.ToString(fmt, CultureInfo.InvariantCulture)
                    .Replace(',', '\u00A0')
                    .Replace('.', DecimalSeparator);
    }
}

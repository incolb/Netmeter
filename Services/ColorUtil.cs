using System.Text.RegularExpressions;
using System.Windows.Media;

namespace TrafficMonitor.Services;

public static class ColorUtil
{
    private static readonly Regex HexRx = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        if (text is null || !HexRx.IsMatch(text)) return false;
        color = Color.FromRgb(
            Convert.ToByte(text.Substring(1, 2), 16),
            Convert.ToByte(text.Substring(3, 2), 16),
            Convert.ToByte(text.Substring(5, 2), 16));
        return true;
    }

    public static Color Parse(string? text, Color fallback) => TryParse(text, out var c) ? c : fallback;

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}

namespace TrafficMonitor.Services;

public enum TimerUnit { Minutes, Hours, Days }

/// <summary>NetLimiter "Apply timer": foydalanuvchi o'zi kiritgan muddatni daqiqaga aylantirish.</summary>
public static class TimerSpec
{
    public const int MaxMinutes = 60 * 24 * 365; // eng ko'pi bilan 1 yil

    public static bool TryMinutes(string text, TimerUnit unit, out int minutes)
    {
        minutes = 0;
        if (!double.TryParse(text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double v) || v <= 0) return false;
        double m = unit switch { TimerUnit.Hours => v * 60, TimerUnit.Days => v * 1440, _ => v };
        if (m < 1 || m > MaxMinutes) return false;
        minutes = (int)Math.Round(m);
        return true;
    }
}

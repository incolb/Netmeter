using System.Globalization;
using System.Windows;
using System.Windows.Data;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>Baytlar/soniya -> tanlangan tezlik birligida matn.</summary>
public sealed class SpeedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double bps ? (bps <= 0 ? "—" : Format.Speed(bps, ((App)Application.Current).Settings.SpeedUnit)) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Baytlar -> MB/GB (sozlamadagi birlikda) matn.</summary>
public sealed class VolumeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is long bytes ? Format.Volume(bytes, ((App)Application.Current).Settings.StatsUnit) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>true -> Visible, false -> Collapsed.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

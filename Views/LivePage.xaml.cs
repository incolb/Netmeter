using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>Jonli monitoring: oyna o'lchamiga qarab cho'ziladigan katta grafik, hozirgi, eng yuqori va o'rtacha tezlik.</summary>
public partial class LivePage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _minuteMode;          // false: soniyalik tarix (1/5/15 daqiqa), true: daqiqalik (30 daqiqa ... 24 soat)
    private int _window = 60;          // soniyalik rejimda soniyalar, daqiqalik rejimda daqiqalar soni
    private int _ticks;
    private int _minuteReloadBusy;

    public LivePage()
    {
        InitializeComponent();
        Range1.IsChecked = true;

        _timer.Tick += (_, _) =>
        {
            if (_app.IsRemoteBackend && _minuteMode && (++_ticks % 15 == 1))
                _ = ReloadMinutesAsync();
            Refresh();
        };
        Loaded += (_, _) =>
        {
            _app.Settings.Changed -= OnSettingsChanged;
            _app.Settings.Changed += OnSettingsChanged;
            ApplyColors();
            Refresh();
            _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _app.Settings.Changed -= OnSettingsChanged;
        };
    }

    private void OnSettingsChanged()
    {
        ApplyColors();
        Refresh();
    }

    private void ApplyColors()
    {
        var s = _app.Settings;
        var (downHex, upHex) = ThemeManager.EffectiveSpeedColors(s);
        Big.SetColors(
            ColorUtil.Parse(downHex, Color.FromRgb(0x38, 0xBD, 0xF8)),
            ColorUtil.Parse(upHex, Color.FromRgb(0xFB, 0x92, 0x3C)));
        Big.Formatter = v => Format.Speed(v, _app.Settings.SpeedUnit);
    }

    private void OnRangeChecked(object sender, RoutedEventArgs e)
    {
        var rb = sender as RadioButton;
        if (rb?.Tag is not string tag || tag.Length < 2) return;
        if (int.TryParse(tag.Substring(1), out int amount))
        {
            _minuteMode = tag[0] == 'm';
            _window = amount;
            if (_app.IsRemoteBackend && _minuteMode) _ = ReloadMinutesAsync();
            Refresh();
        }
    }

    private async Task ReloadMinutesAsync()
    {
        if (Interlocked.Exchange(ref _minuteReloadBusy, 1) != 0) return;
        try
        {
            await Task.Run(() => _app.Minutes.Load(DateTime.UtcNow)).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(Refresh);
        }
        catch { }
        finally { Volatile.Write(ref _minuteReloadBusy, 0); }
    }

    private string[] TimeLabels(int spanSeconds)
    {
        DateTime now = DateTime.Now;
        string fmt = spanSeconds <= 900 ? "HH:mm:ss" : "HH:mm";
        var labels = new string[5];
        for (int i = 0; i < labels.Length; i++)
            labels[i] = now.AddSeconds(-spanSeconds * (1 - i / 4.0)).ToString(fmt, CultureInfo.InvariantCulture);
        return labels;
    }

    private void Refresh()
    {
        var unit = _app.Settings.SpeedUnit;
        double[] down, up;
        int window;
        if (_minuteMode)
        {
            (down, up) = _app.Minutes.Last(_window, DateTime.UtcNow);
            window = _window;
            Big.XLabels = TimeLabels(_window * 60);
        }
        else
        {
            (down, up) = _app.History.Last(_window);
            window = _window;
            Big.XLabels = TimeLabels(_window);
        }
        Big.Smooth = _app.Settings.SmoothGraphs;
        Big.SetSeries(down, up, window);

        // "Hozir" doim oxirgi soniyalik o'lchov; eng yuqori va o'rtacha esa tanlangan oraliq bo'yicha
        var (nowDown, nowUp) = _app.History.Last(1);
        DownNow.Text = Format.Speed(nowDown.Length > 0 ? nowDown[0] : 0, unit);
        UpNow.Text = Format.Speed(nowUp.Length > 0 ? nowUp[0] : 0, unit);

        var (dPeak, dAvg) = _app.Minutes.Stats(down);
        var (uPeak, uAvg) = _app.Minutes.Stats(up);
        DownPeak.Text = Loc.T("live_peak") + ": " + Format.Speed(dPeak, unit);
        DownAvg.Text = Loc.T("live_avg") + ": " + Format.Speed(dAvg, unit);
        UpPeak.Text = Loc.T("live_peak") + ": " + Format.Speed(uPeak, unit);
        UpAvg.Text = Loc.T("live_avg") + ": " + Format.Speed(uAvg, unit);
    }
}

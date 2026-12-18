using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>Jonli monitoring: interaktiv crosshair/zoom grafik, pause/resume va seriya filtri.</summary>
public partial class LivePage : UserControl
{
    private readonly App _app = (App)Application.Current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Services.Net.TcpQualityService _tcpQual = new();
    private readonly Services.Net.MultiNicSampler _multiNic = new();
    private RadioButton[] _rangeButtons = Array.Empty<RadioButton>();
    private bool _minuteMode;
    private int _window = 60;
    private bool _paused;
    private int _ticks;
    private int _minuteReloadBusy;

    public LivePage()
    {
        InitializeComponent();
        _rangeButtons = new[] { Range1, Range5, Range15, Range30, Range1h, Range5h, Range12h, Range24h };
        Range1.IsChecked = true;
        Big.ZoomDelta += OnZoomDelta;

        _timer.Tick += (_, _) =>
        {
            if (_paused) return;
            if (_app.IsRemoteBackend && _minuteMode && (++_ticks % 15 == 1))
                _ = ReloadMinutesAsync();
            Refresh();
        };
        Loaded += (_, _) =>
        {
            _app.Settings.Changed -= OnSettingsChanged;
            _app.Settings.Changed += OnSettingsChanged;
            ApplyColors();
            ApplyModeUi();
            if (AlarmHighBox != null) AlarmHighBox.Text = _app.Settings.SpeedAlarmHighMbps.ToString("0.#", CultureInfo.InvariantCulture);
            if (AlarmZeroBox != null) AlarmZeroBox.Text = _app.Settings.SpeedAlarmZeroSec.ToString(CultureInfo.InvariantCulture);
            Refresh();
            _timer.Start();
        };
        Unloaded += (_, _) =>
        {
            _timer.Stop();
            _app.Settings.Changed -= OnSettingsChanged;
        };
    }

    private void OnZoomDelta(int delta)
    {
        int cur = Array.FindIndex(_rangeButtons, b => b.IsChecked == true);
        if (cur < 0) cur = 0;
        int next = Math.Clamp(cur + delta, 0, _rangeButtons.Length - 1);
        if (next != cur) _rangeButtons[next].IsChecked = true;
    }

    private void OnPauseClick(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        PauseBtn.Content = Loc.T(_paused ? "live_resume" : "live_pause");
        if (!_paused) Refresh();
    }

    private void OnToggleDownSeries(object sender, MouseButtonEventArgs e)
    {
        if (Big.ShowDown && !Big.ShowUp) { Big.ShowUp = true; }
        else Big.ShowDown = !Big.ShowDown;
        UpdateSeriesCardOpacity();
        Big.InvalidateVisual();
    }

    private void OnToggleUpSeries(object sender, MouseButtonEventArgs e)
    {
        if (Big.ShowUp && !Big.ShowDown) { Big.ShowDown = true; }
        else Big.ShowUp = !Big.ShowUp;
        UpdateSeriesCardOpacity();
        Big.InvalidateVisual();
    }

    private void UpdateSeriesCardOpacity()
    {
        DownCard.Opacity = Big.ShowDown ? 1.0 : 0.45;
        UpCard.Opacity = Big.ShowUp ? 1.0 : 0.45;
    }

    private void OnSettingsChanged()
    {
        ApplyColors();
        ApplyModeUi();
        Refresh();
    }

    private void ApplyModeUi()
    {
        bool adv = _app.Settings.IsAdvanced;
        var v = adv ? Visibility.Visible : Visibility.Collapsed;
        if (TachoPanel != null) TachoPanel.Visibility = v;
        if (SpectrumCard != null) SpectrumCard.Visibility = v;
        if (LiveProStrip != null) LiveProStrip.Visibility = v;
    }

    private void OnSaveSpeedAlarm(object sender, RoutedEventArgs e)
    {
        if (double.TryParse((AlarmHighBox.Text ?? "0").Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out double hi))
            _app.Settings.SpeedAlarmHighMbps = Math.Max(0, hi);
        if (int.TryParse(AlarmZeroBox.Text ?? "0", out int z))
            _app.Settings.SpeedAlarmZeroSec = Math.Max(0, z);
        _app.Settings.Commit();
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
            Big.SpanSeconds = _window * 60;
            Big.XLabels = TimeLabels(_window * 60);
        }
        else
        {
            (down, up) = _app.History.Last(_window);
            window = _window;
            Big.SpanSeconds = _window;
            Big.XLabels = TimeLabels(_window);
        }
        Big.Smooth = _app.Settings.SmoothGraphs;
        Big.SetSeries(down, up, window);

        var (nowDown, nowUp) = _app.History.Last(1);
        double nd = nowDown.Length > 0 ? nowDown[0] : 0;
        double nu = nowUp.Length > 0 ? nowUp[0] : 0;
        DownNow.Text = Format.Speed(nd, unit);
        UpNow.Text = Format.Speed(nu, unit);
        TachoGauge.Update(nd + nu, unit, _app.Settings.LinkCapacityDownMbps);
        Spectrum.Push(nd, nu);

        if (_app.Settings.IsAdvanced)
        {
            // #56 Multi-NIC Dual View
            var nics = _multiNic.Sample();
            MultiNicText.Text = nics.Count > 0
                ? string.Join("  |  ", nics.Take(3).Select(n => $"{n.Kind} ({n.Ip}): ↓{Format.Speed(n.DownBps, unit)} ↑{Format.Speed(n.UpBps, unit)}"))
                : "Faol adapter topilmadi";

            // #43 TCP Retransmission & Handshake (har 5 soniyada)
            if (++_ticks % 5 == 1)
            {
                _ = Task.Run(async () =>
                {
                    var q = await _tcpQual.SampleAsync();
                    await Dispatcher.InvokeAsync(() =>
                    {
                        TcpQualityText.Text = $"Retransmit: {q.RetransmitPct:0.##}%  ·  SYN: {q.HandshakeMs:0.#} ms";
                        TcpVerdictText.Text = q.Verdict;
                    });
                });
            }
        }

        var (dPeak, dAvg) = _app.Minutes.Stats(down);
        var (uPeak, uAvg) = _app.Minutes.Stats(up);
        DownPeak.Text = Loc.T("live_peak") + ": " + Format.Speed(dPeak, unit);
        DownAvg.Text = Loc.T("live_avg") + ": " + Format.Speed(dAvg, unit);
        UpPeak.Text = Loc.T("live_peak") + ": " + Format.Speed(uPeak, unit);
        UpAvg.Text = Loc.T("live_avg") + ": " + Format.Speed(uAvg, unit);
    }
}

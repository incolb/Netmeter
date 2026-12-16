using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>
/// 6-skreenshot uslubidagi dumaloq katakli oylik issiqlik xaritasi (Calendar Heatmap).
/// Har bir sana sarflangan trafik hajmiga qarab ranglanadi; bosilganda o'sha kunning 24 soatlik tafsiloti ochiladi.
/// </summary>
public sealed class CalendarHeatmapControl : Border
{
    private readonly TextBlock _monthTitle = new() { FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly UniformGrid _grid = new() { Columns = 7 };
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime _selected = DateTime.Today;
    private Dictionary<DateTime, long> _totals = new();
    private StatsUnit _unit = StatsUnit.MB;

    public event Action<DateTime>? DaySelected;

    public DateTime SelectedDay => _selected;

    public CalendarHeatmapControl()
    {
        var prevBtn = new Button { Content = "‹", Padding = new Thickness(10, 3, 10, 3), Cursor = Cursors.Hand };
        var nextBtn = new Button { Content = "›", Padding = new Thickness(10, 3, 10, 3), Cursor = Cursors.Hand };
        prevBtn.SetResourceReference(StyleProperty, "PillButton");
        nextBtn.SetResourceReference(StyleProperty, "PillButton");
        prevBtn.Click += (_, _) => { _month = _month.AddMonths(-1); Rebuild(); };
        nextBtn.Click += (_, _) => { _month = _month.AddMonths(1); Rebuild(); };

        _monthTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var nav = new StackPanel { Orientation = Orientation.Horizontal };
        nav.Children.Add(prevBtn);
        nav.Children.Add(new Border { Width = 6 });
        nav.Children.Add(nextBtn);
        DockPanel.SetDock(nav, Dock.Right);
        header.Children.Add(nav);
        header.Children.Add(_monthTitle);

        var root = new StackPanel();
        root.Children.Add(header);
        root.Children.Add(_grid);
        Child = root;
    }

    public void SetData(Dictionary<DateTime, long> dailyTotals, StatsUnit unit, DateTime? selected = null)
    {
        _totals = dailyTotals;
        _unit = unit;
        if (selected.HasValue)
        {
            _selected = selected.Value.Date;
            _month = new DateTime(_selected.Year, _selected.Month, 1);
        }
        Rebuild();
    }

    private void Rebuild()
    {
        _monthTitle.Text = $"{Loc.Month(_month.Month)} {_month.Year}";
        _grid.Children.Clear();

        Brush accent = TryFindResource("Accent") as Brush ?? Brushes.DeepSkyBlue;
        Brush accentText = TryFindResource("AccentText") as Brush ?? Brushes.White;
        Brush segBg = TryFindResource("SegBg") as Brush ?? Brushes.Gray;
        Brush text1 = TryFindResource("TextPrimary") as Brush ?? Brushes.White;
        Brush text2 = TryFindResource("TextSecondary") as Brush ?? Brushes.Gray;
        Color ac = accent is SolidColorBrush sb ? sb.Color : Colors.DeepSkyBlue;

        // Dushanbadan Yakshanbagacha qisqa nomlar
        DayOfWeek[] order = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];
        foreach (var dow in order)
        {
            string w = Loc.Weekday(dow);
            string shortW = w.Length >= 2 ? w[..2] : w;
            _grid.Children.Add(new TextBlock
            {
                Text = shortW,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = text2,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            });
        }

        int offset = ((int)_month.DayOfWeek + 6) % 7;
        int dim = DateTime.DaysInMonth(_month.Year, _month.Month);

        long maxVal = 1;
        for (int d = 1; d <= dim; d++)
            if (_totals.TryGetValue(_month.AddDays(d - 1), out long v) && v > maxVal) maxVal = v;

        for (int i = 0; i < offset; i++)
            _grid.Children.Add(new Border());

        for (int d = 1; d <= dim; d++)
        {
            DateTime dt = _month.AddDays(d - 1);
            _totals.TryGetValue(dt, out long bytes);
            double ratio = bytes > 0 ? Math.Clamp((double)bytes / maxVal, 0.16, 1.0) : 0;
            bool isSel = dt == _selected;

            Brush bg = isSel
                ? accent
                : bytes > 0
                    ? Frozen(Color.FromArgb((byte)(42 + ratio * 150), ac.R, ac.G, ac.B))
                    : segBg;

            var cell = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Margin = new Thickness(2),
                Background = bg,
                BorderBrush = isSel ? text1 : Brushes.Transparent,
                BorderThickness = new Thickness(isSel ? 1.5 : 0),
                Cursor = Cursors.Hand,
                ToolTip = $"{dt:dd.MM.yyyy}: {Format.Volume(bytes, _unit)}",
                Child = new TextBlock
                {
                    Text = d.ToString("00", CultureInfo.InvariantCulture),
                    FontSize = 11,
                    FontWeight = isSel || bytes > 0 ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = isSel ? accentText : text1,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            DateTime captured = dt;
            cell.MouseLeftButtonDown += (_, _) =>
            {
                _selected = captured;
                Rebuild();
                DaySelected?.Invoke(captured);
            };
            _grid.Children.Add(cell);
        }
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

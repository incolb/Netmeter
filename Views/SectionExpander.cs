using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>
/// Sozlamalar bo'limi: ixcham sarlavha (ikonka + nom + strelka). Ustiga bosilganda mazmuni silliq ochiladi/yopiladi.
/// Animatsiya o'chirilgan bo'lsa, bir zumda almashadi.
/// </summary>
[ContentProperty(nameof(Body))]
public sealed class SectionExpander : Border
{
    private readonly Border _host = new() { ClipToBounds = true, Height = 0, Visibility = Visibility.Collapsed };
    private readonly Border _bodyHolder = new() { Padding = new Thickness(20, 2, 20, 20) };
    private readonly TextBlock _title = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _chevron = new() { Text = "\uE70D", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly RotateTransform _rot = new(0);
    private string _headerKey = "";
    private bool _expanded;

    /// <summary>Bo'lim ochilganda (boshqa bo'limlar yopilishi uchun).</summary>
    public event Action<SectionExpander>? Opened;

    public SectionExpander()
    {
        Style = (Style)Application.Current.FindResource("CardPanel");
        Padding = new Thickness(0);
        Margin = new Thickness(0, 0, 0, 12);

        var icon = new TextBlock { FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _iconBlock = icon;

        _chevron.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        _chevron.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        _chevron.RenderTransform = _rot;

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_chevron, Dock.Right);
        row.Children.Add(_chevron);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(icon);
        left.Children.Add(_title);
        row.Children.Add(left);

        var header = new Button { Style = (Style)Application.Current.FindResource("SectionHeader"), Content = row };
        header.Click += (_, _) => IsExpanded = !IsExpanded;

        _host.Child = _bodyHolder;
        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(_host);
        Child = stack;

        Loc.Instance.PropertyChanged += OnLocChanged;
        Unloaded += (_, _) => Loc.Instance.PropertyChanged -= OnLocChanged;
        Loaded += (_, _) => { Loc.Instance.PropertyChanged -= OnLocChanged; Loc.Instance.PropertyChanged += OnLocChanged; UpdateTitle(); };
    }

    private readonly TextBlock _iconBlock;

    /// <summary>Segoe MDL2/Fluent ikonka belgisi (masalan "\uE771").</summary>
    public string Glyph { get => _iconBlock.Text; set => _iconBlock.Text = value; }

    /// <summary>Loc kaliti: til o'zgarsa, sarlavha avtomatik yangilanadi.</summary>
    public string HeaderKey
    {
        get => _headerKey;
        set { _headerKey = value; UpdateTitle(); }
    }

    public UIElement? Body
    {
        get => _bodyHolder.Child;
        set => _bodyHolder.Child = value;
    }

    private void OnLocChanged(object? sender, PropertyChangedEventArgs e) => UpdateTitle();

    private void UpdateTitle() => _title.Text = _headerKey.Length > 0 ? Loc.T(_headerKey) : "";

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            Animate(value);
            if (value) Opened?.Invoke(this);
        }
    }

    private void Animate(bool open)
    {
        if (!Motion.Enabled)
        {
            _host.BeginAnimation(HeightProperty, null);
            _host.Height = open ? double.NaN : 0;
            _host.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _rot.Angle = open ? 180 : 0;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(open ? 180 : 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });

        if (open)
        {
            _host.Visibility = Visibility.Visible;
            double width = ActualWidth > 0 ? ActualWidth : 600;
            _bodyHolder.Measure(new Size(width, double.PositiveInfinity));
            double target = _bodyHolder.DesiredSize.Height;
            var anim = new DoubleAnimation(0, target, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease };
            anim.Completed += (_, _) =>
            {
                if (!_expanded) return;
                _host.BeginAnimation(HeightProperty, null);
                _host.Height = double.NaN; // mazmun o'zgarsa (masalan, yangi qatorlar) balandlik o'zi moslashsin
            };
            _host.BeginAnimation(HeightProperty, anim);
            Motion.Fade(_bodyHolder, 0, 1, 260);
        }
        else
        {
            double from = _host.ActualHeight;
            _host.BeginAnimation(HeightProperty, null);
            _host.Height = from;
            var anim = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
            anim.Completed += (_, _) =>
            {
                if (_expanded) return;
                _host.Visibility = Visibility.Collapsed;
            };
            _host.BeginAnimation(HeightProperty, anim);
        }
    }
}

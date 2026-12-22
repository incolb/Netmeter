using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace TrafficMonitor.Views;

/// <summary>
/// Aniq ko'rinadigan, ham bosiladigan ham sichqoncha tutilganda ochiladigan "i" tushuntirish nishonchasi:
/// tarmoqqa oid barcha murakkab terminlarni sodda va tushunarli tilda izohlaydi.
/// </summary>
public sealed class InfoTip : Border
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(InfoTip), new PropertyMetadata("", OnTipChanged));

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(InfoTip), new PropertyMetadata("", OnTipChanged));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    private readonly TextBlock _glyph;
    private Popup? _clickPopup;

    public InfoTip()
    {
        Width = 20;
        Height = 20;
        CornerRadius = new CornerRadius(10);
        BorderThickness = new Thickness(1.2);
        Margin = new Thickness(6, 0, 2, 0);
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
        Cursor = Cursors.Hand;

        Background = new SolidColorBrush(Color.FromArgb(34, 56, 189, 248));
        BorderBrush = new SolidColorBrush(Color.FromArgb(145, 56, 189, 248));

        _glyph = new TextBlock
        {
            Text = "i",
            FontSize = 11.5,
            FontWeight = FontWeights.ExtraBold,
            FontStyle = FontStyles.Italic,
            Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Child = _glyph;

        ToolTipService.SetInitialShowDelay(this, 40);
        ToolTipService.SetShowDuration(this, 30000);
        ToolTipService.SetBetweenShowDelay(this, 80);

        MouseEnter += (_, _) =>
        {
            Background = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
            _glyph.Foreground = Brushes.White;
        };
        MouseLeave += (_, _) =>
        {
            Background = new SolidColorBrush(Color.FromArgb(34, 56, 189, 248));
            BorderBrush = new SolidColorBrush(Color.FromArgb(145, 56, 189, 248));
            _glyph.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
        };
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ToggleClickPopup();
        };
    }

    private static void OnTipChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is InfoTip tip) tip.RebuildToolTip();
    }

    private UIElement BuildContent()
    {
        var panel = new StackPanel { MaxWidth = 340 };
        if (!string.IsNullOrWhiteSpace(Title))
        {
            var hdr = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            hdr.Children.Add(new TextBlock
            {
                Text = "ⓘ ",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8))
            });
            var t = new TextBlock
            {
                Text = Title,
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            hdr.Children.Add(t);
            panel.Children.Add(hdr);
        }
        var body = new TextBlock
        {
            Text = Text,
            FontSize = 11.8,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18
        };
        body.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        panel.Children.Add(body);
        return panel;
    }

    private void RebuildToolTip()
    {
        ToolTip = new ToolTip { Content = BuildContent() };
    }

    private void ToggleClickPopup()
    {
        if (_clickPopup != null && _clickPopup.IsOpen)
        {
            _clickPopup.IsOpen = false;
            return;
        }
        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 11, 14, 11),
            BorderThickness = new Thickness(1.2),
            Child = BuildContent()
        };
        border.SetResourceReference(Border.BackgroundProperty, "PopupBg");
        border.BorderBrush = new SolidColorBrush(Color.FromArgb(170, 56, 189, 248));

        _clickPopup = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.Bottom,
            AllowsTransparency = true,
            StaysOpen = false,
            VerticalOffset = 6,
            Child = border,
            IsOpen = true
        };
    }
}

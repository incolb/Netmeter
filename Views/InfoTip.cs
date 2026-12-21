using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TrafficMonitor.Views;

/// <summary>
/// Ixcham "i" tushuntirish nishonchasi: tarmoqqa oid murakkab terminlar yoniga qo'yiladi.
/// Sichqoncha olib kelinganda yoki bosilganda sodda tilda batafsil izoh chiqaradi.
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

    public InfoTip()
    {
        Width = 17;
        Height = 17;
        CornerRadius = new CornerRadius(9);
        BorderThickness = new Thickness(1);
        Margin = new Thickness(5, 0, 0, 0);
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
        Cursor = Cursors.Help;

        SetResourceReference(BackgroundProperty, "SegBg");
        SetResourceReference(BorderBrushProperty, "CardBorder");

        _glyph = new TextBlock
        {
            Text = "i",
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            FontStyle = FontStyles.Italic,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        Child = _glyph;

        ToolTipService.SetInitialShowDelay(this, 60);
        ToolTipService.SetShowDuration(this, 25000);
        ToolTipService.SetBetweenShowDelay(this, 100);

        MouseEnter += (_, _) =>
        {
            SetResourceReference(BorderBrushProperty, "Accent");
            _glyph.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        };
        MouseLeave += (_, _) =>
        {
            SetResourceReference(BorderBrushProperty, "CardBorder");
            _glyph.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        };
    }

    private static void OnTipChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is InfoTip tip) tip.RebuildToolTip();
    }

    private void RebuildToolTip()
    {
        var panel = new StackPanel { MaxWidth = 320 };
        if (!string.IsNullOrWhiteSpace(Title))
        {
            var t = new TextBlock
            {
                Text = Title,
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 0, 4),
                TextWrapping = TextWrapping.Wrap
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            panel.Children.Add(t);
        }
        var body = new TextBlock
        {
            Text = Text,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17
        };
        body.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        panel.Children.Add(body);

        ToolTip = new ToolTip { Content = panel };
    }
}

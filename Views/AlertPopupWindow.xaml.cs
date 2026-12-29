using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>
/// Ekran pastki-o'ng burchagida chiquvchi interaktiv bildirishnoma:
/// - Ask-to-Connect ruxsat so'rovi (Ruxsat berish / 1 marta / Bloklash)
/// - Traffic Spike ogohlantirishi (1 MB/s cheklash / Bloklash / Yopish)
/// </summary>
public partial class AlertPopupWindow : Window
{
    private readonly DispatcherTimer _autoClose = new() { Interval = TimeSpan.FromSeconds(18) };

    public AlertPopupWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PositionBottomRight();
        _autoClose.Tick += (_, _) => { _autoClose.Stop(); Close(); };
    }

    private void PositionBottomRight()
    {
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - ActualWidth - 12;
        Top = wa.Bottom - ActualHeight - 12;
        Motion.Fade(this, 0, 1, 220);
    }

    public static void ShowAsk(AskPendingItem item, Action<bool, bool> onResolve)
    {
        var w = new AlertPopupWindow();
        w.GlyphText.Text = "\uE72E";
        w.TitleText.Text = Loc.T("ask_title");
        w.AppNameText.Text = item.App;
        w.DetailText.Text = item.RemotePort > 0 ? $"{item.RemoteIp}:{item.RemotePort}" : item.RemoteIp;

        w.AddBtn(Loc.T("ask_allow"), "PillButton", () => { onResolve(true, true); w.Close(); });
        w.AddBtn(Loc.T("ask_once"), "PillButton", () => { onResolve(true, false); w.Close(); });
        w.AddBtn(Loc.T("ask_block"), "DangerPillButton", () => { onResolve(false, true); w.Close(); });
        w.Show();
    }

    public static void ShowSpike(AlertItem alert, Action onLimit1Mb, Action onBlock, Action onDismiss)
    {
        var w = new AlertPopupWindow();
        w.GlyphText.Text = "\uE7BA";
        w.GlyphText.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0x92, 0x3C));
        w.TitleText.Text = Loc.T("spike_title");
        w.AppNameText.Text = alert.Title;
        w.DetailText.Text = alert.Message;

        w.AddBtn(Loc.T("spike_limit"), "PillButton", () => { onLimit1Mb(); w.Close(); });
        w.AddBtn(Loc.T("ask_block"), "DangerPillButton", () => { onBlock(); w.Close(); });
        w.AddBtn(Loc.T("spike_dismiss"), "PillButton", () => { onDismiss(); w.Close(); });
        w._autoClose.Start();
        w.Show();
    }

    public static void ShowNewApp(AlertItem alert, Action onAllow, Action onLimit1Mb, Action onBlock)
    {
        var w = new AlertPopupWindow();
        w.GlyphText.Text = "\uE71D";
        w.GlyphText.Foreground = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
        w.TitleText.Text = "🆕 Yangi ilova tarmoqqa chiqdi";
        w.AppNameText.Text = alert.Title;
        w.DetailText.Text = alert.Message;

        w.AddBtn("✓ Ruxsat", "PillButton", () => { onAllow(); w.Close(); });
        w.AddBtn("1 MB/s", "PillButton", () => { onLimit1Mb(); w.Close(); });
        w.AddBtn("⛔ Bloklash", "DangerPillButton", () => { onBlock(); w.Close(); });
        w._autoClose.Start();
        w.Show();
    }

    public static void ShowLanStranger(AlertItem alert, Action onOpenRadar, Action onDismiss)
    {
        var w = new AlertPopupWindow();
        w.GlyphText.Text = "\uE704";
        w.GlyphText.Foreground = new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E));
        w.TitleText.Text = "📡 Wi-Fi tarmog'ida yangi qurilma!";
        w.AppNameText.Text = alert.Title;
        w.DetailText.Text = alert.Message;

        w.AddBtn("LAN Radarda ko'rish", "PillButton", () => { onOpenRadar(); w.Close(); });
        w.AddBtn("Yopish", "PillButton", () => { onDismiss(); w.Close(); });
        w._autoClose.Start();
        w.Show();
    }

    private void AddBtn(string text, string styleKey, Action onClick)
    {
        var b = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource(styleKey),
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 8, 6)
        };
        b.Click += (_, _) => { _autoClose.Stop(); onClick(); };
        ActionsPanel.Children.Add(b);
    }

    private void OnDismissClick(object sender, RoutedEventArgs e)
    {
        _autoClose.Stop();
        Close();
    }
}

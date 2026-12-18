using System.Windows;
using System.Windows.Controls;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>Ping katagining nomi va manzilini tahrirlash oynasi.</summary>
public sealed class PromptWindow : Window
{
    private readonly TextBox _name = new() { MaxLength = 40 };
    private readonly TextBox _host = new() { MaxLength = 253 };
    private readonly TextBlock _error = new() { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };

    public string ResultName { get; private set; } = "";
    public string ResultHost { get; private set; } = "";

    public PromptWindow(string title, string name, string host)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(ForegroundProperty, "TextPrimary");
        SetResourceReference(FontFamilyProperty, "UiFontFamily");

        _name.Text = name;
        _host.Text = host;
        _error.Foreground = System.Windows.Media.Brushes.IndianRed;

        var pill = (Style)FindResource("PillButton");
        var ok = new Button { Content = Loc.T("dlg_ok"), Style = pill, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Loc.T("dlg_cancel"), Style = pill, IsCancel = true };
        ok.Click += (_, _) => Accept();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var label = (Style)FindResource("Label");
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = Loc.T("tile_name"), Style = label });
        panel.Children.Add(_name);
        panel.Children.Add(new TextBlock { Text = Loc.T("tile_host"), Style = label, Margin = new Thickness(0, 14, 0, 0) });
        panel.Children.Add(_host);
        panel.Children.Add(_error);
        panel.Children.Add(buttons);
        Content = panel;

        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this, ((App)Application.Current).Settings.Theme);
        Loaded += (_, _) => { _host.Focus(); _host.SelectAll(); };
    }

    private void Accept()
    {
        string host = PingTile.CleanHost(_host.Text);
        string name = _name.Text.Trim();
        if (!PingTile.IsValidHost(host))
        {
            _error.Text = Loc.T("tile_invalid");
            return;
        }
        ResultName = name.Length > 0 ? name : host;
        ResultHost = host;
        DialogResult = true;
    }

    /// <summary>Sodda bir qatorli matn yoki parol so'rash oynasi.</summary>
    public static string? Ask(Window? owner, string title, string prompt, bool isPassword = false)
    {
        var dlg = new Window
        {
            Title = title,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ShowInTaskbar = false
        };
        dlg.SetResourceReference(BackgroundProperty, "Bg");
        dlg.SetResourceReference(ForegroundProperty, "TextPrimary");
        dlg.SetResourceReference(FontFamilyProperty, "UiFontFamily");
        dlg.SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(dlg, ((App)Application.Current).Settings.Theme);

        PasswordBox? pwdBox = isPassword ? new PasswordBox { Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 8, 0, 14) } : null;
        TextBox? txtBox = isPassword ? null : new TextBox { Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 8, 0, 14) };
        var pill = (Style)dlg.FindResource("PillButton");
        var ok = new Button { Content = Loc.T("dlg_ok"), Style = pill, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Loc.T("dlg_cancel"), Style = pill, IsCancel = true };
        string? res = null;
        ok.Click += (_, _) => { res = isPassword ? pwdBox!.Password : txtBox!.Text; dlg.DialogResult = true; };

        var sp = new StackPanel { Margin = new Thickness(20) };
        sp.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        sp.Children.Add((UIElement?)pwdBox ?? txtBox!);
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);
        sp.Children.Add(btns);
        dlg.Content = sp;
        dlg.Loaded += (_, _) => { if (isPassword) pwdBox!.Focus(); else txtBox!.Focus(); };
        return dlg.ShowDialog() == true ? res : null;
    }
}

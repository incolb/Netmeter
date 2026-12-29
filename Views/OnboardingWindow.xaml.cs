using System.Windows;
using TrafficMonitor.Services;
using TrafficMonitor.Services.Net;

namespace TrafficMonitor.Views;

/// <summary>Yangi kompyuterda ilk bor ishga tushganda 10 soniyalik 3 qadamli sozlash ustasi.</summary>
public partial class OnboardingWindow : Window
{
    private readonly App _app = (App)Application.Current;
    private int _step = 1;

    public OnboardingWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this, _app.Settings.Theme);
        PreselectCurrent();
        RenderStep();
    }

    private void PreselectCurrent()
    {
        var s = _app.Settings;
        LangUz.IsChecked = s.Language == AppLanguage.Uz;
        LangRu.IsChecked = s.Language == AppLanguage.Ru;
        LangEn.IsChecked = s.Language == AppLanguage.En;
        ModeSimple.IsChecked = !s.IsAdvanced;
        ModeAdv.IsChecked = s.IsAdvanced;
        ThemeDark.IsChecked = s.Theme == AppTheme.Dark;
        ThemeLight.IsChecked = s.Theme == AppTheme.Light;
        StyleMono.IsChecked = s.Style == UiStyle.Monochrome;
        StyleLiquid.IsChecked = s.Style == UiStyle.LiquidGlass;
        StyleWin11.IsChecked = s.Style == UiStyle.Windows11;
        StyleNeu.IsChecked = s.Style == UiStyle.Neumorphism;
    }

    private void RenderStep()
    {
        StepBadge.Text = $"{_step} / 3";
        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        BackBtn.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Content = _step == 3 ? "✓ Tayyor — Boshlash" : "Keyingi →";
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_step > 1) { _step--; RenderStep(); }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_step < 3)
        {
            _step++;
            RenderStep();
            return;
        }
        ApplyAndClose();
    }

    private void OnSkipClick(object sender, RoutedEventArgs e)
    {
        _app.Settings.OnboardingCompleted = true;
        _app.Settings.Commit();
        Close();
    }

    private void ApplyAndClose()
    {
        var s = _app.Settings;
        s.Language = LangRu.IsChecked == true ? AppLanguage.Ru : LangEn.IsChecked == true ? AppLanguage.En : AppLanguage.Uz;
        s.ExperienceMode = ModeAdv.IsChecked == true ? UiExperienceMode.Advanced : UiExperienceMode.Simple;
        s.Theme = ThemeLight.IsChecked == true ? AppTheme.Light : AppTheme.Dark;
        s.Style = StyleLiquid.IsChecked == true ? UiStyle.LiquidGlass
                : StyleWin11.IsChecked == true ? UiStyle.Windows11
                : StyleNeu.IsChecked == true ? UiStyle.Neumorphism
                : UiStyle.Monochrome;
        s.OnboardingCompleted = true;
        s.Commit();

        var lvl = LvlTerminator.IsChecked == true ? ProtectionLevel.Terminator
                : LvlLight.IsChecked == true ? ProtectionLevel.Light
                : LvlFamily.IsChecked == true ? ProtectionLevel.Family
                : ProtectionLevel.Balanced;

        _ = Task.Run(() =>
        {
            var cfg = _app.Backend.GetShieldSnapshot().Config.Clone();
            cfg.ApplyLevel(lvl);
            _app.Backend.UpdateShieldConfig(cfg);
        });

        Close();
    }
}

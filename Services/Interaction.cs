using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TrafficMonitor.Services;

/// <summary>
/// Barcha tugma, o'tkazgich va tanlov elementlariga umumiy animatsiya: bosish (siqilish), ustiga olib kelish (ko'tarilish),
/// tanlanganda "pulse", o'tkazgich ruchkasining sirpanishi. Sozlamalarda animatsiya o'chirilsa, hech narsa bajarilmaydi.
/// Bir marta, dastur ishga tushganda ro'yxatdan o'tkaziladi.
/// </summary>
public static class Interaction
{
    private static bool _registered;
    private static readonly IEasingFunction Out = Make(new CubicEase { EasingMode = EasingMode.EaseOut });
    private static readonly IEasingFunction Bounce = Make(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.9 });

    private static IEasingFunction Make(EasingFunctionBase f)
    {
        f.Freeze();
        return f;
    }

    public static void Register()
    {
        if (_registered) return;
        _registered = true;

        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(OnDown), true);
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.PreviewMouseLeftButtonUpEvent,
            new MouseButtonEventHandler(OnUp), true);
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.MouseEnterEvent,
            new MouseEventHandler(OnEnter), true);
        EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.MouseLeaveEvent,
            new MouseEventHandler(OnLeave), true);
        EventManager.RegisterClassHandler(typeof(ToggleButton), ToggleButton.CheckedEvent,
            new RoutedEventHandler(OnToggled), true);
        EventManager.RegisterClassHandler(typeof(ToggleButton), ToggleButton.UncheckedEvent,
            new RoutedEventHandler(OnToggled), true);
    }

    private static ScaleTransform Scale(FrameworkElement fe)
    {
        if (fe.RenderTransform is ScaleTransform st && !st.IsFrozen) return st;
        st = new ScaleTransform(1, 1);
        fe.RenderTransformOrigin = new Point(0.5, 0.5);
        fe.RenderTransform = st;
        return st;
    }

    private static void ScaleTo(FrameworkElement fe, double to, int ms, IEasingFunction ease, double? from = null)
    {
        var st = Scale(fe);
        var ax = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };
        var ay = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease };
        if (from is double f)
        {
            ax.From = f;
            ay.From = f;
        }
        st.BeginAnimation(ScaleTransform.ScaleXProperty, ax);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, ay);
    }

    // ---------- tugmalar ----------

    private static bool SkipScale(FrameworkElement fe) =>
        fe is GridViewColumnHeader ||
        (fe is Button b && b.Style != null && ReferenceEquals(b.Style, Application.Current?.TryFindResource("SectionHeader")));

    private static void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (!Motion.Enabled || sender is not FrameworkElement fe || !fe.IsEnabled || SkipScale(fe)) return;
        ScaleTo(fe, 0.955, 90, Out);
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!Motion.Enabled || sender is not FrameworkElement fe || SkipScale(fe)) return;
        ScaleTo(fe, fe.IsMouseOver ? 1.03 : 1.0, 260, Bounce);
    }

    private static void OnEnter(object sender, MouseEventArgs e)
    {
        if (!Motion.Enabled || sender is not FrameworkElement fe || !fe.IsEnabled || SkipScale(fe)) return;
        ScaleTo(fe, 1.03, 140, Out);
    }

    private static void OnLeave(object sender, MouseEventArgs e)
    {
        if (!Motion.Enabled || sender is not FrameworkElement fe || SkipScale(fe)) return;
        ScaleTo(fe, 1.0, 180, Out);
    }

    // ---------- tanlash va o'tkazgich ----------

    private static void OnToggled(object sender, RoutedEventArgs e)
    {
        if (!Motion.Enabled || sender is not ToggleButton tb) return;

        // O'tkazgich (Toggle uslubidagi CheckBox): "ruchka" eski joyidan yangisiga sirpanadi
        if (tb is CheckBox && tb.Template?.FindName("Thumb", tb) is FrameworkElement thumb)
        {
            Motion.SlideX(thumb, tb.IsChecked == true ? -20 : 20, 240);
            return;
        }

        // Boshqa tanlanuvchi elementlar (RadioButton chip, menyu): tanlanganda qisqa "pulse"
        if (tb.IsChecked == true) ScaleTo(tb, 1.0, 320, Bounce, from: 0.9);
    }
}

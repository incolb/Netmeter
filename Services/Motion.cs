using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TrafficMonitor.Services;

/// <summary>Silliq, minimal (iOS kabi) animatsiyalar. Sozlamalarda o'chirilsa, hammasi bir zumda bajariladi.</summary>
public static class Motion
{
    private static readonly IEasingFunction EaseOut = Create(EasingMode.EaseOut);
    private static readonly IEasingFunction EaseIn = Create(EasingMode.EaseIn);

    private static IEasingFunction Create(EasingMode mode)
    {
        var e = new CubicEase { EasingMode = mode };
        e.Freeze();
        return e;
    }

    public static bool Enabled => Application.Current is App app && app.Settings != null && app.Settings.Animations;

    private static void Anim(DependencyObject target, DependencyProperty prop, double from, double to,
        int ms, IEasingFunction ease, Action? done, int delayMs = 0)
    {
        var animatable = (IAnimatable)target;
        target.SetValue(prop, from);
        var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = ease,
            BeginTime = TimeSpan.FromMilliseconds(delayMs)
        };
        anim.Completed += (_, _) =>
        {
            animatable.BeginAnimation(prop, null);
            target.SetValue(prop, to);
            done?.Invoke();
        };
        animatable.BeginAnimation(prop, anim);
    }

    public static void Fade(UIElement el, double from, double to, int ms, Action? done = null)
    {
        if (!Enabled || ms <= 0)
        {
            el.Opacity = to;
            done?.Invoke();
            return;
        }
        Anim(el, UIElement.OpacityProperty, from, to, ms, EaseOut, done);
    }

    /// <summary>Element pastdan yuqoriga <paramref name="fromY"/> piksel siljib o'z joyiga keladi.</summary>
    public static void Slide(UIElement el, double fromY, int ms, int delayMs = 0)
    {
        if (!Enabled || ms <= 0) return;
        Anim(Translate(el), TranslateTransform.YProperty, fromY, 0, ms, EaseOut, null, delayMs);
    }

    /// <summary>Gorizontal siljish (o'tkazgich "ruchka"si uchun).</summary>
    public static void SlideX(UIElement el, double fromX, int ms)
    {
        if (!Enabled || ms <= 0) return;
        Anim(Translate(el), TranslateTransform.XProperty, fromX, 0, ms, EaseOut, null);
    }

    private static TranslateTransform Translate(UIElement el)
    {
        var tt = el.RenderTransform as TranslateTransform;
        if (tt == null || tt.IsFrozen)
        {
            tt = new TranslateTransform();
            el.RenderTransform = tt;
        }
        return tt;
    }

    /// <summary>Kartochkalar birin-ketin (pastdan yuqoriga, shaffoflikdan) paydo bo'ladi.</summary>
    public static void Stagger(IEnumerable<UIElement> items, int stepMs = 45)
    {
        if (!Enabled) return;
        int i = 0;
        foreach (var el in items.Take(10))
        {
            int delay = i++ * stepMs;
            Anim(el, UIElement.OpacityProperty, 0, 1, 300, EaseOut, null, delay);
            Slide(el, 14, 340, delay);
        }
    }

    /// <summary>#33 Silliq spring sahifa o'tishi.</summary>
    public static void PageEnter(UIElement el)
    {
        if (!Enabled) { el.Opacity = 1; return; }
        Anim(el, UIElement.OpacityProperty, 0, 1, 210, EaseOut, null);
        Anim(Translate(el), TranslateTransform.YProperty, 12, 0, 260, Springy, null);
    }

    /// <summary>#33 Odometer: raqamni silliq sanab o'zgartirish.</summary>
    public static void AnimateNumber(double from, double to, int ms, Action<double> apply)
    {
        if (!Enabled || ms <= 0 || Math.Abs(to - from) < 0.001)
        {
            apply(to);
            return;
        }
        int steps = Math.Clamp(ms / 20, 4, 18);
        int cur = 0;
        var dt = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        dt.Tick += (_, _) =>
        {
            cur++;
            double t = (double)cur / steps;
            double eased = 1 - Math.Pow(1 - t, 3);
            apply(from + (to - from) * eased);
            if (cur >= steps) { dt.Stop(); apply(to); }
        };
        dt.Start();
    }

    private static readonly IEasingFunction Springy = MakeBack();
    private static IEasingFunction MakeBack()
    {
        var e = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };
        e.Freeze();
        return e;
    }

    /// <summary>
    /// Natija kartochkasini ajratib ko'rsatish: biroz kattalashadi va fon rangi yengil o'zgaradi (e'tibor natijaga qaratiladi).
    /// <paramref name="on"/> = false: asl holiga qaytadi.
    /// </summary>
    public static void Highlight(ScaleTransform st, UIElement tint, bool on)
    {
        double scale = on ? 1.05 : 1.0, tintOpacity = on ? 0.16 : 0.0;
        if (!Enabled)
        {
            st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            st.ScaleX = st.ScaleY = scale;
            tint.Opacity = tintOpacity;
            return;
        }
        int ms = on ? 460 : 240;
        var ease = on ? Springy : EaseOut;
        Anim(st, ScaleTransform.ScaleXProperty, st.ScaleX, scale, ms, ease, null);
        Anim(st, ScaleTransform.ScaleYProperty, st.ScaleY, scale, ms, ease, null);
        Anim(tint, UIElement.OpacityProperty, tint.Opacity, tintOpacity, on ? 600 : 240, EaseOut, null);
    }

    /// <summary>Ochilish: shaffoflikdan to'liq ko'rinishga va 97% dan 100% gacha kattalashadi.</summary>
    public static void PopIn(UIElement el, ScaleTransform st)
    {
        if (!Enabled)
        {
            el.Opacity = 1;
            st.ScaleX = st.ScaleY = 1;
            return;
        }
        Anim(el, UIElement.OpacityProperty, 0, 1, 260, EaseOut, null);
        Anim(st, ScaleTransform.ScaleXProperty, 0.97, 1, 300, EaseOut, null);
        Anim(st, ScaleTransform.ScaleYProperty, 0.97, 1, 300, EaseOut, null);
    }

    /// <summary>Yopilish: yo'qolib, biroz kichrayadi; tugagach <paramref name="done"/> chaqiriladi.</summary>
    public static void PopOut(UIElement el, ScaleTransform st, Action done)
    {
        if (!Enabled)
        {
            done();
            return;
        }
        Anim(st, ScaleTransform.ScaleXProperty, 1, 0.97, 170, EaseIn, null);
        Anim(st, ScaleTransform.ScaleYProperty, 1, 0.97, 170, EaseIn, null);
        Anim(el, UIElement.OpacityProperty, 1, 0, 170, EaseIn, done);
    }
}

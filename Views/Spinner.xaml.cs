using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TrafficMonitor.Views;

/// <summary>Aylanuvchi yuklanish belgisi. Ko'rinib turganda aylanadi, olib tashlanganda to'xtaydi.</summary>
public partial class Spinner : UserControl
{
    public Spinner()
    {
        InitializeComponent();
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Rot.BeginAnimation(RotateTransform.AngleProperty, null);
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue) Start();
            else Rot.BeginAnimation(RotateTransform.AngleProperty, null);
        };
    }

    private void Start()
    {
        var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever };
        Rot.BeginAnimation(RotateTransform.AngleProperty, spin);
    }
}

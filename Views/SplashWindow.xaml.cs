using System.Windows;
using TrafficMonitor.Services;

namespace TrafficMonitor.Views;

/// <summary>Dastur ochilayotganda qisqa vaqt ko'rinadigan oyna (logotip + aylanuvchi belgi).</summary>
public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Motion.PopIn(Card, CardScale);
    }

    /// <summary>Silliq yo'qolib, oynani yopadi.</summary>
    public void CloseAnimated()
    {
        Motion.PopOut(Card, CardScale, Close);
    }
}

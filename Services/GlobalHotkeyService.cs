using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace TrafficMonitor.Services;

/// <summary>
/// #67 Global klaviatura tezkor tugmalari (dastur trayda yopiq turganda ham ishlaydi):
/// Ctrl+Alt+K -> Kill Switch, Ctrl+Alt+G -> Gaming profili, Ctrl+Alt+H -> Click-Through Gaming HUD.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;

    private const int ID_KILLSWITCH = 9101;
    private const int ID_GAMING = 9102;
    private const int ID_HUD = 9103;
    private const int ID_RADIAL = 9104;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;
    private bool _registered;

    public event Action? KillSwitchPressed;
    public event Action? GamingPressed;
    public event Action? HudPressed;
    public event Action? RadialMenuPressed;

    public void Register(bool enabled, bool radialEnabled = true)
    {
        Unregister();
        if (!enabled && !radialEnabled) return;
        try
        {
            var p = new HwndSourceParameters("NetMeterHotkeySink")
            {
                Width = 0, Height = 0, WindowStyle = 0, ExtendedWindowStyle = 0x00000080
            };
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
            IntPtr h = _source.Handle;
            if (enabled)
            {
                uint mods = MOD_CONTROL | MOD_ALT | MOD_NOREPEAT;
                RegisterHotKey(h, ID_KILLSWITCH, mods, (uint)'K');
                RegisterHotKey(h, ID_GAMING, mods, (uint)'G');
                RegisterHotKey(h, ID_HUD, mods, (uint)'H');
            }
            if (radialEnabled)
            {
                RegisterHotKey(h, ID_RADIAL, MOD_ALT | MOD_NOREPEAT, (uint)'N');
            }
            _registered = true;
        }
        catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == ID_KILLSWITCH) { KillSwitchPressed?.Invoke(); handled = true; }
            else if (id == ID_GAMING) { GamingPressed?.Invoke(); handled = true; }
            else if (id == ID_HUD) { HudPressed?.Invoke(); handled = true; }
            else if (id == ID_RADIAL) { RadialMenuPressed?.Invoke(); handled = true; }
        }
        return IntPtr.Zero;
    }

    public void Unregister()
    {
        if (_registered && _source != null)
        {
            IntPtr h = _source.Handle;
            try { UnregisterHotKey(h, ID_KILLSWITCH); } catch { }
            try { UnregisterHotKey(h, ID_GAMING); } catch { }
            try { UnregisterHotKey(h, ID_HUD); } catch { }
            try { UnregisterHotKey(h, ID_RADIAL); } catch { }
        }
        _registered = false;
        if (_source != null)
        {
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }
    }

    public void Dispose() => Unregister();
}

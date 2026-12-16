using System.Runtime.InteropServices;

namespace TrafficMonitor.Services;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    public static readonly IntPtr HWND_TOPMOST = new(-1);

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOACTIVATE = 0x0010;

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    public const int GWL_STYLE = -16;
    public const int WS_CHILD = 0x40000000;
    public const int WS_CLIPSIBLINGS = 0x04000000;
    private const uint WS_POPUP_U = 0x80000000;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public static readonly IntPtr HWND_TOP = IntPtr.Zero;

    [DllImport("user32.dll")]
    public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    public static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    /// <summary>Oynani vazifalar paneli (Shell_TrayWnd) ning bolasiga aylantiradi: panel bilan birga ko'rinadi/yo'qoladi, z-tartibi buzilmaydi.</summary>
    public static void EmbedInto(IntPtr hwnd, IntPtr parent)
    {
        int style = GetWindowLong(hwnd, GWL_STYLE);
        style = (int)(((uint)style & ~WS_POPUP_U) | (uint)WS_CHILD | (uint)WS_CLIPSIBLINGS);
        SetWindowLong(hwnd, GWL_STYLE, style);
        SetParent(hwnd, parent);
    }

    /// <summary>EmbedInto ni qaytaradi: oddiy yuqori darajadagi (popup) oynaga aylantiradi.</summary>
    public static void Release(IntPtr hwnd)
    {
        SetParent(hwnd, IntPtr.Zero);
        int style = GetWindowLong(hwnd, GWL_STYLE);
        style = (int)(((uint)style & ~(uint)WS_CHILD) | WS_POPUP_U);
        SetWindowLong(hwnd, GWL_STYLE, style);
    }

    public static void KeepTopmost(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    public static void KeepOnTopOfSiblings(IntPtr hwnd) =>
        SetWindowPos(hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("shell32.dll")]
    public static extern int SHQueryUserNotificationState(out int state);

    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public int lParam;
    }

    public const uint ABM_GETSTATE = 0x00000004;
    public const int ABS_AUTOHIDE = 0x0000001;

    [DllImport("shell32.dll")]
    public static extern uint SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    public static bool IsTaskbarAutoHide()
    {
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        return (SHAppBarMessage(ABM_GETSTATE, ref abd) & ABS_AUTOHIDE) != 0;
    }

    /// <summary>Vazifalar paneli (Shell_TrayWnd yoki ko'p monitorli Shell_SecondaryTrayWnd) va tray hududi.</summary>
    public static bool TryGetTaskbar(out RECT bar, out RECT notify)
    {
        bar = default;
        notify = default;
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !GetWindowRect(tray, out bar)) return false;

        IntPtr n = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        if (n != IntPtr.Zero) GetWindowRect(n, out notify);
        return true;
    }

    public static bool TryGetTaskbarAt(int x, int y, out RECT bar, out RECT notify)
    {
        bar = default;
        notify = default;
        IntPtr tray = FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero && GetWindowRect(tray, out bar) &&
            x >= bar.Left && x <= bar.Right && y >= bar.Top && y <= bar.Bottom)
        {
            IntPtr n = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            if (n != IntPtr.Zero) GetWindowRect(n, out notify);
            return true;
        }

        IntPtr sec = IntPtr.Zero;
        while ((sec = FindWindowEx(IntPtr.Zero, sec, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
        {
            if (GetWindowRect(sec, out bar) && x >= bar.Left && x <= bar.Right && y >= bar.Top && y <= bar.Bottom)
                return true;
        }
        return TryGetTaskbar(out bar, out notify);
    }
}

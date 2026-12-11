using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PS7ISE;

/// <summary>
/// Windows notifications: a taskbar flash and a pop-up, shown through a notification-area icon that
/// goes away once the window is used again. Clicking either brings the window back.
/// </summary>
public sealed class Notifier : IDisposable
{
    private const int CallbackMessage = 0x8000 + 0x7E;
    private readonly Window _window;
    private readonly IntPtr _hwnd;
    private readonly HwndSource _source;
    private IntPtr _icon;
    private bool _shown;

    public Notifier(Window window)
    {
        _window = window;
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd)!;
        _source.AddHook(Hook);
        window.Activated += (_, _) => Remove();
    }

    /// <summary>True if some other program is in front (or the screen is locked).</summary>
    public static bool UserIsElsewhere
    {
        get
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            return pid != Environment.ProcessId;
        }
    }

    public void Show(string title, string text)
    {
        var flash = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = _hwnd,
            dwFlags = 2 | 12, // taskbar button, until the window comes to the front
            uCount = 5,
        };
        FlashWindowEx(ref flash);

        if (_icon == IntPtr.Zero && Environment.ProcessPath is { } exe)
        {
            _icon = ExtractIcon(IntPtr.Zero, exe, 0);
            if (_icon == 1) _icon = IntPtr.Zero;
        }
        if (_icon == IntPtr.Zero) _icon = LoadIcon(IntPtr.Zero, 32512);

        var data = NewData();
        data.uFlags = 1 | 2 | 4 | 0x10; // message, icon, tip, info
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        data.szTip = Limit(AppInfo.Name, 127);
        data.szInfoTitle = Limit(title, 63);
        data.szInfo = Limit(text, 255);
        data.dwInfoFlags = 4 | 0x20; // our icon, large
        data.hBalloonIcon = _icon;
        if (_shown && Shell_NotifyIcon(1, ref data)) return;
        _shown = Shell_NotifyIcon(0, ref data);
    }

    private static string Limit(string s, int max) => s.Length <= max ? s : s[..(max - 3)] + "...";

    private void Remove()
    {
        if (!_shown) return;
        _shown = false;
        var data = NewData();
        Shell_NotifyIcon(2, ref data);
    }

    private NOTIFYICONDATA NewData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = 1,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 0x405: the pop-up was clicked; 0x202: the icon was.
        if (msg == CallbackMessage && (int)lParam is 0x405 or 0x202)
        {
            handled = true;
            if (_window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(_window);
            _window.Activate();
            Remove();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Remove();
        _source.RemoveHook(Hook);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")] private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconW")] private static extern IntPtr ExtractIcon(IntPtr instance, string file, uint index);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")] private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO info);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}

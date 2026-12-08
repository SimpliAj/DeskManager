using System.Runtime.InteropServices;
using System.Text;

namespace DeskManager.Helpers;

public static class Win32Helper
{
    public static readonly IntPtr HWND_BOTTOM = new(1);
    public static readonly IntPtr HWND_TOPMOST = new(-1);

    public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    public const int WM_WINDOWPOSCHANGING = 0x0046, WM_MOVING = 0x0216, WM_HOTKEY = 0x0312;

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public int Size, Time; }

    public static TimeSpan IdleTime
    {
        get
        {
            var info = new LASTINPUTINFO { Size = 8 };
            GetLastInputInfo(ref info);
            return TimeSpan.FromMilliseconds(unchecked(Environment.TickCount - info.Time));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd, hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly bool Contains(POINT p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
    }

    public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hwnd, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, int pid, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void MakeToolWindow(IntPtr hwnd) =>
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);

    public static void MakeClickThrough(IntPtr hwnd) =>
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOOLWINDOW);

    /// Windows ignores focus requests from background apps unless they share input with the active window.
    public static void Focus(IntPtr hwnd)
    {
        uint active = GetWindowThreadProcessId(GetForegroundWindow(), out _), own = GetCurrentThreadId();
        bool attached = active != own && AttachThreadInput(own, active, true);
        SetForegroundWindow(hwnd);
        if (attached) AttachThreadInput(own, active, false);
    }

    /// Brings the window of a console program to the front, also if it's a tab in Windows Terminal.
    public static bool ShowTerminal(int pid)
    {
        if (!AttachConsole(pid)) return false;
        var window = GetAncestor(GetConsoleWindow(), 3); // the terminal owns the hidden console window
        FreeConsole();
        if (window == IntPtr.Zero || !IsWindowVisible(window)) return false;
        if (IsIconic(window)) ShowWindow(window, 9);
        Focus(window);
        return true;
    }

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);

    public static void SetLayer(IntPtr hwnd, IntPtr after) =>
        SetWindowPos(hwnd, after, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    /// Blurs what is behind the window and tints it. Rounded corners on Windows 11.
    public static void Acrylic(IntPtr hwnd, System.Windows.Media.Color tint)
    {
        int dark = 1, backdrop = 3, round = 2;
        DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
        DwmSetWindowAttribute(hwnd, 33, ref round, 4);
        if (DwmSetWindowAttribute(hwnd, 38, ref backdrop, 4) == 0) return; // Windows 11 draws the glass itself

        var accent = new AccentPolicy { State = 4, Flags = 2, Color = (uint)(tint.A << 24 | tint.B << 16 | tint.G << 8 | tint.R) };
        int size = Marshal.SizeOf(accent);
        var data = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, data, false);
            var attribute = new CompositionAttribute { Attribute = 19, Data = data, Size = size };
            SetWindowCompositionAttribute(hwnd, ref attribute);
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int State, Flags; public uint Color; public int Animation; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionAttribute { public int Attribute; public IntPtr Data; public int Size; }

    [DllImport("user32.dll")] private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionAttribute data);

    public static void DarkTitleBar(IntPtr hwnd)
    {
        int on = 1, caption = 0x25211D; // BGR of the Ground color
        DwmSetWindowAttribute(hwnd, 20, ref on, 4);
        DwmSetWindowAttribute(hwnd, 35, ref caption, 4);
    }

    /// True for the desktop itself, not for list views in Explorer or other apps.
    public static bool IsDesktop(IntPtr hwnd)
    {
        var text = new StringBuilder(64);
        GetClassName(GetAncestor(hwnd, 2), text, 64);
        return text.ToString() is "Progman" or "WorkerW";
    }

    /// True while "Show desktop" (Win+D) has put the desktop in front of the given window.
    public static bool IsBehindDesktop(IntPtr hwnd)
    {
        for (var w = GetWindow(hwnd, 3); w != IntPtr.Zero; w = GetWindow(w, 3))
            if (IsWindowVisible(w) && IsDesktop(w)) return true;
        return false;
    }

    private static IntPtr DesktopView()
    {
        var view = FindWindowEx(FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Progman", null), IntPtr.Zero, "SHELLDLL_DefView", null);
        for (var w = IntPtr.Zero; view == IntPtr.Zero && (w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero;)
            view = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
        return view;
    }

    private static IntPtr DesktopIcons() =>
        DesktopView() is var view && view != IntPtr.Zero ? FindWindowEx(view, IntPtr.Zero, "SysListView32", null) : IntPtr.Zero;

    public static bool DesktopIconsShown => IsWindowVisible(DesktopIcons());

    public static void ShowDesktopIcons(bool show)
    {
        var icons = DesktopIcons();
        if (icons != IntPtr.Zero) ShowWindow(icons, show ? 5 : 0);
    }

    public static string ScreenshotFolder => KnownFolder("b7bede81-df94-4682-a7d8-57a52620b86f");

    /// Where new files usually end up.
    public static string[] RecentFolders =>
    [
        KnownFolder("374de290-123f-4565-9164-39c4925e467b"), // Downloads
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
    ];

    private static string KnownFolder(string id)
    {
        int result = SHGetKnownFolderPath(new Guid(id), 0, IntPtr.Zero, out var path);
        try { return result == 0 ? Marshal.PtrToStringUni(path)! : ""; }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    /// Full paths of all running programs.
    public static List<string> RunningPrograms()
    {
        var paths = new List<string>();
        foreach (var process in System.Diagnostics.Process.GetProcesses())
        {
            using (process)
            {
                var handle = OpenProcess(0x1000, false, process.Id); // allowed for protected games too
                if (handle == IntPtr.Zero) continue;
                var path = new System.Text.StringBuilder(1024);
                int length = path.Capacity;
                if (QueryFullProcessImageName(handle, 0, path, ref length)) paths.Add(path.ToString());
                CloseHandle(handle);
            }
        }
        return paths;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(int access, bool inherit, int id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, System.Text.StringBuilder path, ref int length);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    public static void RefreshDesktop() => PostMessage(DesktopView(), 0x111, 0x7103, 0);
}

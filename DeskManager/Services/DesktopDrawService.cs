using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using DeskManager.Helpers;
using DeskManager.Windows;

namespace DeskManager.Services;

/// Ctrl gestures on the empty desktop: drag draws a grid, double-click hides things.
public class DesktopDrawService : IDisposable
{
    private delegate IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int id, MouseProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);

    private const int WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205;
    private const int MinSize = 60;

    private readonly MouseProc _proc; // kept alive for the native hook
    private IntPtr _hook;
    private Dispatcher? _hookDispatcher;
    private readonly DrawingOverlay _overlay = new();
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _drawing;
    private Win32Helper.POINT _start;
    private (int Button, DateTime Time, Win32Helper.POINT Point) _lastClick;

    public event Action<Rect>? GridDrawn;
    public event Action? LeftDoubleClicked;
    public event Action<Win32Helper.POINT>? MouseDown;
    public event Action? RightDoubleClicked;

    public DesktopDrawService()
    {
        _proc = OnMouse;
        // Windows sends every mouse move through this hook and waits for it, so it must not share a thread
        // with the UI: whenever the UI was busy, the pointer stuttered in all programs.
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            _hookDispatcher = Dispatcher.CurrentDispatcher;
            _hook = SetWindowsHookEx(14, _proc, GetModuleHandle(null), 0);
            ready.Set();
            Dispatcher.Run();
            UnhookWindowsHookEx(_hook);
        }) { IsBackground = true, Name = "Mouse hook", Priority = ThreadPriority.Highest };
        thread.Start();
        ready.Wait();
    }

    private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && Handle((int)wParam, Marshal.PtrToStructure<Win32Helper.POINT>(lParam))) return 1;
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// Returns true to keep the click from reaching the desktop.
    private bool Handle(int message, Win32Helper.POINT point)
    {
        if (_drawing && message is (WM_MOUSEMOVE or WM_LBUTTONUP))
        {
            var start = _start;
            if (message == WM_MOUSEMOVE)
                _dispatcher.BeginInvoke(() => _overlay.UpdateDraw(_overlay.ToRect(start, point)));
            else
            {
                _drawing = false;
                _dispatcher.BeginInvoke(() =>
                {
                    var rect = _overlay.ToRect(start, point);
                    _overlay.Hide();
                    if (rect.Width >= MinSize && rect.Height >= MinSize) GridDrawn?.Invoke(rect);
                });
            }
            return false;
        }

        if (message is WM_LBUTTONDOWN or WM_RBUTTONDOWN) _dispatcher.BeginInvoke(() => MouseDown?.Invoke(point));
        if (message is not (WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_RBUTTONUP)) return false;
        if ((Win32Helper.GetAsyncKeyState(0x11) & 0x8000) == 0 || !Win32Helper.IsDesktop(Win32Helper.WindowFromPoint(point))) return false;

        if (message == WM_LBUTTONDOWN)
        {
            if (IsDoubleClick(message, point)) { _dispatcher.BeginInvoke(() => LeftDoubleClicked?.Invoke()); return false; }
            _drawing = true;
            _start = point;
            _dispatcher.BeginInvoke(_overlay.BeginDraw);
            return false;
        }
        if (message == WM_RBUTTONDOWN && IsDoubleClick(message, point))
            _dispatcher.BeginInvoke(() => RightDoubleClicked?.Invoke());
        return true;
    }

    private bool IsDoubleClick(int button, Win32Helper.POINT p)
    {
        var last = _lastClick;
        bool isDouble = last.Button == button && (DateTime.UtcNow - last.Time).TotalMilliseconds < 500
                        && Math.Abs(last.Point.X - p.X) < 6 && Math.Abs(last.Point.Y - p.Y) < 6;
        _lastClick = isDouble ? default : (button, DateTime.UtcNow, p);
        return isDouble;
    }

    public void Dispose() => _hookDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
}

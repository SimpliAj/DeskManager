using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using DeskManager.Services;

namespace DeskManager.Helpers;

public static class Menus
{
    public static MenuItem Add(this ItemsControl menu, string header, Action? action = null, string glyph = "", bool isChecked = false)
    {
        var item = new MenuItem { Header = header, IsChecked = isChecked };
        if (glyph != "" && !isChecked)
            item.Icon = new TextBlock { Text = glyph, FontSize = 14, FontFamily = (FontFamily)Application.Current.Resources["IconFont"] };
        if (action != null) item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    public static void AddColors(this ItemsControl menu, (string Name, string Hex)[] colors, string? current, Action<string> pick)
    {
        foreach (var (name, hex) in colors)
        {
            bool isCurrent = current?.EndsWith(hex[1..], StringComparison.OrdinalIgnoreCase) == true;
            var item = menu.Add(name, () => pick(hex), isChecked: isCurrent);
            if (!isCurrent)
                item.Icon = new Ellipse { Width = 14, Height = 14, Fill = ThemeService.Brush(hex) };
        }
    }

    /// Opens at the cursor. Grids and the tray icon never take focus, but a menu needs an active window
    /// to stay open and to close on the next click elsewhere, so it gets its own invisible one.
    public static void Open(this ContextMenu menu)
    {
        var host = OpenHost();
        host.Deactivated += (_, _) => menu.IsOpen = false;

        menu.PlacementTarget = host;
        menu.Placement = PlacementMode.MousePoint;
        menu.Closed += (_, _) => host.Close();
        menu.IsOpen = true;
    }

    /// File dialogs close together with the window they belong to, so they can't use the one of the menu.
    public static bool Open(this Microsoft.Win32.CommonDialog dialog)
    {
        var host = OpenHost();
        try { return dialog.ShowDialog(host) == true; }
        finally { host.Close(); }
    }

    /// The icon list of Windows. Returns "file|number".
    public static string? PickWindowsIcon()
    {
        var host = OpenHost();
        try
        {
            var file = new StringBuilder(@"%SystemRoot%\System32\imageres.dll", 260);
            int index = 0;
            return PickIconDlg(new WindowInteropHelper(host).Handle, file, file.Capacity, ref index) == 0
                ? null : $"{Environment.ExpandEnvironmentVariables(file.ToString())}|{index}";
        }
        finally { host.Close(); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int PickIconDlg(IntPtr owner, StringBuilder file, int size, ref int index);

    private static Window OpenHost()
    {
        var host = new Window
        {
            Title = "DeskManager menu", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, Topmost = true, Width = 1, Height = 1, Left = -32000, Top = -32000
        };
        host.Show();
        Win32Helper.Focus(new WindowInteropHelper(host).Handle);
        return host;
    }
}

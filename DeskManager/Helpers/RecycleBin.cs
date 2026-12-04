using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DeskManager.Helpers;

/// The Recycle Bin icon on the desktop.
public static class RecycleBin
{
    private const string Id = "{645FF040-5081-101B-9F08-00AA002F954E}";
    private const string HiddenIcons = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";

    /// The same setting as "Desktop icon settings" in Windows.
    public static bool Shown
    {
        get => Registry.GetValue(HiddenIcons, Id, 0) is not 1;
        set
        {
            Registry.SetValue(HiddenIcons, Id, value ? 0 : 1);
            Win32Helper.RefreshDesktop();
        }
    }

    /// Null while the icon isn't on the desktop.
    public static Point? GetPosition() =>
        WithIcon((view, pidl) => view.GetItemPosition(pidl, out var at) == 0 ? at : (Point?)null);

    public static void SetPosition(Point at) =>
        WithIcon((view, pidl) => view.SelectAndPositionItems(1, [pidl], [at], 0x80) == 0 ? at : (Point?)null);

    private static Point? WithIcon(Func<IFolderView, IntPtr, Point?> use)
    {
        var pidl = IntPtr.Zero;
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            int hwnd = 0;
            object desktop = shell.Windows().FindWindowSW(0, 0, 8, ref hwnd, 1);
            var service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var browserId = typeof(IShellBrowser).GUID;
            ((IServiceProvider)desktop).QueryService(ref service, ref browserId, out var browser);
            ((IShellBrowser)browser).QueryActiveShellView(out var view);
            SHParseDisplayName("::" + Id, IntPtr.Zero, out pidl, 0, out _);
            return use((IFolderView)view, pidl);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null; // Explorer is restarting
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint attributes, out uint found);

    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        void QueryService(ref Guid service, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9(); void _10(); void _11(); void _12();
        void QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
    }

    [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8();
        [PreserveSig] int GetItemPosition(IntPtr pidl, out Point at);
        void _10(); void _11(); void _12(); void _13();
        [PreserveSig] int SelectAndPositionItems(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, [MarshalAs(UnmanagedType.LPArray)] Point[] at, uint flags);
    }
}

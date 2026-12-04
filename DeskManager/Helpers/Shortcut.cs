using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using DeskManager.Services;

namespace DeskManager.Helpers;

public static class Shortcut
{
    /// Creates a shortcut that starts the game. Returns its path, or null if that isn't possible right now.
    public static string? Create(Game game, string folder)
    {
        try { return Write(game, folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or COMException or ArgumentException) { return null; }
    }

    private static string Write(Game game, string folder)
    {
        Directory.CreateDirectory(folder);
        var name = string.Join("", game.Name.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        bool link = game.Target.Contains("://");
        var path = Path.Combine(folder, name + (link ? ".url" : ".lnk"));

        if (link)
        {
            File.WriteAllText(path, $"[InternetShortcut]\r\nURL={game.Target}\r\n" + (game.Icon == "" ? "" : $"IconFile={game.Icon}\r\nIconIndex=0\r\n"));
            return path;
        }

        var shortcut = (IShellLink)new ShellLink();
        SHParseDisplayName(game.Target, IntPtr.Zero, out var pidl, 0, out _);
        shortcut.SetIDList(pidl);
        Marshal.FreeCoTaskMem(pidl);
        if (game.Args != "") shortcut.SetArguments(game.Args);
        if (game.Icon != "") shortcut.SetIconLocation(game.Icon, 0);
        if (File.Exists(game.Target)) shortcut.SetWorkingDirectory(Path.GetDirectoryName(game.Target)!);
        ((IPersistFile)shortcut).Save(path, true);
        return path;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint attributes, out uint found);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void _GetPath(); void _GetIDList();
        void SetIDList(IntPtr pidl);
        void _GetDescription(); void _SetDescription(); void _GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void _GetArguments();
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void _GetHotkey(); void _SetHotkey(); void _GetShowCmd(); void _SetShowCmd(); void _GetIconLocation();
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
    }
}

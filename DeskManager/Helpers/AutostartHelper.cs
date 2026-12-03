using Microsoft.Win32;

namespace DeskManager.Helpers;

public static class AutostartHelper
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "DeskManager";

    public static bool IsAutostartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(AppName) != null;
    }

    public static void EnableAutostart()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(AppName, $"\"{Environment.ProcessPath}\"");
    }

    public static void DisableAutostart()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.DeleteValue(AppName, false);
    }
}

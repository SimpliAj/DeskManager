using System.IO;

namespace DeskManager.Services;

public static class GridContent
{
    public static bool MatchesTypes(string? types, string path)
    {
        var ext = Path.GetExtension(path).TrimStart('.');
        return ext != "" && (types ?? "")
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Any(t => t.TrimStart('*', '.').Equals(ext, StringComparison.OrdinalIgnoreCase));
    }

    /// Folders first, then files. Hidden and system entries are left out.
    public static List<string> ListFolder(string folder, string filter) =>
        new DirectoryInfo(folder)
            .EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                IgnoreInaccessible = true
            })
            .Where(e => e.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(e => e is FileInfo)
            .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(e => e.FullName).ToList();

    /// Recolors BGRA pixels by brightness. Dark parts keep a third of the color so they stay visible.
    public static void Tint(byte[] bgra, byte r, byte g, byte b, int strength)
    {
        double s = strength / 100.0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            double light = (0.114 * bgra[i] + 0.587 * bgra[i + 1] + 0.299 * bgra[i + 2]) / 255;
            double k = 0.35 + 0.65 * light;
            bgra[i]     = Mix(bgra[i], b * k);
            bgra[i + 1] = Mix(bgra[i + 1], g * k);
            bgra[i + 2] = Mix(bgra[i + 2], r * k);
        }
        byte Mix(byte from, double to) => (byte)Math.Round(from + (to - from) * s);
    }
}

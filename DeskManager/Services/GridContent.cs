using System.IO;
using System.IO.Enumeration;

namespace DeskManager.Services;

public static class GridContent
{
    /// Accepts file types ("pdf, jpg") and name patterns with a star ("*invoice*").
    public static bool MatchesTypes(string? types, string path)
    {
        var ext = Path.GetExtension(path).TrimStart('.');
        foreach (var entry in (types ?? "").Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry.Contains('*') && !entry.StartsWith("*."))
            {
                if (FileSystemName.MatchesSimpleExpression(entry, Path.GetFileName(path))) return true;
            }
            else if (ext != "" && entry.Split(' ').Any(t => t.TrimStart('*', '.').Equals(ext, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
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

    /// Finds files and folders by name, also in subfolders. Closest matches come first.
    public static List<string> SearchFolder(string folder, string text, int max, CancellationToken cancel) =>
        Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 8
            })
            .TakeWhile(_ => !cancel.IsCancellationRequested)
            .Where(p => Path.GetFileName(p).Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .Take(max)
            .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar))
            .ThenBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// Leaves out what is already in the folder, and folders that would end up inside themselves.
    public static List<string> CanGoInto(string folder, IEnumerable<string> paths) => paths.Where(p =>
        !string.Equals(Path.GetDirectoryName(p), folder, StringComparison.OrdinalIgnoreCase) &&
        !(folder + Path.DirectorySeparatorChar).StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();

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

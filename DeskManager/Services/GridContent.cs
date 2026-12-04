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

    /// Stands in place of a folder for the grid with the newest files.
    public const string Recent = "recent:";

    /// The same for the grid with the sessions of AI assistants.
    public const string Sessions = "sessions:";

    public static bool IsRealFolder(string? folder) => folder != null && folder != Recent && folder != Sessions;

    private static readonly string[] Unfinished = [".crdownload", ".part", ".partial", ".download", ".tmp"];

    public static List<string> ListRecent(IEnumerable<string> folders, string filter, int max) =>
        folders.Where(Directory.Exists).SelectMany(f => ListFolder(f, filter)).Where(File.Exists)
            .Where(f => !Unfinished.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(f => Age(new FileInfo(f))).Take(max).ToList();

    private static DateTime Age(FileSystemInfo e) => e.CreationTimeUtc > e.LastWriteTimeUtc ? e.CreationTimeUtc : e.LastWriteTimeUtc;

    /// Folders first, then files. Hidden and system entries are left out.
    public static List<string> ListFolder(string folder, string filter, bool newest = false) =>
        new DirectoryInfo(folder)
            .EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                IgnoreInaccessible = true
            })
            .Where(e => e.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(e => e is FileInfo)
            .ThenByDescending(e => newest ? Age(e) : default)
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

    /// The closest height that ends below a row. Beyond the last row it goes on in steps of that row.
    public static double FitRows(List<double> bottoms, double wanted, double min)
    {
        var ends = bottoms.Order().ToList();
        double step = ends.Count > 1 ? ends[^1] - ends[^2] : ends[0];
        while (ends[^1] < Math.Max(wanted, min)) ends.Add(ends[^1] + step);
        return ends.Where(e => e >= min).MinBy(e => Math.Abs(e - wanted));
    }
}

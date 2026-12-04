using System.IO;
using System.Text;
using DeskManager.Models;

namespace DeskManager.Services;

public static class Organizer
{
    public static readonly string[] Categories = ["Games", "Apps", "Documents", "Pictures", "Videos", "Music", "Archives", "Links", "Folders", "Other"];

    private static readonly (string Category, string Types)[] Types =
    [
        ("Apps", "exe msi appref-ms bat cmd ps1"),
        ("Documents", "pdf doc docx odt rtf txt md xls xlsx ods csv ppt pptx odp epub"),
        ("Pictures", "jpg jpeg png gif webp bmp tif tiff svg heic avif ico psd ai"),
        ("Videos", "mp4 mkv mov avi webm wmv m4v"),
        ("Music", "mp3 wav flac ogg m4a aac wma"),
        ("Archives", "zip rar 7z tar gz iso"),
    ];

    private static readonly string[] GameMarkers =
        ["steam://rungameid", "steamapps", "com.epicgames.launcher://apps", "Epic Games/", "GOG Games", "XboxGames", "Riot Games/", "EA Games/", "Ubisoft Game Launcher/games"];

    /// Returns null for files that should stay put, such as unfinished downloads.
    public static string? CategoryOf(string path)
    {
        if (Directory.Exists(path)) return "Folders";

        var name = Path.GetFileName(path);
        var type = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (name.StartsWith("~$") || name == "desktop.ini" || type is "tmp" or "part" or "crdownload" or "download") return null;

        if (type is "lnk" or "url")
        {
            if (PointsToGame(path)) return "Games";
            return type == "lnk" ? "Apps" : "Links";
        }
        return Types.FirstOrDefault(t => t.Types.Split(' ').Contains(type)).Category ?? "Other";
    }

    private static bool PointsToGame(string shortcut)
    {
        try
        {
            // Shortcuts store their target as plain text, in one of two encodings.
            var bytes = File.ReadAllBytes(shortcut);
            string[] texts = [Encoding.Latin1.GetString(bytes), Encoding.Unicode.GetString(bytes), Encoding.Unicode.GetString(bytes.Skip(1).ToArray())];
            return GameMarkers.Any(m => texts.Any(t => t.Replace((char)92, (char)47).Contains(m, StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static List<IconItemData> Sort(IEnumerable<IconItemData> items, SortMode mode)
    {
        if (mode == SortMode.Manual) return items.ToList();
        var byName = items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase);
        return (mode switch
        {
            SortMode.MostUsed     => byName.OrderByDescending(i => i.Minutes).ThenByDescending(i => i.Opened),
            SortMode.LeastUsed    => byName.OrderBy(i => i.Minutes).ThenBy(i => i.Opened),
            SortMode.RecentlyUsed => byName.OrderByDescending(i => i.LastOpened),
            SortMode.Newest       => byName.OrderByDescending(i => File.GetCreationTimeUtc(i.Path)),
            SortMode.Type         => byName.OrderBy(i => Path.GetExtension(i.Path), StringComparer.OrdinalIgnoreCase),
            _                     => byName
        }).ToList();
    }
}

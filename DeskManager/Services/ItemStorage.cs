using System.IO;
using DeskManager.Models;

namespace DeskManager.Services;

/// Keeps desktop files out of sight while they live in a grid, and puts them back afterwards.
/// Never deletes or overwrites anything: a name clash always gets a new name.
public class ItemStorage(string storageDir, params string[] desktopDirs)
{
    public static bool Exists(string? path) => File.Exists(path) || Directory.Exists(path);

    /// Moves a desktop file into storage. Returns null if it has to stay where it is.
    public string? Store(string path)
    {
        if (!desktopDirs.Any(d => SamePath(d, Path.GetDirectoryName(path)))) return null;
        return Move(path, storageDir);
    }

    /// Puts a stored file back where it came from, or on the desktop if that place is gone.
    /// Returns false only if the file is still stuck in storage.
    public bool Restore(IconItemData item)
    {
        if (!IsStored(item.Path) || !Exists(item.Path)) return true;

        var name = Path.GetFileName(item.OriginalPath ?? item.Path);
        var restored = Move(item.Path, Path.GetDirectoryName(item.OriginalPath), name)
                    ?? Move(item.Path, desktopDirs[0], name);
        if (restored == null) return false;

        item.Path = item.OriginalPath = restored;
        return true;
    }

    /// Returns false if a file has to stay on the desktop for now, e.g. because a sync program is using it.
    public bool HideAll(AppConfig config)
    {
        bool all = true;
        foreach (var item in config.Spaces.SelectMany(s => s.Grids).SelectMany(g => g.Items))
        {
            if (item.OriginalPath == null || (IsStored(item.Path) && Exists(item.Path))) continue;
            if (!Exists(item.OriginalPath)) continue;
            var stored = Store(item.OriginalPath);
            item.Path = stored ?? item.OriginalPath;
            all &= stored != null;
        }
        return all;
    }

    public void RestoreAll(IEnumerable<GridData> grids)
    {
        foreach (var item in grids.SelectMany(g => g.Items))
            Restore(item);
    }

    /// Files left in storage that no grid refers to, e.g. from a space deleted by an older version.
    public List<IconItemData> FindOrphans(AppConfig config)
    {
        if (!Directory.Exists(storageDir)) return [];
        var known = config.Spaces.SelectMany(s => s.Grids).SelectMany(g => g.Items)
            .Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return Directory.GetFileSystemEntries(storageDir)
            .Where(p => !known.Contains(p))
            .Select(p => new IconItemData
            {
                Name = Path.GetFileNameWithoutExtension(p),
                Path = p,
                OriginalPath = Path.Combine(desktopDirs[0], Path.GetFileName(p))
            }).ToList();
    }

    private bool IsStored(string path) => SamePath(storageDir, Path.GetDirectoryName(path));

    private static bool SamePath(string a, string? b) =>
        b != null && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string? Move(string source, string? targetDir, string? name = null)
    {
        if (targetDir == null) return null;
        name ??= Path.GetFileName(source);
        try
        {
            Directory.CreateDirectory(targetDir);
            var target = Path.Combine(targetDir, name);
            for (int n = 2; Exists(target); n++)
                target = Path.Combine(targetDir,
                    $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");

            if (Directory.Exists(source)) Directory.Move(source, target);
            else File.Move(source, target);
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

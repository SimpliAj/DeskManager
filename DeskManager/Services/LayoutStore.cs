using System.IO;
using System.Text.Json;
using DeskManager.Models;

namespace DeskManager.Services;

/// Saved arrangements of all spaces and grids. They remember which files belong where, not the files themselves.
public class LayoutStore(string dir)
{
    public List<string> Names => !Directory.Exists(dir) ? [] :
        new DirectoryInfo(dir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(f.Name))).ToList();

    public void Save(string name, List<SpaceData> spaces)
    {
        var copy = JsonSerializer.Deserialize<List<SpaceData>>(JsonSerializer.Serialize(spaces))!;
        foreach (var item in copy.SelectMany(s => s.Grids).SelectMany(g => g.Items))
            item.Path = item.OriginalPath ?? item.Path;

        Directory.CreateDirectory(dir);
        File.WriteAllText(FileOf(name), JsonSerializer.Serialize(copy));
    }

    public List<SpaceData>? Load(string name)
    {
        try { return JsonSerializer.Deserialize<List<SpaceData>>(File.ReadAllText(FileOf(name))); }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    public void Delete(string name) => File.Delete(FileOf(name));

    private string FileOf(string name) => Path.Combine(dir, Uri.EscapeDataString(name).Replace("*", "%2A") + ".json");
}

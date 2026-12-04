using System.IO;
using System.Text.Json;
using DeskManager.Models;

namespace DeskManager.Services;

public class ConfigManager(string dir)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private string ConfigPath => Path.Combine(dir, "config.json");
    private string BackupPath => ConfigPath + ".bak";

    public AppConfig Load()
    {
        var config = Read(ConfigPath);
        if (config == null)
        {
            if (File.Exists(ConfigPath))
                File.Copy(ConfigPath, Path.Combine(dir, $"config.damaged-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true);
            config = Read(BackupPath) ?? CreateDefault();
        }

        if (config.Spaces.Count == 0) config.Spaces.Add(new SpaceData { Name = "Default" });
        if (config.Spaces.All(s => s.Id != config.ActiveSpaceId)) config.ActiveSpaceId = config.Spaces[0].Id;

        return config;
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(dir);
        var temp = ConfigPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, JsonOptions));
        if (File.Exists(ConfigPath)) File.Replace(temp, ConfigPath, BackupPath);
        else File.Move(temp, ConfigPath);
    }

    private static AppConfig? Read(string path)
    {
        for (int tries = 0; ; tries++)
        {
            try { return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path)); }
            catch (IOException) when (File.Exists(path) && tries < 20) { Thread.Sleep(100); } // another program is using it
            catch (Exception e) when (e is IOException or JsonException) { return null; }
        }
    }

    private static AppConfig CreateDefault() => new()
    {
        Spaces = [new SpaceData { Name = "Default", Grids =
        [
            new GridData { Title = "Work",  X = 40,  Y = 40, Width = 340, Height = 220 },
            new GridData { Title = "Games", X = 416, Y = 40, Width = 340, Height = 220, Sort = SortMode.Name, HiddenGames = [] },
        ] }]
    };
}

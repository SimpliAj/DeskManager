using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DeskManager.Models;
using Microsoft.Win32;

namespace DeskManager.Services;

/// Target is a link ("steam://…"), a program or a Windows app ("shell:AppsFolder\…").
/// Ready is false while the game is still being installed or updated.
/// Folder is set if DeskManager has to count the play time itself.
public record Game(string Id, string Name, string Target, string Args = "", string Icon = "", bool Ready = true,
    string Folder = "", DateTime? LastPlayed = null, int Minutes = 0);

/// Finds installed games in the data the game launchers keep on the PC.
public static class GameFinder
{
    private static readonly Dictionary<string, Func<IEnumerable<Game>>> Launchers = new()
    {
        ["steam"] = () => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string dir ? Steam(Path.GetFullPath(dir)) : [],
        ["epic"]  = () => Epic(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests")),
        ["gog"]   = Gog,
        ["xbox"]  = Xbox,
        ["other"] = Uninstallers,
    };

    /// Games per launcher. A launcher that can't be read right now is left out.
    public static Dictionary<string, List<Game>> Find()
    {
        var found = new Dictionary<string, List<Game>>();
        foreach (var (launcher, find) in Launchers)
        {
            try { found[launcher] = find().Select(g => g with { Id = $"{launcher}:{g.Id}" }).DistinctBy(g => g.Id).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or XmlException or System.Security.SecurityException) { }
        }
        return found;
    }

    /// Adds new games to the games grid and removes uninstalled ones. Returns true if something changed.
    public static bool Update(SpaceData space, Dictionary<string, List<Game>> found, Func<Game, string?> makeShortcut)
    {
        var target = space.Grids.FirstOrDefault(g => g.HiddenGames != null);
        if (target == null) return false;

        bool changed = false;
        var installed = found.Values.SelectMany(g => g).ToDictionary(g => g.Id);
        foreach (var grid in space.Grids)
            changed |= grid.Items.RemoveAll(i => i.Game != null && i.OriginalPath == null && found.ContainsKey(i.Game.Split(':')[0]) && !installed.ContainsKey(i.Game)) > 0;

        var known = space.Grids.SelectMany(g => g.Items).Select(i => i.Game).Concat(target.HiddenGames!).ToHashSet();
        foreach (var game in installed.Values.Where(g => g.Ready && !known.Contains(g.Id)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (makeShortcut(game) is not { } path) continue;
            changed = true;
            if (target.Items.FirstOrDefault(i => i.Game == null && SameName(i.Path, path)) is { } own) own.Game = game.Id;
            else target.Items.Add(new IconItemData { Name = game.Name, Path = path, Game = game.Id });
        }
        return changed;
    }

    /// Shortcuts made while the icon was unknown get it later. Returns true if something changed.
    public static bool AddMissingIcons(SpaceData space, Dictionary<string, List<Game>> found, Func<Game, string?> makeShortcut)
    {
        bool changed = false;
        var installed = found.Values.SelectMany(g => g).ToDictionary(g => g.Id);
        foreach (var item in space.Grids.SelectMany(g => g.Items))
        {
            if (item.Game == null || item.OriginalPath != null || !item.Path.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) continue;
            if (!installed.TryGetValue(item.Game, out var game) || !File.Exists(game.Icon) || !File.Exists(item.Path)) continue;
            if (!File.ReadAllText(item.Path).Contains("IconFile=")) changed |= makeShortcut(game) != null;
        }
        return changed;
    }

    /// Someone's own shortcut to a game takes the place of the one DeskManager made.
    public static bool Replace(GridData grid, string path, string? stored)
    {
        if (grid.Items.FirstOrDefault(i => i.Game != null && i.OriginalPath == null && SameName(i.Path, path)) is not { } item) return false;
        (item.Path, item.OriginalPath) = (stored ?? path, stored == null ? null : path);
        return true;
    }

    private static bool SameName(string a, string b) =>
        Path.GetFileNameWithoutExtension(a).Equals(Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase);

    /// Runs once a minute. Returns true if a game was played.
    public static bool UpdatePlayTime(SpaceData space, Dictionary<string, List<Game>> found, ICollection<string> running)
    {
        bool changed = false;
        var installed = found.Values.SelectMany(g => g).ToDictionary(g => g.Id);
        foreach (var item in space.Grids.SelectMany(g => g.Items))
        {
            if (item.Game == null || !installed.TryGetValue(item.Game, out var game)) continue;
            bool runs = game.Folder != "" && running.Any(p => IsPartOf(game, p));
            int minutes = game.Folder == "" ? game.Minutes : item.Minutes + (runs ? 1 : 0);
            var last = runs ? DateTime.Now : game.LastPlayed;
            if (last == null || item.LastOpened > last) last = item.LastOpened;

            changed |= minutes != item.Minutes || last != item.LastOpened;
            (item.Minutes, item.LastOpened) = (minutes, last);
        }
        return changed;
    }

    /// Name and play time, for the tooltip.
    public static string Describe(IconItemData item, DateTime today)
    {
        var last = item.LastOpened?.ToString(item.LastOpened.Value.Year == today.Year ? "MMMM d" : "MMMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var played = item.Minutes == 0 ? "" : (item.Minutes < 60 ? $"{item.Minutes} min" : $"{Math.Round(item.Minutes / 60.0)} h") + " played";
        var when = last == null ? "" : played == "" ? $"last played on {last}" : $", last on {last}";
        return played + when == "" ? item.Name : $"{item.Name}\n{played}{when}";
    }

    private static bool IsPartOf(Game game, string program) =>
        program.StartsWith(game.Folder + @"\", StringComparison.OrdinalIgnoreCase) ||
        game.Id.StartsWith("xbox:") && program.Contains($@"\WindowsApps\{game.Id[5..].Split('_')[0]}_", StringComparison.OrdinalIgnoreCase);

    private static string Folder(string path) => path.Trim('"') is { Length: > 0 } p ? Path.GetFullPath(p).TrimEnd('\\') : "";

    // ─── Steam ──────────────────────────────────────────────────────────────

    public static IEnumerable<Game> Steam(string dir)
    {
        var libraries = Path.Combine(dir, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(libraries)) yield break;

        var manifests = Regex.Matches(File.ReadAllText(libraries), "\"path\"\\s+\"(.+?)\"")
            .Select(m => Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps")).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "appmanifest_*.acf")).Select(File.ReadAllText).ToList();
        var apps = SteamApps(Path.Combine(dir, "appcache"), manifests.Select(m => Value(m, "appid")).ToHashSet());

        var played = SteamPlayTimes(dir);
        foreach (var manifest in manifests)
        {
            var id = Value(manifest, "appid");
            bool listed = apps.TryGetValue(id, out var app);
            var (type, icon) = listed ? app : ("game", "");
            if (type.ToLowerInvariant() is not ("game" or "demo")) continue; // Steam also has software
            _ = int.TryParse(Value(manifest, "StateFlags"), out int state);
            bool known = played.TryGetValue(id, out var play);
            yield return new Game(id, Value(manifest, "name"), $"steam://rungameid/{id}",
                Icon: icon == "" ? "" : Path.Combine(dir, "steam", "games", icon + ".ico"), Ready: listed && (state & 4) != 0,
                LastPlayed: known ? play.Last : null, Minutes: play.Minutes);
        }

        static string Value(string text, string key) => Regex.Match(text, $"\"{key}\"\\s+\"(.*?)\"", RegexOptions.IgnoreCase).Groups[1].Value;
    }

    public static Dictionary<string, (DateTime Last, int Minutes)> SteamPlayTimes(string dir)
    {
        var users = Path.Combine(dir, "userdata");
        var file = !Directory.Exists(users) ? null : Directory.GetDirectories(users).Select(u => Path.Combine(u, "config", "localconfig.vdf"))
            .Where(File.Exists).MaxBy(File.GetLastWriteTimeUtc);
        if (file == null) return [];

        return Regex.Matches(File.ReadAllText(file), "\"(\\d+)\"\\s*\\{((?>[^{}]+|\\{[^{}]*\\})*)\\}")
            .Select(m => (Id: m.Groups[1].Value, Last: Number(m.Groups[2].Value, "LastPlayed"), Minutes: Number(m.Groups[2].Value, "Playtime")))
            .Where(g => g.Last > 0).DistinctBy(g => g.Id)
            .ToDictionary(g => g.Id, g => (DateTimeOffset.FromUnixTimeSeconds(g.Last).LocalDateTime, (int)g.Minutes));

        static long Number(string text, string key) => long.TryParse(Regex.Match(text, $"\"{key}\"\\s+\"(\\d+)\"").Groups[1].Value, out long n) ? n : 0;
    }

    /// Steam's own list says what is a game and what is a tool, and knows the icons.
    private static Dictionary<string, (string Type, string Icon)> SteamApps(string appcache, HashSet<string> ids)
    {
        var apps = new Dictionary<string, (string, string)>();
        var split = Path.Combine(appcache, "appinfo"); // 256 files since December 2026, before that a single one
        foreach (var file in Directory.Exists(split) ? Directory.GetFiles(split, "*.vdf") : [Path.Combine(appcache, "appinfo.vdf")])
            if (File.Exists(file)) ReadSteamApps(file, ids, apps);
        return apps;
    }

    private static void ReadSteamApps(string file, HashSet<string> ids, Dictionary<string, (string, string)> apps)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new BinaryReader(stream);
            var format = reader.ReadUInt32();
            if (format == 0x0756442A) { ReadSplitFile(); return; }
            if (format != 0x07564429) return;
            reader.ReadUInt32();
            long keysAt = reader.ReadInt64();
            stream.Position = keysAt;
            var keys = new string[reader.ReadInt32()];
            for (int i = 0; i < keys.Length; i++) keys[i] = Text();

            stream.Position = 16;
            while (reader.ReadUInt32() is > 0 and var id)
            {
                long end = reader.ReadUInt32() + stream.Position;
                if (ids.Contains(id.ToString()))
                {
                    stream.Position += 60; // checksums
                    ReadApp(id, keys);
                }
                stream.Position = end;
            }

            // Header, index (app, position and size of its data, length of the rest), key names, data.
            void ReadSplitFile()
            {
                if (reader.ReadUInt32() != 1) return;
                stream.Position += 8;
                int count = reader.ReadInt32(), indexSize = reader.ReadInt32(), keyCount = reader.ReadInt32(), keysSize = reader.ReadInt32();
                stream.Position += 12;
                long keysStart = stream.Position + indexSize;
                var wanted = new List<(uint Id, uint At)>();
                for (int i = 0; i < count; i++)
                {
                    uint id = reader.ReadUInt32(), at = reader.ReadUInt32();
                    reader.ReadUInt32();
                    uint rest = reader.ReadUInt32();
                    stream.Position += rest;
                    if (ids.Contains(id.ToString())) wanted.Add((id, at));
                }
                if (wanted.Count == 0) return;

                stream.Position = keysStart;
                var names = new string[keyCount];
                for (int i = 0; i < names.Length; i++) names[i] = Text();
                foreach (var (id, at) in wanted)
                {
                    stream.Position = keysStart + keysSize + at + 20; // checksum
                    ReadApp(id, names);
                }
            }

            void ReadApp(uint id, string[] names)
            {
                string type = "game", icon = "";
                ReadValues("");
                apps[id.ToString()] = (type, icon);

                void ReadValues(string parent)
                {
                    while (reader.ReadByte() is not 8 and var kind)
                    {
                        var key = names[reader.ReadInt32()].ToLowerInvariant();
                        switch (kind)
                        {
                            case 0: ReadValues($"{parent}/{key}"); break;
                            case 1:
                                var value = Text();
                                if (parent == "/appinfo/common" && key == "type") type = value;
                                if (parent == "/appinfo/common" && key == "clienticon") icon = value;
                                break;
                            case 2: reader.ReadInt32(); break;
                            case 7: reader.ReadInt64(); break;
                            default: throw new InvalidDataException();
                        }
                    }
                }
            }

            string Text()
            {
                var bytes = new List<byte>();
                while (reader.ReadByte() is not 0 and var b) bytes.Add(b);
                return Encoding.UTF8.GetString(bytes.ToArray());
            }
        }
        catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException) { }
    }

    // ─── Epic ───────────────────────────────────────────────────────────────

    public static IEnumerable<Game> Epic(string manifests)
    {
        if (!Directory.Exists(manifests)) yield break;
        foreach (var file in Directory.GetFiles(manifests, "*.item"))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            var item = json.RootElement;
            string Get(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

            // Extra content has the category "addons" or "hidden".
            if (!item.TryGetProperty("AppCategories", out var categories) || !categories.EnumerateArray().Any(c => c.GetString() == "games")) continue;
            var app = Get("AppName");
            yield return new Game(app, Get("DisplayName"),
                $"com.epicgames.launcher://apps/{Get("CatalogNamespace")}%3A{Get("CatalogItemId")}%3A{app}?action=launch&silent=true",
                Icon: Path.GetFullPath(Path.Combine(Get("InstallLocation"), Get("LaunchExecutable"))),
                Ready: !(item.TryGetProperty("bIsIncompleteInstall", out var part) && part.ValueKind == JsonValueKind.True), Folder: Folder(Get("InstallLocation")));
        }
    }

    // ─── GOG ────────────────────────────────────────────────────────────────

    private static IEnumerable<Game> Gog() =>
        from game in SubKeys(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games")
        let exe = game.Get("exe")
        where game.Get("dependsOn") == "" && File.Exists(exe)
        select new Game(game.Name, game.Get("gameName"), exe, Folder: Path.GetDirectoryName(exe)!);

    // ─── Xbox ───────────────────────────────────────────────────────────────

    private static IEnumerable<Game> Xbox()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var root = Path.Combine(drive.Name, ".GamingRoot");
            if (!File.Exists(root)) continue;
            var folder = Path.Combine(drive.Name, Encoding.Unicode.GetString(File.ReadAllBytes(root).Skip(8).ToArray()).Split('\0')[0]);
            if (!Directory.Exists(folder)) continue;
            foreach (var game in Directory.GetDirectories(folder))
            {
                var manifest = Path.Combine(game, "Content", "appxmanifest.xml");
                if (File.Exists(manifest) && XboxApp(XDocument.Load(manifest)) is { } app)
                    yield return new Game(app, Path.GetFileName(game), @"shell:AppsFolder\" + app, Folder: game);
            }
        }
    }

    /// The id Windows starts the app with: name, shortened publisher and app.
    public static string? XboxApp(XDocument manifest)
    {
        var identity = manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "Identity");
        var app = manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application")?.Attribute("Id")?.Value;
        if (identity == null || app == null) return null;

        var hash = SHA256.HashData(Encoding.Unicode.GetBytes(identity.Attribute("Publisher")?.Value ?? "")).Take(8);
        var bits = string.Concat(hash.Select(b => b.ToString("b8"))) + "0";
        var publisher = string.Concat(bits.Chunk(5).Select(c => "0123456789abcdefghjkmnpqrstvwxyz"[Convert.ToInt32(new string(c), 2)]));
        return $"{identity.Attribute("Name")?.Value}_{publisher}!{app}";
    }

    // ─── EA, Ubisoft, Battle.net, Riot and Rockstar ─────────────────────────

    private static IEnumerable<Game> Uninstallers() =>
        from root in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" }
        from hive in new[] { Registry.LocalMachine, Registry.CurrentUser }
        from key in SubKeys(hive, root)
        let game = FromUninstaller(key.Name, key.Get("DisplayName"), key.Get("UninstallString"), key.Get("DisplayIcon"), key.Get("InstallLocation"))
        where game != null && (game.Target.Contains("://") || File.Exists(game.Target))
        select game with { Folder = Folder(key.Get("InstallLocation")) is { Length: > 0 } folder ? folder : Path.GetDirectoryName(game.Icon) ?? "" };

    public static Game? FromUninstaller(string key, string name, string uninstall, string icon, string folder)
    {
        icon = Regex.Replace(icon, @",\s*-?\d+$", "").Trim('"');
        if (name == "") return null;

        if (key.StartsWith("Uplay Install ")) return new Game(key, name, $"uplay://launch/{key[14..]}/0", Icon: icon);

        bool hasExe = icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        if (uninstall.Contains("EAInstaller", StringComparison.OrdinalIgnoreCase) && hasExe) return new Game(key, name, icon);
        if (uninstall.Contains("Blizzard Uninstaller.exe") && !uninstall.Contains("--uid=battle.net") && hasExe) return new Game(key, name, icon);

        var riot = Regex.Match(uninstall, "^\"?(.+RiotClientServices\\.exe)\"? --uninstall-product=(\\S+) --uninstall-patchline=(\\S+)");
        if (riot.Success)
            return new Game(key, name, riot.Groups[1].Value, $"--launch-product={riot.Groups[2].Value} --launch-patchline={riot.Groups[3].Value}", icon);

        var rockstar = Regex.Match(uninstall, "^\"?(.+\\\\Launcher\\.exe)\"? .*-uninstall=");
        if (rockstar.Success && folder != "")
            return new Game(key, name, rockstar.Groups[1].Value, $"-launchTitleInFolder \"{folder.Trim('"').TrimEnd('\\')}\"", icon);
        return null;
    }

    private record Entry(string Name, Dictionary<string, string> Values)
    {
        public string Get(string value) => Values.GetValueOrDefault(value, "");
    }

    private static List<Entry> SubKeys(RegistryKey hive, string path)
    {
        using var root = hive.OpenSubKey(path);
        var entries = new List<Entry>();
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var key = root!.OpenSubKey(name);
            if (key == null) continue;
            entries.Add(new(name, key.GetValueNames().ToDictionary(v => v, v => key.GetValue(v)?.ToString() ?? "", StringComparer.OrdinalIgnoreCase)));
        }
        return entries;
    }
}

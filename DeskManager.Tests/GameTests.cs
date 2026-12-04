using System.Xml.Linq;
using DeskManager.Models;
using DeskManager.Services;

namespace DeskManager.Tests;

public class GameTests : TempDirTest
{
    private static Dictionary<string, List<Game>> Found(params Game[] games) => new() { ["steam"] = [.. games] };
    private static Game Steam(int id, string name, bool ready = true) => new($"steam:{id}", name, "steam://x", Ready: ready);
    private static string Link(Game game) => game.Name + ".url";

    [Fact]
    public void Adds_new_games_and_removes_uninstalled_ones()
    {
        var games = new GridData { HiddenGames = [], Items = [new() { Name = "my file" }] };
        var space = new SpaceData { Grids = [games] };

        Assert.True(GameFinder.Update(space, Found(Steam(1, "B"), Steam(2, "A"), Steam(3, "C", ready: false)), Link));
        Assert.Equal(["my file", "A", "B"], games.Items.Select(i => i.Name));
        Assert.False(GameFinder.Update(space, Found(Steam(1, "B"), Steam(2, "A", ready: false)), Link)); // updating, still installed
        Assert.True(GameFinder.Update(space, Found(Steam(2, "A")), Link));
        Assert.Equal(["my file", "A"], games.Items.Select(i => i.Name));
    }

    [Fact]
    public void Keeps_games_the_person_moved_or_removed_and_launchers_that_cannot_be_read()
    {
        var games = new GridData { HiddenGames = ["steam:1"] };
        var other = new GridData { Items = [new() { Game = "steam:2" }, new() { Game = "epic:x" }] };
        Assert.False(GameFinder.Update(new SpaceData { Grids = [games, other] }, Found(Steam(1, "A"), Steam(2, "B")), Link));
        Assert.Equal(2, other.Items.Count);
    }

    [Fact]
    public void Own_shortcuts_replace_the_made_ones_and_are_never_removed()
    {
        var games = new GridData { HiddenGames = [], Items = [new() { Name = "A", Path = @"C:\x\A.url", OriginalPath = @"C:\desk\A.url" }] };
        var space = new SpaceData { Grids = [games] };
        GameFinder.Update(space, Found(Steam(1, "A"), Steam(2, "B")), Link);
        Assert.Equal(["steam:1", "steam:2"], games.Items.Select(i => i.Game));

        Assert.True(GameFinder.Replace(games, @"C:\desk\b.url", @"C:\x\b.url"));
        Assert.False(GameFinder.Replace(games, @"C:\desk\other.url", null));
        Assert.Equal(@"C:\x\b.url", games.Items[1].Path);

        GameFinder.Update(space, Found(), Link);
        Assert.Equal(2, games.Items.Count);
    }

    [Fact]
    public void Reads_steam_libraries()
    {
        var apps = Dir("steamapps");
        Write(apps, "libraryfolders.vdf", $"\"0\" {{ \"path\"\t\t\"{Root.Replace(@"\", @"\\")}\" }} \"1\" {{ \"path\" \"Q:\\\\gone\" }}");
        Write(apps, "appmanifest_5.acf", "\"AppState\" { \"appid\" \"5\" \"name\" \"Fish\" \"StateFlags\" \"4\" }");
        var game = Assert.Single(GameFinder.Steam(Root));
        Assert.Equal(("5", "Fish", "steam://rungameid/5", true), (game.Id, game.Name, game.Target, game.Ready));
    }

    [Fact]
    public void Reads_play_times_of_the_steam_account_used_last()
    {
        Write(Dir("userdata/1/config"), "localconfig.vdf", """ "5" { "LastPlayed" "9" "Playtime" "999" } """);
        File.SetLastWriteTimeUtc(Path.Combine(Root, "userdata", "1", "config", "localconfig.vdf"), new DateTime(2020, 1, 1));
        Write(Dir("userdata/2/config"), "localconfig.vdf", """ "apps" { "5" { "LastPlayed" "1795551499" "cloud" { "x" "y" } "Playtime2wks" "1" "Playtime" "419" } "6" { "a" "b" } } """);
        var (last, minutes) = Assert.Single(GameFinder.SteamPlayTimes(Root)).Value;
        Assert.Equal((1795551499, 419), (new DateTimeOffset(last).ToUnixTimeSeconds(), minutes));
    }

    [Fact]
    public void Counts_play_time_where_the_launcher_does_not_tell()
    {
        var steam = new IconItemData { Game = "steam:1", LastOpened = new(2026, 1, 1) };
        var epic = new IconItemData { Game = "epic:f", Minutes = 4 };
        var xbox = new IconItemData { Game = "xbox:Mine_8we!App" };
        var space = new SpaceData { Grids = [new() { Items = [steam, epic, xbox] }] };
        var found = Found(Steam(1, "A") with { LastPlayed = new(2025, 1, 1), Minutes = 70 },
            new("epic:f", "F", "", Folder: @"G:\F"), new("xbox:Mine_8we!App", "M", "", Folder: @"C:\XboxGames\M"));

        Assert.True(GameFinder.UpdatePlayTime(space, found, [@"g:\f\bin\f.exe", @"C:\Program Files\WindowsApps\Mine_1.2_x64__8we\m.exe"]));
        Assert.Equal((70, 5, 1), (steam.Minutes, epic.Minutes, xbox.Minutes));
        Assert.Equal(new(2026, 1, 1), steam.LastOpened);
        Assert.NotNull(epic.LastOpened);
        Assert.False(GameFinder.UpdatePlayTime(space, found, [@"G:\Fox\f.exe"]));
        Assert.Equal("epic:f", Organizer.Sort([epic, xbox], SortMode.MostUsed)[0].Game);
    }

    [Theory]
    [InlineData(6773, "2026-11-25", "WARDOGS, 113 h played, last on November 25")]
    [InlineData(45, "2025-03-02", "WARDOGS, 45 min played, last on March 2, 2025")]
    [InlineData(0, "2026-11-25", "WARDOGS, last played on November 25")]
    [InlineData(0, null, "WARDOGS")]
    public void Describes_the_play_time(int minutes, string? last, string expected) =>
        Assert.Equal(expected, GameFinder.Describe(new() { Name = "WARDOGS", Minutes = minutes, LastOpened = last == null ? null : DateTime.Parse(last) }, new(2026, 12, 4)).Replace("\n", ", "));

    [Fact]
    public void Reads_epic_games_without_extra_content()
    {
        Write(Root, "a.item", """{"DisplayName":"Fortnite","AppName":"Fn","CatalogNamespace":"n","CatalogItemId":"i","InstallLocation":"G:\\F","LaunchExecutable":"f.exe","AppCategories":["games"]}""");
        Write(Root, "b.item", """{"DisplayName":"Extra","AppName":"E","AppCategories":["hidden"]}""");
        Assert.Equal("com.epicgames.launcher://apps/n%3Ai%3AFn?action=launch&silent=true", Assert.Single(GameFinder.Epic(Root)).Target);
    }

    [Fact]
    public void Knows_the_id_of_xbox_games() =>
        Assert.Equal("Microsoft.Game_8wekyb3d8bbwe!App", GameFinder.XboxApp(XDocument.Parse(
            """<Package><Identity Name="Microsoft.Game" Publisher="CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"/><Applications><Application Id="App"/></Applications></Package>""")));

    [Theory]
    [InlineData("Uplay Install 57", "", @"C:\a.ico", "", "uplay://launch/57/0", "")]
    [InlineData("{ea}", @"""C:\Common Files\EAInstaller\BF\Cleanup.exe"" uninstall_game", @"C:\BF\bf.exe,0", "", @"C:\BF\bf.exe", "")]
    [InlineData("Overwatch", @"""C:\Agent\Blizzard Uninstaller.exe"" --uid=pro", @"C:\OW\OW.exe", "", @"C:\OW\OW.exe", "")]
    [InlineData("Riot", @"""C:\Riot\RiotClientServices.exe"" --uninstall-product=valorant --uninstall-patchline=live", "", "", @"C:\Riot\RiotClientServices.exe", "--launch-product=valorant --launch-patchline=live")]
    [InlineData("{gta}", @"""C:\R\Launcher.exe"" -enableFullMode -uninstall=gta5", "", @"D:\GTA V\", @"C:\R\Launcher.exe", @"-launchTitleInFolder ""D:\GTA V""")]
    public void Recognizes_games_by_their_uninstaller(string key, string uninstall, string icon, string folder, string target, string args)
    {
        var game = GameFinder.FromUninstaller(key, "Name", uninstall, icon, folder);
        Assert.Equal((target, args), (game?.Target, game?.Args));
    }

    [Theory]
    [InlineData("Battle.net", @"""C:\Agent\Blizzard Uninstaller.exe"" --lang=deDE --uid=battle.net", @"C:\Battle.net\Battle.net.exe")]
    [InlineData("Rockstar Games Launcher", @"""C:\R\Launcher\uninstall.exe"" -enableFullMode -uninstall=launcher", @"C:\R\Launcher\Launcher.exe")]
    [InlineData("EA app", @"""C:\EA Desktop\EAUninstall.exe"" /uninstall", @"C:\EAappInstaller.exe,0")]
    public void Ignores_the_launchers_themselves(string key, string uninstall, string icon) =>
        Assert.Null(GameFinder.FromUninstaller(key, "Name", uninstall, icon, @"C:\x"));
}

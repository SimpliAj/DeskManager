using System.Text;
using DeskManager.Models;
using DeskManager.Services;

namespace DeskManager.Tests;

public class OrganizerTests : TempDirTest
{
    [Theory]
    [InlineData("cv.PDF", "Documents")]
    [InlineData("photo.heic", "Pictures")]
    [InlineData("clip.mp4", "Videos")]
    [InlineData("song.flac", "Music")]
    [InlineData("backup.7z", "Archives")]
    [InlineData("tool.exe", "Apps")]
    [InlineData("thing.xyz", "Other")]
    [InlineData("film.mkv.part", null)]
    [InlineData("setup.crdownload", null)]
    [InlineData("~$report.docx", null)]
    [InlineData("desktop.ini", null)]
    public void Sorts_files_by_type(string name, string? expected) =>
        Assert.Equal(expected, Organizer.CategoryOf(Write(Root, name)));

    [Fact]
    public void Folders_have_their_own_category() => Assert.Equal("Folders", Organizer.CategoryOf(Dir("stuff")));

    [Fact]
    public void Recognizes_game_shortcuts_by_where_they_point()
    {
        var game = Path.Combine(Root, "a.lnk");
        File.WriteAllBytes(game, Encoding.Unicode.GetBytes(@"xD:\SteamLibrary\steamapps\common\Game\game.exe"));
        Assert.Equal("Games", Organizer.CategoryOf(game));
        Assert.Equal("Games", Organizer.CategoryOf(Write(Root, "b.url", "[InternetShortcut]\nURL=steam://rungameid/10")));
        Assert.Equal("Links", Organizer.CategoryOf(Write(Root, "c.url", "[InternetShortcut]\nURL=https://example.com")));
        Assert.Equal("Apps", Organizer.CategoryOf(Write(Root, "d.lnk", @"C:\Program Files\App\app.exe")));
    }

    [Fact]
    public void Sorts_by_use()
    {
        IconItemData a = new() { Name = "a", Opened = 1, LastOpened = new(2026, 5, 1) }, b = new() { Name = "b", Opened = 9, LastOpened = new(2026, 1, 1) }, c = new() { Name = "c" };
        string Order(SortMode mode) => string.Join("", Organizer.Sort([c, a, b], mode).Select(i => i.Name));
        Assert.Equal("cab", Order(SortMode.Manual));
        Assert.Equal("abc", Order(SortMode.Name));
        Assert.Equal("bac", Order(SortMode.MostUsed));
        Assert.Equal("cab", Order(SortMode.LeastUsed));
        Assert.Equal("abc", Order(SortMode.RecentlyUsed));
    }
}

public class LayoutStoreTests : TempDirTest
{
    [Fact]
    public void Saved_layouts_point_to_the_place_files_return_to()
    {
        var store = new LayoutStore(Root);
        var item = new IconItemData { Name = "a", Path = @"C:\Items\a.txt", OriginalPath = @"C:\Desktop\a.txt" };
        store.Save("My layout", [new SpaceData { Name = "S", Grids = [new GridData { Items = [item] }] }]);

        Assert.Equal(["My layout"], store.Names);
        Assert.Equal(@"C:\Desktop\a.txt", store.Load("My layout")![0].Grids[0].Items[0].Path);
        Assert.Equal(@"C:\Items\a.txt", item.Path);
    }

    [Fact]
    public void Names_can_contain_any_character()
    {
        var store = new LayoutStore(Root);
        store.Save(@"Work: 50/50 ..\x?", []);
        Assert.Equal([@"Work: 50/50 ..\x?"], store.Names);
        store.Delete(@"Work: 50/50 ..\x?");
        Assert.Empty(store.Names);
    }
}

public class ReleaseInfoTests
{
    private const string Json = """
        [{"tag_name":"v1.0.3","draft":false,"prerelease":false,"html_url":"p1","body":"old","assets":[]},
         {"tag_name":"v1.10.0","draft":false,"prerelease":false,"html_url":"p2","body":"- new","assets":[
            {"name":"notes.txt","browser_download_url":"n","digest":null},
            {"name":"DeskManager-Setup.exe","browser_download_url":"s","digest":"sha256:ab12"}]},
         {"tag_name":"v2.0.0","draft":false,"prerelease":true,"html_url":"p3","body":"","assets":[]},
         {"tag_name":"nightly","draft":false,"prerelease":false,"html_url":"p4","body":null,"assets":[]}]
        """;

    [Fact]
    public void Lists_finished_releases_newest_first()
    {
        var releases = ReleaseInfo.Parse(Json);
        Assert.Equal(["1.10.0", "1.0.3"], releases.Select(r => r.Version.ToString()));
        Assert.Equal(new ReleaseInfo(new(1, 10, 0), "- new", "p2", "s", "ab12"), releases[0]);
    }
}

using DeskManager.Models;
using DeskManager.Services;

namespace DeskManager.Tests;

public abstract class TempDirTest : IDisposable
{
    protected readonly string Root = Directory.CreateTempSubdirectory("deskmanager-test-").FullName;
    protected string Desktop => Dir("Desktop");
    protected string Stored => Dir("Items");

    protected string Dir(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    protected static string Write(string dir, string name, string text = "x")
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose() => Directory.Delete(Root, true);
}

public class ItemStorageTests : TempDirTest
{
    private ItemStorage Storage => new(Stored, Desktop);

    private static AppConfig Config(params IconItemData[] items) =>
        new() { Spaces = [new SpaceData { Grids = [new GridData { Items = [.. items] }] }] };

    private IconItemData Add(string original)
    {
        var item = new IconItemData { Name = "a", OriginalPath = original };
        item.Path = Storage.Store(original)!;
        return item;
    }

    [Fact]
    public void Restore_keeps_a_newer_file_with_the_same_name()
    {
        var original = Write(Desktop, "a.txt", "old");
        var item = Add(original);
        Write(Desktop, "a.txt", "new");

        Assert.True(Storage.Restore(item));

        Assert.Equal("new", File.ReadAllText(original));
        Assert.Equal("old", File.ReadAllText(item.Path));
        Assert.Equal(Desktop, Path.GetDirectoryName(item.Path));
    }

    [Fact]
    public void Restore_keeps_a_newer_folder_with_the_same_name()
    {
        var original = Dir(@"Desktop\Photos");
        Write(original, "old.txt");
        var item = Add(original);
        Write(Dir(@"Desktop\Photos"), "new.txt");

        Assert.True(Storage.Restore(item));

        Assert.True(File.Exists(Path.Combine(original, "new.txt")));
        Assert.True(File.Exists(Path.Combine(item.Path, "old.txt")));
    }

    [Fact]
    public void Files_outside_the_desktop_are_never_moved()
    {
        var doc = Write(Dir("Documents"), "tax.pdf");
        Assert.Null(Storage.Store(doc));
        Assert.True(File.Exists(doc));
    }

    [Fact]
    public void Folders_survive_a_restart()
    {
        var config = Config(Add(Dir(@"Desktop\Photos")));
        Storage.RestoreAll(config.Spaces[0].Grids);
        Storage.HideAll(config);

        var item = config.Spaces[0].Grids[0].Items[0];
        Assert.True(Directory.Exists(item.Path));
        Assert.Equal(Stored, Path.GetDirectoryName(item.Path));
    }

    [Fact]
    public void Files_returned_by_an_older_version_are_picked_up_again()
    {
        var config = Config(new IconItemData
        {
            Name = "a", OriginalPath = Write(Desktop, "a.lnk"), Path = Path.Combine(Stored, "a.lnk")
        });
        Storage.HideAll(config);
        Assert.True(File.Exists(Path.Combine(Stored, "a.lnk")));
        Assert.False(File.Exists(Path.Combine(Desktop, "a.lnk")));
    }

    [Fact]
    public void A_locked_file_is_picked_up_on_the_next_try()
    {
        var item = Add(Write(Desktop, "a.lnk"));
        var config = Config(item);
        Storage.RestoreAll(config.Spaces[0].Grids);
        using (File.Open(item.Path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(Storage.HideAll(config));
        Assert.True(Storage.HideAll(config));
        Assert.Equal(Stored, Path.GetDirectoryName(item.Path));
    }

    [Fact]
    public void Startup_after_a_crash_leaves_a_new_desktop_file_alone()
    {
        var original = Write(Desktop, "a.txt", "old");
        var config = Config(Add(original));
        Write(Desktop, "a.txt", "new");

        Storage.HideAll(config);

        Assert.Equal("new", File.ReadAllText(original));
        Assert.Equal("old", File.ReadAllText(config.Spaces[0].Grids[0].Items[0].Path));
    }

    [Fact]
    public void Restore_uses_the_desktop_when_the_old_place_is_gone()
    {
        var item = Add(Write(Desktop, "a.txt"));
        item.OriginalPath = @"Q:\missing\a.txt";
        Assert.True(Storage.Restore(item));
        Assert.Equal(Path.Combine(Desktop, "a.txt"), item.Path);
    }

    [Fact]
    public void Stored_files_no_grid_knows_about_are_found()
    {
        var known = Add(Write(Desktop, "known.txt"));
        Write(Stored, "lost.txt");

        var orphan = Assert.Single(Storage.FindOrphans(Config(known)));

        Assert.Equal("lost", orphan.Name);
        Assert.Equal(Path.Combine(Desktop, "lost.txt"), orphan.OriginalPath);
    }
}

public class ConfigManagerTests : TempDirTest
{
    [Fact]
    public void A_damaged_config_falls_back_to_the_previous_save()
    {
        var manager = new ConfigManager(Root);
        var config = manager.Load();
        config.Spaces[0].Name = "Mine";
        manager.Save(config);
        manager.Save(config);
        File.WriteAllText(Path.Combine(Root, "config.json"), "{ broken");

        Assert.Equal("Mine", new ConfigManager(Root).Load().Spaces[0].Name);
    }

    [Fact]
    public void An_update_keeps_the_colors_of_an_older_version()
    {
        Write(Root, "config.json", """
            {"Spaces":[{"Id":"1","Name":"A","Grids":[]}],"Theme":{"GridBackground":"#D01A1A2E",
            "TitleBarColor":"#BB0F3460","BorderColor":"#7037474E","TextColor":"#EEE0E0E0"}}
            """);
        Assert.Equal("#D01A1A2E", new ConfigManager(Root).Load().Theme.GridBackground);
    }

    [Fact]
    public void Custom_colors_are_kept()
    {
        Write(Root, "config.json", """{"Spaces":[{"Id":"1"}],"Theme":{"GridBackground":"#FF112233"}}""");
        Assert.Equal("#FF112233", new ConfigManager(Root).Load().Theme.GridBackground);
    }
}

public class GridTabsTests
{
    private readonly GridData _a = new() { Id = "a", X = 1 }, _b = new() { Id = "b", X = 2 }, _c = new() { Id = "c", X = 3 };
    private readonly SpaceData _space;

    public GridTabsTests() => _space = new SpaceData { Grids = [_a, _b, _c] };

    private string Ids(GridData root) => string.Join("", GridTabs.Tabs(_space, root).Select(g => g.Id));

    [Fact]
    public void Grouping_a_grid_brings_its_tabs_along()
    {
        GridTabs.Group(_space, _b, _c);
        GridTabs.Group(_space, _a, _b);
        Assert.Equal("abc", Ids(_a));
        Assert.Equal([_a], GridTabs.Roots(_space));
    }

    [Fact]
    public void Removing_the_first_tab_keeps_the_others_in_place()
    {
        GridTabs.Group(_space, _a, _b);
        GridTabs.Group(_space, _a, _c);
        GridTabs.Remove(_space, _a);
        Assert.Equal([_b], GridTabs.Roots(_space));
        Assert.Equal("bc", Ids(_b));
        Assert.Equal(1, _b.X);
    }

    [Fact]
    public void Tabs_can_be_put_in_any_order()
    {
        GridTabs.Group(_space, _a, _b);
        GridTabs.Group(_space, _a, _c);
        GridTabs.Move(_space, _a, _a, 2);
        Assert.Equal("bca", Ids(_a));
        GridTabs.Move(_space, _a, _c, 0);
        Assert.Equal("cba", Ids(_a));
        GridTabs.Move(_space, _a, _a, 1);
        Assert.Equal("cab", Ids(_a));
    }

    [Fact]
    public void Order_of_the_tabs_survives_removing_one()
    {
        GridTabs.Group(_space, _a, _b);
        GridTabs.Group(_space, _a, _c);
        GridTabs.Move(_space, _a, _a, 1);
        GridTabs.Detach(_space, _b);
        Assert.Equal("ac", Ids(_a));
        GridTabs.Move(_space, _a, _a, 1);
        GridTabs.Detach(_space, _a);
        Assert.Equal("c", Ids(_c));
        GridTabs.Group(_space, _a, _b);
        Assert.Equal("ab", Ids(_a));
    }

    [Fact]
    public void Detached_tab_becomes_its_own_grid()
    {
        GridTabs.Group(_space, _a, _b);
        GridTabs.Detach(_space, _b);
        Assert.Equal([_a, _b, _c], GridTabs.Roots(_space));
        Assert.Equal("a", Ids(_a));
    }

    [Fact]
    public void Next_tab_takes_over_the_docked_place()
    {
        (_a.Edge, _a.Places["screen"], _b.Places["screen"]) = (GridEdge.Left, [0, 50], [900, 900]);
        GridTabs.Group(_space, _a, _b);
        GridTabs.Remove(_space, _a);
        Assert.Equal(GridEdge.Left, _b.Edge);
        Assert.Equal<double>([0, 50], _b.Places["screen"]);
    }

    [Fact]
    public void Detached_tab_is_not_docked_anywhere()
    {
        (_b.Edge, _b.Places["screen"]) = (GridEdge.Left, [0, 50]);
        GridTabs.Group(_space, _a, _b);
        GridTabs.Detach(_space, _b);
        Assert.Equal(GridEdge.None, _b.Edge);
        Assert.Empty(_b.Places);
    }

    [Fact]
    public void Grids_whose_parent_was_deleted_become_visible_again()
    {
        _b.ParentGridId = "gone";
        _a.ChildGridIds = ["gone-too"];
        GridTabs.Repair(_space);
        Assert.Equal([_a, _b, _c], GridTabs.Roots(_space));
        Assert.Equal("a", Ids(_a));
    }
}

public class GridContentTests : TempDirTest
{
    [Theory]
    [InlineData("pdf, .JPG;*.png", "a.jpg", true)]
    [InlineData("pdf, .JPG;*.png", "a.png", true)]
    [InlineData("pdf", "a.docx", false)]
    [InlineData("pdf", "pdf", false)]
    [InlineData(null, "a.pdf", false)]
    [InlineData("pdf jpg", "a.jpg", true)]
    [InlineData("*invoice*", "March Invoice 2.pdf", true)]
    [InlineData("pdf, my scan*", "My scan 4.png", true)]
    [InlineData("*invoice*", "offer.pdf", false)]
    public void Matches_file_types(string? types, string file, bool expected) =>
        Assert.Equal(expected, GridContent.MatchesTypes(types, file));

    [Fact]
    public void Lists_folders_first_and_filters_by_name()
    {
        Write(Root, "beta.txt"); Write(Root, "alpha.txt"); Dir("zeta");
        File.SetAttributes(Write(Root, "hidden.txt"), FileAttributes.Hidden);
        Assert.Equal(["zeta", "alpha.txt", "beta.txt"], GridContent.ListFolder(Root, "").Select(Path.GetFileName));
        Assert.Equal(["beta.txt", ], GridContent.ListFolder(Root, "BET").Select(Path.GetFileName));
    }

    [Fact]
    public void Search_also_looks_in_subfolders()
    {
        Write(Dir(@"2025\March"), "invoice.pdf"); Write(Root, "invoice.txt"); Write(Root, "other.txt");
        Assert.Equal(["invoice.txt", "invoice.pdf"], GridContent.SearchFolder(Root, "INVO", 10, default).Select(Path.GetFileName));
        Assert.Single(GridContent.SearchFolder(Root, "invo", 1, default));
    }

    [Fact]
    public void A_folder_cannot_be_moved_into_itself_or_where_it_already_is()
    {
        var folder = Dir("a"); var inner = Dir(@"a\b"); var file = Write(Root, "f.txt"); Write(Dir("ab"), "x.txt");
        Assert.Equal([file], GridContent.CanGoInto(folder, [folder, inner, file]));
        Assert.Equal([Dir("ab")], GridContent.CanGoInto(folder, [Dir("ab")]));
    }

    [Fact]
    public void Tint_colors_pixels_but_keeps_transparency()
    {
        byte[] px = [255, 255, 255, 120];
        GridContent.Tint(px, r: 200, g: 100, b: 50, strength: 100);
        Assert.Equal<byte>([50, 100, 200, 120], px);
    }

    [Fact]
    public void Tint_at_zero_strength_changes_nothing()
    {
        byte[] px = [10, 20, 30, 255];
        GridContent.Tint(px, 200, 100, 50, 0);
        Assert.Equal<byte>([10, 20, 30, 255], px);
    }
}

public class FitRowsTests
{
    [Theory]
    [InlineData(60, 54)]    // closest row
    [InlineData(100, 108)]
    [InlineData(230, 216)]  // space for rows to come
    [InlineData(10, 54)]
    public void Height_ends_below_a_row(double wanted, double expected) =>
        Assert.Equal(expected, GridContent.FitRows([54, 108], wanted, 20));

    [Fact]
    public void Height_never_gets_too_small() => Assert.Equal(108, GridContent.FitRows([54], 10, 80));
}

public class RecentFilesTests : TempDirTest
{
    [Fact]
    public void Newest_files_come_first()
    {
        string a = Dir("a"), b = Dir("b");
        foreach (var (dir, name, age) in new[] { (a, "old.txt", 9), (b, "new.txt", 1), (a, "mid.txt", 5), (a, "half.crdownload", 0) })
        {
            var file = Write(dir, name);
            File.SetCreationTimeUtc(file, DateTime.UtcNow.AddDays(-age));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-age));
        }
        string Names(string filter, int max) => string.Join(" ", GridContent.ListRecent([a, b, Path.Combine(Root, "gone")], filter, max).Select(Path.GetFileNameWithoutExtension));
        Assert.Equal("new mid old", Names("", 9));
        Assert.Equal("new mid", Names("", 2));
        Assert.Equal("old", Names("OLD", 9));
        Assert.Equal("mid old", string.Join(" ", GridContent.ListFolder(a, ".txt", newest: true).Select(Path.GetFileNameWithoutExtension)));
    }
}

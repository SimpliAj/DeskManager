using DeskManager.Models;
using DeskManager.Services;

namespace DeskManager.Tests;

public class OverviewTests : TempDirTest
{
    private static IconItemData Item(string name) => new() { Name = name, Path = name };

    private static GridData Grid(string title, params string[] items) => new() { Title = title, Items = [.. items.Select(Item)] };

    private static List<string> Titles(List<OverviewSection> sections) => sections.Select(s => s.Grid.Title).ToList();

    [Fact]
    public void Lists_grids_in_window_order_with_tabs_after_their_root()
    {
        GridData a = Grid("A", "1"), b = Grid("B", "2"), c = Grid("C", "3");
        b.ParentGridId = a.Id;
        a.ChildGridIds = [b.Id];
        var space = new SpaceData { Grids = [a, c, b] };

        Assert.Equal(["A", "B", "C"], Titles(Overview.Build(space, new OverviewConfig(), "")));
    }

    [Fact]
    public void Skips_empty_grids_unless_asked()
    {
        var folder = Grid("Folder");
        folder.FolderPath = @"C:\Somewhere";
        var space = new SpaceData { Grids = [Grid("Full", "x"), Grid("Empty"), folder] };

        Assert.Equal(["Full"], Titles(Overview.Build(space, new OverviewConfig(), "")));
        var all = Overview.Build(space, new OverviewConfig { ShowEmpty = true }, "");
        Assert.Equal(["Full", "Empty", "Folder"], Titles(all));
        Assert.Empty(all[1].Items);
    }

    [Fact]
    public void Hides_grids_by_id_and_ignores_unknown_ids()
    {
        GridData a = Grid("A", "1"), b = Grid("B", "2"), c = Grid("C", "3");
        var space = new SpaceData { Grids = [a, b, c] };

        Assert.Equal(["A", "C"], Titles(Overview.Build(space, new OverviewConfig { HiddenGrids = [b.Id, "gone"] }, "")));
    }

    [Fact]
    public void Search_also_looks_in_hidden_grids()
    {
        GridData a = Grid("A", "Steam"), b = Grid("B", "Steam Deck");
        var config = new OverviewConfig { HiddenGrids = [b.Id] };
        var space = new SpaceData { Grids = [a, b] };

        Assert.Equal(["A"], Titles(Overview.Build(space, config, "")));
        Assert.Equal(["A", "B"], Titles(Overview.Build(space, config, "steam")));
    }

    [Fact]
    public void Filters_items_by_trimmed_case_insensitive_name()
    {
        var space = new SpaceData { Grids = [Grid("Software", "Obsidian", "OBS Studio", "Steam"), Grid("Games", "Palworld"), Grid("Empty")] };

        var found = Overview.Build(space, new OverviewConfig { ShowEmpty = true }, "  ob ");

        Assert.Equal(["Software"], Titles(found));
        Assert.Equal(["Obsidian", "OBS Studio"], found[0].Items.Select(i => i.Name));
    }

    [Theory]
    [InlineData(1200, 96)]
    [InlineData(2304, 108)]
    [InlineData(700, 88)]
    public void Width_fits_whole_columns_even_with_a_scroll_bar(double room, int tile)
    {
        var (columns, width) = Overview.Fit(room, tile);
        double panel = width - 50 - 17; // padding and a visible scroll bar
        Assert.True(width <= Math.Max(room, 4 * (tile + 10) + Overview.Frame));
        Assert.Equal(columns, (int)(panel / (tile + 10)));
    }

    [Fact]
    public void New_config_defaults()
    {
        File.WriteAllText(Path.Combine(Root, "config.json"), "{\"Spaces\":[]}");
        foreach (var o in new[] { new AppConfig().Overview, new ConfigManager(Root).Load().Overview })
        {
            Assert.True(o.Names && o.Tiles && o.CloseAfterOpen);
            Assert.False(o.ShowEmpty);
            Assert.Equal("M", o.IconSize);
            Assert.Empty(o.HiddenGrids);
        }
        Assert.Equal([28, 36, 48, 36], new[] { "S", "M", "L", "?" }.Select(Overview.IconPixels));
    }
}

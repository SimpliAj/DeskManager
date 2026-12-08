using DeskManager.Models;

namespace DeskManager.Services;

public record OverviewSection(GridData Grid, List<IconItemData> Items);

/// What the overview window shows: one section per grid, in window order.
public static class Overview
{
    public static List<OverviewSection> Build(SpaceData space, OverviewConfig config, string query)
    {
        query = query.Trim();
        return GridTabs.Roots(space)
            .SelectMany(root => GridTabs.Tabs(space, root))
            .Where(grid => query != "" || !config.HiddenGrids.Contains(grid.Id)) // a search looks everywhere
            .Select(grid => new OverviewSection(grid, grid.Items.Where(i => i.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList()))
            .Where(s => s.Items.Count > 0 || (config.ShowEmpty && query == ""))
            .ToList();
    }

    /// Padding of the window (25 each side) plus room for the scroll bar.
    public const int Frame = 50 + 18;

    /// Whole columns of tiles (each tile plus a 10 px gap), so no gap is left on the right.
    public static (int Columns, double Width) Fit(double room, int tile)
    {
        int columns = Math.Max(4, (int)((room - Frame) / (tile + 10)));
        return (columns, columns * (tile + 10) + Frame);
    }

    public static int IconPixels(string size) => size switch { "S" => 28, "L" => 48, _ => 36 };
}

using DeskManager.Models;

namespace DeskManager.Services;

/// Tab relations between grids: one root grid owns the window, the others are its tabs.
public static class GridTabs
{
    public static List<GridData> Roots(SpaceData space) =>
        space.Grids.Where(g => g.ParentGridId == null).ToList();

    public static List<GridData> Tabs(SpaceData space, GridData root) =>
        [root, .. root.ChildGridIds.Select(id => space.Grids.First(g => g.Id == id))];

    public static void Group(SpaceData space, GridData target, GridData moved)
    {
        foreach (var grid in Tabs(space, moved))
        {
            grid.ParentGridId = target.Id;
            grid.ChildGridIds = [];
            target.ChildGridIds.Add(grid.Id);
        }
    }

    public static void Detach(SpaceData space, GridData grid)
    {
        if (grid.ParentGridId != null)
        {
            space.Grids.First(g => g.Id == grid.ParentGridId).ChildGridIds.Remove(grid.Id);
            grid.ParentGridId = null;
            Free(grid);
            return;
        }
        if (grid.ChildGridIds.Count == 0) return;

        // The next tab takes over the window.
        var heir = space.Grids.First(g => g.Id == grid.ChildGridIds[0]);
        (heir.X, heir.Y, heir.Width, heir.Height, heir.Collapsed) =
            (grid.X, grid.Y, grid.Width, grid.Height, grid.Collapsed);
        (heir.Edge, heir.Places) = (grid.Edge, grid.Places);
        heir.ParentGridId = null;
        heir.ChildGridIds = grid.ChildGridIds.Skip(1).ToList();
        foreach (var g in space.Grids.Where(g => heir.ChildGridIds.Contains(g.Id)))
            g.ParentGridId = heir.Id;
        grid.ChildGridIds = [];
        Free(grid);
    }

    private static void Free(GridData grid) => (grid.Edge, grid.Places) = (GridEdge.None, []);

    public static void Remove(SpaceData space, GridData grid)
    {
        Detach(space, grid);
        space.Grids.Remove(grid);
    }

    /// Fixes relations older versions left broken, so no grid stays invisible.
    public static void Repair(SpaceData space)
    {
        foreach (var grid in space.Grids)
        {
            var parent = space.Grids.FirstOrDefault(g => g.Id == grid.ParentGridId && g != grid);
            if (parent == null || parent.ParentGridId != null) grid.ParentGridId = null;
        }
        foreach (var grid in space.Grids)
        {
            var children = space.Grids.Where(g => g.ParentGridId == grid.Id).Select(g => g.Id).ToList();
            grid.ChildGridIds = [.. grid.ChildGridIds.Where(children.Contains).Union(children)];
        }
    }
}

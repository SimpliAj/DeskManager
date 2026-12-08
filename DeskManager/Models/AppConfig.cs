namespace DeskManager.Models;

public class AppConfig
{
    public List<SpaceData> Spaces { get; set; } = [];
    public string ActiveSpaceId { get; set; } = "";
    public ThemeConfig Theme { get; set; } = new();
    /// Looks the person saved, by name.
    public Dictionary<string, ThemeConfig> Themes { get; set; } = [];
    public bool NotificationsEnabled { get; set; } = true;
    public bool LockGrids { get; set; }

    public bool Privacy { get; set; }
    public bool PrivacyNames { get; set; } = true;
    public bool PrivacyIcons { get; set; } = true;
    public bool PrivacyTitles { get; set; }
    public bool PrivacyDesktop { get; set; } = true;

    /// Where the Recycle Bin was before it was hidden. Windows forgets it.
    public int[]? RecycleBinAt { get; set; }

    public bool SingleClick { get; set; }

    /// Docked grids open with a click instead of when the cursor is over them.
    public bool ClickToOpen { get; set; }

    /// Folder grids return to their first folder when the cursor leaves.
    public bool FolderHome { get; set; }

    /// Keep sorting new desktop files into grids by category.
    public bool AutoOrganize { get; set; }

    /// Category name → grid id. "" = a new grid, "-" = leave these files on the desktop.
    public Dictionary<string, string> Categories { get; set; } = [];

    /// Action name → keys, e.g. "Ctrl+Alt+Space". "" = no shortcut.
    public Dictionary<string, string> Hotkeys { get; set; } = [];

    public bool CheckForUpdates { get; set; } = true;
    public bool InstallUpdates { get; set; }
    public string SkippedVersion { get; set; } = "";
    public string LastVersion { get; set; } = "";

    public OverviewConfig Overview { get; set; } = new();
}

public class OverviewConfig
{
    public bool Names { get; set; } = true;
    /// S, M or L.
    public string IconSize { get; set; } = "M";
    public bool Tiles { get; set; } = true;
    public bool ShowEmpty { get; set; }
    public bool CloseAfterOpen { get; set; } = true;
    /// Ids of grids left out of the overview.
    public List<string> HiddenGrids { get; set; } = [];
}

public class SpaceData
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "Space 1";
    public List<GridData> Grids { get; set; } = [];
}

public record ThemeConfig
{
    public string GridBackground { get; set; } = "#D9262B31";
    public string TitleBarColor  { get; set; } = "#F0313840";
    public string BorderColor    { get; set; } = "#40AEBBC7";
    public string TextColor      { get; set; } = "#FFF1F4F6";
    /// Light or dark colors, following Windows. The colors above are kept for when this is off.
    public bool MatchWindows { get; set; }

    public double CornerRadius   { get; set; } = 8;
    public int    IconSize       { get; set; } = 40;

    /// Empty = icons keep their own colors.
    public string IconTint       { get; set; } = "";
    public int    TintStrength   { get; set; } = 80;
}

public enum GridEdge { None, Top, Bottom, Left, Right }

public enum SortMode { Manual, Name, MostUsed, LeastUsed, RecentlyUsed, Newest, Type }

public class GridData
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "New grid";
    public double X { get; set; } = 100;
    public double Y { get; set; } = 100;
    public double Width { get; set; } = 220;
    public double Height { get; set; } = 200;
    /// The size was set with Ctrl, so it isn't adjusted to whole rows.
    public bool FreeSize { get; set; }
    public bool Collapsed { get; set; }
    public string? FolderPath { get; set; }
    public List<IconItemData> Items { get; set; } = [];

    public List<string> ChildGridIds { get; set; } = [];
    public string? ParentGridId { get; set; }
    /// Where the grid that owns the window stands among its own tabs.
    public int TabIndex { get; set; }

    public string? Color { get; set; }

    /// Symbol or picture file shown instead of the title. "" = show the title.
    public string Symbol { get; set; } = "";

    /// Set on the grid that shows installed games: the games the person removed from it.
    public List<string>? HiddenGames { get; set; }

    /// null = same as all grids, "" = no tint, otherwise a hex color.
    public string? IconTint { get; set; }

    /// File types collected from the desktop, e.g. "pdf, jpg".
    public string? AutoCollect { get; set; }

    public SortMode Sort { get; set; }
    public bool HideNames { get; set; }
    /// Null: only when the grid has no background.
    public bool? TextShadow { get; set; }
    public bool ListView { get; set; }
    public bool ShowSearch { get; set; }
    public string FolderFilter { get; set; } = "";

    /// Screen edge the grid is docked to. null = saved by a version that didn't store it.
    public GridEdge? Edge { get; set; }

    /// Position per monitor setup: [x, y].
    public Dictionary<string, double[]> Places { get; set; } = [];
}

public class IconItemData
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";

    /// Where the file returns to. null = the item only points at a file that was never moved.
    public string? OriginalPath { get; set; }

    /// Picture or program the icon comes from. null = the file's own icon.
    public string? Icon { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string IconSource => Icon != null && (Icon.Length == 1 || System.IO.File.Exists(Icon.Split('|')[0])) ? Icon : Path;

    /// Set for games that were found automatically, e.g. "steam:322330".
    public string? Game { get; set; }

    /// Time played, for games.
    public int Minutes { get; set; }

    public int Opened { get; set; }
    public DateTime? LastOpened { get; set; }
}

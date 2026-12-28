using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Microsoft.VisualBasic.FileIO;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskManager.Helpers;
using DeskManager.Models;
using DeskManager.Windows;

namespace DeskManager.Services;

public class GridManager
{
    private readonly ConfigManager _configs;
    private readonly ItemStorage _storage;
    private readonly List<GridWindow> _windows = [];
    private readonly HashSet<string> _returned = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> _desktopWatchers = [];
    private readonly string[] _desktops;
    private readonly LayoutStore _layouts;
    private readonly Dictionary<string, (string Label, string Default, Action Run)> _actions;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _gamesTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly Win32Helper.WinEventProc _onForeground; // kept alive for the native hook
    private IntPtr _foregroundHook;
    private HwndSource? _bottomMarker;
    private DrawingOverlay? _dockPreview;
    private bool _peeking;
    private IntPtr _peekedOver;
    private bool _closed;

    public AppConfig Config { get; private set; } = new();
    public string DataDir { get; }
    public bool GridsVisible { get; private set; } = true;
    public bool IconsVisible { get; private set; } = true;
    public bool Raised { get; private set; }
    public IEnumerable<(string Id, string Label)> Actions => _actions.Select(a => (a.Key, a.Value.Label));
    public HashSet<string> BlockedHotkeys { get; } = [];
    public LayoutStore Layouts => _layouts;
    public string DisplayKey => string.Join(" ", System.Windows.Forms.Screen.AllScreens.Select(s => $"{s.Bounds.X},{s.Bounds.Y},{s.Bounds.Width},{s.Bounds.Height}").Order());
    public SpaceData ActiveSpace => Config.Spaces.First(s => s.Id == Config.ActiveSpaceId);

    public event Action? SpacesChanged;
    public event Action<string>? Notified;
    public event Action? SettingsRequested;
    public event Action? SearchRequested;

    public GridManager(string dataDir, string[] desktops)
    {
        DataDir = dataDir;
        _configs = new ConfigManager(dataDir);
        _storage = new ItemStorage(Path.Combine(dataDir, "Items"), desktops);
        _saveTimer.Tick += (_, _) => Save();
        _gamesTimer.Tick += (_, _) => UpdateGames();
        _onForeground = (_, _, _, _, _, _, _) => UpdateLayer();
        _desktops = desktops;
        _layouts = new LayoutStore(Path.Combine(dataDir, "Layouts"));
        foreach (var desktop in desktops.Where(Directory.Exists))
        {
            var watcher = new FileSystemWatcher(desktop);
            watcher.Created += (_, e) => CollectLater(e.FullPath);
            watcher.Renamed += (_, e) => CollectLater(e.FullPath);
            _desktopWatchers.Add(watcher);
        }
        _actions = new()
        {
            ["peek"]   = ("Bring grids in front of your windows", "Ctrl+Alt+Space", TogglePeek),
            ["search"] = ("Open the overview", "Ctrl+Alt+F", () => SearchRequested?.Invoke()),
            ["hide"]   = ("Hide or show grids and icons", "", ToggleAll),
            ["grids"]  = ("Hide or show grids", "", ToggleGrids),
            ["roll"]   = ("Roll up or open all grids", "", ToggleRollUp),
            ["space"]  = ("Next space", "", NextSpace),
            ["privacy"] = ("Turn privacy mode on or off", "", () => SetPrivacy(!Config.Privacy)),
            ["bin"]    = ("Hide or show the Recycle Bin", "Ctrl+Alt+Shift+B", () => ShowRecycleBin(!RecycleBin.Shown || !Win32Helper.DesktopIconsShown)),
            ["grid"]   = ("New grid", "", () => CreateGrid()),
        };
    }

    // ─── Start and exit ─────────────────────────────────────────────────────

    public void Load() => Config = _configs.Load();

    public void Start()
    {
        Load();
        ThemeService.Apply(Config.Theme);

        var orphans = _storage.FindOrphans(Config);
        foreach (var space in Config.Spaces) GridTabs.Repair(space);
        if (orphans.Count > 0)
            ActiveSpace.Grids.Add(new GridData { Title = "Recovered", X = 240, Y = 160, Width = 360, Height = 240, Items = orphans });

        HideFiles();
        Save();

        _bottomMarker = new HwndSource(new HwndSourceParameters("DeskManagerMarker", 0, 0) { WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80 });
        Win32Helper.SetLayer(_bottomMarker.Handle, Win32Helper.HWND_BOTTOM);
        _foregroundHook = Win32Helper.SetWinEventHook(3, 3, IntPtr.Zero, _onForeground, 0, 0, 0);

        if (!IconsShown) Win32Helper.ShowDesktopIcons(false);
        SyncWindows();
        foreach (var watcher in _desktopWatchers) watcher.EnableRaisingEvents = true;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            foreach (var window in _windows) { window.PlaceForDisplay(); window.Refresh(); }
        });

        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && Config.Theme.MatchWindows)
                Application.Current?.Dispatcher.BeginInvoke(ApplyTheme);
        };

        UpdateGames();
        _gamesTimer.Start();

        RegisterHotkeys();
        ComponentDispatcher.ThreadPreprocessMessage += (ref MSG msg, ref bool handled) =>
        {
            if (msg.message != Win32Helper.WM_HOTKEY) return;
            _actions.ElementAt((int)msg.wParam - 1).Value.Run();
            handled = true;
        };
    }

    private async void HideFiles()
    {
        int tries = 0;
        while (!_closed && !_storage.HideAll(Config) && tries++ < 15) await Task.Delay(2000);
        if (tries > 0 && !_closed) SyncWindows();
    }

    /// Puts every file back on the desktop. Safe to call more than once.
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        Win32Helper.UnhookWinEvent(_foregroundHook);
        foreach (var watcher in _desktopWatchers) watcher.Dispose();
        if (!IconsShown) Win32Helper.ShowDesktopIcons(true);
        foreach (var window in _windows) window.SaveGeometry();
        _storage.RestoreAll(Config.Spaces.SelectMany(s => s.Grids));
        Save();
    }

    public void Save()
    {
        _saveTimer.Stop();
        try { _configs.Save(Config); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify($"Couldn't save your settings: {e.Message}"); }
    }

    public void SaveSoon() { _saveTimer.Stop(); if (!_closed) _saveTimer.Start(); }

    public void Notify(string message) => Notified?.Invoke(message);
    public void OpenSettings() => SettingsRequested?.Invoke();

    // ─── Keyboard shortcuts ─────────────────────────────────────────────────

    public string HotkeyOf(string action) => Config.Hotkeys.GetValueOrDefault(action, _actions[action].Default);

    public void SetHotkey(string action, string keys)
    {
        Config.Hotkeys[action] = keys;
        RegisterHotkeys();
        SaveSoon();
    }

    /// Off while the settings record new keys, so pressing a taken shortcut doesn't run it.
    public void RegisterHotkeys(bool on = true)
    {
        BlockedHotkeys.Clear();
        int id = 0;
        foreach (var action in _actions.Keys)
        {
            Win32Helper.UnregisterHotKey(IntPtr.Zero, ++id);
            if (!on || HotkeyOf(action) is not { Length: > 0 } keys) continue;
            var gesture = (KeyGesture)new KeyGestureConverter().ConvertFromInvariantString(keys)!;
            if (!Win32Helper.RegisterHotKey(IntPtr.Zero, id, 0x4000 | (uint)gesture.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(gesture.Key)))
                BlockedHotkeys.Add(action);
        }
    }

    // ─── Windows ────────────────────────────────────────────────────────────

    private void SyncWindows()
    {
        var roots = GridTabs.Roots(ActiveSpace);
        foreach (var window in _windows.Where(w => !roots.Contains(w.Root)).ToList())
        {
            _windows.Remove(window);
            _selected.Remove(window);
            window.Close();
        }
        foreach (var window in _windows) window.Refresh();
        foreach (var root in roots.Where(r => _windows.All(w => w.Root != r)))
        {
            var window = new GridWindow(root, this);
            _windows.Add(window);
            if (GridsVisible) window.Show();
        }
        SaveSoon();
    }

    public IEnumerable<GridWindow> VisibleWindows => _windows.Where(w => w.IsVisible);

    public GridWindow? TabTargetAt(GridWindow moving, Win32Helper.POINT point) =>
        VisibleWindows.FirstOrDefault(w => w != moving && w.TitleContains(point));

    // ─── Moving several grids together ──────────────────────────────────────

    private readonly HashSet<GridWindow> _selected = [];

    public bool IsSelected(GridWindow window) => _selected.Contains(window);

    public void ToggleSelected(GridWindow window)
    {
        if (!_selected.Remove(window)) _selected.Add(window);
        window.ShowSelected(_selected.Contains(window));
    }

    public void ClearSelection()
    {
        foreach (var window in _selected) window.ShowSelected(false);
        _selected.Clear();
    }

    public void MoveSelected(GridWindow leader, int dx, int dy)
    {
        foreach (var window in _selected.Where(w => w != leader)) window.MoveBy(dx, dy);
    }

    public void SaveSelected()
    {
        foreach (var window in _selected) window.SaveGeometry();
    }

    public void HighlightTabTarget(GridWindow? target)
    {
        foreach (var window in _windows) window.SetTabTarget(window == target);
    }

    public void ShowDockPreview(Rect? bar)
    {
        if (bar == null) { _dockPreview?.Hide(); return; }
        _dockPreview ??= new DrawingOverlay();
        if (!_dockPreview.IsVisible) _dockPreview.BeginDraw();
        _dockPreview.UpdateDraw(bar.Value);
    }

    private void UpdateLayer()
    {
        if (_closed) return;
        var active = Win32Helper.GetForegroundWindow();
        Win32Helper.GetWindowThreadProcessId(active, out int pid);
        if (pid == Environment.ProcessId) return;
        if (active != _peekedOver) _peeking = false; // Windows reports the same window again after a click on a grid
        // "Show desktop" raises the desktop a moment after it takes focus.
        Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            ApplyLayer();
            await Task.Delay(200);
            ApplyLayer();
        });
    }

    private void ApplyLayer()
    {
        bool raise = _peeking || Win32Helper.IsBehindDesktop(_bottomMarker!.Handle);
        if (raise == Raised) return;
        Raised = raise;
        foreach (var window in _windows) window.ApplyLayer();
    }

    private void TogglePeek()
    {
        _peeking = !_peeking;
        _peekedOver = Win32Helper.GetForegroundWindow();
        if (_peeking && !GridsVisible) SetVisible(grids: true, icons: IconsVisible);
        ApplyLayer();
    }

    /// A click next to the grids ends peeking.
    public void OnMouseDown(Win32Helper.POINT point)
    {
        foreach (var window in _windows) window.EndRenameOutside(point);
        if (!_peeking) return;
        Win32Helper.GetWindowThreadProcessId(Win32Helper.WindowFromPoint(point), out int pid);
        if (pid == Environment.ProcessId) return;
        _peeking = false;
        ApplyLayer();
    }

    private void SetVisible(bool grids, bool icons)
    {
        if (grids != GridsVisible)
            foreach (var window in _windows)
                if (grids) window.Show(); else window.Hide();
        bool shown = IconsShown;
        GridsVisible = grids;
        IconsVisible = icons;
        if (IconsShown != shown) Win32Helper.ShowDesktopIcons(IconsShown);
    }

    /// Loose desktop icons can't be masked one by one, so privacy mode hides them.
    private bool IconsShown => IconsVisible && !(Config.Privacy && Config.PrivacyDesktop);

    public event Action? PrivacyChanged;

    public void SetPrivacy(bool on) => ChangePrivacy(() => Config.Privacy = on);

    public void ChangePrivacy(Action change)
    {
        bool shown = IconsShown;
        change();
        if (IconsShown != shown) Win32Helper.ShowDesktopIcons(IconsShown);
        foreach (var window in _windows) window.UpdateMask();
        PrivacyChanged?.Invoke();
        SaveSoon();
    }

    public event Action? RecycleBinChanged;

    public async void ShowRecycleBin(bool show)
    {
        if (!show && RecycleBin.GetPosition() is { } at)
        {
            Config.RecycleBinAt = [at.X, at.Y];
            SaveSoon();
        }
        RecycleBin.Shown = show;
        if (show && !Win32Helper.DesktopIconsShown)
        {
            IconsVisible = true;
            Win32Helper.ShowDesktopIcons(IconsShown);
        }
        RecycleBinChanged?.Invoke();

        // Windows takes a moment to add the icon.
        for (int i = 0; show && Config.RecycleBinAt is [var x, var y] && i < 30; i++)
        {
            await Task.Delay(100);
            if (!RecycleBin.Shown) return;
            if (RecycleBin.GetPosition() == null) continue;
            RecycleBin.SetPosition(new(x, y));
            return;
        }
    }

    public void ToggleAll()
    {
        bool show = !GridsVisible;
        SetVisible(show, show);
        if (!show) Notify("Grids and desktop icons are hidden. Ctrl + double-click the desktop to bring them back.");
    }

    public void ToggleGrids()
    {
        SetVisible(!GridsVisible, IconsVisible);
        if (!GridsVisible) Notify("Grids are hidden. Press the shortcut again to bring them back.");
    }

    public void ToggleDesktopIcons()
    {
        SetVisible(GridsVisible, !IconsVisible);
        if (!IconsVisible) Notify("Desktop icons are hidden. Ctrl + right double-click the desktop to bring them back.");
    }

    public void ToggleRollUp() => RollAll(_windows.Any(w => w.StaysOpen));

    public void RollAll(bool rollUp)
    {
        foreach (var window in _windows) window.SetCollapsed(rollUp, pinned: !rollUp);
    }

    // ─── Grids ──────────────────────────────────────────────────────────────

    public void CreateGrid(Rect? area = null)
    {
        var r = area ?? new Rect(240, 160, 300, 220);
        var grid = new GridData { X = r.X, Y = r.Y, Width = Math.Max(140, r.Width - 8), Height = Math.Max(90, r.Height - 12) };
        ActiveSpace.Grids.Add(grid);
        if (!GridsVisible) SetVisible(grids: true, icons: IconsVisible);
        SyncWindows();
        _windows.First(w => w.Root == grid).BeginRename();
    }

    public void DeleteGrid(GridData grid)
    {
        ReturnFiles([grid]);
        GridTabs.Remove(ActiveSpace, grid);
        SyncWindows();
    }

    public void Group(GridData target, GridData moved)
    {
        GridTabs.Group(ActiveSpace, target, moved);
        SyncWindows();
        _windows.First(w => w.Root == target).Select(moved);
    }

    public void Detach(GridData grid, GridWindow from)
    {
        GridTabs.Detach(ActiveSpace, grid);
        (grid.X, grid.Y, grid.Collapsed) = (from.Left + 40, from.Top + 40, false);
        SyncWindows();
    }

    // ─── Items ──────────────────────────────────────────────────────────────

    public void AddFiles(GridData grid, IEnumerable<string> paths, int index)
    {
        foreach (var path in paths.Where(ItemStorage.Exists))
        {
            if (grid.Items.Any(i => Same(i.Path, path) || Same(i.OriginalPath, path))) continue;
            AddItem(grid, path, _storage.Store(path), index++);
        }
        SaveSoon();
    }

    /// Moves or copies files into a real folder. Windows asks before anything is replaced.
    public void PutInFolder(List<string> paths, string folder, bool copy)
    {
        var names = Config.Spaces.SelectMany(s => s.Grids).SelectMany(g => g.Items).Where(i => i.OriginalPath != null && paths.Contains(i.Path))
            .GroupBy(i => i.Path).ToDictionary(g => g.Key, g => Path.GetFileName(g.First().OriginalPath!));
        var thread = new Thread(() =>
        {
            string? error = null;
            foreach (var path in paths)
            {
                var target = Path.Combine(folder, names.GetValueOrDefault(path, Path.GetFileName(path)));
                try
                {
                    const UIOption ui = UIOption.AllDialogs;
                    const UICancelOption cancel = UICancelOption.DoNothing;
                    if (Directory.Exists(path))
                    {
                        if (copy) FileSystem.CopyDirectory(path, target, ui, cancel); else FileSystem.MoveDirectory(path, target, ui, cancel);
                    }
                    else if (copy) FileSystem.CopyFile(path, target, ui, cancel);
                    else FileSystem.MoveFile(path, target, ui, cancel);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException) { error = $"Couldn't put {Path.GetFileName(target)} into the folder: {e.Message}"; }
            }
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (error != null) Notify(error);
                foreach (var grid in Config.Spaces.SelectMany(s => s.Grids))
                    grid.Items.RemoveAll(i => paths.Contains(i.Path) && !ItemStorage.Exists(i.Path));
                SyncWindows();
            });
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static void AddItem(GridData grid, string path, string? stored, int index)
    {
        if (GameFinder.Replace(grid, path, stored)) return;
        grid.Items.Insert(Math.Min(index, grid.Items.Count), new IconItemData
        {
            Name = DisplayName(path), Path = stored ?? path, OriginalPath = stored == null ? null : path
        });
    }

    public void Open(IconItemData item)
    {
        item.Opened++;
        item.LastOpened = DateTime.Now;
        SaveSoon();
        Launch(item.Path);
    }

    /// Shows the terminal of an open session, or continues the session in a new one.
    public void OpenSession(AiSession session)
    {
        if (session.Pid != 0)
        {
            if (!Win32Helper.ShowTerminal(session.Pid)) Notify("This session is already open in another window.");
        }
        else if (SessionFinder.Start(session) is { } error) Notify(error);
    }

    public void Launch(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" }); }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { } // the person cancelled the admin prompt
        catch (Exception e) when (e is Win32Exception or IOException) { Notify($"Couldn't open {Path.GetFileName(path)}: {e.Message}"); }
    }

    /// Creates the link on the desktop first, so it is handled like any other file.
    public void AddWebLink(GridData grid, Uri uri)
    {
        var path = Path.Combine(_desktops[0], uri.Host.Replace("www.", "") + ".url");
        for (int n = 2; ItemStorage.Exists(path); n++) path = Path.Combine(_desktops[0], $"{uri.Host} ({n}).url");
        _returned.Add(path); // not a file to sort automatically
        File.WriteAllText(path, $"[InternetShortcut]\r\nURL={uri.AbsoluteUri}\r\n");
        AddFiles(grid, [path], grid.Items.Count);
    }

    public bool RemoveItem(GridData grid, IconItemData item)
    {
        if (!_storage.Restore(item))
        {
            Notify($"{item.Name} is in use. Close it, then try again.");
            return false;
        }
        if (item.OriginalPath != null) _returned.Add(item.OriginalPath);
        grid.Items.Remove(item);
        if (item.Game != null) GamesGrid?.HiddenGames!.Add(item.Game);
        SaveSoon();
        return true;
    }

    private void ReturnFiles(List<GridData> grids)
    {
        _storage.RestoreAll(grids);
        foreach (var item in grids.SelectMany(g => g.Items))
            if (item.OriginalPath != null) _returned.Add(item.OriginalPath);
    }

    public static string DisplayName(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url" or ".exe"
            ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// Waits a moment so downloads can finish and new files can be named.
    private void CollectLater(string path) => Application.Current?.Dispatcher.InvokeAsync(async () =>
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(4000);
            if (_closed || _returned.Contains(path) || !File.Exists(path)) return;
            var grid = ActiveSpace.Grids.FirstOrDefault(g => g.FolderPath == null && GridContent.MatchesTypes(g.AutoCollect, path))
                       ?? (Config.AutoOrganize && Organizer.CategoryOf(path) is { } category ? GridFor(category) : null);
            if (grid == null) return;
            if (_storage.Store(path) is not { } stored) continue;

            AddItem(grid, path, stored, grid.Items.Count);
            SyncWindows();
            return;
        }
    });

    // ─── Games ──────────────────────────────────────────────────────────────

    public GridData? GamesGrid => ActiveSpace.Grids.FirstOrDefault(g => g.HiddenGames != null);

    public void ShowGames(bool show)
    {
        if (!show && GamesGrid is { } grid) DeleteGrid(grid);
        if (!show || GamesGrid != null) return;
        var spot = FreeSpot(new Size(348, 272));
        ActiveSpace.Grids.Add(new GridData { Title = "Installed games", X = spot.X, Y = spot.Y, Width = 340, Height = 260, Sort = SortMode.Name, HiddenGames = [] });
        SyncWindows();
        UpdateGames();
    }

    public bool ShowsFolder(string folder) => ActiveSpace.Grids.Any(g => g.FolderPath == folder);

    public void ShowFolder(string folder, string title, bool show)
    {
        if (!show)
            foreach (var grid in ActiveSpace.Grids.Where(g => g.FolderPath == folder).ToList()) DeleteGrid(grid);
        if (!show || ShowsFolder(folder)) return;
        var spot = FreeSpot(new Size(348, 272));
        ActiveSpace.Grids.Add(new GridData { Title = title, X = spot.X, Y = spot.Y, Width = 340, Height = 260, Sort = SortMode.Newest, FolderPath = folder, ListView = folder == GridContent.Sessions });
        SyncWindows();
    }

    private async void UpdateGames()
    {
        if (GamesGrid == null) return;
        var (found, running) = await Task.Run(() => (GameFinder.Find(), Win32Helper.RunningPrograms()));
        if (_closed) return;
        string? MakeShortcut(Game game) => Shortcut.Create(game, Path.Combine(DataDir, "Games", game.Id.Split(':')[0]));
        bool changed = GameFinder.Update(ActiveSpace, found, MakeShortcut) | GameFinder.AddMissingIcons(ActiveSpace, found, MakeShortcut);
        bool played = GameFinder.UpdatePlayTime(ActiveSpace, found, running);
        if (changed || played) SyncWindows();
    }

    // ─── Organize ───────────────────────────────────────────────────────────

    /// Files lying on the desktop, by category.
    public ILookup<string, string> DesktopFiles() => _desktops.Where(Directory.Exists)
        .SelectMany(d => GridContent.ListFolder(d, ""))
        .Select(p => (Path: p, Category: Organizer.CategoryOf(p)))
        .Where(f => f.Category != null).ToLookup(f => f.Category!, f => f.Path);

    public GridData? TargetOf(string category)
    {
        var id = Config.Categories.GetValueOrDefault(category, "");
        return Config.Spaces.SelectMany(s => s.Grids).FirstOrDefault(g => g.Id == id)
               ?? (id == "-" ? null : (category == "Games" ? GamesGrid : null) ?? ActiveSpace.Grids.FirstOrDefault(g => g.FolderPath == null && g.Title.Equals(category, StringComparison.OrdinalIgnoreCase)));
    }

    private GridData? GridFor(string category)
    {
        if (Config.Categories.GetValueOrDefault(category) == "-") return null;
        var grid = TargetOf(category);
        if (grid == null)
        {
            var spot = FreeSpot(new Size(348, 232));
            grid = new GridData { Title = category, X = spot.X, Y = spot.Y, Width = 340, Height = 220 };
            ActiveSpace.Grids.Add(grid);
        }
        Config.Categories[category] = grid.Id;
        return grid;
    }

    /// First place without another grid, starting at the top right.
    private Point FreeSpot(Size size)
    {
        var area = SystemParameters.WorkArea;
        var taken = GridTabs.Roots(ActiveSpace).Select(g => new Rect(g.X, g.Y, g.Width + 8, g.Height + 12)).ToList();
        for (double x = area.Right - size.Width - 24; x > area.Left; x -= 20)
            for (double y = area.Top + 24; y + size.Height < area.Bottom - 24; y += 20)
                if (!taken.Any(t => t.IntersectsWith(new Rect(new Point(x, y), size)))) return new Point(x, y);
        return new Point(area.Left + 60 + taken.Count * 24, area.Top + 60 + taken.Count * 24);
    }

    public const string UndoLayout = "Before organizing";

    /// Returns how many files were sorted and how many had to stay.
    public (int Moved, int Stayed) OrganizeDesktop()
    {
        _layouts.Save(UndoLayout, Config.Spaces);
        int moved = 0, stayed = 0;
        foreach (var category in DesktopFiles())
        {
            if (Config.Categories.GetValueOrDefault(category.Key) == "-") continue;
            foreach (var path in category)
            {
                if (Config.Spaces.SelectMany(s => s.Grids).SelectMany(g => g.Items).Any(i => Same(i.Path, path))) continue;
                if (_storage.Store(path) is not { } stored) { stayed++; continue; }
                var grid = GridFor(category.Key)!;
                AddItem(grid, path, stored, grid.Items.Count);
                moved++;
            }
        }
        SyncWindows();
        Save();
        return (moved, stayed);
    }

    public bool RestoreLayout(string name)
    {
        if (_layouts.Load(name) is not { Count: > 0 } spaces) return false;
        ReturnFiles(Config.Spaces.SelectMany(s => s.Grids).ToList());
        Config.Spaces = spaces;
        foreach (var space in spaces) GridTabs.Repair(space);
        if (spaces.All(s => s.Id != Config.ActiveSpaceId)) Config.ActiveSpaceId = spaces[0].Id;
        HideFiles();
        SwitchSpace(Config.ActiveSpaceId);
        Save();
        return true;
    }

    // ─── Spaces ─────────────────────────────────────────────────────────────

    public void CreateSpace(string name)
    {
        var space = new SpaceData { Name = name };
        Config.Spaces.Add(space);
        SwitchSpace(space.Id);
    }

    public void RenameSpace(SpaceData space, string name)
    {
        space.Name = name;
        SaveSoon();
        SpacesChanged?.Invoke();
    }

    public void DeleteSpace(SpaceData space)
    {
        if (Config.Spaces.Count == 1) return;
        ReturnFiles(space.Grids);
        Config.Spaces.Remove(space);
        SwitchSpace(space.Id == Config.ActiveSpaceId ? Config.Spaces[0].Id : Config.ActiveSpaceId);
    }

    private void NextSpace()
    {
        int next = (Config.Spaces.IndexOf(ActiveSpace) + 1) % Config.Spaces.Count;
        SwitchSpace(Config.Spaces[next].Id);
    }

    public void SwitchSpace(string id)
    {
        Config.ActiveSpaceId = id;
        SyncWindows();
        SpacesChanged?.Invoke();
    }

    // ─── Settings ───────────────────────────────────────────────────────────

    public void ApplyTheme()
    {
        ThemeService.Apply(Config.Theme);
        foreach (var window in _windows) window.Refresh();
        SaveSoon();
    }

    public void Reset()
    {
        ReturnFiles(Config.Spaces.SelectMany(s => s.Grids).ToList());
        Config.Spaces = [new SpaceData { Name = "Default" }];
        Config.Theme = new ThemeConfig();
        ThemeService.Apply(Config.Theme);
        SwitchSpace(Config.Spaces[0].Id);
    }
}

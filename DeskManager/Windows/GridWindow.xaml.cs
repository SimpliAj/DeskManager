using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DeskManager.Helpers;
using DeskManager.Models;
using DeskManager.Services;
using Screen = System.Windows.Forms.Screen;

namespace DeskManager.Windows;

public class GridItem(IconItemData data, string name, string? tip = null) : INotifyPropertyChanged
{
    private ImageSource? _icon;
    private AiSession? _session;

    public IconItemData Data => data;
    public AiSession? Session
    {
        get => _session;
        set { _session = value; PropertyChanged?.Invoke(this, new(nameof(Changed))); PropertyChanged?.Invoke(this, new(nameof(Tip))); }
    }
    public string Name => name;
    public string Tip => _session is not { Tokens: > 0, Id: not "" } ? tip ?? name : $"{tip}\n{ClaudeUsage.Short(_session.Tokens)} tokens written";
    public string Changed => _session != null ? _session.Status : ItemStorage.Exists(data.Path) ? File.GetLastWriteTime(data.Path).ToString("yyyy-MM-dd") : "";
    public double Opacity { get; } = ItemStorage.Exists(data.Path) ? 1 : 0.35;
    public ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; PropertyChanged?.Invoke(this, new(nameof(Icon))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class GridWindow : Window
{
    // Window size = grid size + the transparent margin around it.
    private const double ExtraWidth = 8, ExtraHeight = 12, MinWindowWidth = 140, MinWindowHeight = 100;
    private const int MaxFolderItems = 500;

    private static (GridWindow Window, GridItem Item)? _dragged;

    private readonly GridManager _manager;
    private readonly ObservableCollection<GridItem> _items = [];
    private readonly DispatcherTimer _hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly DispatcherTimer _folderTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _sessionTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private CancellationTokenSource _iconLoad = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private string? _watched;
    private GridData _active;
    private string? _folder; // folder currently shown, may be below _active.FolderPath
    private bool _pinned;    // opened by hand, so it stays open at the screen edge
    private bool _menuOpen;
    private bool _moving;
    private Point? _titlePressedAt;
    private bool _tabPressed;
    private bool _searching;
    private bool _fitted;
    private Point _pressedAt;
    private GridItem? _pressedItem;

    public GridData Root { get; }
    private IntPtr Hwnd => new WindowInteropHelper(this).Handle;
    private GridEdge Docked => Root.Edge ?? GridEdge.None;
    private bool Vertical => Docked is GridEdge.Left or GridEdge.Right;
    private double Scale => PresentationSource.FromVisual(this)?.CompositionTarget.TransformFromDevice.M11 ?? 1;

    public GridWindow(GridData root, GridManager manager)
    {
        Root = _active = root;
        _manager = manager;
        InitializeComponent();
        ItemList.ItemsSource = _items;
        (Left, Top, Width, Height) = (root.X, root.Y, root.Width + ExtraWidth, root.Height + ExtraHeight);

        _hoverTimer.Tick += (_, _) => FollowCursor();
        _folderTimer.Tick += (_, _) => { _folderTimer.Stop(); ShowItems(); };
        _sessionTimer.Tick += (_, _) => UpdateSessions();
        SourceInitialized += (_, _) =>
        {
            Win32Helper.MakeToolWindow(Hwnd);
            HwndSource.FromHwnd(Hwnd)!.AddHook(WndProc);
            Root.Edge ??= FindEdge(new Rect(Left, Top, Width, root.Collapsed ? 38 : Height));
            PlaceForDisplay();
            _pinned = !root.Collapsed;
            _hoverTimer.IsEnabled = Docked != GridEdge.None;
            Select(root);
            ApplyLayer();
        };
        Closed += (_, _) => { _hoverTimer.Stop(); _folderTimer.Stop(); _sessionTimer.Stop(); _iconLoad.Cancel(); _watchers.ForEach(w => w.Dispose()); };
    }

    // ─── Position and layer ─────────────────────────────────────────────────

    public void ApplyLayer() => Win32Helper.SetLayer(Hwnd, _manager.Raised ? Win32Helper.HWND_TOPMOST : Win32Helper.HWND_BOTTOM);

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Helper.WM_WINDOWPOSCHANGING && !_manager.Raised)
        {
            var pos = Marshal.PtrToStructure<Win32Helper.WINDOWPOS>(lParam);
            pos.flags &= ~Win32Helper.SWP_NOZORDER;
            pos.hwndInsertAfter = Win32Helper.HWND_BOTTOM;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        else if (msg == Win32Helper.WM_MOVING)
        {
            var rect = Marshal.PtrToStructure<Win32Helper.RECT>(lParam);
            Snap(ref rect);
            Marshal.StructureToPtr(rect, lParam, false);
            Win32Helper.GetCursorPos(out var cursor);
            if (_manager.IsSelected(this))
            {
                Win32Helper.GetWindowRect(Hwnd, out var before);
                _manager.MoveSelected(this, rect.Left - before.Left, rect.Top - before.Top);
                handled = true;
                return 1;
            }
            var target = _manager.TabTargetAt(this, cursor);
            _manager.HighlightTabTarget(target);
            var bounds = new Rect(rect.Left * Scale, rect.Top * Scale, (rect.Right - rect.Left) * Scale, (rect.Bottom - rect.Top) * Scale);
            _manager.ShowDockPreview(target == null ? DockedBar(FindEdge(bounds), bounds) : null);
            handled = true;
            return 1;
        }
        return IntPtr.Zero;
    }

    /// Pulls the window onto screen edges and the edges of other grids.
    private void Snap(ref Win32Helper.RECT r)
    {
        var area = Screen.FromRectangle(System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)).WorkingArea;
        var xs = new List<int>();
        var ys = new List<int>();
        foreach (var other in _manager.VisibleWindows.Where(w => w != this && !_manager.IsSelected(w)))
        {
            Win32Helper.GetWindowRect(other.Hwnd, out var o);
            xs.AddRange([o.Left, o.Right]);
            ys.AddRange([o.Top, o.Bottom]);
        }

        // Screen edges pull from further away, because that is where grids dock.
        int dx = Nearest([area.Left], [area.Right], r.Left, r.Right, 28), dy = Nearest([area.Top], [area.Bottom], r.Top, r.Bottom, 28);
        if (dx == 0 && r.Left != area.Left && r.Right != area.Right) dx = Nearest(xs, xs, r.Left, r.Right, 9);
        if (dy == 0 && r.Top != area.Top && r.Bottom != area.Bottom) dy = Nearest(ys, ys, r.Top, r.Bottom, 9);
        r.Left += dx; r.Right += dx; r.Top += dy; r.Bottom += dy;

        static int Nearest(List<int> startLines, List<int> endLines, int start, int end, int reach) =>
            startLines.Select(l => l - start).Concat(endLines.Select(l => l - end)).Where(d => Math.Abs(d) < reach).OrderBy(Math.Abs).FirstOrDefault();
    }

    private Rect WorkArea()
    {
        var a = Screen.FromHandle(Hwnd).WorkingArea;
        return new Rect(a.X * Scale, a.Y * Scale, a.Width * Scale, a.Height * Scale);
    }

    /// Uses the position saved for the connected monitors and makes sure the grid can be reached.
    public void PlaceForDisplay()
    {
        if (Root.Places.TryGetValue(_manager.DisplayKey, out var place)) (Left, Top) = (place[0], place[1]);

        var title = new System.Drawing.Rectangle((int)(Left / Scale), (int)(Top / Scale), (int)((Root.Width + ExtraWidth) / Scale), 30);
        if (Screen.AllScreens.Any(s => { var r = System.Drawing.Rectangle.Intersect(s.WorkingArea, title); return r.Width > 40 && r.Height > 10; })) return;
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Root.Width) / 2;
        Top = area.Top + (area.Height - Root.Height) / 2;
    }

    private GridEdge FindEdge(Rect bounds)
    {
        var area = WorkArea();
        return bounds.Bottom >= area.Bottom - 6 ? GridEdge.Bottom
             : bounds.Top <= area.Top + 6       ? GridEdge.Top
             : bounds.Left <= area.Left + 6     ? GridEdge.Left
             : bounds.Right >= area.Right - 6   ? GridEdge.Right
             : GridEdge.None;
    }

    /// Where the rolled-up bar will be if the grid is dropped here.
    private Rect? DockedBar(GridEdge edge, Rect bounds)
    {
        var area = WorkArea();
        double width = Root.Width + ExtraWidth, height = Root.Height + ExtraHeight;
        return edge switch
        {
            GridEdge.Top    => new Rect(bounds.X, area.Top, width, 34),
            GridEdge.Bottom => new Rect(bounds.X, area.Bottom - 34, width, 34),
            GridEdge.Left   => new Rect(area.Left, bounds.Y, 34, height),
            GridEdge.Right  => new Rect(area.Right - 34, bounds.Y, 34, height),
            _ => null
        };
    }

    /// Grids at a screen edge open while the cursor is over them.
    private void FollowCursor()
    {
        if (_moving || _menuOpen || TitleBox.IsVisible || FilterBox.IsKeyboardFocused || Mouse.Captured != null) return;
        Win32Helper.GetCursorPos(out var cursor);
        if (Root.Collapsed)
        {
            if (!_manager.Config.ClickToOpen && Win32Helper.WindowFromPoint(cursor) == Hwnd) SetCollapsed(false, pinned: false);
        }
        else if (!_pinned)
        {
            Win32Helper.GetWindowRect(Hwnd, out var rect);
            if (!rect.Contains(cursor)) SetCollapsed(true, pinned: false);
        }
    }

    public void SetCollapsed(bool collapsed, bool pinned)
    {
        _pinned = pinned;
        Root.Collapsed = collapsed;
        ApplyShape();
        SaveGeometry();
    }

    /// At a screen edge the title bar stays on that edge, so it never moves away from the cursor.
    /// On the left and right it stands upright.
    private void ApplyShape()
    {
        bool open = !Root.Collapsed, locked = _manager.Config.LockGrids;
        var edge = Docked;
        double r = _manager.Config.Theme.CornerRadius, i = Math.Max(0, r - 1), bar = edge == GridEdge.None ? 38 : 34;

        Body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ResizeEdges.Visibility = open && !locked ? Visibility.Visible : Visibility.Collapsed;
        SizeLeft.Visibility   = edge == GridEdge.Left   ? Visibility.Collapsed : Visibility.Visible;
        SizeRight.Visibility  = edge == GridEdge.Right  ? Visibility.Collapsed : Visibility.Visible;
        SizeTop.Visibility    = edge == GridEdge.Top    ? Visibility.Collapsed : Visibility.Visible;
        SizeBottom.Visibility = edge == GridEdge.Bottom ? Visibility.Collapsed : Visibility.Visible;
        SizeCorner.Visibility = edge is GridEdge.Right or GridEdge.Bottom ? Visibility.Collapsed : Visibility.Visible;

        DockPanel.SetDock(TitleBar, edge switch { GridEdge.Left => Dock.Left, GridEdge.Right => Dock.Right, GridEdge.Bottom => Dock.Bottom, _ => Dock.Top });
        TitleBar.LayoutTransform = Vertical ? new RotateTransform(90) : Transform.Identity;
        RollButton.Content = open ^ edge is GridEdge.Bottom or GridEdge.Left ? "\uE70E" : "\uE70D";

        // The docked side sits flush against the screen edge.
        Frame.Margin = new(edge == GridEdge.Left ? 0 : 4, edge == GridEdge.Top ? 0 : 4, edge == GridEdge.Right ? 0 : 4, edge == GridEdge.Bottom ? 0 : 4);
        Frame.CornerRadius = edge switch
        {
            GridEdge.Left => new(0, r, r, 0), GridEdge.Right => new(r, 0, 0, r),
            GridEdge.Top => new(0, 0, r, r), GridEdge.Bottom => new(r, r, 0, 0), _ => new(r)
        };
        TitleBar.CornerRadius = (edge, open) switch
        {
            (GridEdge.None, true) => new(i, i, 0, 0),
            (GridEdge.None, false) => new(i),
            (_, true) => new(0),
            (GridEdge.Left or GridEdge.Bottom, _) => new(i, i, 0, 0),
            _ => new(0, 0, i, i)
        };

        double width  = open || !Vertical ? Root.Width + ExtraWidth : bar;
        double height = open || Vertical ? Root.Height + ExtraHeight : bar;
        var area = WorkArea();
        Place(edge switch { GridEdge.Left => area.Left, GridEdge.Right => area.Right - width, _ => Left },
              edge switch { GridEdge.Top => area.Top, GridEdge.Bottom => area.Bottom - height, _ => Top }, width, height);
        if (open && !_fitted) Dispatcher.BeginInvoke(FitOnce, DispatcherPriority.ContextIdle);
    }

    /// Moves and resizes in one step, so grids on the right and bottom edge don't jump.
    private void Place(double left, double top, double width, double height) =>
        Win32Helper.MoveWindow(Hwnd, (int)Math.Round(left / Scale), (int)Math.Round(top / Scale), (int)Math.Round(width / Scale), (int)Math.Round(height / Scale), true);

    public void SaveGeometry()
    {
        // Saved as if open, so the grid comes back on the same monitor.
        var area = WorkArea();
        Root.X = Docked == GridEdge.Right ? area.Right - Root.Width - ExtraWidth : Left;
        Root.Y = Docked == GridEdge.Bottom ? area.Bottom - Root.Height - ExtraHeight : Top;
        Root.Places[_manager.DisplayKey] = [Root.X, Root.Y];
        _manager.SaveSoon();
    }

    public void MoveBy(int dx, int dy)
    {
        Win32Helper.GetWindowRect(Hwnd, out var r);
        Win32Helper.MoveWindow(Hwnd, r.Left + dx, r.Top + dy, r.Right - r.Left, r.Bottom - r.Top, true);
    }

    public void ShowSelected(bool on)
    {
        if (on) Frame.BorderBrush = (Brush)FindResource("Label");
        else Frame.SetResourceReference(Border.BorderBrushProperty, "GridBorderBrush");
    }

    private void Resize(object sender, DragDeltaEventArgs e)
    {
        var side = (string)((Thumb)sender).Tag;
        double left = Left, top = Top, width = ActualWidth, height = ActualHeight;
        if (side.Contains('R')) width = Math.Max(MinWindowWidth, width + e.HorizontalChange);
        if (side.Contains('B')) height = Math.Max(MinWindowHeight, height + e.VerticalChange);
        if (side == "L") { width = Math.Max(MinWindowWidth, width - e.HorizontalChange); left += ActualWidth - width; }
        if (side == "T") { height = Math.Max(MinWindowHeight, height - e.VerticalChange); top += ActualHeight - height; }
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (side.Contains('R') || side == "L") width = FitColumns(width);
            if (side.Contains('B') || side == "T") height = FitRows(height);
            if (side == "L") left = Left + ActualWidth - width;
            if (side == "T") top = Top + ActualHeight - height;
        }
        Place(left, top, width, height);
    }

    /// The closest width that has the same space on both sides of the icons.
    private double FitColumns(double width)
    {
        if (_active.ListView) return width;
        double cell = (double)Resources["ItemWidth"] + 2, frame = ActualWidth - Scroller.ActualWidth + 2 * Scroller.Padding.Left + 1;
        return frame + cell * Math.Max(Math.Max(1, Math.Ceiling((MinWindowWidth - frame) / cell)), Math.Round((width - frame) / cell));
    }

    /// The closest height that doesn't cut through a row.
    private double FitRows(double height)
    {
        double frame = ActualHeight - Scroller.ActualHeight + 2 * Scroller.Padding.Top + 1;
        var rows = _items.Select(i => (UIElement)ItemList.ItemContainerGenerator.ContainerFromItem(i))
            .Select(c => VisualTreeHelper.GetOffset(c).Y + c.RenderSize.Height).Distinct().ToList();
        return rows.Count == 0 ? height : frame + GridContent.FitRows(rows, height - frame, MinWindowHeight - frame);
    }

    /// Adjusts the grid to whole rows and columns when it's first seen, e.g. after the icon size was changed.
    private void FitOnce()
    {
        if (_fitted || Root.FreeSize || Root.Collapsed || _active != Root || _items.Count == 0 || _moving || Mouse.Captured != null || !Scroller.IsVisible) return;
        _fitted = true;
        Root.Width = FitColumns(ActualWidth) - ExtraWidth;
        ApplyShape();
        UpdateLayout(); // the rows depend on the number of columns
        Root.Height = FitRows(ActualHeight) - ExtraHeight;
        ApplyShape();
        SaveGeometry();
    }

    private void ResizeDone(object sender, DragCompletedEventArgs e)
    {
        Root.FreeSize = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        (Root.Width, Root.Height) = (ActualWidth - ExtraWidth, ActualHeight - ExtraHeight);
        SaveGeometry();
    }

    // ─── Title bar and tabs ─────────────────────────────────────────────────

    public bool TitleContains(Win32Helper.POINT point)
    {
        var p = TitleBar.PointFromScreen(new Point(point.X, point.Y));
        return p.X >= 0 && p.Y >= 0 && p.X < TitleBar.ActualWidth && p.Y < TitleBar.ActualHeight;
    }

    public void SetTabTarget(bool on)
    {
        TitleBar.BorderBrush = (Brush)FindResource("Label");
        TitleBar.BorderThickness = new Thickness(on ? 2 : 0);
    }

    public void Refresh() => Select(_manager.ActiveSpace.Grids.Contains(_active) && (_active == Root || _active.ParentGridId == Root.Id) ? _active : Root, keepFolder: true);

    public void Select(GridData grid) => Select(grid, keepFolder: false);

    private void Select(GridData grid, bool keepFolder)
    {
        if (!keepFolder || grid != _active || grid.FolderPath == null || _folder?.StartsWith(grid.FolderPath) != true)
            _folder = grid.FolderPath;
        bool changed = !keepFolder || grid != _active;
        _active = grid;
        if (changed) FilterBox.Text = grid.FolderFilter;
        ApplyShape();
        ShowTabs();
        WatchFolder();
        ShowItems();
    }

    private void ShowTabs()
    {
        TabBar.Children.Clear();
        var tabs = GridTabs.Tabs(_manager.ActiveSpace, Root);
        foreach (var grid in tabs)
        {
            bool filled = tabs.Count > 1 && grid == _active;
            bool glyph = grid.Symbol.Length == 1, picture = grid.Symbol.Length > 1 && File.Exists(grid.Symbol);
            var text = new TextBlock
            {
                Text = glyph ? grid.Symbol : grid.Title, FontSize = glyph ? 15 : 12, FontWeight = FontWeights.SemiBold, MaxWidth = tabs.Count > 1 ? 130 : 600,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            };
            if (filled && grid.Color != null) text.Foreground = (Brush)FindResource("Ground");
            else text.SetResourceReference(TextBlock.ForegroundProperty, "GridTextBrush");

            if (glyph)
            {
                text.FontFamily = (FontFamily)FindResource("IconFont");
                text.FontWeight = FontWeights.Normal;
            }
            FrameworkElement label = text;
            if (picture)
            {
                var image = new Image { Width = 18, Height = 18 };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                IconHelper.Load(grid.Symbol, 36, "", 0, CancellationToken.None, icon => image.Source = icon);
                label = image;
            }
            // The title bar stands upright at the sides, the symbol shouldn't lie down.
            if (Vertical && (glyph || picture)) label.LayoutTransform = new RotateTransform(-90);

            var content = new StackPanel { Orientation = Orientation.Horizontal };
            if (grid.Color != null && !filled)
                content.Children.Add(new Border { Width = 4, Height = 14, CornerRadius = new(2), Margin = new(0, 0, 6, 0), Background = ThemeService.Brush(grid.Color) });
            content.Children.Add(label);

            var tab = new Border
            {
                Tag = grid, Child = content, CornerRadius = new(4), Padding = new(7, 2, 7, 3), Margin = new(0, 0, 2, 0),
                Background = filled ? ThemeService.Brush(grid.Color ?? "#50808A94") : Brushes.Transparent,
                Opacity = tabs.Count == 1 || filled ? 1 : 0.8, ToolTip = glyph || picture ? grid.Title : null
            };
            TabBar.Children.Add(tab);
        }
    }

    private GridData? TabAt(RoutedEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != TabBar; d = VisualTreeHelper.GetParent(d))
            if (d is Border { Tag: GridData grid }) return grid;
        return null;
    }

    private void TitleBar_LeftDown(object sender, MouseButtonEventArgs e)
    {
        EndRename(true);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && Docked == GridEdge.None)
        {
            _manager.ToggleSelected(this);
            return;
        }
        if (!_manager.IsSelected(this)) _manager.ClearSelection();
        var tab = TabAt(e);
        _tabPressed = tab != null && Root.ChildGridIds.Count > 0 && !_manager.IsSelected(this);
        if (tab != null && tab != _active) Select(tab);
        else if (e.ClickCount == 2) { BeginRename(); return; }
        _titlePressedAt = PointToScreen(e.GetPosition(this));
        TitleBar.CaptureMouse(); // a fast drag leaves the narrow bar before it counts as a drag
    }

    /// Puts the dragged tab where the cursor is.
    private void MoveTab(double x)
    {
        TabBar.UpdateLayout();
        var tabs = TabBar.Children.Cast<Border>().ToList();
        var tab = tabs.First(t => t.Tag == _active);
        int index = tabs.Count(t => t != tab && t.TranslatePoint(new Point(t.ActualWidth / 2, 0), TabBar).X < x);
        if (index == tabs.IndexOf(tab)) return;

        TabBar.Children.Remove(tab);
        TabBar.Children.Insert(index, tab);
        GridTabs.Move(_manager.ActiveSpace, Root, _active, index);
        _manager.SaveSoon();
    }

    /// A click selects a tab. A drag along the bar sorts the tabs, any other drag moves the grid.
    private void TitleBar_Move(object sender, MouseEventArgs e)
    {
        if (_titlePressedAt is not { } start || _manager.Config.LockGrids) return;
        var moved = PointToScreen(e.GetPosition(this)) - start;
        if (moved.Length < 6) return;
        if (_tabPressed && e.GetPosition(TitleBar) is { Y: > -10 } at && at.Y < TitleBar.ActualHeight + 10)
        {
            MoveTab(e.GetPosition(TabBar).X);
            return;
        }

        TitleBar.ReleaseMouseCapture();
        _moving = true;
        bool several = _manager.IsSelected(this);
        if (several) _manager.MoveSelected(this, (int)moved.X, (int)moved.Y);
        Place(Left + moved.X * Scale, Top + moved.Y * Scale, ActualWidth, ActualHeight); // catch up with the cursor
        DragMove();
        _moving = false;
        if (several) { _manager.SaveSelected(); return; }

        Win32Helper.GetCursorPos(out var cursor);
        var target = _manager.TabTargetAt(this, cursor);
        _manager.HighlightTabTarget(null);
        _manager.ShowDockPreview(null);
        if (target != null) { _manager.Group(target.Root, Root); return; }

        Root.Edge = FindEdge(new Rect(Left, Top, ActualWidth, ActualHeight));
        _hoverTimer.IsEnabled = Docked != GridEdge.None;
        SetCollapsed(Docked != GridEdge.None || Root.Collapsed, pinned: false);
    }

    private void TitleBar_LeftUp(object sender, MouseButtonEventArgs e)
    {
        bool clicked = _titlePressedAt is { } start && (PointToScreen(e.GetPosition(this)) - start).Length < 6;
        TitleBar.ReleaseMouseCapture();
        if (!clicked) return;
        _manager.ClearSelection();
        if (_manager.Config.ClickToOpen && Docked != GridEdge.None && Root.Collapsed) SetCollapsed(false, pinned: false);
    }

    private void TitleBar_LostCapture(object sender, MouseEventArgs e) => _titlePressedAt = null;

    private void TitleBar_RightUp(object sender, MouseButtonEventArgs e)
    {
        if (TabAt(e) is { } tab && tab != _active) Select(tab);
        OpenGridMenu();
    }

    private void TitleBar_Wheel(object sender, MouseWheelEventArgs e)
    {
        var tabs = GridTabs.Tabs(_manager.ActiveSpace, Root);
        int next = Math.Clamp(tabs.IndexOf(_active) - Math.Sign(e.Delta), 0, tabs.Count - 1);
        if (tabs[next] != _active) Select(tabs[next]);
    }

    private void Menu_Click(object sender, RoutedEventArgs e) => OpenGridMenu();

    /// False for a grid at a screen edge that is only open because the cursor is over it.
    public bool StaysOpen => !Root.Collapsed && (_pinned || Docked == GridEdge.None);

    private long _rollClick;
    private bool _rollAllUp;

    private void Roll_Click(object sender, RoutedEventArgs e)
    {
        bool second = Environment.TickCount64 - _rollClick < System.Windows.Forms.SystemInformation.DoubleClickTime;
        _rollClick = second ? 0 : Environment.TickCount64;
        if (!second) _rollAllUp = StaysOpen;

        if (second || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) _manager.RollAll(_rollAllUp);
        else SetCollapsed(_rollAllUp, pinned: !_rollAllUp);
    }

    public void BeginRename()
    {
        TitleBox.Text = _active.Title;
        TabBar.Visibility = Visibility.Hidden;
        TitleBox.Visibility = Visibility.Visible;
        Win32Helper.Focus(Hwnd);
        TitleBox.Focus();
        TitleBox.SelectAll();
    }

    private void EndRename(bool save)
    {
        if (!TitleBox.IsVisible) return;
        TitleBox.Visibility = Visibility.Collapsed;
        TabBar.Visibility = Visibility.Visible;
        if (save && TitleBox.Text.Trim() is { Length: > 0 } title) _active.Title = title;
        ShowTabs();
        _manager.SaveSoon();
    }

    /// A click on the desktop or in another app doesn't take the focus away from the text box.
    public void EndRenameOutside(Win32Helper.POINT point)
    {
        if (TitleBox.IsVisible && !new Rect(TitleBar.PointToScreen(new()), TitleBar.PointToScreen(new(TitleBar.ActualWidth, TitleBar.ActualHeight))).Contains(new Point(point.X, point.Y)))
            EndRename(true);
    }

    private void TitleBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape) EndRename(e.Key == Key.Enter);
    }

    private void TitleBox_LostFocus(object sender, RoutedEventArgs e) => EndRename(true);

    // ─── Menus ──────────────────────────────────────────────────────────────

    private void Open(ContextMenu menu)
    {
        _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; UpdateMask(); };
        menu.Open();
    }

    private static readonly (string Group, (string Name, string Glyph)[] Symbols)[] Symbols =
    [
        ("Fun", [
            ("Games", "\uE7FC"), ("Action", "\uE945"), ("Fire", "\uECAD"), ("Puzzle", "\uEA86"), ("Flag", "\uE7C1"), ("Star", "\uE734"),
            ("Heart", "\uEB51"), ("Smile", "\uE76E"), ("Sparkles", "\uF4A5")]),
        ("Software", [
            ("Apps", "\uECAA"), ("Package", "\uF158"), ("Tools", "\uEC7A"), ("Repair", "\uE90F"), ("Settings", "\uE713"), ("Code", "\uE943"),
            ("Terminal", "\uE756"), ("Bug", "\uEBE8"), ("Robot", "\uE99A"), ("Chip", "\uE950"), ("Computer", "\uE770"), ("Keyboard", "\uE765"),
            ("Mouse", "\uE962"), ("Calculator", "\uE8EF"), ("Security", "\uEA18"), ("Lock", "\uE72E"), ("Keys", "\uE8D7")]),
        ("Media", [
            ("Pictures", "\uE8B9"), ("Camera", "\uE722"), ("Videos", "\uE714"), ("Play", "\uE768"), ("Screen", "\uE7F4"), ("Music", "\uE8D6"),
            ("Headphones", "\uE7F6"), ("Microphone", "\uE720"), ("Art", "\uE790"), ("Brush", "\uE771")]),
        ("Files and work", [
            ("Folder", "\uE8B7"), ("Documents", "\uE8A5"), ("Tasks", "\uF0E3"), ("Archive", "\uE7B8"), ("Downloads", "\uE896"), ("Cloud", "\uE753"),
            ("Drive", "\uEDA2"), ("Library", "\uE8F1"), ("Book", "\uE82D"), ("School", "\uE7BE"), ("Work", "\uE821"), ("Calendar", "\uE787"),
            ("Charts", "\uE9D2"), ("Layers", "\uE81E"), ("Pin", "\uE718"), ("Tag", "\uE8EC")]),
        ("People and web", [
            ("Web", "\uE774"), ("Link", "\uE71B"), ("Wi-Fi", "\uE701"), ("Mail", "\uE715"), ("Chat", "\uE8BD"), ("Phone", "\uE717"),
            ("Mobile", "\uE8EA"), ("People", "\uE716"), ("Person", "\uE77B")]),
        ("Everyday", [
            ("Home", "\uE80F"), ("Shopping", "\uE7BF"), ("Gift", "\uE719"), ("Card", "\uE8C7"), ("Bank", "\uE825"), ("Travel", "\uE709"),
            ("Car", "\uE804"), ("Map", "\uE707"), ("Sun", "\uE706"), ("Moon", "\uE708"), ("Idea", "\uE82F"), ("Health", "\uE95E"),
            ("Coffee", "\uEC32"), ("Food", "\uED56")])
    ];

    private void OpenGridMenu()
    {
        var grid = _active;
        var menu = new ContextMenu();
        menu.Add("Rename", BeginRename, "\uE8AC");

        var symbol = menu.Add("Icon instead of name", glyph: "\uE76E");
        symbol.Add("Show the name", () => Change(() => grid.Symbol = ""), isChecked: grid.Symbol == "");
        AddSymbols(symbol, grid.Symbol, s => grid.Symbol = s);
        symbol.Add("Use a picture…", () => { if (PickPicture(grid.Title) is { } file) Change(() => grid.Symbol = file); }, "\uE8B9", grid.Symbol.Length > 1);

        var color = menu.Add("Label color", glyph: "\uE8EC");
        color.Add("None", () => Change(() => grid.Color = null), isChecked: grid.Color == null);
        color.AddColors(ThemeService.Colors, grid.Color, c => Change(() => grid.Color = c));

        var tint = menu.Add("Icon tint", glyph: "\uE790");
        tint.Add("Same as all grids", () => Change(() => grid.IconTint = null), isChecked: grid.IconTint == null);
        tint.Add("Original colors", () => Change(() => grid.IconTint = ""), isChecked: grid.IconTint == "");
        tint.AddColors(ThemeService.Colors, grid.IconTint, c => Change(() => grid.IconTint = c));

        menu.Add("Hide names", () => Change(() => grid.HideNames = !grid.HideNames), "\uE8D2", grid.HideNames);

        bool shadow = Inside.Effect != null;
        menu.Add("Text shadow", () => Change(() => grid.TextShadow = !shadow), "\uE8D3", shadow);

        menu.Add("Always show search", () =>
        {
            _fitted = false;
            if (grid.ShowSearch) FilterBox.Text = "";
            Change(() => grid.ShowSearch = !grid.ShowSearch);
            Dispatcher.BeginInvoke(FitOnce, DispatcherPriority.ContextIdle);
        }, "\uE721", grid.ShowSearch);

        menu.Add("Show as list", () => Change(() => grid.ListView = !grid.ListView), "\uEA37", grid.ListView);

        menu.Items.Add(new Separator());
        if (grid.FolderPath == null)
        {
            var sort = menu.Add("Sort by", glyph: "\uE8CB");
            foreach (var (mode, name) in SortNames)
                sort.Add(grid.HiddenGames == null ? name : name.Replace("used", "played"), () => Change(() => grid.Sort = mode), isChecked: grid.Sort == mode);
            menu.Add("Add web link…", AddWebLink, "\uE71B");
            menu.Add("Collect new files…", AskAutoCollect, "\uE896", isChecked: !string.IsNullOrEmpty(grid.AutoCollect));
            menu.Add("Show a folder here…", PickFolder, "\uE8B7");
        }
        else
        {
            if (!grid.ShowSearch) menu.Add("Search…", SearchFolder, "");
            if (GridContent.IsRealFolder(grid.FolderPath))
            {
                var sort = menu.Add("Sort by", glyph: "\uE8CB");
                sort.Add("Name", () => Change(() => grid.Sort = SortMode.Name), isChecked: grid.Sort != SortMode.Newest);
                sort.Add("Newest", () => Change(() => grid.Sort = SortMode.Newest), isChecked: grid.Sort == SortMode.Newest);
                menu.Add("Open in Explorer", () => _manager.Launch(_folder!), "\uE8A7");
            }
            menu.Add("Stop showing folder", () => Change(() => grid.FolderPath = null), "\uE8BB");
        }

        menu.Items.Add(new Separator());
        if (Root.ChildGridIds.Count > 0)
            menu.Add("Move tab to its own grid", () => _manager.Detach(grid, this), "\uE8A7");
        menu.Add("Settings", _manager.OpenSettings, "\uE713");
        menu.Add("Delete grid…", AskDelete, "\uE74D");
        Open(menu);
    }

    private void Change(Action change)
    {
        change();
        Refresh();
        _manager.SaveSoon();
    }

    private static readonly (SortMode, string)[] SortNames =
    [
        (SortMode.Manual, "My own order"), (SortMode.Name, "Name"), (SortMode.MostUsed, "Most used"), (SortMode.LeastUsed, "Least used"),
        (SortMode.RecentlyUsed, "Recently used"), (SortMode.Newest, "Newest"), (SortMode.Type, "Type")
    ];

    private void AddWebLink()
    {
        var address = AppDialog.Ask("Add web link", "Enter the address, for example github.com", "", "Add link");
        if (string.IsNullOrEmpty(address)) return;
        if (!address.Contains("://")) address = "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _manager.Notify("That isn't a web address.");
            return;
        }
        _manager.AddWebLink(_active, uri);
        Refresh();
    }

    private void AskAutoCollect()
    {
        var types = AppDialog.Ask("Collect new files",
            "New desktop files of these types or names move into this grid. Leave it empty to turn this off.\nExample: pdf, jpg, *invoice*", _active.AutoCollect ?? "");
        if (types != null) Change(() => _active.AutoCollect = types == "" ? null : types);
    }

    private void PickFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder to show in this grid" };
        if (dialog.Open()) Change(() => _active.FolderPath = dialog.FolderName);
    }

    private void AskDelete()
    {
        var text = _active.Items.Count == 0 ? "This grid is empty." : "Its files go back to where they came from.";
        if (AppDialog.Confirm($"Delete \"{_active.Title}\"?", text, "Delete grid")) _manager.DeleteGrid(_active);
    }

    // ─── Content ────────────────────────────────────────────────────────────

    private void ShowItems()
    {
        _iconLoad.Cancel();
        _iconLoad = new CancellationTokenSource();
        _items.Clear();
        ItemList.ItemsPanel = (ItemsPanelTemplate)FindResource(_active.ListView ? "ListPanel" : "IconPanel");
        ItemList.ItemTemplate = (DataTemplate)FindResource(_active.ListView ? "ListCell" : "IconCell");
        Resources["NameVisibility"] = _active.HideNames ? Visibility.Collapsed : Visibility.Visible;
        Resources["ItemWidth"] = _manager.Config.Theme.IconSize + (_active.HideNames ? 12.0 : 38.0);
        UpdateMask();
        Hint.Text = "";
        // Only when needed, so the rows are in the same place in all tabs.
        bool inside = _folder != _active.FolderPath;
        FolderBar.Visibility = _active.ShowSearch || _searching || inside || FilterBox.Text != "" ? Visibility.Visible : Visibility.Collapsed;
        UpButton.Visibility = FolderName.Visibility = inside ? Visibility.Visible : Visibility.Collapsed;

        if (_active.TextShadow == false) Inside.Effect = null;
        else Inside.SetResourceReference(EffectProperty, _active.TextShadow == true ? "TextShadow" : "GridShadow");
        ExplorerButton.Visibility = GridContent.IsRealFolder(_folder) ? Visibility.Visible : Visibility.Collapsed;
        ExplorerButton.LayoutTransform = Vertical ? new RotateTransform(-90) : Transform.Identity; // the bar stands upright at the sides

        if (_folder == null)
        {
            var search = FilterBox.Text.Trim();
            foreach (var item in Organizer.Sort(_active.Items, _active.Sort).Where(i => i.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
                _items.Add(new GridItem(item, item.Name, item.Game == null ? null : GameFinder.Describe(item, DateTime.Today)));
            if (_items.Count == 0) Hint.Text = search == "" ? "Drop files here" : "Nothing found";
            LoadIcons();
        }
        else if (_folder == GridContent.Sessions) ShowSessions(FilterBox.Text.Trim(), _iconLoad.Token);
        else ShowFolder(_folder, FilterBox.Text.Trim(), _iconLoad.Token);
        _sessionTimer.IsEnabled = _folder == GridContent.Sessions;
        if (_folder != GridContent.Sessions) UsagePanel.Visibility = Visibility.Collapsed;
    }

    private void ShowUsage(List<AiSession> sessions, List<UsageLimit> limits)
    {
        long today = sessions.Sum(s => s.TokensToday);
        Limits.ItemsSource = limits;
        TokensToday.Text = $"Claude wrote {ClaudeUsage.Short(today)} tokens today";
        UsagePanel.Visibility = limits.Count > 0 || today > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static (List<AiSession> Sessions, List<UsageLimit> Limits) FindSessions() => (SessionFinder.Find(), ClaudeUsage.Default.Limits(DateTime.Now));

    private async void ShowSessions(string search, CancellationToken cancel)
    {
        UpButton.IsEnabled = false;
        FolderName.Text = "AI sessions";
        var (sessions, limits) = await Task.Run(FindSessions);
        if (cancel.IsCancellationRequested) return;
        ShowUsage(sessions, limits);

        if (search == "" && sessions.Count > 0) AddSession(sessions[0] with { Id = "", Title = "New session", Status = "", Pid = 0 }, "\uE710");
        foreach (var session in sessions.Where(s => s.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)))
            AddSession(session, SessionIcon(session.Program));
        Hint.Text = _items.Count > 0 ? "" : search == "" ? "Sessions of Claude Code and Codex show up here" : "No matching sessions";
        LoadIcons();
        if (!_fitted) _ = Dispatcher.BeginInvoke(FitOnce, DispatcherPriority.ContextIdle);
    }

    private static string SessionIcon(string program) => Path.Combine(AppContext.BaseDirectory, program + ".ico") + "|0";

    private void AskNewSession(AiSession session)
    {
        var menu = new ContextMenu();
        foreach (var (program, name) in new[] { ("claude", "Claude Code"), ("codex", "Codex") })
        {
            if (SessionFinder.ProgramPath(program) == null) continue;
            var image = new Image { Width = 18, Height = 18 };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            IconHelper.Load(SessionIcon(program), 36, "", 0, CancellationToken.None, icon => image.Source = icon);
            menu.Add(name, () => _manager.OpenSession(session with { Program = program })).Icon = image;
        }
        if (menu.Items.Count > 0) Open(menu);
        else _manager.Notify("Claude Code and Codex weren't found on this PC.");
    }

    private void AddSession(AiSession session, string icon) =>
        _items.Add(new GridItem(new IconItemData { Path = SessionFinder.ProgramPath(session.Program) ?? session.Folder, Icon = icon }, session.Title, $"{session.Title}\n{session.Folder}") { Session = session });

    private async void UpdateSessions()
    {
        if (FilterBox.Text != "" || _menuOpen || !IsVisible) return;
        var (sessions, limits) = await Task.Run(FindSessions);
        if (_folder != GridContent.Sessions || FilterBox.Text != "" || _menuOpen) return;
        ShowUsage(sessions, limits);

        var shown = _items.Where(i => i.Session?.Id is { Length: > 0 }).ToList();
        if (!shown.Select(i => (i.Session!.Id, i.Name)).SequenceEqual(sessions.Select(s => (s.Id, s.Title)))) ShowItems();
        else for (int i = 0; i < shown.Count; i++) shown[i].Session = sessions[i];
    }

    private async void ShowFolder(string folder, string search, CancellationToken cancel)
    {
        UpButton.IsEnabled = folder != _active.FolderPath;
        FolderName.Text = folder == GridContent.Recent ? "Newest files" : new DirectoryInfo(folder).Name;
        bool newest = _active.Sort == SortMode.Newest;
        if (search != "") Hint.Text = "Searching…";
        try
        {
            // Off the UI thread, because network folders and big searches take a while.
            var paths = await Task.Run(() => folder == GridContent.Recent ? GridContent.ListRecent(Win32Helper.RecentFolders, search, 40)
                : search == "" ? GridContent.ListFolder(folder, "", newest) : GridContent.SearchFolder(folder, search, MaxFolderItems, cancel));
            if (cancel.IsCancellationRequested) return;

            foreach (var path in paths.Take(MaxFolderItems))
                _items.Add(new GridItem(new IconItemData { Path = path }, GridManager.DisplayName(path), search == "" || folder == GridContent.Recent ? null : Path.GetRelativePath(folder, path)));
            if (paths.Count > MaxFolderItems)
            {
                FolderName.Text += $" (first {MaxFolderItems} of {paths.Count})";
                FolderName.Visibility = Visibility.Visible;
            }
            Hint.Text = paths.Count > 0 ? "" : search == "" ? "This folder is empty" : "No matching files";
            LoadIcons();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!cancel.IsCancellationRequested) Hint.Text = "This folder isn't available right now";
        }
    }

    private void LoadIcons()
    {
        var theme = _manager.Config.Theme;
        foreach (var item in _items)
            IconHelper.Load(item.Data.IconSource, (int)(theme.IconSize / Scale), _active.IconTint ?? theme.IconTint, theme.TintStrength,
                _iconLoad.Token, icon => item.Icon = icon, square: item.Data.Icon == null);
    }

    // ─── Privacy ────────────────────────────────────────────────────────────

    /// Covers names, icons and titles until the cursor is over the grid.
    public void UpdateMask()
    {
        var config = _manager.Config;
        bool mask = config.Privacy && !IsMouseOver && !_menuOpen;
        bool names = mask && config.PrivacyNames, icons = mask && config.PrivacyIcons;
        Resources["NameMask"] = names ? Visibility.Visible : Visibility.Collapsed;
        Resources["NameOpacity"] = names ? 0.0 : 1.0;
        Resources["NamesShown"] = !names;
        Resources["IconMask"] = icons ? Visibility.Visible : Visibility.Collapsed;
        Resources["IconVisibility"] = icons ? Visibility.Hidden : Visibility.Visible;
        FolderName.Opacity = FilterBox.Opacity = names ? 0 : 1;
        TabBar.Opacity = mask && config.PrivacyTitles ? 0 : 1;
    }

    private void OnMouseEnter(object sender, MouseEventArgs e) => UpdateMask();

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        _pressedItem = null;
        UpdateMask();
        if (_manager.Config.FolderHome && _folder != null && _folder != _active.FolderPath && !_menuOpen && !_moving) Navigate(_active.FolderPath!);
    }

    private void WatchFolder()
    {
        if (_watched == _folder && _watchers.Count > 0) return;
        _watchers.ForEach(w => w.Dispose());
        _watchers.Clear();
        _watched = _folder;

        FileSystemEventHandler changed = (_, _) => Dispatcher.BeginInvoke(() => { _folderTimer.Stop(); _folderTimer.Start(); });
        foreach (var folder in (_folder == GridContent.Recent ? Win32Helper.RecentFolders : [_folder ?? ""]).Where(Directory.Exists))
        {
            var watcher = new FileSystemWatcher(folder);
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Renamed += (s, e) => changed(s, e);
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
        }
    }

    private void Navigate(string folder)
    {
        _folder = folder;
        FilterBox.Text = "";
        WatchFolder();
        ShowItems();
    }

    private void Explorer_Click(object sender, RoutedEventArgs e) => _manager.Launch(_folder!);

    private void Up_Click(object sender, RoutedEventArgs e) => Navigate(Path.GetDirectoryName(_folder)!);

    private void FilterBox_MouseDown(object sender, MouseButtonEventArgs e) { Win32Helper.Focus(Hwnd); FilterBox.Focus(); }

    private void SearchFolder()
    {
        _searching = true;
        ShowItems();
        Win32Helper.Focus(Hwnd);
        FilterBox.Focus();
    }

    private void FilterBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_searching || FilterBox.Text != "") return;
        _searching = false;
        ShowItems();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) 
    {
        if (_folder != null && _active.FolderFilter != FilterBox.Text)
        {
            _active.FolderFilter = FilterBox.Text;
            _manager.SaveSoon();
        }
        _folderTimer.Stop();
        _folderTimer.Start();
    }

    private static GridItem ItemOf(object sender) => (GridItem)((FrameworkElement)sender).DataContext;

    private void OpenItem(GridItem item)
    {
        if (item.Session is { Id: "" } empty) AskNewSession(empty);
        else if (item.Session != null) _manager.OpenSession(item.Session);
        else if (_folder != null && Directory.Exists(item.Data.Path)) Navigate(item.Data.Path);
        else _manager.Open(item.Data);
    }

    private void Item_LeftDown(object sender, MouseButtonEventArgs e)
    {
        _pressedAt = e.GetPosition(this);
        _pressedItem = ItemOf(sender);
        if (e.ClickCount == 2 && !OneClick(_pressedItem)) OpenItem(_pressedItem);
    }

    private void Item_LeftUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedItem == ItemOf(sender) && OneClick(_pressedItem)) OpenItem(_pressedItem);
        _pressedItem = null;
    }

    /// "New session" is a button, so it always takes one click.
    private bool OneClick(GridItem item) => _manager.Config.SingleClick || item.Session is { Id: "" };

    private void Item_RightUp(object sender, MouseButtonEventArgs e)
    {
        var item = ItemOf(sender);
        e.Handled = true;
        if (item.Session is { Id: "" } empty) { AskNewSession(empty); return; }
        var menu = new ContextMenu();
        menu.Add("Open", () => OpenItem(item), "\uE8E5");
        if (item.Session is { } session)
        {
            menu.Add("New session in this folder", () => _manager.OpenSession(session with { Id = "", Pid = 0 }), "\uE710");
            menu.Add("Open folder", () => _manager.Launch(session.Folder), "\uE8B7");
        }
        else if (_folder != null || item.Data.OriginalPath == null)
            menu.Add("Show in Explorer", () => Process.Start("explorer.exe", $"/select,\"{item.Data.Path}\""), "\uE8B7");
        if (_folder == null)
        {
            menu.Add("Rename", () =>
            {
                var name = AppDialog.Ask("Rename", "Changes the name shown in this grid, not the file.", item.Name);
                if (!string.IsNullOrEmpty(name)) Change(() => item.Data.Name = name);
            }, "\uE8AC");
            var icon = menu.Add("Change icon", glyph: "\uE8B9");
            icon.Add("Original icon", () => Change(() => item.Data.Icon = null), isChecked: item.Data.Icon == null);
            AddSymbols(icon, item.Data.Icon, s => item.Data.Icon = s);
            icon.Add("Windows icons…", () => { if (Menus.PickWindowsIcon() is { } found) Change(() => item.Data.Icon = found); }, "\uE782");
            icon.Add("Use a picture…", () => { if (PickPicture(item.Name) is { } file) Change(() => item.Data.Icon = file); }, "\uE8B9");
            menu.Items.Add(new Separator());
            menu.Add(item.Data.OriginalPath == null || !ItemStorage.Exists(item.Data.Path) ? "Remove from grid" : "Move back to desktop",
                () => { if (_manager.RemoveItem(_active, item.Data)) ShowItems(); }, "\uE7A7");
        }
        Open(menu);
    }

    private void AddSymbols(MenuItem menu, string? current, Action<string> pick)
    {
        foreach (var (group, symbols) in Symbols)
        {
            var list = menu.Add(group, glyph: symbols[0].Glyph, isChecked: symbols.Any(s => s.Glyph == current));
            foreach (var (name, glyph) in symbols)
                list.Add(name, () => Change(() => pick(glyph)), glyph, glyph == current);
        }
    }

    private static string? PickPicture(string name)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Choose an icon for {name}", Filter = "Pictures and programs|*.ico;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.exe;*.lnk"
        };
        return dialog.Open() ? dialog.FileName : null;
    }

    // ─── Drag and drop ──────────────────────────────────────────────────────

    private void Item_Move(object sender, MouseEventArgs e)
    {
        // Only a drag that began on an icon counts. While a grid is moved, the cursor can end up over icons with the button down.
        if (e.LeftButton != MouseButtonState.Pressed || _pressedItem is not { Session: null } item || (e.GetPosition(this) - _pressedAt).Length < 6) return;
        var source = _active;

        // Files that were never moved here must not be moved away from their folder either.
        var effects = DragDropEffects.Copy | DragDropEffects.Link;
        // Folder grids behave like Explorer.
        if (item.Data.OriginalPath != null || _folder != null) effects |= DragDropEffects.Move;
        _pressedItem = null;

        _dragged = _folder == null ? (this, item) : null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(DataFormats.FileDrop, new[] { item.Data.Path }), effects);
        _dragged = null;

        if (item.Data.OriginalPath != null && !ItemStorage.Exists(item.Data.Path) && source.Items.Remove(item.Data))
            Change(() => { });
    }

    /// Where a drop goes: the tab under the cursor or the open one, and for folder grids the real folder.
    private (GridData Grid, string? Folder) DropTarget(DragEventArgs e)
    {
        var grid = TabAt(e) ?? _active;
        if (grid.FolderPath == null) return (grid, null);
        if (grid != _active) return (grid, grid.FolderPath);
        return (grid, (e.OriginalSource as FrameworkElement)?.DataContext is GridItem over && Directory.Exists(over.Data.Path) ? over.Data.Path : _folder);
    }

    private static bool WillCopy(DragEventArgs e) =>
        !e.AllowedEffects.HasFlag(DragDropEffects.Move) || e.KeyStates.HasFlag(DragDropKeyStates.ControlKey);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || DropTarget(e).Folder is GridContent.Recent or GridContent.Sessions) return;

        if (Docked != GridEdge.None && Root.Collapsed) SetCollapsed(false, pinned: false);
        if (DropTarget(e).Folder != null) e.Effects = WillCopy(e) ? DragDropEffects.Copy : DragDropEffects.Move;
        else e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.Copy;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;

        var (grid, folder) = DropTarget(e);
        if (folder is GridContent.Recent or GridContent.Sessions) return;
        if (folder != null)
        {
            bool copy = WillCopy(e);
            e.Effects = DragDropEffects.None; // DeskManager moves the files itself, so the source must not delete them
            var paths = GridContent.CanGoInto(folder, files);
            if (paths.Count > 0) Dispatcher.BeginInvoke(() => _manager.PutInFolder(paths, folder, copy));
            return;
        }

        if (_dragged?.Window == this && grid == _active)
        {
            // Moving an icon by hand keeps what is on screen and switches to "My own order".
            _active.Items = Organizer.Sort(_active.Items, _active.Sort);
            _active.Sort = SortMode.Manual;
        }
        int index = grid == _active && (e.OriginalSource as FrameworkElement)?.DataContext is GridItem over ? grid.Items.IndexOf(over.Data) : grid.Items.Count;
        if (_dragged is { } drag)
        {
            drag.Window._active.Items.Remove(drag.Item.Data);
            grid.Items.Insert(Math.Min(index, grid.Items.Count), drag.Item.Data);
            if (drag.Window != this) drag.Window.ShowItems();
        }
        else _manager.AddFiles(grid, files, index);
        Change(() => { });
    }
}

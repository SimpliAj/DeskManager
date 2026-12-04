using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskManager.Helpers;
using DeskManager.Models;
using DeskManager.Services;

namespace DeskManager.Windows;

public partial class SettingsWindow : Window
{
    private static readonly (string Name, string Hex)[] Surfaces =
        [("Graphite", "#262B31"), ("Black", "#101316"), ("Harbor", "#173543"), ("Plum", "#332438"), ("Forest", "#20382E"), ("Wine", "#44232B")];

    private readonly GridManager _manager;
    private readonly List<IconItemData> _samples;
    private CancellationTokenSource _iconLoad = new();
    private Button? _recording;
    private bool _loading;

    private ThemeConfig Theme => _manager.Config.Theme;

    public SettingsWindow(GridManager manager)
    {
        _manager = manager;
        InitializeComponent();
        SourceInitialized += (_, _) => Win32Helper.DarkTitleBar(new WindowInteropHelper(this).Handle);

        var sample = manager.ActiveSpace.Grids.OrderByDescending(g => Math.Min(g.Items.Count, 4)).FirstOrDefault();
        _samples = sample?.Items.Take(4).ToList() ?? [];
        PreviewName.Text = sample?.Title ?? "My grid";
        ShowWallpaper();

        Autostart.IsChecked = AutostartHelper.IsAutostartEnabled();
        LockGrids.IsChecked = manager.Config.LockGrids;
        SingleClick.IsChecked = manager.Config.SingleClick;
        ClickToOpen.IsChecked = manager.Config.ClickToOpen;
        FolderHome.IsChecked = manager.Config.FolderHome;
        ShowPrivacy();
        ShowRecycleBin();
        LookForUpdates.IsChecked = manager.Config.CheckForUpdates;
        InstallUpdates.IsChecked = manager.Config.InstallUpdates;
        AutoMode.IsChecked = manager.Config.AutoOrganize;
        Notifications.IsChecked = manager.Config.NotificationsEnabled;
        UpdateRow.Header = $"Version {UpdateService.Current.ToString(3)}";

        ShowLook();
        ShowSpaces();
        ShowShortcuts();
        ShowHotkeys();
        ShowOrganize();
        manager.SpacesChanged += ShowSpaces;
        manager.PrivacyChanged += ShowPrivacy;
        manager.RecycleBinChanged += ShowRecycleBin;
        Closed += (_, _) => { manager.SpacesChanged -= ShowSpaces; manager.PrivacyChanged -= ShowPrivacy; manager.RecycleBinChanged -= ShowRecycleBin; };
        NavGrids.IsChecked = true;
    }

    private (RadioButton Nav, StackPanel Page)[] Pages =>
    [
        (NavGrids, PageGrids), (NavAppearance, PageAppearance), (NavOrganize, PageOrganize), (NavSpaces, PageSpaces),
        (NavPrivacy, PagePrivacy), (NavShortcuts, PageShortcuts), (NavGeneral, PageGeneral)
    ];

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        ShowPage();
        ShowOrganize();
    }

    private void Nav_Click(object sender, RoutedEventArgs e) => Search.Text = "";

    private void ShowPage()
    {
        bool searching = Search.Text.Trim() != "";
        PageSearch.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (nav, page) in Pages)
            page.Visibility = !searching && nav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ScrollToTop();
    }

    // ─── Search ─────────────────────────────────────────────────────────────

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        SearchRows.Children.Clear();
        var words = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (nav, page) in Pages)
            foreach (var row in Rows(page))
            {
                var name = (string)row.Header;
                if (!words.All(w => $"{name} {row.Tag} {nav.Content}".Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
                SearchRows.Children.Add(new HeaderedContentControl { Header = name, Tag = nav.Content, Content = MakeButton("Show", () => Find(nav, page, name)) });
            }
        SearchTitle.Text = SearchRows.Children.Count == 0 ? "No matching settings" : "Search results";
        ShowPage();
    }

    private static IEnumerable<HeaderedContentControl> Rows(DependencyObject parent) =>
        LogicalTreeHelper.GetChildren(parent).OfType<UIElement>().Where(c => c.Visibility == Visibility.Visible)
            .SelectMany(c => c is HeaderedContentControl row ? [row] : Rows(c));

    private async void Find(RadioButton nav, StackPanel page, string name)
    {
        Search.Text = "";
        nav.IsChecked = true;
        UpdateLayout();
        if (Rows(page).FirstOrDefault(r => name.Equals(r.Header)) is not { } row) return;
        row.BringIntoView();
        row.Background = (Brush)FindResource("Raised");
        await Task.Delay(1200);
        row.ClearValue(BackgroundProperty);
    }

    // ─── Appearance ─────────────────────────────────────────────────────────

    private void ShowWallpaper()
    {
        try
        {
            var path = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop")?.GetValue("WallPaper") as string;
            if (!File.Exists(path)) path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            if (!File.Exists(path)) return;
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(path);
            image.DecodePixelWidth = 1000;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            Preview.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException) { } // keeps the plain background
    }

    private void ShowLook()
    {
        _loading = true;
        IconSize.Value = Theme.IconSize;
        Corner.Value = Theme.CornerRadius;
        Strength.Value = Theme.TintStrength;
        TintButton.Content = Theme.IconTint == "" ? "Original colors" : ThemeService.Colors.FirstOrDefault(c => c.Hex == Theme.IconTint).Name ?? Theme.IconTint;
        TintRow.Visibility = Theme.IconTint == "" ? Visibility.Collapsed : Visibility.Visible;

        Presets.Children.Clear();
        var match = MakeButton("Match Windows", () => { Theme.MatchWindows = true; Apply(); });
        match.Margin = new(0, 0, 8, 8);
        match.ToolTip = "Light or dark, like the rest of Windows";
        if (Theme.MatchWindows) match.Style = (Style)FindResource("PrimaryButton");
        Presets.Children.Add(match);
        foreach (var (name, preset) in ThemeService.Presets)
        {
            var button = new Button
            {
                Content = name, Margin = new(0, 0, 8, 8), MinWidth = 88,
                Background = ThemeService.Brush(ThemeService.WithAlpha(preset.TitleBarColor, 255)), Foreground = ThemeService.Brush(preset.TextColor)
            };
            button.Click += (_, _) =>
            {
                (Theme.GridBackground, Theme.TitleBarColor, Theme.BorderColor, Theme.TextColor) =
                    (preset.GridBackground, preset.TitleBarColor, preset.BorderColor, preset.TextColor);
                Theme.MatchWindows = false;
                Apply();
            };
            Presets.Children.Add(button);
        }
        foreach (var (name, saved) in _manager.Config.Themes)
        {
            var button = new Button
            {
                Content = name, Margin = new(0, 0, 8, 8), MinWidth = 88, ToolTip = "Your theme. Right-click to delete it",
                Background = ThemeService.Brush(ThemeService.WithAlpha(saved.TitleBarColor, 255)), Foreground = ThemeService.Brush(saved.TextColor)
            };
            button.Click += (_, _) => { _manager.Config.Theme = saved with { }; Apply(); };
            button.MouseRightButtonUp += (_, _) =>
            {
                var menu = new ContextMenu();
                menu.Add($"Delete \"{name}\"", () => { _manager.Config.Themes.Remove(name); Apply(); }, "\uE74D");
                menu.Open();
            };
            Presets.Children.Add(button);
        }

        ColorRows.Children.Clear();
        ColorsGroup.Visibility = Theme.MatchWindows ? Visibility.Collapsed : Visibility.Visible;
        AddColorRow("Background", () => Theme.GridBackground, c => Theme.GridBackground = c);
        AddColorRow("Title bar", () => Theme.TitleBarColor, c => Theme.TitleBarColor = c);
        AddColorRow("Border", () => Theme.BorderColor, c => Theme.BorderColor = c);
        AddColorRow("Text", () => Theme.TextColor, c => Theme.TextColor = c);
        var save = MakeButton("Save as theme…", () =>
        {
            var name = AppDialog.Ask("Save as theme", "Keeps your colors, icon size, corners and tint. The name of one of your themes replaces it.", "", "Save theme");
            if (string.IsNullOrEmpty(name)) return;
            _manager.Config.Themes[name] = Theme with { };
            Apply();
        });
        if (!_manager.Config.Themes.ContainsValue(Theme)) save.Style = (Style)FindResource("PrimaryButton");
        ColorRows.Children.Add(new HeaderedContentControl { Header = "Make this your own theme", Tag = "Keeps colors, icon size, corners and tint.", Content = save });
        ShowPreview();
        _loading = false;
    }

    private void AddColorRow(string name, Func<string> get, Action<string> set)
    {
        var swatch = new Button { Width = 44, Height = 24, Padding = new(0), Margin = new(16, 0, 0, 0), ToolTip = "Choose a color" };
        swatch.Background = ThemeService.Brush(ThemeService.WithAlpha(get(), 255));
        System.Windows.Automation.AutomationProperties.SetName(swatch, $"{name} color");

        var opacity = new Slider { Width = 200, Maximum = 255, Value = ThemeService.Parse(get()).A, ToolTip = "Opacity" };
        opacity.ValueChanged += (_, e) =>
        {
            set(ThemeService.WithAlpha(get(), (byte)e.NewValue));
            _manager.ApplyTheme();
        };

        void Pick(string hex)
        {
            set(ThemeService.WithAlpha(hex, ThemeService.Parse(get()).A));
            Apply();
        }
        swatch.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            menu.AddColors(Surfaces, get(), Pick);
            menu.Items.Add(new Separator());
            menu.AddColors(ThemeService.Colors, get(), Pick);
            menu.Items.Add(new Separator());
            menu.Add("Custom…", () =>
            {
                var hex = AppDialog.Ask($"{name} color", "Enter a hex color, for example #3A7CA5.", "#" + get()[^6..]);
                if (hex != null && System.Text.RegularExpressions.Regex.IsMatch(hex, "^#?[0-9a-fA-F]{6}$")) Pick("#" + hex.TrimStart('#'));
            });
            menu.Open();
        };

        ColorRows.Children.Add(new HeaderedContentControl
        {
            Header = name, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { opacity, swatch } }
        });
    }

    private void ShowPreview()
    {
        double r = Math.Max(0, Theme.CornerRadius - 1);
        PreviewTitle.CornerRadius = new(r, r, 0, 0);

        _iconLoad.Cancel();
        _iconLoad = new CancellationTokenSource();
        PreviewItems.Children.Clear();
        foreach (var item in _samples)
        {
            var image = new Image { Width = Theme.IconSize, Height = Theme.IconSize, Margin = new(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            PreviewItems.Children.Add(image);
            IconHelper.Load(item.IconSource, 64, Theme.IconTint, Theme.TintStrength, _iconLoad.Token, icon => image.Source = icon);
        }
    }

    private void Apply()
    {
        _manager.ApplyTheme();
        ShowLook();
    }

    private void Look_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsInitialized) return;
        (Theme.IconSize, Theme.CornerRadius, Theme.TintStrength) = ((int)IconSize.Value, Corner.Value, (int)Strength.Value);
        _manager.ApplyTheme();
        ShowPreview();
    }

    private void Tint_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        menu.Add("Original colors", () => { Theme.IconTint = ""; Apply(); }, isChecked: Theme.IconTint == "");
        menu.AddColors(ThemeService.Colors, Theme.IconTint, c => { Theme.IconTint = c; Apply(); });
        menu.Open();
    }

    // ─── Organize ───────────────────────────────────────────────────────────

    private void ShowOrganize()
    {
        InstalledGames.IsChecked = _manager.GamesGrid != null;
        RecentFiles.IsChecked = _manager.ShowsFolder(GridContent.Recent);
        Sessions.IsChecked = _manager.ShowsFolder(GridContent.Sessions);
        ClaudeLimits.IsChecked = ClaudeUsage.Default.Connected;
        Screenshots.IsChecked = _manager.ShowsFolder(Helpers.Win32Helper.ScreenshotFolder);
        var files = _manager.DesktopFiles();
        int count = files.Where(f => _manager.Config.Categories.GetValueOrDefault(f.Key) != "-").Sum(f => f.Count());
        OrganizeTitle.Text = count switch { 0 => "Your desktop is tidy", 1 => "1 file on your desktop", _ => $"{count} files on your desktop" };
        OrganizeHint.Text = count == 0 ? "Nothing to sort right now." : "Sort them into grids by what they are. You can undo it.";
        OrganizeButton.IsEnabled = count > 0;
        UndoButton.Visibility = _manager.Layouts.Names.Contains(GridManager.UndoLayout) ? Visibility.Visible : Visibility.Collapsed;

        CategoryRows.Children.Clear();
        foreach (var category in Organizer.Categories)
        {
            var target = _manager.TargetOf(category);
            bool off = _manager.Config.Categories.GetValueOrDefault(category) == "-";
            var button = MakeButton(off ? "Leave on desktop" : target?.Title ?? "New grid", () => { });
            button.MinWidth = 140;
            button.Click += (_, _) =>
            {
                void Set(string id) { _manager.Config.Categories[category] = id; _manager.SaveSoon(); ShowOrganize(); }
                var menu = new ContextMenu();
                menu.Add("Leave on desktop", () => Set("-"), isChecked: off);
                menu.Add("New grid", () => Set(""), isChecked: !off && target == null);
                menu.Items.Add(new Separator());
                foreach (var grid in _manager.ActiveSpace.Grids.Where(g => g.FolderPath == null))
                    menu.Add(grid.Title, () => Set(grid.Id), isChecked: !off && grid == target);
                menu.Open();
            };
            int here = files[category].Count();
            CategoryRows.Children.Add(new HeaderedContentControl { Header = category, Tag = here == 0 ? null : $"{here} on the desktop", Content = button });
        }

        LayoutRows.Children.Clear();
        foreach (var name in _manager.Layouts.Names.Where(n => n != GridManager.UndoLayout))
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(MakeButton("Restore", () => { Restore(name); }));
            buttons.Children.Add(MakeButton("Delete", () => { _manager.Layouts.Delete(name); ShowOrganize(); }));
            LayoutRows.Children.Add(new HeaderedContentControl { Header = name, Content = buttons });
        }
    }

    private void Restore(string name)
    {
        if (!_manager.RestoreLayout(name)) _manager.Notify("This layout can't be read.");
        ShowOrganize();
        ShowSpaces();
    }

    private void Organize_Click(object sender, RoutedEventArgs e)
    {
        var (moved, stayed) = _manager.OrganizeDesktop();
        ShowOrganize();
        OrganizeTitle.Text = moved == 1 ? "Sorted 1 file" : $"Sorted {moved} files";
        OrganizeHint.Text = stayed > 0 ? $"{stayed} stayed on the desktop because Windows or another app is using them." : "Undo puts everything back the way it was.";
    }

    private void UndoOrganize_Click(object sender, RoutedEventArgs e)
    {
        Restore(GridManager.UndoLayout);
        _manager.Layouts.Delete(GridManager.UndoLayout);
        ShowOrganize();
    }

    private void AutoMode_Click(object sender, RoutedEventArgs e)
    {
        _manager.Config.AutoOrganize = AutoMode.IsChecked == true;
        _manager.SaveSoon();
    }

    private void InstalledGames_Click(object sender, RoutedEventArgs e) => _manager.ShowGames(InstalledGames.IsChecked == true);

    private void Sessions_Click(object sender, RoutedEventArgs e) =>
        _manager.ShowFolder(GridContent.Sessions, "AI sessions", Sessions.IsChecked == true);

    private void ClaudeLimits_Click(object sender, RoutedEventArgs e)
    {
        if (ClaudeUsage.Default.Connect(ClaudeLimits.IsChecked == true) is { } error) _manager.Notify(error);
        ClaudeLimits.IsChecked = ClaudeUsage.Default.Connected;
    }

    private void RecentFiles_Click(object sender, RoutedEventArgs e) =>
        _manager.ShowFolder(GridContent.Recent, "Recent files", RecentFiles.IsChecked == true);

    private void Screenshots_Click(object sender, RoutedEventArgs e) =>
        _manager.ShowFolder(Helpers.Win32Helper.ScreenshotFolder, "Screenshots", Screenshots.IsChecked == true);

    private void SaveLayout_Click(object sender, RoutedEventArgs e)
    {
        var name = AppDialog.Ask("Save current layout", "A layout with the same name is replaced.", $"Layout {DateTime.Now:yyyy-MM-dd}");
        if (string.IsNullOrEmpty(name)) return;
        _manager.Layouts.Save(name, _manager.Config.Spaces);
        ShowOrganize();
    }

    // ─── Spaces ─────────────────────────────────────────────────────────────

    private void ShowSpaces()
    {
        SpaceRows.Children.Clear();
        foreach (var space in _manager.Config.Spaces)
        {
            bool active = space == _manager.ActiveSpace;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            if (!active) buttons.Children.Add(MakeButton("Switch", () => _manager.SwitchSpace(space.Id)));
            buttons.Children.Add(MakeButton("Rename", () =>
            {
                var name = AppDialog.Ask("Rename space", "", space.Name);
                if (!string.IsNullOrEmpty(name)) _manager.RenameSpace(space, name);
            }));
            if (_manager.Config.Spaces.Count > 1)
                buttons.Children.Add(MakeButton("Delete…", () =>
                {
                    if (AppDialog.Confirm($"Delete \"{space.Name}\"?", "Its grids are removed. Their files go back to where they came from.", "Delete space"))
                        _manager.DeleteSpace(space);
                }));

            string grids = space.Grids.Count == 1 ? "1 grid" : $"{space.Grids.Count} grids";
            SpaceRows.Children.Add(new HeaderedContentControl { Header = space.Name, Tag = active ? $"{grids}, showing now" : grids, Content = buttons });
        }
    }

    private static Button MakeButton(string text, Action action)
    {
        var button = new Button { Content = text, Margin = new(8, 0, 0, 0) };
        button.Click += (_, _) => action();
        return button;
    }

    private void NewSpace_Click(object sender, RoutedEventArgs e)
    {
        var name = AppDialog.Ask("New space", "Starts empty. Your other grids stay in their space.", "", "Create space");
        if (!string.IsNullOrEmpty(name)) _manager.CreateSpace(name);
    }

    // ─── Shortcuts ──────────────────────────────────────────────────────────

    private void ShowHotkeys()
    {
        _recording = null;
        HotkeyRows.Children.Clear();
        foreach (var (id, label) in _manager.Actions)
        {
            var keys = _manager.HotkeyOf(id);
            var button = MakeButton(keys == "" ? "Set keys" : keys.Replace("+", " + "), () => { });
            button.MinWidth = 160;
            button.Click += (_, _) =>
            {
                if (_recording != null) return;
                button.Focus();
                _recording = button;
                button.Content = "Press keys…";
                _manager.RegisterHotkeys(on: false);
            };
            button.LostKeyboardFocus += (_, _) => { if (_recording == button) StopRecording(); };
            button.PreviewKeyDown += (_, e) => { if (_recording == button) Record(id, e); };
            HotkeyRows.Children.Add(new HeaderedContentControl
            {
                Header = label, Content = button, Tag = _manager.BlockedHotkeys.Contains(id) ? "Another app already uses these keys." : null
            });
        }
        HotkeyRows.Children.Add(new TextBlock { Text = "Click a shortcut and press the new keys. Delete removes it, Esc cancels.", Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new(0, 6, 0, 0) });
    }

    private void StopRecording()
    {
        _manager.RegisterHotkeys();
        ShowHotkeys();
    }

    private void Record(string action, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (key == Key.Escape) { StopRecording(); return; }

        string keys = "";
        if (key is not (Key.Delete or Key.Back))
        {
            // Without Ctrl, Alt or Windows the key would stop working in every other app.
            bool functionKey = key is >= Key.F1 and <= Key.F24;
            if (!functionKey && (Keyboard.Modifiers & ~ModifierKeys.Shift) == 0) return;
            keys = new KeyGestureConverter().ConvertToInvariantString(new KeyGesture(key, Keyboard.Modifiers))!;
        }
        _recording = null;
        _manager.SetHotkey(action, keys);
        ShowHotkeys();
    }

    private void ShowShortcuts()
    {
        (string What, string How)[] rows =
        [
            ("Draw a new grid", "Ctrl + drag on the desktop"),
            ("Hide or show grids and icons", "Ctrl + double-click the desktop"),
            ("Hide or show only desktop icons", "Ctrl + right double-click the desktop"),
            ("Move several grids together", "Shift + click their title bars, then drag one"),
            ("Combine grids into tabs", "Drop one title bar on another"),
            ("Switch tabs", "Click, or scroll over the title bar"),
            ("Rename a grid", "Double-click its title"),
            ("Roll up all grids", "Ctrl + click the arrow"),
            ("Open a grid only when you need it", "Drag it to the edge of the screen"),
        ];
        foreach (var (what, how) in rows)
            ShortcutRows.Children.Add(new HeaderedContentControl { Header = what, Content = new TextBlock { Text = how, Foreground = (Brush)FindResource("Label") } });
    }

    // ─── Privacy ────────────────────────────────────────────────────────────

    private void ShowPrivacy()
    {
        var config = _manager.Config;
        (Privacy.IsChecked, PrivacyNames.IsChecked, PrivacyIcons.IsChecked, PrivacyTitles.IsChecked, PrivacyDesktop.IsChecked) =
            (config.Privacy, config.PrivacyNames, config.PrivacyIcons, config.PrivacyTitles, config.PrivacyDesktop);
    }

    private void Privacy_Click(object sender, RoutedEventArgs e) => _manager.ChangePrivacy(() =>
    {
        var config = _manager.Config;
        config.Privacy = Privacy.IsChecked == true;
        config.PrivacyNames = PrivacyNames.IsChecked == true;
        config.PrivacyIcons = PrivacyIcons.IsChecked == true;
        config.PrivacyTitles = PrivacyTitles.IsChecked == true;
        config.PrivacyDesktop = PrivacyDesktop.IsChecked == true;
    });

    // ─── General ────────────────────────────────────────────────────────────

    private void Autostart_Click(object sender, RoutedEventArgs e)
    {
        if (Autostart.IsChecked == true) AutostartHelper.EnableAutostart();
        else AutostartHelper.DisableAutostart();
    }

    private void Notifications_Click(object sender, RoutedEventArgs e)
    {
        _manager.Config.NotificationsEnabled = Notifications.IsChecked == true;
        _manager.SaveSoon();
    }

    private void ShowRecycleBin() => RecycleBin.IsChecked = Helpers.RecycleBin.Shown;

    private void RecycleBin_Click(object sender, RoutedEventArgs e) => _manager.ShowRecycleBin(RecycleBin.IsChecked == true);

    private void Lock_Click(object sender, RoutedEventArgs e)
    {
        _manager.Config.LockGrids = LockGrids.IsChecked == true;
        _manager.ApplyTheme();
    }

    private void Behavior_Click(object sender, RoutedEventArgs e)
    {
        _manager.Config.SingleClick = SingleClick.IsChecked == true;
        _manager.Config.ClickToOpen = ClickToOpen.IsChecked == true;
        _manager.Config.FolderHome = FolderHome.IsChecked == true;
        _manager.SaveSoon();
    }

    private void Updates_Click(object sender, RoutedEventArgs e)
    {
        _manager.Config.CheckForUpdates = LookForUpdates.IsChecked == true;
        _manager.Config.InstallUpdates = InstallUpdates.IsChecked == true;
        _manager.SaveSoon();
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        UpdateRow.Tag = "Checking…";
        var releases = await UpdateService.GetReleasesAsync();
        var newer = releases?.Where(r => r.Version > UpdateService.Current).ToList();
        UpdateRow.Tag = newer == null ? "Couldn't reach GitHub. Check your connection and try again."
            : newer.Count == 0 ? "You have the latest version." : $"Version {newer[0].Version} is available.";
        UpdateButton.IsEnabled = true;
        if (newer?.Count > 0) new UpdateWindow(_manager, newer, installed: false) { Owner = this }.Show();
    }

    private void Data_Click(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", $"\"{_manager.DataDir}\"");

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (!AppDialog.Confirm("Start over?", "This deletes all grids and spaces and restores the default look. Your files go back to the desktop.", "Reset DeskManager")) return;
        _manager.Reset();
        ShowLook();
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeskManager.Helpers;
using DeskManager.Models;
using DeskManager.Services;

namespace DeskManager.Windows;

/// Every item of every grid in one window, opened with a shortcut.
public partial class OverviewWindow : Window
{
    private readonly GridManager _manager;
    private readonly CancellationTokenSource _cancel = new();
    private readonly List<(IconItemData Item, Border Tile)> _tiles = [];
    private readonly Brush _tileBack = new SolidColorBrush(Color.FromArgb(0x1F, 255, 255, 255));
    private readonly Brush _tileLine = new SolidColorBrush(Color.FromArgb(0x29, 255, 255, 255));
    private readonly Brush _selectedBack = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0));
    private readonly Brush _selectedLine = new SolidColorBrush(Color.FromArgb(0x8C, 255, 255, 255));
    private readonly Dictionary<IconItemData, ImageSource> _icons = [];
    private Window? _settings;
    private Point? _mouse;
    private string _query = "";
    private int _selected;

    private OverviewConfig Settings => _manager.Config.Overview;

    public OverviewWindow(GridManager manager)
    {
        _manager = manager;
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        Scroller.MaxHeight = area.Height * 0.85 - 80;
        Foreground = ThemeService.Brush(manager.Config.Theme.TextColor);
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(Hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
            Win32Helper.Acrylic(Hwnd, GlassTint());
        };
        Glass.Background = new SolidColorBrush(GlassTint());
        Loaded += (_, _) => Win32Helper.Focus(Hwnd);
        SizeChanged += (_, _) => Top = area.Top + Math.Max(0, (area.Height - ActualHeight) / 2);
        Closed += (_, _) => _cancel.Cancel();
        ShowSections();
    }

    private IntPtr Hwnd => new WindowInteropHelper(this).Handle;

    /// The grid background color, strong enough to read on any wallpaper.
    private Color GlassTint()
    {
        var c = ThemeService.Parse(_manager.Config.Theme.GridBackground);
        return Color.FromArgb(0x30, c.R, c.G, c.B);
    }

    /// True for clicks on the overview or its settings.
    public bool Contains(Win32Helper.POINT point) => Inside(this, point) || (_settings != null && Inside(_settings, point));

    private static bool Inside(Window window, Win32Helper.POINT point)
    {
        var at = window.PointFromScreen(new Point(point.X, point.Y));
        return at.X >= 0 && at.Y >= 0 && at.X < window.ActualWidth && at.Y < window.ActualHeight;
    }

    private void ShowSections()
    {
        Sections.Children.Clear();
        _tiles.Clear();
        QueryText.Text = _query == "" ? "Type to search" : _query;
        QueryText.Opacity = _query == "" ? 0.7 : 1;

        int pixels = Overview.IconPixels(Settings.IconSize);
        FitWidth(pixels + 60);
        foreach (var section in Overview.Build(_manager.ActiveSpace, Settings, _query))
        {
            var title = new TextBlock { FontFamily = (FontFamily)FindResource("TitleFont"), FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new(2, 12, 0, 8) };
            title.Inlines.Add(section.Grid.Title);
            title.Inlines.Add(new System.Windows.Documents.Run($"   {section.Items.Count}") { FontWeight = FontWeights.Normal, FontSize = 12 });
            title.SetResourceReference(EffectProperty, "TextShadow");
            Sections.Children.Add(title);

            var panel = new WrapPanel();
            foreach (var item in section.Items) panel.Children.Add(Tile(item, pixels));
            Sections.Children.Add(panel);
        }
        if (_tiles.Count == 0)
            Sections.Children.Add(new TextBlock { Text = _query == "" ? "Your grids are empty." : "Nothing found.", Opacity = 0.7, Margin = new(2, 16, 0, 8) });
        Select(0);
    }

    /// Whole columns of tiles, so no gap is left on the right.
    private void FitWidth(int tile)
    {
        var area = SystemParameters.WorkArea;
        Width = Overview.Fit(Math.Min(1200, area.Width * 0.9), tile).Width;
        Left = area.Left + (area.Width - Width) / 2;
    }

    private Border Tile(IconItemData item, int pixels)
    {
        var icon = new Image { Width = pixels, Height = pixels };
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(icon);
        if (Settings.Names)
        {
            var name = new TextBlock { Text = item.Name, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, Margin = new(4, 7, 4, 0) };
            name.SetResourceReference(EffectProperty, "TextShadow");
            content.Children.Add(name);
        }
        var tile = new Border
        {
            Width = pixels + 60, Height = Settings.Names ? pixels + 50 : pixels + 28, Margin = new(0, 0, 10, 10),
            CornerRadius = new(12), BorderThickness = new(1), Child = content, ToolTip = item.Name, Cursor = Cursors.Hand,
        };
        int index = _tiles.Count;
        _tiles.Add((item, tile));
        // Rebuilding or scrolling moves tiles under a resting cursor; only a real mouse move selects.
        tile.MouseMove += (_, e) =>
        {
            var at = e.GetPosition(this);
            if (_mouse == at) return;
            _mouse = at;
            Select(index);
        };
        tile.MouseLeftButtonUp += (_, _) => { Select(index); OpenSelected(); };
        var theme = _manager.Config.Theme;
        if (_icons.TryGetValue(item, out var known)) icon.Source = known;
        else IconHelper.Load(item.IconSource, pixels * 2, theme.IconTint, theme.TintStrength, _cancel.Token, image => icon.Source = _icons[item] = image);
        return tile;
    }

    private void Select(int index)
    {
        if (_tiles.Count == 0) return;
        _selected = Math.Clamp(index, 0, _tiles.Count - 1);
        for (int i = 0; i < _tiles.Count; i++)
        {
            bool on = i == _selected;
            _tiles[i].Tile.Background = on ? _selectedBack : Settings.Tiles ? _tileBack : Brushes.Transparent;
            _tiles[i].Tile.BorderBrush = on ? _selectedLine : Settings.Tiles ? _tileLine : Brushes.Transparent;
        }
        _tiles[_selected].Tile.BringIntoView();
    }

    /// How many tiles fit in one row of the selected tile's section.
    private int Columns()
    {
        var tile = _tiles[_selected].Tile;
        return Math.Max(1, (int)((tile.Parent as FrameworkElement)!.ActualWidth / (tile.Width + tile.Margin.Right)));
    }

    private void OpenSelected()
    {
        if (_tiles.Count == 0) return;
        var item = _tiles[_selected].Item;
        if (Settings.CloseAfterOpen) Close();
        _manager.Open(item);
    }

    private void OnText(object sender, TextCompositionEventArgs e)
    {
        if (e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
        _query += e.Text;
        ShowSections();
        e.Handled = true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Enter: OpenSelected(); break;
            case Key.Back when _query.Length > 0: _query = _query[..^1]; ShowSections(); break;
            case Key.Left: Select(_selected - 1); break;
            case Key.Right: Select(_selected + 1); break;
            case Key.Up when _tiles.Count > 0: Select(_selected - Columns()); break;
            case Key.Down when _tiles.Count > 0: Select(_selected + Columns()); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Gear_Click(object sender, RoutedEventArgs e)
    {
        if (_settings != null) { _settings.Close(); return; }
        ShowSettings();
        ((Grid)SettingsPanel.Parent)?.Children.Remove(SettingsPanel);
        SettingsPanel.Visibility = Visibility.Visible;
        SettingsPanel.Margin = new(0);
        // Its own window, so the overview keeps its size however few grids it shows.
        _settings = new Window
        {
            Owner = this, Content = SettingsPanel, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight,
            FontFamily = FontFamily,
        };
        PlaceSettings();
        _settings.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { _settings.Close(); e.Handled = true; } };
        _settings.Closed += (_, _) => { _settings.Content = null; _settings = null; GearButton.Tag = null; Win32Helper.Focus(Hwnd); };
        GearButton.Tag = "on";
        _settings.Show();
    }

    /// Under the gear, and never past the bottom of the screen (the list scrolls instead).
    private void PlaceSettings()
    {
        if (_settings == null) return;
        var area = SystemParameters.WorkArea;
        _settings.Left = Left + ActualWidth - SettingsPanel.Width - 25;
        _settings.Top = Top + 58;
        SettingsScroll.MaxHeight = Math.Max(160, area.Bottom - _settings.Top - 12 - 24);
    }

    private void ShowSettings()
    {
        SettingsList.Children.Clear();
        Heading("Overview");
        Switch("Names", Settings.Names, on => Settings.Names = on);
        SizeChoice();
        Switch("Tiles", Settings.Tiles, on => Settings.Tiles = on);
        Switch("Show empty grids", Settings.ShowEmpty, on => Settings.ShowEmpty = on);
        Switch("Close after opening", Settings.CloseAfterOpen, on => Settings.CloseAfterOpen = on);
        SettingsList.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Line"), Margin = new(-16, 8, -16, 4) });
        Heading("Grids in the overview");
        foreach (var grid in GridTabs.Roots(_manager.ActiveSpace).SelectMany(root => GridTabs.Tabs(_manager.ActiveSpace, root)))
            Switch(grid.Title, !Settings.HiddenGrids.Contains(grid.Id), on =>
            {
                Settings.HiddenGrids.Remove(grid.Id);
                if (!on) Settings.HiddenGrids.Add(grid.Id);
            });
    }

    private void Heading(string text) =>
        SettingsList.Children.Add(new TextBlock { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Muted"), Margin = new(0, 6, 0, 4) });

    private void Switch(string label, bool on, Action<bool> change)
    {
        var box = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, label);
        box.Click += (_, _) => { change(box.IsChecked == true); Changed(); };
        var row = new DockPanel { Margin = new(0, 4, 0, 4) };
        DockPanel.SetDock(box, Dock.Right);
        row.Children.Add(box);
        row.Children.Add(new TextBlock { Text = label, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        SettingsList.Children.Add(row);
    }

    private void SizeChoice()
    {
        var choice = new StackPanel { Orientation = Orientation.Horizontal, Background = (Brush)FindResource("Raised") };
        foreach (var size in new[] { "S", "M", "L" })
        {
            var button = new Button
            {
                Content = size, Width = 30, Height = 24, Focusable = false, Cursor = Cursors.Hand, BorderThickness = new(0),
                Background = size == Settings.IconSize ? (Brush)FindResource("Ink") : Brushes.Transparent,
                Foreground = size == Settings.IconSize ? (Brush)FindResource("Ground") : (Brush)FindResource("Muted"),
                Template = SizeButtonTemplate(),
            };
            AutomationProperties.SetName(button, $"Icon size {size}");
            button.Click += (_, _) => { Settings.IconSize = size; Changed(); ShowSettings(); };
            choice.Children.Add(button);
        }
        var row = new DockPanel { Margin = new(0, 4, 0, 4) };
        var frame = new Border { CornerRadius = new(7), Padding = new(2), Background = (Brush)FindResource("Raised"), Child = choice };
        DockPanel.SetDock(frame, Dock.Right);
        row.Children.Add(frame);
        row.Children.Add(new TextBlock { Text = "Icon size", FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        SettingsList.Children.Add(row);
    }

    private static ControlTemplate SizeButtonTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var text = new FrameworkElementFactory(typeof(ContentPresenter));
        text.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(text);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private void Changed()
    {
        _manager.SaveSoon();
        ShowSections();
        if (_settings != null) Dispatcher.BeginInvoke(PlaceSettings, System.Windows.Threading.DispatcherPriority.Loaded); // size and place follow the content
    }
}

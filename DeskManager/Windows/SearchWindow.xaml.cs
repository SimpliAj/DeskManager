using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using DeskManager.Helpers;
using DeskManager.Services;

namespace DeskManager.Windows;

public record SearchResult(GridItem Item, string Grid);

public partial class SearchWindow : Window
{
    private readonly GridManager _manager;
    private readonly List<SearchResult> _all;
    private bool _closing;

    public SearchWindow(GridManager manager)
    {
        _manager = manager;
        // Most used first, so an empty search is useful too.
        _all = manager.Config.Spaces.SelectMany(s => s.Grids).SelectMany(g => g.Items.Select(i => new SearchResult(new GridItem(i, i.Name), g.Title)))
            .OrderByDescending(r => r.Item.Data.Opened).ThenBy(r => r.Item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        InitializeComponent();
        Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
        Top = SystemParameters.WorkArea.Top + SystemParameters.WorkArea.Height * 0.22;
        Loaded += (_, _) => { Win32Helper.Focus(new WindowInteropHelper(this).Handle); Box.Focus(); ShowResults(); };
        Closing += (_, _) => _closing = true;
    }

    private void ShowResults()
    {
        var found = _all.Where(r => r.Item.Name.Contains(Box.Text.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(r => r.Item.Name.StartsWith(Box.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).Take(8).ToList();
        foreach (var r in found.Where(r => r.Item.Icon == null))
            IconHelper.Load(r.Item.Data.IconSource, 56, "", 0, CancellationToken.None, icon => r.Item.Icon = icon);
        Results.ItemsSource = found;
        Results.SelectedIndex = 0;
    }

    private void Box_TextChanged(object sender, TextChangedEventArgs e) => ShowResults();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Enter) OpenSelected();
        else if (e.Key is Key.Down or Key.Up)
            Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Math.Max(0, Results.Items.Count - 1));
        else return;
        e.Handled = true;
    }

    private void Results_Click(object sender, MouseButtonEventArgs e) => OpenSelected();

    private void OpenSelected()
    {
        if (Results.SelectedItem is not SearchResult result) return;
        Close();
        _manager.Open(result.Item.Data);
    }

    private void OnDeactivated(object? sender, EventArgs e) { if (!_closing) Close(); }
}

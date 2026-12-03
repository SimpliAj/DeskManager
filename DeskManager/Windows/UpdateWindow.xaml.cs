using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DeskManager.Helpers;
using DeskManager.Services;

namespace DeskManager.Windows;

/// Shows what is new, either before an update or after it.
public partial class UpdateWindow : Window
{
    private readonly GridManager _manager;
    private readonly ReleaseInfo _latest;
    private readonly bool _installed;

    public UpdateWindow(GridManager manager, List<ReleaseInfo> releases, bool installed)
    {
        _manager = manager;
        _latest = releases[0];
        _installed = installed;
        InitializeComponent();
        SourceInitialized += (_, _) => Win32Helper.DarkTitleBar(new WindowInteropHelper(this).Handle);

        Heading.Text = installed ? $"What's new in {_latest.Version}" : $"DeskManager {_latest.Version} is ready";
        Subtitle.Text = installed ? "DeskManager was updated." : $"You have {UpdateService.Current}. Your grids and files stay as they are.";
        if (installed)
        {
            MainButton.Content = "Close";
            SkipButton.Visibility = LaterButton.Visibility = Visibility.Collapsed;
        }
        foreach (var release in releases)
        {
            if (releases.Count > 1) AddLine($"Version {release.Version}", 17, FontWeights.SemiBold, top: 16);
            ShowNotes(release.Notes);
        }
    }

    /// Shows the parts of Markdown that release notes use: headings, lists and paragraphs.
    private void ShowNotes(string notes)
    {
        foreach (var raw in notes.Replace("\r", "").Split('\n'))
        {
            var line = Regex.Replace(raw.Trim(), @"\[([^\]]+)\]\([^)]+\)", "$1").Replace("**", "").Replace("`", "");
            if (line == "" || line.StartsWith("---") || line.StartsWith("![") || line.StartsWith('<')) continue;
            if (line.StartsWith('#')) AddLine(line.TrimStart('#', ' '), 14, FontWeights.SemiBold, top: 14);
            else if (line.StartsWith("- ") || line.StartsWith("* ")) AddBullet(line[2..]);
            else AddLine(line, 13, FontWeights.Normal, top: 6);
        }
        if (Notes.Children.Count == 0) AddLine("No details were published for this version.", 13, FontWeights.Normal, top: 12);
    }

    private TextBlock AddLine(string text, double size, FontWeight weight, double top)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5, Margin = new(0, top, 0, 0) };
        Notes.Children.Add(block);
        return block;
    }

    private void AddBullet(string text)
    {
        var row = new DockPanel { Margin = new(0, 6, 0, 0) };
        row.Children.Add(new Border { Width = 4, Height = 14, CornerRadius = new(2), Background = (Brush)FindResource("Label"), Margin = new(0, 3, 10, 0), VerticalAlignment = VerticalAlignment.Top });
        row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 19.5 });
        Notes.Children.Add(row);
    }

    private async void Main_Click(object sender, RoutedEventArgs e)
    {
        if (_installed) { Close(); return; }

        MainButton.IsEnabled = SkipButton.IsEnabled = LaterButton.IsEnabled = false;
        Error.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Visible;
        var error = await UpdateService.InstallAsync(_latest, percent => { Progress.Value = percent; MainButton.Content = $"Downloading {percent}%"; });
        if (error == null) { MainButton.Content = "Installing…"; return; }

        Error.Text = error;
        Error.Visibility = Visibility.Visible;
        Progress.Visibility = Visibility.Collapsed;
        MainButton.Content = "Try again";
        MainButton.IsEnabled = SkipButton.IsEnabled = LaterButton.IsEnabled = true;
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        _manager.Config.SkippedVersion = _latest.Version.ToString();
        _manager.SaveSoon();
        Close();
    }

    private void Later_Click(object sender, RoutedEventArgs e) => Close();
}

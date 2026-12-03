using System.Windows;
using System.Windows.Interop;
using DeskManager.Helpers;

namespace DeskManager.Windows;

public partial class AppDialog : Window
{
    private AppDialog(string heading, string message, string ok, string style)
    {
        InitializeComponent();
        Heading.Text = heading;
        Message.Text = message;
        OkButton.Content = ok;
        OkButton.Style = (Style)FindResource(style);
        Loaded += (_, _) => Win32Helper.Focus(new WindowInteropHelper(this).Handle);
        SourceInitialized += (_, _) => Win32Helper.DarkTitleBar(new WindowInteropHelper(this).Handle);
    }

    public static bool Confirm(string heading, string message, string ok)
    {
        var dialog = new AppDialog(heading, message, ok, "DangerButton");
        dialog.Input.Visibility = Visibility.Collapsed;
        return dialog.ShowDialog() == true;
    }

    public static string? Ask(string heading, string message, string value, string ok = "Save")
    {
        var dialog = new AppDialog(heading, message, ok, "PrimaryButton");
        dialog.Input.Text = value;
        dialog.Loaded += (_, _) => { dialog.Input.Focus(); dialog.Input.SelectAll(); };
        return dialog.ShowDialog() == true ? dialog.Input.Text.Trim() : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

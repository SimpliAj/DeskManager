using System.Windows;
using System.Windows.Media;
using DeskManager.Models;

namespace DeskManager.Services;

public static class ThemeService
{
    public static readonly (string Name, string Hex)[] Colors =
    [
        ("Yellow", "#FFC24B"), ("Orange", "#FF9A5C"), ("Red", "#FF7A7A"), ("Pink", "#F48FC0"), ("Purple", "#B79CFF"),
        ("Blue", "#7DB2FF"), ("Teal", "#5CD0C0"), ("Green", "#8FD16A"), ("Grey", "#AEBBC7"), ("White", "#F1F4F6"),
    ];

    public static readonly (string Name, ThemeConfig Theme)[] Presets =
    [
        ("Graphite", new ThemeConfig()),
        ("Paper", new ThemeConfig { GridBackground = "#EBF6F7F8", TitleBarColor = "#FFDDE2E6", BorderColor = "#50808A94", TextColor = "#FF1D2125" }),
        ("Clear", new ThemeConfig { GridBackground = "#50101316", TitleBarColor = "#80101316", BorderColor = "#40FFFFFF", TextColor = "#FFFFFFFF" }),
        ("Harbor", new ThemeConfig { GridBackground = "#D9173543", TitleBarColor = "#F01F4759", BorderColor = "#507FC4D6", TextColor = "#FFEAF6F9" }),
        ("Plum", new ThemeConfig { GridBackground = "#D9332438", TitleBarColor = "#F045304C", BorderColor = "#50C9A0D6", TextColor = "#FFF8EFFA" }),
    ];

    public static void Apply(ThemeConfig theme)
    {
        var res = Application.Current.Resources;
        res["GridBackgroundBrush"] = Brush(Clickable(theme.GridBackground));
        res["TitleBarBrush"]       = Brush(theme.TitleBarColor);
        res["GridBorderBrush"]     = Brush(theme.BorderColor);
        res["GridTextBrush"]       = Brush(theme.TextColor);
        res["GridCorner"]          = new CornerRadius(theme.CornerRadius);
        res["ItemIconSize"]        = (double)theme.IconSize;
        res["ItemWidth"]           = theme.IconSize + 38.0;
    }

    /// Windows sends clicks on fully transparent areas to whatever is behind them, so at least a trace of color stays.
    private static string Clickable(string hex) => WithAlpha(hex, Math.Max((byte)1, Parse(hex).A));

    public static Color Parse(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return System.Windows.Media.Colors.Gray; }
    }

    public static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush(Parse(hex));
        brush.Freeze();
        return brush;
    }

    public static string WithAlpha(string hex, byte alpha)
    {
        var c = Parse(hex);
        return $"#{alpha:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    }
}

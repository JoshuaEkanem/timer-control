using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace ChurchTimer;

public static class AppTheme
{
    public static readonly string[] Names = { "Midnight", "Charcoal", "Daylight", "Army" };

    private static readonly string[] Keys =
    {
        "Bg", "Surface", "SurfaceAlt", "Border", "Text", "TextMuted",
        "Accent", "AccentText", "Highlight", "Warn", "Danger"
    };

    private static readonly Dictionary<string, string[]> Palettes = new()
    {
        ["Midnight"] = new[]
        {
            "#0B1220", "#121C2F", "#1A2740", "#2A3A57", "#E8EEF9", "#8FA0BF",
            "#4C8DFF", "#FFFFFF", "#16335C", "#FFB300", "#FF5A4F"
        },
        ["Charcoal"] = new[]
        {
            "#111111", "#1B1B1B", "#262626", "#363636", "#F2F2F2", "#9A9A9A",
            "#FFB300", "#1A1A1A", "#3A2F10", "#FFB300", "#FF5A4F"
        },
        ["Daylight"] = new[]
        {
            "#F3F5F9", "#FFFFFF", "#EDF1F7", "#D5DCE8", "#1B2433", "#5F6B80",
            "#2F6FED", "#FFFFFF", "#DCE8FF", "#C77700", "#D92D20"
        },
        ["Army"] = new[]
        {
            "#0E140B", "#162012", "#1F2C1A", "#34472D", "#E6EBDD", "#9AA88C",
            "#8FB339", "#0E140B", "#26391F", "#FFB300", "#FF5A4F"
        }
    };

    public static void Apply(string name)
    {
        if (!Palettes.TryGetValue(name, out var colors)) colors = Palettes["Midnight"];
        for (int i = 0; i < Keys.Length; i++)
        {
            var color = (Color)ColorConverter.ConvertFromString(colors[i])!;
            Application.Current.Resources[Keys[i]] = new SolidColorBrush(color);
        }
    }

    public static Brush Get(string key) => (Brush)Application.Current.Resources[key];
}

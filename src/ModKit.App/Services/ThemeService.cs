using System.Windows;
using System.Windows.Media;
using ModKit.Core;

namespace ModKit.App.Services;

/// <summary>
/// Re-colors the accent at runtime. Theme.xaml's controls use DynamicResource, so putting new Color/Brush entries into the
/// application resources (which win over the merged Theme dictionary) restyles every open window immediately.
/// </summary>
public static class ThemeService
{
    public static void ApplyAccent(double hue)
    {
        var c = AccentPalette.ForHue(hue);
        var res = Application.Current.Resources;
        Set(res, "Accent", c.Accent);
        Set(res, "AccentHover", c.Hover);
        Set(res, "AccentPressed", c.Pressed);
        Set(res, "AccentSubtle", c.Subtle);
        Set(res, "OnAccent", c.OnAccent);

        // Legacy aliases and the system colors that built-in templates use for selections.
        res["Accent"] = new SolidColorBrush(ToColor(c.Accent));
        res["AccentHover"] = new SolidColorBrush(ToColor(c.Hover));
        res[SystemColors.HighlightBrushKey] = new SolidColorBrush(ToColor(c.Subtle));
    }

    /// <summary>Sets Color.&lt;name&gt; and Brush.&lt;name&gt;.</summary>
    static void Set(ResourceDictionary res, string name, Rgb rgb)
    {
        var color = ToColor(rgb);
        res["Color." + name] = color;
        res["Brush." + name] = new SolidColorBrush(color);
    }

    static Color ToColor(Rgb c) => Color.FromRgb(c.R, c.G, c.B);
}

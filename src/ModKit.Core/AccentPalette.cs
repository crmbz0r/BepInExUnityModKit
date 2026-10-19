namespace ModKit.Core;

/// <summary>One sRGB color (no alpha).</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>WCAG relative luminance, 0 (black) to 1 (white).</summary>
    public double Luminance
    {
        get
        {
            static double Lin(byte c) { var s = c / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Lin(R) + 0.7152 * Lin(G) + 0.0722 * Lin(B);
        }
    }
}

/// <summary>The accent colors the theme derives from one hue (Theme.xaml: Color.Accent, AccentHover, AccentPressed, AccentSubtle, OnAccent).</summary>
public sealed record AccentColors(Rgb Accent, Rgb Hover, Rgb Pressed, Rgb Subtle, Rgb OnAccent);

/// <summary>
/// Shifts the built-in blue accent family to any hue while keeping each color's saturation and brightness, so the whole
/// theme (buttons, selection, tab underline) changes together. Pure math, no WPF.
/// </summary>
public static class AccentPalette
{
    // The shipped colors from Theme.xaml.
    static readonly Rgb BaseAccent = new(0x5B, 0x8C, 0xFF);
    static readonly Rgb BaseHover = new(0x7A, 0xA2, 0xFF);
    static readonly Rgb BasePressed = new(0x45, 0x6F, 0xDB);
    static readonly Rgb BaseSubtle = new(0x26, 0x36, 0x5A);
    static readonly Rgb Light = new(0xFF, 0xFF, 0xFF);
    static readonly Rgb Dark = new(0x10, 0x11, 0x14);

    /// <summary>Hue (degrees) of the shipped blue; the slider's default.</summary>
    public const double DefaultHue = 222;

    public static bool IsDefault(double hue) => Math.Abs(Normalize(hue) - DefaultHue) < 0.5;

    public static double Normalize(double hue)
    {
        if (double.IsNaN(hue) || double.IsInfinity(hue)) return DefaultHue;
        var h = hue % 360;
        return h < 0 ? h + 360 : h;
    }

    public static AccentColors ForHue(double hue)
    {
        if (IsDefault(hue)) return new AccentColors(BaseAccent, BaseHover, BasePressed, BaseSubtle, Light);
        var delta = Normalize(hue) - Hsv(BaseAccent).H;
        var accent = Shift(BaseAccent, delta);
        // White text on a bright yellow/green accent is unreadable, so those get dark text.
        var onAccent = accent.Luminance > 0.4 ? Dark : Light;
        return new AccentColors(accent, Shift(BaseHover, delta), Shift(BasePressed, delta), Shift(BaseSubtle, delta), onAccent);
    }

    static Rgb Shift(Rgb c, double deltaHue)
    {
        var (h, s, v) = Hsv(c);
        return FromHsv(Normalize(h + deltaHue), s, v);
    }

    public static (double H, double S, double V) Hsv(Rgb c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0
            : max == r ? 60 * (((g - b) / d) % 6)
            : max == g ? 60 * ((b - r) / d + 2)
            : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    public static Rgb FromHsv(double h, double s, double v)
    {
        h = Normalize(h);
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        static byte B(double d) => (byte)Math.Round(Math.Clamp(d, 0, 1) * 255);
        return new Rgb(B(r + m), B(g + m), B(b + m));
    }
}

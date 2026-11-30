using System;
using System.Windows.Media;

namespace SwarmDesk.E2ETests.Infrastructure;

public static class WcagContrastChecker
{
    public static Color CompositeOver(Color fg, Color bg, double brushOpacity = 1.0)
    {
        double a = Math.Clamp((fg.A / 255.0) * brushOpacity, 0.0, 1.0);
        byte r = (byte)Math.Round(fg.R * a + bg.R * (1.0 - a));
        byte g = (byte)Math.Round(fg.G * a + bg.G * (1.0 - a));
        byte b = (byte)Math.Round(fg.B * a + bg.B * (1.0 - a));
        return Color.FromRgb(r, g, b);
    }

    public static Color ResolveEffectiveColor(Brush? brush, Color backingColor)
    {
        if (brush is SolidColorBrush scb)
            return CompositeOver(scb.Color, backingColor, scb.Opacity);

        return backingColor;
    }

    public static double RelativeLuminance(Color c)
    {
        double r = Linearize(c.R / 255.0);
        double g = Linearize(c.G / 255.0);
        double b = Linearize(c.B / 255.0);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    public static double ContrastRatio(Color a, Color b)
    {
        double l1 = RelativeLuminance(a);
        double l2 = RelativeLuminance(b);
        double bright = Math.Max(l1, l2);
        double dark = Math.Min(l1, l2);
        return (bright + 0.05) / (dark + 0.05);
    }

    public static double ContrastRatio(Brush foreground, Brush background, Color rootBackdrop)
    {
        Color effectiveBg = ResolveEffectiveColor(background, rootBackdrop);
        Color effectiveFg = ResolveEffectiveColor(foreground, effectiveBg);
        return ContrastRatio(effectiveFg, effectiveBg);
    }

    private static double Linearize(double srgb)
    {
        return srgb <= 0.03928
            ? srgb / 12.92
            : Math.Pow((srgb + 0.055) / 1.055, 2.4);
    }
}

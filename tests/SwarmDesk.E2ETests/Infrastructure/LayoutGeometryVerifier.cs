using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SwarmDesk.E2ETests.Infrastructure;

public static class LayoutGeometryVerifier
{
    public static Rect GetBoundsRelativeTo(FrameworkElement element, Visual ancestor)
    {
        return element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    public static bool IsVisibleAndMeasured(FrameworkElement element) =>
        element.IsVisible && element.ActualWidth > 0.5 && element.ActualHeight > 0.5;

    public static void AssertContainedIn(
        FrameworkElement element,
        FrameworkElement container,
        double toleranceDip = 1.0,
        string? label = null)
    {
        string name = label ?? (string.IsNullOrEmpty(element.Name) ? element.GetType().Name : element.Name);
        if (!IsVisibleAndMeasured(element))
            throw new Xunit.Sdk.XunitException($"Element '{name}' is not visible or has zero size ({element.ActualWidth:F1}x{element.ActualHeight:F1}).");

        Rect bounds = GetBoundsRelativeTo(element, container);
        double maxW = container.ActualWidth;
        double maxH = container.ActualHeight;

        if (bounds.Left < -toleranceDip ||
            bounds.Top < -toleranceDip ||
            bounds.Right > maxW + toleranceDip ||
            bounds.Bottom > maxH + toleranceDip)
        {
            throw new Xunit.Sdk.XunitException(
                $"Element '{name}' clipped outside container ({maxW:F1}x{maxH:F1}): bounds=[L:{bounds.Left:F1}, T:{bounds.Top:F1}, R:{bounds.Right:F1}, B:{bounds.Bottom:F1}].");
        }
    }

    public static void AssertNoPairwiseOverlap(
        IReadOnlyList<FrameworkElement> siblings,
        Visual ancestor,
        double maxOverlapDip = 0.5)
    {
        var rects = new List<(string Name, Rect Bounds)>();
        foreach (var el in siblings)
        {
            if (!IsVisibleAndMeasured(el)) continue;
            string name = string.IsNullOrEmpty(el.Name) ? UiTree.ExtractText(el) : el.Name;
            if (string.IsNullOrWhiteSpace(name)) name = el.GetType().Name;
            rects.Add((name, GetBoundsRelativeTo(el, ancestor)));
        }

        for (int i = 0; i < rects.Count; i++)
        {
            for (int j = i + 1; j < rects.Count; j++)
            {
                Rect inter = Rect.Intersect(rects[i].Bounds, rects[j].Bounds);
                if (!inter.IsEmpty && inter.Width > maxOverlapDip && inter.Height > maxOverlapDip)
                {
                    throw new Xunit.Sdk.XunitException(
                        $"Sibling overlap ({inter.Width:F1}x{inter.Height:F1} DIP) between '{rects[i].Name}' {rects[i].Bounds} and '{rects[j].Name}' {rects[j].Bounds}.");
                }
            }
        }
    }

    public static void AssertTextFits(TextBlock tb, double toleranceDip = 2.0)
    {
        if (!IsVisibleAndMeasured(tb) || string.IsNullOrEmpty(tb.Text))
            return;

        if (tb.TextWrapping == TextWrapping.Wrap || tb.TextTrimming != TextTrimming.None)
            return;

        var dpi = VisualTreeHelper.GetDpi(tb);
        var formatted = new FormattedText(
            tb.Text,
            CultureInfo.CurrentUICulture,
            tb.FlowDirection,
            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch),
            tb.FontSize,
            Brushes.Black,
            dpi.PixelsPerDip);

        if (formatted.Width > tb.ActualWidth + toleranceDip)
        {
            throw new Xunit.Sdk.XunitException(
                $"TextBlock '{tb.Name}' text ('{tb.Text}') overflows ActualWidth ({formatted.Width:F1} > {tb.ActualWidth:F1} DIP) without wrapping or ellipsis.");
        }
    }
}

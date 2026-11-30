using System;

namespace SwarmDesk.Models;

public readonly record struct IntRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);

    public bool Contains(int x, int y) =>
        x >= Left && x < Right && y >= Top && y < Bottom;

    public bool ContainsWithTolerance(int x, int y, int tol) =>
        x >= Left - tol && x < Right + tol && y >= Top - tol && y < Bottom + tol;

    public double DistanceSquaredTo(int x, int y)
    {
        double dx = x < Left ? Left - x : (x > Right ? x - Right : 0);
        double dy = y < Top ? Top - y : (y > Bottom ? y - Bottom : 0);
        return dx * dx + dy * dy;
    }
}

public enum MonitorLayoutMode
{
    KeepPerMonitor,
    PrimaryOnly,
    SpanAllMonitors,
    SpecificMonitor
}

public sealed class MonitorInfo
{
    public int Index { get; set; } = 1;
    public string DeviceName { get; set; } = @"\\.\DISPLAY1";
    public bool IsPrimary { get; set; }
    public IntRect BoundsPx { get; set; }
    public IntRect WorkAreaPx { get; set; }
    public uint DpiX { get; set; } = 96;
    public uint DpiY { get; set; } = 96;

    public double ScaleX => DpiX > 0 ? DpiX / 96.0 : 1.0;
    public double ScaleY => DpiY > 0 ? DpiY / 96.0 : 1.0;
    public int ScalePercent => (int)Math.Round(ScaleX * 100.0);

    public string ShortLabel => IsPrimary ? $"Display {Index} (Primary)" : $"Display {Index}";
    public string ResolutionLabel => $"{BoundsPx.Width}×{BoundsPx.Height}";
    public string FriendlyLabel => $"{ShortLabel} • {BoundsPx.Width}×{BoundsPx.Height} @ {ScalePercent}%";
}

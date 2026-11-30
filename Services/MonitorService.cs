using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

public sealed class MonitorService
{
    public List<MonitorInfo> GetMonitors()
    {
        var raw = new List<MonitorInfo>();

        try
        {
            Win32Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref Win32Native.RECT _, IntPtr _) =>
            {
                var mi = new Win32Native.MONITORINFOEX
                {
                    cbSize = Marshal.SizeOf<Win32Native.MONITORINFOEX>()
                };

                if (Win32Native.GetMonitorInfo(hMon, ref mi))
                {
                    uint dpiX = 96, dpiY = 96;
                    try
                    {
                        if (Win32Native.GetDpiForMonitor(hMon, Win32Native.MDT_EFFECTIVE_DPI, out uint dx, out uint dy) == 0 && dx > 0 && dy > 0)
                        {
                            dpiX = dx;
                            dpiY = dy;
                        }
                    }
                    catch
                    {
                        dpiX = 96;
                        dpiY = 96;
                    }

                    raw.Add(new MonitorInfo
                    {
                        DeviceName = mi.szDevice ?? string.Empty,
                        IsPrimary = (mi.dwFlags & Win32Native.MONITORINFOF_PRIMARY) != 0,
                        BoundsPx = new IntRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom),
                        WorkAreaPx = new IntRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom),
                        DpiX = dpiX,
                        DpiY = dpiY
                    });
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // Fall through to safe fallback below
        }

        if (raw.Count == 0)
        {
            uint dpi = 96;
            try
            {
                uint sysDpi = Win32Native.GetDpiForSystem();
                if (sysDpi > 0) dpi = sysDpi;
            }
            catch { }

            double scale = dpi / 96.0;
            int sysW = 0, sysH = 0;
            try
            {
                sysW = Win32Native.GetSystemMetrics(Win32Native.SM_CXSCREEN);
                sysH = Win32Native.GetSystemMetrics(Win32Native.SM_CYSCREEN);
            }
            catch { }

            int w = sysW > 0 ? sysW : Math.Max(800, (int)Math.Round(SystemParameters.PrimaryScreenWidth * scale));
            int h = sysH > 0 ? sysH : Math.Max(600, (int)Math.Round(SystemParameters.PrimaryScreenHeight * scale));
            var wa = SystemParameters.WorkArea;
            raw.Add(new MonitorInfo
            {
                Index = 1,
                DeviceName = @"\\.\DISPLAY1",
                IsPrimary = true,
                BoundsPx = new IntRect(0, 0, w, h),
                WorkAreaPx = new IntRect(
                    (int)Math.Round(wa.Left * scale),
                    (int)Math.Round(wa.Top * scale),
                    (int)Math.Round(wa.Right * scale),
                    (int)Math.Round(wa.Bottom * scale)),
                DpiX = dpi,
                DpiY = dpi
            });
            return raw;
        }

        // Order Primary as Display 1, then secondary displays left-to-right, top-to-bottom
        var ordered = raw
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.BoundsPx.Left)
            .ThenBy(m => m.BoundsPx.Top)
            .ToList();

        for (int i = 0; i < ordered.Count; i++)
            ordered[i].Index = i + 1;

        return ordered;
    }

    public static MonitorInfo GetPrimary(IReadOnlyList<MonitorInfo> monitors)
    {
        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    public static MonitorInfo FindMonitorForPoint(IReadOnlyList<MonitorInfo> monitors, int px, int py)
    {
        if (monitors.Count == 1)
            return monitors[0];

        foreach (var m in monitors)
        {
            if (m.BoundsPx.Contains(px, py))
                return m;
        }

        // If slightly outside due to icon edge/padding, pick nearest monitor
        MonitorInfo nearest = monitors[0];
        double bestDist = double.MaxValue;
        foreach (var m in monitors)
        {
            double d = m.BoundsPx.DistanceSquaredTo(px, py);
            if (d < bestDist)
            {
                bestDist = d;
                nearest = m;
            }
        }
        return nearest;
    }

    public static IntRect GetVirtualBoundsPx(IReadOnlyList<MonitorInfo> monitors)
    {
        if (monitors.Count == 0)
            return new IntRect(0, 0, 1920, 1080);

        int minL = monitors.Min(m => m.BoundsPx.Left);
        int minT = monitors.Min(m => m.BoundsPx.Top);
        int maxR = monitors.Max(m => m.BoundsPx.Right);
        int maxB = monitors.Max(m => m.BoundsPx.Bottom);
        return new IntRect(minL, minT, maxR, maxB);
    }
}

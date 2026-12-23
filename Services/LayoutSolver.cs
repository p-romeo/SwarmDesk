using System;
using System.Collections.Generic;
using System.Linq;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

public sealed class LayoutSolver
{
    public static readonly IReadOnlyDictionary<string, string> DefaultZoneColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["top-left"] = "#60CDFF",
        ["left-column"] = "#60CDFF",
        ["top-right"] = "#9B8AFB",
        ["right-column"] = "#9B8AFB",
        ["bottom-left"] = "#6CCB5F",
        ["bottom-right"] = "#F472B6",
        ["top-row"] = "#FCE100",
        ["center"] = "#A78BFA"
    };

    private sealed class MonitorGrid
    {
        public MonitorInfo Monitor { get; }
        public int OriginX { get; }
        public int OriginY { get; }
        public int CellW { get; }
        public int CellH { get; }
        public int Cols { get; }
        public int Rows { get; }
        public HashSet<(int Col, int Row)> Occupied { get; } = new();

        public MonitorGrid(MonitorInfo monitor, List<DesktopItem> itemsOnMonitor, int cellW, int cellH)
        {
            Monitor = monitor;
            CellW = cellW;
            CellH = cellH;

            var wa = monitor.WorkAreaPx;
            (OriginX, OriginY) = DetectGridOrigin(itemsOnMonitor, wa, cellW, cellH);

            int availW = Math.Max(cellW * 2, wa.Right - OriginX);
            int availH = Math.Max(cellH * 2, wa.Bottom - OriginY);

            Cols = Math.Max(2, availW / cellW);
            Rows = Math.Max(2, availH / cellH);
        }

        public bool TryClaimCell(string zone, out int x, out int y)
        {
            foreach (var c in GetZoneCandidateCells(zone, Cols, Rows))
            {
                if (Occupied.Add(c))
                {
                    x = OriginX + c.Col * CellW;
                    y = OriginY + c.Row * CellH;
                    return true;
                }
            }

            for (int c = 0; c < Cols; c++)
            {
                for (int r = 0; r < Rows; r++)
                {
                    if (Occupied.Add((c, r)))
                    {
                        x = OriginX + c * CellW;
                        y = OriginY + r * CellH;
                        return true;
                    }
                }
            }

            x = OriginX;
            y = OriginY;
            return false;
        }
    }

    public void Solve(
        OrganizationPlan plan,
        List<DesktopItem> scannedItems,
        (int SpacingX, int SpacingY) spacing,
        IReadOnlyList<MonitorInfo>? monitors = null,
        MonitorLayoutMode layoutMode = MonitorLayoutMode.KeepPerMonitor,
        int specificMonitorIndex = 1)
    {
        var activeMonitors = monitors is { Count: > 0 }
            ? monitors
            : new MonitorService().GetMonitors();

        var primary = MonitorService.GetPrimary(activeMonitors);
        int cellW = Math.Max(78, spacing.SpacingX);
        int cellH = Math.Max(86, spacing.SpacingY);

        var grids = new Dictionary<int, MonitorGrid>();
        foreach (var mon in activeMonitors)
        {
            var monItems = scannedItems
                .Where(i => mon.BoundsPx.ContainsWithTolerance(i.X, i.Y, 16))
                .ToList();
            grids[mon.Index] = new MonitorGrid(mon, monItems, cellW, cellH);
        }

        var spatialMonitors = activeMonitors
            .OrderBy(m => m.BoundsPx.Left)
            .ThenBy(m => m.BoundsPx.Top)
            .ToList();

        int ResolvePreferredMonitor(string zone, int sourceX, int sourceY)
        {
            if (activeMonitors.Count == 1)
                return primary.Index;

            switch (layoutMode)
            {
                case MonitorLayoutMode.PrimaryOnly:
                    return primary.Index;

                case MonitorLayoutMode.SpecificMonitor:
                    return grids.ContainsKey(specificMonitorIndex) ? specificMonitorIndex : primary.Index;

                case MonitorLayoutMode.SpanAllMonitors:
                    // Map spatial zones to physical monitor positions left-to-right
                    // (works accurately even when Display 2 is to the left of Primary at negative X)
                    return zone switch
                    {
                        "top-left" or "left-column" or "bottom-left" => spatialMonitors[0].Index,
                        "top-right" or "right-column" or "bottom-right" => spatialMonitors[^1].Index,
                        "center" or "top-row" => spatialMonitors.Count >= 3
                            ? spatialMonitors[spatialMonitors.Count / 2].Index
                            : primary.Index,
                        _ => primary.Index
                    };

                case MonitorLayoutMode.KeepPerMonitor:
                default:
                    var srcMon = MonitorService.FindMonitorForPoint(activeMonitors, sourceX, sourceY);
                    return srcMon.Index;
            }
        }

        (int X, int Y, int MonitorIndex) ClaimOnMonitor(int preferredMonitorIndex, string zone)
        {
            if (grids.TryGetValue(preferredMonitorIndex, out var prefGrid) &&
                prefGrid.TryClaimCell(zone, out int x, out int y))
            {
                return (x, y, prefGrid.Monitor.Index);
            }

            // Overflow cleanly onto any other monitor with free grid cells
            foreach (var mon in activeMonitors)
            {
                if (mon.Index == preferredMonitorIndex) continue;
                if (grids[mon.Index].TryClaimCell(zone, out int ox, out int oy))
                    return (ox, oy, mon.Index);
            }

            // Absolute fallback if every single cell on all monitors is occupied
            var fallback = grids.TryGetValue(preferredMonitorIndex, out var fg) ? fg : grids[primary.Index];
            return (fallback.OriginX, fallback.OriginY, fallback.Monitor.Index);
        }

        // Ensure zone colors exist
        foreach (var kvp in DefaultZoneColors)
        {
            if (!plan.ZoneColors.ContainsKey(kvp.Key))
                plan.ZoneColors[kvp.Key] = kvp.Value;
        }

        // 0. Lock pinned icons first at their exact current screen coordinates and reserve their grid cell
        //    so no new folder or rearranged icon ever overlaps a pinned icon.
        var placedAlready = new HashSet<PlannedIconPlacement>(ReferenceEqualityComparer.Instance);
        foreach (var placement in plan.IconPlacements.Where(p => p.IsPinned))
        {
            var srcMon = MonitorService.FindMonitorForPoint(activeMonitors, placement.SourceX, placement.SourceY);
            placement.TargetX = placement.SourceX;
            placement.TargetY = placement.SourceY;
            placement.TargetMonitorIndex = srcMon.Index;

            if (grids.TryGetValue(srcMon.Index, out var pinGrid))
            {
                int col = Math.Clamp((int)Math.Round((placement.SourceX - pinGrid.OriginX) / (double)pinGrid.CellW), 0, pinGrid.Cols - 1);
                int row = Math.Clamp((int)Math.Round((placement.SourceY - pinGrid.OriginY) / (double)pinGrid.CellH), 0, pinGrid.Rows - 1);
                pinGrid.Occupied.Add((col, row));
            }

            placedAlready.Add(placement);
        }

        // 1. Place folders to create first so files moving into them know exact drop coordinates
        var folderCoords = new Dictionary<string, (int X, int Y, int MonitorIndex)>(StringComparer.OrdinalIgnoreCase);
        var folderZones = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var folder in plan.FoldersToCreate)
        {
            folder.Zone = NormalizeZone(folder.Zone);

            int prefMon = primary.Index;
            if (layoutMode == MonitorLayoutMode.KeepPerMonitor && activeMonitors.Count > 1)
            {
                // Place new folder on the monitor where the majority of its incoming files currently live
                var incoming = plan.FileMoves
                    .Where(m => m.TargetFolderName.Equals(folder.Name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (incoming.Count > 0)
                {
                    prefMon = incoming
                        .GroupBy(m => MonitorService.FindMonitorForPoint(activeMonitors, m.SourceX, m.SourceY).Index)
                        .OrderByDescending(g => g.Count())
                        .ThenByDescending(g => g.Key == primary.Index)
                        .First().Key;
                }
            }
            else
            {
                prefMon = ResolvePreferredMonitor(folder.Zone, primary.WorkAreaPx.Left + 24, primary.WorkAreaPx.Top + 24);
            }

            var pos = ClaimOnMonitor(prefMon, folder.Zone);
            folder.TargetX = pos.X;
            folder.TargetY = pos.Y;
            folder.TargetMonitorIndex = pos.MonitorIndex;
            folderCoords[folder.Name] = pos;
            folderZones[folder.Name] = folder.Zone;
        }

        // Check if existing folders on desktop are also targets of file moves
        foreach (var item in scannedItems.Where(i => i.IsFolder))
        {
            if (!folderCoords.ContainsKey(item.DisplayName))
            {
                var placement = plan.IconPlacements.FirstOrDefault(p =>
                    (p.ListViewIndex >= 0 && p.ListViewIndex == item.ListViewIndex) ||
                    p.IconName.Equals(item.DisplayName, StringComparison.OrdinalIgnoreCase));
                if (placement is not null)
                {
                    if (placedAlready.Contains(placement))
                    {
                        folderCoords[item.DisplayName] = (placement.TargetX, placement.TargetY, placement.TargetMonitorIndex);
                        folderZones[item.DisplayName] = NormalizeZone(placement.Zone);
                    }
                    else
                    {
                        placement.Zone = NormalizeZone(placement.Zone);
                        int prefMon = ResolvePreferredMonitor(placement.Zone, placement.SourceX, placement.SourceY);
                        var pos = ClaimOnMonitor(prefMon, placement.Zone);
                        placement.TargetX = pos.X;
                        placement.TargetY = pos.Y;
                        placement.TargetMonitorIndex = pos.MonitorIndex;
                        folderCoords[item.DisplayName] = pos;
                        folderZones[item.DisplayName] = placement.Zone;
                        placedAlready.Add(placement);
                    }
                }
            }
        }

        // 2. Place remaining icon placements
        foreach (var placement in plan.IconPlacements)
        {
            if (placedAlready.Contains(placement))
                continue;

            placement.Zone = NormalizeZone(placement.Zone);
            int prefMon = ResolvePreferredMonitor(placement.Zone, placement.SourceX, placement.SourceY);
            var pos = ClaimOnMonitor(prefMon, placement.Zone);
            placement.TargetX = pos.X;
            placement.TargetY = pos.Y;
            placement.TargetMonitorIndex = pos.MonitorIndex;
        }

        // 3. Assign target coordinates for file moves:
        //    - Real run: TargetX/TargetY matches their destination folder so files visually fly into it.
        //    - Dry run: DryRunTargetX/DryRunTargetY claims a distinct non-overlapping grid cell in the
        //      folder's zone on the folder's monitor so Snap-to-Grid never collides/scatters unmoved files.
        foreach (var move in plan.FileMoves)
        {
            string zone = folderZones.TryGetValue(move.TargetFolderName, out var fz) ? fz : "top-right";

            int targetMon;
            if (folderCoords.TryGetValue(move.TargetFolderName, out var folderPos))
            {
                move.TargetX = folderPos.X;
                move.TargetY = folderPos.Y;
                targetMon = folderPos.MonitorIndex;
            }
            else
            {
                int prefMon = ResolvePreferredMonitor(zone, move.SourceX, move.SourceY);
                var pos = ClaimOnMonitor(prefMon, zone);
                move.TargetX = pos.X;
                move.TargetY = pos.Y;
                targetMon = pos.MonitorIndex;
                folderCoords[move.TargetFolderName] = pos;
                folderZones[move.TargetFolderName] = zone;
            }

            move.TargetMonitorIndex = targetMon;

            var dryPos = ClaimOnMonitor(targetMon, zone);
            move.DryRunTargetX = dryPos.X;
            move.DryRunTargetY = dryPos.Y;
        }
    }

    internal static (int OriginX, int OriginY) DetectGridOrigin(
        List<DesktopItem> monitorItems,
        IntRect workArea,
        int cellW,
        int cellH)
    {
        int fallbackX = workArea.Left + 24;
        int fallbackY = workArea.Top + 20;

        var inWorkArea = monitorItems
            .Where(i => i.X >= workArea.Left - 8 && i.X < workArea.Right &&
                        i.Y >= workArea.Top - 8 && i.Y < workArea.Bottom)
            .ToList();

        if (inWorkArea.Count == 0)
            return (fallbackX, fallbackY);

        int modX = inWorkArea
            .GroupBy(i => ((i.X % cellW) + cellW) % cellW)
            .OrderByDescending(g => g.Count())
            .First().Key;

        int modY = inWorkArea
            .GroupBy(i => ((i.Y % cellH) + cellH) % cellH)
            .OrderByDescending(g => g.Count())
            .First().Key;

        int minLeft = workArea.Left;
        int originX = minLeft + ((modX - (minLeft % cellW)) % cellW + cellW) % cellW;

        int minTop = workArea.Top;
        int originY = minTop + ((modY - (minTop % cellH)) % cellH + cellH) % cellH;

        return (originX, originY);
    }

    public static string NormalizeZone(string? zone)
    {
        if (string.IsNullOrWhiteSpace(zone)) return "left-column";
        return zone.Trim().ToLowerInvariant() switch
        {
            "top-left" or "topleft" or "top_left" => "top-left",
            "top-right" or "topright" or "top_right" => "top-right",
            "bottom-left" or "bottomleft" or "bottom_left" => "bottom-left",
            "bottom-right" or "bottomright" or "bottom_right" => "bottom-right",
            "left-column" or "left" or "left_column" => "left-column",
            "right-column" or "right" or "right_column" => "right-column",
            "top-row" or "top" or "top_row" => "top-row",
            "center" or "middle" => "center",
            _ => "left-column"
        };
    }

    private static IEnumerable<(int Col, int Row)> GetZoneCandidateCells(string zone, int cols, int rows)
    {
        int midCol = Math.Max(1, cols / 2);
        int midRow = Math.Max(1, rows / 2);

        switch (zone)
        {
            case "top-left":
                for (int r = 0; r < midRow; r++)
                    for (int c = 0; c < midCol; c++)
                        yield return (c, r);
                break;

            case "top-right":
                for (int r = 0; r < midRow; r++)
                    for (int c = cols - 1; c >= midCol; c--)
                        yield return (c, r);
                break;

            case "bottom-left":
                for (int r = rows - 1; r >= midRow; r--)
                    for (int c = 0; c < midCol; c++)
                        yield return (c, r);
                break;

            case "bottom-right":
                for (int r = rows - 1; r >= midRow; r--)
                    for (int c = cols - 1; c >= midCol; c--)
                        yield return (c, r);
                break;

            case "right-column":
                for (int c = cols - 1; c >= midCol; c--)
                    for (int r = 0; r < rows; r++)
                        yield return (c, r);
                break;

            case "top-row":
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < cols; c++)
                        yield return (c, r);
                break;

            case "center":
                int cStart = Math.Max(0, midCol - 2);
                int rStart = Math.Max(0, midRow - 2);
                for (int r = rStart; r < rows; r++)
                    for (int c = cStart; c < cols; c++)
                        yield return (c, r);
                break;

            case "left-column":
            default:
                for (int c = 0; c < cols; c++)
                    for (int r = 0; r < rows; r++)
                        yield return (c, r);
                break;
        }
    }
}

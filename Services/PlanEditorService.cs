using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

/// <summary>
/// Pure helper for interactive plan editing mutations (renaming folders, excluding file moves,
/// reassigning zones, and pinning placements in place) while keeping plan references consistent.
/// </summary>
public static class PlanEditorService
{
    public static readonly string[] ValidZones =
    {
        "top-left",
        "top-right",
        "bottom-left",
        "bottom-right",
        "left-column",
        "right-column",
        "top-row",
        "center"
    };

    public static string SanitizeFolderName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Where(c => !invalid.Contains(c)).ToArray());
        return cleaned.Trim('.', ' ');
    }

    public static bool RenameFolder(OrganizationPlan plan, PlannedFolder folder, string newRawName, IReadOnlyList<DesktopItem>? scannedItems = null)
    {
        string safeName = SanitizeFolderName(newRawName);
        if (string.IsNullOrWhiteSpace(safeName))
            return false;

        string oldName = folder.Name;
        if (oldName.Equals(safeName, StringComparison.OrdinalIgnoreCase))
            return false;

        // Re-point all file moves targeting oldName to safeName
        foreach (var move in plan.FileMoves)
        {
            if (move.TargetFolderName.Equals(oldName, StringComparison.OrdinalIgnoreCase))
                move.TargetFolderName = safeName;
        }

        // If another PlannedFolder or an existing desktop folder already has safeName, merge into it
        bool duplicatePlanned = plan.FoldersToCreate.Any(f =>
            !ReferenceEquals(f, folder) &&
            f.Name.Equals(safeName, StringComparison.OrdinalIgnoreCase));

        bool matchesExistingDesktopFolder = scannedItems is not null && scannedItems.Any(i =>
            i.IsFolder && i.DisplayName.Equals(safeName, StringComparison.OrdinalIgnoreCase));

        if (duplicatePlanned || matchesExistingDesktopFolder)
        {
            plan.FoldersToCreate.Remove(folder);
        }
        else
        {
            folder.Name = safeName;
        }

        return true;
    }

    public static PlannedIconPlacement ExcludeFileMove(OrganizationPlan plan, PlannedFileMove move, string fallbackZone = "bottom-right")
    {
        plan.FileMoves.Remove(move);

        var placement = new PlannedIconPlacement
        {
            IconName = move.IconName,
            ListViewIndex = move.ListViewIndex,
            Zone = LayoutSolver.NormalizeZone(fallbackZone),
            TargetMonitorIndex = move.TargetMonitorIndex,
            SourceX = move.SourceX,
            SourceY = move.SourceY,
            TargetX = move.DryRunTargetX != 0 ? move.DryRunTargetX : move.SourceX,
            TargetY = move.DryRunTargetY != 0 ? move.DryRunTargetY : move.SourceY
        };
        plan.IconPlacements.Add(placement);

        CleanupEmptyPlannedFolders(plan);
        return placement;
    }

    public static void ReassignFileMoveFolder(
        OrganizationPlan plan,
        PlannedFileMove move,
        string newFolderRawName,
        IReadOnlyList<DesktopItem>? scannedItems = null)
    {
        string safeName = SanitizeFolderName(newFolderRawName);
        if (string.IsNullOrWhiteSpace(safeName))
            return;

        move.TargetFolderName = safeName;

        bool alreadyPlanned = plan.FoldersToCreate.Any(f => f.Name.Equals(safeName, StringComparison.OrdinalIgnoreCase));
        bool existsOnDesktop = scannedItems is not null && scannedItems.Any(i =>
            i.IsFolder && i.DisplayName.Equals(safeName, StringComparison.OrdinalIgnoreCase));

        if (!alreadyPlanned && !existsOnDesktop)
        {
            plan.FoldersToCreate.Add(new PlannedFolder
            {
                Name = safeName,
                Zone = "top-right",
                TargetMonitorIndex = move.TargetMonitorIndex
            });
        }

        CleanupEmptyPlannedFolders(plan);
    }

    public static void SetFolderZone(PlannedFolder folder, string zone)
    {
        folder.Zone = LayoutSolver.NormalizeZone(zone);
    }

    public static void SetPlacementZone(PlannedIconPlacement placement, string zone)
    {
        placement.Zone = LayoutSolver.NormalizeZone(zone);
        placement.IsPinned = false;
    }

    public static void SetPlacementPinned(PlannedIconPlacement placement, bool pinned)
    {
        placement.IsPinned = pinned;
        if (pinned)
        {
            placement.TargetX = placement.SourceX;
            placement.TargetY = placement.SourceY;
        }
    }

    public static void CleanupEmptyPlannedFolders(OrganizationPlan plan)
    {
        var referenced = plan.FileMoves
            .Select(m => m.TargetFolderName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        plan.FoldersToCreate.RemoveAll(f => !referenced.Contains(f.Name));
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

/// <summary>
/// Persists the user's most recent organization profile so one-click Quick Organize and
/// CLI automation (--organize) can re-apply preferences without re-running the interview.
/// </summary>
public sealed class QuickOrganizeService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static string ProfilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SwarmDesk",
        "last_profile.json");

    public bool HasSavedProfile() => File.Exists(ProfilePath);

    public LastOrganizationProfile? LoadProfile()
    {
        if (!File.Exists(ProfilePath))
            return null;

        try
        {
            string json = File.ReadAllText(ProfilePath);
            return JsonSerializer.Deserialize<LastOrganizationProfile>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void SaveProfile(LastOrganizationProfile profile)
    {
        string? dir = Path.GetDirectoryName(ProfilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        profile.SavedAtUtc = DateTime.UtcNow;
        File.WriteAllText(ProfilePath, JsonSerializer.Serialize(profile, JsonOptions));
    }

    public OrganizationPlan BuildQuickPlan(
        List<DesktopItem> scannedItems,
        LlmSettings settings,
        LastOrganizationProfile? profile,
        IReadOnlyList<MonitorInfo> monitors,
        (int SpacingX, int SpacingY) spacing,
        bool? dryRunOverride = null,
        MonitorLayoutMode? monitorModeOverride = null)
    {
        var heuristic = new HeuristicPlanner();
        var answers = profile?.Answers is { Count: > 0 }
            ? profile.Answers
            : new List<InterviewAnswer>();

        var plan = heuristic.GeneratePlan(scannedItems, answers, settings);

        var mode = monitorModeOverride ?? profile?.MonitorLayoutMode ?? MonitorLayoutMode.KeepPerMonitor;
        int specificMon = profile?.SpecificMonitorIndex ?? 1;

        var solver = new LayoutSolver();
        solver.Solve(plan, scannedItems, spacing, monitors, mode, specificMon);

        if (dryRunOverride == true)
        {
            plan.Summary = $"Quick Arrange: {plan.IconPlacements.Count + plan.FileMoves.Count} icons arranged into spatial zones without moving files.";
        }

        return plan;
    }

    /// <summary>
    /// Applies a solved organization plan directly without launching the animation overlay
    /// (used for headless CLI automation via --organize --no-animation).
    /// </summary>
    public async Task<(int MovedCount, int ArrangedCount)> ApplyPlanHeadlessAsync(
        OrganizationPlan plan,
        bool dryRun,
        DesktopIconService iconService,
        DesktopSnapshot snapshot)
    {
        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        int movedCount = 0;

        // 1. Create target folders if not dry-run
        if (!dryRun && plan.FoldersToCreate.Count > 0)
        {
            foreach (var folder in plan.FoldersToCreate)
            {
                string folderPath = Path.Combine(desktopDir, folder.Name);
                if (!Directory.Exists(folderPath))
                {
                    Directory.CreateDirectory(folderPath);
                    snapshot.CreatedFolders.Add(folderPath);
                }
            }

            iconService.RefreshDesktop();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 1500)
            {
                await Task.Delay(100);
                var names = iconService.GetDesktopIcons()
                    .Select(i => i.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (plan.FoldersToCreate.All(f => names.Contains(f.Name)))
                    break;
            }
        }

        // 2. Move files into their target folders if not dry-run
        if (!dryRun && plan.FileMoves.Count > 0)
        {
            foreach (var move in plan.FileMoves)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(move.SourcePath) || !File.Exists(move.SourcePath))
                        continue;

                    string folderPath = Path.Combine(desktopDir, move.TargetFolderName);
                    Directory.CreateDirectory(folderPath);
                    string destPath = SnapshotService.GetUniquePath(Path.Combine(folderPath, Path.GetFileName(move.SourcePath)));
                    File.Move(move.SourcePath, destPath);
                    snapshot.MovedFiles.Add(new SnapshotFileMove
                    {
                        OriginalPath = move.SourcePath,
                        DestinationPath = destPath
                    });
                    movedCount++;
                }
                catch
                {
                    // Continue remaining moves
                }
            }

            if (movedCount > 0)
            {
                iconService.RefreshDesktop();
                await Task.Delay(250);
            }
        }

        // 3. Position folders & non-pinned desktop icons
        var liveIcons = iconService.GetDesktopIcons();
        var byIndex = liveIcons.ToDictionary(i => i.Index);
        var byName = new Dictionary<string, Queue<RawDesktopIcon>>(StringComparer.OrdinalIgnoreCase);
        foreach (var icon in liveIcons)
        {
            if (!byName.TryGetValue(icon.Name, out var q))
            {
                q = new Queue<RawDesktopIcon>();
                byName[icon.Name] = q;
            }
            q.Enqueue(icon);
        }

        var usedIndices = new HashSet<int>();
        int arrangedCount = 0;

        RawDesktopIcon? Resolve(int hintIdx, string name)
        {
            if (hintIdx >= 0 && !usedIndices.Contains(hintIdx) &&
                byIndex.TryGetValue(hintIdx, out var bi) &&
                bi.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return bi;
            }

            if (byName.TryGetValue(name, out var q))
            {
                while (q.Count > 0)
                {
                    var c = q.Dequeue();
                    if (!usedIndices.Contains(c.Index))
                        return c;
                }
            }
            return null;
        }

        using var session = iconService.BeginAnimationSession(disableSnapToGrid: true);
        if (session is not null)
        {
            foreach (var folder in plan.FoldersToCreate)
            {
                var raw = Resolve(-1, folder.Name);
                if (raw is not null && usedIndices.Add(raw.Index))
                {
                    session.SetIconScreenPosition(raw.Index, folder.TargetX, folder.TargetY);
                    arrangedCount++;
                }
            }

            foreach (var p in plan.IconPlacements)
            {
                if (p.IsPinned)
                    continue;
                var raw = Resolve(p.ListViewIndex, p.IconName);
                if (raw is not null && usedIndices.Add(raw.Index))
                {
                    session.SetIconScreenPosition(raw.Index, p.TargetX, p.TargetY);
                    arrangedCount++;
                }
            }

            if (dryRun)
            {
                foreach (var m in plan.FileMoves)
                {
                    var raw = Resolve(m.ListViewIndex, m.IconName);
                    if (raw is not null && usedIndices.Add(raw.Index))
                    {
                        session.SetIconScreenPosition(raw.Index, m.DryRunTargetX, m.DryRunTargetY);
                        arrangedCount++;
                    }
                }
            }
        }

        return (movedCount, arrangedCount);
    }
}

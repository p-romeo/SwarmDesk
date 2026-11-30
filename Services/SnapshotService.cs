using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

public sealed class SnapshotService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static string SnapshotsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SwarmDesk",
        "snapshots");

    private static string LatestPath => Path.Combine(SnapshotsDir, "latest.json");

    public bool HasLatestSnapshot() => File.Exists(LatestPath);

    public DesktopSnapshot CreateFromItems(IEnumerable<DesktopItem> items)
    {
        var snap = new DesktopSnapshot
        {
            Timestamp = DateTime.UtcNow,
            OriginalPositions = items.Select(i => new SnapshotIconPosition
            {
                DisplayName = i.DisplayName,
                ListViewIndex = i.ListViewIndex,
                X = i.X,
                Y = i.Y
            }).ToList()
        };
        return snap;
    }

    public void SaveLatest(DesktopSnapshot snapshot)
    {
        Directory.CreateDirectory(SnapshotsDir);
        string json = JsonSerializer.Serialize(snapshot, JsonOptions);
        File.WriteAllText(LatestPath, json);

        string archiveName = $"snapshot_{snapshot.Timestamp:yyyyMMdd_HHmmss}.json";
        File.WriteAllText(Path.Combine(SnapshotsDir, archiveName), json);
    }

    public DesktopSnapshot? LoadLatest()
    {
        if (!File.Exists(LatestPath)) return null;
        try
        {
            string json = File.ReadAllText(LatestPath);
            return JsonSerializer.Deserialize<DesktopSnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public async Task<(int FilesRestored, int IconsRestored)> RestoreLatestAsync(DesktopIconService iconService)
    {
        var snapshot = LoadLatest();
        if (snapshot is null) return (0, 0);

        int filesRestored = 0;

        // 1. Move files back to original paths
        foreach (var moved in snapshot.MovedFiles)
        {
            try
            {
                if (File.Exists(moved.DestinationPath))
                {
                    string? origDir = Path.GetDirectoryName(moved.OriginalPath);
                    if (!string.IsNullOrEmpty(origDir))
                        Directory.CreateDirectory(origDir);

                    string targetPath = GetUniquePath(moved.OriginalPath);
                    File.Move(moved.DestinationPath, targetPath);
                    filesRestored++;
                }
            }
            catch
            {
                // Continue restoring remaining items
            }
        }

        // 2. Delete created folders only if empty
        foreach (var folder in snapshot.CreatedFolders)
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder, recursive: false);
                }
            }
            catch
            {
                // Leave non-empty folders intact
            }
        }

        // 3. Refresh desktop if any files/folders changed so Explorer recreates icons
        if (snapshot.MovedFiles.Count > 0 || snapshot.CreatedFolders.Count > 0)
        {
            iconService.RefreshDesktop();
            int expectedMin = snapshot.OriginalPositions.Count;
            var waitSw = System.Diagnostics.Stopwatch.StartNew();
            while (waitSw.ElapsedMilliseconds < 1800)
            {
                await Task.Delay(120);
                if (iconService.GetDesktopIcons().Count >= expectedMin)
                    break;
            }
        }

        // 4. Restore icon screen positions (handling duplicate display names cleanly)
        var currentIcons = iconService.GetDesktopIcons();
        var byIndex = currentIcons.ToDictionary(i => i.Index);
        var byNameQueue = new Dictionary<string, Queue<RawDesktopIcon>>(StringComparer.OrdinalIgnoreCase);
        foreach (var icon in currentIcons)
        {
            if (!byNameQueue.TryGetValue(icon.Name, out var q))
            {
                q = new Queue<RawDesktopIcon>();
                byNameQueue[icon.Name] = q;
            }
            q.Enqueue(icon);
        }

        var restoredIndices = new HashSet<int>();
        int iconsRestored = 0;
        using var session = iconService.BeginAnimationSession(disableSnapToGrid: true);
        if (session is not null)
        {
            foreach (var orig in snapshot.OriginalPositions)
            {
                RawDesktopIcon? current = null;
                if (orig.ListViewIndex >= 0 &&
                    !restoredIndices.Contains(orig.ListViewIndex) &&
                    byIndex.TryGetValue(orig.ListViewIndex, out var byIdx) &&
                    byIdx.Name.Equals(orig.DisplayName, StringComparison.OrdinalIgnoreCase))
                {
                    current = byIdx;
                }
                else if (byNameQueue.TryGetValue(orig.DisplayName, out var q))
                {
                    while (q.Count > 0)
                    {
                        var candidate = q.Dequeue();
                        if (!restoredIndices.Contains(candidate.Index))
                        {
                            current = candidate;
                            break;
                        }
                    }
                }

                if (current is not null && restoredIndices.Add(current.Index))
                {
                    session.SetIconScreenPosition(current.Index, orig.X, orig.Y);
                    iconsRestored++;
                }
            }
        }

        return (filesRestored, iconsRestored);
    }

    public static string GetUniquePath(string desiredPath)
    {
        if (!File.Exists(desiredPath) && !Directory.Exists(desiredPath))
            return desiredPath;

        string dir = Path.GetDirectoryName(desiredPath) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(desiredPath);
        string ext = Path.GetExtension(desiredPath);
        int n = 2;
        while (true)
        {
            string candidate = Path.Combine(dir, $"{name} ({n}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
            n++;
        }
    }
}

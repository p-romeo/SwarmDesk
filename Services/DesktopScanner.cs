using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SwarmDesk.Models;

namespace SwarmDesk.Services;

public sealed class DesktopScanner
{
    private readonly DesktopIconService _iconService;
    private readonly MonitorService _monitorService;

    private static readonly HashSet<string> DocumentExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".txt", ".md", ".rtf", ".odt", ".xls", ".xlsx", ".csv", ".ppt", ".pptx", ".one", ".epub"
    };

    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico", ".heic", ".tiff", ".psd", ".raw"
    };

    private static readonly HashSet<string> MediaExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".webm", ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a"
    };

    private static readonly HashSet<string> CodeExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".py", ".js", ".ts", ".tsx", ".jsx", ".html", ".css", ".json", ".yaml", ".yml", ".xml", ".sql",
        ".sh", ".ps1", ".bat", ".cmd", ".cpp", ".c", ".h", ".rs", ".go", ".java", ".ipynb", ".sln", ".csproj"
    };

    private static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".msi", ".msix", ".exe"
    };

    private static readonly HashSet<string> InstallerExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".msi", ".msix", ".exe", ".cab"
    };

    private static readonly string[] InstallerNameHints =
    {
        "setup", "install", "installer", "update", "updater", "redist", "vc_redist", "dotnet-", "win64", "x64"
    };

    private static readonly HashSet<string> ShortcutExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lnk", ".url", ".appref-ms"
    };

    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Recycle Bin", "This PC", "Control Panel", "Network", "User's Files", "Libraries"
    };

    private static readonly HashSet<string> GenericClusterPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "img", "dsc", "pxl", "vid", "mov", "rec", "new", "copy", "file", "doc", "scan",
        "screenshot", "capture", "untitled", "download", "temp", "tmp", "backup", "final"
    };

    private static readonly Regex DatePrefixRegex = new(@"^(?<ym>20\d{2}[-_](?:0[1-9]|1[0-2]))(?:[-_\s]|$)", RegexOptions.Compiled);
    private static readonly Regex ProjectPrefixRegex = new(@"^(?<prefix>[A-Za-z][A-Za-z0-9]{2,20})(?:[-_\s]+|\s+-\s+)", RegexOptions.Compiled);

    public DesktopScanner(DesktopIconService iconService, MonitorService? monitorService = null)
    {
        _iconService = iconService;
        _monitorService = monitorService ?? new MonitorService();
    }

    public List<DesktopItem> Scan(IReadOnlyList<MonitorInfo>? monitors = null, LlmSettings? settings = null)
    {
        var activeMonitors = monitors is { Count: > 0 } ? monitors : _monitorService.GetMonitors();
        var primary = MonitorService.GetPrimary(activeMonitors);
        var rawIcons = _iconService.GetDesktopIcons();
        string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

        var userEntries = EnumerateEntries(userDesktop, canMove: true);
        var publicEntries = EnumerateEntries(publicDesktop, canMove: false);
        var allEntries = userEntries.Concat(publicEntries).ToList();

        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<DesktopItem>(rawIcons.Count);

        // Fallback if SysListView32 is inaccessible (e.g. hidden desktop icons or isolated test desktop)
        if (rawIcons.Count == 0 && allEntries.Count > 0)
        {
            int fallbackCellW = Math.Max(80, (int)Math.Round(96 * primary.ScaleX));
            int fallbackCellH = Math.Max(88, (int)Math.Round(104 * primary.ScaleY));
            int col = 0, row = 0;
            int maxRows = Math.Max(4, (primary.WorkAreaPx.Height - 40) / fallbackCellH);
            foreach (var entry in allEntries)
            {
                var ext = entry.IsDirectory ? string.Empty : Path.GetExtension(entry.FullPath);
                var cat = Classify(entry.FileName, ext, entry.IsDirectory, isSystem: false);
                results.Add(new DesktopItem
                {
                    ListViewIndex = -1,
                    DisplayName = entry.FileName,
                    FullPath = entry.FullPath,
                    Extension = ext,
                    Category = cat,
                    SizeBytes = entry.SizeBytes,
                    LastModified = entry.LastModified,
                    X = primary.WorkAreaPx.Left + 24 + col * fallbackCellW,
                    Y = primary.WorkAreaPx.Top + 24 + row * fallbackCellH,
                    MonitorIndex = primary.Index,
                    MonitorLabel = $"Display {primary.Index}",
                    IsFolder = entry.IsDirectory,
                    IsSystemIcon = false,
                    CanMoveToFolder = entry.CanMove && !entry.IsDirectory
                });

                row++;
                if (row >= maxRows)
                {
                    row = 0;
                    col++;
                }
            }

            EnrichMetadata(results, settings, inspectShortcutsOnDisk: true);
            return results;
        }

        foreach (var raw in rawIcons)
        {
            var mon = MonitorService.FindMonitorForPoint(activeMonitors, raw.ScreenX, raw.ScreenY);
            var match = FindBestMatch(raw.Name, allEntries, usedPaths);
            if (match is not null)
            {
                usedPaths.Add(match.FullPath);
                var ext = match.IsDirectory ? string.Empty : Path.GetExtension(match.FullPath);
                var cat = Classify(raw.Name, ext, match.IsDirectory, isSystem: false);

                results.Add(new DesktopItem
                {
                    ListViewIndex = raw.Index,
                    DisplayName = raw.Name,
                    FullPath = match.FullPath,
                    Extension = ext,
                    Category = cat,
                    SizeBytes = match.SizeBytes,
                    LastModified = match.LastModified,
                    X = raw.ScreenX,
                    Y = raw.ScreenY,
                    MonitorIndex = mon.Index,
                    MonitorLabel = $"Display {mon.Index}",
                    IsFolder = match.IsDirectory,
                    IsSystemIcon = false,
                    CanMoveToFolder = match.CanMove && !match.IsDirectory
                });
            }
            else
            {
                bool isSys = SystemNames.Contains(raw.Name) || string.IsNullOrWhiteSpace(raw.Name);
                results.Add(new DesktopItem
                {
                    ListViewIndex = raw.Index,
                    DisplayName = raw.Name,
                    FullPath = null,
                    Extension = string.Empty,
                    Category = isSys ? ItemCategory.SystemIcon : ItemCategory.Other,
                    SizeBytes = 0,
                    LastModified = DateTime.MinValue,
                    X = raw.ScreenX,
                    Y = raw.ScreenY,
                    MonitorIndex = mon.Index,
                    MonitorLabel = $"Display {mon.Index}",
                    IsFolder = false,
                    IsSystemIcon = isSys,
                    CanMoveToFolder = false
                });
            }
        }

        EnrichMetadata(results, settings, inspectShortcutsOnDisk: true);
        return results;
    }

    /// <summary>
    /// Enriches scanned or synthetic desktop items with pin state, stale installer detection,
    /// broken shortcut checks, and project/date prefix clusters.
    /// </summary>
    public static void EnrichMetadata(
        List<DesktopItem> items,
        LlmSettings? settings = null,
        bool inspectShortcutsOnDisk = false,
        DateTime? nowOverride = null)
    {
        DateTime now = nowOverride ?? DateTime.Now;
        int staleDays = Math.Max(1, settings?.StaleInstallerDays ?? 14);
        bool enableClustering = settings?.EnableProjectClustering ?? true;

        foreach (var item in items)
        {
            item.IsPinned = settings?.IsIconPinned(item.DisplayName) ?? item.IsPinned;
            item.ProjectCluster = null;

            // Detect stale installers (.msi/.msix/.exe or installer-named archives older than threshold)
            item.IsStaleInstaller = IsItemStaleInstaller(item, staleDays, now);

            // Inspect .lnk / .url shortcuts on disk when scanning real files
            if (inspectShortcutsOnDisk &&
                item.Category == ItemCategory.Shortcut &&
                !string.IsNullOrWhiteSpace(item.FullPath))
            {
                var check = ShortcutInspector.Inspect(item.FullPath);
                item.IsBrokenShortcut = check.IsBroken;
                item.ShortcutTargetPath = check.ResolvedTarget;
            }
        }

        if (!enableClustering)
            return;

        // Detect project / YYYY-MM date clusters across movable loose files (ignoring shortcuts & stale installers)
        var candidates = new List<(DesktopItem Item, string ClusterKey)>();
        foreach (var item in items)
        {
            if (!item.CanMoveToFolder || item.IsFolder || item.IsPinned || item.IsStaleInstaller || item.Category == ItemCategory.Shortcut)
                continue;

            string? cluster = ExtractClusterKey(item.DisplayName);
            if (!string.IsNullOrWhiteSpace(cluster))
                candidates.Add((item, cluster));
        }

        var validClusters = candidates
            .GroupBy(c => c.ClusterKey, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= 2)
            .ToDictionary(g => g.Key, g => g.First().ClusterKey, StringComparer.OrdinalIgnoreCase);

        foreach (var (item, key) in candidates)
        {
            if (validClusters.TryGetValue(key, out var canonical))
                item.ProjectCluster = canonical;
        }
    }

    public static bool IsItemStaleInstaller(DesktopItem item, int staleDays, DateTime now)
    {
        if (item.IsFolder || item.IsSystemIcon)
            return false;

        string ext = item.Extension ?? string.Empty;
        string name = item.DisplayName ?? string.Empty;
        bool isInstallerExt = InstallerExts.Contains(ext);
        bool hasInstallerHint = InstallerNameHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));

        if (!isInstallerExt && !(ArchiveExts.Contains(ext) && hasInstallerHint))
            return false;

        if (item.LastModified <= DateTime.MinValue)
            return false;

        int ageDays = Math.Max(0, (int)(now - item.LastModified).TotalDays);
        return ageDays >= staleDays;
    }

    public static string? ExtractClusterKey(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return null;

        string stem = Path.GetFileNameWithoutExtension(displayName.Trim());
        if (stem.Length < 4)
            return null;

        var dateMatch = DatePrefixRegex.Match(stem);
        if (dateMatch.Success)
        {
            return dateMatch.Groups["ym"].Value.Replace('_', '-');
        }

        var projMatch = ProjectPrefixRegex.Match(stem);
        if (projMatch.Success)
        {
            string prefix = projMatch.Groups["prefix"].Value;
            if (!GenericClusterPrefixes.Contains(prefix) && prefix.Length >= 3)
            {
                return char.ToUpperInvariant(prefix[0]) + prefix.Substring(1);
            }
        }

        return null;
    }

    private sealed record FsEntry(string FullPath, string FileName, string NameWithoutExt, bool IsDirectory, long SizeBytes, DateTime LastModified, bool CanMove);

    private static List<FsEntry> EnumerateEntries(string folderPath, bool canMove)
    {
        var list = new List<FsEntry>();
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return list;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(folderPath))
            {
                var info = new DirectoryInfo(dir);
                if ((info.Attributes & FileAttributes.Hidden) != 0) continue;
                list.Add(new FsEntry(dir, info.Name, info.Name, true, 0, info.LastWriteTime, canMove));
            }

            foreach (var file in Directory.EnumerateFiles(folderPath))
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.Hidden) != 0) continue;
                if (info.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new FsEntry(
                    file,
                    info.Name,
                    Path.GetFileNameWithoutExtension(info.Name),
                    false,
                    info.Length,
                    info.LastWriteTime,
                    canMove));
            }
        }
        catch
        {
            // Ignore inaccessible entries
        }

        return list;
    }

    private static FsEntry? FindBestMatch(string displayName, List<FsEntry> entries, HashSet<string> usedPaths)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return null;

        var exact = entries.FirstOrDefault(e =>
            !usedPaths.Contains(e.FullPath) &&
            e.FileName.Equals(displayName, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        var noExt = entries.FirstOrDefault(e =>
            !usedPaths.Contains(e.FullPath) &&
            e.NameWithoutExt.Equals(displayName, StringComparison.OrdinalIgnoreCase));
        return noExt;
    }

    public static ItemCategory Classify(string displayName, string extension, bool isFolder, bool isSystem)
    {
        if (isSystem || SystemNames.Contains(displayName)) return ItemCategory.SystemIcon;
        if (isFolder) return ItemCategory.Folder;
        if (ShortcutExts.Contains(extension)) return ItemCategory.Shortcut;
        if (DocumentExts.Contains(extension)) return ItemCategory.Document;
        if (ImageExts.Contains(extension)) return ItemCategory.Image;
        if (MediaExts.Contains(extension)) return ItemCategory.Media;
        if (CodeExts.Contains(extension)) return ItemCategory.Code;
        if (ArchiveExts.Contains(extension)) return ItemCategory.Archive;
        return ItemCategory.Other;
    }
}

using System;
using System.Text.Json.Serialization;

namespace SwarmDesk.Models;

public enum ItemCategory
{
    Folder,
    Shortcut,
    Document,
    Image,
    Media,
    Code,
    Archive,
    SystemIcon,
    Other
}

public class DesktopItem
{
    public int ListViewIndex { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? FullPath { get; set; }
    public string Extension { get; set; } = string.Empty;
    public ItemCategory Category { get; set; } = ItemCategory.Other;
    public long SizeBytes { get; set; }
    public DateTime LastModified { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int MonitorIndex { get; set; } = 1;
    public string MonitorLabel { get; set; } = "Display 1";
    public bool IsFolder { get; set; }
    public bool IsSystemIcon { get; set; }
    public bool CanMoveToFolder { get; set; }

    // Expanded metadata & smart insights
    public bool IsPinned { get; set; }
    public bool IsBrokenShortcut { get; set; }
    public string? ShortcutTargetPath { get; set; }
    public bool IsStaleInstaller { get; set; }
    public string? ProjectCluster { get; set; }

    [JsonIgnore]
    public int AgeDays => LastModified > DateTime.MinValue
        ? Math.Max(0, (int)(DateTime.Now - LastModified).TotalDays)
        : 0;

    [JsonIgnore]
    public string SizeDisplay
    {
        get
        {
            if (IsFolder || IsSystemIcon || SizeBytes <= 0)
                return string.Empty;
            if (SizeBytes < 1024)
                return $"{SizeBytes} B";
            if (SizeBytes < 1024 * 1024)
                return $"{SizeBytes / 1024.0:0.#} KB";
            if (SizeBytes < 1024L * 1024 * 1024)
                return $"{SizeBytes / (1024.0 * 1024):0.#} MB";
            return $"{SizeBytes / (1024.0 * 1024 * 1024):0.##} GB";
        }
    }

    [JsonIgnore]
    public string AgeDisplay
    {
        get
        {
            if (LastModified <= DateTime.MinValue)
                return string.Empty;
            int days = AgeDays;
            if (days == 0) return "Today";
            if (days == 1) return "1d ago";
            if (days < 30) return $"{days}d ago";
            if (days < 365) return $"{days / 30}mo ago";
            return $"{days / 365}y ago";
        }
    }

    [JsonIgnore]
    public string MetadataSummary
    {
        get
        {
            if (!string.IsNullOrEmpty(SizeDisplay) && !string.IsNullOrEmpty(AgeDisplay))
                return $"{SizeDisplay} • {AgeDisplay}";
            if (!string.IsNullOrEmpty(SizeDisplay))
                return SizeDisplay;
            if (!string.IsNullOrEmpty(AgeDisplay))
                return AgeDisplay;
            return Extension;
        }
    }

    [JsonIgnore]
    public bool HasHealthWarning => IsBrokenShortcut || IsStaleInstaller;

    [JsonIgnore]
    public string StatusBadge
    {
        get
        {
            if (IsPinned) return "Pinned";
            if (IsBrokenShortcut) return "Broken .lnk";
            if (IsStaleInstaller) return "Stale Installer";
            if (!string.IsNullOrWhiteSpace(ProjectCluster)) return $"Cluster: {ProjectCluster}";
            return string.Empty;
        }
    }

    [JsonIgnore]
    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadge);
}

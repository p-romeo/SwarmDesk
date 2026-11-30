using System;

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
}

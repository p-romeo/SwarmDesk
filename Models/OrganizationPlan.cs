using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SwarmDesk.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SwarmStyle
{
    FlockAndSwoop,
    OrchestraWave,
    VortexSpiral
}

public class PlannedFolder
{
    public string Name { get; set; } = string.Empty;
    public string Zone { get; set; } = "top-left";
    public int TargetMonitorIndex { get; set; } = 1;
    public int TargetX { get; set; }
    public int TargetY { get; set; }
}

public class PlannedFileMove
{
    public string IconName { get; set; } = string.Empty;
    public int ListViewIndex { get; set; }
    public string SourcePath { get; set; } = string.Empty;
    public string TargetFolderName { get; set; } = string.Empty;
    public int TargetMonitorIndex { get; set; } = 1;
    public int SourceX { get; set; }
    public int SourceY { get; set; }
    public int TargetX { get; set; }
    public int TargetY { get; set; }
    public int DryRunTargetX { get; set; }
    public int DryRunTargetY { get; set; }
}

public class PlannedIconPlacement
{
    public string IconName { get; set; } = string.Empty;
    public int ListViewIndex { get; set; }
    public string Zone { get; set; } = "left-column";
    public int TargetMonitorIndex { get; set; } = 1;
    public int SourceX { get; set; }
    public int SourceY { get; set; }
    public int TargetX { get; set; }
    public int TargetY { get; set; }
}

public class OrganizationPlan
{
    public string ThemeName { get; set; } = "Clean Studio";
    public string Summary { get; set; } = string.Empty;
    public bool GeneratedByFallback { get; set; }
    public string? NoticeMessage { get; set; }
    public List<PlannedFolder> FoldersToCreate { get; set; } = new();
    public List<PlannedFileMove> FileMoves { get; set; } = new();
    public List<PlannedIconPlacement> IconPlacements { get; set; } = new();
    public Dictionary<string, string> ZoneColors { get; set; } = new();
}

public class SnapshotIconPosition
{
    public string DisplayName { get; set; } = string.Empty;
    public int ListViewIndex { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
}

public class SnapshotFileMove
{
    public string OriginalPath { get; set; } = string.Empty;
    public string DestinationPath { get; set; } = string.Empty;
}

public class DesktopSnapshot
{
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public List<SnapshotIconPosition> OriginalPositions { get; set; } = new();
    public List<SnapshotFileMove> MovedFiles { get; set; } = new();
    public List<string> CreatedFolders { get; set; } = new();
}

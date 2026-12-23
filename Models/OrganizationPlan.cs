using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SwarmDesk.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SwarmStyle
{
    FlockAndSwoop,
    OrchestraWave,
    VortexSpiral,
    ConstellationGrid,
    MagneticCascade
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SwarmSpeed
{
    Cinematic,
    Balanced,
    Brisk
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SwarmCursorTheme
{
    AuroraNeon,
    CyberPulse,
    SunsetGold,
    MonochromeIce
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SwarmTrailStyle
{
    Ribbon,
    Comet,
    Minimal,
    Off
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
    public string? MatchedRuleName { get; set; }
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
    public bool IsPinned { get; set; }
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

public class LastOrganizationProfile
{
    public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
    public string ThemeName { get; set; } = "Studio Quadrants";
    public List<InterviewAnswer> Answers { get; set; } = new();
    public MonitorLayoutMode MonitorLayoutMode { get; set; } = MonitorLayoutMode.KeepPerMonitor;
    public int SpecificMonitorIndex { get; set; } = 1;
    public bool DryRun { get; set; }
    public SwarmStyle SwarmStyle { get; set; } = SwarmStyle.FlockAndSwoop;
    public SwarmSpeed SwarmSpeed { get; set; } = SwarmSpeed.Balanced;
    public SwarmCursorTheme CursorTheme { get; set; } = SwarmCursorTheme.AuroraNeon;
    public SwarmTrailStyle TrailStyle { get; set; } = SwarmTrailStyle.Ribbon;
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

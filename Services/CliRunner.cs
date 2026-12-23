using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SwarmDesk.Models;
using SwarmDesk.Overlay;

namespace SwarmDesk.Services;

public sealed class CliOptions
{
    public bool ShowHelp { get; set; }
    public bool SelfTest { get; set; }
    public bool Organize { get; set; }
    public bool Restore { get; set; }
    public bool DryRun { get; set; }
    public bool NoAnimation { get; set; }
    public bool StartMinimized { get; set; }
    public SwarmStyle? StyleOverride { get; set; }
    public SwarmSpeed? SpeedOverride { get; set; }
    public MonitorLayoutMode? MonitorModeOverride { get; set; }

    public bool IsAutomatedCommand => ShowHelp || SelfTest || Organize || Restore;

    public static CliOptions Parse(string[] args)
    {
        var opts = new CliOptions();
        if (args is null || args.Length == 0)
            return opts;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i]?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(arg))
                continue;

            string lower = arg.ToLowerInvariant();
            switch (lower)
            {
                case "-h":
                case "--help":
                case "/?":
                    opts.ShowHelp = true;
                    break;

                case "--self-test":
                    opts.SelfTest = true;
                    break;

                case "--organize":
                case "--quick-organize":
                    opts.Organize = true;
                    break;

                case "--restore":
                    opts.Restore = true;
                    break;

                case "--dry-run":
                case "--arrange-only":
                    opts.DryRun = true;
                    break;

                case "--no-animation":
                case "--headless":
                    opts.NoAnimation = true;
                    break;

                case "--minimized":
                case "--tray":
                    opts.StartMinimized = true;
                    break;

                case "--style":
                    if (i + 1 < args.Length && Enum.TryParse<SwarmStyle>(args[i + 1], ignoreCase: true, out var style))
                    {
                        opts.StyleOverride = style;
                        i++;
                    }
                    break;

                case "--speed":
                    if (i + 1 < args.Length && Enum.TryParse<SwarmSpeed>(args[i + 1], ignoreCase: true, out var speed))
                    {
                        opts.SpeedOverride = speed;
                        i++;
                    }
                    break;

                case "--monitor-mode":
                    if (i + 1 < args.Length && Enum.TryParse<MonitorLayoutMode>(args[i + 1], ignoreCase: true, out var monMode))
                    {
                        opts.MonitorModeOverride = monMode;
                        i++;
                    }
                    break;
            }
        }

        return opts;
    }

    public static string UsageText =>
        """
        SwarmDesk — AI-Powered Windows 11 Desktop Organizer

        Usage:
          SwarmDesk.exe [options]

        Options:
          --organize                  Run one-click organization using your saved profile (or Smart Offline defaults)
          --dry-run, --arrange-only   Arrange icons into spatial zones without creating folders or moving files
          --no-animation              Apply organization directly without showing the 60fps cursor swarm overlay
          --style <name>              Swarm choreography: FlockAndSwoop | OrchestraWave | VortexSpiral | ConstellationGrid | MagneticCascade
          --speed <name>              Swarm speed: Cinematic | Balanced | Brisk
          --monitor-mode <name>       Multi-monitor mode: KeepPerMonitor | PrimaryOnly | SpanAllMonitors
          --restore                   Restore the latest desktop snapshot (moved files + icon positions)
          --minimized, --tray         Start minimized in the Windows system tray
          --self-test                 Run read-only desktop & multi-monitor diagnostics
          -h, --help                  Show this help message
        """;
}

public static class CliRunner
{
    public static async Task<int> RunRestoreAsync()
    {
        var snapshotService = new SnapshotService();
        if (!snapshotService.HasLatestSnapshot())
        {
            Console.Error.WriteLine("[SwarmDesk] No saved desktop snapshot found to restore.");
            return 2;
        }

        var iconService = new DesktopIconService();
        var (filesRestored, iconsRestored) = await snapshotService.RestoreLatestAsync(iconService);
        Console.WriteLine($"[SwarmDesk] Restored {filesRestored} moved file(s) and {iconsRestored} icon position(s).");
        return 0;
    }

    public static async Task<int> RunOrganizeAsync(CliOptions options)
    {
        var settingsService = new SettingsService();
        var settings = settingsService.Load();
        var iconService = new DesktopIconService();
        var monitorService = new MonitorService();
        var scanner = new DesktopScanner(iconService, monitorService);
        var quickService = new QuickOrganizeService();
        var snapshotService = new SnapshotService();

        var monitors = monitorService.GetMonitors();
        var items = scanner.Scan(monitors, settings);
        if (items.Count == 0)
        {
            Console.WriteLine("[SwarmDesk] No desktop icons detected; nothing to organize.");
            return 0;
        }

        var profile = quickService.LoadProfile();
        bool dryRun = options.DryRun || (profile?.DryRun ?? false);
        var style = options.StyleOverride ?? profile?.SwarmStyle ?? settings.DefaultSwarmStyle;
        var speed = options.SpeedOverride ?? profile?.SwarmSpeed ?? settings.DefaultSwarmSpeed;
        var cursorTheme = profile?.CursorTheme ?? settings.CursorTheme;
        var trailStyle = profile?.TrailStyle ?? settings.TrailStyle;

        var spacing = iconService.GetIconSpacing();
        var plan = quickService.BuildQuickPlan(
            items,
            settings,
            profile,
            monitors,
            spacing,
            dryRunOverride: dryRun,
            monitorModeOverride: options.MonitorModeOverride);

        var snapshot = snapshotService.CreateFromItems(items);

        int movedCount;
        int arrangedCount;
        if (options.NoAnimation)
        {
            (movedCount, arrangedCount) = await quickService.ApplyPlanHeadlessAsync(plan, dryRun, iconService, snapshot);
        }
        else
        {
            var overlay = new SwarmOverlayWindow(plan, style, dryRun, iconService, snapshot, speed, cursorTheme, trailStyle);
            var (cancelled, moved, arranged) = await overlay.RunAsync();
            movedCount = moved;
            arrangedCount = arranged;
            if (cancelled)
            {
                snapshotService.SaveLatest(snapshot);
                Console.WriteLine("[SwarmDesk] Organization stopped early via ESC.");
                return 1;
            }
        }

        snapshotService.SaveLatest(snapshot);
        Console.WriteLine($"[SwarmDesk] Done: sorted {movedCount} file(s), arranged {arrangedCount} icon(s) (dryRun={dryRun}).");
        return 0;
    }
}

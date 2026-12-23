using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using SwarmDesk.E2ETests.Infrastructure;
using SwarmDesk.Models;
using SwarmDesk.Overlay;
using SwarmDesk.Services;
using Wpf.Ui.Controls;
using Xunit;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace SwarmDesk.E2ETests;

/// <summary>
/// Tier 5: Expanded Feature Verification Suite covering:
/// - Smarter Scanner (stale installers, broken shortcuts, project/date clusters, metadata display)
/// - Custom Rules & Pinned Icons across HeuristicPlanner and LayoutSolver
/// - Interactive Plan Editor mutations (folder rename, move exclusion, zone tweak, pin toggle)
/// - Swarm Choreography, Speed Presets, Cursor Themes, and Trail Styles
/// - Daily-Driver Automation (QuickOrganizeService profile persistence, CLI parser, UI controls)
/// </summary>
[Collection("WpfSta")]
public sealed class Tier5_ExpandedFeaturesTests
{
    private readonly WpfAppFixture _fx;

    public Tier5_ExpandedFeaturesTests(WpfAppFixture fx)
    {
        _fx = fx;
    }

    [Fact]
    public void T5_01_DesktopScanner_DetectsStaleInstallersAndProjectClusters()
    {
        var now = new DateTime(2026, 12, 22, 12, 0, 0);
        var items = new List<DesktopItem>
        {
            new()
            {
                DisplayName = "ChromeSetup.exe",
                Extension = ".exe",
                Category = ItemCategory.Archive,
                SizeBytes = 15_000_000,
                LastModified = now.AddDays(-30),
                CanMoveToFolder = true,
                FullPath = @"C:\Users\Test\Desktop\ChromeSetup.exe"
            },
            new()
            {
                DisplayName = "FreshInstaller.msi",
                Extension = ".msi",
                Category = ItemCategory.Archive,
                SizeBytes = 8_000_000,
                LastModified = now.AddDays(-2),
                CanMoveToFolder = true,
                FullPath = @"C:\Users\Test\Desktop\FreshInstaller.msi"
            },
            new()
            {
                DisplayName = "Apollo_Spec.pdf",
                Extension = ".pdf",
                Category = ItemCategory.Document,
                LastModified = now.AddDays(-3),
                CanMoveToFolder = true,
                FullPath = @"C:\Users\Test\Desktop\Apollo_Spec.pdf"
            },
            new()
            {
                DisplayName = "Apollo_Budget.xlsx",
                Extension = ".xlsx",
                Category = ItemCategory.Document,
                LastModified = now.AddDays(-1),
                CanMoveToFolder = true,
                FullPath = @"C:\Users\Test\Desktop\Apollo_Budget.xlsx"
            },
            new()
            {
                DisplayName = "2026-11_Receipt.pdf",
                Extension = ".pdf",
                Category = ItemCategory.Document,
                LastModified = now.AddDays(-20),
                CanMoveToFolder = true,
                FullPath = @"C:\Users\Test\Desktop\2026-11_Receipt.pdf"
            },
            new()
            {
                DisplayName = "2026-11_Invoice.pdf",
                Extension = ".pdf",
                Category = ItemCategory.Document,
                LastModified = now.AddDays(-18),
                CanMoveToFolder = true,
                FullPath = @"C:\Users\Test\Desktop\2026-11_Invoice.pdf"
            }
        };

        var settings = new LlmSettings { StaleInstallerDays = 14, EnableProjectClustering = true };
        DesktopScanner.EnrichMetadata(items, settings, inspectShortcutsOnDisk: false, nowOverride: now);

        Assert.True(items[0].IsStaleInstaller);
        Assert.False(items[1].IsStaleInstaller);
        Assert.Equal("Apollo", items[2].ProjectCluster);
        Assert.Equal("Apollo", items[3].ProjectCluster);
        Assert.Equal("2026-11", items[4].ProjectCluster);
        Assert.Equal("2026-11", items[5].ProjectCluster);
    }

    [Fact]
    public void T5_02_ShortcutInspector_DetectsBrokenUrlShortcuts()
    {
        string tempUrl = Path.Combine(Path.GetTempPath(), $"swarmdesk_broken_{Guid.NewGuid():N}.url");
        try
        {
            File.WriteAllText(tempUrl, "[InternetShortcut]\r\nURL=file:///Z:/definitely-missing-swarmdesk-file.exe\r\n");
            var result = ShortcutInspector.Inspect(tempUrl);
            Assert.True(result.IsBroken);
        }
        finally
        {
            if (File.Exists(tempUrl)) File.Delete(tempUrl);
        }
    }

    [Fact]
    public void T5_03_HeuristicPlanner_AppliesCustomRulesAndRespectsPinnedIcons()
    {
        var items = new List<DesktopItem>
        {
            new()
            {
                ListViewIndex = 0,
                DisplayName = "PinnedNotes.txt",
                Extension = ".txt",
                Category = ItemCategory.Document,
                CanMoveToFolder = true,
                FullPath = @"C:\Desktop\PinnedNotes.txt",
                X = 420,
                Y = 310
            },
            new()
            {
                ListViewIndex = 1,
                DisplayName = "Tax_2026.pdf",
                Extension = ".pdf",
                Category = ItemCategory.Document,
                CanMoveToFolder = true,
                FullPath = @"C:\Desktop\Tax_2026.pdf",
                X = 120,
                Y = 120
            },
            new()
            {
                ListViewIndex = 2,
                DisplayName = "OldSetup.msi",
                Extension = ".msi",
                Category = ItemCategory.Archive,
                IsStaleInstaller = true,
                CanMoveToFolder = true,
                FullPath = @"C:\Desktop\OldSetup.msi",
                X = 240,
                Y = 120
            }
        };

        var settings = new LlmSettings();
        settings.SetIconPinned("PinnedNotes.txt", true);
        settings.CustomRules.Add(new OrganizationRule
        {
            Name = "Tax PDFs",
            MatchType = RuleMatchType.Extension,
            Pattern = ".pdf",
            TargetFolder = "Taxes",
            TargetZone = "bottom-right",
            Enabled = true
        });

        DesktopScanner.EnrichMetadata(items, settings, inspectShortcutsOnDisk: false);
        var planner = new HeuristicPlanner();
        var plan = planner.GeneratePlan(items, new List<InterviewAnswer>(), settings);

        // Pinned icon must stay in IconPlacements with IsPinned=true and never enter FileMoves
        Assert.DoesNotContain(plan.FileMoves, m => m.IconName == "PinnedNotes.txt");
        var pinnedPlacement = Assert.Single(plan.IconPlacements, p => p.IconName == "PinnedNotes.txt");
        Assert.True(pinnedPlacement.IsPinned);

        // Custom rule must route Tax_2026.pdf into "Taxes"
        var taxMove = Assert.Single(plan.FileMoves, m => m.IconName == "Tax_2026.pdf");
        Assert.Equal("Taxes", taxMove.TargetFolderName);

        // LayoutSolver must lock pinned coordinates exactly to SourceX/SourceY
        var solver = new LayoutSolver();
        solver.Solve(plan, items, (100, 100), SyntheticFixtures.CreateDual200DpiNegativeXMonitors());
        Assert.Equal(420, pinnedPlacement.TargetX);
        Assert.Equal(310, pinnedPlacement.TargetY);
    }

    [Fact]
    public void T5_04_PlanEditorService_RenamesFoldersAndExcludesMovesCleanly()
    {
        var plan = new OrganizationPlan();
        var folder = new PlannedFolder { Name = "Documents & Notes", Zone = "top-right" };
        var move = new PlannedFileMove
        {
            IconName = "Report.pdf",
            ListViewIndex = 3,
            SourcePath = @"C:\Desktop\Report.pdf",
            TargetFolderName = "Documents & Notes",
            SourceX = 100,
            SourceY = 200
        };
        plan.FoldersToCreate.Add(folder);
        plan.FileMoves.Add(move);

        bool renamed = PlanEditorService.RenameFolder(plan, folder, "Work Docs");
        Assert.True(renamed);
        Assert.Equal("Work Docs", folder.Name);
        Assert.Equal("Work Docs", move.TargetFolderName);

        var placement = PlanEditorService.ExcludeFileMove(plan, move);
        Assert.Empty(plan.FileMoves);
        Assert.Empty(plan.FoldersToCreate); // Empty planned folder auto-cleaned
        Assert.Contains(placement, plan.IconPlacements);
        Assert.Equal("Report.pdf", placement.IconName);
    }

    [Fact]
    public void T5_05_SwarmCanvasAndOverlay_SupportNewThemesTrailsAndSpeedScales()
    {
        Assert.True(SwarmOverlayWindow.GetSpeedDurationScale(SwarmSpeed.Cinematic) >
                    SwarmOverlayWindow.GetSpeedDurationScale(SwarmSpeed.Balanced));
        Assert.True(SwarmOverlayWindow.GetSpeedDurationScale(SwarmSpeed.Balanced) >
                    SwarmOverlayWindow.GetSpeedDurationScale(SwarmSpeed.Brisk));

        foreach (SwarmCursorTheme theme in Enum.GetValues<SwarmCursorTheme>())
        {
            var pal = SwarmCanvas.GetPalette(theme);
            Assert.Equal(6, pal.Length);
        }
    }

    [Fact]
    public void T5_06_CliOptions_ParsesAutomationFlagsAccurately()
    {
        var parsed = CliOptions.Parse(new[]
        {
            "--organize", "--dry-run", "--no-animation",
            "--style", "ConstellationGrid",
            "--speed", "Brisk",
            "--monitor-mode", "PrimaryOnly"
        });

        Assert.True(parsed.Organize);
        Assert.True(parsed.DryRun);
        Assert.True(parsed.NoAnimation);
        Assert.Equal(SwarmStyle.ConstellationGrid, parsed.StyleOverride);
        Assert.Equal(SwarmSpeed.Brisk, parsed.SpeedOverride);
        Assert.Equal(MonitorLayoutMode.PrimaryOnly, parsed.MonitorModeOverride);
        Assert.True(parsed.IsAutomatedCommand);

        var restore = CliOptions.Parse(new[] { "--restore" });
        Assert.True(restore.Restore);
        Assert.False(restore.Organize);
    }

    [Fact]
    public void T5_07_QuickOrganizeService_RoundTripsProfile()
    {
        using var guard = new LocalAppDataBackupGuard();
        var svc = new QuickOrganizeService();
        var profile = new LastOrganizationProfile
        {
            ThemeName = "Twin Sidebars",
            DryRun = true,
            SwarmStyle = SwarmStyle.MagneticCascade,
            SwarmSpeed = SwarmSpeed.Brisk,
            CursorTheme = SwarmCursorTheme.CyberPulse,
            TrailStyle = SwarmTrailStyle.Comet,
            MonitorLayoutMode = MonitorLayoutMode.SpanAllMonitors
        };

        svc.SaveProfile(profile);
        Assert.True(svc.HasSavedProfile());

        var loaded = svc.LoadProfile();
        Assert.NotNull(loaded);
        Assert.Equal("Twin Sidebars", loaded!.ThemeName);
        Assert.Equal(SwarmStyle.MagneticCascade, loaded.SwarmStyle);
        Assert.Equal(SwarmSpeed.Brisk, loaded.SwarmSpeed);
        Assert.Equal(SwarmCursorTheme.CyberPulse, loaded.CursorTheme);
        Assert.Equal(SwarmTrailStyle.Comet, loaded.TrailStyle);
        Assert.True(loaded.DryRun);
    }

    [Fact]
    public void T5_08_MainWindow_ExposesNewStep1Step3AndSettingsControls()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                // Step 1 controls: QuickOrganizeBtn + ScanSearchBox
                var quickBtn = UiTree.FindRequiredByName<Button>(win, "QuickOrganizeBtn");
                var searchBox = UiTree.FindRequiredByName<TextBox>(win, "ScanSearchBox");
                Assert.NotNull(quickBtn);
                Assert.NotNull(searchBox);

                // Quick Organize skips directly to Step 3 with Speed, CursorTheme, TrailStyle combos
                UiTree.InvokeButton(quickBtn);
                UiTree.PumpRender(win);

                var step3 = UiTree.FindRequiredByName<Grid>(win, "Step3View");
                Assert.Equal(System.Windows.Visibility.Visible, step3.Visibility);

                var speedCombo = UiTree.FindRequiredByName<ComboBox>(win, "SpeedCombo");
                var themeCombo = UiTree.FindRequiredByName<ComboBox>(win, "CursorThemeCombo");
                var trailCombo = UiTree.FindRequiredByName<ComboBox>(win, "TrailStyleCombo");
                Assert.Equal(3, speedCombo.Items.Count);
                Assert.Equal(4, themeCombo.Items.Count);
                Assert.Equal(4, trailCombo.Items.Count);

                // Settings controls: CustomRulesExpander, EnableSystemTrayToggle, MinimizeToTrayToggle
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "SettingsNavBtn"));
                UiTree.PumpRender(win);
                Assert.NotNull(UiTree.FindRequiredByName<ToggleSwitch>(win, "EnableClusteringToggle"));
                Assert.NotNull(UiTree.FindRequiredByName<ToggleSwitch>(win, "EnableSystemTrayToggle"));
                Assert.NotNull(UiTree.FindRequiredByName<ToggleSwitch>(win, "MinimizeToTrayToggle"));
            }
            finally
            {
                win.Close();
            }
        });
    }
}

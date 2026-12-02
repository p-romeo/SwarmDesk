using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SwarmDesk.E2ETests.Infrastructure;
using SwarmDesk.Models;
using SwarmDesk.Overlay;
using SwarmDesk.Services;
using SwarmDesk.UI;
using Wpf.Ui.Controls;
using Xunit;
using Button = System.Windows.Controls.Button;
using Path = System.IO.Path;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace SwarmDesk.E2ETests;

[Collection("WpfSta")]
public sealed class Tier4_WorkloadAndVisualTests
{
    private readonly WpfAppFixture _fx;

    public Tier4_WorkloadAndVisualTests(WpfAppFixture fx)
    {
        _fx = fx;
    }

    [Fact]
    public async Task T4_W01_FullWorkflow_Light_Default()
    {
        await RunFullWorkflowVisualWorkloadAsync(AppThemePreference.Light, "Light_1140x750");
    }

    [Fact]
    public async Task T4_W02_FullWorkflow_Dark_Default()
    {
        var lightFiles = Directory.GetFiles(VisualCaptureHelper.GetScreenshotOutputDir(), "Light_1140x750_*.png");
        if (lightFiles.Length == 0)
            await RunFullWorkflowVisualWorkloadAsync(AppThemePreference.Light, "Light_1140x750");

        var darkPaths = await RunFullWorkflowVisualWorkloadAsync(AppThemePreference.Dark, "Dark_1140x750");

        string lightStep1 = Path.Combine(VisualCaptureHelper.GetScreenshotOutputDir(), "Light_1140x750_Step1.png");
        string darkStep1 = darkPaths["Step1"];
        var lightStats = VisualCaptureHelper.AnalyzePng(lightStep1);
        var darkStats = VisualCaptureHelper.AnalyzePng(darkStep1);

        Assert.True(Math.Abs(lightStats.MeanLuminance - darkStats.MeanLuminance) > 0.30,
            $"Expected >30% luminance shift between Light ({lightStats.MeanLuminance:F2}) and Dark ({darkStats.MeanLuminance:F2}).");
    }

    [Fact]
    public void T4_W03_MinWindow_920x620_BothThemes()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            foreach (var theme in new[] { AppThemePreference.Light, AppThemePreference.Dark })
            {
                var win = _fx.OpenMainWindow(theme, width: 920, height: 620);
                try
                {
                    var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush");
                    var root = (FrameworkElement)win.Content;

                    // Step 1 geometry + capture
                    var step1 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View");
                    var subtitle = UiTree.FindRequiredByName<TextBlock>(win, "ScanSubtitleText");
                    var rescan = UiTree.FindRequiredButtonByText(step1, "Rescan");
                    var statusText = UiTree.FindRequiredByName<TextBlock>(win, "Step1StatusText");
                    var startBtn = UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn");

                    Assert.Equal(TextWrapping.Wrap, subtitle.TextWrapping);
                    LayoutGeometryVerifier.AssertNoPairwiseOverlap(new FrameworkElement[] { subtitle, rescan }, step1);
                    LayoutGeometryVerifier.AssertNoPairwiseOverlap(new FrameworkElement[] { statusText, startBtn }, step1);
                    VisualCaptureHelper.CaptureElementToPng(root, $"{theme}_920x620_Step1.png", appBg);

                    // Step 2 geometry + capture
                    UiTree.InvokeButton(startBtn);
                    var step2 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View");
                    LayoutGeometryVerifier.AssertContainedIn(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"), step2);
                    VisualCaptureHelper.CaptureElementToPng(root, $"{theme}_920x620_Step2.png", appBg);

                    // Step 3 geometry + capture
                    UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                    var step3 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step3View");
                    LayoutGeometryVerifier.AssertContainedIn(UiTree.FindRequiredByName<ToggleSwitch>(win, "DryRunToggleSwitch"), step3);
                    LayoutGeometryVerifier.AssertContainedIn(UiTree.FindRequiredByName<Button>(win, "ReleaseSwarmBtn"), step3);
                    VisualCaptureHelper.CaptureElementToPng(root, $"{theme}_920x620_Step3.png", appBg);

                    // Settings geometry + capture
                    UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                    var host = Tier1_FeatureCoverageTests.FindSettingsContainer(win);
                    LayoutGeometryVerifier.AssertContainedIn(host, root, toleranceDip: 2.0, $"Settings@{theme}_920x620");
                    LayoutGeometryVerifier.AssertContainedIn(UiTree.FindRequiredButtonByText(host, "Save"), root, toleranceDip: 2.0, $"SettingsSave@{theme}_920x620");
                    PumpForAnimations(win, 420);
                    VisualCaptureHelper.CaptureElementToPng(root, $"{theme}_920x620_Settings.png", appBg);
                }
                finally
                {
                    win.Close();
                }
            }
        });
    }

    [Fact]
    public void T4_W04_HighDpi200_CompactAndDualMonitor()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light, width: 960, height: 540);
            try
            {
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush");
                var root = (FrameworkElement)win.Content;

                // Compact 960x540 (1920x1080 @ 200% equivalent) containment + 192 DPI capture
                LayoutGeometryVerifier.AssertContainedIn(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"), root);
                string png200 = VisualCaptureHelper.CaptureElementToPng(root, "Light_960x540_200DPI_Step1.png", appBg, dpi: 192.0, contentScale: 1.0);
                var stats = VisualCaptureHelper.AnalyzePng(png200);
                Assert.True(stats.Width >= 1800, $"Expected 192 DPI capture width >= 1800px, got {stats.Width}px.");
            }
            finally
            {
                win.Close();
            }

            // Dual 200% DPI negative-X virtual bounds + HUD overlay verification
            var monitors = SyntheticFixtures.CreateDual200DpiNegativeXMonitors();
            var vBounds = MonitorService.GetVirtualBoundsPx(monitors);
            Assert.Equal(7296, vBounds.Width);
            Assert.Equal(3100, vBounds.Height);

            var overlay = new SwarmOverlayWindow(
                SyntheticFixtures.CreateEmptyMovablePlan(),
                SwarmStyle.FlockAndSwoop,
                dryRun: true,
                new DesktopIconService(),
                new DesktopSnapshot());

            double topMargin = -1;
            overlay.Closing += (_, _) =>
            {
                overlay.UpdateLayout();
                var pill = UiTree.FindRequiredByName<Border>(overlay, "HudPill");
                var container = (FrameworkElement)pill.Parent;
                var bounds = LayoutGeometryVerifier.GetBoundsRelativeTo(pill, container);
                topMargin = bounds.Top;
                Assert.True(Math.Abs((container.ActualWidth / 2.0) - (bounds.Left + bounds.Width / 2.0)) <= 2.0);
            };
            overlay.ShowActivated = false;
            overlay.Show();
            UiTree.PumpDispatcher(overlay.Dispatcher);
            Assert.InRange(topMargin, 18.0, 26.0);
        });
    }

    [Fact]
    public async Task T4_W05_RealFileSortAndSnapshotRestore_IsolatedSandbox()
    {
        using var guard = new LocalAppDataBackupGuard();
        string sandbox = Path.Combine(WpfAppFixture.FindRepoRoot(), "tests", "SwarmDesk.E2ETests", "TestArtifacts", "Sandbox_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);

        try
        {
            string docA = Path.Combine(sandbox, "Contract.pdf");
            string imgB = Path.Combine(sandbox, "Photo.png");
            string codeC = Path.Combine(sandbox, "Script.py");
            string archD = Path.Combine(sandbox, "Archive.zip");
            File.WriteAllText(docA, "pdf-bytes");
            File.WriteAllText(imgB, "png-bytes");
            File.WriteAllText(codeC, "print('ok')");
            File.WriteAllText(archD, "zip-bytes");

            var items = new List<DesktopItem>
            {
                new() { ListViewIndex = 0, DisplayName = "Contract.pdf", FullPath = docA, Extension = ".pdf", Category = ItemCategory.Document, X = 24, Y = 24, MonitorIndex = 1, CanMoveToFolder = true },
                new() { ListViewIndex = 1, DisplayName = "Photo.png", FullPath = imgB, Extension = ".png", Category = ItemCategory.Image, X = 120, Y = 24, MonitorIndex = 1, CanMoveToFolder = true },
                new() { ListViewIndex = 2, DisplayName = "Script.py", FullPath = codeC, Extension = ".py", Category = ItemCategory.Code, X = 216, Y = 24, MonitorIndex = 1, CanMoveToFolder = true },
                new() { ListViewIndex = 3, DisplayName = "Archive.zip", FullPath = archD, Extension = ".zip", Category = ItemCategory.Archive, X = 312, Y = 24, MonitorIndex = 1, CanMoveToFolder = true }
            };

            var planner = new HeuristicPlanner();
            var plan = planner.GeneratePlan(items, new List<InterviewAnswer>());
            new LayoutSolver().Solve(plan, items, (96, 104), SyntheticFixtures.CreateSmall1280x720Monitors());

            var snapSvc = new SnapshotService();
            var snap = snapSvc.CreateFromItems(items);

            // Execute planned folder creation & file moves strictly inside sandbox
            foreach (var f in plan.FoldersToCreate)
            {
                string dir = Path.Combine(sandbox, f.Name);
                Directory.CreateDirectory(dir);
                snap.CreatedFolders.Add(dir);
            }

            foreach (var m in plan.FileMoves)
            {
                string dstDir = Path.Combine(sandbox, m.TargetFolderName);
                Directory.CreateDirectory(dstDir);
                string dstFile = SnapshotService.GetUniquePath(Path.Combine(dstDir, Path.GetFileName(m.SourcePath)));
                File.Move(m.SourcePath, dstFile);
                snap.MovedFiles.Add(new SnapshotFileMove { OriginalPath = m.SourcePath, DestinationPath = dstFile });
            }

            Assert.False(File.Exists(docA));
            Assert.False(File.Exists(imgB));
            snapSvc.SaveLatest(snap);

            var (filesRestored, _) = await snapSvc.RestoreLatestAsync(new DesktopIconService());
            Assert.Equal(4, filesRestored);
            Assert.True(File.Exists(docA));
            Assert.True(File.Exists(imgB));
            Assert.True(File.Exists(codeC));
            Assert.True(File.Exists(archD));
            Assert.All(snap.CreatedFolders, d => Assert.False(Directory.Exists(d)));
        }
        finally
        {
            if (Directory.Exists(sandbox))
                Directory.Delete(sandbox, recursive: true);
        }
    }

    [Fact]
    public void T4_W06_SettingsPersistenceAndDpapiLifecycle()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win1 = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win1, "AI & LLM Settings"));
                var host = Tier1_FeatureCoverageTests.FindSettingsContainer(win1);
                var combo = UiTree.FindRequiredByName<ComboBox>(win1, "SettingsProviderCombo");
                combo.SelectedIndex = 7; // OpenAICompatible
                UiTree.PumpRender(win1);

                UiTree.FindRequiredByName<Wpf.Ui.Controls.PasswordBox>(win1, "SettingsApiKeyPasswordBox").Password = "sk-local-dpapi-roundtrip";
                UiTree.FindRequiredByName<ComboBox>(win1, "SettingsModelCombo").Text = "qwen2.5-coder:32b";
                UiTree.FindRequiredByName<TextBox>(win1, "SettingsBaseUrlBox").Text = "http://localhost:9999/v1";
                Assert.True(Tier1_FeatureCoverageTests.TrySelectThemeOption(host, "Dark"),
                    "Settings UI must provide a Theme selector.");
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(host, "Save"));
            }
            finally
            {
                win1.Close();
            }

            var reloaded = new SettingsService().Load();
            Assert.Equal(LlmProvider.OpenAICompatible, reloaded.Provider);
            Assert.Equal(AppThemePreference.Dark, reloaded.Theme);
            Assert.Equal("sk-local-dpapi-roundtrip", reloaded.GetApiKey(LlmProvider.OpenAICompatible));
            Assert.Equal("qwen2.5-coder:32b", reloaded.GetModel(LlmProvider.OpenAICompatible));
            Assert.Equal("http://localhost:9999/v1", reloaded.GetBaseUrl(LlmProvider.OpenAICompatible));

            ThemeContractProbe.ApplyTheme(reloaded.Theme);
            var win2 = new MainWindow
            {
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 20,
                Top = 20
            };
            win2.Show();
            UiTree.PumpRender(win2);
            try
            {
                Assert.True(ThemeContractProbe.GetIsDark());
                Assert.Contains("qwen2.5-coder:32b", UiTree.FindRequiredByName<TextBlock>(win2, "ProviderPillText").Text);
            }
            finally
            {
                win2.Close();
            }
        });
    }

    [Fact]
    public async Task T4_W07_OfflineFallbackDuringUnreachableLlm()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var settings = new LlmSettings
            {
                Provider = LlmProvider.OpenAICompatible,
                Theme = AppThemePreference.Dark
            };
            settings.SetBaseUrl(LlmProvider.OpenAICompatible, "http://127.0.0.1:1/v1");
            settings.SetModel(LlmProvider.OpenAICompatible, "unreachable-model");

            var win = _fx.OpenMainWindow(customSettings: settings);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var step2 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => step2.Visibility == Visibility.Visible, 8000);
                Assert.Equal(Visibility.Visible, step2.Visibility);

                var interviewBanner = UiTree.FindRequiredByName<InfoBar>(win, "InterviewNoticeBanner");
                Assert.True(interviewBanner.IsOpen);
                Assert.Equal(Visibility.Visible, interviewBanner.Visibility);
                Assert.False(string.IsNullOrWhiteSpace(interviewBanner.Message));

                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                var step3 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step3View");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => step3.Visibility == Visibility.Visible, 8000);
                Assert.Equal(Visibility.Visible, step3.Visibility);
                var planBanner = UiTree.FindRequiredByName<InfoBar>(win, "PlanNoticeBanner");
                Assert.True(planBanner.IsOpen);
                Assert.Equal(Visibility.Visible, planBanner.Visibility);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T4_W08_EscCancellationMidLoadingAndSwarm()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            using var slowServer = new SyntheticFixtures.StallingLoopbackServer();
            var settings = new LlmSettings
            {
                Provider = LlmProvider.OpenAICompatible,
                Theme = AppThemePreference.Dark
            };
            settings.SetBaseUrl(LlmProvider.OpenAICompatible, slowServer.BaseUrl);

            var win = _fx.OpenMainWindow(customSettings: settings);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var overlay = UiTree.FindRequiredByName<FrameworkElement>(win, "LoadingOverlay");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => overlay.Visibility == Visibility.Visible, 1000);
                Assert.Equal(Visibility.Visible, overlay.Visibility);

                var source = PresentationSource.FromVisual(win)!;
                win.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                });

                await UiTree.WaitUntilAsync(win.Dispatcher, () => overlay.Visibility == Visibility.Collapsed, 2000);
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View").Visibility);
            }
            finally
            {
                win.Close();
            }

            // Also verify SwarmOverlayWindow dry-run RunAsync completes cleanly with 0 side effects
            var swarm = new SwarmOverlayWindow(
                SyntheticFixtures.CreateEmptyMovablePlan(),
                SwarmStyle.VortexSpiral,
                dryRun: true,
                new DesktopIconService(),
                new DesktopSnapshot());
            swarm.ShowActivated = false;
            var result = await swarm.RunAsync();
            Assert.False(result.Cancelled);
        });
    }

    [Fact]
    public void T4_W09_PublishedBinaryParityAndSelfTest()
    {
        using var guard = new LocalAppDataBackupGuard();
        string repoRoot = WpfAppFixture.FindRepoRoot();
        string pubExe = Path.Combine(repoRoot, "publish", "SwarmDesk.exe");
        string dlExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "SwarmDesk.exe");

        Assert.True(File.Exists(pubExe));
        Assert.True(File.Exists(dlExe));
        Assert.Equal(Tier1_FeatureCoverageTests.ComputeSha256(pubExe), Tier1_FeatureCoverageTests.ComputeSha256(dlExe));

        var (pubCode, pubOut, _) = Tier1_FeatureCoverageTests.RunProcess(pubExe, "--self-test", Path.GetDirectoryName(pubExe)!);
        Assert.Equal(0, pubCode);
        Assert.Contains("RESULT: PASS", pubOut);

        var (dlCode, dlOut, _) = Tier1_FeatureCoverageTests.RunProcess(dlExe, "--self-test", Path.GetDirectoryName(dlExe)!);
        Assert.Equal(0, dlCode);
        Assert.Contains("RESULT: PASS", dlOut);

        if (Environment.GetEnvironmentVariable("SWARMDESK_VERIFY_PUBLISH") == "1")
        {
            string builtDll = Path.Combine(Path.GetDirectoryName(Tier1_FeatureCoverageTests.ResolveBuiltExePath())!, "SwarmDesk.dll");
            Assert.True(File.GetLastWriteTimeUtc(pubExe) >= File.GetLastWriteTimeUtc(builtDll),
                "Published SwarmDesk.exe timestamp predates latest SwarmDesk.dll.");
        }
    }

    [Fact]
    public void T4_W10_MultiMonitorSpanAllStress_80Items()
    {
        var monitors = SyntheticFixtures.CreateDual200DpiNegativeXMonitors();
        var items = SyntheticFixtures.CreateSyntheticBatch(80, monitors);
        var plan = new HeuristicPlanner().GeneratePlan(items, new List<InterviewAnswer>());
        new LayoutSolver().Solve(plan, items, (96, 104), monitors, MonitorLayoutMode.SpanAllMonitors);

        var coords = new HashSet<(int, int)>();
        foreach (var f in plan.FoldersToCreate)
        {
            var mon = monitors.First(m => m.Index == f.TargetMonitorIndex);
            Assert.True(mon.WorkAreaPx.Contains(f.TargetX, f.TargetY));
            Assert.True(coords.Add((f.TargetX, f.TargetY)));
        }
        foreach (var p in plan.IconPlacements)
        {
            var mon = monitors.First(m => m.Index == p.TargetMonitorIndex);
            Assert.True(mon.WorkAreaPx.Contains(p.TargetX, p.TargetY));
            Assert.True(coords.Add((p.TargetX, p.TargetY)));
        }

        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            foreach (var theme in new[] { AppThemePreference.Light, AppThemePreference.Dark })
            {
                var win = _fx.OpenMainWindow(theme);
                try
                {
                    UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                    UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                    UiTree.PumpRender(win);

                    var canvas = UiTree.FindRequiredByName<Canvas>(win, "MiniMapCanvas");
                    var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush");
                    string png = VisualCaptureHelper.CaptureElementToPng(canvas, $"T4_W10_MiniMap_{theme}.png", appBg);
                    Assert.True(VisualCaptureHelper.AnalyzePng(png).DistinctColorBuckets > 2);
                }
                finally
                {
                    win.Close();
                }
            }
        });
    }

    private Task<Dictionary<string, string>> RunFullWorkflowVisualWorkloadAsync(AppThemePreference theme, string prefix)
    {
        return _fx.RunOnStaAsync(async () =>
        {
            var paths = new Dictionary<string, string>();
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(theme, width: 1140, height: 750);
            try
            {
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush");
                var root = (FrameworkElement)win.Content;

                // 1. Step1
                await WaitForExpanderAnimationAsync(win);
                paths["Step1"] = VisualCaptureHelper.CaptureElementToPng(root, $"{prefix}_Step1.png", appBg);

                // 2. Step2
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var step2 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View");
                var box = UiTree.FindAll<Wpf.Ui.Controls.TextBox>(UiTree.FindRequiredByName<StackPanel>(win, "QuestionsPanel")).FirstOrDefault();
                if (box is not null) box.Text = "Keep shortcuts tidy";
                UiTree.PumpRender(win);
                paths["Step2"] = VisualCaptureHelper.CaptureElementToPng(root, $"{prefix}_Step2.png", appBg);

                // 3. Step3
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                UiTree.FindRequiredByName<ToggleSwitch>(win, "DryRunToggleSwitch").IsChecked = true;
                UiTree.PumpRender(win);
                paths["Step3"] = VisualCaptureHelper.CaptureElementToPng(root, $"{prefix}_Step3.png", appBg);

                // 4. Step4 (safe dry-run when SysListView32 == 0x0, else verify Step4 directly)
                if (new DesktopIconService().FindDesktopListView() == IntPtr.Zero)
                {
                    UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "ReleaseSwarmBtn"));
                    var step4 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step4View");
                    await UiTree.WaitUntilAsync(win.Dispatcher, () => step4.Visibility == Visibility.Visible, 3000);
                }
                else
                {
                    UiTree.FindRequiredByName<FrameworkElement>(win, "Step3View").Visibility = Visibility.Collapsed;
                    UiTree.FindRequiredByName<FrameworkElement>(win, "Step4View").Visibility = Visibility.Visible;
                }
                UiTree.PumpRender(win);
                paths["Step4"] = VisualCaptureHelper.CaptureElementToPng(root, $"{prefix}_Step4.png", appBg);

                // 5. ContentDialog
                var dlgTask = win.ShowFluentDialogAsync("SwarmDesk Preview", "Fluent ContentDialog visual audit", "OK", "Cancel");
                var dlgHost = UiTree.FindRequiredByName<ContentDialogHost>(win, "RootContentDialogPresenter");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => dlgHost.Content is ContentDialog, 2000);
                var dlg = Assert.IsType<ContentDialog>(dlgHost.Content);
                UiTree.PumpRender(win);
                paths["Dialog"] = VisualCaptureHelper.CaptureElementToPng(root, $"{prefix}_Dialog.png", appBg);
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(dlg, "PrimaryButton"));
                await dlgTask;

                // 6. Settings UI
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var scanBtn = UiTree.FindRequiredByName<Button>(win, "ScanLocalServersBtn");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => scanBtn.IsEnabled, 5000);
                await WaitForExpanderAnimationAsync(win);
                paths["Settings"] = VisualCaptureHelper.CaptureElementToPng(root, $"{prefix}_Settings.png", appBg);
                var settingsHost = Tier1_FeatureCoverageTests.FindSettingsContainer(win);
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(settingsHost, "Cancel"));

                // 7. LoadingOverlay visual capture
                var loading = UiTree.FindRequiredByName<FrameworkElement>(win, "LoadingOverlay");
                loading.Visibility = Visibility.Visible;
                UiTree.PumpRender(win);
                paths["Loading"] = VisualCaptureHelper.CaptureElementToPng(root, $"{prefix}_Loading.png", appBg);
                loading.Visibility = Visibility.Collapsed;

                // 8. SwarmOverlayWindow HudPill capture
                var overlay = new SwarmOverlayWindow(
                    SyntheticFixtures.CreateEmptyMovablePlan(),
                    SwarmStyle.FlockAndSwoop,
                    dryRun: true,
                    new DesktopIconService(),
                    new DesktopSnapshot());
                overlay.Closing += (_, _) =>
                {
                    overlay.UpdateLayout();
                    var pill = UiTree.FindRequiredByName<Border>(overlay, "HudPill");
                    paths["HudPill"] = VisualCaptureHelper.CaptureElementToPng(pill, $"{prefix}_HudPill.png");
                };
                overlay.ShowActivated = false;
                overlay.Show();
                UiTree.PumpDispatcher(overlay.Dispatcher);

                foreach (var kvp in paths)
                {
                    var stats = VisualCaptureHelper.AnalyzePng(kvp.Value);
                    Assert.True(stats.FileBytes > 500, $"Screenshot {kvp.Key} ({kvp.Value}) is empty.");
                }
            }
            finally
            {
                win.Close();
            }

            return paths;
        });
    }

    private static void PumpForAnimations(Window win, int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            UiTree.PumpRender(win);
            System.Threading.Thread.Sleep(25);
        }
        UiTree.PumpRender(win);
    }

    private static async Task WaitForExpanderAnimationAsync(Window win, int ms = 420)
    {
        await Task.Delay(ms);
        UiTree.PumpRender(win);
    }
}

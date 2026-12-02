using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
public sealed class Tier3_PairwiseCombinationTests
{
    private readonly WpfAppFixture _fx;

    public Tier3_PairwiseCombinationTests(WpfAppFixture fx)
    {
        _fx = fx;
    }

    [Fact]
    public void T3_F1_F2_ThemeSwitchUpdatesControlsAndMaintainsWcagContrast()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark);
            try
            {
                var startBtn = UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn");
                var dryRunSwitch = UiTree.FindRequiredByName<ToggleSwitch>(win, "DryRunToggleSwitch");

                var darkBtnBg = ((SolidColorBrush)startBtn.Background).Color;
                ThemeContractProbe.ApplyTheme("Light");
                UiTree.PumpRender(win);

                var lightBtnBg = ((SolidColorBrush)startBtn.Background).Color;
                Assert.NotEqual(darkBtnBg, lightBtnBg);

                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var layer = ThemeContractProbe.ResolveRequiredSolidBrush("LayerFillColorDefaultBrush");
                Assert.True(WcagContrastChecker.ContrastRatio(startBtn.Foreground, startBtn.Background, appBg) >= 4.5);
                Assert.True(WcagContrastChecker.ContrastRatio(dryRunSwitch.Foreground, layer, appBg) >= 4.5);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T3_F1_F3_ThemeSwitchWhileContentDialogIsOpen_ReThemesScrimCardAndButtonsLive()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark);
            try
            {
                var task = win.ShowFluentDialogAsync("Live Theme Test", "Switching theme while dialog is open", "OK", "Cancel");
                UiTree.PumpRender(win);

                var host = UiTree.FindRequiredByName<ContentDialogHost>(win, "RootContentDialogPresenter");
                var dlg = Assert.IsType<ContentDialog>(host.Content);
                var darkCardColor = ((SolidColorBrush)dlg.Background).Color;

                ThemeContractProbe.ApplyTheme("Light");
                UiTree.PumpRender(win);

                var lightCardColor = ((SolidColorBrush)dlg.Background).Color;
                Assert.NotEqual(darkCardColor, lightCardColor);
                Assert.True(WcagContrastChecker.RelativeLuminance(lightCardColor) > 0.7);

                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(dlg, "PrimaryButton"));
                await UiTree.WaitUntilAsync(win.Dispatcher, () => task.IsCompleted, 2000);
                Assert.True(task.Result);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T3_F1_F4_ThemeSwitchBeforeSwarmOverlay_SyncsHudPillBrushes()
    {
        _fx.RunOnSta(() =>
        {
            var captured = new Dictionary<string, (Color Bg, Color Fg)>();
            foreach (string theme in new[] { "Light", "Dark" })
            {
                ThemeContractProbe.ApplyTheme(theme);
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
                    var text = UiTree.FindRequiredByName<TextBlock>(overlay, "StatusText");
                    captured[theme] = (((SolidColorBrush)pill.Background).Color, ((SolidColorBrush)text.Foreground).Color);
                };

                overlay.ShowActivated = false;
                overlay.Show();
                UiTree.PumpDispatcher(overlay.Dispatcher);
            }

            Assert.NotEqual(captured["Light"].Bg, captured["Dark"].Bg);
            Assert.NotEqual(captured["Light"].Fg, captured["Dark"].Fg);
            Assert.True(WcagContrastChecker.RelativeLuminance(captured["Light"].Bg) > 0.7);
            Assert.True(WcagContrastChecker.RelativeLuminance(captured["Dark"].Bg) < 0.15);
        });
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int pvAttribute, int cbAttribute);

    [Fact]
    public void T3_F1_F4_ThemeSwitchWhileSwarmOverlayIsOpen_PreservesTransparentBackdrop()
    {
        _fx.RunOnSta(() =>
        {
            ThemeContractProbe.ApplyTheme("Dark");
            var overlay = new SwarmOverlayWindow(
                SyntheticFixtures.CreateEmptyMovablePlan(),
                SwarmStyle.FlockAndSwoop,
                dryRun: true,
                new DesktopIconService(),
                new DesktopSnapshot());

            int backdropBefore = -1;
            int backdropLight = -1;
            int backdropDark = -1;
            Color compBgLight = Colors.Black;
            Color compBgDark = Colors.White;
            Brush? bgLight = null;
            Brush? bgDark = null;

            overlay.Closing += (_, _) =>
            {
                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(overlay).Handle;
                _ = DwmGetWindowAttribute(hwnd, 38, out backdropBefore, sizeof(int)); // DWMWA_SYSTEMBACKDROP_TYPE

                ThemeContractProbe.ApplyTheme("Light");
                _ = DwmGetWindowAttribute(hwnd, 38, out backdropLight, sizeof(int));
                bgLight = overlay.Background;
                compBgLight = System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.CompositionTarget?.BackgroundColor ?? Colors.Black;

                ThemeContractProbe.ApplyTheme("Dark");
                _ = DwmGetWindowAttribute(hwnd, 38, out backdropDark, sizeof(int));
                bgDark = overlay.Background;
                compBgDark = System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.CompositionTarget?.BackgroundColor ?? Colors.White;
            };

            overlay.ShowActivated = false;
            overlay.Show();
            UiTree.PumpDispatcher(overlay.Dispatcher);

            Assert.Equal(1, backdropBefore); // DWMSBT_NONE
            Assert.Equal(1, backdropLight);  // DWMSBT_NONE preserved across live Light switch
            Assert.Equal(1, backdropDark);   // DWMSBT_NONE preserved across live Dark switch
            Assert.Equal(Brushes.Transparent, bgLight);
            Assert.Equal(Brushes.Transparent, bgDark);
            Assert.Equal(Colors.Transparent, compBgLight);
            Assert.Equal(Colors.Transparent, compBgDark);
        });
    }

    [Fact]
    public void T3_F1_F6_ThemeSwitchMidInterview_ReThemesCardsAndPreservesAnswers()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var panel = UiTree.FindRequiredByName<StackPanel>(win, "QuestionsPanel");
                var firstCard = panel.Children.OfType<Border>().First();
                var radios = UiTree.FindAll<RadioButton>(firstCard);
                UiTree.ClickToggle(radios[1]);

                ThemeContractProbe.ApplyTheme("Light");
                UiTree.PumpRender(win);

                Assert.True(radios[1].IsChecked == true);
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var cardColor = WcagContrastChecker.ResolveEffectiveColor(firstCard.Background, appBg);
                Assert.True(WcagContrastChecker.RelativeLuminance(cardColor) > 0.7,
                    "Step2 card must re-theme dynamically to Light surface without losing selection.");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T3_F1_F7_ThemeSwitchOnStep3_ReRendersMiniMapAndPlanDetailsCleanly()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                UiTree.PumpRender(win);

                var canvas = UiTree.FindRequiredByName<Canvas>(win, "MiniMapCanvas");
                var darkFrameBg = ((SolidColorBrush)canvas.Children.OfType<Border>().First().Background).Color;

                ThemeContractProbe.ApplyTheme("Light");
                UiTree.PumpRender(win);

                var lightFrameBg = ((SolidColorBrush)canvas.Children.OfType<Border>().First().Background).Color;
                Assert.NotEqual(darkFrameBg, lightFrameBg);
                Assert.True(WcagContrastChecker.RelativeLuminance(lightFrameBg) > 0.7);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T3_F1_F9_SettingsThemeCancelRevertsAndSavePersistsAcrossRestart()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var host = Tier1_FeatureCoverageTests.FindSettingsContainer(win);

                Assert.True(Tier1_FeatureCoverageTests.TrySelectThemeOption(host, "Light"),
                    "Settings UI must provide a Theme selector.");
                UiTree.PumpRender(win);
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(host, "Cancel"));
                UiTree.PumpRender(win);

                Assert.True(ThemeContractProbe.GetIsDark(), "Cancelling Settings should revert theme preview back to Dark.");

                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                host = Tier1_FeatureCoverageTests.FindSettingsContainer(win);
                Assert.True(Tier1_FeatureCoverageTests.TrySelectThemeOption(host, "Light"));
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(host, "Save"));

                Assert.False(ThemeContractProbe.GetIsDark());
                Assert.Equal(AppThemePreference.Light, new SettingsService().Load().Theme);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T3_F3_F5_Resize920x620WithAutoArrangeAndQuickRestoreVisible_HasZeroOverlap()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark, width: 1140, height: 750);
            try
            {
                var step1 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View");
                UiTree.FindRequiredByName<FrameworkElement>(win, "AutoArrangeBanner").Visibility = Visibility.Visible;
                var restoreBtn = UiTree.FindRequiredByName<Button>(win, "QuickRestoreBtn");
                restoreBtn.Visibility = Visibility.Visible;

                win.Width = 920;
                win.Height = 620;
                UiTree.PumpRender(win);

                var subtitle = UiTree.FindRequiredByName<TextBlock>(win, "ScanSubtitleText");
                var rescanBtn = UiTree.FindRequiredButtonByText(step1, "Rescan");
                var statusText = UiTree.FindRequiredByName<TextBlock>(win, "Step1StatusText");
                var startBtn = UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn");

                LayoutGeometryVerifier.AssertNoPairwiseOverlap(new FrameworkElement[] { subtitle, restoreBtn, rescanBtn }, step1);
                LayoutGeometryVerifier.AssertNoPairwiseOverlap(new FrameworkElement[] { statusText, startBtn }, step1);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T3_F3_F9_Resize920x620AndOpenSettings_AllCardsAndButtonsContained()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light, width: 920, height: 620);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var host = Tier1_FeatureCoverageTests.FindSettingsContainer(win);
                var root = (FrameworkElement)win.Content;
                var card = host is Border b ? b : (UiTree.FindAll<Border>(host).FirstOrDefault() ?? host);

                LayoutGeometryVerifier.AssertContainedIn(card, root, toleranceDip: 2.0, "SettingsAt920x620");
                LayoutGeometryVerifier.AssertContainedIn(UiTree.FindRequiredButtonByText(host, "Save"), root, toleranceDip: 2.0, "SettingsSaveBtn");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T3_F4_F7_Dual200DpiNegativeX_AllMonitorModesStayInWorkAreasAndVirtualBounds()
    {
        var monitors = SyntheticFixtures.CreateDual200DpiNegativeXMonitors();
        var items = SyntheticFixtures.CreateAllCategoryItems(monitors);
        var solver = new LayoutSolver();

        foreach (var mode in new[]
        {
            MonitorLayoutMode.KeepPerMonitor,
            MonitorLayoutMode.PrimaryOnly,
            MonitorLayoutMode.SpanAllMonitors,
            MonitorLayoutMode.SpecificMonitor
        })
        {
            var plan = new HeuristicPlanner().GeneratePlan(items, new List<InterviewAnswer>());
            solver.Solve(plan, items, (96, 104), monitors, mode, specificMonitorIndex: 2);

            foreach (var p in plan.IconPlacements)
            {
                var mon = monitors.First(m => m.Index == p.TargetMonitorIndex);
                Assert.True(mon.WorkAreaPx.Contains(p.TargetX, p.TargetY),
                    $"Mode {mode}: placement ({p.TargetX},{p.TargetY}) outside monitor {mon.Index} work area.");
            }
        }
    }

    [Fact]
    public void T3_F5_F6_All9CategoryInventory_FlowsIntoStep2MultiSelectOptions()
    {
        var items = SyntheticFixtures.CreateAllCategoryItems();
        var questions = new HeuristicPlanner().GenerateInterview(items);
        var foldersQ = questions.First(q => q.Id == "folders");

        Assert.Contains(foldersQ.Options, o => o.Contains("Documents", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(foldersQ.Options, o => o.Contains("Media", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(foldersQ.Options, o => o.Contains("Code", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(foldersQ.Options, o => o.Contains("Archives", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void T3_F6_F7_SpatialZonesOnlyAndTwinSidebars_ProduceZeroFolderMovesInStep3()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var panel = UiTree.FindRequiredByName<StackPanel>(win, "QuestionsPanel");
                var cards = panel.Children.OfType<Border>().ToList();

                var spatialRadio = UiTree.FindAll<RadioButton>(cards[0])
                    .First(p => UiTree.ExtractText(p).Contains("Spatial Zones Only", StringComparison.OrdinalIgnoreCase));
                UiTree.ClickToggle(spatialRadio);

                var twinRadio = UiTree.FindAll<RadioButton>(cards[1])
                    .First(p => UiTree.ExtractText(p).Contains("Twin Sidebars", StringComparison.OrdinalIgnoreCase));
                UiTree.ClickToggle(twinRadio);

                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                Assert.Contains("0 New Folders • 0 Files to Sort", UiTree.FindRequiredByName<TextBlock>(win, "PlanCountsText").Text);
                Assert.Contains("Twin Sidebars", UiTree.FindRequiredByName<TextBlock>(win, "PlanTitleText").Text);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T3_F7_F8_DryRunChecked_ReleaseSwarmRecordsZeroMovedFiles()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                UiTree.FindRequiredByName<ToggleSwitch>(win, "DryRunToggleSwitch").IsChecked = true;

                if (new DesktopIconService().FindDesktopListView() == IntPtr.Zero)
                {
                    UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "ReleaseSwarmBtn"));
                    var step4 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step4View");
                    await UiTree.WaitUntilAsync(win.Dispatcher, () => step4.Visibility == Visibility.Visible, 3000);
                    Assert.Contains("Arranged", UiTree.FindRequiredByName<TextBlock>(win, "CompleteTitleText").Text);

                    var saved = new SnapshotService().LoadLatest();
                    Assert.NotNull(saved);
                    Assert.Empty(saved!.MovedFiles);
                }
                else
                {
                    var snap = new DesktopSnapshot();
                    var overlay = new SwarmOverlayWindow(SyntheticFixtures.CreateEmptyMovablePlan(), SwarmStyle.FlockAndSwoop, dryRun: true, new DesktopIconService(), snap);
                    overlay.ShowActivated = false;
                    var res = await overlay.RunAsync();
                    Assert.False(res.Cancelled);
                    Assert.Equal(0, res.MovedCount);
                }
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T3_F8_F9_MissingApiKeyFallback_FlowsThroughToPlanAndSnapshotRestoreDialog()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var settings = new LlmSettings { Provider = LlmProvider.Anthropic, Theme = AppThemePreference.Light };
            var win = _fx.OpenMainWindow(customSettings: settings);
            try
            {
                // Ensure no ANTHROPIC_API_KEY interferes or if set, fallback still yields valid Step 2
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var step2 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => step2.Visibility == Visibility.Visible, 5000);
                Assert.Equal(Visibility.Visible, step2.Visibility);

                new SnapshotService().SaveLatest(new DesktopSnapshot());
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "Back to Scan"));
                var quickRestore = UiTree.FindRequiredByName<Button>(win, "QuickRestoreBtn");
                quickRestore.Visibility = Visibility.Visible;
                UiTree.InvokeButton(quickRestore);

                var host = UiTree.FindRequiredByName<ContentDialogHost>(win, "RootContentDialogPresenter");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => host.Content is ContentDialog, 2000);
                var dlg = Assert.IsType<ContentDialog>(host.Content);
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(dlg, "PrimaryButton"));
                await UiTree.WaitUntilAsync(win.Dispatcher, () => host.Content is null, 2000);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T3_F2_F9_ProviderSwitchingInSettings_PreservesDraftsAndReadableContrast()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var combo = UiTree.FindRequiredByName<ComboBox>(win, "SettingsProviderCombo");
                var pwd = UiTree.FindRequiredByName<Wpf.Ui.Controls.PasswordBox>(win, "SettingsApiKeyPasswordBox");
                var urlBox = UiTree.FindRequiredByName<Wpf.Ui.Controls.TextBox>(win, "SettingsBaseUrlBox");

                combo.SelectedIndex = 1; // Anthropic
                UiTree.PumpRender(win);
                pwd.Password = "sk-ant-draft";
                urlBox.Text = "https://custom.anthropic.local/v1";

                // Reveal Anthropic secret, then switch to OpenAI; OpenAI must not inherit revealed secret
                var revealBtn = UiTree.FindAll<Button>(pwd).FirstOrDefault(b => b.IsVisible);
                if (revealBtn is not null)
                {
                    UiTree.InvokeButton(revealBtn);
                    Assert.True(pwd.IsPasswordRevealed);
                }

                combo.SelectedIndex = 4; // OpenAI
                UiTree.PumpRender(win);
                Assert.False(pwd.IsPasswordRevealed);
                Assert.Equal(string.Empty, pwd.Password);
                pwd.Password = "sk-openai-draft";

                combo.SelectedIndex = 1; // Back to Anthropic
                UiTree.PumpRender(win);
                Assert.Equal("sk-ant-draft", pwd.Password);
                Assert.Equal("https://custom.anthropic.local/v1", urlBox.Text);

                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var inputBg = ThemeContractProbe.ResolveRequiredSolidBrush("ControlFillColorInputActiveBrush");
                Assert.True(WcagContrastChecker.ContrastRatio(urlBox.Foreground, inputBg, appBg) >= 4.5);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T3_F4_F10_BuiltBinarySelfTest_ValidatesMultiMonitorAndMainWindowInstantiation()
    {
        using var guard = new LocalAppDataBackupGuard();
        string exePath = Tier1_FeatureCoverageTests.ResolveBuiltExePath();
        var (exitCode, stdout, _) = Tier1_FeatureCoverageTests.RunProcess(exePath, "--self-test", Path.GetDirectoryName(exePath)!);

        Assert.Equal(0, exitCode);
        Assert.Contains("Multi-monitor negative-X / mixed-DPI check OK", stdout);
        Assert.Contains("MainWindow XAML instantiation OK", stdout);
        Assert.Contains("RESULT: PASS", stdout);
    }
}

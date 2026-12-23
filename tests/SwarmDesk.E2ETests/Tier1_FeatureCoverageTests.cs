using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using SwarmDesk.E2ETests.Infrastructure;
using SwarmDesk.Models;
using SwarmDesk.Overlay;
using SwarmDesk.Services;
using SwarmDesk.UI;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using Xunit;
using Button = System.Windows.Controls.Button;
using ListView = System.Windows.Controls.ListView;
using Path = System.IO.Path;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;

namespace SwarmDesk.E2ETests;

[Collection("WpfSta")]
public sealed class Tier1_FeatureCoverageTests
{
    private readonly WpfAppFixture _fx;

    public Tier1_FeatureCoverageTests(WpfAppFixture fx)
    {
        _fx = fx;
    }

    // =========================================================================
    // F1: Light & Dark Theme Architecture + OS Sync (T1_F1_01..05)
    // =========================================================================

    [Fact]
    public void T1_F1_01_ThemeServiceAndPreferenceContract_ExistAndResolveSystemTheme()
    {
        _fx.RunOnSta(() =>
        {
            var prefType = ThemeContractProbe.GetAppThemePreferenceType();
            Assert.NotNull(prefType);
            Assert.True(prefType!.IsEnum);
            Assert.Equal(new[] { "System", "Light", "Dark" }, Enum.GetNames(prefType));

            var svcType = ThemeContractProbe.GetThemeServiceType();
            Assert.NotNull(svcType);

            bool sysDark = ThemeContractProbe.IsSystemDarkTheme();
            ThemeContractProbe.ApplyTheme("System");
            Assert.Equal("System", ThemeContractProbe.GetPreferenceName());
            Assert.Equal(sysDark, ThemeContractProbe.GetIsDark());
        });
    }

    [Fact]
    public void T1_F1_02_All34SemanticBrushKeys_ResolveInLightTheme()
    {
        _fx.RunOnSta(() =>
        {
            ThemeContractProbe.ApplyTheme("Light");
            Assert.False(ThemeContractProbe.GetIsDark());

            foreach (string key in ThemeContractProbe.AllSemanticKeys)
            {
                var brush = ThemeContractProbe.ResolveRequiredSolidBrush(key);
                Assert.NotNull(brush);
            }
        });
    }

    [Fact]
    public void T1_F1_03_All34SemanticBrushKeys_ResolveInDarkThemeWithDistinctLuminance()
    {
        _fx.RunOnSta(() =>
        {
            ThemeContractProbe.ApplyTheme("Light");
            var lightBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
            var lightText = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorPrimaryBrush").Color;

            ThemeContractProbe.ApplyTheme("Dark");
            Assert.True(ThemeContractProbe.GetIsDark());

            foreach (string key in ThemeContractProbe.AllSemanticKeys)
            {
                var brush = ThemeContractProbe.ResolveRequiredSolidBrush(key);
                Assert.NotNull(brush);
            }

            var darkBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
            var darkText = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorPrimaryBrush").Color;

            Assert.True(WcagContrastChecker.RelativeLuminance(lightBg) > 0.7, "Light ApplicationBackgroundBrush should be bright.");
            Assert.True(WcagContrastChecker.RelativeLuminance(darkBg) < 0.1, "Dark ApplicationBackgroundBrush should be dark.");
            Assert.True(WcagContrastChecker.RelativeLuminance(lightText) < 0.1, "Light TextFillColorPrimaryBrush should be dark.");
            Assert.True(WcagContrastChecker.RelativeLuminance(darkText) > 0.8, "Dark TextFillColorPrimaryBrush should be bright.");
        });
    }

    [Fact]
    public void T1_F1_04_ApplyTheme_FiresThemeChangedAndSwapsMergedDictionaries()
    {
        _fx.RunOnSta(() =>
        {
            ThemeContractProbe.ApplyTheme("Light");
            var svc = ThemeContractProbe.GetThemeServiceInstance();
            var evt = ThemeContractProbe.GetThemeChangedEvent();

            int count = 0;
            EventHandler handler = (_, _) => count++;
            evt.AddEventHandler(svc, handler);

            try
            {
                ThemeContractProbe.ApplyTheme("Dark");
                Assert.Equal(1, count);
                Assert.True(ThemeContractProbe.GetIsDark());
                Assert.Equal(ApplicationTheme.Dark, ApplicationThemeManager.GetAppTheme());
#pragma warning disable WPF0001
                Assert.Equal(ThemeMode.None, Application.Current.ThemeMode);
#pragma warning restore WPF0001
                Assert.Contains(Application.Current.Resources.MergedDictionaries,
                    d => d is ThemesDictionary ||
                         d.Source?.OriginalString?.EndsWith("Theme/Dark.xaml", StringComparison.OrdinalIgnoreCase) == true);

                ThemeContractProbe.ApplyTheme("Light");
                Assert.Equal(2, count);
                Assert.False(ThemeContractProbe.GetIsDark());
                Assert.Equal(ApplicationTheme.Light, ApplicationThemeManager.GetAppTheme());
#pragma warning disable WPF0001
                Assert.Equal(ThemeMode.None, Application.Current.ThemeMode);
#pragma warning restore WPF0001
                Assert.Contains(Application.Current.Resources.MergedDictionaries,
                    d => d is ThemesDictionary ||
                         d.Source?.OriginalString?.EndsWith("Theme/Light.xaml", StringComparison.OrdinalIgnoreCase) == true);
            }
            finally
            {
                evt.RemoveEventHandler(svc, handler);
            }
        });
    }

    [Fact]
    public void T1_F1_05_ApplyWindowChrome_SucceedsOnActiveHwndInBothThemes()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                Assert.IsAssignableFrom<FluentWindow>(win);
                ThemeContractProbe.ApplyWindowChrome(win);
                ThemeContractProbe.ApplyTheme("Dark");
                ThemeContractProbe.ApplyWindowChrome(win);
                Assert.True(ThemeContractProbe.GetIsDark());
            }
            finally
            {
                win.Close();
            }
        });
    }

    // =========================================================================
    // F2: WPF-UI Fluent Control Library & Design System (T1_F2_01..05)
    // =========================================================================

    [Fact]
    public void T1_F2_01_RequiredPowerToysControlStyles_ExistInApplicationResources()
    {
        _fx.RunOnSta(() =>
        {
            Type[] controlTypes =
            {
                typeof(FluentWindow),
                typeof(TitleBar),
                typeof(CardControl),
                typeof(CardExpander),
                typeof(InfoBar),
                typeof(ContentDialog),
                typeof(ProgressRing),
                typeof(ToggleSwitch),
                typeof(Wpf.Ui.Controls.PasswordBox),
                typeof(Wpf.Ui.Controls.TextBox),
                typeof(Wpf.Ui.Controls.Button)
            };

            foreach (Type t in controlTypes)
            {
                var style = Application.Current.TryFindResource(t) as Style;
                Assert.True(style is not null, $"Missing WPF-UI Style resource for '{t.FullName}'.");
            }
        });
    }

    [Fact]
    public void T1_F2_02_PrimaryShellSurfacesAndControls_UpdateDynamicallyOnLightDarkSwitch()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark);
            try
            {
                var navText = UiTree.FindRequiredByName<TextBlock>(win, "NavText1");
                var darkFg = ((SolidColorBrush)navText.Foreground).Color;
                var darkBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush", win).Color;

                ThemeContractProbe.ApplyTheme("Light");
                UiTree.PumpRender(win);

                var lightFg = ((SolidColorBrush)navText.Foreground).Color;
                var lightBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush", win).Color;

                Assert.NotEqual(darkFg, lightFg);
                Assert.NotEqual(darkBg, lightBg);
                Assert.True(WcagContrastChecker.RelativeLuminance(lightBg) > 0.7);
                Assert.True(WcagContrastChecker.RelativeLuminance(lightFg) < 0.2);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F2_03_WcagAaContrast_PassesInLightTheme()
    {
        _fx.RunOnSta(() =>
        {
            ThemeContractProbe.ApplyTheme("Light");
            var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
            var cardBg = ThemeContractProbe.ResolveRequiredSolidBrush("CardBackgroundFillColorDefaultBrush");
            var textPrimary = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorPrimaryBrush");
            var textSecondary = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorSecondaryBrush");
            var textTertiary = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorTertiaryBrush");
            var accent = ThemeContractProbe.ResolveRequiredSolidBrush("AccentFillColorDefaultBrush");
            var onAccent = ThemeContractProbe.ResolveRequiredSolidBrush("TextOnAccentFillColorPrimaryBrush");

            Assert.True(WcagContrastChecker.ContrastRatio(textPrimary, cardBg, appBg) >= 4.5);
            Assert.True(WcagContrastChecker.ContrastRatio(textSecondary, cardBg, appBg) >= 4.5);
            Assert.True(WcagContrastChecker.ContrastRatio(textTertiary, cardBg, appBg) >= 3.0);
            Assert.True(WcagContrastChecker.ContrastRatio(onAccent, accent, appBg) >= 4.5);
        });
    }

    [Fact]
    public void T1_F2_04_WcagAaContrast_PassesInDarkTheme()
    {
        _fx.RunOnSta(() =>
        {
            ThemeContractProbe.ApplyTheme("Dark");
            var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
            var cardBg = ThemeContractProbe.ResolveRequiredSolidBrush("CardBackgroundFillColorDefaultBrush");
            var textPrimary = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorPrimaryBrush");
            var textSecondary = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorSecondaryBrush");
            var textTertiary = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorTertiaryBrush");
            var accent = ThemeContractProbe.ResolveRequiredSolidBrush("AccentFillColorDefaultBrush");
            var onAccent = ThemeContractProbe.ResolveRequiredSolidBrush("TextOnAccentFillColorPrimaryBrush");

            Assert.True(WcagContrastChecker.ContrastRatio(textPrimary, cardBg, appBg) >= 4.5);
            Assert.True(WcagContrastChecker.ContrastRatio(textSecondary, cardBg, appBg) >= 4.5);
            Assert.True(WcagContrastChecker.ContrastRatio(textTertiary, cardBg, appBg) >= 3.0);
            Assert.True(WcagContrastChecker.ContrastRatio(onAccent, accent, appBg) >= 4.5);
        });
    }

    [Fact]
    public void T1_F2_05_StatusBadgeContrast_PassesInBothLightAndDarkThemes()
    {
        _fx.RunOnSta(() =>
        {
            foreach (string theme in new[] { "Light", "Dark" })
            {
                ThemeContractProbe.ApplyTheme(theme);
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;

                var success = ThemeContractProbe.ResolveRequiredSolidBrush("SystemFillColorSuccessBrush");
                var successSurf = ThemeContractProbe.ResolveRequiredSolidBrush("SystemFillColorSuccessBackgroundBrush");
                var warning = ThemeContractProbe.ResolveRequiredSolidBrush("SystemFillColorCautionBrush");
                var warningSurf = ThemeContractProbe.ResolveRequiredSolidBrush("SystemFillColorCautionBackgroundBrush");
                var danger = ThemeContractProbe.ResolveRequiredSolidBrush("SystemFillColorCriticalBrush");
                var dangerSurf = ThemeContractProbe.ResolveRequiredSolidBrush("SystemFillColorCriticalBackgroundBrush");

                Assert.True(WcagContrastChecker.ContrastRatio(success, successSurf, appBg) >= 4.5, $"{theme} Success contrast failed.");
                Assert.True(WcagContrastChecker.ContrastRatio(warning, warningSurf, appBg) >= 4.5, $"{theme} Warning contrast failed.");
                Assert.True(WcagContrastChecker.ContrastRatio(danger, dangerSurf, appBg) >= 4.5, $"{theme} Danger contrast failed.");
            }
        });
    }

    // =========================================================================
    // F3: Main Window Shell, Navigation, Loading & Dialogs (T1_F3_01..05)
    // =========================================================================

    [Fact]
    public void T1_F3_01_MainWindowParameterlessCtor_InitializesOnStep1()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View").Visibility);
                Assert.Equal(Visibility.Collapsed, UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View").Visibility);
                Assert.Equal(Visibility.Collapsed, UiTree.FindRequiredByName<FrameworkElement>(win, "Step3View").Visibility);
                Assert.Equal(Visibility.Collapsed, UiTree.FindRequiredByName<FrameworkElement>(win, "Step4View").Visibility);
                Assert.Equal(Visibility.Collapsed, UiTree.FindRequiredByName<FrameworkElement>(win, "NavCheck1").Visibility);
                Assert.Equal(Visibility.Collapsed, UiTree.FindRequiredByName<FrameworkElement>(win, "NavCheck2").Visibility);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F3_02_NavButtons_ProgressEnablementAndCheckmarksAcrossSteps1To3()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var nav1 = UiTree.FindRequiredByName<Button>(win, "NavBtn1");
                var nav2 = UiTree.FindRequiredByName<Button>(win, "NavBtn2");
                var nav3 = UiTree.FindRequiredByName<Button>(win, "NavBtn3");
                var nav4 = UiTree.FindRequiredByName<Button>(win, "NavBtn4");

                Assert.True(nav1.IsEnabled);
                Assert.False(nav2.IsEnabled);
                Assert.False(nav3.IsEnabled);
                Assert.False(nav4.IsEnabled);

                var startBtn = UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn");
                if (!startBtn.IsEnabled)
                    throw new Xunit.Sdk.XunitException("Expected StartInterviewBtn to be enabled on desktop with items.");

                UiTree.InvokeButton(startBtn);
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View").Visibility);
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "NavCheck1").Visibility);
                Assert.True(nav2.IsEnabled);

                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step3View").Visibility);
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "NavCheck2").Visibility);
                Assert.True(nav3.IsEnabled);

                UiTree.InvokeButton(nav1);
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View").Visibility);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F3_03_SidebarMonitorAndProviderFooter_PopulatesOnLoad()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var monText = UiTree.FindRequiredByName<TextBlock>(win, "SidebarMonitorsText");
                var provText = UiTree.FindRequiredByName<TextBlock>(win, "ProviderPillText");

                Assert.Contains("display", monText.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Equal("Offline Smart", provText.Text);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T1_F3_04_LoadingOverlay_DisplaysProgressAndButtonsDuringAsyncLlmCall()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            using var slowServer = new SyntheticFixtures.StallingLoopbackServer();
            var slowSettings = new LlmSettings
            {
                Provider = LlmProvider.OpenAICompatible,
                Theme = AppThemePreference.Dark
            };
            slowSettings.SetBaseUrl(LlmProvider.OpenAICompatible, slowServer.BaseUrl);

            var win = _fx.OpenMainWindow(customSettings: slowSettings);
            try
            {
                var startBtn = UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn");
                UiTree.InvokeButton(startBtn);

                var overlay = UiTree.FindRequiredByName<FrameworkElement>(win, "LoadingOverlay");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => overlay.Visibility == Visibility.Visible, 1000);
                Assert.Equal(Visibility.Visible, overlay.Visibility);

                var ring = UiTree.FindRequiredByName<ProgressRing>(win, "LoadingProgressRing");
                Assert.True(ring.IsIndeterminate);

                var title = UiTree.FindRequiredByName<TextBlock>(win, "LoadingTitleText");
                var provider = UiTree.FindRequiredByName<TextBlock>(win, "LoadingProviderText");
                Assert.False(string.IsNullOrWhiteSpace(title.Text));
                Assert.Contains("Local LLM", provider.Text);

                var cancelBtn = UiTree.FindRequiredButtonByText(overlay, "Cancel");
                var offlineBtn = UiTree.FindRequiredButtonByText(overlay, "Use Instant Offline");
                Assert.True(cancelBtn.IsVisible);
                Assert.True(offlineBtn.IsVisible);

                UiTree.InvokeButton(cancelBtn);
                await UiTree.WaitUntilAsync(win.Dispatcher, () => overlay.Visibility == Visibility.Collapsed, 2000);
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T1_F3_05_FluentContentDialog_RendersMissingSnapshotNoticeWithoutWin32MessageBox()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            if (File.Exists(guard.LatestSnapshotPath))
                File.Delete(guard.LatestSnapshotPath);

            var win = _fx.OpenMainWindow();
            try
            {
                var host = UiTree.FindRequiredByName<ContentDialogHost>(win, "RootContentDialogPresenter");
                Assert.Null(host.Content);

                var dialogTask = win.ShowFluentDialogAsync("SwarmDesk", "No saved desktop snapshot found yet.", "OK");
                UiTree.PumpRender(win);

                var dlg = Assert.IsType<ContentDialog>(host.Content);
                Assert.Equal("SwarmDesk", dlg.Title);
                var msgBlock = Assert.IsType<TextBlock>(dlg.Content);
                Assert.Contains("snapshot", msgBlock.Text, StringComparison.OrdinalIgnoreCase);

                var okBtn = UiTree.FindRequiredByName<Button>(dlg, "PrimaryButton");
                UiTree.InvokeButton(okBtn);
                await UiTree.WaitUntilAsync(win.Dispatcher, () => dialogTask.IsCompleted, 2000);
                Assert.True(dialogTask.IsCompleted);
                Assert.True(dialogTask.Result);
                Assert.Null(host.Content);
            }
            finally
            {
                win.Close();
            }
        });
    }

    // =========================================================================
    // F4: Live Swarm Overlay HUD & Multi-Monitor High-DPI (T1_F4_01..05)
    // =========================================================================

    [Fact]
    public void T1_F4_01_MonitorService_ReturnsOrderedMonitorsAndVirtualBounds()
    {
        var svc = new MonitorService();
        var monitors = svc.GetMonitors();
        Assert.NotEmpty(monitors);
        Assert.Equal(1, monitors[0].Index);
        Assert.True(monitors[0].IsPrimary);

        var primary = MonitorService.GetPrimary(monitors);
        Assert.Equal(1, primary.Index);

        var vBounds = MonitorService.GetVirtualBoundsPx(monitors);
        Assert.True(vBounds.Width >= primary.BoundsPx.Width);
        Assert.True(vBounds.Height >= primary.BoundsPx.Height);
    }

    [Fact]
    public void T1_F4_02_SwarmOverlayWindow_DryRun_ResolvesHudElementsAndClosesCleanly()
    {
        _fx.RunOnSta(() =>
        {
            var plan = SyntheticFixtures.CreateEmptyMovablePlan();
            var snap = new DesktopSnapshot();
            var overlay = new SwarmOverlayWindow(plan, SwarmStyle.FlockAndSwoop, dryRun: true, new DesktopIconService(), snap);

            bool sawHud = false;
            overlay.Closing += (_, _) =>
            {
                var canvas = UiTree.TryFindByName<FrameworkElement>(overlay, "Canvas");
                var hudLayer = UiTree.TryFindByName<FrameworkElement>(overlay, "HudLayer");
                var hudPill = UiTree.TryFindByName<Border>(overlay, "HudPill");
                var statusText = UiTree.TryFindByName<TextBlock>(overlay, "StatusText");
                sawHud = canvas is not null && hudLayer is not null && hudPill is not null && statusText is not null;
            };

            overlay.ShowActivated = false;
            overlay.Show();
            UiTree.PumpDispatcher(overlay.Dispatcher);
            Assert.True(sawHud);
        });
    }

    [Fact]
    public void T1_F4_03_HudPill_UsesThemeTokensAndPassesContrastInLightAndDark()
    {
        _fx.RunOnSta(() =>
        {
            foreach (string theme in new[] { "Light", "Dark" })
            {
                ThemeContractProbe.ApplyTheme(theme);
                var backing = theme == "Light" ? Colors.White : Colors.Black;
                var hudBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush");
                var hudText = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorPrimaryBrush");
                var hudBorder = ThemeContractProbe.ResolveRequiredSolidBrush("CardStrokeColorDefaultBrush");
                var hudAccent = ThemeContractProbe.ResolveRequiredSolidBrush("SystemAccentColorPrimaryBrush");

                Assert.NotNull(hudBorder);
                Assert.NotNull(hudAccent);
                double ratio = WcagContrastChecker.ContrastRatio(hudText, hudBg, backing);
                Assert.True(ratio >= 4.5, $"{theme} HUD contrast {ratio:F2} < 4.5");
            }
        });
    }

    [Fact]
    public void T1_F4_04_HudPill_PositionsAt20DipTopOffsetAndHorizontallyCentered()
    {
        _fx.RunOnSta(() =>
        {
            var plan = SyntheticFixtures.CreateEmptyMovablePlan();
            var overlay = new SwarmOverlayWindow(plan, SwarmStyle.FlockAndSwoop, dryRun: true, new DesktopIconService(), new DesktopSnapshot());

            double topOffset = -1;
            double centerDelta = double.MaxValue;
            overlay.Closing += (_, _) =>
            {
                overlay.UpdateLayout();
                var hudLayer = UiTree.FindRequiredByName<Canvas>(overlay, "HudLayer");
                var hudPill = UiTree.FindRequiredByName<Border>(overlay, "HudPill");
                var hudContainer = hudPill.Parent as FrameworkElement;
                Assert.NotNull(hudContainer);

                var pillBounds = LayoutGeometryVerifier.GetBoundsRelativeTo(hudPill, hudContainer!);
                double expectedCenter = hudContainer!.ActualWidth / 2.0;
                double actualCenter = pillBounds.Left + pillBounds.Width / 2.0;
                centerDelta = Math.Abs(expectedCenter - actualCenter);
                topOffset = pillBounds.Top;
            };

            overlay.ShowActivated = false;
            overlay.Show();
            UiTree.PumpDispatcher(overlay.Dispatcher);

            Assert.InRange(topOffset, 18.0, 26.0);
            Assert.True(centerDelta <= 2.0, $"HudPill off-center by {centerDelta:F2} DIP.");
        });
    }

    [Fact]
    public void T1_F4_05_SyntheticDual200DpiNegativeX_VirtualBoundsAndMonitorLookupPass()
    {
        var monitors = SyntheticFixtures.CreateDual200DpiNegativeXMonitors();
        var vBounds = MonitorService.GetVirtualBoundsPx(monitors);

        Assert.Equal(-3840, vBounds.Left);
        Assert.Equal(0, vBounds.Top);
        Assert.Equal(3456, vBounds.Right);
        Assert.Equal(3100, vBounds.Bottom);

        var leftMon = MonitorService.FindMonitorForPoint(monitors, -2000, 1500);
        Assert.Equal(2, leftMon.Index);
        Assert.Equal(200, leftMon.ScalePercent);

        var rightMon = MonitorService.FindMonitorForPoint(monitors, 1000, 1000);
        Assert.Equal(1, rightMon.Index);
        Assert.True(rightMon.IsPrimary);
    }

    // =========================================================================
    // F5: Desktop Scan View (Step1View) (T1_F5_01..05)
    // =========================================================================

    [Fact]
    public void T1_F5_01_DesktopScanner_Classify_HandlesAll9ItemCategories()
    {
        Assert.Equal(ItemCategory.Folder, DesktopScanner.Classify("Work", "", isFolder: true, isSystem: false));
        Assert.Equal(ItemCategory.Shortcut, DesktopScanner.Classify("Code.lnk", ".lnk", isFolder: false, isSystem: false));
        Assert.Equal(ItemCategory.Document, DesktopScanner.Classify("Plan.pdf", ".pdf", isFolder: false, isSystem: false));
        Assert.Equal(ItemCategory.Image, DesktopScanner.Classify("Pic.png", ".png", isFolder: false, isSystem: false));
        Assert.Equal(ItemCategory.Media, DesktopScanner.Classify("Clip.mp4", ".mp4", isFolder: false, isSystem: false));
        Assert.Equal(ItemCategory.Code, DesktopScanner.Classify("App.cs", ".cs", isFolder: false, isSystem: false));
        Assert.Equal(ItemCategory.Archive, DesktopScanner.Classify("Dist.zip", ".zip", isFolder: false, isSystem: false));
        Assert.Equal(ItemCategory.SystemIcon, DesktopScanner.Classify("Recycle Bin", "", isFolder: false, isSystem: true));
        Assert.Equal(ItemCategory.Other, DesktopScanner.Classify("raw.dat", ".dat", isFolder: false, isSystem: false));
    }

    [Fact]
    public void T1_F5_02_MonitorsStripPanel_RendersThemedMonitorCardsMatchingVirtualBounds()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                var strip = UiTree.FindRequiredByName<WrapPanel>(win, "MonitorsStripPanel");
                var vText = UiTree.FindRequiredByName<TextBlock>(win, "VirtualDesktopBoundsText");
                Assert.NotEmpty(strip.Children);
                Assert.Contains("Virtual desktop:", vText.Text);

                // Monitor cards must adapt to Light theme (bright card, dark primary text)
                var card = strip.Children.OfType<Border>().First();
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var cardBg = WcagContrastChecker.ResolveEffectiveColor(card.Background, appBg);
                Assert.True(WcagContrastChecker.RelativeLuminance(cardBg) > 0.6,
                    $"Monitor card in Light theme must not retain hardcoded dark background ({cardBg}).");

                var titleTb = UiTree.FindAll<TextBlock>(card).First();
                var ratio = WcagContrastChecker.ContrastRatio(titleTb.Foreground, card.Background, appBg);
                Assert.True(ratio >= 4.5, $"Monitor card text contrast in Light theme too low ({ratio:F2}).");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F5_03_CategoryChipsPanel_DisplaysThemedCategoryCountChips()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                var chips = UiTree.FindRequiredByName<WrapPanel>(win, "CategoryChipsPanel");
                Assert.NotEmpty(chips.Children);

                // Category chips must adapt to Light theme with >= 4.5:1 contrast
                var chip = chips.Children.OfType<Border>().First();
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var chipBg = WcagContrastChecker.ResolveEffectiveColor(chip.Background, appBg);
                Assert.True(WcagContrastChecker.RelativeLuminance(chipBg) > 0.6,
                    $"Category chip in Light theme must not retain hardcoded dark background ({chipBg}).");

                var tb = UiTree.FindAll<TextBlock>(chip).First();
                Assert.Contains(":", tb.Text);
                var ratio = WcagContrastChecker.ContrastRatio(tb.Foreground, chip.Background, appBg);
                Assert.True(ratio >= 4.5, $"Category chip contrast in Light theme too low ({ratio:F2}).");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F5_04_ScannedItemsList_BindsScannedItemsWithMetadata()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var list = UiTree.FindRequiredByName<ListView>(win, "ScannedItemsList");
                var items = list.ItemsSource?.Cast<DesktopItem>().ToList();
                Assert.NotNull(items);
                Assert.NotEmpty(items!);
                Assert.All(items!, item =>
                {
                    Assert.False(string.IsNullOrWhiteSpace(item.DisplayName));
                    Assert.False(string.IsNullOrWhiteSpace(item.MonitorLabel));
                });
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F5_05_RescanButton_RefreshesSubtitleAndStartInterviewState()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var subtitle = UiTree.FindRequiredByName<TextBlock>(win, "ScanSubtitleText");
                subtitle.Text = "stale";
                var rescanBtn = UiTree.FindRequiredButtonByText(win, "Rescan");
                UiTree.InvokeButton(rescanBtn);

                Assert.StartsWith("Found ", subtitle.Text);
                Assert.True(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn").IsEnabled);
            }
            finally
            {
                win.Close();
            }
        });
    }

    // =========================================================================
    // F6: Organization Interview View (Step2View) (T1_F6_01..05)
    // =========================================================================

    [Fact]
    public void T1_F6_01_StartInterview_TransitionsToStep2WithThemedSettingsCards()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var step2 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View");
                Assert.Equal(Visibility.Visible, step2.Visibility);

                var panel = UiTree.FindRequiredByName<StackPanel>(win, "QuestionsPanel");
                Assert.InRange(panel.Children.Count, 3, 5);

                // Interview question cards must use Light theme surfaces/text
                var firstCard = panel.Children.OfType<Border>().First();
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var cardBg = WcagContrastChecker.ResolveEffectiveColor(firstCard.Background, appBg);
                Assert.True(WcagContrastChecker.RelativeLuminance(cardBg) > 0.7,
                    $"Interview card in Light theme must not have hardcoded dark background ({cardBg}).");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F6_02_SingleSelectOptionPills_EnforceMutualExclusionAndUseThemeStyle()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var panel = UiTree.FindRequiredByName<StackPanel>(win, "QuestionsPanel");
                var firstCard = panel.Children.OfType<Border>().First();
                var radios = UiTree.FindAll<RadioButton>(firstCard);
                Assert.True(radios.Count >= 2);
                Assert.True(radios[0].IsChecked == true);

                UiTree.ClickToggle(radios[1]);
                Assert.False(radios[0].IsChecked == true);
                Assert.True(radios[1].IsChecked == true);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F6_03_MultiSelectOptionPills_ToggleIndependently()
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
                Assert.True(cards.Count >= 3);

                var multiChecks = UiTree.FindAll<CheckBox>(cards[2]);
                Assert.True(multiChecks.Count >= 2);
                bool initialSecond = multiChecks[1].IsChecked == true;

                UiTree.ClickToggle(multiChecks[0]);
                Assert.False(multiChecks[0].IsChecked == true);
                Assert.Equal(initialSecond, multiChecks[1].IsChecked == true);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F6_04_TextQuestionBox_AcceptsCustomInstructionsAndPreservesAcrossBackForward()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var panel = UiTree.FindRequiredByName<StackPanel>(win, "QuestionsPanel");
                var box = UiTree.FindAll<Wpf.Ui.Controls.TextBox>(panel).FirstOrDefault();
                Assert.NotNull(box);

                box!.Text = "keep README.txt on desktop";
                UiTree.PumpRender(win);

                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step3View").Visibility);

                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "Back to Interview"));
                Assert.Equal("keep README.txt on desktop", box.Text);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F6_05_BackToScan_ReturnsToStep1PreservingScannedInventory()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                int initialCount = UiTree.FindRequiredByName<ListView>(win, "ScannedItemsList").Items.Count;
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "Back to Scan"));

                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View").Visibility);
                Assert.Equal(initialCount, UiTree.FindRequiredByName<ListView>(win, "ScannedItemsList").Items.Count);
            }
            finally
            {
                win.Close();
            }
        });
    }

    // =========================================================================
    // F7: Layout Preview View (Step3View) & Mini-Map (T1_F7_01..05)
    // =========================================================================

    [Fact]
    public void T1_F7_01_GeneratePlan_PopulatesStep3DetailsWithLegibleThemeContrast()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));

                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step3View").Visibility);
                var title = UiTree.FindRequiredByName<TextBlock>(win, "PlanTitleText");
                var counts = UiTree.FindRequiredByName<TextBlock>(win, "PlanCountsText");
                var details = UiTree.FindRequiredByName<StackPanel>(win, "PlanDetailsPanel");

                Assert.Contains("Layout Preview", title.Text);
                Assert.Contains("New Folders", counts.Text);
                Assert.NotEmpty(details.Children);

                // PlanDetailsPanel rows must be readable in Light theme (>= 4.5:1)
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var cardBg = ThemeContractProbe.ResolveRequiredSolidBrush("CardBackgroundFillColorDefaultBrush");
                var rowTextBlocks = UiTree.FindAll<TextBlock>(details).Where(t => t.FontSize >= 12.0).ToList();
                Assert.NotEmpty(rowTextBlocks);
                foreach (var tb in rowTextBlocks.Take(5))
                {
                    double ratio = WcagContrastChecker.ContrastRatio(tb.Foreground, cardBg, appBg);
                    Assert.True(ratio >= 4.5, $"PlanDetailsPanel row '{tb.Text}' contrast {ratio:F2} < 4.5 in Light theme.");
                }
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F7_02_MiniMapCanvas_DrawsMonitorFramesWorkAreasAndShapes()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                UiTree.PumpRender(win);

                var canvas = UiTree.FindRequiredByName<Canvas>(win, "MiniMapCanvas");
                Assert.NotEmpty(canvas.Children);

                var frames = canvas.Children.OfType<Border>().ToList();
                Assert.NotEmpty(frames);

                // MiniMap monitor frames adapt to Light theme
                var miniSurface = ThemeContractProbe.ResolveRequiredSolidBrush("ControlAltFillColorSecondaryBrush").Color;
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var effectiveSurface = WcagContrastChecker.CompositeOver(miniSurface, appBg);
                var frameBg = WcagContrastChecker.ResolveEffectiveColor(frames[0].Background, effectiveSurface);
                Assert.True(WcagContrastChecker.RelativeLuminance(frameBg) > 0.7,
                    $"MiniMap monitor frame in Light theme must use light fill ({frameBg}).");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F7_03_MonitorTargetCombo_ContainsValidModesAndReSolves()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));

                var combo = UiTree.FindRequiredByName<ComboBox>(win, "MonitorTargetCombo");
                Assert.NotEmpty(combo.Items);
                Assert.NotNull(combo.SelectedItem);

                if (combo.Items.Count > 1)
                {
                    combo.SelectedIndex = 1;
                    UiTree.PumpRender(win);
                    Assert.NotEmpty(UiTree.FindRequiredByName<Canvas>(win, "MiniMapCanvas").Children);
                }
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F7_04_DryRunCheckBox_TogglesMiniMapTrajectories()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                UiTree.PumpRender(win);

                var cb = UiTree.FindRequiredByName<ToggleSwitch>(win, "DryRunToggleSwitch");
                var canvas = UiTree.FindRequiredByName<Canvas>(win, "MiniMapCanvas");
                int beforeDots = canvas.Children.OfType<Ellipse>().Count();

                cb.IsChecked = true;
                UiTree.PumpRender(win);
                int afterDots = canvas.Children.OfType<Ellipse>().Count();

                Assert.True(afterDots >= beforeDots);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F7_05_ChoreographyCombo_ExposesAllFiveSwarmStyles()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));

                var combo = UiTree.FindRequiredByName<ComboBox>(win, "ChoreographyCombo");
                var tags = combo.Items.OfType<ComboBoxItem>().Select(i => i.Tag?.ToString()).ToArray();
                Assert.Equal(
                    new[] { "FlockAndSwoop", "OrchestraWave", "VortexSpiral", "ConstellationGrid", "MagneticCascade" },
                    tags);
            }
            finally
            {
                win.Close();
            }
        });
    }

    // =========================================================================
    // F8: Swarm Results View (Step4View) & Restore Flow (T1_F8_01..05)
    // =========================================================================

    [Fact]
    public async Task T1_F8_01_DryRunSwarmFlow_CompletesAndRendersStep4Summary()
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

                // Safety: only invoke ReleaseSwarmBtn when SysListView32 == 0x0 (isolated test desktop)
                if (new DesktopIconService().FindDesktopListView() == IntPtr.Zero)
                {
                    UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "ReleaseSwarmBtn"));
                    var step4 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step4View");
                    await UiTree.WaitUntilAsync(win.Dispatcher, () => step4.Visibility == Visibility.Visible, 3000);
                    Assert.Equal(Visibility.Visible, step4.Visibility);
                    Assert.False(string.IsNullOrWhiteSpace(UiTree.FindRequiredByName<TextBlock>(win, "CompleteTitleText").Text));
                    Assert.False(string.IsNullOrWhiteSpace(UiTree.FindRequiredByName<TextBlock>(win, "CompleteSummaryText").Text));
                }
                else
                {
                    // On live interactive desktop, verify SwarmOverlayWindow safely with empty plan
                    var overlay = new SwarmOverlayWindow(SyntheticFixtures.CreateEmptyMovablePlan(), SwarmStyle.FlockAndSwoop, dryRun: true, new DesktopIconService(), new DesktopSnapshot());
                    overlay.ShowActivated = false;
                    var res = await overlay.RunAsync();
                    Assert.False(res.Cancelled);
                }
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F8_02_SnapshotService_CreateSaveAndLoad_PreservesPositions()
    {
        using var guard = new LocalAppDataBackupGuard();
        var items = SyntheticFixtures.CreateAllCategoryItems();
        var svc = new SnapshotService();
        var snap = svc.CreateFromItems(items);
        svc.SaveLatest(snap);

        Assert.True(svc.HasLatestSnapshot());
        var loaded = svc.LoadLatest();
        Assert.NotNull(loaded);
        Assert.Equal(items.Count, loaded!.OriginalPositions.Count);
        Assert.Equal(items[3].X, loaded.OriginalPositions[3].X);
        Assert.Equal(items[3].Y, loaded.OriginalPositions[3].Y);
    }

    [Fact]
    public async Task T1_F8_03_SnapshotService_RestoreLatestAsync_RestoresFilesAndCleansEmptyFoldersInSandbox()
    {
        using var guard = new LocalAppDataBackupGuard();
        string sandbox = Path.Combine(WpfAppFixture.FindRepoRoot(), "tests", "SwarmDesk.E2ETests", "TestArtifacts", "Sandbox_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            string docsFolder = Path.Combine(sandbox, "Documents & Notes");
            Directory.CreateDirectory(docsFolder);
            string origFile = Path.Combine(sandbox, "report.pdf");
            string movedFile = Path.Combine(docsFolder, "report.pdf");
            File.WriteAllText(movedFile, "hello swarm");

            var snap = new DesktopSnapshot
            {
                CreatedFolders = new List<string> { docsFolder },
                MovedFiles = new List<SnapshotFileMove>
                {
                    new() { OriginalPath = origFile, DestinationPath = movedFile }
                }
            };

            var svc = new SnapshotService();
            svc.SaveLatest(snap);

            var (filesRestored, _) = await svc.RestoreLatestAsync(new DesktopIconService());
            Assert.Equal(1, filesRestored);
            Assert.True(File.Exists(origFile));
            Assert.Equal("hello swarm", File.ReadAllText(origFile));
            Assert.False(Directory.Exists(docsFolder));
        }
        finally
        {
            if (Directory.Exists(sandbox))
                Directory.Delete(sandbox, recursive: true);
        }
    }

    [Fact]
    public async Task T1_F8_04_QuickRestoreBtn_UsesFluentContentDialogForConfirmationOrFeedback()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            // Save a safe empty snapshot (zero files/folders) so restoring touches zero desktop files
            var svc = new SnapshotService();
            svc.SaveLatest(new DesktopSnapshot());

            var win = _fx.OpenMainWindow();
            try
            {
                var restoreBtn = UiTree.FindRequiredByName<Button>(win, "QuickRestoreBtn");
                Assert.Equal(Visibility.Visible, restoreBtn.Visibility);

                UiTree.InvokeButton(restoreBtn);
                var host = UiTree.FindRequiredByName<ContentDialogHost>(win, "RootContentDialogPresenter");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => host.Content is ContentDialog, 2000);
                var dlg = Assert.IsType<ContentDialog>(host.Content);

                var closeBtn = UiTree.FindRequiredByName<Button>(dlg, "CloseButton");
                Assert.Equal(Visibility.Visible, closeBtn.Visibility);

                UiTree.InvokeButton(closeBtn);
                await UiTree.WaitUntilAsync(win.Dispatcher, () => host.Content is null, 2000);
                Assert.Null(host.Content);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F8_05_OrganizeAgainButton_ReturnsToStep1AndRefreshes()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var step4 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step4View");
                var step1 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View");

                // Verify Organize Again button exists inside Step4View and navigates back to Step1
                var orgBtn = UiTree.FindRequiredButtonByText(step4, "Organize Again");
                step1.Visibility = Visibility.Collapsed;
                step4.Visibility = Visibility.Visible;
                UiTree.InvokeButton(orgBtn);

                Assert.Equal(Visibility.Visible, step1.Visibility);
                Assert.Equal(Visibility.Collapsed, step4.Visibility);
            }
            finally
            {
                win.Close();
            }
        });
    }

    // =========================================================================
    // F9: AI & LLM Settings UI + Theme Selector (T1_F9_01..05)
    // =========================================================================

    [Fact]
    public void T1_F9_01_OpenSettings_ExposesAll8ProvidersAndThemeSelector()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var providerCombo = UiTree.FindRequiredByName<ComboBox>(win, "SettingsProviderCombo");
                Assert.Equal(8, providerCombo.Items.Count);

                var settingsHost = FindSettingsContainer(win);
                Assert.True(HasThemeSelector(settingsHost),
                    "Settings UI must expose an Appearance / Theme selector with System, Light, and Dark options (PROJECT.md F9).");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F9_02_SwitchingThemeInSettings_UpdatesLiveWindowTheme()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var settingsHost = FindSettingsContainer(win);

                Assert.True(TrySelectThemeOption(settingsHost, "Light"),
                    "Settings UI must allow selecting Light theme via its Theme selector.");
                UiTree.PumpRender(win);

                Assert.False(ThemeContractProbe.GetIsDark());
                Assert.Equal("Light", ThemeContractProbe.GetPreferenceName());
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F9_03_ToggleKeyVisibility_SyncsPasswordBoxAndPlainTextBox()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var providerCombo = UiTree.FindRequiredByName<ComboBox>(win, "SettingsProviderCombo");
                providerCombo.SelectedIndex = 1; // Anthropic
                UiTree.PumpRender(win);

                var pwd = UiTree.FindRequiredByName<Wpf.Ui.Controls.PasswordBox>(win, "SettingsApiKeyPasswordBox");
                Assert.True(pwd.RevealButtonEnabled);

                pwd.Password = "sk-ant-test-secret-123";
                UiTree.PumpRender(win);
                Assert.Equal("sk-ant-test-secret-123", pwd.Password);
                Assert.False(pwd.IsPasswordRevealed);

                // Toggle built-in reveal button inside Wpf.Ui.Controls.PasswordBox
                var revealBtn = UiTree.FindAll<Button>(pwd).FirstOrDefault(b => b.IsVisible);
                if (revealBtn is not null)
                {
                    UiTree.InvokeButton(revealBtn);
                    Assert.Equal("sk-ant-test-secret-123", pwd.Password);
                }
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T1_F9_04_SaveSettings_PersistsProviderDpapiKeyAndUpdatesBadge()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var providerCombo = UiTree.FindRequiredByName<ComboBox>(win, "SettingsProviderCombo");
                providerCombo.SelectedIndex = 4; // OpenAI
                UiTree.PumpRender(win);

                UiTree.FindRequiredByName<Wpf.Ui.Controls.PasswordBox>(win, "SettingsApiKeyPasswordBox").Password = "sk-openai-e2e-999";
                var settingsHost = FindSettingsContainer(win);
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(settingsHost, "Save"));

                Assert.Contains("OpenAI", UiTree.FindRequiredByName<TextBlock>(win, "ProviderPillText").Text);

                var reloaded = new SettingsService().Load();
                Assert.Equal(LlmProvider.OpenAI, reloaded.Provider);
                Assert.Equal("sk-openai-e2e-999", reloaded.GetApiKey(LlmProvider.OpenAI));
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T1_F9_05_ScanLocalServersBtn_CompletesAndPopulatesStatus()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var scanBtn = UiTree.FindRequiredByName<Button>(win, "ScanLocalServersBtn");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => scanBtn.IsEnabled, 5000);
                Assert.True(scanBtn.IsEnabled);

                var status = UiTree.FindRequiredByName<TextBlock>(win, "LocalScanStatusText");
                Assert.False(string.IsNullOrWhiteSpace(status.Text));
            }
            finally
            {
                win.Close();
            }
        });
    }

    // =========================================================================
    // F10: E2E Pass & Publish (T1_F10_01..05)
    // =========================================================================

    [Fact]
    public void T1_F10_01_SwarmDeskCsproj_ExcludesTestsFolderFromMainAssembly()
    {
        string repoRoot = WpfAppFixture.FindRepoRoot();
        string csproj = File.ReadAllText(Path.Combine(repoRoot, "SwarmDesk.csproj"));
        Assert.Contains(@"tests\**", csproj, StringComparison.OrdinalIgnoreCase);

        var leakedTypes = typeof(MainWindow).Assembly.GetTypes()
            .Where(t => t.Namespace?.Contains("E2ETests", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();
        Assert.Empty(leakedTypes);
    }

    [Fact]
    public void T1_F10_02_BuiltMainBinary_IsPresentAndHasModernThemeArtifacts()
    {
        string exePath = ResolveBuiltExePath();
        Assert.True(File.Exists(exePath), $"Built SwarmDesk.exe not found at {exePath}");

        string[] resNames = typeof(MainWindow).Assembly.GetManifestResourceNames();
        Assert.Contains(resNames, r => r.Contains("g.resources", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void T1_F10_03_BuiltExeSelfTest_ExitsZeroAndWritesPassLog()
    {
        using var guard = new LocalAppDataBackupGuard();
        string exePath = ResolveBuiltExePath();
        var (exitCode, stdout, _) = RunProcess(exePath, "--self-test", Path.GetDirectoryName(exePath)!);

        Assert.Equal(0, exitCode);
        Assert.Contains("RESULT: PASS", stdout);
        Assert.True(File.Exists(guard.SelfTestLogPath));
        Assert.Contains("RESULT: PASS", File.ReadAllText(guard.SelfTestLogPath));
    }

    [Fact]
    public void T1_F10_04_PublishedExe_ExistsAsSingleFilePeBinary()
    {
        string pubExe = Path.Combine(WpfAppFixture.FindRepoRoot(), "publish", "SwarmDesk.exe");
        Assert.True(File.Exists(pubExe), $"Published executable not found at {pubExe}");
        Assert.True(new FileInfo(pubExe).Length >= 100 * 1024);

        if (Environment.GetEnvironmentVariable("SWARMDESK_VERIFY_PUBLISH") == "1")
        {
            string builtDll = Path.Combine(Path.GetDirectoryName(ResolveBuiltExePath())!, "SwarmDesk.dll");
            Assert.True(File.GetLastWriteTimeUtc(pubExe) >= File.GetLastWriteTimeUtc(builtDll),
                "Published SwarmDesk.exe is older than latest SwarmDesk.dll build.");
        }
    }

    [Fact]
    public void T1_F10_05_DownloadsCopy_IsByteIdenticalToPublishedExe()
    {
        string pubExe = Path.Combine(WpfAppFixture.FindRepoRoot(), "publish", "SwarmDesk.exe");
        string dlExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "SwarmDesk.exe");

        Assert.True(File.Exists(pubExe), $"Missing {pubExe}");
        Assert.True(File.Exists(dlExe), $"Missing {dlExe}");
        Assert.Equal(ComputeSha256(pubExe), ComputeSha256(dlExe));
    }

    // =========================================================================
    // Shared Opaque-Box Helpers
    // =========================================================================

    internal static FrameworkElement FindSettingsContainer(MainWindow win)
    {
        var modal = UiTree.TryFindByName<FrameworkElement>(win, "SettingsModal");
        if (modal is not null && modal.Visibility == Visibility.Visible)
            return modal;

        var view = UiTree.TryFindByName<FrameworkElement>(win, "SettingsView");
        if (view is not null && view.Visibility == Visibility.Visible)
            return view;

        return UiTree.FindRequiredByName<FrameworkElement>(win, "SettingsProviderCombo").Parent as FrameworkElement ?? win;
    }

    internal static bool HasThemeSelector(DependencyObject settingsHost)
    {
        var combos = UiTree.FindAll<ComboBox>(settingsHost)
            .Where(c => c.Name != "SettingsProviderCombo" && c.Name != "SettingsModelCombo");
        foreach (var combo in combos)
        {
            var texts = combo.Items.Cast<object>().Select(i => (i as ContentControl)?.Content?.ToString() ?? i?.ToString() ?? "").ToList();
            if (texts.Any(t => t.Contains("Light", StringComparison.OrdinalIgnoreCase)) &&
                texts.Any(t => t.Contains("Dark", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        var toggles = UiTree.FindAll<ToggleButton>(settingsHost);
        bool hasLight = toggles.Any(b => UiTree.ExtractText(b).Contains("Light", StringComparison.OrdinalIgnoreCase));
        bool hasDark = toggles.Any(b => UiTree.ExtractText(b).Contains("Dark", StringComparison.OrdinalIgnoreCase));
        return hasLight && hasDark;
    }

    internal static bool TrySelectThemeOption(DependencyObject settingsHost, string themeName)
    {
        var combos = UiTree.FindAll<ComboBox>(settingsHost)
            .Where(c => c.Name != "SettingsProviderCombo" && c.Name != "SettingsModelCombo");
        foreach (var combo in combos)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                var item = combo.Items[i];
                string text = (item as ContentControl)?.Content?.ToString() ?? item?.ToString() ?? string.Empty;
                string tag = (item as FrameworkElement)?.Tag?.ToString() ?? string.Empty;
                if (text.Contains(themeName, StringComparison.OrdinalIgnoreCase) ||
                    tag.Equals(themeName, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    UiTree.PumpDispatcher(combo.Dispatcher);
                    return true;
                }
            }
        }

        var toggle = UiTree.FindAll<ToggleButton>(settingsHost)
            .FirstOrDefault(b => UiTree.ExtractText(b).Contains(themeName, StringComparison.OrdinalIgnoreCase));
        if (toggle is not null)
        {
            UiTree.ClickToggle(toggle);
            return true;
        }

        return false;
    }

    internal static string ResolveBuiltExePath()
    {
        string colocated = Path.Combine(AppContext.BaseDirectory, "SwarmDesk.exe");
        if (File.Exists(colocated))
            return colocated;

        string repoRoot = WpfAppFixture.FindRepoRoot();
        string release = Path.Combine(repoRoot, "bin", "Release", "net9.0-windows", "SwarmDesk.exe");
        if (File.Exists(release))
            return release;

        return Path.Combine(repoRoot, "bin", "Debug", "net9.0-windows", "SwarmDesk.exe");
    }

    internal static (int ExitCode, string Stdout, string Stderr) RunProcess(string fileName, string args, string workingDir)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = fileName,
            Arguments = args,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.Environment["SWARMDESK_NO_MSGBOX"] = "1";
        using var proc = System.Diagnostics.Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(30000);
        return (proc.ExitCode, stdout, stderr);
    }

    internal static string ComputeSha256(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }
}

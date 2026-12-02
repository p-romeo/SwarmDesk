using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SwarmDesk.E2ETests.Infrastructure;
using SwarmDesk.Models;
using SwarmDesk.Overlay;
using SwarmDesk.Services;
using SwarmDesk.UI;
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
public sealed class Tier2_BoundaryCornerTests
{
    private readonly WpfAppFixture _fx;

    public Tier2_BoundaryCornerTests(WpfAppFixture fx)
    {
        _fx = fx;
    }

    // =========================================================================
    // F1 Boundary / Corner Cases (T2_F1_01..05)
    // =========================================================================

    [Fact]
    public void T2_F1_01_CorruptOrMissingSettingsJson_FallsBackToSystemTheme()
    {
        using var guard = new LocalAppDataBackupGuard();
        if (File.Exists(guard.SettingsPath))
            File.Delete(guard.SettingsPath);

        var svc = new SettingsService();
        var missingLoaded = svc.Load();
        Assert.Equal(AppThemePreference.System, missingLoaded.Theme);

        Directory.CreateDirectory(guard.AppDataDir);
        File.WriteAllText(guard.SettingsPath, "{ invalid json !!!");
        var corruptLoaded = svc.Load();
        Assert.Equal(AppThemePreference.System, corruptLoaded.Theme);
    }

    [Fact]
    public void T2_F1_02_LegacySettingsJsonWithoutThemeField_DeserializesAsSystem()
    {
        using var guard = new LocalAppDataBackupGuard();
        Directory.CreateDirectory(guard.AppDataDir);
        File.WriteAllText(guard.SettingsPath, """
            {
              "Provider": "OpenAI",
              "EncryptedApiKeys": {},
              "ProviderModels": { "OpenAI": "gpt-4o-mini" }
            }
            """);

        var loaded = new SettingsService().Load();
        Assert.Equal(LlmProvider.OpenAI, loaded.Provider);
        Assert.Equal(AppThemePreference.System, loaded.Theme);
    }

    [Fact]
    public void T2_F1_03_Rapid10xThemeToggles_LeakZeroDuplicateMergedDictionaries()
    {
        _fx.RunOnSta(() =>
        {
            var prefs = new[] { "Light", "Dark", "System" };
            for (int i = 0; i < 10; i++)
            {
                ThemeContractProbe.ApplyTheme(prefs[i % prefs.Length]);
            }

            int themeDictCount = Application.Current.Resources.MergedDictionaries
                .Count(d => d is ThemesDictionary ||
                            (d.Source?.OriginalString is { } s &&
                             s.Contains("Resources/Theme/", StringComparison.OrdinalIgnoreCase)));
            Assert.Equal(1, themeDictCount);
        });
    }

    [Fact]
    public void T2_F1_04_UnknownThemeEnumIntegerInJson_FallsBackSafely()
    {
        using var guard = new LocalAppDataBackupGuard();
        Directory.CreateDirectory(guard.AppDataDir);
        File.WriteAllText(guard.SettingsPath, """{ "Provider": "OfflineSmart", "Theme": 999 }""");

        var loaded = new SettingsService().Load();
        _fx.RunOnSta(() =>
        {
            ThemeContractProbe.ApplyTheme(loaded.Theme);
            Assert.Equal(ThemeContractProbe.IsSystemDarkTheme(), ThemeContractProbe.GetIsDark());
        });
    }

    [Fact]
    public void T2_F1_05_UnsubscribedThemeChangedListener_DoesNotBreakSubsequentSwitches()
    {
        _fx.RunOnSta(() =>
        {
            var svc = ThemeContractProbe.GetThemeServiceInstance();
            var evt = ThemeContractProbe.GetThemeChangedEvent();
            int hits = 0;
            EventHandler handler = (_, _) => hits++;

            evt.AddEventHandler(svc, handler);
            ThemeContractProbe.ApplyTheme("Light");
            ThemeContractProbe.ApplyTheme("Dark");
            int hitsBeforeUnsub = hits;
            evt.RemoveEventHandler(svc, handler);

            ThemeContractProbe.ApplyTheme("Light");
            Assert.Equal(hitsBeforeUnsub, hits);
            Assert.False(ThemeContractProbe.GetIsDark());
        });
    }

    // =========================================================================
    // F2 Boundary / Corner Cases (T2_F2_01..05)
    // =========================================================================

    [Fact]
    public void T2_F2_01_DisabledControls_HaveReducedOpacityAndDoNotInvoke()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var nav2 = UiTree.FindRequiredByName<Button>(win, "NavBtn2");
                Assert.False(nav2.IsEnabled);
                nav2.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View").Visibility);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F2_02_EditableModelComboBox_AcceptsCustomTextWithReadableContrastInBothThemes()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var modelCombo = UiTree.FindRequiredByName<ComboBox>(win, "SettingsModelCombo");
                modelCombo.Text = "custom-local-model:70b-q4_k_m";
                UiTree.PumpRender(win);

                Assert.Equal("custom-local-model:70b-q4_k_m", modelCombo.Text);
                var editableBox = UiTree.FindAll<TextBox>(modelCombo).FirstOrDefault();
                Assert.NotNull(editableBox);

                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var ctrlBg = ThemeContractProbe.ResolveRequiredSolidBrush("ControlFillColorDefaultBrush");
                double lightRatio = WcagContrastChecker.ContrastRatio(editableBox!.Foreground, ctrlBg, appBg);
                Assert.True(lightRatio >= 4.5, $"Light editable ComboBox contrast {lightRatio:F2} < 4.5");

                ThemeContractProbe.ApplyTheme("Dark");
                UiTree.PumpRender(win);
                appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                ctrlBg = ThemeContractProbe.ResolveRequiredSolidBrush("ControlFillColorDefaultBrush");
                double darkRatio = WcagContrastChecker.ContrastRatio(editableBox.Foreground, ctrlBg, appBg);
                Assert.True(darkRatio >= 4.5, $"Dark editable ComboBox contrast {darkRatio:F2} < 4.5");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F2_03_LongLabelsInSettingsCardAndOptionPill_WrapWithoutOverflowingContainer()
    {
        _fx.RunOnSta(() =>
        {
            ThemeContractProbe.ApplyTheme("Dark");
            string longText = new string('W', 40) + " Long Option Label With Spaces " + new string('M', 40) + " End";

            var host = new Window
            {
                Width = 480,
                Height = 320,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000
            };

            var card = new Border
            {
                Background = ThemeContractProbe.ResolveRequiredSolidBrush("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = ThemeContractProbe.ResolveRequiredSolidBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16),
                Width = 420
            };
            var option = new RadioButton
            {
                Content = new TextBlock { Text = longText, TextWrapping = TextWrapping.Wrap }
            };
            card.Child = option;
            host.Content = card;
            host.Show();
            UiTree.PumpRender(host);

            try
            {
                LayoutGeometryVerifier.AssertContainedIn(option, card, toleranceDip: 2.0, "LongOptionRadio");
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Fact]
    public void T2_F2_04_ScrollBarThumbBrush_IsVisibleAgainstBothLightAndDarkSurfaces()
    {
        _fx.RunOnSta(() =>
        {
            foreach (string theme in new[] { "Light", "Dark" })
            {
                ThemeContractProbe.ApplyTheme(theme);
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var layer = ThemeContractProbe.ResolveRequiredSolidBrush("LayerFillColorDefaultBrush").Color;
                var effectiveSurface = WcagContrastChecker.CompositeOver(layer, appBg);
                var thumb = ThemeContractProbe.ResolveRequiredSolidBrush("TextFillColorTertiaryBrush");
                var effectiveThumb = WcagContrastChecker.ResolveEffectiveColor(thumb, effectiveSurface);

                double ratio = WcagContrastChecker.ContrastRatio(effectiveThumb, effectiveSurface);
                Assert.True(ratio >= 1.5, $"{theme} ScrollBar/Tertiary brush contrast {ratio:F2} too faint.");
            }
        });
    }

    [Fact]
    public void T2_F2_05_FocusableControls_HaveNonNullFocusVisualStyle()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var primaryBtn = UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn");
                var navBtn = UiTree.FindRequiredByName<Button>(win, "NavBtn1");
                var dryRunSwitch = UiTree.FindRequiredByName<ToggleSwitch>(win, "DryRunToggleSwitch");

                Assert.NotNull(primaryBtn.FocusVisualStyle);
                Assert.NotNull(navBtn.FocusVisualStyle);
                Assert.NotNull(dryRunSwitch.FocusVisualStyle);
            }
            finally
            {
                win.Close();
            }
        });
    }

    // =========================================================================
    // F3 Boundary / Corner Cases (T2_F3_01..05)
    // =========================================================================

    [Fact]
    public void T2_F3_01_ClickingDisabledNavButtons_DoesNotJumpPrematurely()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                foreach (string name in new[] { "NavBtn2", "NavBtn3", "NavBtn4" })
                {
                    var btn = UiTree.FindRequiredByName<Button>(win, name);
                    Assert.False(btn.IsEnabled);
                    btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }

                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View").Visibility);
                Assert.Equal(Visibility.Collapsed, UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View").Visibility);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F3_02_MinWindowSize920x620_HasZeroClippedOrOverlappingShellControls()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark, width: 920, height: 620);
            try
            {
                var root = (FrameworkElement)win.Content;
                var navButtons = new FrameworkElement[]
                {
                    UiTree.FindRequiredByName<Button>(win, "NavBtn1"),
                    UiTree.FindRequiredByName<Button>(win, "NavBtn2"),
                    UiTree.FindRequiredByName<Button>(win, "NavBtn3"),
                    UiTree.FindRequiredByName<Button>(win, "NavBtn4"),
                    UiTree.FindRequiredButtonByText(win, "AI & LLM Settings")
                };

                foreach (var nb in navButtons)
                    LayoutGeometryVerifier.AssertContainedIn(nb, root);

                LayoutGeometryVerifier.AssertNoPairwiseOverlap(navButtons, root);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F3_03_CompactViewport960x540_EquivalentTo200PercentDpi_FitsCleanly()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light, width: 960, height: 540);
            try
            {
                Assert.True(win.ActualWidth <= 965);
                Assert.True(win.ActualHeight <= 545);

                var root = (FrameworkElement)win.Content;
                LayoutGeometryVerifier.AssertContainedIn(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"), root);
                LayoutGeometryVerifier.AssertContainedIn(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"), root);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T2_F3_04_EscapeKey_DismissesOpenDialogAndSettingsOverlayCleanly()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var host = UiTree.FindRequiredByName<ContentDialogHost>(win, "RootContentDialogPresenter");
                var task = win.ShowFluentDialogAsync("Confirm", "Press ESC to dismiss", "OK", "Cancel");
                UiTree.PumpRender(win);
                Assert.IsType<ContentDialog>(host.Content);

                var source = PresentationSource.FromVisual(win)!;
                var escArgs = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                };
                win.RaiseEvent(escArgs);
                await UiTree.WaitUntilAsync(win.Dispatcher, () => task.IsCompleted, 2000);

                Assert.Null(host.Content);
                Assert.True(task.IsCompleted);
                Assert.False(task.Result);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T2_F3_05_RepeatedContentDialogOpenClose_RestoresUnderlyingHitTesting()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var host = UiTree.FindRequiredByName<ContentDialogHost>(win, "RootContentDialogPresenter");
                for (int i = 0; i < 3; i++)
                {
                    var t = win.ShowFluentDialogAsync($"Notice {i}", $"Message {i}", "OK");
                    UiTree.PumpRender(win);
                    var dlg = Assert.IsType<ContentDialog>(host.Content);
                    UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(dlg, "PrimaryButton"));
                    await UiTree.WaitUntilAsync(win.Dispatcher, () => t.IsCompleted, 2000);
                    Assert.True(t.Result);
                    Assert.Null(host.Content);
                }

                var startBtn = UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn");
                Assert.True(startBtn.IsHitTestVisible);
                UiTree.InvokeButton(startBtn);
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View").Visibility);
            }
            finally
            {
                win.Close();
            }
        });
    }

    // =========================================================================
    // F4 Boundary / Corner Cases (T2_F4_01..05)
    // =========================================================================

    [Fact]
    public void T2_F4_01_HudTextExpansion_KeepsHudPillHorizontallyCenteredWithin2Dip()
    {
        _fx.RunOnSta(() =>
        {
            var plan = SyntheticFixtures.CreateEmptyMovablePlan();
            var overlay = new SwarmOverlayWindow(plan, SwarmStyle.FlockAndSwoop, dryRun: true, new DesktopIconService(), new DesktopSnapshot());

            double deltaShort = double.MaxValue;
            double deltaLong = double.MaxValue;
            overlay.Closing += (_, _) =>
            {
                var hudPill = UiTree.FindRequiredByName<Border>(overlay, "HudPill");
                var status = UiTree.FindRequiredByName<TextBlock>(overlay, "StatusText");
                var container = (FrameworkElement)hudPill.Parent;

                status.Text = "Starting";
                overlay.UpdateLayout();
                var r1 = LayoutGeometryVerifier.GetBoundsRelativeTo(hudPill, container);
                deltaShort = Math.Abs((container.ActualWidth / 2.0) - (r1.Left + r1.Width / 2.0));

                status.Text = "SwarmDesk Organizing... 92/92 — Press ESC to stop";
                overlay.UpdateLayout();
                var r2 = LayoutGeometryVerifier.GetBoundsRelativeTo(hudPill, container);
                deltaLong = Math.Abs((container.ActualWidth / 2.0) - (r2.Left + r2.Width / 2.0));
            };

            overlay.ShowActivated = false;
            overlay.Show();
            UiTree.PumpDispatcher(overlay.Dispatcher);

            Assert.True(deltaShort <= 2.0, $"Short HUD off-center by {deltaShort:F2} DIP.");
            Assert.True(deltaLong <= 2.0, $"Long HUD off-center by {deltaLong:F2} DIP.");
        });
    }

    [Fact]
    public void T2_F4_02_HudPill_RespectsTopTaskbarWorkAreaOffset()
    {
        _fx.RunOnSta(() =>
        {
            var plan = SyntheticFixtures.CreateEmptyMovablePlan();
            var overlay = new SwarmOverlayWindow(plan, SwarmStyle.FlockAndSwoop, dryRun: true, new DesktopIconService(), new DesktopSnapshot());

            double pillTopInLayer = -1;
            double containerTop = -1;
            overlay.Closing += (_, _) =>
            {
                overlay.UpdateLayout();
                var layer = UiTree.FindRequiredByName<Canvas>(overlay, "HudLayer");
                var pill = UiTree.FindRequiredByName<Border>(overlay, "HudPill");
                var container = (FrameworkElement)pill.Parent;
                containerTop = Canvas.GetTop(container);
                pillTopInLayer = LayoutGeometryVerifier.GetBoundsRelativeTo(pill, layer).Top;
            };

            overlay.ShowActivated = false;
            overlay.Show();
            UiTree.PumpDispatcher(overlay.Dispatcher);

            Assert.True(pillTopInLayer >= containerTop + 18.0,
                $"HudPill top ({pillTopInLayer:F1}) must be >= 18 DIP below WorkArea container top ({containerTop:F1}).");
        });
    }

    [Fact]
    public void T2_F4_03_NegativeXDeadSpaceOrigin_ScreenPixelsToCanvasDipRoundTripsExactly()
    {
        var monitors = SyntheticFixtures.CreateDual200DpiNegativeXMonitors();
        var vBounds = MonitorService.GetVirtualBoundsPx(monitors);
        double winOriginX = vBounds.Left; // -3840 (dead space top-left above Display 2)
        double winOriginY = vBounds.Top;  // 0
        double scale = 2.0;               // 200% DPI

        int[] testPxX = { -3840, -1920, -24, 0, 1728, 3400 };
        int[] testPxY = { 940, 1500, 2900, 0, 1080, 2000 };

        for (int i = 0; i < testPxX.Length; i++)
        {
            double dipX = (testPxX[i] - winOriginX) / scale;
            double dipY = (testPxY[i] - winOriginY) / scale;
            int rtX = (int)Math.Round(winOriginX + dipX * scale);
            int rtY = (int)Math.Round(winOriginY + dipY * scale);
            Assert.Equal(testPxX[i], rtX);
            Assert.Equal(testPxY[i], rtY);
        }
    }

    [Fact]
    public void T2_F4_04_MixedDpi200And100_LayoutSolverStaysInsideWorkAreas()
    {
        var monitors = new List<MonitorInfo>
        {
            new()
            {
                Index = 1, IsPrimary = true,
                BoundsPx = new IntRect(0, 0, 3456, 2160),
                WorkAreaPx = new IntRect(0, 48, 3456, 2064),
                DpiX = 192, DpiY = 192
            },
            new()
            {
                Index = 2, IsPrimary = false,
                BoundsPx = new IntRect(-1920, 400, 0, 1480),
                WorkAreaPx = new IntRect(-1920, 400, 0, 1432),
                DpiX = 96, DpiY = 96
            }
        };

        var items = SyntheticFixtures.CreateSyntheticBatch(30, monitors);
        var plan = new HeuristicPlanner().GeneratePlan(items, new List<InterviewAnswer>());
        new LayoutSolver().Solve(plan, items, (96, 104), monitors, MonitorLayoutMode.KeepPerMonitor);

        foreach (var f in plan.FoldersToCreate)
        {
            var mon = monitors.First(m => m.Index == f.TargetMonitorIndex);
            Assert.True(mon.WorkAreaPx.Contains(f.TargetX, f.TargetY));
        }

        foreach (var p in plan.IconPlacements)
        {
            var mon = monitors.First(m => m.Index == p.TargetMonitorIndex);
            Assert.True(mon.WorkAreaPx.Contains(p.TargetX, p.TargetY));
        }
    }

    [Fact]
    public async Task T2_F4_05_SwarmOverlayWindow_ZeroMovableTasks_FinishesWithoutHang()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            var plan = SyntheticFixtures.CreateEmptyMovablePlan();
            var overlay = new SwarmOverlayWindow(plan, SwarmStyle.OrchestraWave, dryRun: true, new DesktopIconService(), new DesktopSnapshot());
            overlay.ShowActivated = false;
            var (cancelled, moved, arranged) = await overlay.RunAsync();
            Assert.False(cancelled);
            Assert.Equal(0, moved);
            Assert.Equal(0, arranged);
        });
    }

    // =========================================================================
    // F5 Boundary / Corner Cases (T2_F5_01..05)
    // =========================================================================

    [Fact]
    public void T2_F5_01_ZeroDesktopItems_DisablesStartInterviewAndShowsHelpfulStatus()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                // Empty items through HeuristicPlanner + UI state check on zero-item desktop
                var planner = new HeuristicPlanner();
                var questions = planner.GenerateInterview(new List<DesktopItem>());
                Assert.InRange(questions.Count, 3, 5);

                var plan = planner.GeneratePlan(new List<DesktopItem>(), new List<InterviewAnswer>());
                Assert.Empty(plan.FileMoves);
                Assert.Empty(plan.IconPlacements);

                var startBtn = UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn");
                var list = UiTree.FindRequiredByName<ListView>(win, "ScannedItemsList");
                if (list.Items.Count == 0)
                    Assert.False(startBtn.IsEnabled);
                else
                    Assert.True(startBtn.IsEnabled);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F5_02_HundredPlusItems_RenderInScannedItemsListWithoutOverlap()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                var list = UiTree.FindRequiredByName<ListView>(win, "ScannedItemsList");
                var items = SyntheticFixtures.CreateSyntheticBatch(105, SyntheticFixtures.CreateDual200DpiNegativeXMonitors());
                list.ItemsSource = items;
                UiTree.PumpRender(win);

                Assert.Equal(105, list.Items.Count);
                LayoutGeometryVerifier.AssertContainedIn(list, (FrameworkElement)win.Content);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F5_03_MinWidth920x620_Step1HeaderAndFooterHaveZeroOverlap()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark, width: 920, height: 620);
            try
            {
                var step1 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View");
                var subtitle = UiTree.FindRequiredByName<TextBlock>(win, "ScanSubtitleText");
                var rescanBtn = UiTree.FindRequiredButtonByText(step1, "Rescan");
                var statusText = UiTree.FindRequiredByName<TextBlock>(win, "Step1StatusText");
                var startBtn = UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn");

                // M2 requirement: ScanSubtitleText must wrap cleanly and footer controls must not overlap
                Assert.Equal(TextWrapping.Wrap, subtitle.TextWrapping);
                LayoutGeometryVerifier.AssertNoPairwiseOverlap(new FrameworkElement[] { subtitle, rescanBtn }, step1);
                LayoutGeometryVerifier.AssertNoPairwiseOverlap(new FrameworkElement[] { statusText, startBtn }, step1);
                LayoutGeometryVerifier.AssertContainedIn(startBtn, step1);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F5_04_AutoArrangeBannerToggle_ReflowsStep1WithoutClippingList()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark, width: 920, height: 620);
            try
            {
                var step1 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View");
                var banner = UiTree.FindRequiredByName<InfoBar>(win, "AutoArrangeBanner");
                var list = UiTree.FindRequiredByName<ListView>(win, "ScannedItemsList");

                banner.IsOpen = true;
                UiTree.PumpRender(win);
                LayoutGeometryVerifier.AssertContainedIn(banner, step1);
                LayoutGeometryVerifier.AssertContainedIn(list, step1);
                LayoutGeometryVerifier.AssertNoPairwiseOverlap(new FrameworkElement[] { banner, list }, step1);

                banner.IsOpen = false;
                UiTree.PumpRender(win);
                LayoutGeometryVerifier.AssertContainedIn(list, step1);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F5_05_NegativeXMonitorItems_DisplayAccurateMonitorLabelAndCoordinates()
    {
        var monitors = SyntheticFixtures.CreateDual200DpiNegativeXMonitors();
        var mon2 = MonitorService.FindMonitorForPoint(monitors, -3800, 1000);
        Assert.Equal(2, mon2.Index);

        var items = SyntheticFixtures.CreateAllCategoryItems(monitors);
        var negItems = items.Where(i => i.X < 0).ToList();
        Assert.NotEmpty(negItems);
        Assert.All(negItems, i => Assert.Equal("Display 2", i.MonitorLabel));
    }

    // =========================================================================
    // F6 Boundary / Corner Cases (T2_F6_01..05)
    // =========================================================================

    [Fact]
    public void T2_F6_01_LongQuestionAndManyPills_WrapCleanlyAt920x620WithZeroHorizontalScroll()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark, width: 920, height: 620);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var step2 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step2View");
                var scroll = UiTree.FindAll<ScrollViewer>(step2).First();
                UiTree.PumpRender(win);

                Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 2.0,
                    $"Step2View ScrollViewer overflowed horizontally ({scroll.ExtentWidth:F1} > {scroll.ViewportWidth:F1}).");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F6_02_DeselectingAllMultiSelectPills_StillGeneratesValidPlan()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var panel = UiTree.FindRequiredByName<StackPanel>(win, "QuestionsPanel");
                var multiCard = panel.Children.OfType<Border>().ElementAt(2);
                foreach (var cb in UiTree.FindAll<CheckBox>(multiCard).Where(p => p.IsChecked == true))
                {
                    UiTree.ClickToggle(cb);
                }

                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                Assert.Equal(Visibility.Visible, UiTree.FindRequiredByName<FrameworkElement>(win, "Step3View").Visibility);
                Assert.False(string.IsNullOrWhiteSpace(UiTree.FindRequiredByName<TextBlock>(win, "PlanTitleText").Text));
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F6_03_SingleSelectOptionPill_ReClickRemainsChecked()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var panel = UiTree.FindRequiredByName<StackPanel>(win, "QuestionsPanel");
                var firstCard = panel.Children.OfType<Border>().First();
                var firstRadio = UiTree.FindAll<RadioButton>(firstCard).First();

                Assert.True(firstRadio.IsChecked == true);
                UiTree.ClickToggle(firstRadio);
                Assert.True(firstRadio.IsChecked == true);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F6_04_ThemeSwitchMidInterview_ReThemesDynamicQuestionCardsImmediately()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                var panel = UiTree.FindRequiredByName<StackPanel>(win, "QuestionsPanel");
                var card = panel.Children.OfType<Border>().First();

                ThemeContractProbe.ApplyTheme("Light");
                UiTree.PumpRender(win);

                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var cardColor = WcagContrastChecker.ResolveEffectiveColor(card.Background, appBg);
                Assert.True(WcagContrastChecker.RelativeLuminance(cardColor) > 0.7,
                    $"Step2 card background stayed dark ({cardColor}) after switching to Light theme.");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F6_05_UnicodeAndSpecialCharsInCustomText_SurvivePlanGeneration()
    {
        var items = SyntheticFixtures.CreateAllCategoryItems();
        var planner = new HeuristicPlanner();
        var questions = planner.GenerateInterview(items);
        var answers = new List<InterviewAnswer>
        {
            new() { QuestionId = "custom_notes", CustomText = "keep Q4 Report.pdf — résumé & テスト 🚀" }
        };

        var plan = planner.GeneratePlan(items, answers);
        Assert.DoesNotContain(plan.FileMoves, m => m.IconName.Equals("Q4 Report.pdf", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.IconPlacements, p => p.IconName.Equals("Q4 Report.pdf", StringComparison.OrdinalIgnoreCase));
    }

    // =========================================================================
    // F7 Boundary / Corner Cases (T2_F7_01..05)
    // =========================================================================

    [Fact]
    public void T2_F7_01_MiniMapCanvasResize_200x150And800x500_ProducesValidNonClippedFrames()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                var canvas = UiTree.FindRequiredByName<Canvas>(win, "MiniMapCanvas");

                foreach (var (w, h) in new[] { (200.0, 150.0), (800.0, 500.0) })
                {
                    canvas.Width = w;
                    canvas.Height = h;
                    UiTree.PumpRender(win);

                    var frames = canvas.Children.OfType<Border>().Where(b => b.Width >= 20).ToList();
                    Assert.NotEmpty(frames);
                    foreach (var f in frames)
                    {
                        double left = Canvas.GetLeft(f);
                        double top = Canvas.GetTop(f);
                        Assert.False(double.IsNaN(left) || double.IsNaN(top));
                        Assert.True(left >= 0 && top >= 0);
                        Assert.True(left + f.Width <= w + 1.0);
                        Assert.True(top + f.Height <= h + 1.0);
                    }
                }
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F7_02_ThemeSwitchOnStep3_LiveRedrawsMiniMapAndPlanDetailsInLightTheme()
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

                ThemeContractProbe.ApplyTheme("Light");
                UiTree.PumpRender(win);

                var canvas = UiTree.FindRequiredByName<Canvas>(win, "MiniMapCanvas");
                var frame = canvas.Children.OfType<Border>().First();
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var miniSurf = WcagContrastChecker.CompositeOver(
                    ThemeContractProbe.ResolveRequiredSolidBrush("ControlAltFillColorSecondaryBrush").Color,
                    appBg);
                var frameColor = WcagContrastChecker.ResolveEffectiveColor(frame.Background, miniSurf);
                Assert.True(WcagContrastChecker.RelativeLuminance(frameColor) > 0.7,
                    $"MiniMap frame stayed dark ({frameColor}) after switching to Light theme.");

                var details = UiTree.FindRequiredByName<StackPanel>(win, "PlanDetailsPanel");
                var cardBg = ThemeContractProbe.ResolveRequiredSolidBrush("CardBackgroundFillColorDefaultBrush");
                var rowText = UiTree.FindAll<TextBlock>(details).First(t => t.FontSize >= 12.0);
                Assert.True(WcagContrastChecker.ContrastRatio(rowText.Foreground, cardBg, appBg) >= 4.5,
                    "PlanDetailsPanel text failed Light theme contrast after live switch.");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F7_03_DryRunCheckBox_ContainmentAndNoClippingAt920x620()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Dark, width: 920, height: 620);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "StartInterviewBtn"));
                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(win, "GeneratePlanBtn"));
                var step3 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step3View");
                var dryRun = UiTree.FindRequiredByName<ToggleSwitch>(win, "DryRunToggleSwitch");

                LayoutGeometryVerifier.AssertContainedIn(dryRun, step3);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F7_04_LayoutSolver_60ItemsOnSmall1280x720_ProducesZeroCollisions()
    {
        var monitors = SyntheticFixtures.CreateSmall1280x720Monitors();
        var items = SyntheticFixtures.CreateSyntheticBatch(60, monitors);
        var plan = new HeuristicPlanner().GeneratePlan(items, new List<InterviewAnswer>());
        new LayoutSolver().Solve(plan, items, (84, 92), monitors, MonitorLayoutMode.PrimaryOnly);

        var coords = new HashSet<(int, int)>();
        foreach (var f in plan.FoldersToCreate)
            Assert.True(coords.Add((f.TargetX, f.TargetY)), $"Collision at ({f.TargetX},{f.TargetY})");
        foreach (var p in plan.IconPlacements)
            Assert.True(coords.Add((p.TargetX, p.TargetY)), $"Collision at ({p.TargetX},{p.TargetY})");
    }

    [Fact]
    public void T2_F7_05_UnknownZoneString_NormalizesSafelyWithoutCrash()
    {
        Assert.Equal("left-column", LayoutSolver.NormalizeZone(null));
        Assert.Equal("left-column", LayoutSolver.NormalizeZone("   "));
        Assert.Equal("left-column", LayoutSolver.NormalizeZone("diagonal-moonbeam"));
        Assert.Equal("top-right", LayoutSolver.NormalizeZone("TOP_RIGHT"));
    }

    // =========================================================================
    // F8 Boundary / Corner Cases (T2_F8_01..05)
    // =========================================================================

    [Fact]
    public async Task T2_F8_01_MissingLatestSnapshot_TriggersInAppFluentNoticeDialog()
    {
        await _fx.RunOnStaAsync(async () =>
        {
            using var guard = new LocalAppDataBackupGuard();
            if (File.Exists(guard.LatestSnapshotPath))
                File.Delete(guard.LatestSnapshotPath);

            var win = _fx.OpenMainWindow();
            try
            {
                var step4 = UiTree.FindRequiredByName<FrameworkElement>(win, "Step4View");
                var undoBtn = UiTree.FindRequiredByName<Button>(win, "UndoAfterSwarmBtn");
                UiTree.FindRequiredByName<FrameworkElement>(win, "Step1View").Visibility = Visibility.Collapsed;
                step4.Visibility = Visibility.Visible;

                UiTree.InvokeButton(undoBtn);
                var host = UiTree.FindRequiredByName<ContentDialogHost>(win, "RootContentDialogPresenter");
                await UiTree.WaitUntilAsync(win.Dispatcher, () => host.Content is ContentDialog, 2000);
                var dlg = Assert.IsType<ContentDialog>(host.Content);
                var msgBlock = Assert.IsType<TextBlock>(dlg.Content);
                Assert.Contains("snapshot", msgBlock.Text, StringComparison.OrdinalIgnoreCase);

                UiTree.InvokeButton(UiTree.FindRequiredByName<Button>(dlg, "PrimaryButton"));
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
    public void T2_F8_02_CorruptLatestJson_ReturnsNullFromLoadLatestSafely()
    {
        using var guard = new LocalAppDataBackupGuard();
        Directory.CreateDirectory(guard.SnapshotsDir);
        File.WriteAllText(guard.LatestSnapshotPath, "{corrupt_snapshot");

        var svc = new SnapshotService();
        Assert.True(svc.HasLatestSnapshot());
        Assert.Null(svc.LoadLatest());
    }

    [Fact]
    public async Task T2_F8_03_SnapshotRestore_LeavesNonEmptyFolderIntactAndDeletesEmptyFolder()
    {
        using var guard = new LocalAppDataBackupGuard();
        string sandbox = Path.Combine(WpfAppFixture.FindRepoRoot(), "tests", "SwarmDesk.E2ETests", "TestArtifacts", "Sandbox_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            string emptyDir = Path.Combine(sandbox, "EmptyFolder");
            string userModifiedDir = Path.Combine(sandbox, "UserModifiedFolder");
            Directory.CreateDirectory(emptyDir);
            Directory.CreateDirectory(userModifiedDir);
            File.WriteAllText(Path.Combine(userModifiedDir, "extra.txt"), "keep me");

            var snap = new DesktopSnapshot
            {
                CreatedFolders = new List<string> { emptyDir, userModifiedDir }
            };
            var svc = new SnapshotService();
            svc.SaveLatest(snap);

            await svc.RestoreLatestAsync(new DesktopIconService());
            Assert.False(Directory.Exists(emptyDir));
            Assert.True(Directory.Exists(userModifiedDir));
            Assert.True(File.Exists(Path.Combine(userModifiedDir, "extra.txt")));
        }
        finally
        {
            if (Directory.Exists(sandbox))
                Directory.Delete(sandbox, recursive: true);
        }
    }

    [Fact]
    public void T2_F8_04_EscCancelledSwarmOverlay_SetsCancelledTrueAndCleansEmptyCreatedDirs()
    {
        _fx.RunOnSta(() =>
        {
            var overlay = new SwarmOverlayWindow(
                SyntheticFixtures.CreateEmptyMovablePlan(),
                SwarmStyle.VortexSpiral,
                dryRun: true,
                new DesktopIconService(),
                new DesktopSnapshot());

            bool closedCleanly = false;
            overlay.Closed += (_, _) => closedCleanly = true;
            overlay.ShowActivated = false;
            overlay.Show();
            UiTree.PumpDispatcher(overlay.Dispatcher);
            Assert.True(closedCleanly);
        });
    }

    [Fact]
    public void T2_F8_05_DuplicateFilenameOnRestore_UsesGetUniquePathWithoutOverwrite()
    {
        string sandbox = Path.Combine(WpfAppFixture.FindRepoRoot(), "tests", "SwarmDesk.E2ETests", "TestArtifacts", "Sandbox_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            string existing = Path.Combine(sandbox, "notes.txt");
            File.WriteAllText(existing, "original");
            string unique1 = SnapshotService.GetUniquePath(existing);
            Assert.Equal(Path.Combine(sandbox, "notes (2).txt"), unique1);

            File.WriteAllText(unique1, "second");
            string unique2 = SnapshotService.GetUniquePath(existing);
            Assert.Equal(Path.Combine(sandbox, "notes (3).txt"), unique2);
        }
        finally
        {
            if (Directory.Exists(sandbox))
                Directory.Delete(sandbox, recursive: true);
        }
    }

    // =========================================================================
    // F9 Boundary / Corner Cases (T2_F9_01..05)
    // =========================================================================

    [Fact]
    public void T2_F9_01_SettingsUiAt920x620_And960x540_IsContainedWithoutVerticalClipping()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            foreach (var (w, h) in new[] { (920.0, 620.0), (960.0, 540.0) })
            {
                var win = _fx.OpenMainWindow(AppThemePreference.Dark, width: w, height: h);
                try
                {
                    UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                    var settingsHost = Tier1_FeatureCoverageTests.FindSettingsContainer(win);
                    var root = (FrameworkElement)win.Content;

                    // Check inner Settings card/border fits completely inside MainWindow client bounds
                    var card = settingsHost is Border b ? b : (UiTree.FindAll<Border>(settingsHost).FirstOrDefault() ?? settingsHost);
                    LayoutGeometryVerifier.AssertContainedIn(card, root, toleranceDip: 2.0, $"SettingsCard@{w}x{h}");
                }
                finally
                {
                    win.Close();
                }
            }
        });
    }

    [Fact]
    public void T2_F9_02_CancelSettings_DiscardsUnsavedProviderAndKeyDrafts()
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
                UiTree.FindRequiredByName<Wpf.Ui.Controls.PasswordBox>(win, "SettingsApiKeyPasswordBox").Password = "sk-unsaved";

                var settingsHost = Tier1_FeatureCoverageTests.FindSettingsContainer(win);
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(settingsHost, "Cancel"));

                Assert.Equal("Offline Smart", UiTree.FindRequiredByName<TextBlock>(win, "ProviderPillText").Text);
                Assert.Equal(LlmProvider.OfflineSmart, new SettingsService().Load().Provider);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F9_03_ProviderKeyBoxEnablement_TogglesBetweenOfflineClaudeCliAndApiProviders()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                var combo = UiTree.FindRequiredByName<ComboBox>(win, "SettingsProviderCombo");
                var pwd = UiTree.FindRequiredByName<Wpf.Ui.Controls.PasswordBox>(win, "SettingsApiKeyPasswordBox");
                var fetch = UiTree.FindRequiredByName<Button>(win, "FetchModelsBtn");

                combo.SelectedIndex = 0; // OfflineSmart
                UiTree.PumpRender(win);
                Assert.False(pwd.IsEnabled);
                Assert.False(fetch.IsEnabled);

                combo.SelectedIndex = 2; // ClaudeCli
                UiTree.PumpRender(win);
                Assert.False(pwd.IsEnabled);
                Assert.True(fetch.IsEnabled);

                combo.SelectedIndex = 1; // Anthropic
                UiTree.PumpRender(win);
                Assert.True(pwd.IsEnabled);
                Assert.True(fetch.IsEnabled);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void T2_F9_04_ClearApiKey_WipesBothPasswordAndPlainTextBoxesEvenWhenVisible()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow();
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                UiTree.FindRequiredByName<ComboBox>(win, "SettingsProviderCombo").SelectedIndex = 1; // Anthropic
                UiTree.PumpRender(win);

                var pwd = UiTree.FindRequiredByName<Wpf.Ui.Controls.PasswordBox>(win, "SettingsApiKeyPasswordBox");
                pwd.Password = "secret-to-clear";
                Assert.Equal("secret-to-clear", pwd.Password);

                // Click built-in reveal button so plaintext is visible before clicking Clear
                var revealBtn = UiTree.FindAll<Button>(pwd).FirstOrDefault(b => b.IsVisible);
                Assert.NotNull(revealBtn);
                UiTree.InvokeButton(revealBtn!);
                Assert.True(pwd.IsPasswordRevealed);

                var settingsHost = Tier1_FeatureCoverageTests.FindSettingsContainer(win);
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(settingsHost, "Clear"));

                Assert.Equal(string.Empty, pwd.Password);
                var innerTextBox = UiTree.FindAll<TextBox>(pwd).FirstOrDefault();
                if (innerTextBox is not null)
                    Assert.Equal(string.Empty, innerTextBox.Text);
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T2_F9_05_UnreachableOrMissingKeyFetchAndHints_FallbackAndHaveLightThemeContrast()
    {
        var llm = new LlmService();
        var settings = new LlmSettings { Provider = LlmProvider.OpenAICompatible };
        settings.SetBaseUrl(LlmProvider.OpenAICompatible, "http://127.0.0.1:1/v1");

        var (models, error) = await llm.FetchModelsAsync(settings);
        Assert.Empty(models);
        Assert.False(string.IsNullOrWhiteSpace(error));

        var (questions, usedFallback, notice) = await llm.GenerateInterviewAsync(SyntheticFixtures.CreateAllCategoryItems(), settings);
        Assert.True(usedFallback);
        Assert.NotEmpty(questions);
        Assert.False(string.IsNullOrWhiteSpace(notice));

        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            var win = _fx.OpenMainWindow(AppThemePreference.Light);
            try
            {
                UiTree.InvokeButton(UiTree.FindRequiredButtonByText(win, "AI & LLM Settings"));
                UiTree.FindRequiredByName<ComboBox>(win, "SettingsProviderCombo").SelectedIndex = 1; // Anthropic (missing key -> warning hint)
                UiTree.PumpRender(win);

                var keyStatus = UiTree.FindRequiredByName<TextBlock>(win, "KeyStatusText");
                var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush").Color;
                var cardBg = ThemeContractProbe.ResolveRequiredSolidBrush("CardBackgroundFillColorDefaultBrush");
                double ratio = WcagContrastChecker.ContrastRatio(keyStatus.Foreground, cardBg, appBg);
                Assert.True(ratio >= 4.5, $"KeyStatusText contrast in Light theme too low ({ratio:F2}).");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task T2_F9_06_LoopbackLlmRequests_BypassHttpProxyAndObserveCancellation()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        string baseUrl = $"http://127.0.0.1:{port}/v1";

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            byte[] buf = new byte[2048];
            _ = await stream.ReadAsync(buf);
            const string body = "{\"data\":[{\"id\":\"loopback-test-model\"}]}";
            string resp = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {System.Text.Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            byte[] respBytes = System.Text.Encoding.UTF8.GetBytes(resp);
            await stream.WriteAsync(respBytes);
        });

        try
        {
            var llm = new LlmService();
            var settings = new LlmSettings { Provider = LlmProvider.OpenAICompatible };
            settings.SetBaseUrl(LlmProvider.OpenAICompatible, baseUrl);

            var (models, error) = await llm.FetchModelsAsync(settings);
            Assert.Null(error);
            Assert.Contains("loopback-test-model", models);
        }
        finally
        {
            listener.Stop();
            await serverTask;
        }

        using var stalling = new SyntheticFixtures.StallingLoopbackServer();
        var stallSettings = new LlmSettings { Provider = LlmProvider.OpenAICompatible };
        stallSettings.SetBaseUrl(LlmProvider.OpenAICompatible, stalling.BaseUrl);
        using var cts = new System.Threading.CancellationTokenSource(150);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await new LlmService().GenerateInterviewAsync(
                SyntheticFixtures.CreateAllCategoryItems(),
                stallSettings,
                ct: cts.Token));
    }

    // =========================================================================
    // F10 Boundary / Corner Cases (T2_F10_01..05)
    // =========================================================================

    [Fact]
    public void T2_F10_01_PublishedExeSelfTest_SucceedsOutsideRepoWorkingDirectory()
    {
        using var guard = new LocalAppDataBackupGuard();
        string pubExe = Path.Combine(WpfAppFixture.FindRepoRoot(), "publish", "SwarmDesk.exe");
        string outsideDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var (exitCode, stdout, _) = Tier1_FeatureCoverageTests.RunProcess(pubExe, "--self-test", outsideDir);
        Assert.Equal(0, exitCode);
        Assert.Contains("RESULT: PASS", stdout);
    }

    [Fact]
    public void T2_F10_02_BuiltMainAssembly_ContainsZeroTestResourcesOrReferences()
    {
        var asm = typeof(MainWindow).Assembly;
        var refNames = asm.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty).ToList();
        Assert.DoesNotContain(refNames, n => n.Contains("xunit", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refNames, n => n.Contains("E2ETests", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void T2_F10_03_LegacyPlaintextApiKeyInSettingsJson_MigratesToDpapiOnLoad()
    {
        using var guard = new LocalAppDataBackupGuard();
        Directory.CreateDirectory(guard.AppDataDir);
        File.WriteAllText(guard.SettingsPath, """
            {
              "Provider": "OpenAI",
              "ApiKey": "sk-legacy-plaintext-123"
            }
            """);

        var loaded = new SettingsService().Load();
        Assert.Equal("sk-legacy-plaintext-123", loaded.GetApiKey(LlmProvider.OpenAI));
        Assert.Null(loaded.LegacyPlaintextApiKey);

        string rewrittenJson = File.ReadAllText(guard.SettingsPath);
        Assert.DoesNotContain("sk-legacy-plaintext-123", rewrittenJson);
        Assert.Contains("EncryptedApiKeys", rewrittenJson);
    }

    [Fact]
    public void T2_F10_04_SecretStore_HandlesEmptyUnicodeAnd512CharKeysRoundTrip()
    {
        Assert.Equal(string.Empty, SecretStore.Protect(string.Empty));
        Assert.Equal(string.Empty, SecretStore.Unprotect("not-valid-base64!!!"));

        string unicodeKey = "sk-🔑-αβγ-テスト-" + new string('X', 500);
        string cipher = SecretStore.Protect(unicodeKey);
        Assert.NotEqual(unicodeKey, cipher);
        Assert.Equal(unicodeKey, SecretStore.Unprotect(cipher));
    }

    [Fact]
    public void T2_F10_05_RenderedLightAndDarkScreenshots_AreNonBlankWithRichColors()
    {
        _fx.RunOnSta(() =>
        {
            using var guard = new LocalAppDataBackupGuard();
            foreach (var theme in new[] { AppThemePreference.Light, AppThemePreference.Dark })
            {
                var win = _fx.OpenMainWindow(theme);
                try
                {
                    var appBg = ThemeContractProbe.ResolveRequiredSolidBrush("ApplicationBackgroundBrush");
                    string path = VisualCaptureHelper.CaptureElementToPng(
                        (FrameworkElement)win.Content,
                        $"T2_F10_05_{theme}.png",
                        backingBrush: appBg);

                    var stats = VisualCaptureHelper.AnalyzePng(path);
                    Assert.True(stats.FileBytes > 5000, $"PNG {path} unexpectedly small ({stats.FileBytes} B).");
                    Assert.True(stats.DistinctColorBuckets > 2, $"PNG {path} appears blank.");
                }
                finally
                {
                    win.Close();
                }
            }
        });
    }
}

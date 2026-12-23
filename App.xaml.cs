using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using SwarmDesk.Models;
using SwarmDesk.Services;
using SwarmDesk.UI;

namespace SwarmDesk;

public partial class App : Application
{
    private static bool _suppressMessageBoxes;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _suppressMessageBoxes = IsNonInteractiveOrNoMsgBox(e);

        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash("DispatcherUnhandledException", args.Exception);
            Console.Error.WriteLine($"[SwarmDesk] DispatcherUnhandledException: {args.Exception}");

            if (!ShouldSuppressMessageBoxes())
            {
                MessageBox.Show(
                    $"SwarmDesk encountered an unexpected error:\n\n{args.Exception.Message}\n\nDetails saved to %LOCALAPPDATA%\\SwarmDesk\\crash.log",
                    "SwarmDesk Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }

            args.Handled = true;
            Shutdown(1);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogCrash("AppDomainUnhandledException", ex);
        };

        var initialSettings = new SettingsService().Load();
        ThemeService.Instance.ApplyTheme(initialSettings.Theme);

        var cli = CliOptions.Parse(e.Args);
        if (cli.ShowHelp)
        {
            Console.WriteLine(CliOptions.UsageText);
            Shutdown(0);
            return;
        }

        if (cli.SelfTest)
        {
            int code = RunSelfTest();
            Shutdown(code);
            return;
        }

        if (cli.Restore)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RunCliCommandAsync(() => CliRunner.RunRestoreAsync());
            return;
        }

        if (cli.Organize)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RunCliCommandAsync(() => CliRunner.RunOrganizeAsync(cli));
            return;
        }

        var main = new MainWindow(startMinimizedToTray: cli.StartMinimized);
        MainWindow = main;
        if (cli.StartMinimized)
        {
            main.EnsureSystemTrayVisible();
            main.Hide();
        }
        else
        {
            main.Show();
        }
    }

    private async void RunCliCommandAsync(Func<System.Threading.Tasks.Task<int>> command)
    {
        int exitCode = 1;
        try
        {
            exitCode = await command();
        }
        catch (Exception ex)
        {
            LogCrash("CliCommand", ex);
            Console.Error.WriteLine($"[SwarmDesk] Command failed: {ex.Message}");
        }
        finally
        {
            Shutdown(exitCode);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeService.Instance.Dispose();
        base.OnExit(e);
    }

    private static bool IsNonInteractiveOrNoMsgBox(StartupEventArgs? e)
    {
        string? noMsgBox = Environment.GetEnvironmentVariable("SWARMDESK_NO_MSGBOX");
        if (string.Equals(noMsgBox, "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(noMsgBox, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!Environment.UserInteractive)
            return true;

        if (e?.Args is not null && e.Args.Any(IsAutomatedArg))
            return true;

        try
        {
            if (Environment.GetCommandLineArgs().Any(IsAutomatedArg))
                return true;
        }
        catch
        {
        }

        return false;
    }

    private static bool IsAutomatedArg(string arg) =>
        arg.Equals("--self-test", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--render-audit", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--organize", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--quick-organize", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--restore", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("-h", StringComparison.OrdinalIgnoreCase);

    private static bool ShouldSuppressMessageBoxes() =>
        _suppressMessageBoxes || IsNonInteractiveOrNoMsgBox(null);

    private static void LogCrash(string kind, Exception ex)
    {
        try
        {
            string logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SwarmDesk");
            Directory.CreateDirectory(logDir);
            File.AppendAllText(
                Path.Combine(logDir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {kind}: {ex}\n\n");
        }
        catch { }
    }

    private static int RunSelfTest()
    {
        var sb = new StringBuilder();
        bool passed = true;

        void Log(string msg)
        {
            sb.AppendLine(msg);
            Console.WriteLine(msg);
        }

        try
        {
            Log("=== SwarmDesk Self-Test (Read-Only) ===");

            var iconService = new DesktopIconService();
            string desktopName = GetCurrentThreadDesktopName();
            IntPtr lvHwnd = iconService.FindDesktopListView();
            Log($"[1] ThreadDesktop=\"{desktopName}\", Desktop SysListView32 HWND: 0x{lvHwnd.ToInt64():X}");
            if (lvHwnd == IntPtr.Zero)
            {
                if (desktopName.Equals("Default", StringComparison.OrdinalIgnoreCase))
                {
                    Log("FAIL: Could not locate Windows Desktop SysListView32 on Default desktop.");
                    passed = false;
                }
                else
                {
                    Log("NOTE: Running inside isolated non-Default desktop; using filesystem scan fallback for self-test.");
                }
            }

            bool autoArrange = iconService.IsAutoArrangeEnabled();
            var spacing = iconService.GetIconSpacing();
            Log($"[2] AutoArrange={autoArrange}, IconSpacing=({spacing.SpacingX}, {spacing.SpacingY})");

            var monitorService = new MonitorService();
            var liveMonitors = monitorService.GetMonitors();
            var vBounds = MonitorService.GetVirtualBoundsPx(liveMonitors);
            Log($"[2b] Detected {liveMonitors.Count} monitor(s), virtual bounds=({vBounds.Left},{vBounds.Top}) {vBounds.Width}x{vBounds.Height}:");
            foreach (var mon in liveMonitors)
            {
                Log($"     - {mon.FriendlyLabel} bounds=({mon.BoundsPx.Left},{mon.BoundsPx.Top},{mon.BoundsPx.Right},{mon.BoundsPx.Bottom}) work=({mon.WorkAreaPx.Left},{mon.WorkAreaPx.Top},{mon.WorkAreaPx.Right},{mon.WorkAreaPx.Bottom})");
            }

            var scanner = new DesktopScanner(iconService, monitorService);
            var items = scanner.Scan(liveMonitors);
            Log($"[3] Scanned desktop items: {items.Count}");
            foreach (var sample in items.Take(8))
            {
                Log($"    - [{sample.ListViewIndex}] \"{sample.DisplayName}\" ({sample.Category}) @ ({sample.X}, {sample.Y}) movable={sample.CanMoveToFolder}");
            }

            var planner = new HeuristicPlanner();
            var questions = planner.GenerateInterview(items);
            Log($"[4] Generated interview questions: {questions.Count}");
            if (questions.Count is < 3 or > 5)
            {
                Log("FAIL: Interview question count outside 3..5.");
                passed = false;
            }

            // Build sample answers from first options
            var sampleAnswers = questions.Select(q => new InterviewAnswer
            {
                QuestionId = q.Id,
                QuestionPrompt = q.Prompt,
                SelectedOptions = q.Options.Count > 0 ? new List<string> { q.Options[0] } : new List<string>(),
                CustomText = string.Empty
            }).ToList();

            var plan = planner.GeneratePlan(items, sampleAnswers);
            var solver = new LayoutSolver();
            solver.Solve(plan, items, spacing, liveMonitors, MonitorLayoutMode.KeepPerMonitor);

            Log($"[5] Generated plan \"{plan.ThemeName}\": folders={plan.FoldersToCreate.Count}, fileMoves={plan.FileMoves.Count}, placements={plan.IconPlacements.Count}");

            // Verify zero coordinate collisions among folders + icon placements
            var seenCoords = new HashSet<(int, int)>();
            int collisions = 0;
            foreach (var f in plan.FoldersToCreate)
            {
                if (!seenCoords.Add((f.TargetX, f.TargetY))) collisions++;
            }
            foreach (var p in plan.IconPlacements)
            {
                if (!seenCoords.Add((p.TargetX, p.TargetY))) collisions++;
            }
            Log($"[6] Layout collision check: collisions={collisions}");
            if (collisions > 0)
            {
                Log("FAIL: LayoutSolver produced overlapping coordinates.");
                passed = false;
            }

            // [6b] Synthetic multi-monitor test: negative X, vertical offset, mixed DPI (125% + 100%)
            var synMonitors = new List<MonitorInfo>
            {
                new()
                {
                    Index = 1,
                    DeviceName = @"\\.\DISPLAY1",
                    IsPrimary = true,
                    BoundsPx = new IntRect(0, 0, 1728, 1080),
                    WorkAreaPx = new IntRect(0, 24, 1728, 1032),
                    DpiX = 120,
                    DpiY = 120
                },
                new()
                {
                    Index = 2,
                    DeviceName = @"\\.\DISPLAY2",
                    IsPrimary = false,
                    BoundsPx = new IntRect(-1920, 470, 0, 1550),
                    WorkAreaPx = new IntRect(-1920, 470, 0, 1502),
                    DpiX = 96,
                    DpiY = 96
                }
            };

            var synItems = new List<DesktopItem>
            {
                new() { ListViewIndex = 0, DisplayName = "Doc1.pdf", FullPath = @"C:\Desktop\Doc1.pdf", Extension = ".pdf", Category = ItemCategory.Document, X = 24, Y = 44, MonitorIndex = 1, CanMoveToFolder = true },
                new() { ListViewIndex = 1, DisplayName = "App1.lnk", FullPath = @"C:\Desktop\App1.lnk", Extension = ".lnk", Category = ItemCategory.Shortcut, X = 120, Y = 44, MonitorIndex = 1, CanMoveToFolder = false },
                new() { ListViewIndex = 2, DisplayName = "LeftMonApp.lnk", FullPath = @"C:\Desktop\LeftMonApp.lnk", Extension = ".lnk", Category = ItemCategory.Shortcut, X = -1896, Y = 494, MonitorIndex = 2, CanMoveToFolder = false },
                new() { ListViewIndex = 3, DisplayName = "LeftMonFolder", FullPath = @"C:\Desktop\LeftMonFolder", Extension = "", Category = ItemCategory.Folder, X = -1800, Y = 494, MonitorIndex = 2, IsFolder = true, CanMoveToFolder = false }
            };

            var synPlan = new OrganizationPlan
            {
                ThemeName = "Dual Monitor Test",
                FoldersToCreate = new() { new PlannedFolder { Name = "Documents", Zone = "top-left" } },
                FileMoves = new() { new PlannedFileMove { IconName = "Doc1.pdf", ListViewIndex = 0, SourcePath = @"C:\Desktop\Doc1.pdf", TargetFolderName = "Documents", SourceX = 24, SourceY = 44 } },
                IconPlacements = new()
                {
                    new PlannedIconPlacement { IconName = "App1.lnk", ListViewIndex = 1, Zone = "top-right", SourceX = 120, SourceY = 44 },
                    new PlannedIconPlacement { IconName = "LeftMonApp.lnk", ListViewIndex = 2, Zone = "top-left", SourceX = -1896, SourceY = 494 },
                    new PlannedIconPlacement { IconName = "LeftMonFolder", ListViewIndex = 3, Zone = "bottom-right", SourceX = -1800, SourceY = 494 }
                }
            };

            solver.Solve(synPlan, synItems, (96, 104), synMonitors, MonitorLayoutMode.KeepPerMonitor);
            var leftApp = synPlan.IconPlacements.First(p => p.IconName == "LeftMonApp.lnk");
            var leftFolder = synPlan.IconPlacements.First(p => p.IconName == "LeftMonFolder");
            var rightApp = synPlan.IconPlacements.First(p => p.IconName == "App1.lnk");

            bool keepPerMonOk =
                leftApp.TargetMonitorIndex == 2 && synMonitors[1].WorkAreaPx.Contains(leftApp.TargetX, leftApp.TargetY) &&
                leftFolder.TargetMonitorIndex == 2 && synMonitors[1].WorkAreaPx.Contains(leftFolder.TargetX, leftFolder.TargetY) &&
                rightApp.TargetMonitorIndex == 1 && synMonitors[0].WorkAreaPx.Contains(rightApp.TargetX, rightApp.TargetY);

            // Verify SpanAllMonitors maps left zones to leftmost display (Display 2 at negative X)
            // and right zones to rightmost display (Display 1 at positive X)
            solver.Solve(synPlan, synItems, (96, 104), synMonitors, MonitorLayoutMode.SpanAllMonitors);
            bool spanOk =
                leftApp.TargetMonitorIndex == 2 && synMonitors[1].WorkAreaPx.Contains(leftApp.TargetX, leftApp.TargetY) &&
                leftFolder.TargetMonitorIndex == 1 && synMonitors[0].WorkAreaPx.Contains(leftFolder.TargetX, leftFolder.TargetY) &&
                rightApp.TargetMonitorIndex == 1 && synMonitors[0].WorkAreaPx.Contains(rightApp.TargetX, rightApp.TargetY);

            // Verify SpecificMonitor (All on Display 2) places every icon inside Display 2's negative-X work area
            solver.Solve(synPlan, synItems, (96, 104), synMonitors, MonitorLayoutMode.SpecificMonitor, specificMonitorIndex: 2);
            bool specificOk =
                synPlan.FoldersToCreate.All(f => f.TargetMonitorIndex == 2 && synMonitors[1].WorkAreaPx.Contains(f.TargetX, f.TargetY)) &&
                synPlan.IconPlacements.All(p => p.TargetMonitorIndex == 2 && synMonitors[1].WorkAreaPx.Contains(p.TargetX, p.TargetY)) &&
                synPlan.FileMoves.All(m => m.TargetMonitorIndex == 2 && synMonitors[1].WorkAreaPx.Contains(m.DryRunTargetX, m.DryRunTargetY));

            // Verify PrimaryOnly places every icon inside Display 1's work area
            solver.Solve(synPlan, synItems, (96, 104), synMonitors, MonitorLayoutMode.PrimaryOnly);
            bool primaryOnlyOk =
                synPlan.FoldersToCreate.All(f => f.TargetMonitorIndex == 1 && synMonitors[0].WorkAreaPx.Contains(f.TargetX, f.TargetY)) &&
                synPlan.IconPlacements.All(p => p.TargetMonitorIndex == 1 && synMonitors[0].WorkAreaPx.Contains(p.TargetX, p.TargetY));

            // Verify overlay mixed-DPI negative-X coordinate round-trip math
            double winOriginX = -1920, winOriginY = 0, overlayScale = 1.25;
            double dipX = (-1896 - winOriginX) / overlayScale;
            double dipY = (494 - winOriginY) / overlayScale;
            int roundTripX = (int)Math.Round(winOriginX + dipX * overlayScale);
            int roundTripY = (int)Math.Round(winOriginY + dipY * overlayScale);
            bool coordRoundTripOk = roundTripX == -1896 && roundTripY == 494;

            if (!keepPerMonOk || !spanOk || !specificOk || !primaryOnlyOk || !coordRoundTripOk)
            {
                Log($"FAIL: Multi-monitor synthetic check failed (keepPerMonOk={keepPerMonOk}, spanOk={spanOk}, specificOk={specificOk}, primaryOnlyOk={primaryOnlyOk}, coordRoundTripOk={coordRoundTripOk}).");
                passed = false;
            }
            else
            {
                Log($"[6b] Multi-monitor negative-X / mixed-DPI check OK: KeepPerMonitor, SpanAllMonitors (left->D2, right->D1), SpecificMonitor(D2), PrimaryOnly, and overlay round-trip all passed.");
            }

            // Verify snapshot round-trip in memory
            var snapSvc = new SnapshotService();
            var snap = snapSvc.CreateFromItems(items);
            string snapJson = JsonSerializer.Serialize(snap);
            var roundTrip = JsonSerializer.Deserialize<DesktopSnapshot>(snapJson);
            if (roundTrip is null || roundTrip.OriginalPositions.Count != items.Count)
            {
                Log("FAIL: Snapshot round-trip count mismatch.");
                passed = false;
            }
            else
            {
                Log($"[7] Snapshot serialization round-trip OK ({roundTrip.OriginalPositions.Count} positions).");
            }

            // Verify MainWindow WPF-UI FluentWindow XAML and initialization
            var win = new MainWindow();
            if (win is not Wpf.Ui.Controls.FluentWindow fw ||
                !fw.ExtendsContentIntoTitleBar ||
                fw.WindowBackdropType != Wpf.Ui.Controls.WindowBackdropType.Mica ||
                fw.WindowCornerPreference != Wpf.Ui.Controls.WindowCornerPreference.Round)
            {
                Log("FAIL: MainWindow is not configured as FluentWindow with Mica backdrop and Round corners.");
                passed = false;
            }
            else
            {
                Log("[8] MainWindow XAML instantiation OK (FluentWindow, Mica, Round).");
            }
            win.Close();

            // Verify Windows DPAPI SecretStore round-trip
            const string testSecret = "sk-test-dpapi-roundtrip-123456";
            string cipher = SecretStore.Protect(testSecret);
            string decrypted = SecretStore.Unprotect(cipher);
            if (string.IsNullOrEmpty(cipher) || cipher == testSecret || decrypted != testSecret)
            {
                Log("FAIL: SecretStore DPAPI round-trip failed.");
                passed = false;
            }
            else
            {
                Log("[9] SecretStore DPAPI round-trip OK.");
            }

            // Verify local LLM server & CLI discovery (read-only, off UI sync context)
            var llm = new LlmService();
            var detected = System.Threading.Tasks.Task.Run(() => llm.DetectLocalServersAsync()).GetAwaiter().GetResult();
            Log($"[10] Local LLM discovery OK: found {detected.Count} server(s)/CLI(s).");
            foreach (var d in detected)
            {
                Log($"     - {d.DisplayName} ({d.Provider}) @ {d.BaseUrl} [{d.Models.Count} model(s)]");
            }

            // Verify WPF-UI theme brushes and SwarmOverlayWindow keeps Transparent background in both Light and Dark themes
            var originalTheme = ThemeService.Instance.Preference;
            try
            {
                string[] requiredWpfUiKeys =
                {
                    "ApplicationBackgroundBrush",
                    "CardStrokeColorDefaultBrush",
                    "SystemAccentColorPrimaryBrush",
                    "TextFillColorPrimaryBrush"
                };

                foreach (var pref in new[] { AppThemePreference.Light, AppThemePreference.Dark })
                {
                    ThemeService.Instance.ApplyTheme(pref);
                    if (Application.Current?.ThemeMode != ThemeMode.None)
                    {
                        Log($"FAIL: Application.Current.ThemeMode was {Application.Current?.ThemeMode} under {pref} (must remain None).");
                        passed = false;
                    }

                    foreach (string key in requiredWpfUiKeys)
                    {
                        if (Application.Current?.TryFindResource(key) is not System.Windows.Media.Brush)
                        {
                            Log($"FAIL: WPF-UI brush resource '{key}' did not resolve under {pref}.");
                            passed = false;
                        }
                    }

                    var ov = new SwarmDesk.Overlay.SwarmOverlayWindow(
                        plan,
                        SwarmStyle.FlockAndSwoop,
                        true,
                        iconService,
                        snap);
                    if (ov.ThemeMode != ThemeMode.None || ov.Background != System.Windows.Media.Brushes.Transparent)
                    {
                        Log($"FAIL: SwarmOverlayWindow under {pref} had ThemeMode={ov.ThemeMode}, Background={ov.Background}.");
                        passed = false;
                    }
                    ov.Close();
                }
                Log("[11] WPF-UI theme brushes & SwarmOverlayWindow ThemeMode=None & Transparent background OK in Light and Dark themes.");
            }
            finally
            {
                ThemeService.Instance.ApplyTheme(originalTheme);
            }
        }
        catch (Exception ex)
        {
            Log($"FAIL: Unhandled exception: {ex}");
            passed = false;
        }

        Log(passed ? "RESULT: PASS" : "RESULT: FAIL");

        try
        {
            string logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SwarmDesk");
            Directory.CreateDirectory(logDir);
            File.WriteAllText(Path.Combine(logDir, "selftest.log"), sb.ToString());
        }
        catch { }

        return passed ? 0 : 1;
    }

    private static string GetCurrentThreadDesktopName()
    {
        try
        {
            IntPtr hDesk = Win32Native.GetThreadDesktop(Win32Native.GetCurrentThreadId());
            if (hDesk == IntPtr.Zero) return "Unknown";
            byte[] buf = new byte[256];
            if (Win32Native.GetUserObjectInformation(hDesk, 2, buf, buf.Length, out int needed) && needed >= 2)
            {
                return Encoding.Unicode.GetString(buf, 0, Math.Max(0, needed - 2));
            }
        }
        catch { }
        return "Unknown";
    }
}

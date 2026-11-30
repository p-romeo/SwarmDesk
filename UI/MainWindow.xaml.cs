using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using SwarmDesk.Models;
using SwarmDesk.Overlay;
using SwarmDesk.Services;

namespace SwarmDesk.UI;

public partial class MainWindow : Window
{
    private readonly DesktopIconService _iconService = new();
    private readonly MonitorService _monitorService = new();
    private readonly DesktopScanner _scanner;
    private readonly LayoutSolver _layoutSolver = new();
    private readonly LlmService _llmService = new();
    private readonly SettingsService _settingsService = new();
    private readonly SnapshotService _snapshotService = new();

    private sealed record ProviderDraft(string Key, string Model, string BaseUrl);
    private sealed record MonitorTargetOption(string Label, MonitorLayoutMode Mode, int SpecificMonitorIndex = 1);

    private LlmSettings _settings;
    private LlmProvider _modalActiveProvider;
    private readonly Dictionary<LlmProvider, ProviderDraft> _modalDrafts = new();
    private bool _isUpdatingModalFields;
    private bool _isUpdatingMonitorCombo;
    private bool _isKeyVisible;
    private int _currentStep = 1;
    private int _highestReachedStep = 1;
    private List<MonitorInfo> _monitors = new();
    private MonitorTargetOption _selectedMonitorTarget = new("Keep Per-Monitor", MonitorLayoutMode.KeepPerMonitor);
    private List<DesktopItem> _scannedItems = new();
    private List<InterviewQuestion> _questions = new();
    private readonly Dictionary<string, InterviewAnswer> _answers = new();
    private OrganizationPlan? _currentPlan;

    private CancellationTokenSource? _llmCts;
    private bool _switchToOfflineRequested;
    private DispatcherTimer? _loadingTimer;
    private Stopwatch? _loadingStopwatch;

    public MainWindow()
    {
        InitializeComponent();
        _scanner = new DesktopScanner(_iconService, _monitorService);
        _settings = _settingsService.Load();
        UpdateProviderBadge();
        SetStep(1);
        Loaded += (_, _) => RefreshScan();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        base.OnClosed(e);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _monitors = _monitorService.GetMonitors();
            SidebarMonitorsText.Text = _monitors.Count == 1 ? "1 display active" : $"{_monitors.Count} displays active";
            PopulateMonitorStrip();
            PopulateMonitorTargetCombo();
            if (_currentPlan is not null)
                ReSolveCurrentPlan();
        });
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        if (SettingsModal.Visibility == Visibility.Visible)
        {
            SettingsModal.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
        else if (LoadingOverlay.Visibility == Visibility.Visible)
        {
            _switchToOfflineRequested = false;
            _llmCts?.Cancel();
            e.Handled = true;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyWindows11MicaChrome();
    }

    private void ApplyWindows11MicaChrome()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            int darkMode = 1;
            Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            int cornerPref = Win32Native.DWMWCP_ROUND;
            Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            int backdrop = Win32Native.DWMSBT_MAINWINDOW;
            int hr = Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            if (hr == 0)
            {
                Background = Brushes.Transparent;
                if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
                    target.BackgroundColor = Colors.Transparent;
                var margins = new Win32Native.MARGINS(-1);
                Win32Native.DwmExtendFrameIntoClientArea(hwnd, ref margins);
            }
        }
        catch
        {
            // Cleanly fall back to solid #202020 dark surface on older Windows builds
        }
    }

    private void RefreshScan()
    {
        _monitors = _monitorService.GetMonitors();
        _scannedItems = _scanner.Scan(_monitors);
        ScannedItemsList.ItemsSource = _scannedItems;

        int movable = _scannedItems.Count(i => i.CanMoveToFolder);
        int folders = _scannedItems.Count(i => i.IsFolder);
        string displayWord = _monitors.Count == 1 ? "display" : "displays";
        ScanSubtitleText.Text = $"Found {_scannedItems.Count} desktop icons ({movable} sortable files, {folders} folders) across {_monitors.Count} {displayWord}.";
        SidebarMonitorsText.Text = _monitors.Count == 1 ? "1 display active" : $"{_monitors.Count} displays active";

        PopulateMonitorStrip();
        PopulateMonitorTargetCombo();

        AutoArrangeBanner.Visibility = _iconService.IsAutoArrangeEnabled()
            ? Visibility.Visible
            : Visibility.Collapsed;

        QuickRestoreBtn.Visibility = _snapshotService.HasLatestSnapshot()
            ? Visibility.Visible
            : Visibility.Collapsed;

        CategoryChipsPanel.Children.Clear();
        foreach (var group in _scannedItems.GroupBy(i => i.Category).OrderByDescending(g => g.Count()))
        {
            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(43, 43, 43)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(64, 64, 64)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 6),
                Child = new TextBlock
                {
                    Text = $"{group.Key}: {group.Count()}",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(212, 212, 212)),
                    FontWeight = FontWeights.Medium
                }
            };
            CategoryChipsPanel.Children.Add(badge);
        }

        StartInterviewBtn.IsEnabled = _scannedItems.Count > 0;
        Step1StatusText.Text = _scannedItems.Count > 0
            ? "Ready to build a personalized organization interview."
            : "No desktop icons detected (check if Desktop icons are hidden).";
    }

    private void PopulateMonitorStrip()
    {
        MonitorsStripPanel.Children.Clear();
        var vBounds = MonitorService.GetVirtualBoundsPx(_monitors);
        VirtualDesktopBoundsText.Text = $"Virtual desktop: {vBounds.Width}×{vBounds.Height} px (origin {vBounds.Left}, {vBounds.Top})";

        foreach (var mon in _monitors)
        {
            int countOnMon = _scannedItems.Count(i => i.MonitorIndex == mon.Index);

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(35, 35, 35)),
                BorderBrush = mon.IsPrimary
                    ? new SolidColorBrush(Color.FromArgb(140, 96, 205, 255))
                    : new SolidColorBrush(Color.FromRgb(64, 64, 64)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 8, 4)
            };

            var stack = new StackPanel();

            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock
            {
                Text = mon.ShortLabel,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });
            header.Children.Add(new TextBlock
            {
                Text = $"  •  {countOnMon} icon{(countOnMon == 1 ? "" : "s")}",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(96, 205, 255)),
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(header);

            stack.Children.Add(new TextBlock
            {
                Text = $"{mon.BoundsPx.Width}×{mon.BoundsPx.Height} @ {mon.ScalePercent}%  •  ({mon.BoundsPx.Left}, {mon.BoundsPx.Top})",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(150, 150, 150)),
                Margin = new Thickness(0, 2, 0, 0)
            });

            card.Child = stack;
            MonitorsStripPanel.Children.Add(card);
        }
    }

    private void PopulateMonitorTargetCombo()
    {
        _isUpdatingMonitorCombo = true;
        try
        {
            var options = new List<MonitorTargetOption>();
            if (_monitors.Count > 1)
            {
                options.Add(new MonitorTargetOption("Keep Per-Monitor", MonitorLayoutMode.KeepPerMonitor));
                options.Add(new MonitorTargetOption("Primary Display Only", MonitorLayoutMode.PrimaryOnly));
                options.Add(new MonitorTargetOption("Span Across Displays", MonitorLayoutMode.SpanAllMonitors));
                foreach (var mon in _monitors)
                    options.Add(new MonitorTargetOption($"All on {mon.ShortLabel}", MonitorLayoutMode.SpecificMonitor, mon.Index));
            }
            else
            {
                options.Add(new MonitorTargetOption("Primary Display", MonitorLayoutMode.PrimaryOnly));
            }

            MonitorTargetCombo.Items.Clear();
            int selectedIdx = 0;
            for (int i = 0; i < options.Count; i++)
            {
                var opt = options[i];
                MonitorTargetCombo.Items.Add(new ComboBoxItem { Content = opt.Label, Tag = opt });
                if (opt.Mode == _selectedMonitorTarget.Mode &&
                    opt.SpecificMonitorIndex == _selectedMonitorTarget.SpecificMonitorIndex)
                {
                    selectedIdx = i;
                }
            }

            MonitorTargetCombo.SelectedIndex = selectedIdx;
            _selectedMonitorTarget = options[selectedIdx];
            MonitorTargetCombo.IsEnabled = _monitors.Count > 1;
        }
        finally
        {
            _isUpdatingMonitorCombo = false;
        }
    }

    private void SetStep(int step)
    {
        _currentStep = step;
        if (step > _highestReachedStep)
            _highestReachedStep = step;

        Step1View.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2View.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3View.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
        Step4View.Visibility = step == 4 ? Visibility.Visible : Visibility.Collapsed;

        UpdateNavItem(NavBtn1, NavInd1, NavIcon1, NavText1, NavCheck1, step == 1, step > 1, true);
        UpdateNavItem(NavBtn2, NavInd2, NavIcon2, NavText2, NavCheck2, step == 2, step > 2, _questions.Count > 0 || _highestReachedStep >= 2);
        UpdateNavItem(NavBtn3, NavInd3, NavIcon3, NavText3, NavCheck3, step == 3, step > 3, _currentPlan is not null);
        UpdateNavItem(NavBtn4, NavInd4, NavIcon4, NavText4, NavCheck4, step == 4, false, _highestReachedStep >= 4);
    }

    private static void UpdateNavItem(
        Button btn,
        Border indicator,
        TextBlock icon,
        TextBlock label,
        TextBlock check,
        bool active,
        bool done,
        bool enabled)
    {
        btn.IsEnabled = enabled || active;
        btn.Background = active
            ? new SolidColorBrush(Color.FromArgb(26, 255, 255, 255))
            : Brushes.Transparent;
        indicator.Background = active
            ? new SolidColorBrush(Color.FromRgb(96, 205, 255))
            : Brushes.Transparent;
        icon.Foreground = active
            ? new SolidColorBrush(Color.FromRgb(96, 205, 255))
            : new SolidColorBrush(Color.FromRgb(160, 160, 160));
        label.Foreground = active
            ? Brushes.White
            : new SolidColorBrush(Color.FromRgb(200, 200, 200));
        label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        check.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
    }

    private void NavStep1_Click(object sender, RoutedEventArgs e) => SetStep(1);
    private void NavStep2_Click(object sender, RoutedEventArgs e) { if (_questions.Count > 0) SetStep(2); }
    private void NavStep3_Click(object sender, RoutedEventArgs e) { if (_currentPlan is not null) SetStep(3); }
    private void NavStep4_Click(object sender, RoutedEventArgs e) { if (_highestReachedStep >= 4) SetStep(4); }

    private void Rescan_Click(object sender, RoutedEventArgs e) => RefreshScan();

    private void ShowLoadingOverlay(string title, string initialStatus)
    {
        _switchToOfflineRequested = false;
        _llmCts?.Dispose();
        _llmCts = new CancellationTokenSource();

        LoadingTitleText.Text = title;
        LoadingProviderText.Text = ProviderPillText.Text;
        LoadingStatusText.Text = initialStatus;
        LoadingElapsedText.Text = "Elapsed: 0.0s";
        LoadingOverlay.Visibility = Visibility.Visible;

        var spin = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromMilliseconds(950)))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        LoadingSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, spin);

        _loadingStopwatch = Stopwatch.StartNew();
        _loadingTimer?.Stop();
        _loadingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _loadingTimer.Tick += (_, _) =>
        {
            if (_loadingStopwatch is not null)
                LoadingElapsedText.Text = $"Elapsed: {_loadingStopwatch.Elapsed.TotalSeconds:F1}s";
        };
        _loadingTimer.Start();
    }

    private void HideLoadingOverlay()
    {
        _loadingTimer?.Stop();
        _loadingTimer = null;
        _loadingStopwatch?.Stop();
        _loadingStopwatch = null;
        LoadingSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        LoadingOverlay.Visibility = Visibility.Collapsed;
        _llmCts?.Dispose();
        _llmCts = null;
    }

    private void LoadingCancel_Click(object sender, RoutedEventArgs e)
    {
        _switchToOfflineRequested = false;
        _llmCts?.Cancel();
    }

    private void LoadingSwitchOffline_Click(object sender, RoutedEventArgs e)
    {
        _switchToOfflineRequested = true;
        _llmCts?.Cancel();
    }

    private async void StartInterview_Click(object sender, RoutedEventArgs e)
    {
        StartInterviewBtn.IsEnabled = false;
        StartInterviewBtn.Content = "Generating Interview...";

        bool showOverlay = _settings.Provider != LlmProvider.OfflineSmart;
        if (showOverlay)
            ShowLoadingOverlay("Generating Tailored Interview...", $"Analyzing {_scannedItems.Count} desktop items...");

        try
        {
            var progress = new Progress<string>(msg => LoadingStatusText.Text = msg);
            List<InterviewQuestion> questions;
            string? notice;

            try
            {
                var ct = _llmCts?.Token ?? CancellationToken.None;
                var result = await _llmService.GenerateInterviewAsync(_scannedItems, _settings, progress, ct);
                questions = result.Questions;
                notice = result.Notice;
            }
            catch (OperationCanceledException)
            {
                if (_switchToOfflineRequested)
                {
                    questions = _llmService.GenerateOfflineInterview(_scannedItems);
                    notice = "Switched to Smart Offline interview.";
                }
                else
                {
                    return;
                }
            }

            _questions = questions;
            _answers.Clear();

            if (!string.IsNullOrWhiteSpace(notice))
            {
                InterviewNoticeText.Text = notice;
                InterviewNoticeBanner.Visibility = Visibility.Visible;
            }
            else
            {
                InterviewNoticeBanner.Visibility = Visibility.Collapsed;
            }

            BuildInterviewCards();
            SetStep(2);
        }
        finally
        {
            if (showOverlay) HideLoadingOverlay();
            StartInterviewBtn.IsEnabled = true;
            StartInterviewBtn.Content = "Start AI Interview";
        }
    }

    private void BuildInterviewCards()
    {
        QuestionsPanel.Children.Clear();

        foreach (var q in _questions)
        {
            var ans = new InterviewAnswer
            {
                QuestionId = q.Id,
                QuestionPrompt = q.Prompt
            };
            if (q.QuestionType == "single" && q.Options.Count > 0)
            {
                ans.SelectedOptions.Add(q.Options[0]);
            }
            else if (q.QuestionType == "multi" && q.Options.Count > 0)
            {
                // Pre-select recommended options
                foreach (var opt in q.Options)
                    ans.SelectedOptions.Add(opt);
            }
            _answers[q.Id] = ans;

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(43, 43, 43)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 56, 56)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(18, 15, 18, 15),
                Margin = new Thickness(0, 0, 0, 10)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = q.Prompt,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap
            });

            if (!string.IsNullOrWhiteSpace(q.Subtitle))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = q.Subtitle,
                    FontSize = 12.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(176, 176, 176)),
                    Margin = new Thickness(0, 3, 0, 10),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            if (q.QuestionType == "text")
            {
                var box = new TextBox
                {
                    Style = (Style)FindResource("DarkTextBox"),
                    AcceptsReturn = false,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                box.TextChanged += (_, _) => ans.CustomText = box.Text;
                stack.Children.Add(box);
            }
            else
            {
                var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                var buttonsForSingle = new List<ToggleButton>();

                foreach (var opt in q.Options)
                {
                    var pill = CreateOptionPill(opt, ans.SelectedOptions.Contains(opt));
                    if (q.QuestionType == "single")
                    {
                        buttonsForSingle.Add(pill);
                        pill.Click += (_, _) =>
                        {
                            foreach (var b in buttonsForSingle)
                            {
                                b.IsChecked = ReferenceEquals(b, pill);
                                StyleOptionPill(b);
                            }
                            ans.SelectedOptions.Clear();
                            ans.SelectedOptions.Add(opt);
                        };
                    }
                    else
                    {
                        pill.Click += (_, _) =>
                        {
                            if (pill.IsChecked == true)
                            {
                                if (!ans.SelectedOptions.Contains(opt))
                                    ans.SelectedOptions.Add(opt);
                            }
                            else
                            {
                                ans.SelectedOptions.Remove(opt);
                            }
                            StyleOptionPill(pill);
                        };
                    }

                    wrap.Children.Add(pill);
                }

                stack.Children.Add(wrap);
            }

            card.Child = stack;
            QuestionsPanel.Children.Add(card);
        }
    }

    private static ToggleButton CreateOptionPill(string label, bool isChecked)
    {
        var btn = new ToggleButton
        {
            Content = label,
            IsChecked = isChecked,
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(13, 7, 13, 7),
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(1)
        };

        var template = new ControlTemplate(typeof(ToggleButton));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        bd.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        bd.AppendChild(cp);
        template.VisualTree = bd;
        btn.Template = template;

        StyleOptionPill(btn);
        return btn;
    }

    private static void StyleOptionPill(ToggleButton btn)
    {
        if (btn.IsChecked == true)
        {
            btn.Background = new SolidColorBrush(Color.FromRgb(96, 205, 255));
            btn.BorderBrush = new SolidColorBrush(Color.FromRgb(96, 205, 255));
            btn.Foreground = Brushes.Black;
            btn.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            btn.Background = new SolidColorBrush(Color.FromRgb(54, 54, 54));
            btn.BorderBrush = new SolidColorBrush(Color.FromRgb(71, 71, 71));
            btn.Foreground = new SolidColorBrush(Color.FromRgb(220, 220, 220));
            btn.FontWeight = FontWeights.Normal;
        }
    }

    private void BackToScan_Click(object sender, RoutedEventArgs e) => SetStep(1);
    private void BackToInterview_Click(object sender, RoutedEventArgs e) => SetStep(2);

    private async void GeneratePlan_Click(object sender, RoutedEventArgs e)
    {
        GeneratePlanBtn.IsEnabled = false;
        GeneratePlanBtn.Content = "Designing Layout...";

        bool showOverlay = _settings.Provider != LlmProvider.OfflineSmart;
        if (showOverlay)
            ShowLoadingOverlay("Designing Spatial Blueprint...", $"Planning folders & zones for {_scannedItems.Count} items...");

        try
        {
            var answerList = _answers.Values.ToList();
            var progress = new Progress<string>(msg => LoadingStatusText.Text = msg);
            OrganizationPlan plan;

            try
            {
                var ct = _llmCts?.Token ?? CancellationToken.None;
                plan = await _llmService.GeneratePlanAsync(_scannedItems, answerList, _settings, progress, ct);
            }
            catch (OperationCanceledException)
            {
                if (_switchToOfflineRequested)
                {
                    plan = _llmService.GenerateOfflinePlan(_scannedItems, answerList);
                    plan.GeneratedByFallback = true;
                    plan.NoticeMessage = "Switched to Smart Offline planner.";
                }
                else
                {
                    return;
                }
            }

            _monitors = _monitorService.GetMonitors();
            PopulateMonitorTargetCombo();
            _currentPlan = plan;
            ReSolveCurrentPlan();
            SetStep(3);
        }
        finally
        {
            if (showOverlay) HideLoadingOverlay();
            GeneratePlanBtn.IsEnabled = true;
            GeneratePlanBtn.Content = "Generate Organization Plan";
        }
    }

    private void ReSolveCurrentPlan()
    {
        if (_currentPlan is null) return;
        var spacing = _iconService.GetIconSpacing();
        _layoutSolver.Solve(
            _currentPlan,
            _scannedItems,
            spacing,
            _monitors,
            _selectedMonitorTarget.Mode,
            _selectedMonitorTarget.SpecificMonitorIndex);
        PopulatePlanPreview(_currentPlan);
    }

    private void MonitorTargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingMonitorCombo) return;
        if (MonitorTargetCombo.SelectedItem is ComboBoxItem item && item.Tag is MonitorTargetOption opt)
        {
            _selectedMonitorTarget = opt;
            if (_currentPlan is not null)
                ReSolveCurrentPlan();
        }
    }

    private void DryRunCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_currentPlan is not null)
            DrawMiniMap();
    }

    private void PopulatePlanPreview(OrganizationPlan plan)
    {
        PlanTitleText.Text = $"Layout Preview — {plan.ThemeName}";
        PlanSummaryText.Text = plan.Summary;

        if (!string.IsNullOrWhiteSpace(plan.NoticeMessage))
        {
            PlanNoticeText.Text = plan.NoticeMessage;
            PlanNoticeBanner.Visibility = Visibility.Visible;
        }
        else
        {
            PlanNoticeBanner.Visibility = Visibility.Collapsed;
        }

        PlanCountsText.Text = $"{plan.FoldersToCreate.Count} New Folders • {plan.FileMoves.Count} Files to Sort • {plan.IconPlacements.Count} Icons Placed";
        MiniMapMonitorCountText.Text = _monitors.Count == 1
            ? "1 display"
            : $"{_monitors.Count} displays • {_selectedMonitorTarget.Label}";

        PlanDetailsPanel.Children.Clear();

        if (plan.FoldersToCreate.Count > 0)
        {
            AddSectionHeader("Folders to Create", "#60CDFF");
            foreach (var f in plan.FoldersToCreate)
                AddDetailRow(f.Name, _monitors.Count > 1 ? $"Display {f.TargetMonitorIndex} • {f.Zone}" : f.Zone);
        }

        if (plan.FileMoves.Count > 0)
        {
            AddSectionHeader("Files Sorted into Folders", "#6CCB5F");
            foreach (var m in plan.FileMoves)
                AddDetailRow(m.IconName, $"→ {m.TargetFolderName}");
        }

        if (plan.IconPlacements.Count > 0)
        {
            AddSectionHeader("Spatial Zone Placements", "#A78BFA");
            foreach (var p in plan.IconPlacements)
                AddDetailRow(p.IconName, _monitors.Count > 1 ? $"Display {p.TargetMonitorIndex} • {p.Zone}" : p.Zone);
        }

        DrawMiniMap();
    }

    private void AddSectionHeader(string title, string hexColor)
    {
        PlanDetailsPanel.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (SolidColorBrush)new BrushConverter().ConvertFromString(hexColor)!,
            Margin = new Thickness(0, 10, 0, 5)
        });
    }

    private void AddDetailRow(string left, string right)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var t1 = new TextBlock
        {
            Text = left,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(235, 235, 235)),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var t2 = new TextBlock
        {
            Text = right,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(150, 150, 150)),
            Margin = new Thickness(8, 0, 0, 0)
        };
        Grid.SetColumn(t2, 1);
        grid.Children.Add(t1);
        grid.Children.Add(t2);
        PlanDetailsPanel.Children.Add(grid);
    }

    private void MiniMapCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMiniMap();

    private void DrawMiniMap()
    {
        MiniMapCanvas.Children.Clear();
        if (_currentPlan is null) return;

        double w = MiniMapCanvas.ActualWidth;
        double h = MiniMapCanvas.ActualHeight;
        if (w < 40 || h < 40) return;

        if (_monitors.Count == 0)
            _monitors = _monitorService.GetMonitors();

        var vBounds = MonitorService.GetVirtualBoundsPx(_monitors);
        double vW = Math.Max(1, vBounds.Width);
        double vH = Math.Max(1, vBounds.Height);

        const double pad = 16.0;
        double availW = Math.Max(20, w - pad * 2);
        double availH = Math.Max(20, h - pad * 2);
        double scale = Math.Min(availW / vW, availH / vH);

        double offsetX = pad + (availW - vW * scale) / 2.0;
        double offsetY = pad + (availH - vH * scale) / 2.0;

        double MapX(double px) => offsetX + (px - vBounds.Left) * scale;
        double MapY(double py) => offsetY + (py - vBounds.Top) * scale;

        // 1. Draw each monitor frame and usable work area
        var activeTargetMonitors = new HashSet<int>();
        foreach (var f in _currentPlan.FoldersToCreate) activeTargetMonitors.Add(f.TargetMonitorIndex);
        foreach (var p in _currentPlan.IconPlacements) activeTargetMonitors.Add(p.TargetMonitorIndex);
        foreach (var m in _currentPlan.FileMoves) activeTargetMonitors.Add(m.TargetMonitorIndex);

        foreach (var mon in _monitors)
        {
            double mx = MapX(mon.BoundsPx.Left);
            double my = MapY(mon.BoundsPx.Top);
            double mw = Math.Max(24, mon.BoundsPx.Width * scale);
            double mh = Math.Max(18, mon.BoundsPx.Height * scale);
            bool hasTargets = activeTargetMonitors.Contains(mon.Index);

            var frame = new Border
            {
                Width = mw,
                Height = mh,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromRgb(32, 32, 32)),
                BorderBrush = hasTargets
                    ? new SolidColorBrush(Color.FromArgb(170, 96, 205, 255))
                    : new SolidColorBrush(Color.FromRgb(64, 64, 64)),
                BorderThickness = new Thickness(hasTargets ? 1.3 : 1.0),
                ToolTip = $"{mon.FriendlyLabel}\nWork area: {mon.WorkAreaPx.Width}×{mon.WorkAreaPx.Height} px"
            };
            Canvas.SetLeft(frame, mx);
            Canvas.SetTop(frame, my);
            MiniMapCanvas.Children.Add(frame);

            // Subtle usable work area inset (shows taskbar offset accurately)
            double wx = MapX(mon.WorkAreaPx.Left);
            double wy = MapY(mon.WorkAreaPx.Top);
            double ww = Math.Max(16, mon.WorkAreaPx.Width * scale);
            double wh = Math.Max(12, mon.WorkAreaPx.Height * scale);
            var workRect = new Rectangle
            {
                Width = ww,
                Height = wh,
                Fill = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)),
                Stroke = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
                StrokeThickness = 0.75,
                RadiusX = 2,
                RadiusY = 2,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(workRect, wx);
            Canvas.SetTop(workRect, wy);
            MiniMapCanvas.Children.Add(workRect);

            // Monitor badge label
            var label = new TextBlock
            {
                Text = mon.IsPrimary ? $"Display {mon.Index} • Primary" : $"Display {mon.Index}",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)),
                MaxWidth = Math.Max(20, mw - 12),
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(label, mx + 6);
            Canvas.SetTop(label, my + mh - 16);
            MiniMapCanvas.Children.Add(label);
        }

        Color ZoneColor(string zone)
        {
            if (_currentPlan.ZoneColors.TryGetValue(zone, out var hex))
            {
                try { return (Color)ColorConverter.ConvertFromString(hex); }
                catch { }
            }
            return Color.FromRgb(96, 205, 255);
        }

        bool dryRun = DryRunCheckBox.IsChecked == true;

        // 2. Draw flight trajectory lines (supports cross-monitor flights!)
        foreach (var p in _currentPlan.IconPlacements)
        {
            var c = ZoneColor(p.Zone);
            var line = new Line
            {
                X1 = MapX(p.SourceX),
                Y1 = MapY(p.SourceY),
                X2 = MapX(p.TargetX),
                Y2 = MapY(p.TargetY),
                Stroke = new SolidColorBrush(Color.FromArgb(70, c.R, c.G, c.B)),
                StrokeThickness = 1.1,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            };
            MiniMapCanvas.Children.Add(line);
        }

        foreach (var m in _currentPlan.FileMoves)
        {
            int dstX = dryRun ? m.DryRunTargetX : m.TargetX;
            int dstY = dryRun ? m.DryRunTargetY : m.TargetY;
            var line = new Line
            {
                X1 = MapX(m.SourceX),
                Y1 = MapY(m.SourceY),
                X2 = MapX(dstX),
                Y2 = MapY(dstY),
                Stroke = new SolidColorBrush(Color.FromArgb(80, 108, 203, 95)),
                StrokeThickness = 1.1,
                StrokeDashArray = new DoubleCollection { 2, 2 }
            };
            MiniMapCanvas.Children.Add(line);
        }

        // 3. Draw planned icon destinations
        foreach (var p in _currentPlan.IconPlacements)
        {
            var c = ZoneColor(p.Zone);
            var dot = new Ellipse
            {
                Width = 7.5,
                Height = 7.5,
                Fill = new SolidColorBrush(c),
                ToolTip = $"{p.IconName} (Display {p.TargetMonitorIndex} • {p.Zone})"
            };
            Canvas.SetLeft(dot, MapX(p.TargetX) - 3.75);
            Canvas.SetTop(dot, MapY(p.TargetY) - 3.75);
            MiniMapCanvas.Children.Add(dot);
        }

        if (dryRun)
        {
            foreach (var m in _currentPlan.FileMoves)
            {
                var dot = new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Fill = new SolidColorBrush(Color.FromRgb(108, 203, 95)),
                    ToolTip = $"{m.IconName} (Arrange Only • Display {m.TargetMonitorIndex})"
                };
                Canvas.SetLeft(dot, MapX(m.DryRunTargetX) - 3.5);
                Canvas.SetTop(dot, MapY(m.DryRunTargetY) - 3.5);
                MiniMapCanvas.Children.Add(dot);
            }
        }

        // 4. Draw folder targets
        foreach (var f in _currentPlan.FoldersToCreate)
        {
            var c = ZoneColor(f.Zone);
            var box = new Border
            {
                Width = 12,
                Height = 10,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromArgb(230, c.R, c.G, c.B)),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1),
                ToolTip = $"Folder: {f.Name} (Display {f.TargetMonitorIndex} • {f.Zone})"
            };
            Canvas.SetLeft(box, MapX(f.TargetX) - 6);
            Canvas.SetTop(box, MapY(f.TargetY) - 5);
            MiniMapCanvas.Children.Add(box);
        }
    }

    private async void ReleaseSwarm_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPlan is null) return;

        bool dryRun = DryRunCheckBox.IsChecked == true;
        var selectedTag = (ChoreographyCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "FlockAndSwoop";
        var style = Enum.TryParse<SwarmStyle>(selectedTag, out var parsedStyle) ? parsedStyle : SwarmStyle.FlockAndSwoop;

        // Capture full snapshot before moving anything
        var snapshot = _snapshotService.CreateFromItems(_scannedItems);

        // Minimize main window so user sees their desktop unobstructed
        WindowState = WindowState.Minimized;
        await Task.Delay(260);

        var overlay = new SwarmOverlayWindow(_currentPlan, style, dryRun, _iconService, snapshot);
        var (cancelled, movedCount, arrangedCount) = await overlay.RunAsync();

        // Persist snapshot so user can undo even after closing the app
        _snapshotService.SaveLatest(snapshot);

        // Restore main window to Step 4
        WindowState = WindowState.Normal;
        Activate();

        if (cancelled)
        {
            CompleteEmoji.Text = "\uE71A"; // Stop
            CompleteTitleText.Text = "Swarm Stopped Early";
            CompleteSummaryText.Text = "You pressed ESC to halt the swarm. Click Undo below to restore your original desktop layout.";
        }
        else if (dryRun)
        {
            CompleteEmoji.Text = "\uE73E"; // CheckMark
            CompleteTitleText.Text = "Icons Arranged by the Swarm!";
            CompleteSummaryText.Text = $"Arranged {arrangedCount} icons into spatial zones (no files were moved into folders). Click Undo anytime to restore.";
        }
        else
        {
            CompleteEmoji.Text = "\uE73E"; // CheckMark
            CompleteTitleText.Text = "Desktop Organized";
            CompleteSummaryText.Text = $"Sorted {movedCount} files into clean folders and arranged {arrangedCount} icons into spatial zones.";
        }

        SetStep(4);
    }

    private async void RestoreSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (!_snapshotService.HasLatestSnapshot())
        {
            MessageBox.Show("No saved desktop snapshot found yet.", "SwarmDesk", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var (filesRestored, iconsRestored) = await _snapshotService.RestoreLatestAsync(_iconService);
        RefreshScan();
        MessageBox.Show(
            $"Restored {filesRestored} moved files and {iconsRestored} desktop icon positions.",
            "Desktop Restored",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void OrganizeAgain_Click(object sender, RoutedEventArgs e)
    {
        RefreshScan();
        SetStep(1);
    }

    private async void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        _modalDrafts.Clear();
        foreach (LlmProvider p in Enum.GetValues<LlmProvider>())
        {
            _modalDrafts[p] = new ProviderDraft(_settings.GetApiKey(p), _settings.GetModel(p), _settings.GetBaseUrl(p));
        }

        _isKeyVisible = false;
        SettingsApiKeyPlainBox.Visibility = Visibility.Collapsed;
        SettingsApiKeyPasswordBox.Visibility = Visibility.Visible;
        ToggleKeyVisibilityBtn.Content = "Show";
        ModelFetchStatusText.Text = string.Empty;

        _modalActiveProvider = _settings.Provider;
        SelectProviderInCombo(_settings.Provider);
        LoadModalFieldsForProvider(_settings.Provider);

        SettingsModal.Visibility = Visibility.Visible;
        await RunLocalServerScanAsync();
    }

    private void SelectProviderInCombo(LlmProvider provider)
    {
        _isUpdatingModalFields = true;
        try
        {
            foreach (ComboBoxItem item in SettingsProviderCombo.Items)
            {
                if (item.Tag?.ToString() == provider.ToString())
                {
                    SettingsProviderCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _isUpdatingModalFields = false;
        }
    }

    private void SaveCurrentModalFieldsToDraft()
    {
        string key = _isKeyVisible ? SettingsApiKeyPlainBox.Text : SettingsApiKeyPasswordBox.Password;
        string model = SettingsModelCombo.Text?.Trim() ?? string.Empty;
        string baseUrl = SettingsBaseUrlBox.Text?.Trim() ?? string.Empty;
        _modalDrafts[_modalActiveProvider] = new ProviderDraft(key, model, baseUrl);
    }

    private void LoadModalFieldsForProvider(LlmProvider provider, List<string>? preloadedModels = null)
    {
        _isUpdatingModalFields = true;
        try
        {
            _modalActiveProvider = provider;
            var draft = _modalDrafts.TryGetValue(provider, out var d)
                ? d
                : new ProviderDraft(_settings.GetApiKey(provider), _settings.GetModel(provider), _settings.GetBaseUrl(provider));

            SettingsApiKeyPasswordBox.Password = draft.Key;
            SettingsApiKeyPlainBox.Text = draft.Key;
            SettingsBaseUrlBox.Text = draft.BaseUrl;

            SettingsModelCombo.Items.Clear();
            if (preloadedModels is not null)
            {
                foreach (var m in preloadedModels)
                    SettingsModelCombo.Items.Add(m);
            }
            else if (!string.IsNullOrWhiteSpace(draft.Model))
            {
                SettingsModelCombo.Items.Add(draft.Model);
            }

            SettingsModelCombo.Text = string.IsNullOrWhiteSpace(draft.Model) && preloadedModels is { Count: > 0 }
                ? preloadedModels[0]
                : draft.Model;

            bool needsKey = LlmSettings.RequiresApiKey(provider);
            SettingsApiKeyPasswordBox.IsEnabled = provider != LlmProvider.OfflineSmart && provider != LlmProvider.ClaudeCli;
            SettingsApiKeyPlainBox.IsEnabled = SettingsApiKeyPasswordBox.IsEnabled;
            ToggleKeyVisibilityBtn.IsEnabled = SettingsApiKeyPasswordBox.IsEnabled;

            SettingsBaseUrlLabel.Text = provider == LlmProvider.ClaudeCli
                ? "Claude CLI Path (auto-detected if blank)"
                : "Endpoint Base URL (optional override)";

            FetchModelsBtn.IsEnabled = provider != LlmProvider.OfflineSmart;
            UpdateKeyStatusHint(provider, draft.Key, needsKey);
        }
        finally
        {
            _isUpdatingModalFields = false;
        }
    }

    private void UpdateKeyStatusHint(LlmProvider provider, string currentTypedKey, bool needsKey)
    {
        var mutedBrush = new SolidColorBrush(Color.FromRgb(142, 142, 142));
        var successBrush = new SolidColorBrush(Color.FromRgb(108, 203, 95));
        var warnBrush = new SolidColorBrush(Color.FromRgb(252, 225, 0));
        var accentBrush = new SolidColorBrush(Color.FromRgb(96, 205, 255));

        if (provider == LlmProvider.OfflineSmart)
        {
            KeyStatusText.Text = "Offline Smart runs locally with zero API calls.";
            KeyStatusText.Foreground = mutedBrush;
            return;
        }

        if (provider == LlmProvider.ClaudeCli)
        {
            string? cli = LlmService.ResolveClaudeCliPath(SettingsBaseUrlBox.Text);
            KeyStatusText.Text = cli is not null
                ? $"Using installed Claude CLI: {cli}"
                : "claude.exe not found on PATH or %USERPROFILE%\\.local\\bin";
            KeyStatusText.Foreground = cli is not null ? successBrush : warnBrush;
            return;
        }

        if (!string.IsNullOrWhiteSpace(currentTypedKey))
        {
            KeyStatusText.Text = "Will be encrypted with Windows DPAPI (CurrentUser) when saved.";
            KeyStatusText.Foreground = successBrush;
            return;
        }

        string? envKey = SecretStore.GetEnvironmentApiKey(provider, out string? envName);
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            KeyStatusText.Text = $"Detected environment variable {envName} (leave blank to use env var).";
            KeyStatusText.Foreground = accentBrush;
            return;
        }

        if (!needsKey)
        {
            KeyStatusText.Text = "Optional for local servers (only needed if your local server requires auth).";
            KeyStatusText.Foreground = mutedBrush;
        }
        else
        {
            KeyStatusText.Text = $"No key saved yet. Enter a {provider} key (encrypted via Windows DPAPI) or set env var.";
            KeyStatusText.Foreground = warnBrush;
        }
    }

    private void SettingsProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingModalFields) return;
        if (SettingsProviderCombo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<LlmProvider>(item.Tag?.ToString(), out var newProvider))
        {
            SaveCurrentModalFieldsToDraft();
            ModelFetchStatusText.Text = string.Empty;
            LoadModalFieldsForProvider(newProvider);
        }
    }

    private void SettingsApiKeyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingModalFields) return;
        _isUpdatingModalFields = true;
        SettingsApiKeyPlainBox.Text = SettingsApiKeyPasswordBox.Password;
        _isUpdatingModalFields = false;
        UpdateKeyStatusHint(_modalActiveProvider, SettingsApiKeyPasswordBox.Password, LlmSettings.RequiresApiKey(_modalActiveProvider));
    }

    private void SettingsApiKeyPlainBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingModalFields) return;
        _isUpdatingModalFields = true;
        SettingsApiKeyPasswordBox.Password = SettingsApiKeyPlainBox.Text;
        _isUpdatingModalFields = false;
        UpdateKeyStatusHint(_modalActiveProvider, SettingsApiKeyPlainBox.Text, LlmSettings.RequiresApiKey(_modalActiveProvider));
    }

    private void ToggleKeyVisibility_Click(object sender, RoutedEventArgs e)
    {
        _isKeyVisible = !_isKeyVisible;
        if (_isKeyVisible)
        {
            SettingsApiKeyPlainBox.Text = SettingsApiKeyPasswordBox.Password;
            SettingsApiKeyPasswordBox.Visibility = Visibility.Collapsed;
            SettingsApiKeyPlainBox.Visibility = Visibility.Visible;
            ToggleKeyVisibilityBtn.Content = "Hide";
        }
        else
        {
            SettingsApiKeyPasswordBox.Password = SettingsApiKeyPlainBox.Text;
            SettingsApiKeyPlainBox.Visibility = Visibility.Collapsed;
            SettingsApiKeyPasswordBox.Visibility = Visibility.Visible;
            ToggleKeyVisibilityBtn.Content = "Show";
        }
    }

    private void ClearApiKey_Click(object sender, RoutedEventArgs e)
    {
        _isUpdatingModalFields = true;
        SettingsApiKeyPasswordBox.Password = string.Empty;
        SettingsApiKeyPlainBox.Text = string.Empty;
        _isUpdatingModalFields = false;
        UpdateKeyStatusHint(_modalActiveProvider, string.Empty, LlmSettings.RequiresApiKey(_modalActiveProvider));
    }

    private async void FetchModels_Click(object sender, RoutedEventArgs e)
    {
        FetchModelsBtn.IsEnabled = false;
        FetchModelsBtn.Content = "Fetching...";
        ModelFetchStatusText.Text = $"Querying {_modalActiveProvider} for available models...";
        ModelFetchStatusText.Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184));

        try
        {
            string typedKey = _isKeyVisible ? SettingsApiKeyPlainBox.Text : SettingsApiKeyPasswordBox.Password;
            string effectiveKey = !string.IsNullOrWhiteSpace(typedKey)
                ? typedKey.Trim()
                : (SecretStore.GetEnvironmentApiKey(_modalActiveProvider, out _) ?? string.Empty);

            string baseUrl = SettingsBaseUrlBox.Text?.Trim() ?? string.Empty;
            var (models, error) = await _llmService.FetchModelsAsync(_settings, _modalActiveProvider, baseUrl, effectiveKey);

            if (error is not null)
            {
                ModelFetchStatusText.Text = $"⚠ {error}";
                ModelFetchStatusText.Foreground = new SolidColorBrush(Color.FromRgb(251, 191, 36));
                return;
            }

            string currentModel = SettingsModelCombo.Text?.Trim() ?? string.Empty;
            SettingsModelCombo.Items.Clear();
            foreach (var m in models)
                SettingsModelCombo.Items.Add(m);

            if (!string.IsNullOrWhiteSpace(currentModel) && models.Contains(currentModel, StringComparer.OrdinalIgnoreCase))
                SettingsModelCombo.Text = currentModel;
            else if (models.Count > 0)
                SettingsModelCombo.Text = models[0];

            ModelFetchStatusText.Text = models.Count > 0
                ? $"✓ Fetched {models.Count} model(s)."
                : "No models returned by endpoint.";
            ModelFetchStatusText.Foreground = models.Count > 0
                ? new SolidColorBrush(Color.FromRgb(52, 211, 153))
                : new SolidColorBrush(Color.FromRgb(251, 191, 36));
        }
        finally
        {
            FetchModelsBtn.IsEnabled = _modalActiveProvider != LlmProvider.OfflineSmart;
            FetchModelsBtn.Content = "Fetch Models";
        }
    }

    private async void ScanLocalServers_Click(object sender, RoutedEventArgs e)
    {
        await RunLocalServerScanAsync();
    }

    private async Task RunLocalServerScanAsync()
    {
        ScanLocalServersBtn.IsEnabled = false;
        ScanLocalServersBtn.Content = "Scanning...";
        LocalScanStatusText.Text = "Probing Claude CLI, Ollama, LM Studio, llama.cpp, Jan, GPT4All, KoboldCpp...";
        DetectedServersPanel.Children.Clear();
        DetectedServersPanel.Visibility = Visibility.Collapsed;

        try
        {
            var servers = await _llmService.DetectLocalServersAsync();
            if (servers.Count == 0)
            {
                LocalScanStatusText.Text = "No local LLM servers or CLIs detected right now. Start Ollama / LM Studio / llama.cpp and rescan.";
                return;
            }

            LocalScanStatusText.Text = $"Found {servers.Count} local LLM tool(s) — click one to configure:";
            DetectedServersPanel.Visibility = Visibility.Visible;

            foreach (var srv in servers)
            {
                string label = srv.Models.Count > 0
                    ? $"{srv.DisplayName} ({srv.Models.Count})"
                    : srv.DisplayName;

                var chip = new Button
                {
                    Content = label,
                    Style = (Style)FindResource("SecondaryButton"),
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 4, 6, 0),
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.FromRgb(96, 205, 255)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(96, 205, 255))
                };

                chip.Click += (_, _) =>
                {
                    SaveCurrentModalFieldsToDraft();
                    string existingModel = _modalDrafts.TryGetValue(srv.Provider, out var d) ? d.Model : string.Empty;
                    string chosenModel = srv.Models.Contains(existingModel, StringComparer.OrdinalIgnoreCase)
                        ? existingModel
                        : (srv.Models.FirstOrDefault() ?? existingModel);
                    string existingKey = _modalDrafts.TryGetValue(srv.Provider, out var d2) ? d2.Key : string.Empty;

                    _modalDrafts[srv.Provider] = new ProviderDraft(existingKey, chosenModel, srv.BaseUrl);
                    SelectProviderInCombo(srv.Provider);
                    LoadModalFieldsForProvider(srv.Provider, srv.Models);
                    ModelFetchStatusText.Text = $"✓ Connected to {srv.DisplayName} ({srv.Models.Count} model(s) loaded).";
                    ModelFetchStatusText.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                };

                DetectedServersPanel.Children.Add(chip);
            }
        }
        finally
        {
            ScanLocalServersBtn.IsEnabled = true;
            ScanLocalServersBtn.Content = "Scan Local";
        }
    }

    private void CancelSettings_Click(object sender, RoutedEventArgs e)
    {
        SettingsModal.Visibility = Visibility.Collapsed;
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentModalFieldsToDraft();
        _settings.Provider = _modalActiveProvider;

        foreach (var kvp in _modalDrafts)
        {
            _settings.SetApiKey(kvp.Key, kvp.Value.Key);
            _settings.SetModel(kvp.Key, kvp.Value.Model);
            _settings.SetBaseUrl(kvp.Key, kvp.Value.BaseUrl);
        }

        _settingsService.Save(_settings);
        UpdateProviderBadge();
        SettingsModal.Visibility = Visibility.Collapsed;
    }

    private void UpdateProviderBadge()
    {
        string name = _settings.Provider switch
        {
            LlmProvider.Anthropic => "Claude API",
            LlmProvider.ClaudeCli => "Claude CLI",
            LlmProvider.Gemini => "Gemini",
            LlmProvider.OpenAI => "OpenAI",
            LlmProvider.Ollama => "Ollama",
            LlmProvider.LmStudio => "LM Studio",
            LlmProvider.OpenAICompatible => "Local LLM",
            _ => "Offline Smart"
        };

        string model = _settings.GetModel(_settings.Provider);
        ProviderPillText.Text = _settings.Provider == LlmProvider.OfflineSmart || string.IsNullOrWhiteSpace(model)
            ? name
            : $"{name} • {model}";
    }
}

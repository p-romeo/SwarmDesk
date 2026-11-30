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
    private AppThemePreference _modalOriginalTheme;
    private AppThemePreference _modalSelectedTheme;
    private readonly Dictionary<LlmProvider, ProviderDraft> _modalDrafts = new();
    private bool _isUpdatingModalFields;
    private bool _isUpdatingMonitorCombo;
    private bool _isKeyVisible;
    private bool _isClosed;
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
    private TaskCompletionSource<bool>? _dialogTcs;

    public MainWindow()
    {
        InitializeComponent();

        var workArea = SystemParameters.WorkArea;
        double maxW = Math.Max(400, workArea.Width - 32);
        double maxH = Math.Max(320, workArea.Height - 32);
        if (MinWidth > maxW) MinWidth = maxW;
        if (MinHeight > maxH) MinHeight = maxH;
        Width = Math.Min(1140, maxW);
        Height = Math.Min(750, maxH);

        _scanner = new DesktopScanner(_iconService, _monitorService);
        _settings = _settingsService.Load();
        UpdateProviderBadge();
        SetStep(1);
        Loaded += (_, _) => RefreshScan();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        ThemeService.Instance.ThemeChanged += OnThemeChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        ThemeService.Instance.ThemeChanged -= OnThemeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _dialogTcs?.TrySetResult(false);
        base.OnClosed(e);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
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

        if (ConfirmDialogOverlay.Visibility == Visibility.Visible)
        {
            ConfirmDialogOverlay.Visibility = Visibility.Collapsed;
            _dialogTcs?.TrySetResult(false);
            e.Handled = true;
            return;
        }

        if (SettingsModal.Visibility == Visibility.Visible)
        {
            CloseSettingsModal(revertTheme: true);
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
        ThemeService.Instance.ApplyWindowChrome(this);
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        void Apply()
        {
            if (_isClosed) return;
            ThemeService.Instance.ApplyWindowChrome(this);
            SetStep(_currentStep);
            if (_currentPlan is not null)
                DrawMiniMap();
            if (SettingsModal.Visibility == Visibility.Visible)
            {
                string key = _isKeyVisible ? SettingsApiKeyPlainBox.Text : SettingsApiKeyPasswordBox.Password;
                UpdateKeyStatusHint(_modalActiveProvider, key, LlmSettings.RequiresApiKey(_modalActiveProvider));
            }
        }

        if (Dispatcher.CheckAccess())
            Apply();
        else
            Dispatcher.BeginInvoke(Apply);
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
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            dot.SetResourceReference(Shape.FillProperty, "AccentBrush");

            var chipLabel = new TextBlock
            {
                Text = $"{group.Key}: {group.Count()}",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            chipLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

            var chipContent = new StackPanel { Orientation = Orientation.Horizontal };
            chipContent.Children.Add(dot);
            chipContent.Children.Add(chipLabel);

            var badge = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 6),
                Child = chipContent
            };
            badge.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
            badge.SetResourceReference(Border.BorderBrushProperty, "CardStrokeBrush");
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
                BorderThickness = new Thickness(mon.IsPrimary ? 1.5 : 1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 8, 4)
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundSecondaryBrush");
            card.SetResourceReference(Border.BorderBrushProperty, mon.IsPrimary ? "AccentBrush" : "CardStrokeBrush");

            var stack = new StackPanel();

            var header = new StackPanel { Orientation = Orientation.Horizontal };
            var titleTb = new TextBlock
            {
                Text = mon.ShortLabel,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            header.Children.Add(titleTb);

            var countTb = new TextBlock
            {
                Text = $"  •  {countOnMon} icon{(countOnMon == 1 ? "" : "s")}",
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            countTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            header.Children.Add(countTb);
            stack.Children.Add(header);

            var dimsTb = new TextBlock
            {
                Text = $"{mon.BoundsPx.Width}×{mon.BoundsPx.Height} @ {mon.ScalePercent}%  •  ({mon.BoundsPx.Left}, {mon.BoundsPx.Top})",
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            };
            dimsTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            stack.Children.Add(dimsTb);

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
        if (active)
        {
            btn.SetResourceReference(Control.BackgroundProperty, "NavItemActiveBrush");
            indicator.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        }
        else
        {
            btn.ClearValue(Control.BackgroundProperty);
            indicator.Background = Brushes.Transparent;
            icon.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        }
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
        LoadingCancelBtn.Focus();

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
                var result = await _llmService.GenerateInterviewAsync(_scannedItems, _settings, progress, ct).WaitAsync(ct);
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
                Style = (Style)FindResource("SettingsCard"),
                Padding = new Thickness(18, 15, 18, 15),
                Margin = new Thickness(0, 0, 0, 10)
            };

            var stack = new StackPanel();
            var promptTb = new TextBlock
            {
                Text = q.Prompt,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            promptTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            stack.Children.Add(promptTb);

            if (!string.IsNullOrWhiteSpace(q.Subtitle))
            {
                var subtitleTb = new TextBlock
                {
                    Text = q.Subtitle,
                    FontSize = 12.5,
                    Margin = new Thickness(0, 3, 0, 10),
                    TextWrapping = TextWrapping.Wrap
                };
                subtitleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
                stack.Children.Add(subtitleTb);
            }

            if (q.QuestionType == "text")
            {
                var box = new TextBox
                {
                    Style = (Style)FindResource("FluentTextBox"),
                    AcceptsReturn = false,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                box.TextChanged += (_, _) => ans.CustomText = box.Text;
                stack.Children.Add(box);
            }
            else
            {
                var wrap = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                var buttonsForSingle = new List<ToggleButton>();
                bool isSyncingSingle = false;

                foreach (var opt in q.Options)
                {
                    var pill = CreateOptionPill(opt, ans.SelectedOptions.Contains(opt));
                    if (q.QuestionType == "single")
                    {
                        buttonsForSingle.Add(pill);
                        pill.Checked += (_, _) =>
                        {
                            if (isSyncingSingle) return;
                            isSyncingSingle = true;
                            try
                            {
                                foreach (var b in buttonsForSingle)
                                {
                                    if (!ReferenceEquals(b, pill))
                                        b.IsChecked = false;
                                }
                                ans.SelectedOptions.Clear();
                                ans.SelectedOptions.Add(opt);
                            }
                            finally
                            {
                                isSyncingSingle = false;
                            }
                        };
                        pill.Unchecked += (_, _) =>
                        {
                            if (isSyncingSingle) return;
                            if (ans.SelectedOptions.Count == 1 && ans.SelectedOptions[0] == opt)
                            {
                                isSyncingSingle = true;
                                try { pill.IsChecked = true; }
                                finally { isSyncingSingle = false; }
                            }
                        };
                    }
                    else
                    {
                        pill.Checked += (_, _) =>
                        {
                            if (!ans.SelectedOptions.Contains(opt))
                                ans.SelectedOptions.Add(opt);
                        };
                        pill.Unchecked += (_, _) =>
                        {
                            ans.SelectedOptions.Remove(opt);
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

    private ToggleButton CreateOptionPill(string label, bool isChecked)
    {
        return new ToggleButton
        {
            Style = (Style)FindResource("OptionPillStyle"),
            Content = new TextBlock
            {
                Text = label,
                TextWrapping = TextWrapping.Wrap
            },
            IsChecked = isChecked
        };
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
                plan = await _llmService.GeneratePlanAsync(_scannedItems, answerList, _settings, progress, ct).WaitAsync(ct);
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
            AddSectionHeader("Folders to Create", "AccentBrush");
            foreach (var f in plan.FoldersToCreate)
                AddDetailRow(f.Name, _monitors.Count > 1 ? $"Display {f.TargetMonitorIndex} • {f.Zone}" : f.Zone);
        }

        if (plan.FileMoves.Count > 0)
        {
            AddSectionHeader("Files Sorted into Folders", "SuccessBrush");
            foreach (var m in plan.FileMoves)
                AddDetailRow(m.IconName, $"→ {m.TargetFolderName}");
        }

        if (plan.IconPlacements.Count > 0)
        {
            AddSectionHeader("Spatial Zone Placements", "PurpleAccentBrush");
            foreach (var p in plan.IconPlacements)
                AddDetailRow(p.IconName, _monitors.Count > 1 ? $"Display {p.TargetMonitorIndex} • {p.Zone}" : p.Zone);
        }

        DrawMiniMap();
    }

    private void AddSectionHeader(string title, string brushResourceKey)
    {
        var tb = new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 10, 0, 5)
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, brushResourceKey);
        PlanDetailsPanel.Children.Add(tb);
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
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        t1.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        var t2 = new TextBlock
        {
            Text = right,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 150,
            Margin = new Thickness(8, 0, 0, 0)
        };
        t2.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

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

        bool isDark = ThemeService.Instance.IsDark;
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
                BorderThickness = new Thickness(hasTargets ? 1.5 : 1.0),
                ToolTip = $"{mon.FriendlyLabel}\nWork area: {mon.WorkAreaPx.Width}×{mon.WorkAreaPx.Height} px"
            };
            frame.SetResourceReference(Border.BackgroundProperty, "MiniMapMonitorFillBrush");
            frame.SetResourceReference(Border.BorderBrushProperty, hasTargets ? "AccentBrush" : "MiniMapMonitorStrokeBrush");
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
                Fill = new SolidColorBrush(isDark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(14, 0, 95, 184)),
                StrokeThickness = 0.75,
                RadiusX = 2,
                RadiusY = 2,
                IsHitTestVisible = false
            };
            workRect.SetResourceReference(Shape.StrokeProperty, "MiniMapWorkAreaStrokeBrush");
            Canvas.SetLeft(workRect, wx);
            Canvas.SetTop(workRect, wy);
            MiniMapCanvas.Children.Add(workRect);

            // Monitor badge label
            var label = new TextBlock
            {
                Text = mon.IsPrimary ? $"Display {mon.Index} • Primary" : $"Display {mon.Index}",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                MaxWidth = Math.Max(20, mw - 12),
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Canvas.SetLeft(label, mx + 6);
            Canvas.SetTop(label, my + mh - 16);
            MiniMapCanvas.Children.Add(label);
        }

        Color ZoneColor(string zone)
        {
            Color baseColor = isDark ? Color.FromRgb(96, 205, 255) : Color.FromRgb(0, 95, 184);
            if (_currentPlan.ZoneColors.TryGetValue(zone, out var hex))
            {
                try { baseColor = (Color)ColorConverter.ConvertFromString(hex); }
                catch { }
            }

            if (!isDark)
            {
                double lum = (0.2126 * baseColor.R + 0.7152 * baseColor.G + 0.0722 * baseColor.B) / 255.0;
                if (lum > 0.35)
                {
                    baseColor = Color.FromRgb(
                        (byte)Math.Clamp((int)(baseColor.R * 0.56), 0, 255),
                        (byte)Math.Clamp((int)(baseColor.G * 0.56), 0, 255),
                        (byte)Math.Clamp((int)(baseColor.B * 0.56), 0, 255));
                }
            }

            return baseColor;
        }

        Color moveColor = (TryFindResource("SuccessBrush") as SolidColorBrush)?.Color
            ?? (isDark ? Color.FromRgb(108, 203, 95) : Color.FromRgb(15, 123, 15));

        bool dryRun = DryRunCheckBox.IsChecked == true;
        byte lineAlpha = isDark ? (byte)85 : (byte)135;
        byte moveAlpha = isDark ? (byte)95 : (byte)145;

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
                Stroke = new SolidColorBrush(Color.FromArgb(lineAlpha, c.R, c.G, c.B)),
                StrokeThickness = 1.15,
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
                Stroke = new SolidColorBrush(Color.FromArgb(moveAlpha, moveColor.R, moveColor.G, moveColor.B)),
                StrokeThickness = 1.15,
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
                StrokeThickness = 0.75,
                ToolTip = $"{p.IconName} (Display {p.TargetMonitorIndex} • {p.Zone})"
            };
            dot.SetResourceReference(Shape.StrokeProperty, "MiniMapMonitorFillBrush");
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
                    Fill = new SolidColorBrush(moveColor),
                    StrokeThickness = 0.75,
                    ToolTip = $"{m.IconName} (Arrange Only • Display {m.TargetMonitorIndex})"
                };
                dot.SetResourceReference(Shape.StrokeProperty, "MiniMapMonitorFillBrush");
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
                Background = new SolidColorBrush(Color.FromArgb(235, c.R, c.G, c.B)),
                BorderThickness = new Thickness(1),
                ToolTip = $"Folder: {f.Name} (Display {f.TargetMonitorIndex} • {f.Zone})"
            };
            box.SetResourceReference(Border.BorderBrushProperty, "TextPrimaryBrush");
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
            CompleteIconBadge.SetResourceReference(Border.BackgroundProperty, "WarningSurfaceBrush");
            CompleteIconBadge.SetResourceReference(Border.BorderBrushProperty, "WarningBorderBrush");
            CompleteEmoji.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            CompleteStatusBadge.SetResourceReference(Border.BackgroundProperty, "WarningSurfaceBrush");
            CompleteStatusBadge.SetResourceReference(Border.BorderBrushProperty, "WarningBorderBrush");
            CompleteStatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            CompleteStatusLabel.Text = "Stopped";

            CompleteEmoji.Text = "\uE71A"; // Stop
            CompleteTitleText.Text = "Swarm Stopped Early";
            CompleteSummaryText.Text = "You pressed ESC to halt the swarm. Click Undo below to restore your original desktop layout.";
        }
        else if (dryRun)
        {
            ApplyStep4SuccessStyle("Arranged");
            CompleteEmoji.Text = "\uE73E"; // CheckMark
            CompleteTitleText.Text = "Icons Arranged by the Swarm!";
            CompleteSummaryText.Text = $"Arranged {arrangedCount} icons into spatial zones (no files were moved into folders). Click Undo anytime to restore.";
        }
        else
        {
            ApplyStep4SuccessStyle("Completed");
            CompleteEmoji.Text = "\uE73E"; // CheckMark
            CompleteTitleText.Text = "Desktop Organized";
            CompleteSummaryText.Text = $"Sorted {movedCount} files into clean folders and arranged {arrangedCount} icons into spatial zones.";
        }

        SetStep(4);
    }

    private void ApplyStep4SuccessStyle(string badgeLabel)
    {
        CompleteIconBadge.SetResourceReference(Border.BackgroundProperty, "SuccessSurfaceBrush");
        CompleteIconBadge.SetResourceReference(Border.BorderBrushProperty, "SuccessBorderBrush");
        CompleteEmoji.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
        CompleteStatusBadge.SetResourceReference(Border.BackgroundProperty, "SuccessSurfaceBrush");
        CompleteStatusBadge.SetResourceReference(Border.BorderBrushProperty, "SuccessBorderBrush");
        CompleteStatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
        CompleteStatusLabel.Text = badgeLabel;
    }

    public Task<bool> ShowFluentDialogAsync(
        string title,
        string message,
        string primaryText = "OK",
        string? secondaryText = null,
        string glyph = "\uE946",
        bool isWarning = false,
        bool isSuccess = false)
    {
        _dialogTcs?.TrySetResult(false);
        var tcs = new TaskCompletionSource<bool>();
        _dialogTcs = tcs;

        DialogTitleText.Text = title;
        DialogMessageText.Text = message;
        DialogIconText.Text = glyph;
        DialogPrimaryBtn.Content = primaryText;

        if (!string.IsNullOrWhiteSpace(secondaryText))
        {
            DialogSecondaryBtn.Content = secondaryText;
            DialogSecondaryBtn.Visibility = Visibility.Visible;
        }
        else
        {
            DialogSecondaryBtn.Visibility = Visibility.Collapsed;
        }

        if (isSuccess)
        {
            DialogIconBadge.SetResourceReference(Border.BackgroundProperty, "SuccessSurfaceBrush");
            DialogIconBadge.SetResourceReference(Border.BorderBrushProperty, "SuccessBorderBrush");
            DialogIconText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
        }
        else if (isWarning)
        {
            DialogIconBadge.SetResourceReference(Border.BackgroundProperty, "WarningSurfaceBrush");
            DialogIconBadge.SetResourceReference(Border.BorderBrushProperty, "WarningBorderBrush");
            DialogIconText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
        }
        else
        {
            DialogIconBadge.SetResourceReference(Border.BackgroundProperty, "ControlFillBrush");
            DialogIconBadge.SetResourceReference(Border.BorderBrushProperty, "CardStrokeBrush");
            DialogIconText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        }

        ConfirmDialogOverlay.Visibility = Visibility.Visible;
        DialogPrimaryBtn.Focus();
        return tcs.Task;
    }

    private void DialogPrimaryBtn_Click(object sender, RoutedEventArgs e)
    {
        ConfirmDialogOverlay.Visibility = Visibility.Collapsed;
        _dialogTcs?.TrySetResult(true);
    }

    private void DialogSecondaryBtn_Click(object sender, RoutedEventArgs e)
    {
        ConfirmDialogOverlay.Visibility = Visibility.Collapsed;
        _dialogTcs?.TrySetResult(false);
    }

    private async void RestoreSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (!_snapshotService.HasLatestSnapshot())
        {
            await ShowFluentDialogAsync(
                "SwarmDesk",
                "No saved desktop snapshot found yet.",
                "OK",
                glyph: "\uE946");
            return;
        }

        bool confirmed = await ShowFluentDialogAsync(
            "Restore Desktop Snapshot?",
            "This will move any SwarmDesk-sorted files back to their original locations, remove empty SwarmDesk folders, and restore saved desktop icon positions.",
            primaryText: "Restore",
            secondaryText: "Cancel",
            glyph: "\uE7A7",
            isWarning: true);

        if (!confirmed)
            return;

        var (filesRestored, iconsRestored) = await _snapshotService.RestoreLatestAsync(_iconService);
        RefreshScan();
        await ShowFluentDialogAsync(
            "Desktop Restored",
            $"Restored {filesRestored} moved files and {iconsRestored} desktop icon positions.",
            "OK",
            glyph: "\uE73E",
            isSuccess: true);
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

        _modalOriginalTheme = ThemeService.Instance.Preference;
        _modalSelectedTheme = _modalOriginalTheme;
        SelectThemeInCombo(_modalSelectedTheme);

        _modalActiveProvider = _settings.Provider;
        SelectProviderInCombo(_settings.Provider);
        LoadModalFieldsForProvider(_settings.Provider);

        SettingsModal.Visibility = Visibility.Visible;
        SettingsThemeCombo.Focus();
        await RunLocalServerScanAsync();
    }

    private void SelectThemeInCombo(AppThemePreference preference)
    {
        _isUpdatingModalFields = true;
        try
        {
            foreach (ComboBoxItem item in SettingsThemeCombo.Items)
            {
                if (item.Tag?.ToString() == preference.ToString())
                {
                    SettingsThemeCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _isUpdatingModalFields = false;
        }
    }

    private void SettingsThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingModalFields) return;
        if (SettingsThemeCombo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<AppThemePreference>(item.Tag?.ToString(), out var pref))
        {
            _modalSelectedTheme = pref;
            ThemeService.Instance.ApplyTheme(pref);
        }
    }

    private void CloseSettingsModal(bool revertTheme)
    {
        SettingsModal.Visibility = Visibility.Collapsed;
        if (revertTheme && ThemeService.Instance.Preference != _modalOriginalTheme)
        {
            ThemeService.Instance.ApplyTheme(_modalOriginalTheme);
        }
        SettingsNavBtn.Focus();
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
        if (provider == LlmProvider.OfflineSmart)
        {
            KeyStatusText.Text = "Offline Smart runs locally with zero API calls.";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            return;
        }

        if (provider == LlmProvider.ClaudeCli)
        {
            string? cli = LlmService.ResolveClaudeCliPath(SettingsBaseUrlBox.Text);
            KeyStatusText.Text = cli is not null
                ? $"Using installed Claude CLI: {cli}"
                : "claude.exe not found on PATH or %USERPROFILE%\\.local\\bin";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, cli is not null ? "SuccessBrush" : "WarningBrush");
            return;
        }

        if (!string.IsNullOrWhiteSpace(currentTypedKey))
        {
            KeyStatusText.Text = "Will be encrypted with Windows DPAPI (CurrentUser) when saved.";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
            return;
        }

        string? envKey = SecretStore.GetEnvironmentApiKey(provider, out string? envName);
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            KeyStatusText.Text = $"Detected environment variable {envName} (leave blank to use env var).";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            return;
        }

        if (!needsKey)
        {
            KeyStatusText.Text = "Optional for local servers (only needed if your local server requires auth).";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        }
        else
        {
            KeyStatusText.Text = $"No key saved yet. Enter a {provider} key (encrypted via Windows DPAPI) or set env var.";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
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
        ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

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
                ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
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
            ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, models.Count > 0 ? "SuccessBrush" : "WarningBrush");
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
                    FontSize = 11.5
                };
                chip.SetResourceReference(Control.ForegroundProperty, "AccentBrush");
                chip.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");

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
                    ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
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
        CloseSettingsModal(revertTheme: true);
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentModalFieldsToDraft();
        _settings.Provider = _modalActiveProvider;
        _settings.Theme = _modalSelectedTheme;

        foreach (var kvp in _modalDrafts)
        {
            _settings.SetApiKey(kvp.Key, kvp.Value.Key);
            _settings.SetModel(kvp.Key, kvp.Value.Model);
            _settings.SetBaseUrl(kvp.Key, kvp.Value.BaseUrl);
        }

        _settingsService.Save(_settings);
        ThemeService.Instance.ApplyTheme(_settings.Theme);
        UpdateProviderBadge();
        CloseSettingsModal(revertTheme: false);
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

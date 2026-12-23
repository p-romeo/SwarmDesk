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
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using SwarmDesk.Models;
using SwarmDesk.Overlay;
using SwarmDesk.Services;
using Wpf.Ui;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using ThemeService = SwarmDesk.Services.ThemeService;

namespace SwarmDesk.UI;

public partial class MainWindow : FluentWindow
{
    private readonly DesktopIconService _iconService = new();
    private readonly MonitorService _monitorService = new();
    private readonly DesktopScanner _scanner;
    private readonly LayoutSolver _layoutSolver = new();
    private readonly LlmService _llmService = new();
    private readonly SettingsService _settingsService = new();
    private readonly SnapshotService _snapshotService = new();
    private readonly QuickOrganizeService _quickOrganizeService = new();
    private readonly SystemTrayService _trayService = new();
    private readonly ContentDialogService _contentDialogService = new();

    private sealed record ProviderDraft(string Key, string Model, string BaseUrl);
    private sealed record MonitorTargetOption(string Label, MonitorLayoutMode Mode, int SpecificMonitorIndex = 1);

    private LlmSettings _settings;
    private LlmProvider _modalActiveProvider;
    private AppThemePreference _modalOriginalTheme;
    private AppThemePreference _modalSelectedTheme;
    private readonly Dictionary<LlmProvider, ProviderDraft> _modalDrafts = new();
    private List<OrganizationRule> _modalRulesDraft = new();
    private bool _isUpdatingModalFields;
    private bool _isUpdatingMonitorCombo;
    private bool _isUpdatingSwarmCombos;
    private bool _isClosed;
    private bool _forceExit;
    private int _currentStep = 1;
    private int _highestReachedStep = 1;
    private List<MonitorInfo> _monitors = new();
    private MonitorTargetOption _selectedMonitorTarget = new("Keep Per-Monitor", MonitorLayoutMode.KeepPerMonitor);
    private List<DesktopItem> _scannedItems = new();
    private string _scanSearchQuery = string.Empty;
    private string? _activeFilterKey;
    private List<InterviewQuestion> _questions = new();
    private readonly Dictionary<string, InterviewAnswer> _answers = new();
    private OrganizationPlan? _currentPlan;

    private CancellationTokenSource? _llmCts;
    private bool _switchToOfflineRequested;
    private DispatcherTimer? _loadingTimer;
    private Stopwatch? _loadingStopwatch;
    private ContentDialog? _activeDialog;
    private int _localScanGeneration;

    public MainWindow() : this(startMinimizedToTray: false)
    {
    }

    public MainWindow(bool startMinimizedToTray)
    {
        InitializeComponent();

        _contentDialogService.SetDialogHost(RootContentDialogPresenter);

        var workArea = SystemParameters.WorkArea;
        double maxW = Math.Max(400, workArea.Width - 32);
        double maxH = Math.Max(320, workArea.Height - 32);
        if (MinWidth > maxW) MinWidth = maxW;
        if (MinHeight > maxH) MinHeight = maxH;
        Width = Math.Min(1140, maxW);
        Height = Math.Min(750, maxH);

        _scanner = new DesktopScanner(_iconService, _monitorService);
        _settings = _settingsService.Load();
        ApplySavedSwarmSelectors();
        WireSystemTray();
        if (_settings.EnableSystemTray || startMinimizedToTray)
            EnsureSystemTrayVisible();

        UpdateProviderBadge();
        SetStep(1);
        Loaded += (_, _) => RefreshScan();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        ThemeService.Instance.ThemeChanged += OnThemeChanged;
    }

    public void EnsureSystemTrayVisible()
    {
        _trayService.Show("SwarmDesk — AI Desktop Organizer");
    }

    private void WireSystemTray()
    {
        _trayService.OpenRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            Show();
            WindowState = WindowState.Normal;
            Activate();
        });

        _trayService.QuickOrganizeRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            _ = ExecuteQuickOrganizeAsync(dryRunOverride: false, autoLaunch: true);
        });

        _trayService.QuickArrangeOnlyRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            _ = ExecuteQuickOrganizeAsync(dryRunOverride: true, autoLaunch: true);
        });

        _trayService.RestoreSnapshotRequested += () => Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            Show();
            WindowState = WindowState.Normal;
            Activate();
            RestoreSnapshot_Click(this, new RoutedEventArgs());
        });

        _trayService.ExitRequested += () => Dispatcher.BeginInvoke(() =>
        {
            _forceExit = true;
            Close();
        });
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceExit && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            EnsureSystemTrayVisible();
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _loadingTimer?.Stop();
        _llmCts?.Cancel();
        _trayService.Dispose();
        ThemeService.Instance.ThemeChanged -= OnThemeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        try { _activeDialog?.Hide(); } catch { }
        base.OnClosed(e);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed) return;
            _monitors = _monitorService.GetMonitors();
            SidebarMonitorsText.Text = _monitors.Count == 1 ? "1 display" : $"{_monitors.Count} displays";
            PopulateMonitorStrip();
            PopulateMonitorTargetCombo();
            if (_currentPlan is not null)
                ReSolveCurrentPlan();
        });
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        if (_activeDialog is not null)
        {
            _activeDialog.Hide();
            e.Handled = true;
            return;
        }

        if (SettingsView.Visibility == Visibility.Visible)
        {
            CloseSettingsView(revertTheme: true);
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
            if (SettingsView.Visibility == Visibility.Visible)
            {
                UpdateKeyStatusHint(_modalActiveProvider, SettingsApiKeyPasswordBox.Password, LlmSettings.RequiresApiKey(_modalActiveProvider));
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
        _scannedItems = _scanner.Scan(_monitors, _settings);

        int movable = _scannedItems.Count(i => i.CanMoveToFolder && !i.IsPinned);
        int folders = _scannedItems.Count(i => i.IsFolder);
        int pinned = _scannedItems.Count(i => i.IsPinned);
        int stale = _scannedItems.Count(i => i.IsStaleInstaller);
        int broken = _scannedItems.Count(i => i.IsBrokenShortcut);
        string displayWord = _monitors.Count == 1 ? "display" : "displays";

        var extras = new List<string>();
        if (pinned > 0) extras.Add($"{pinned} pinned");
        if (stale > 0) extras.Add($"{stale} stale installer{(stale == 1 ? "" : "s")}");
        if (broken > 0) extras.Add($"{broken} broken shortcut{(broken == 1 ? "" : "s")}");
        string extraSuffix = extras.Count > 0 ? $" • {string.Join(", ", extras)}" : string.Empty;

        ScanSubtitleText.Text = $"Found {_scannedItems.Count} desktop icons ({movable} sortable files, {folders} folders) across {_monitors.Count} {displayWord}{extraSuffix}.";
        SidebarMonitorsText.Text = _monitors.Count == 1 ? "1 display" : $"{_monitors.Count} displays";

        PopulateMonitorStrip();
        PopulateMonitorTargetCombo();

        AutoArrangeBanner.IsOpen = _iconService.IsAutoArrangeEnabled();

        QuickRestoreBtn.Visibility = _snapshotService.HasLatestSnapshot()
            ? Visibility.Visible
            : Visibility.Collapsed;

        QuickOrganizeBtn.IsEnabled = _scannedItems.Count > 0;
        var savedProfile = _quickOrganizeService.LoadProfile();
        QuickOrganizeBtn.ToolTip = savedProfile is not null
            ? $"Skip interview & apply saved \"{savedProfile.ThemeName}\" layout ({savedProfile.SwarmStyle}, {savedProfile.SwarmSpeed})"
            : "Skip interview & build a one-click Smart Offline plan with your custom rules and pinned icons";

        RebuildFilterChips();
        ApplyScanFilter();

        StartInterviewBtn.IsEnabled = _scannedItems.Count > 0;
        Step1StatusText.Text = _scannedItems.Count > 0
            ? "Ready to build a personalized organization interview — or click Quick Organize to jump straight to Preview."
            : "No desktop icons detected (check if Desktop icons are hidden).";
    }

    private void RebuildFilterChips()
    {
        CategoryChipsPanel.Children.Clear();

        void AddChip(string key, string label, string dotBrushKey)
        {
            bool isSelected = string.Equals(_activeFilterKey, key, StringComparison.OrdinalIgnoreCase);

            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            dot.SetResourceReference(Shape.FillProperty, dotBrushKey);

            var chipLabel = new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            chipLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

            var chipContent = new StackPanel { Orientation = Orientation.Horizontal };
            chipContent.Children.Add(dot);
            chipContent.Children.Add(chipLabel);

            var badge = new Border
            {
                BorderThickness = new Thickness(isSelected ? 1.5 : 1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                Child = chipContent,
                ToolTip = isSelected ? "Click to clear filter" : $"Click to filter by {label}"
            };
            badge.SetResourceReference(Border.BackgroundProperty, isSelected ? "ControlFillColorSecondaryBrush" : "CardBackgroundFillColorDefaultBrush");
            badge.SetResourceReference(Border.BorderBrushProperty, isSelected ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");
            badge.MouseLeftButtonUp += (_, _) =>
            {
                _activeFilterKey = isSelected ? null : key;
                RebuildFilterChips();
                ApplyScanFilter();
            };

            CategoryChipsPanel.Children.Add(badge);
        }

        foreach (var group in _scannedItems.GroupBy(i => i.Category).OrderByDescending(g => g.Count()))
        {
            AddChip($"cat:{group.Key}", $"{group.Key}: {group.Count()}", "AccentFillColorDefaultBrush");
        }

        int pinnedCount = _scannedItems.Count(i => i.IsPinned);
        if (pinnedCount > 0)
            AddChip("special:pinned", $"Pinned: {pinnedCount}", "AccentFillColorDefaultBrush");

        int staleCount = _scannedItems.Count(i => i.IsStaleInstaller);
        if (staleCount > 0)
            AddChip("special:stale", $"Stale Installers: {staleCount}", "SystemFillColorCautionBrush");

        int brokenCount = _scannedItems.Count(i => i.IsBrokenShortcut);
        if (brokenCount > 0)
            AddChip("special:broken", $"Broken .lnk: {brokenCount}", "SystemFillColorCautionBrush");

        int clusteredCount = _scannedItems.Count(i => !string.IsNullOrWhiteSpace(i.ProjectCluster));
        if (clusteredCount > 0)
            AddChip("special:clustered", $"Clustered: {clusteredCount}", "SystemFillColorSuccessBrush");
    }

    private void ApplyScanFilter()
    {
        IEnumerable<DesktopItem> query = _scannedItems;

        if (!string.IsNullOrEmpty(_activeFilterKey))
        {
            if (_activeFilterKey.StartsWith("cat:", StringComparison.OrdinalIgnoreCase) &&
                Enum.TryParse<ItemCategory>(_activeFilterKey.Substring(4), out var cat))
            {
                query = query.Where(i => i.Category == cat);
            }
            else if (_activeFilterKey == "special:pinned")
            {
                query = query.Where(i => i.IsPinned);
            }
            else if (_activeFilterKey == "special:stale")
            {
                query = query.Where(i => i.IsStaleInstaller);
            }
            else if (_activeFilterKey == "special:broken")
            {
                query = query.Where(i => i.IsBrokenShortcut);
            }
            else if (_activeFilterKey == "special:clustered")
            {
                query = query.Where(i => !string.IsNullOrWhiteSpace(i.ProjectCluster));
            }
        }

        if (!string.IsNullOrWhiteSpace(_scanSearchQuery))
        {
            string q = _scanSearchQuery.Trim();
            query = query.Where(i =>
                i.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Extension.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Category.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(i.ProjectCluster) && i.ProjectCluster.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(i.StatusBadge) && i.StatusBadge.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        var filtered = query.ToList();
        ScannedItemsList.ItemsSource = null;
        ScannedItemsList.ItemsSource = filtered;

        bool hasFilter = !string.IsNullOrWhiteSpace(_scanSearchQuery) || !string.IsNullOrEmpty(_activeFilterKey);
        ScanFilterSummaryText.Text = hasFilter
            ? $"Showing {filtered.Count} of {_scannedItems.Count}"
            : $"{_scannedItems.Count} item{(_scannedItems.Count == 1 ? "" : "s")}";
        ClearFilterBtn.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScanSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _scanSearchQuery = ScanSearchBox.Text ?? string.Empty;
        ApplyScanFilter();
    }

    private void ClearScanFilter_Click(object sender, RoutedEventArgs e)
    {
        _activeFilterKey = null;
        _scanSearchQuery = string.Empty;
        ScanSearchBox.Text = string.Empty;
        RebuildFilterChips();
        ApplyScanFilter();
    }

    private void TogglePinItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is DesktopItem item)
        {
            item.IsPinned = !item.IsPinned;
            _settings.SetIconPinned(item.DisplayName, item.IsPinned);
            _settingsService.Save(_settings);

            RebuildFilterChips();
            ApplyScanFilter();

            if (_currentPlan is not null)
            {
                var placement = _currentPlan.IconPlacements.FirstOrDefault(p =>
                    p.IconName.Equals(item.DisplayName, StringComparison.OrdinalIgnoreCase));
                if (placement is not null)
                {
                    PlanEditorService.SetPlacementPinned(placement, item.IsPinned);
                    ReSolveCurrentPlan();
                }
            }
        }
    }

    private async void QuickOrganize_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteQuickOrganizeAsync(dryRunOverride: null, autoLaunch: false);
    }

    private async Task ExecuteQuickOrganizeAsync(bool? dryRunOverride, bool autoLaunch)
    {
        if (_scannedItems.Count == 0)
            RefreshScan();
        if (_scannedItems.Count == 0)
            return;

        _monitors = _monitorService.GetMonitors();
        var profile = _quickOrganizeService.LoadProfile();
        if (profile is not null)
        {
            _selectedMonitorTarget = new MonitorTargetOption(
                profile.MonitorLayoutMode.ToString(),
                profile.MonitorLayoutMode,
                profile.SpecificMonitorIndex);
            PopulateMonitorTargetCombo();
            SelectComboTag(ChoreographyCombo, profile.SwarmStyle.ToString());
            SelectComboTag(SpeedCombo, profile.SwarmSpeed.ToString());
            SelectComboTag(CursorThemeCombo, profile.CursorTheme.ToString());
            SelectComboTag(TrailStyleCombo, profile.TrailStyle.ToString());
            DryRunToggleSwitch.IsChecked = dryRunOverride ?? profile.DryRun;
        }
        else if (dryRunOverride.HasValue)
        {
            DryRunToggleSwitch.IsChecked = dryRunOverride.Value;
        }

        var spacing = _iconService.GetIconSpacing();
        _currentPlan = _quickOrganizeService.BuildQuickPlan(
            _scannedItems,
            _settings,
            profile,
            _monitors,
            spacing,
            dryRunOverride: dryRunOverride);

        PopulatePlanPreview(_currentPlan);
        SetStep(3);

        if (autoLaunch)
        {
            await LaunchSwarmAsync();
        }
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
            card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorSecondaryBrush");
            card.SetResourceReference(Border.BorderBrushProperty, mon.IsPrimary ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");

            var stack = new StackPanel();

            var header = new StackPanel { Orientation = Orientation.Horizontal };
            var titleTb = new TextBlock
            {
                Text = mon.ShortLabel,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            header.Children.Add(titleTb);

            var countTb = new TextBlock
            {
                Text = $"  •  {countOnMon} icon{(countOnMon == 1 ? "" : "s")}",
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            countTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            header.Children.Add(countTb);
            stack.Children.Add(header);

            var dimsTb = new TextBlock
            {
                Text = $"{mon.BoundsPx.Width}×{mon.BoundsPx.Height} @ {mon.ScalePercent}%  •  ({mon.BoundsPx.Left}, {mon.BoundsPx.Top})",
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            };
            dimsTb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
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

        UpdateNavItem(NavBtn1, NavInd1, NavText1, NavCheck1, step == 1, step > 1, true);
        UpdateNavItem(NavBtn2, NavInd2, NavText2, NavCheck2, step == 2, step > 2, _questions.Count > 0 || _highestReachedStep >= 2);
        UpdateNavItem(NavBtn3, NavInd3, NavText3, NavCheck3, step == 3, step > 3, _currentPlan is not null);
        UpdateNavItem(NavBtn4, NavInd4, NavText4, NavCheck4, step == 4, false, _highestReachedStep >= 4);
    }

    private static void UpdateNavItem(
        Wpf.Ui.Controls.Button btn,
        Border indicator,
        TextBlock label,
        SymbolIcon check,
        bool active,
        bool done,
        bool enabled)
    {
        btn.IsEnabled = enabled || active;
        btn.Appearance = active ? ControlAppearance.Secondary : ControlAppearance.Transparent;
        if (active)
        {
            indicator.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        }
        else
        {
            indicator.Background = Brushes.Transparent;
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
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
                    questions = _llmService.GenerateOfflineInterview(_scannedItems, _settings);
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
                InterviewNoticeBanner.Message = notice;
                InterviewNoticeBanner.IsOpen = true;
            }
            else
            {
                InterviewNoticeBanner.Message = string.Empty;
                InterviewNoticeBanner.IsOpen = false;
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
                foreach (var opt in q.Options)
                    ans.SelectedOptions.Add(opt);
            }
            _answers[q.Id] = ans;

            var card = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(18, 15, 18, 15),
                Margin = new Thickness(0, 0, 0, 10)
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");

            var stack = new StackPanel();
            var promptTb = new TextBlock
            {
                Text = q.Prompt,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            promptTb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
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
                subtitleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                stack.Children.Add(subtitleTb);
            }

            if (q.QuestionType == "text")
            {
                var box = new Wpf.Ui.Controls.TextBox
                {
                    PlaceholderText = "Optional — leave blank to let the swarm handle everything automatically.",
                    AcceptsReturn = false,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                box.TextChanged += (_, _) => ans.CustomText = box.Text;
                stack.Children.Add(box);
            }
            else if (q.QuestionType == "single")
            {
                var optionsPanel = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
                string groupName = $"interview_{q.Id}";
                foreach (var opt in q.Options)
                {
                    var rb = new RadioButton
                    {
                        GroupName = groupName,
                        Content = new TextBlock { Text = opt, TextWrapping = TextWrapping.Wrap },
                        IsChecked = ans.SelectedOptions.Contains(opt),
                        Margin = new Thickness(0, 4, 0, 4)
                    };
                    rb.Checked += (_, _) =>
                    {
                        ans.SelectedOptions.Clear();
                        ans.SelectedOptions.Add(opt);
                    };
                    optionsPanel.Children.Add(rb);
                }
                stack.Children.Add(optionsPanel);
            }
            else
            {
                var optionsPanel = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };
                foreach (var opt in q.Options)
                {
                    var cb = new CheckBox
                    {
                        Content = new TextBlock { Text = opt, TextWrapping = TextWrapping.Wrap },
                        IsChecked = ans.SelectedOptions.Contains(opt),
                        Margin = new Thickness(0, 4, 0, 4)
                    };
                    cb.Checked += (_, _) =>
                    {
                        if (!ans.SelectedOptions.Contains(opt))
                            ans.SelectedOptions.Add(opt);
                    };
                    cb.Unchecked += (_, _) =>
                    {
                        ans.SelectedOptions.Remove(opt);
                    };
                    optionsPanel.Children.Add(cb);
                }
                stack.Children.Add(optionsPanel);
            }

            card.Child = stack;
            QuestionsPanel.Children.Add(card);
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
                plan = await _llmService.GeneratePlanAsync(_scannedItems, answerList, _settings, progress, ct).WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                if (_switchToOfflineRequested)
                {
                    plan = _llmService.GenerateOfflinePlan(_scannedItems, answerList, _settings);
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

    private void DryRunToggleSwitch_Changed(object sender, RoutedEventArgs e)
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
            PlanNoticeBanner.Message = plan.NoticeMessage;
            PlanNoticeBanner.IsOpen = true;
        }
        else
        {
            PlanNoticeBanner.Message = string.Empty;
            PlanNoticeBanner.IsOpen = false;
        }

        int pinnedCount = plan.IconPlacements.Count(p => p.IsPinned);
        string pinnedSuffix = pinnedCount > 0 ? $" • {pinnedCount} Pinned" : string.Empty;
        PlanCountsText.Text = $"{plan.FoldersToCreate.Count} New Folders • {plan.FileMoves.Count} Files to Sort • {plan.IconPlacements.Count} Icons Placed{pinnedSuffix}";
        MiniMapMonitorCountText.Text = _monitors.Count == 1
            ? "1 display"
            : $"{_monitors.Count} displays • {_selectedMonitorTarget.Label}";

        PlanDetailsPanel.Children.Clear();

        if (plan.FoldersToCreate.Count > 0)
        {
            AddSectionHeader("Folders to Create (rename or change zone)", "AccentTextFillColorPrimaryBrush");
            foreach (var f in plan.FoldersToCreate.ToList())
                AddEditableFolderRow(plan, f);
        }

        if (plan.FileMoves.Count > 0)
        {
            AddSectionHeader("Files Sorted into Folders (click × to keep on desktop)", "SystemFillColorSuccessBrush");
            foreach (var m in plan.FileMoves.ToList())
                AddEditableMoveRow(plan, m);
        }

        if (plan.IconPlacements.Count > 0)
        {
            AddSectionHeader("Spatial Zone Placements (tweak zone or pin)", "SystemAccentColorPrimaryBrush");
            foreach (var p in plan.IconPlacements.ToList())
                AddEditablePlacementRow(plan, p);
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

    private ComboBox BuildZoneComboBox(string currentZone, Action<string> onSelected)
    {
        var combo = new ComboBox
        {
            FontSize = 11,
            MinWidth = 98,
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center
        };

        string normalized = LayoutSolver.NormalizeZone(currentZone);
        int selectedIdx = 0;
        for (int i = 0; i < PlanEditorService.ValidZones.Length; i++)
        {
            string z = PlanEditorService.ValidZones[i];
            combo.Items.Add(new ComboBoxItem { Content = z, Tag = z });
            if (z.Equals(normalized, StringComparison.OrdinalIgnoreCase))
                selectedIdx = i;
        }

        combo.SelectedIndex = selectedIdx;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem ci && ci.Tag is string newZone)
                onSelected(newZone);
        };
        return combo;
    }

    private void AddEditableFolderRow(OrganizationPlan plan, PlannedFolder folder)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameTb = new TextBlock
        {
            Text = folder.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        nameTb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        var renameBtn = new Wpf.Ui.Controls.Button
        {
            Appearance = ControlAppearance.Transparent,
            Padding = new Thickness(5, 3, 5, 3),
            Margin = new Thickness(4, 0, 4, 0),
            ToolTip = $"Rename folder \"{folder.Name}\"",
            Content = new SymbolIcon { Symbol = SymbolRegular.Edit16, FontSize = 12 }
        };
        renameBtn.Click += async (_, _) => await PromptRenameFolderAsync(plan, folder);

        var zoneCombo = BuildZoneComboBox(folder.Zone, newZone =>
        {
            PlanEditorService.SetFolderZone(folder, newZone);
            ReSolveCurrentPlan();
        });

        Grid.SetColumn(nameTb, 0);
        Grid.SetColumn(renameBtn, 1);
        Grid.SetColumn(zoneCombo, 2);
        grid.Children.Add(nameTb);
        grid.Children.Add(renameBtn);
        grid.Children.Add(zoneCombo);
        PlanDetailsPanel.Children.Add(grid);
    }

    private async Task PromptRenameFolderAsync(OrganizationPlan plan, PlannedFolder folder)
    {
        var inputBox = new Wpf.Ui.Controls.TextBox
        {
            Text = folder.Name,
            PlaceholderText = "Enter new folder name..."
        };

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = $"Rename \"{folder.Name}\" and update all files assigned to it:",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });
        panel.Children.Add(inputBox);

        _activeDialog?.Hide();
        var dialog = new ContentDialog
        {
            Title = "Rename Planned Folder",
            Content = panel,
            PrimaryButtonText = "Rename",
            PrimaryButtonAppearance = ControlAppearance.Primary,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        _activeDialog = dialog;
        try
        {
            var result = await _contentDialogService.ShowAsync(dialog, CancellationToken.None);
            if (result == ContentDialogResult.Primary &&
                PlanEditorService.RenameFolder(plan, folder, inputBox.Text, _scannedItems))
            {
                ReSolveCurrentPlan();
            }
        }
        finally
        {
            if (ReferenceEquals(_activeDialog, dialog))
                _activeDialog = null;
        }
    }

    private void AddEditableMoveRow(OrganizationPlan plan, PlannedFileMove move)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var t1 = new TextBlock
        {
            Text = move.IconName,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        t1.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        var t2 = new TextBlock
        {
            Text = $"→ {move.TargetFolderName}",
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 128,
            Margin = new Thickness(6, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = string.IsNullOrWhiteSpace(move.MatchedRuleName)
                ? $"Move into {move.TargetFolderName}"
                : $"Matched custom rule: {move.MatchedRuleName}"
        };
        t2.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        var excludeBtn = new Wpf.Ui.Controls.Button
        {
            Appearance = ControlAppearance.Transparent,
            Padding = new Thickness(5, 2, 5, 2),
            ToolTip = $"Keep \"{move.IconName}\" on desktop instead of moving into {move.TargetFolderName}",
            Content = new SymbolIcon { Symbol = SymbolRegular.Dismiss16, FontSize = 11 }
        };
        excludeBtn.Click += (_, _) =>
        {
            PlanEditorService.ExcludeFileMove(plan, move);
            ReSolveCurrentPlan();
        };

        Grid.SetColumn(t1, 0);
        Grid.SetColumn(t2, 1);
        Grid.SetColumn(excludeBtn, 2);
        grid.Children.Add(t1);
        grid.Children.Add(t2);
        grid.Children.Add(excludeBtn);
        PlanDetailsPanel.Children.Add(grid);
    }

    private void AddEditablePlacementRow(OrganizationPlan plan, PlannedIconPlacement placement)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var t1 = new TextBlock
        {
            Text = placement.IconName,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        t1.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        UIElement zoneControl;
        if (placement.IsPinned)
        {
            var pinnedBadge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(6, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(1)
            };
            pinnedBadge.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            pinnedBadge.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
            var pinnedLabel = new TextBlock { Text = "Pinned", FontSize = 11, FontWeight = FontWeights.SemiBold };
            pinnedLabel.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            pinnedBadge.Child = pinnedLabel;
            zoneControl = pinnedBadge;
        }
        else
        {
            zoneControl = BuildZoneComboBox(placement.Zone, newZone =>
            {
                PlanEditorService.SetPlacementZone(placement, newZone);
                ReSolveCurrentPlan();
            });
        }

        var pinBtn = new Wpf.Ui.Controls.Button
        {
            Appearance = placement.IsPinned ? ControlAppearance.Primary : ControlAppearance.Transparent,
            Padding = new Thickness(5, 3, 5, 3),
            Margin = new Thickness(4, 0, 0, 0),
            ToolTip = placement.IsPinned ? "Unpin icon so the swarm can move it" : "Pin icon at its current position",
            Content = new SymbolIcon { Symbol = SymbolRegular.Pin16, FontSize = 11 }
        };
        pinBtn.Click += (_, _) =>
        {
            bool nextPinned = !placement.IsPinned;
            PlanEditorService.SetPlacementPinned(placement, nextPinned);
            _settings.SetIconPinned(placement.IconName, nextPinned);
            _settingsService.Save(_settings);

            var scannedMatch = _scannedItems.FirstOrDefault(i =>
                i.DisplayName.Equals(placement.IconName, StringComparison.OrdinalIgnoreCase));
            if (scannedMatch is not null)
                scannedMatch.IsPinned = nextPinned;

            ReSolveCurrentPlan();
        };

        Grid.SetColumn(t1, 0);
        Grid.SetColumn(zoneControl, 1);
        Grid.SetColumn(pinBtn, 2);
        grid.Children.Add(t1);
        grid.Children.Add(zoneControl);
        grid.Children.Add(pinBtn);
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
            frame.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            frame.SetResourceReference(Border.BorderBrushProperty, hasTargets ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush");
            Canvas.SetLeft(frame, mx);
            Canvas.SetTop(frame, my);
            MiniMapCanvas.Children.Add(frame);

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
            workRect.SetResourceReference(Shape.StrokeProperty, "DividerStrokeColorDefaultBrush");
            Canvas.SetLeft(workRect, wx);
            Canvas.SetTop(workRect, wy);
            MiniMapCanvas.Children.Add(workRect);

            var label = new TextBlock
            {
                Text = mon.IsPrimary ? $"Display {mon.Index} • Primary" : $"Display {mon.Index}",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                MaxWidth = Math.Max(20, mw - 12),
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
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

        Color moveColor = (TryFindResource("SystemFillColorSuccessBrush") as SolidColorBrush)?.Color
            ?? (isDark ? Color.FromRgb(108, 203, 95) : Color.FromRgb(15, 123, 15));
        Color pinColor = isDark ? Color.FromRgb(251, 191, 36) : Color.FromRgb(180, 110, 0);

        bool dryRun = DryRunToggleSwitch.IsChecked == true;
        byte lineAlpha = isDark ? (byte)85 : (byte)135;
        byte moveAlpha = isDark ? (byte)95 : (byte)145;

        foreach (var p in _currentPlan.IconPlacements)
        {
            if (p.IsPinned)
                continue;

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

        foreach (var p in _currentPlan.IconPlacements)
        {
            if (p.IsPinned)
            {
                var ring = new Ellipse
                {
                    Width = 9.5,
                    Height = 9.5,
                    Fill = Brushes.Transparent,
                    Stroke = new SolidColorBrush(pinColor),
                    StrokeThickness = 2.0,
                    ToolTip = $"{p.IconName} (Pinned in place • Display {p.TargetMonitorIndex})"
                };
                Canvas.SetLeft(ring, MapX(p.TargetX) - 4.75);
                Canvas.SetTop(ring, MapY(p.TargetY) - 4.75);
                MiniMapCanvas.Children.Add(ring);
                continue;
            }

            var c = ZoneColor(p.Zone);
            var dot = new Ellipse
            {
                Width = 7.5,
                Height = 7.5,
                Fill = new SolidColorBrush(c),
                StrokeThickness = 0.75,
                ToolTip = $"{p.IconName} (Display {p.TargetMonitorIndex} • {p.Zone})"
            };
            dot.SetResourceReference(Shape.StrokeProperty, "CardBackgroundFillColorDefaultBrush");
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
                dot.SetResourceReference(Shape.StrokeProperty, "CardBackgroundFillColorDefaultBrush");
                Canvas.SetLeft(dot, MapX(m.DryRunTargetX) - 3.5);
                Canvas.SetTop(dot, MapY(m.DryRunTargetY) - 3.5);
                MiniMapCanvas.Children.Add(dot);
            }
        }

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
            box.SetResourceReference(Border.BorderBrushProperty, "TextFillColorPrimaryBrush");
            Canvas.SetLeft(box, MapX(f.TargetX) - 6);
            Canvas.SetTop(box, MapY(f.TargetY) - 5);
            MiniMapCanvas.Children.Add(box);
        }
    }

    private void ApplySavedSwarmSelectors()
    {
        _isUpdatingSwarmCombos = true;
        try
        {
            SelectComboTag(ChoreographyCombo, _settings.DefaultSwarmStyle.ToString());
            SelectComboTag(SpeedCombo, _settings.DefaultSwarmSpeed.ToString());
            SelectComboTag(CursorThemeCombo, _settings.CursorTheme.ToString());
            SelectComboTag(TrailStyleCombo, _settings.TrailStyle.ToString());
        }
        finally
        {
            _isUpdatingSwarmCombos = false;
        }
    }

    private static void SelectComboTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    private SwarmStyle GetSelectedSwarmStyle()
    {
        var tag = (ChoreographyCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "FlockAndSwoop";
        return Enum.TryParse<SwarmStyle>(tag, out var parsed) ? parsed : SwarmStyle.FlockAndSwoop;
    }

    private SwarmSpeed GetSelectedSwarmSpeed()
    {
        var tag = (SpeedCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Balanced";
        return Enum.TryParse<SwarmSpeed>(tag, out var parsed) ? parsed : SwarmSpeed.Balanced;
    }

    private SwarmCursorTheme GetSelectedCursorTheme()
    {
        var tag = (CursorThemeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "AuroraNeon";
        return Enum.TryParse<SwarmCursorTheme>(tag, out var parsed) ? parsed : SwarmCursorTheme.AuroraNeon;
    }

    private SwarmTrailStyle GetSelectedTrailStyle()
    {
        var tag = (TrailStyleCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Ribbon";
        return Enum.TryParse<SwarmTrailStyle>(tag, out var parsed) ? parsed : SwarmTrailStyle.Ribbon;
    }

    private void SwarmOptionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSwarmCombos || _settings is null) return;
        _settings.DefaultSwarmStyle = GetSelectedSwarmStyle();
        _settings.DefaultSwarmSpeed = GetSelectedSwarmSpeed();
        _settings.CursorTheme = GetSelectedCursorTheme();
        _settings.TrailStyle = GetSelectedTrailStyle();
        _settingsService.Save(_settings);
    }

    private async void ReleaseSwarm_Click(object sender, RoutedEventArgs e)
    {
        await LaunchSwarmAsync();
    }

    private async Task LaunchSwarmAsync()
    {
        if (_currentPlan is null) return;

        bool dryRun = DryRunToggleSwitch.IsChecked == true;
        var style = GetSelectedSwarmStyle();
        var speed = GetSelectedSwarmSpeed();
        var cursorTheme = GetSelectedCursorTheme();
        var trailStyle = GetSelectedTrailStyle();

        // Persist last organization profile for one-click Quick Organize & CLI automation
        _quickOrganizeService.SaveProfile(new LastOrganizationProfile
        {
            ThemeName = _currentPlan.ThemeName,
            Answers = _answers.Values.ToList(),
            MonitorLayoutMode = _selectedMonitorTarget.Mode,
            SpecificMonitorIndex = _selectedMonitorTarget.SpecificMonitorIndex,
            DryRun = dryRun,
            SwarmStyle = style,
            SwarmSpeed = speed,
            CursorTheme = cursorTheme,
            TrailStyle = trailStyle
        });

        var snapshot = _snapshotService.CreateFromItems(_scannedItems);

        WindowState = WindowState.Minimized;
        await Task.Delay(260);

        var overlay = new SwarmOverlayWindow(_currentPlan, style, dryRun, _iconService, snapshot, speed, cursorTheme, trailStyle);
        var (cancelled, movedCount, arrangedCount) = await overlay.RunAsync();

        _snapshotService.SaveLatest(snapshot);

        Show();
        WindowState = WindowState.Normal;
        Activate();

        if (cancelled)
        {
            CompleteIconBadge.SetResourceReference(Border.BackgroundProperty, "SystemFillColorCautionBackgroundBrush");
            CompleteIconBadge.SetResourceReference(Border.BorderBrushProperty, "SystemFillColorCautionBrush");
            CompleteSymbolIcon.SetResourceReference(Control.ForegroundProperty, "SystemFillColorCautionBrush");
            CompleteStatusBadge.SetResourceReference(Border.BackgroundProperty, "SystemFillColorCautionBackgroundBrush");
            CompleteStatusBadge.SetResourceReference(Border.BorderBrushProperty, "SystemFillColorCautionBrush");
            CompleteStatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
            CompleteStatusLabel.Text = "Stopped";

            CompleteSymbolIcon.Symbol = SymbolRegular.Warning24;
            CompleteTitleText.Text = "Swarm Stopped Early";
            CompleteSummaryText.Text = "You pressed ESC to halt the swarm. Click Undo below to restore your original desktop layout.";
        }
        else if (dryRun)
        {
            ApplyStep4SuccessStyle("Arranged");
            CompleteSymbolIcon.Symbol = SymbolRegular.Checkmark24;
            CompleteTitleText.Text = "Icons Arranged by the Swarm!";
            CompleteSummaryText.Text = $"Arranged {arrangedCount} icons into spatial zones (no files were moved into folders). Click Undo anytime to restore.";
        }
        else
        {
            ApplyStep4SuccessStyle("Completed");
            CompleteSymbolIcon.Symbol = SymbolRegular.Checkmark24;
            CompleteTitleText.Text = "Desktop Organized";
            CompleteSummaryText.Text = $"Sorted {movedCount} files into clean folders and arranged {arrangedCount} icons into spatial zones.";
        }

        SetStep(4);
    }

    private void ApplyStep4SuccessStyle(string badgeLabel)
    {
        CompleteIconBadge.SetResourceReference(Border.BackgroundProperty, "SystemFillColorSuccessBackgroundBrush");
        CompleteIconBadge.SetResourceReference(Border.BorderBrushProperty, "SystemFillColorSuccessBrush");
        CompleteSymbolIcon.SetResourceReference(Control.ForegroundProperty, "SystemFillColorSuccessBrush");
        CompleteStatusBadge.SetResourceReference(Border.BackgroundProperty, "SystemFillColorSuccessBackgroundBrush");
        CompleteStatusBadge.SetResourceReference(Border.BorderBrushProperty, "SystemFillColorSuccessBrush");
        CompleteStatusLabel.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorSuccessBrush");
        CompleteStatusLabel.Text = badgeLabel;
    }

    public async Task<bool> ShowFluentDialogAsync(
        string title,
        string message,
        string primaryText = "OK",
        string? secondaryText = null,
        string glyph = "\uE946",
        bool isWarning = false,
        bool isSuccess = false)
    {
        _activeDialog?.Hide();

        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14
            },
            PrimaryButtonText = primaryText,
            PrimaryButtonAppearance = isWarning ? ControlAppearance.Caution : ControlAppearance.Primary,
            CloseButtonText = string.IsNullOrWhiteSpace(secondaryText) ? string.Empty : secondaryText,
            DefaultButton = ContentDialogButton.Primary
        };

        _activeDialog = dialog;
        try
        {
            var result = await _contentDialogService.ShowAsync(dialog, CancellationToken.None);
            return result == ContentDialogResult.Primary;
        }
        finally
        {
            if (ReferenceEquals(_activeDialog, dialog))
                _activeDialog = null;
        }
    }

    private async void RestoreSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (!_snapshotService.HasLatestSnapshot())
        {
            await ShowFluentDialogAsync(
                "SwarmDesk",
                "No saved desktop snapshot found yet.",
                "OK");
            return;
        }

        bool confirmed = await ShowFluentDialogAsync(
            "Restore Desktop Snapshot?",
            "This will move any SwarmDesk-sorted files back to their original locations, remove empty SwarmDesk folders, and restore saved desktop icon positions.",
            primaryText: "Restore",
            secondaryText: "Cancel",
            isWarning: true);

        if (!confirmed)
            return;

        var (filesRestored, iconsRestored) = await _snapshotService.RestoreLatestAsync(_iconService);
        RefreshScan();
        await ShowFluentDialogAsync(
            "Desktop Restored",
            $"Restored {filesRestored} moved files and {iconsRestored} desktop icon positions.",
            "OK",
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

        ModelFetchStatusText.Text = "Choose or type a model identifier";
        ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        _modalOriginalTheme = ThemeService.Instance.Preference;
        _modalSelectedTheme = _modalOriginalTheme;
        SelectThemeInCombo(_modalSelectedTheme);

        _modalActiveProvider = _settings.Provider;
        SelectProviderInCombo(_settings.Provider);
        LoadModalFieldsForProvider(_settings.Provider);

        EnableClusteringToggle.IsChecked = _settings.EnableProjectClustering;
        StaleInstallerDaysBox.Text = _settings.StaleInstallerDays.ToString();
        EnableSystemTrayToggle.IsChecked = _settings.EnableSystemTray;
        MinimizeToTrayToggle.IsChecked = _settings.MinimizeToTray;

        _modalRulesDraft = _settings.CustomRules
            .Select(r => new OrganizationRule
            {
                Id = r.Id,
                Name = r.Name,
                MatchType = r.MatchType,
                Pattern = r.Pattern,
                TargetFolder = r.TargetFolder,
                TargetZone = r.TargetZone,
                Enabled = r.Enabled
            })
            .ToList();
        RebuildCustomRulesList();

        WizardShell.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Visible;
        TitleBarBackBtn.Visibility = Visibility.Visible;
        SettingsNavBtn.Visibility = Visibility.Collapsed;
        TitleBarSubtitleText.Text = "AI & LLM Settings";
        SettingsThemeCombo.Focus();

        await RunLocalServerScanAsync();
    }

    private void TitleBarBack_Click(object sender, RoutedEventArgs e)
    {
        CloseSettingsView(revertTheme: true);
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

    private void CloseSettingsView(bool revertTheme)
    {
        SettingsView.Visibility = Visibility.Collapsed;
        WizardShell.Visibility = Visibility.Visible;
        TitleBarBackBtn.Visibility = Visibility.Collapsed;
        SettingsNavBtn.Visibility = Visibility.Visible;
        TitleBarSubtitleText.Text = "Desktop Organizer";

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
        string key = SettingsApiKeyPasswordBox.Password;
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

            // Reset reveal state when switching providers so secrets are not displayed in plaintext
            // and WPF-UI PasswordBox does not overwrite Password from stale revealed Text.
            if (SettingsApiKeyPasswordBox.IsPasswordRevealed)
                SettingsApiKeyPasswordBox.SetCurrentValue(Wpf.Ui.Controls.PasswordBox.IsPasswordRevealedProperty, false);

            SettingsApiKeyPasswordBox.Password = draft.Key;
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
            bool keyEnabled = provider != LlmProvider.OfflineSmart && provider != LlmProvider.ClaudeCli;
            SettingsApiKeyPasswordBox.IsEnabled = keyEnabled;
            ClearApiKeyBtn.IsEnabled = keyEnabled;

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
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            return;
        }

        if (provider == LlmProvider.ClaudeCli)
        {
            string? cli = LlmService.ResolveClaudeCliPath(SettingsBaseUrlBox.Text);
            KeyStatusText.Text = cli is not null
                ? $"Using installed Claude CLI: {cli}"
                : "claude.exe not found on PATH or %USERPROFILE%\\.local\\bin";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, cli is not null ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
            return;
        }

        if (!string.IsNullOrWhiteSpace(currentTypedKey))
        {
            KeyStatusText.Text = "Will be encrypted with Windows DPAPI (CurrentUser) when saved.";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorSuccessBrush");
            return;
        }

        string? envKey = SecretStore.GetEnvironmentApiKey(provider, out string? envName);
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            KeyStatusText.Text = $"Detected environment variable {envName} (leave blank to use env var).";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            return;
        }

        if (!needsKey)
        {
            KeyStatusText.Text = "Optional for local servers (only needed if your local server requires auth).";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        }
        else
        {
            KeyStatusText.Text = $"No key saved yet. Enter a {provider} key (encrypted via Windows DPAPI) or set env var.";
            KeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        }
    }

    private void SettingsProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingModalFields) return;
        if (SettingsProviderCombo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<LlmProvider>(item.Tag?.ToString(), out var newProvider))
        {
            SaveCurrentModalFieldsToDraft();
            ModelFetchStatusText.Text = "Choose or type a model identifier";
            ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            LoadModalFieldsForProvider(newProvider);
        }
    }

    private void SettingsApiKeyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingModalFields) return;
        UpdateKeyStatusHint(_modalActiveProvider, SettingsApiKeyPasswordBox.Password, LlmSettings.RequiresApiKey(_modalActiveProvider));
    }

    private void ClearApiKey_Click(object sender, RoutedEventArgs e)
    {
        _isUpdatingModalFields = true;
        try
        {
            if (SettingsApiKeyPasswordBox.IsPasswordRevealed)
                SettingsApiKeyPasswordBox.Text = string.Empty;
            SettingsApiKeyPasswordBox.Password = string.Empty;
        }
        finally
        {
            _isUpdatingModalFields = false;
        }
        UpdateKeyStatusHint(_modalActiveProvider, string.Empty, LlmSettings.RequiresApiKey(_modalActiveProvider));
    }

    private async void FetchModels_Click(object sender, RoutedEventArgs e)
    {
        FetchModelsBtn.IsEnabled = false;
        FetchModelsBtn.Content = "Fetching...";
        ModelFetchStatusText.Text = $"Querying {_modalActiveProvider} for available models...";
        ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        try
        {
            string typedKey = SettingsApiKeyPasswordBox.Password;
            string effectiveKey = !string.IsNullOrWhiteSpace(typedKey)
                ? typedKey.Trim()
                : (SecretStore.GetEnvironmentApiKey(_modalActiveProvider, out _) ?? string.Empty);

            string baseUrl = SettingsBaseUrlBox.Text?.Trim() ?? string.Empty;
            var (models, error) = await _llmService.FetchModelsAsync(_settings, _modalActiveProvider, baseUrl, effectiveKey);

            if (error is not null)
            {
                ModelFetchStatusText.Text = $"⚠ {error}";
                ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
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
            ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, models.Count > 0 ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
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
        int scanGen = ++_localScanGeneration;
        ScanLocalServersBtn.IsEnabled = false;
        ScanLocalServersBtn.Content = "Scanning...";
        LocalScanStatusText.Text = "Probing Claude CLI, Ollama, LM Studio, llama.cpp, Jan, GPT4All, KoboldCpp...";
        DetectedServersPanel.Children.Clear();
        DetectedServersPanel.Visibility = Visibility.Collapsed;

        try
        {
            var servers = await _llmService.DetectLocalServersAsync();
            if (_isClosed || scanGen != _localScanGeneration)
                return;

            DetectedServersPanel.Children.Clear();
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

                var chip = new Wpf.Ui.Controls.Button
                {
                    Content = label,
                    Appearance = ControlAppearance.Secondary,
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 4, 6, 0),
                    FontSize = 11.5
                };
                chip.SetResourceReference(Control.ForegroundProperty, "AccentTextFillColorPrimaryBrush");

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
                    ModelFetchStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorSuccessBrush");
                };

                DetectedServersPanel.Children.Add(chip);
            }
        }
        finally
        {
            if (!_isClosed && scanGen == _localScanGeneration)
            {
                ScanLocalServersBtn.IsEnabled = true;
                ScanLocalServersBtn.Content = "Scan Local";
            }
        }
    }

    private void RebuildCustomRulesList()
    {
        CustomRulesListPanel.Children.Clear();
        int activeCount = _modalRulesDraft.Count(r => r.Enabled);
        CustomRulesSummaryText.Text = _modalRulesDraft.Count == 0
            ? "Evaluated before default category rules (e.g. .pdf → Tax Docs, Screenshot → Captures)"
            : $"{_modalRulesDraft.Count} rule{(_modalRulesDraft.Count == 1 ? "" : "s")} ({activeCount} enabled)";

        if (_modalRulesDraft.Count == 0)
        {
            var emptyTb = new TextBlock
            {
                Text = "No custom rules yet. Add one below to route specific extensions, keywords, or stale files into custom folders.",
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };
            emptyTb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            CustomRulesListPanel.Children.Add(emptyTb);
            return;
        }

        foreach (var rule in _modalRulesDraft.ToList())
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                IsChecked = rule.Enabled,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            cb.Checked += (_, _) => rule.Enabled = true;
            cb.Unchecked += (_, _) => rule.Enabled = false;

            var label = new TextBlock
            {
                Text = rule.SummaryLabel,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

            var delBtn = new Wpf.Ui.Controls.Button
            {
                Appearance = ControlAppearance.Transparent,
                Padding = new Thickness(6, 3, 6, 3),
                ToolTip = "Remove rule",
                Content = new SymbolIcon { Symbol = SymbolRegular.Delete16, FontSize = 12 }
            };
            delBtn.Click += (_, _) =>
            {
                _modalRulesDraft.Remove(rule);
                RebuildCustomRulesList();
            };

            Grid.SetColumn(cb, 0);
            Grid.SetColumn(label, 1);
            Grid.SetColumn(delBtn, 2);
            row.Children.Add(cb);
            row.Children.Add(label);
            row.Children.Add(delBtn);
            CustomRulesListPanel.Children.Add(row);
        }
    }

    private void AddCustomRule_Click(object sender, RoutedEventArgs e)
    {
        var typeTag = (NewRuleTypeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Extension";
        var matchType = Enum.TryParse<RuleMatchType>(typeTag, out var parsedType) ? parsedType : RuleMatchType.Extension;
        string pattern = NewRulePatternBox.Text?.Trim() ?? string.Empty;
        string targetFolder = PlanEditorService.SanitizeFolderName(NewRuleFolderBox.Text);

        bool needsPattern = matchType is not (RuleMatchType.StaleInstaller or RuleMatchType.BrokenShortcut);
        if ((needsPattern && string.IsNullOrWhiteSpace(pattern)) || string.IsNullOrWhiteSpace(targetFolder))
            return;

        _modalRulesDraft.Add(new OrganizationRule
        {
            Name = targetFolder,
            MatchType = matchType,
            Pattern = pattern,
            TargetFolder = targetFolder,
            TargetZone = "top-right",
            Enabled = true
        });

        NewRulePatternBox.Text = string.Empty;
        NewRuleFolderBox.Text = string.Empty;
        RebuildCustomRulesList();
    }

    private void CancelSettings_Click(object sender, RoutedEventArgs e)
    {
        CloseSettingsView(revertTheme: true);
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        SaveCurrentModalFieldsToDraft();
        _settings.Provider = _modalActiveProvider;
        _settings.Theme = _modalSelectedTheme;
        _settings.EnableProjectClustering = EnableClusteringToggle.IsChecked == true;
        if (int.TryParse(StaleInstallerDaysBox.Text?.Trim(), out int days) && days > 0)
            _settings.StaleInstallerDays = Math.Clamp(days, 1, 3650);
        _settings.CustomRules = _modalRulesDraft;
        _settings.EnableSystemTray = EnableSystemTrayToggle.IsChecked == true;
        _settings.MinimizeToTray = MinimizeToTrayToggle.IsChecked == true;

        foreach (var kvp in _modalDrafts)
        {
            _settings.SetApiKey(kvp.Key, kvp.Value.Key);
            _settings.SetModel(kvp.Key, kvp.Value.Model);
            _settings.SetBaseUrl(kvp.Key, kvp.Value.BaseUrl);
        }

        _settingsService.Save(_settings);

        if (_settings.EnableSystemTray || _settings.MinimizeToTray)
            EnsureSystemTrayVisible();
        else
            _trayService.Hide();

        ThemeService.Instance.ApplyTheme(_settings.Theme);
        UpdateProviderBadge();
        RefreshScan();
        CloseSettingsView(revertTheme: false);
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

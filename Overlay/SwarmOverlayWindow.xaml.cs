using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SwarmDesk.Models;
using SwarmDesk.Services;

namespace SwarmDesk.Overlay;

public partial class SwarmOverlayWindow : Window
{
    private const int EscHotKeyId = 9001;

    private readonly OrganizationPlan _plan;
    private readonly SwarmStyle _style;
    private readonly SwarmSpeed _speed;
    private readonly SwarmCursorTheme _cursorTheme;
    private readonly SwarmTrailStyle _trailStyle;
    private readonly bool _dryRun;
    private readonly DesktopIconService _iconService;
    private readonly DesktopSnapshot _snapshot;
    private readonly MonitorService _monitorService = new();
    private readonly TaskCompletionSource<(bool Cancelled, int MovedCount, int ArrangedCount)> _tcs = new();

    private List<MonitorInfo> _monitors = new();
    private DesktopAnimationSession? _session;
    private HwndSource? _hwndSource;
    private Stopwatch? _stopwatch;
    private double _lastTime;
    private double _lastHudUpdate;
    private double _maxEndTime;
    private int _renderedFrames;
    private bool _finishing;
    private bool _cancelled;
    private double _windowOriginPxX;
    private double _windowOriginPxY;
    private double _overlayScaleX = 1.0;
    private double _overlayScaleY = 1.0;
    private readonly Random _rng = new(42);

    public double LastMeasuredFps { get; private set; }

    public static double GetSpeedDurationScale(SwarmSpeed speed) => speed switch
    {
        SwarmSpeed.Cinematic => 1.45,
        SwarmSpeed.Brisk => 0.55,
        _ => 1.0
    };

    public SwarmOverlayWindow(
        OrganizationPlan plan,
        SwarmStyle style,
        bool dryRun,
        DesktopIconService iconService,
        DesktopSnapshot snapshot,
        SwarmSpeed speed = SwarmSpeed.Balanced,
        SwarmCursorTheme cursorTheme = SwarmCursorTheme.AuroraNeon,
        SwarmTrailStyle trailStyle = SwarmTrailStyle.Ribbon)
    {
        InitializeComponent();

        _plan = plan;
        _style = style;
        _speed = speed;
        _cursorTheme = cursorTheme;
        _trailStyle = trailStyle;
        _dryRun = dryRun;
        _iconService = iconService;
        _snapshot = snapshot;

        Canvas.CursorTheme = cursorTheme;
        Canvas.TrailStyle = trailStyle;
        Canvas.ShowConstellationLinks = style == SwarmStyle.ConstellationGrid;

        // Default to primary monitor (much lighter layered surface on multi-monitor setups);
        // OnLoaded expands to VirtualScreen only if any icon lives on a secondary monitor.
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    public Task<(bool Cancelled, int MovedCount, int ArrangedCount)> RunAsync()
    {
        Show();
        return _tcs.Task;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var helper = new WindowInteropHelper(this);
        IntPtr hwnd = helper.Handle;

        // Hardware-accelerated DWM transparent glass (DirectX GPU path instead of slow software UpdateLayeredWindow)
        long exStyle = Win32Native.GetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_TOOLWINDOW;
        Win32Native.SetWindowLongPtr(hwnd, Win32Native.GWL_EXSTYLE, (IntPtr)exStyle);

        Win32Native.RegisterHotKey(hwnd, EscHotKeyId, 0, Win32Native.VK_ESCAPE);
        _hwndSource = HwndSource.FromHwnd(hwnd);
        if (_hwndSource is not null)
        {
            _hwndSource.AddHook(WndProc);
        }

        EnsureTransparentGlass();

        RefreshOverlayTransform(hwnd);
    }

    internal void EnsureTransparentGlass()
    {
        Background = Brushes.Transparent;
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var source = _hwndSource ?? HwndSource.FromHwnd(hwnd);
        if (source?.CompositionTarget is not null)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        int backdropNone = Win32Native.DWMSBT_NONE;
        Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropNone, sizeof(int));

        var margins = new Win32Native.MARGINS(-1);
        Win32Native.DwmExtendFrameIntoClientArea(hwnd, ref margins);
    }

    private void RefreshOverlayTransform(IntPtr hwnd)
    {
        if (Win32Native.GetWindowRect(hwnd, out var rect))
        {
            _windowOriginPxX = rect.Left;
            _windowOriginPxY = rect.Top;
        }

        var ps = PresentationSource.FromVisual(this);
        if (ps?.CompositionTarget is not null)
        {
            var m = ps.CompositionTarget.TransformToDevice;
            _overlayScaleX = m.M11 > 0.01 ? m.M11 : 1.0;
            _overlayScaleY = m.M22 > 0.01 ? m.M22 : 1.0;
        }
        else
        {
            uint dpi = Win32Native.GetDpiForWindow(hwnd);
            double s = dpi > 0 ? dpi / 96.0 : 1.0;
            _overlayScaleX = s;
            _overlayScaleY = s;
        }
    }

    private void PositionOverlayOverBounds(IntRect targetBoundsPx)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        const uint flags = Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW;
        Win32Native.SetWindowPos(
            hwnd,
            Win32Native.HWND_TOPMOST,
            targetBoundsPx.Left,
            targetBoundsPx.Top,
            Math.Max(1, targetBoundsPx.Width),
            Math.Max(1, targetBoundsPx.Height),
            flags);

        // If moving across mixed-DPI monitors triggered WM_DPICHANGED and WPF adjusted size,
        // re-pin once to exact physical pixels so the surface covers every active monitor cleanly.
        if (Win32Native.GetWindowRect(hwnd, out var actual) &&
            (actual.Left != targetBoundsPx.Left || actual.Top != targetBoundsPx.Top ||
             (actual.Right - actual.Left) != targetBoundsPx.Width ||
             (actual.Bottom - actual.Top) != targetBoundsPx.Height))
        {
            Win32Native.SetWindowPos(
                hwnd,
                Win32Native.HWND_TOPMOST,
                targetBoundsPx.Left,
                targetBoundsPx.Top,
                Math.Max(1, targetBoundsPx.Width),
                Math.Max(1, targetBoundsPx.Height),
                flags);
        }

        RefreshOverlayTransform(hwnd);
        PositionHudOnPrimaryMonitor();
    }

    private void PositionHudOnPrimaryMonitor()
    {
        if (_monitors.Count == 0) return;
        var primary = MonitorService.GetPrimary(_monitors);

        Point topLeftDip = ScreenPixelsToCanvasDip(primary.WorkAreaPx.Left, primary.WorkAreaPx.Top);
        Point bottomRightDip = ScreenPixelsToCanvasDip(primary.WorkAreaPx.Right, primary.WorkAreaPx.Bottom);

        double widthDip = Math.Max(1.0, bottomRightDip.X - topLeftDip.X);
        double heightDip = Math.Max(1.0, bottomRightDip.Y - topLeftDip.Y);

        System.Windows.Controls.Canvas.SetLeft(HudContainer, topLeftDip.X);
        System.Windows.Controls.Canvas.SetTop(HudContainer, topLeftDip.Y);
        HudContainer.Width = widthDip;
        HudContainer.Height = heightDip;

        // Mixed-DPI safety: if spanned HWND DPI differs from Primary monitor DPI,
        // normalize HudPill size and 20 DIP top margin to Primary's native scale.
        double hudScaleX = _overlayScaleX > 0.01 ? primary.ScaleX / _overlayScaleX : 1.0;
        double hudScaleY = _overlayScaleY > 0.01 ? primary.ScaleY / _overlayScaleY : 1.0;
        if (Math.Abs(hudScaleX - 1.0) > 0.01 || Math.Abs(hudScaleY - 1.0) > 0.01)
            HudPill.LayoutTransform = new ScaleTransform(hudScaleX, hudScaleY);
        else
            HudPill.LayoutTransform = Transform.Identity;

        HudPill.Margin = new Thickness(0, 20.0 * hudScaleY, 0, 0);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Native.WM_NCHITTEST)
        {
            handled = true;
            return (IntPtr)Win32Native.HTTRANSPARENT;
        }
        if (msg == Win32Native.WM_HOTKEY && wParam.ToInt32() == EscHotKeyId)
        {
            _cancelled = true;
            handled = true;
            _ = FinishSwarmAsync();
        }
        return IntPtr.Zero;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // 1. Pre-create destination folders on disk (if not dry-run) so they appear on desktop
            string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!_dryRun && _plan.FoldersToCreate.Count > 0)
            {
                foreach (var folder in _plan.FoldersToCreate)
                {
                    string folderPath = Path.Combine(desktopDir, folder.Name);
                    if (!Directory.Exists(folderPath))
                    {
                        Directory.CreateDirectory(folderPath);
                        _snapshot.CreatedFolders.Add(folderPath);
                    }
                }

                _iconService.RefreshDesktop();
                var waitCreateSw = Stopwatch.StartNew();
                while (waitCreateSw.ElapsedMilliseconds < 1800)
                {
                    await Task.Delay(100);
                    var currentNames = _iconService.GetDesktopIcons()
                        .Select(i => i.Name)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (_plan.FoldersToCreate.All(f => currentNames.Contains(f.Name)))
                        break;
                }
            }

            // 2. Refresh live SysListView32 indices so every icon index is 100% accurate before flight
            var liveIcons = _iconService.GetDesktopIcons();
            var liveByIndex = new Dictionary<int, RawDesktopIcon>();
            var liveByNameQueue = new Dictionary<string, Queue<RawDesktopIcon>>(StringComparer.OrdinalIgnoreCase);
            foreach (var icon in liveIcons)
            {
                liveByIndex[icon.Index] = icon;
                if (!liveByNameQueue.TryGetValue(icon.Name, out var q))
                {
                    q = new Queue<RawDesktopIcon>();
                    liveByNameQueue[icon.Name] = q;
                }
                q.Enqueue(icon);
            }

            var spacing = _iconService.GetIconSpacing();
            int grabX = Math.Clamp(spacing.SpacingX / 2, 24, 90);
            int grabY = Math.Clamp(spacing.SpacingY / 3, 24, 80);

            var tasks = new List<(string Name, int Index, int SrcX, int SrcY, int DstX, int DstY, bool IsFileMove)>();
            var addedIndices = new HashSet<int>();

            RawDesktopIcon? ResolveIcon(int hintIndex, string name)
            {
                if (hintIndex >= 0 &&
                    !addedIndices.Contains(hintIndex) &&
                    liveByIndex.TryGetValue(hintIndex, out var byIdx) &&
                    byIdx.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return byIdx;
                }

                if (liveByNameQueue.TryGetValue(name, out var q))
                {
                    while (q.Count > 0)
                    {
                        var candidate = q.Dequeue();
                        if (!addedIndices.Contains(candidate.Index))
                            return candidate;
                    }
                }

                return null;
            }

            foreach (var folder in _plan.FoldersToCreate)
            {
                var raw = ResolveIcon(-1, folder.Name);
                if (raw is not null && addedIndices.Add(raw.Index))
                {
                    tasks.Add((folder.Name, raw.Index, raw.ScreenX, raw.ScreenY, folder.TargetX, folder.TargetY, false));
                }
            }

            foreach (var p in _plan.IconPlacements)
            {
                if (p.IsPinned)
                    continue;
                var raw = ResolveIcon(p.ListViewIndex, p.IconName);
                if (raw is not null && addedIndices.Add(raw.Index))
                {
                    tasks.Add((p.IconName, raw.Index, raw.ScreenX, raw.ScreenY, p.TargetX, p.TargetY, false));
                }
            }

            foreach (var m in _plan.FileMoves)
            {
                var raw = ResolveIcon(m.ListViewIndex, m.IconName);
                if (raw is not null && addedIndices.Add(raw.Index))
                {
                    int dstX = _dryRun ? m.DryRunTargetX : m.TargetX;
                    int dstY = _dryRun ? m.DryRunTargetY : m.TargetY;
                    tasks.Add((m.IconName, raw.Index, raw.ScreenX, raw.ScreenY, dstX, dstY, !_dryRun));
                }
            }

            // Compute exact physical bounds of all monitors involved in this animation
            _monitors = _monitorService.GetMonitors();
            var primary = MonitorService.GetPrimary(_monitors);
            var touchedMonitors = new HashSet<MonitorInfo>();
            touchedMonitors.Add(primary);
            foreach (var t in tasks)
            {
                touchedMonitors.Add(MonitorService.FindMonitorForPoint(_monitors, t.SrcX, t.SrcY));
                touchedMonitors.Add(MonitorService.FindMonitorForPoint(_monitors, t.DstX, t.DstY));
            }

            IntRect overlayBoundsPx = touchedMonitors.Count <= 1
                ? primary.BoundsPx
                : MonitorService.GetVirtualBoundsPx(touchedMonitors.ToList());

            PositionOverlayOverBounds(overlayBoundsPx);

            // Begin session (temporarily disables LVS_EX_SNAPTOGRID so icons never collide/scatter mid-flight)
            _session = _iconService.BeginAnimationSession(disableSnapToGrid: true);

            // Filter out icons already sitting on their exact destination cell (< 4px)
            var movingTasks = tasks
                .Where(t => Math.Abs(t.DstX - t.SrcX) >= 4 || Math.Abs(t.DstY - t.SrcY) >= 4 || t.IsFileMove)
                .ToList();

            BuildSwarmAgents(movingTasks, grabX, grabY);

            if (Canvas.Agents.Count == 0)
            {
                await FinishSwarmAsync();
                return;
            }

            _renderedFrames = 0;
            _lastTime = 0;
            _lastHudUpdate = -1;
            _stopwatch = Stopwatch.StartNew();
            CompositionTarget.Rendering += OnRendering;
        }
        catch
        {
            await FinishSwarmAsync();
        }
    }

    private void BuildSwarmAgents(
        List<(string Name, int Index, int SrcX, int SrcY, int DstX, int DstY, bool IsFileMove)> tasks,
        int grabX,
        int grabY)
    {
        int count = tasks.Count;
        if (count == 0) return;

        double speedScale = GetSpeedDurationScale(_speed);
        var activePalette = SwarmCanvas.GetPalette(_cursorTheme);

        // Center vortex swirl on the centroid of the active tasks so secondary-monitor
        // and spanned multi-monitor layouts form a balanced 360-degree spiral
        double centerPxX = tasks.Average(t => (t.SrcX + t.DstX) * 0.5);
        double centerPxY = tasks.Average(t => (t.SrcY + t.DstY) * 0.5);
        var centerDip = ScreenPixelsToCanvasDip(centerPxX, centerPxY);

        var ordered = _style switch
        {
            SwarmStyle.OrchestraWave => tasks.OrderBy(t => t.SrcX).ThenBy(t => t.SrcY).ToList(),
            SwarmStyle.VortexSpiral => tasks.OrderBy(t => Math.Atan2(t.SrcY - centerPxY, t.SrcX - centerPxX)).ToList(),
            SwarmStyle.ConstellationGrid => tasks.OrderBy(t => t.DstY / 96).ThenBy(t => t.DstX).ToList(),
            SwarmStyle.MagneticCascade => tasks.OrderBy(t => t.DstX / 320).ThenByDescending(t => double.Hypot(t.DstX - t.SrcX, t.DstY - t.SrcY)).ToList(),
            _ => tasks.OrderBy(t => Math.Abs(t.DstX - t.SrcX) + Math.Abs(t.DstY - t.SrcY)).ToList()
        };

        // Graceful, readable wave pacing scaled by SwarmSpeed preset
        double baseStagger = _style switch
        {
            SwarmStyle.MagneticCascade => count <= 1 ? 0.0 : Math.Clamp(4.8 / (count - 1), 0.055, 0.12),
            SwarmStyle.ConstellationGrid => count <= 1 ? 0.0 : Math.Clamp(5.8 / (count - 1), 0.065, 0.14),
            _ => count <= 1 ? 0.0 : Math.Clamp(6.8 / (count - 1), 0.075, 0.16)
        };
        double stagger = baseStagger * speedScale;

        var prepared = new List<(
            string Name, int Index, int SrcX, int SrcY, int DstX, int DstY, bool IsFileMove,
            Point Pickup, Point Drop, Point Spawn, Point Exit,
            Point AppC1, Point AppC2, Point CarryC1, Point CarryC2, Point ExitC,
            double Delay, double ApproachDur, double CarryDur)>(ordered.Count);

        double maxDropTime = 0;

        for (int i = 0; i < ordered.Count; i++)
        {
            var t = ordered[i];
            Point pickup = ScreenPixelsToCanvasDip(t.SrcX + grabX, t.SrcY + grabY);
            Point drop = ScreenPixelsToCanvasDip(t.DstX + grabX, t.DstY + grabY);

            MonitorInfo? srcMon = _monitors.Count > 0 ? MonitorService.FindMonitorForPoint(_monitors, t.SrcX, t.SrcY) : null;
            MonitorInfo? dstMon = _monitors.Count > 0 ? MonitorService.FindMonitorForPoint(_monitors, t.DstX, t.DstY) : null;

            Point spawn = ComputeNearestEdgePoint(pickup, srcMon);
            Point exit = ComputeNearestEdgePoint(drop, dstMon);

            double dist = (drop - pickup).Length;
            double approachDur = 0.85 * speedScale;
            double carryDur = Math.Clamp(1.35 + dist / 950.0, 1.45, 2.65) * speedScale;
            double delay = i * stagger;

            // Graceful Bezier arc control points tailored to choreography
            Vector dir = drop - pickup;
            Vector perp = dir.Length > 1
                ? new Vector(-dir.Y / dir.Length, dir.X / dir.Length)
                : new Vector(0, -1);

            double liftSign = (i % 2 == 0) ? 1.0 : -1.0;
            if (_style == SwarmStyle.OrchestraWave) liftSign = -1.0;

            Point carryC1;
            Point carryC2;
            if (_style == SwarmStyle.ConstellationGrid)
            {
                // Crisp geometric lattice elbow arc (horizontal sweep then vertical snap)
                Point elbow = new Point(drop.X, pickup.Y);
                carryC1 = pickup + (elbow - pickup) * 0.65;
                carryC2 = elbow + (drop - elbow) * 0.35;
            }
            else if (_style == SwarmStyle.MagneticCascade)
            {
                // Converging magnetic pull toward screen center then snap directly into destination zone
                Vector toCenter = centerDip - pickup;
                carryC1 = pickup + dir * 0.20 + toCenter * 0.22;
                carryC2 = drop - dir * 0.12 + perp * (Math.Clamp(dist * 0.12, 18, 70) * liftSign);
            }
            else
            {
                double liftMag = Math.Clamp(dist * 0.24, 38, 165) * liftSign;
                carryC1 = pickup + dir * 0.30 + perp * liftMag;
                carryC2 = pickup + dir * 0.72 + perp * (liftMag * 0.75);
            }

            Vector appDir = pickup - spawn;
            Vector appPerp = appDir.Length > 1
                ? new Vector(-appDir.Y / appDir.Length, appDir.X / appDir.Length)
                : new Vector(1, 0);
            Point appC1 = spawn + appDir * 0.35 + appPerp * (60 * liftSign);
            Point appC2 = spawn + appDir * 0.75 - appPerp * (32 * liftSign);

            Point exitC = drop + (exit - drop) * 0.45 + perp * (50 * -liftSign);

            maxDropTime = Math.Max(maxDropTime, delay + approachDur + carryDur);
            prepared.Add((
                t.Name, t.Index, t.SrcX, t.SrcY, t.DstX, t.DstY, t.IsFileMove,
                pickup, drop, spawn, exit, appC1, appC2, carryC1, carryC2, exitC,
                delay, approachDur, carryDur));
        }

        // Primary monitor geometry in overlay canvas DIPs for the celebration vortex spin + outward burst finale
        var primaryMon = _monitors.FirstOrDefault(m => m.IsPrimary) ?? (_monitors.Count > 0 ? _monitors[0] : null);
        Point vortexCenterDip;
        double outerRxDip, outerRyDip;
        if (primaryMon is not null)
        {
            Point pTopLeft = ScreenPixelsToCanvasDip(primaryMon.BoundsPx.Left, primaryMon.BoundsPx.Top);
            Point pBotRight = ScreenPixelsToCanvasDip(primaryMon.BoundsPx.Right, primaryMon.BoundsPx.Bottom);
            double pw = Math.Max(400, pBotRight.X - pTopLeft.X);
            double ph = Math.Max(300, pBotRight.Y - pTopLeft.Y);
            vortexCenterDip = new Point((pTopLeft.X + pBotRight.X) * 0.5, (pTopLeft.Y + pBotRight.Y) * 0.5);
            outerRxDip = pw * 0.44;
            outerRyDip = ph * 0.43;
        }
        else
        {
            vortexCenterDip = centerDip;
            outerRxDip = Math.Max(220, Width * 0.44);
            outerRyDip = Math.Max(160, Height * 0.43);
        }

        double vortexSwirlStart = maxDropTime + 0.12 * speedScale;
        double vortexExitTime = vortexSwirlStart + 1.85 * speedScale;
        double exitDur = 0.65 * speedScale;
        _maxEndTime = vortexExitTime + exitDur;

        for (int i = 0; i < prepared.Count; i++)
        {
            var item = prepared[i];
            double slotAngle = (i / (double)prepared.Count) * Math.PI * 2.0;
            double ringBase = Math.Min(Math.Min(outerRxDip, outerRyDip) * 0.58, 130 + (i % 3) * 38);
            double innerRxDip = ringBase * 1.25;
            double innerRyDip = ringBase * 0.78;

            double dropTime = item.Delay + item.ApproachDur + item.CarryDur;
            double approxDist = (vortexCenterDip - item.Drop).Length;
            double joinDur = Math.Clamp(0.45 + approxDist / 1600.0, 0.45, 0.90) * speedScale;
            double joinEnd = Math.Min(dropTime + joinDur, vortexExitTime - 0.15 * speedScale);
            joinDur = Math.Max(0.10, joinEnd - dropTime);

            Point joinTarget = SwarmAgent.EvalVortexPoint(joinEnd, vortexCenterDip, outerRxDip, outerRyDip, innerRxDip, innerRyDip, slotAngle, vortexSwirlStart);
            Point joinBefore = SwarmAgent.EvalVortexPoint(joinEnd - 0.02, vortexCenterDip, outerRxDip, outerRyDip, innerRxDip, innerRyDip, slotAngle, vortexSwirlStart);
            Vector joinTan = (joinTarget - joinBefore) / 0.02;
            Point joinC1 = item.Drop + (joinTarget - item.Drop) * 0.30;
            Point joinC2 = joinTarget - joinTan * (joinDur * 0.30);

            Point burstStart = SwarmAgent.EvalVortexPoint(vortexExitTime, vortexCenterDip, outerRxDip, outerRyDip, innerRxDip, innerRyDip, slotAngle, vortexSwirlStart);
            Point burstPrev = SwarmAgent.EvalVortexPoint(vortexExitTime - 0.02, vortexCenterDip, outerRxDip, outerRyDip, innerRxDip, innerRyDip, slotAngle, vortexSwirlStart);
            Vector te = burstStart - burstPrev;
            if (te.Length > 1e-4) te.Normalize(); else te = new Vector(1, 0);
            Vector re = burstStart - vortexCenterDip;
            if (re.Length > 1e-4) re.Normalize(); else re = new Vector(0, -1);

            Point burstC1 = burstStart + te * 180;
            Point burstC2 = burstStart + te * 300 + re * 420;
            Point burstEnd = burstStart + re * Math.Max(outerRxDip, outerRyDip) * 2.2 + te * 360;

            int pIdx = i % activePalette.Length;
            var agent = new SwarmAgent
            {
                Id = i,
                PaletteIndex = pIdx,
                IconName = item.Name,
                ListViewIndex = item.Index,
                IsFileMove = item.IsFileMove,
                AccentColor = activePalette[pIdx],
                SourceIconX = item.SrcX,
                SourceIconY = item.SrcY,
                TargetIconX = item.DstX,
                TargetIconY = item.DstY,
                GrabOffsetX = grabX,
                GrabOffsetY = grabY,
                WindowOriginPxX = _windowOriginPxX,
                WindowOriginPxY = _windowOriginPxY,
                OverlayScaleX = _overlayScaleX,
                OverlayScaleY = _overlayScaleY,
                SpawnDip = item.Spawn,
                PickupDip = item.Pickup,
                DropDip = item.Drop,
                ExitDip = item.Exit,
                ScreenCenterDip = centerDip,
                ApproachCtrl1 = item.AppC1,
                ApproachCtrl2 = item.AppC2,
                CarryCtrl1 = item.CarryC1,
                CarryCtrl2 = item.CarryC2,
                ExitCtrl = item.ExitC,
                VortexCenterDip = vortexCenterDip,
                OuterRxDip = outerRxDip,
                OuterRyDip = outerRyDip,
                InnerRxDip = innerRxDip,
                InnerRyDip = innerRyDip,
                SlotAngle = slotAngle,
                VortexSwirlStart = vortexSwirlStart,
                VortexExitTime = vortexExitTime,
                JoinEndTime = joinEnd,
                JoinCtrl1 = joinC1,
                JoinCtrl2 = joinC2,
                JoinTargetDip = joinTarget,
                BurstStartDip = burstStart,
                BurstCtrl1 = burstC1,
                BurstCtrl2 = burstC2,
                BurstEndDip = burstEnd,
                DelaySeconds = item.Delay,
                ApproachDuration = item.ApproachDur,
                CarryDuration = item.CarryDur,
                ExitDuration = exitDur,
                UseVortexSwirl = _style == SwarmStyle.VortexSpiral,
                SwirlDirection = (i % 2 == 0) ? 1.0 : -1.0
            };

            Canvas.Agents.Add(agent);
        }
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_finishing || _stopwatch is null) return;

        double now = _stopwatch.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastTime, 0.001, 0.05);
        _lastTime = now;
        _renderedFrames++;

        int doneCount = 0;
        var agents = Canvas.Agents;
        for (int i = 0; i < agents.Count; i++)
        {
            var agent = agents[i];
            var prevPhase = agent.Phase;
            agent.Update(now, dt, Canvas.Ripples, Canvas.Sparkles, _rng);

            if (agent.Phase == AgentPhase.Carrying && _session is not null)
            {
                int x = agent.CurrentIconScreenX;
                int y = agent.CurrentIconScreenY;
                if (x != agent.LastPostedIconX || y != agent.LastPostedIconY)
                {
                    agent.LastPostedIconX = x;
                    agent.LastPostedIconY = y;
                    _session.PostIconScreenPosition(agent.ListViewIndex, x, y);
                }
            }
            else if (prevPhase == AgentPhase.Carrying && agent.Phase != AgentPhase.Carrying && _session is not null)
            {
                agent.LastPostedIconX = agent.TargetIconX;
                agent.LastPostedIconY = agent.TargetIconY;
                _session.PostIconScreenPosition(agent.ListViewIndex, agent.TargetIconX, agent.TargetIconY);
            }

            if (agent.Phase is AgentPhase.JoiningOrbit or AgentPhase.VortexOrbit or AgentPhase.Exiting or AgentPhase.Done)
                doneCount++;
        }

        // Update ripples & sparkles
        for (int i = Canvas.Ripples.Count - 1; i >= 0; i--)
        {
            Canvas.Ripples[i].Age += dt;
            if (Canvas.Ripples[i].Age >= Canvas.Ripples[i].Duration)
                Canvas.Ripples.RemoveAt(i);
        }

        for (int i = Canvas.Sparkles.Count - 1; i >= 0; i--)
        {
            var s = Canvas.Sparkles[i];
            s.Age += dt;
            s.Position = new Point(s.Position.X + s.Velocity.X * dt, s.Position.Y + s.Velocity.Y * dt);
            if (s.Age >= s.Duration)
                Canvas.Sparkles.RemoveAt(i);
        }

        // Update HUD text at ~10Hz to avoid per-frame WPF TextBlock re-layout overhead
        if (now - _lastHudUpdate >= 0.10)
        {
            _lastHudUpdate = now;
            string modeLabel = _dryRun ? "Arranging icons" : "Organizing";
            StatusText.Text = doneCount < agents.Count
                ? $"SwarmDesk {modeLabel}... {doneCount}/{agents.Count} — Press ESC to stop"
                : "SwarmDesk — Desktop organized!";
        }

        Canvas.InvalidateVisual();

        if (now >= _maxEndTime + 0.25 && Canvas.Ripples.Count == 0 && Canvas.Sparkles.Count == 0)
        {
            if (now > 0.1)
                LastMeasuredFps = _renderedFrames / now;
            _ = FinishSwarmAsync();
        }
    }

    private async Task FinishSwarmAsync()
    {
        if (_finishing) return;
        _finishing = true;

        CompositionTarget.Rendering -= OnRendering;
        if (_stopwatch is not null)
        {
            double elapsed = _stopwatch.Elapsed.TotalSeconds;
            if (elapsed > 0.1 && LastMeasuredFps <= 0)
                LastMeasuredFps = _renderedFrames / elapsed;
            _stopwatch.Stop();
        }

        int movedCount = 0;
        int arrangedCount = 0;

        try
        {
            if (!_cancelled)
            {
                if (!_dryRun && _plan.FileMoves.Count > 0)
                {
                    StatusText.Text = "Settling files into folders...";
                    string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    int preCount = _iconService.GetDesktopIcons().Count;

                    var failedMoves = new List<PlannedFileMove>();
                    foreach (var move in _plan.FileMoves)
                    {
                        try
                        {
                            if (!File.Exists(move.SourcePath)) continue;
                            string destFolder = Path.Combine(desktopDir, move.TargetFolderName);
                            Directory.CreateDirectory(destFolder);

                            string destPath = SnapshotService.GetUniquePath(Path.Combine(destFolder, Path.GetFileName(move.SourcePath)));
                            File.Move(move.SourcePath, destPath);
                            _snapshot.MovedFiles.Add(new SnapshotFileMove
                            {
                                OriginalPath = move.SourcePath,
                                DestinationPath = destPath
                            });
                            movedCount++;
                        }
                        catch
                        {
                            // Skip locked or inaccessible files safely; remember so we place them cleanly
                            failedMoves.Add(move);
                        }
                    }

                    _iconService.RefreshDesktop();

                    // Wait cleanly for Explorer to remove moved icons from SysListView32 before locking final positions
                    int expectedMax = Math.Max(0, preCount - movedCount);
                    var waitSw = Stopwatch.StartNew();
                    while (waitSw.ElapsedMilliseconds < 2000)
                    {
                        await Task.Delay(100);
                        int curCount = _iconService.GetDesktopIcons().Count;
                        if (curCount <= expectedMax)
                            break;
                    }

                    // Synchronously lock in every remaining folder & icon at its exact grid-aligned target
                    // using index-first + per-name queue so duplicate-named icons are never dropped or collided.
                    var postIcons = _iconService.GetDesktopIcons();
                    var postByIndex = postIcons.ToDictionary(i => i.Index);
                    var postByNameQueue = new Dictionary<string, Queue<RawDesktopIcon>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var icon in postIcons)
                    {
                        if (!postByNameQueue.TryGetValue(icon.Name, out var q))
                        {
                            q = new Queue<RawDesktopIcon>();
                            postByNameQueue[icon.Name] = q;
                        }
                        q.Enqueue(icon);
                    }

                    var lockedIndices = new HashSet<int>();
                    RawDesktopIcon? ResolvePostIcon(int hintIndex, string name)
                    {
                        if (hintIndex >= 0 &&
                            !lockedIndices.Contains(hintIndex) &&
                            postByIndex.TryGetValue(hintIndex, out var byIdx) &&
                            byIdx.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                        {
                            return byIdx;
                        }
                        if (postByNameQueue.TryGetValue(name, out var q))
                        {
                            while (q.Count > 0)
                            {
                                var candidate = q.Dequeue();
                                if (!lockedIndices.Contains(candidate.Index))
                                    return candidate;
                            }
                        }
                        return null;
                    }

                    if (_session is not null)
                    {
                        foreach (var folder in _plan.FoldersToCreate)
                        {
                            var raw = ResolvePostIcon(-1, folder.Name);
                            if (raw is not null && lockedIndices.Add(raw.Index))
                                _session.SetIconScreenPosition(raw.Index, folder.TargetX, folder.TargetY);
                        }
                        foreach (var p in _plan.IconPlacements)
                        {
                            var raw = ResolvePostIcon(p.ListViewIndex, p.IconName);
                            if (raw is not null && lockedIndices.Add(raw.Index))
                            {
                                _session.SetIconScreenPosition(raw.Index, p.TargetX, p.TargetY);
                                arrangedCount++;
                            }
                        }
                        foreach (var failed in failedMoves)
                        {
                            var raw = ResolvePostIcon(failed.ListViewIndex, failed.IconName);
                            if (raw is not null && lockedIndices.Add(raw.Index))
                                _session.SetIconScreenPosition(raw.Index, failed.DryRunTargetX, failed.DryRunTargetY);
                        }
                    }
                }
                else
                {
                    // Dry-Run or spatial-only: synchronously lock every icon to its exact final grid cell
                    // before restoring LVS_EX_SNAPTOGRID so zero icons drift or collide.
                    if (_session is not null)
                    {
                        foreach (var agent in Canvas.Agents)
                        {
                            _session.SetIconScreenPosition(agent.ListViewIndex, agent.TargetIconX, agent.TargetIconY);
                        }
                    }
                    arrangedCount = Canvas.Agents.Count;
                }
            }
            else if (!_dryRun)
            {
                // Clean up any empty pre-created folders if user aborted mid-flight
                foreach (var dir in _snapshot.CreatedFolders)
                {
                    try
                    {
                        if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                            Directory.Delete(dir, false);
                    }
                    catch { }
                }
                _snapshot.CreatedFolders.Clear();
            }
        }
        finally
        {
            // Dispose restores LVS_EX_SNAPTOGRID cleanly after all icons are locked on grid cells
            _session?.Dispose();
            _session = null;

            Close();
            _tcs.TrySetResult((_cancelled, movedCount, arrangedCount));
        }
    }

    private Point ScreenPixelsToCanvasDip(double px, double py)
    {
        return new Point(
            (px - _windowOriginPxX) / _overlayScaleX,
            (py - _windowOriginPxY) / _overlayScaleY);
    }

    private Point ComputeNearestEdgePoint(Point target, MonitorInfo? monitor)
    {
        double minX = 0;
        double minY = 0;
        double maxX = ActualWidth > 1 ? ActualWidth : Width;
        double maxY = ActualHeight > 1 ? ActualHeight : Height;

        if (monitor is not null)
        {
            Point tl = ScreenPixelsToCanvasDip(monitor.BoundsPx.Left, monitor.BoundsPx.Top);
            Point br = ScreenPixelsToCanvasDip(monitor.BoundsPx.Right, monitor.BoundsPx.Bottom);
            minX = tl.X;
            minY = tl.Y;
            maxX = br.X;
            maxY = br.Y;
        }

        double dLeft = Math.Max(0, target.X - minX);
        double dRight = Math.Max(0, maxX - target.X);
        double dTop = Math.Max(0, target.Y - minY);
        double dBottom = Math.Max(0, maxY - target.Y);
        double min = Math.Min(Math.Min(dLeft, dRight), Math.Min(dTop, dBottom));

        double jitter = (_rng.NextDouble() - 0.5) * 180.0;
        double clampMinY = Math.Min(minY + 30, maxY - 30);
        double clampMaxY = Math.Max(minY + 30, maxY - 30);
        double clampMinX = Math.Min(minX + 30, maxX - 30);
        double clampMaxX = Math.Max(minX + 30, maxX - 30);

        if (Math.Abs(min - dLeft) < 1e-3) return new Point(minX - 30, Math.Clamp(target.Y + jitter, clampMinY, clampMaxY));
        if (Math.Abs(min - dRight) < 1e-3) return new Point(maxX + 30, Math.Clamp(target.Y + jitter, clampMinY, clampMaxY));
        if (Math.Abs(min - dTop) < 1e-3) return new Point(Math.Clamp(target.X + jitter, clampMinX, clampMaxX), minY - 30);
        return new Point(Math.Clamp(target.X + jitter, clampMinX, clampMaxX), maxY + 30);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnRendering;
        _session?.Dispose();
        _session = null;

        if (_hwndSource is not null)
        {
            Win32Native.UnregisterHotKey(_hwndSource.Handle, EscHotKeyId);
            _hwndSource.RemoveHook(WndProc);
        }
    }
}

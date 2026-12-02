using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace SwarmDesk.Overlay;

public enum AgentPhase
{
    Waiting,
    Approaching,
    Carrying,
    JoiningOrbit,
    VortexOrbit,
    Exiting,
    Done
}

public sealed class RippleEffect
{
    public Point Center { get; init; }
    public int PaletteIndex { get; init; }
    public Color Color { get; init; }
    public double Age { get; set; }
    public double Duration { get; init; } = 0.55;
    public double MaxRadius { get; init; } = 44.0;
}

public sealed class SparkleParticle
{
    public Point Position { get; set; }
    public Vector Velocity { get; init; }
    public int PaletteIndex { get; init; }
    public Color Color { get; init; }
    public double Age { get; set; }
    public double Duration { get; init; } = 0.65;
    public double Radius { get; init; } = 3.0;
}

public sealed class SwarmAgent
{
    public const int MaxTrailPoints = 16;

    public int Id { get; init; }
    public int PaletteIndex { get; init; }
    public string IconName { get; init; } = string.Empty;
    public int ListViewIndex { get; init; }
    public bool IsFileMove { get; init; }
    public Color AccentColor { get; init; }

    // Physical screen pixel coordinates of the icon top-left
    public int SourceIconX { get; init; }
    public int SourceIconY { get; init; }
    public int TargetIconX { get; init; }
    public int TargetIconY { get; init; }

    // Grab offset in physical screen pixels (from icon top-left to cursor tip)
    public int GrabOffsetX { get; init; }
    public int GrabOffsetY { get; init; }

    // Overlay window physical pixel origin & linear DIP->pixel scale for exact multi-monitor / mixed-DPI mapping
    public double WindowOriginPxX { get; init; }
    public double WindowOriginPxY { get; init; }
    public double OverlayScaleX { get; init; } = 1.0;
    public double OverlayScaleY { get; init; } = 1.0;

    // Canvas DIP coordinates for cursor tip rendering
    public Point SpawnDip { get; init; }
    public Point PickupDip { get; init; }
    public Point DropDip { get; init; }
    public Point ExitDip { get; init; }
    public Point ScreenCenterDip { get; init; }

    public Point ApproachCtrl1 { get; init; }
    public Point ApproachCtrl2 { get; init; }
    public Point CarryCtrl1 { get; init; }
    public Point CarryCtrl2 { get; init; }
    public Point ExitCtrl { get; init; }

    // Synchronized celebration vortex + outward burst finale parameters
    public Point VortexCenterDip { get; init; }
    public double OuterRxDip { get; init; }
    public double OuterRyDip { get; init; }
    public double InnerRxDip { get; init; }
    public double InnerRyDip { get; init; }
    public double SlotAngle { get; init; }
    public double VortexSwirlStart { get; init; }
    public double VortexExitTime { get; init; }
    public double JoinEndTime { get; init; }
    public Point JoinCtrl1 { get; init; }
    public Point JoinCtrl2 { get; init; }
    public Point JoinTargetDip { get; init; }
    public Point BurstStartDip { get; init; }
    public Point BurstCtrl1 { get; init; }
    public Point BurstCtrl2 { get; init; }
    public Point BurstEndDip { get; init; }

    public double DelaySeconds { get; init; }
    public double ApproachDuration { get; init; } = 0.85;
    public double CarryDuration { get; init; } = 1.75;
    public double ExitDuration { get; init; } = 0.70;
    public bool UseVortexSwirl { get; init; }
    public double SwirlDirection { get; init; } = 1.0;

    public AgentPhase Phase { get; private set; } = AgentPhase.Waiting;
    public Point CurrentTipDip { get; private set; }
    public double CursorScale { get; private set; } = 1.0;
    public double CursorOpacity { get; private set; } = 0.0;
    public bool IsCarrying => Phase == AgentPhase.Carrying;

    public int CurrentIconScreenX { get; private set; }
    public int CurrentIconScreenY { get; private set; }
    public int LastPostedIconX { get; set; } = int.MinValue;
    public int LastPostedIconY { get; set; } = int.MinValue;

    // Reusable WPF transforms (zero per-frame allocation)
    public TranslateTransform CursorTranslate { get; } = new();
    public ScaleTransform CursorScaleTransform { get; } = new();

    // Fixed-size ring buffer for trail points (zero per-frame GC allocation)
    private readonly Point[] _trailRing = new Point[MaxTrailPoints];
    private int _trailStart;
    public int TrailCount { get; private set; }

    private bool _emittedPickup;
    private bool _emittedDrop;

    public Point GetTrailPoint(int index)
    {
        return _trailRing[(_trailStart + index) % MaxTrailPoints];
    }

    public void Update(
        double elapsedSeconds,
        double dt,
        List<RippleEffect> ripples,
        List<SparkleParticle> sparkles,
        Random rng)
    {
        if (elapsedSeconds < DelaySeconds)
        {
            Phase = AgentPhase.Waiting;
            CursorOpacity = 0.0;
            return;
        }

        double localT = elapsedSeconds - DelaySeconds;

        if (localT < ApproachDuration)
        {
            Phase = AgentPhase.Approaching;
            double u = Math.Clamp(localT / ApproachDuration, 0, 1);
            double e = EaseOutCubic(u);
            CurrentTipDip = EvalCubicBezier(SpawnDip, ApproachCtrl1, ApproachCtrl2, PickupDip, e);
            CursorOpacity = Math.Clamp(u * 2.5, 0, 1);
            CursorScale = 1.0 - 0.12 * Math.Max(0, (u - 0.7) / 0.3);
            PushTrail(CurrentTipDip);
        }
        else if (localT < ApproachDuration + CarryDuration)
        {
            if (!_emittedPickup)
            {
                _emittedPickup = true;
                ripples.Add(new RippleEffect
                {
                    Center = PickupDip,
                    PaletteIndex = PaletteIndex,
                    Color = AccentColor,
                    Duration = 0.55,
                    MaxRadius = 38
                });
            }

            Phase = AgentPhase.Carrying;
            double u = Math.Clamp((localT - ApproachDuration) / CarryDuration, 0, 1);
            double e = EaseInOutCubic(u);

            Point p = EvalCubicBezier(PickupDip, CarryCtrl1, CarryCtrl2, DropDip, e);
            if (UseVortexSwirl)
            {
                double envelope = Math.Sin(u * Math.PI);
                double angle = u * Math.PI * 1.5 * SwirlDirection;
                double radius = 85.0 * envelope;
                p = new Point(p.X + Math.Cos(angle) * radius, p.Y + Math.Sin(angle) * radius);
            }

            CurrentTipDip = p;
            CursorOpacity = 1.0;
            CursorScale = 0.88;
            PushTrail(CurrentTipDip);

            // Convert cursor tip directly to physical screen pixels and subtract grab offset.
            // Exact across negative virtual screen coordinates and mixed-DPI monitors.
            double screenPxX = WindowOriginPxX + p.X * OverlayScaleX;
            double screenPxY = WindowOriginPxY + p.Y * OverlayScaleY;
            CurrentIconScreenX = (int)Math.Round(screenPxX) - GrabOffsetX;
            CurrentIconScreenY = (int)Math.Round(screenPxY) - GrabOffsetY;
        }
        else
        {
            if (!_emittedDrop)
            {
                _emittedDrop = true;
                CurrentIconScreenX = TargetIconX;
                CurrentIconScreenY = TargetIconY;

                ripples.Add(new RippleEffect
                {
                    Center = DropDip,
                    PaletteIndex = PaletteIndex,
                    Color = AccentColor,
                    Duration = 0.65,
                    MaxRadius = IsFileMove ? 52 : 42
                });

                int burstCount = IsFileMove ? 8 : 5;
                for (int i = 0; i < burstCount; i++)
                {
                    double ang = (Math.PI * 2.0 * i / burstCount) + rng.NextDouble() * 0.4;
                    double speed = 50 + rng.NextDouble() * 75;
                    sparkles.Add(new SparkleParticle
                    {
                        Position = DropDip,
                        Velocity = new Vector(Math.Cos(ang) * speed, Math.Sin(ang) * speed),
                        PaletteIndex = PaletteIndex,
                        Color = AccentColor,
                        Duration = 0.55 + rng.NextDouble() * 0.25,
                        Radius = 2.2 + rng.NextDouble() * 1.8
                    });
                }
            }

            double dropTime = DelaySeconds + ApproachDuration + CarryDuration;
            if (elapsedSeconds < JoinEndTime && JoinEndTime > dropTime + 1e-4)
            {
                Phase = AgentPhase.JoiningOrbit;
                double u = Math.Clamp((elapsedSeconds - dropTime) / (JoinEndTime - dropTime), 0, 1);
                double e = EaseInSine(u);
                CurrentTipDip = EvalCubicBezier(DropDip, JoinCtrl1, JoinCtrl2, JoinTargetDip, e);
                CursorOpacity = 1.0;
                CursorScale = 1.0;
                PushTrail(CurrentTipDip);
            }
            else if (elapsedSeconds < VortexExitTime)
            {
                Phase = AgentPhase.VortexOrbit;
                CurrentTipDip = EvalVortexPoint(elapsedSeconds, VortexCenterDip, OuterRxDip, OuterRyDip, InnerRxDip, InnerRyDip, SlotAngle, VortexSwirlStart);
                CursorOpacity = 1.0;
                CursorScale = 1.0;
                PushTrail(CurrentTipDip);
            }
            else if (elapsedSeconds < VortexExitTime + ExitDuration)
            {
                Phase = AgentPhase.Exiting;
                double u = Math.Clamp((elapsedSeconds - VortexExitTime) / ExitDuration, 0, 1);
                double e = u * (0.45 + 0.55 * u);
                CurrentTipDip = EvalCubicBezier(BurstStartDip, BurstCtrl1, BurstCtrl2, BurstEndDip, e);
                CursorOpacity = 1.0 - Math.Clamp((u - 0.15) / 0.85, 0, 1);
                CursorScale = 1.0 + 0.14 * u;
                PushTrail(CurrentTipDip);
            }
            else
            {
                Phase = AgentPhase.Done;
                CursorOpacity = 0.0;
                if (TrailCount > 0)
                {
                    _trailStart = (_trailStart + 1) % MaxTrailPoints;
                    TrailCount--;
                }
            }
        }
    }

    public static Point EvalVortexPoint(
        double t,
        Point center,
        double outerRx,
        double outerRy,
        double innerRx,
        double innerRy,
        double slotAngle,
        double swirlStart)
    {
        const double swirlRamp = 0.90;
        double u = Math.Clamp((t - swirlStart) / swirlRamp, 0, 1);
        double k = u * u * (3.0 - 2.0 * u);

        double angle = slotAngle
            + 1.25 * (t - swirlStart)
            + 2.4 * (swirlRamp * (u * u * u - (u * u * u * u) * 0.5) + Math.Max(0.0, t - (swirlStart + swirlRamp)));

        double e = 0.35 + (1.0 - 0.35) * k;
        double a = outerRx + (innerRx - outerRx) * k;
        double b = outerRy + (innerRy - outerRy) * k;

        double cos = Math.Cos(angle);
        double sin = Math.Sin(angle);
        return new Point(
            center.X + a * Math.Sign(cos) * Math.Pow(Math.Abs(cos), e),
            center.Y + b * Math.Sign(sin) * Math.Pow(Math.Abs(sin), e));
    }

    private void PushTrail(Point pt)
    {
        if (TrailCount < MaxTrailPoints)
        {
            int writeIdx = (_trailStart + TrailCount) % MaxTrailPoints;
            _trailRing[writeIdx] = pt;
            TrailCount++;
        }
        else
        {
            _trailRing[_trailStart] = pt;
            _trailStart = (_trailStart + 1) % MaxTrailPoints;
        }
    }

    private static double EaseOutCubic(double t) => 1.0 - Math.Pow(1.0 - t, 3);
    private static double EaseInSine(double t) => 1.0 - Math.Cos(t * Math.PI * 0.5);
    private static double EaseInCubic(double t) => t * t * t;
    private static double EaseInOutCubic(double t) =>
        t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2.0;

    private static Point EvalQuadBezier(Point p0, Point p1, Point p2, double t)
    {
        double u = 1.0 - t;
        return new Point(
            u * u * p0.X + 2 * u * t * p1.X + t * t * p2.X,
            u * u * p0.Y + 2 * u * t * p1.Y + t * t * p2.Y);
    }

    private static Point EvalCubicBezier(Point p0, Point p1, Point p2, Point p3, double t)
    {
        double u = 1.0 - t;
        double uu = u * u;
        double tt = t * t;
        double uuu = uu * u;
        double ttt = tt * t;
        return new Point(
            uuu * p0.X + 3 * uu * t * p1.X + 3 * u * tt * p2.X + ttt * p3.X,
            uuu * p0.Y + 3 * uu * t * p1.Y + 3 * u * tt * p2.Y + ttt * p3.Y);
    }
}

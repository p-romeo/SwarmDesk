using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace SwarmDesk.Overlay;

public sealed class SwarmCanvas : FrameworkElement
{
    public static readonly Color[] Palette =
    {
        Color.FromRgb(56, 189, 248),  // Cyan
        Color.FromRgb(129, 140, 248), // Indigo
        Color.FromRgb(52, 211, 153),  // Emerald
        Color.FromRgb(244, 114, 182), // Pink
        Color.FromRgb(251, 191, 36),  // Amber
        Color.FromRgb(167, 139, 250)  // Violet
    };

    private const int AlphaSteps = 16;
    private const int TrailWidthSteps = 4;

    private static readonly StreamGeometry CursorGeometry;
    private static readonly SolidColorBrush[,] AccentBrushes;       // [paletteIdx, alphaBucket]
    private static readonly SolidColorBrush[,] AuraBrushes;         // [paletteIdx, alphaBucket]
    private static readonly Pen[,] RipplePens;                      // [paletteIdx, alphaBucket]
    private static readonly Pen[,] AccentOutlinePens;               // [paletteIdx, alphaBucket]
    private static readonly Pen[,,] TrailPens;                      // [paletteIdx, widthBucket, alphaBucket]
    private static readonly SolidColorBrush[] WhiteBrushes;         // [alphaBucket]
    private static readonly Pen[] DarkOutlinePens;                  // [alphaBucket]

    private static readonly Point AuraCenter = new(5, 11);
    private static readonly Point CarryDotCenter = new(14.5, 4.5);

    static SwarmCanvas()
    {
        CursorGeometry = new StreamGeometry();
        using (var ctx = CursorGeometry.Open())
        {
            ctx.BeginFigure(new Point(0, 0), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(0, 21), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(5.2, 16.2), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(8.8, 24.5), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(11.9, 23.1), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(8.3, 14.9), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(15.2, 14.5), isStroked: true, isSmoothJoin: false);
        }
        CursorGeometry.Freeze();

        int pCount = Palette.Length;
        AccentBrushes = new SolidColorBrush[pCount, AlphaSteps];
        AuraBrushes = new SolidColorBrush[pCount, AlphaSteps];
        RipplePens = new Pen[pCount, AlphaSteps];
        AccentOutlinePens = new Pen[pCount, AlphaSteps];
        TrailPens = new Pen[pCount, TrailWidthSteps, AlphaSteps];
        WhiteBrushes = new SolidColorBrush[AlphaSteps];
        DarkOutlinePens = new Pen[AlphaSteps];

        for (int a = 0; a < AlphaSteps; a++)
        {
            double frac = (double)(a + 1) / AlphaSteps;
            byte fullAlpha = (byte)Math.Round(255 * frac);
            byte auraAlpha = (byte)Math.Round(95 * frac);
            byte rippleAlpha = (byte)Math.Round(210 * frac);
            byte trailAlpha = (byte)Math.Round(155 * frac);

            var wb = new SolidColorBrush(Color.FromArgb(fullAlpha, 255, 255, 255));
            wb.Freeze();
            WhiteBrushes[a] = wb;

            var darkBrush = new SolidColorBrush(Color.FromArgb(fullAlpha, 15, 23, 42));
            darkBrush.Freeze();
            var dp = new Pen(darkBrush, 3.2) { LineJoin = PenLineJoin.Round };
            dp.Freeze();
            DarkOutlinePens[a] = dp;

            for (int p = 0; p < pCount; p++)
            {
                Color c = Palette[p];

                var ab = new SolidColorBrush(Color.FromArgb(fullAlpha, c.R, c.G, c.B));
                ab.Freeze();
                AccentBrushes[p, a] = ab;

                var aura = new SolidColorBrush(Color.FromArgb(auraAlpha, c.R, c.G, c.B));
                aura.Freeze();
                AuraBrushes[p, a] = aura;

                var rb = new SolidColorBrush(Color.FromArgb(rippleAlpha, c.R, c.G, c.B));
                rb.Freeze();
                var rp = new Pen(rb, 1.1 + 1.1 * frac);
                rp.Freeze();
                RipplePens[p, a] = rp;

                var ap = new Pen(ab, 1.5) { LineJoin = PenLineJoin.Round };
                ap.Freeze();
                AccentOutlinePens[p, a] = ap;

                var tb = new SolidColorBrush(Color.FromArgb(trailAlpha, c.R, c.G, c.B));
                tb.Freeze();
                for (int w = 0; w < TrailWidthSteps; w++)
                {
                    double thickness = 1.2 + 0.95 * w;
                    var tp = new Pen(tb, thickness)
                    {
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round
                    };
                    tp.Freeze();
                    TrailPens[p, w, a] = tp;
                }
            }
        }
    }

    public List<SwarmAgent> Agents { get; } = new();
    public List<RippleEffect> Ripples { get; } = new();
    public List<SparkleParticle> Sparkles { get; } = new();

    private static int AlphaBucket(double opacity)
    {
        int idx = (int)(Math.Clamp(opacity, 0.0, 1.0) * (AlphaSteps - 1) + 0.5);
        return Math.Clamp(idx, 0, AlphaSteps - 1);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        // 1. Expanding pickup/drop ripples
        for (int i = 0; i < Ripples.Count; i++)
        {
            var r = Ripples[i];
            double progress = Math.Clamp(r.Age / r.Duration, 0, 1);
            double ease = 1.0 - Math.Pow(1.0 - progress, 3);
            double radius = 6.0 + r.MaxRadius * ease;
            int ab = AlphaBucket(1.0 - progress);
            int pIdx = r.PaletteIndex % Palette.Length;
            dc.DrawEllipse(null, RipplePens[pIdx, ab], r.Center, radius, radius);
        }

        // 2. Arrival sparkle bursts
        for (int i = 0; i < Sparkles.Count; i++)
        {
            var s = Sparkles[i];
            double progress = Math.Clamp(s.Age / s.Duration, 0, 1);
            int ab = AlphaBucket(1.0 - progress);
            int pIdx = s.PaletteIndex % Palette.Length;
            double rad = s.Radius * (1.0 - 0.4 * progress);
            dc.DrawEllipse(AccentBrushes[pIdx, ab], null, s.Position, rad, rad);
        }

        // 3. Cursor ribbons / trails (zero-allocation ring buffer + frozen pens)
        for (int a = 0; a < Agents.Count; a++)
        {
            var agent = Agents[a];
            int count = agent.TrailCount;
            if (count < 2) continue;

            int pIdx = agent.PaletteIndex % Palette.Length;
            double baseOpacity = agent.Phase == AgentPhase.Done ? 0.50 : Math.Max(0.35, agent.CursorOpacity);
            Point prev = agent.GetTrailPoint(0);

            for (int i = 1; i < count; i++)
            {
                Point curr = agent.GetTrailPoint(i);
                double frac = (double)i / count;
                double op = frac * baseOpacity;
                if (op >= 0.04)
                {
                    int ab = AlphaBucket(op);
                    int wb = Math.Clamp((int)(frac * TrailWidthSteps), 0, TrailWidthSteps - 1);
                    dc.DrawLine(TrailPens[pIdx, wb, ab], prev, curr);
                }
                prev = curr;
            }
        }

        // 4. Crisp vector cursors (reused transforms + frozen brushes/pens)
        for (int a = 0; a < Agents.Count; a++)
        {
            var agent = Agents[a];
            if (agent.CursorOpacity <= 0.02 || agent.Phase == AgentPhase.Waiting || agent.Phase == AgentPhase.Done)
                continue;

            int ab = AlphaBucket(agent.CursorOpacity);
            int pIdx = agent.PaletteIndex % Palette.Length;

            agent.CursorTranslate.X = agent.CurrentTipDip.X;
            agent.CursorTranslate.Y = agent.CurrentTipDip.Y;
            agent.CursorScaleTransform.ScaleX = agent.CursorScale;
            agent.CursorScaleTransform.ScaleY = agent.CursorScale;

            dc.PushTransform(agent.CursorTranslate);
            dc.PushTransform(agent.CursorScaleTransform);

            dc.DrawEllipse(AuraBrushes[pIdx, ab], null, AuraCenter, 13, 13);
            dc.DrawGeometry(null, DarkOutlinePens[ab], CursorGeometry);
            dc.DrawGeometry(WhiteBrushes[ab], AccentOutlinePens[pIdx, ab], CursorGeometry);

            if (agent.IsCarrying)
            {
                dc.DrawEllipse(AccentBrushes[pIdx, ab], null, CarryDotCenter, 3.6, 3.6);
            }

            dc.Pop();
            dc.Pop();
        }
    }
}

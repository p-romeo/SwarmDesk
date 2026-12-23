using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using SwarmDesk.Models;

namespace SwarmDesk.Overlay;

public sealed class SwarmCanvas : FrameworkElement
{
    private const int PaletteSize = 6;
    private const int ThemeCount = 4;
    private const int AlphaSteps = 16;
    private const int TrailWidthSteps = 4;

    private static readonly Color[][] ThemePalettes =
    {
        // AuroraNeon (default)
        new[]
        {
            Color.FromRgb(56, 189, 248),  // Cyan
            Color.FromRgb(129, 140, 248), // Indigo
            Color.FromRgb(52, 211, 153),  // Emerald
            Color.FromRgb(244, 114, 182), // Pink
            Color.FromRgb(251, 191, 36),  // Amber
            Color.FromRgb(167, 139, 250)  // Violet
        },
        // CyberPulse
        new[]
        {
            Color.FromRgb(0, 245, 212),   // Electric Mint
            Color.FromRgb(255, 42, 133),  // Hot Magenta
            Color.FromRgb(0, 187, 249),   // Neon Azure
            Color.FromRgb(155, 93, 229),  // Hyper Violet
            Color.FromRgb(254, 228, 64),  // Laser Yellow
            Color.FromRgb(241, 91, 181)   // Synth Pink
        },
        // SunsetGold
        new[]
        {
            Color.FromRgb(251, 146, 60),  // Tangerine
            Color.FromRgb(251, 113, 133), // Coral Rose
            Color.FromRgb(250, 204, 21),  // Solar Gold
            Color.FromRgb(244, 63, 94),   // Crimson Glow
            Color.FromRgb(245, 158, 11),  // Warm Amber
            Color.FromRgb(232, 121, 249)  // Dusk Orchid
        },
        // MonochromeIce
        new[]
        {
            Color.FromRgb(226, 232, 240), // Frost Slate
            Color.FromRgb(186, 230, 253), // Ice Sky
            Color.FromRgb(148, 163, 184), // Cool Silver
            Color.FromRgb(241, 245, 249), // Snow White
            Color.FromRgb(125, 211, 252), // Glacier Blue
            Color.FromRgb(203, 213, 225)  // Mist Gray
        }
    };

    public static readonly Color[] Palette = ThemePalettes[0];

    public static Color[] GetPalette(SwarmCursorTheme theme)
    {
        int idx = Math.Clamp((int)theme, 0, ThemeCount - 1);
        return ThemePalettes[idx];
    }

    private static readonly StreamGeometry CursorGeometry;
    private static readonly SolidColorBrush[,,] AccentBrushes;     // [themeIdx, paletteIdx, alphaBucket]
    private static readonly SolidColorBrush[,,] AuraBrushes;       // [themeIdx, paletteIdx, alphaBucket]
    private static readonly Pen[,,] RipplePens;                    // [themeIdx, paletteIdx, alphaBucket]
    private static readonly Pen[,,] AccentOutlinePens;             // [themeIdx, paletteIdx, alphaBucket]
    private static readonly Pen[,,,] TrailPens;                    // [themeIdx, paletteIdx, widthBucket, alphaBucket]
    private static readonly Pen[,] ConstellationPens;              // [themeIdx, alphaBucket]
    private static readonly SolidColorBrush[] WhiteBrushes;        // [alphaBucket]
    private static readonly Pen[] DarkOutlinePens;                 // [alphaBucket]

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

        AccentBrushes = new SolidColorBrush[ThemeCount, PaletteSize, AlphaSteps];
        AuraBrushes = new SolidColorBrush[ThemeCount, PaletteSize, AlphaSteps];
        RipplePens = new Pen[ThemeCount, PaletteSize, AlphaSteps];
        AccentOutlinePens = new Pen[ThemeCount, PaletteSize, AlphaSteps];
        TrailPens = new Pen[ThemeCount, PaletteSize, TrailWidthSteps, AlphaSteps];
        ConstellationPens = new Pen[ThemeCount, AlphaSteps];
        WhiteBrushes = new SolidColorBrush[AlphaSteps];
        DarkOutlinePens = new Pen[AlphaSteps];

        for (int a = 0; a < AlphaSteps; a++)
        {
            double frac = (double)(a + 1) / AlphaSteps;
            byte fullAlpha = (byte)Math.Round(255 * frac);
            byte auraAlpha = (byte)Math.Round(95 * frac);
            byte rippleAlpha = (byte)Math.Round(210 * frac);
            byte trailAlpha = (byte)Math.Round(155 * frac);
            byte linkAlpha = (byte)Math.Round(110 * frac);

            var wb = new SolidColorBrush(Color.FromArgb(fullAlpha, 255, 255, 255));
            wb.Freeze();
            WhiteBrushes[a] = wb;

            var darkBrush = new SolidColorBrush(Color.FromArgb(fullAlpha, 15, 23, 42));
            darkBrush.Freeze();
            var dp = new Pen(darkBrush, 3.2) { LineJoin = PenLineJoin.Round };
            dp.Freeze();
            DarkOutlinePens[a] = dp;

            for (int t = 0; t < ThemeCount; t++)
            {
                Color linkColor = ThemePalettes[t][0];
                var lb = new SolidColorBrush(Color.FromArgb(linkAlpha, linkColor.R, linkColor.G, linkColor.B));
                lb.Freeze();
                var lp = new Pen(lb, 1.0);
                lp.Freeze();
                ConstellationPens[t, a] = lp;

                for (int p = 0; p < PaletteSize; p++)
                {
                    Color c = ThemePalettes[t][p];

                    var ab = new SolidColorBrush(Color.FromArgb(fullAlpha, c.R, c.G, c.B));
                    ab.Freeze();
                    AccentBrushes[t, p, a] = ab;

                    var aura = new SolidColorBrush(Color.FromArgb(auraAlpha, c.R, c.G, c.B));
                    aura.Freeze();
                    AuraBrushes[t, p, a] = aura;

                    var rb = new SolidColorBrush(Color.FromArgb(rippleAlpha, c.R, c.G, c.B));
                    rb.Freeze();
                    var rp = new Pen(rb, 1.1 + 1.1 * frac);
                    rp.Freeze();
                    RipplePens[t, p, a] = rp;

                    var ap = new Pen(ab, 1.5) { LineJoin = PenLineJoin.Round };
                    ap.Freeze();
                    AccentOutlinePens[t, p, a] = ap;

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
                        TrailPens[t, p, w, a] = tp;
                    }
                }
            }
        }
    }

    public SwarmCursorTheme CursorTheme { get; set; } = SwarmCursorTheme.AuroraNeon;
    public SwarmTrailStyle TrailStyle { get; set; } = SwarmTrailStyle.Ribbon;
    public bool ShowConstellationLinks { get; set; }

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

        int tIdx = Math.Clamp((int)CursorTheme, 0, ThemeCount - 1);

        // 0. Optional constellation tether lines between nearby active cursors
        if (ShowConstellationLinks && Agents.Count >= 2)
        {
            const double maxDistSq = 175.0 * 175.0;
            int linksDrawn = 0;
            for (int i = 0; i < Agents.Count && linksDrawn < 64; i++)
            {
                var a1 = Agents[i];
                if (a1.CursorOpacity <= 0.1 || a1.Phase == AgentPhase.Waiting || a1.Phase == AgentPhase.Done)
                    continue;
                for (int j = i + 1; j < Agents.Count && linksDrawn < 64; j++)
                {
                    var a2 = Agents[j];
                    if (a2.CursorOpacity <= 0.1 || a2.Phase == AgentPhase.Waiting || a2.Phase == AgentPhase.Done)
                        continue;

                    double dx = a1.CurrentTipDip.X - a2.CurrentTipDip.X;
                    double dy = a1.CurrentTipDip.Y - a2.CurrentTipDip.Y;
                    double dSq = dx * dx + dy * dy;
                    if (dSq < maxDistSq && dSq > 400.0)
                    {
                        double proximity = 1.0 - Math.Sqrt(dSq) / 175.0;
                        double op = proximity * Math.Min(a1.CursorOpacity, a2.CursorOpacity) * 0.75;
                        if (op >= 0.06)
                        {
                            dc.DrawLine(ConstellationPens[tIdx, AlphaBucket(op)], a1.CurrentTipDip, a2.CurrentTipDip);
                            linksDrawn++;
                        }
                    }
                }
            }
        }

        // 1. Expanding pickup/drop ripples
        for (int i = 0; i < Ripples.Count; i++)
        {
            var r = Ripples[i];
            double progress = Math.Clamp(r.Age / r.Duration, 0, 1);
            double ease = 1.0 - Math.Pow(1.0 - progress, 3);
            double radius = 6.0 + r.MaxRadius * ease;
            int ab = AlphaBucket(1.0 - progress);
            int pIdx = r.PaletteIndex % PaletteSize;
            dc.DrawEllipse(null, RipplePens[tIdx, pIdx, ab], r.Center, radius, radius);
        }

        // 2. Arrival sparkle bursts
        for (int i = 0; i < Sparkles.Count; i++)
        {
            var s = Sparkles[i];
            double progress = Math.Clamp(s.Age / s.Duration, 0, 1);
            int ab = AlphaBucket(1.0 - progress);
            int pIdx = s.PaletteIndex % PaletteSize;
            double rad = s.Radius * (1.0 - 0.4 * progress);
            dc.DrawEllipse(AccentBrushes[tIdx, pIdx, ab], null, s.Position, rad, rad);
        }

        // 3. Cursor ribbons / trails (zero-allocation ring buffer + frozen pens)
        if (TrailStyle != SwarmTrailStyle.Off)
        {
            for (int a = 0; a < Agents.Count; a++)
            {
                var agent = Agents[a];
                int count = agent.TrailCount;
                if (count < 2) continue;

                int pIdx = agent.PaletteIndex % PaletteSize;
                double baseOpacity = agent.Phase == AgentPhase.Done ? 0.50 : Math.Max(0.35, agent.CursorOpacity);
                int startIdx = TrailStyle == SwarmTrailStyle.Minimal ? Math.Max(1, count - 6) : 1;
                Point prev = agent.GetTrailPoint(startIdx - 1);

                for (int i = startIdx; i < count; i++)
                {
                    Point curr = agent.GetTrailPoint(i);
                    double frac = (double)i / count;
                    double op = frac * baseOpacity * (TrailStyle == SwarmTrailStyle.Minimal ? 0.55 : 1.0);
                    if (op >= 0.04)
                    {
                        int ab = AlphaBucket(op);
                        int wb = TrailStyle == SwarmTrailStyle.Minimal
                            ? 0
                            : Math.Clamp((int)(frac * TrailWidthSteps), 0, TrailWidthSteps - 1);
                        dc.DrawLine(TrailPens[tIdx, pIdx, wb, ab], prev, curr);

                        if (TrailStyle == SwarmTrailStyle.Comet && i % 2 == 0)
                        {
                            double dotRad = 1.4 + 2.0 * frac;
                            dc.DrawEllipse(AccentBrushes[tIdx, pIdx, ab], null, curr, dotRad, dotRad);
                        }
                    }
                    prev = curr;
                }
            }
        }

        // 4. Crisp vector cursors (reused transforms + frozen brushes/pens)
        for (int a = 0; a < Agents.Count; a++)
        {
            var agent = Agents[a];
            if (agent.CursorOpacity <= 0.02 || agent.Phase == AgentPhase.Waiting || agent.Phase == AgentPhase.Done)
                continue;

            int ab = AlphaBucket(agent.CursorOpacity);
            int pIdx = agent.PaletteIndex % PaletteSize;

            agent.CursorTranslate.X = agent.CurrentTipDip.X;
            agent.CursorTranslate.Y = agent.CurrentTipDip.Y;
            agent.CursorScaleTransform.ScaleX = agent.CursorScale;
            agent.CursorScaleTransform.ScaleY = agent.CursorScale;

            dc.PushTransform(agent.CursorTranslate);
            dc.PushTransform(agent.CursorScaleTransform);

            dc.DrawEllipse(AuraBrushes[tIdx, pIdx, ab], null, AuraCenter, 13, 13);
            dc.DrawGeometry(null, DarkOutlinePens[ab], CursorGeometry);
            dc.DrawGeometry(WhiteBrushes[ab], AccentOutlinePens[tIdx, pIdx, ab], CursorGeometry);

            if (agent.IsCarrying)
            {
                dc.DrawEllipse(AccentBrushes[tIdx, pIdx, ab], null, CarryDotCenter, 3.6, 3.6);
            }

            dc.Pop();
            dc.Pop();
        }
    }
}

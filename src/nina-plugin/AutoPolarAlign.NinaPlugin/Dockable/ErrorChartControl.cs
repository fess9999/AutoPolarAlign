using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace AutoPolarAlign.NinaPlugin.Dockable;

public sealed class ErrorChartPoint
{
    public double AzError { get; init; }
    public double AltError { get; init; }
    public double TotalError { get; init; }

    /// <summary>
    /// The iteration number when this point is the fresh 3-point read that opens an iteration;
    /// null for an in-cycle read after a correction. Drawn as a vertical mark, because the jump
    /// between an iteration's last in-cycle read and the next fresh one lands exactly there.
    /// </summary>
    public int? IterationStart { get; init; }

    /// <summary>"L"/"R" and "UP"/"DOWN" as TPPA reported them — the series plot magnitudes, so
    /// without these a sign change (an overshoot, or a reversal) is invisible on the chart.</summary>
    public string AzDirection  { get; init; } = "";
    public string AltDirection { get; init; } = "";
}

public sealed class ErrorChartControl : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty =
        DependencyProperty.Register(nameof(ItemsSource), typeof(ObservableCollection<ErrorChartPoint>),
            typeof(ErrorChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnItemsSourceChanged));

    /// <summary>
    /// The alg2 level thresholds in arcminutes, ascending. One dashed reference line is drawn
    /// per level; the lowest is the convergence threshold and is drawn in its own colour.
    /// </summary>
    public static readonly DependencyProperty LevelsProperty =
        DependencyProperty.Register(nameof(Levels), typeof(double[]),
            typeof(ErrorChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    // >1 zooms in (shrinks the Y range, more detail on small errors); <1 zooms out.
    // Two-way so mouse-wheel zoom on the chart itself pushes the new value back to the VM.
    public static readonly DependencyProperty ZoomFactorProperty =
        DependencyProperty.Register(nameof(ZoomFactor), typeof(double),
            typeof(ErrorChartControl),
            new FrameworkPropertyMetadata(1.0,
                FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public const double MinZoom = 0.25;
    public const double MaxZoom = 8.0;

    public ObservableCollection<ErrorChartPoint>? ItemsSource
    {
        get => (ObservableCollection<ErrorChartPoint>?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public double[]? Levels
    {
        get => (double[]?)GetValue(LevelsProperty);
        set => SetValue(LevelsProperty, value);
    }

    public double ZoomFactor
    {
        get => (double)GetValue(ZoomFactorProperty);
        set => SetValue(ZoomFactorProperty, Math.Clamp(value, MinZoom, MaxZoom));
    }

    // Mouse-wheel zoom directly on the chart — one notch ≈ ±25%.
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomFactor *= e.Delta > 0 ? 1.25 : 0.8;
        e.Handled = true;
    }

    private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var ctrl = (ErrorChartControl)d;
        if (e.OldValue is INotifyCollectionChanged old)
            old.CollectionChanged -= ctrl.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged cur)
            cur.CollectionChanged += ctrl.OnCollectionChanged;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => InvalidateVisual();

    private static readonly Pen AzPen, AltPen, TotalPen, Level1Pen, LevelPen, IterPen, GridPen, AxisPen, BorderPen;
    private static readonly Brush BgBrush, LabelBrush, AzBrush, AltBrush, TotalBrush, Level1Brush, LevelBrush, IterBrush;
    private static readonly Typeface Font = new("Consolas");
    private static readonly Typeface BoldFont = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Pen AzRingPen, AltRingPen;

    // Below this spacing between readings, a letter on every dot runs together — label only the
    // first reading and the sign changes.
    private const double MinSpacingToLabelAll = 14;

    static ErrorChartControl()
    {
        AzBrush      = Freeze(new SolidColorBrush(Color.FromRgb(0x55, 0xAA, 0xDD)));
        AltBrush     = Freeze(new SolidColorBrush(Color.FromRgb(0xBB, 0x77, 0xEE)));
        TotalBrush   = Freeze(new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)));
        Level1Brush  = Freeze(new SolidColorBrush(Color.FromRgb(0xCC, 0x66, 0x44)));
        LevelBrush   = Freeze(new SolidColorBrush(Color.FromRgb(0xDD, 0x33, 0x33)));
        BgBrush      = Freeze(new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)));
        LabelBrush   = Freeze(new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77)));
        IterBrush    = Freeze(new SolidColorBrush(Color.FromRgb(0x66, 0x99, 0x66)));

        AzPen    = Freeze(new Pen(AzBrush, 1.5)   { LineJoin = PenLineJoin.Round });
        AltPen   = Freeze(new Pen(AltBrush, 1.5)  { LineJoin = PenLineJoin.Round });
        TotalPen = Freeze(new Pen(TotalBrush, 2.0) { LineJoin = PenLineJoin.Round });
        GridPen  = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A))), 0.5));
        AxisPen  = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44))), 1));
        BorderPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33))), 1));

        var dash = new DashStyle([4, 3], 0);
        dash.Freeze();
        Level1Pen = Freeze(new Pen(Level1Brush, 1)   { DashStyle = dash });
        LevelPen  = Freeze(new Pen(LevelBrush, 1) { DashStyle = dash });

        var dot = new DashStyle([2, 3], 0);
        dot.Freeze();
        IterPen   = Freeze(new Pen(IterBrush, 1) { DashStyle = dot });

        AzRingPen  = Freeze(new Pen(AzBrush, 1.2));
        AltRingPen = Freeze(new Pen(AltBrush, 1.2));
    }

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        // Under 1 px the border Rect would get a negative size, and Rect's constructor throws —
        // an unhandled exception in NINA's render pass (2026-10-02, chart squeezed to 0 width).
        if (w < 1 || h < 1) return;
        dc.DrawRoundedRectangle(BgBrush, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1), 3, 3);

        var pts = ItemsSource;
        if (pts is null || pts.Count == 0) return;

        const double mL = 38, mR = 8, mT = 10, mB = 16;
        double pW = w - mL - mR, pH = h - mT - mB;
        if (pW <= 0 || pH <= 0) return;

        double dpi = GetDpi();

        double maxY = 0;
        foreach (var p in pts)
        {
            if (p.TotalError > maxY) maxY = p.TotalError;
            if (p.AzError > maxY) maxY = p.AzError;
            if (p.AltError > maxY) maxY = p.AltError;
        }
        var levels = Levels ?? Array.Empty<double>();
        // Keep the lowest level visible even on a run that never gets near it; the higher ones
        // can sit off-scale rather than flattening every interesting reading into the baseline.
        double lowest = levels.Length > 0 ? levels[0] : 0;
        maxY = Math.Max(maxY * 1.15, lowest * 1.3);
        maxY = NiceMax(maxY);
        // Applied after NiceMax so zoom is a smooth multiplier on top of the auto-scaled
        // range, rather than snapping between NiceMax's coarse steps. Floor'd so a deep
        // zoom-in never collapses the plot area to zero height.
        maxY = Math.Max(maxY / ZoomFactor, 0.05);

        double YPos(double v) => mT + pH * (1.0 - v / maxY);
        double XPos(int i) => pts.Count == 1 ? mL + pW / 2 : mL + pW * i / (pts.Count - 1);

        // Y grid
        int nGrid = maxY <= 1 ? 4 : (maxY <= 5 ? 5 : 4);
        for (int i = 0; i <= nGrid; i++)
        {
            double v = maxY * i / nGrid;
            double y = YPos(v);
            if (i > 0) dc.DrawLine(GridPen, new Point(mL, y), new Point(w - mR, y));
            var ft = MakeText($"{v:F1}'", 7.5, LabelBrush, dpi);
            dc.DrawText(ft, new Point(mL - ft.Width - 3, y - ft.Height / 2));
        }

        dc.DrawLine(AxisPen, new Point(mL, YPos(0)), new Point(w - mR, YPos(0)));

        // Level reference lines. Level 1 (convergence) gets its own colour; the rest share one.
        for (int i = 0; i < levels.Length; i++)
        {
            double v = levels[i];
            if (v <= 0 || v >= maxY) continue;

            bool   isLevel1 = i == 0;
            double ly      = YPos(v);
            dc.DrawLine(isLevel1 ? Level1Pen : LevelPen, new Point(mL, ly), new Point(w - mR, ly));

            string label = isLevel1 ? $"{v:F1}' level 1 (converge)" : $"{v:F1}' level {i + 1}";
            var    ft    = MakeText(label, 7, isLevel1 ? Level1Brush : LevelBrush, dpi);
            dc.DrawText(ft, new Point(w - mR - ft.Width, ly - ft.Height - 1));
        }

        // Iteration-start marks, behind the series: one per fresh 3-point read, labelled with
        // its iteration number. The segment arriving at each mark spans a TPPA restart.
        for (int i = 0; i < pts.Count; i++)
        {
            if (pts[i].IterationStart is not int iter) continue;
            double x = XPos(i);
            dc.DrawLine(IterPen, new Point(x, mT), new Point(x, YPos(0)));
            var ft = MakeText(iter.ToString(), 7, IterBrush, dpi);
            dc.DrawText(ft, new Point(x + 2, mT));
        }

        // Polylines
        if (pts.Count >= 2)
        {
            DrawSeries(dc, pts, p => p.AzError, XPos, YPos, AzPen);
            DrawSeries(dc, pts, p => p.AltError, XPos, YPos, AltPen);
            DrawSeries(dc, pts, p => p.TotalError, XPos, YPos, TotalPen);
        }

        // Dots
        for (int i = 0; i < pts.Count; i++)
        {
            double x = XPos(i);
            dc.DrawEllipse(TotalBrush, null, new Point(x, YPos(pts[i].TotalError)), 2.5, 2.5);
            dc.DrawEllipse(AzBrush, null, new Point(x, YPos(pts[i].AzError)), 2, 2);
            dc.DrawEllipse(AltBrush, null, new Point(x, YPos(pts[i].AltError)), 2, 2);
        }

        // Direction letters: L/R above each AZ dot, U/D below each ALT dot. A sign change from
        // the previous reading is bold with a ring round the dot, so overshoots and reversals
        // stand out.
        bool labelAll = pts.Count < 2 || pW / (pts.Count - 1) >= MinSpacingToLabelAll;
        for (int i = 0; i < pts.Count; i++)
        {
            double x = XPos(i);
            string? prevAz  = i > 0 ? pts[i - 1].AzDirection  : null;
            string? prevAlt = i > 0 ? pts[i - 1].AltDirection : null;
            DrawDirection(dc, x, YPos(pts[i].AzError),  pts[i].AzDirection,  prevAz,
                          AzBrush,  AzRingPen,  above: true,  labelAll, mT, YPos(0), w - mR, dpi);
            DrawDirection(dc, x, YPos(pts[i].AltError), pts[i].AltDirection, prevAlt,
                          AltBrush, AltRingPen, above: false, labelAll, mT, YPos(0), w - mR, dpi);
        }

        // X labels
        int step = Math.Max(1, (pts.Count - 1) / 8 + 1);
        for (int i = 0; i < pts.Count; i += step)
        {
            var ft = MakeText(i.ToString(), 7.5, LabelBrush, dpi);
            dc.DrawText(ft, new Point(XPos(i) - ft.Width / 2, h - mB + 2));
        }

        // Legend
        DrawLegend(dc, w - mR - 2, mT + 2, dpi);
    }

    private static void DrawSeries(DrawingContext dc, ObservableCollection<ErrorChartPoint> pts,
        Func<ErrorChartPoint, double> sel, Func<int, double> xPos, Func<double, double> yPos, Pen pen)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(xPos(0), yPos(sel(pts[0]))), false, false);
            for (int i = 1; i < pts.Count; i++)
                ctx.LineTo(new Point(xPos(i), yPos(sel(pts[i]))), true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private static void DrawDirection(DrawingContext dc, double x, double y, string dir, string? prevDir,
        Brush brush, Pen ringPen, bool above, bool labelAll, double top, double bottom, double right, double dpi)
    {
        if (string.IsNullOrEmpty(dir)) return;
        if (y < top) return;   // off-scale (zoomed in) — no dot to label
        bool changed = !string.IsNullOrEmpty(prevDir) && prevDir != dir;
        if (!changed && !labelAll && prevDir is not null) return;   // prevDir null = first reading

        if (changed) dc.DrawEllipse(null, ringPen, new Point(x, y), 4.5, 4.5);

        var ft = new FormattedText(dir[..1], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                   changed ? BoldFont : Font, changed ? 9 : 7, brush, dpi);
        // Above or below the dot; where that leaves the plot (a point near zero or near the top),
        // beside it instead, so the letter never lands on its own dot.
        double tx = x - ft.Width / 2;
        double ty = above ? y - ft.Height - 3 : y + 3;
        if (ty < top || ty + ft.Height > bottom)
        {
            tx = x + 5 + ft.Width <= right ? x + 5 : x - 5 - ft.Width;   // left of the last dot
            ty = y - ft.Height / 2;
        }
        // Dark backing: the AZ and Total series often overlap, and a bare letter on the line is unreadable.
        dc.DrawRectangle(BgBrush, null, new Rect(tx - 0.5, ty + 0.5, ft.Width + 1, ft.Height - 1));
        dc.DrawText(ft, new Point(tx, ty));
    }

    private static void DrawLegend(DrawingContext dc, double right, double top, double dpi)
    {
        double y = top;
        (string Label, Brush Brush, Pen Pen)[] items =
            [("Total", TotalBrush, TotalPen), ("AZ", AzBrush, AzPen), ("ALT", AltBrush, AltPen)];
        foreach (var (label, brush, pen) in items)
        {
            var ft = MakeText(label, 7.5, brush, dpi);
            double x = right - ft.Width;
            dc.DrawLine(pen, new Point(x - 14, y + ft.Height / 2), new Point(x - 3, y + ft.Height / 2));
            dc.DrawText(ft, new Point(x, y));
            y += ft.Height + 1;
        }

        // What the ring means — the letters themselves are self-explanatory.
        var note = MakeText("◯ sign change", 7, LabelBrush, dpi);
        dc.DrawText(note, new Point(right - note.Width, y));
    }

    private double GetDpi()
    {
        try { return VisualTreeHelper.GetDpi(this).PixelsPerDip; }
        catch { return 1.0; }
    }

    private static FormattedText MakeText(string text, double size, Brush brush, double dpi)
        => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Font, size, brush, dpi);

    private static double NiceMax(double v) => v switch
    {
        <= 0.5 => 0.5,
        <= 1   => 1,
        <= 2   => 2,
        <= 5   => 5,
        <= 10  => 10,
        <= 20  => 20,
        <= 50  => 50,
        _      => Math.Ceiling(v / 10) * 10,
    };
}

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
}

public sealed class ErrorChartControl : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty =
        DependencyProperty.Register(nameof(ItemsSource), typeof(ObservableCollection<ErrorChartPoint>),
            typeof(ErrorChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnItemsSourceChanged));

    public static readonly DependencyProperty FloorProperty =
        DependencyProperty.Register(nameof(Floor), typeof(double),
            typeof(ErrorChartControl),
            new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CeilingProperty =
        DependencyProperty.Register(nameof(Ceiling), typeof(double),
            typeof(ErrorChartControl),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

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

    public double Floor
    {
        get => (double)GetValue(FloorProperty);
        set => SetValue(FloorProperty, value);
    }

    public double Ceiling
    {
        get => (double)GetValue(CeilingProperty);
        set => SetValue(CeilingProperty, value);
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

    private static readonly Pen AzPen, AltPen, TotalPen, FloorPen, CeilingPen, GridPen, AxisPen, BorderPen;
    private static readonly Brush BgBrush, LabelBrush, AzBrush, AltBrush, TotalBrush, FloorBrush, CeilingBrush;
    private static readonly Typeface Font = new("Consolas");

    static ErrorChartControl()
    {
        AzBrush      = Freeze(new SolidColorBrush(Color.FromRgb(0x55, 0xAA, 0xDD)));
        AltBrush     = Freeze(new SolidColorBrush(Color.FromRgb(0xBB, 0x77, 0xEE)));
        TotalBrush   = Freeze(new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)));
        FloorBrush   = Freeze(new SolidColorBrush(Color.FromRgb(0xCC, 0x66, 0x44)));
        CeilingBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xDD, 0x33, 0x33)));
        BgBrush      = Freeze(new SolidColorBrush(Color.FromRgb(0x1A, 0x1A, 0x1A)));
        LabelBrush   = Freeze(new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77)));

        AzPen    = Freeze(new Pen(AzBrush, 1.5)   { LineJoin = PenLineJoin.Round });
        AltPen   = Freeze(new Pen(AltBrush, 1.5)  { LineJoin = PenLineJoin.Round });
        TotalPen = Freeze(new Pen(TotalBrush, 2.0) { LineJoin = PenLineJoin.Round });
        GridPen  = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A))), 0.5));
        AxisPen  = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44))), 1));
        BorderPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33))), 1));

        var dash = new DashStyle([4, 3], 0);
        dash.Freeze();
        FloorPen   = Freeze(new Pen(FloorBrush, 1)   { DashStyle = dash });
        CeilingPen = Freeze(new Pen(CeilingBrush, 1) { DashStyle = dash });
    }

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRoundedRectangle(BgBrush, BorderPen, new Rect(0.5, 0.5, w - 1, h - 1), 3, 3);

        var pts = ItemsSource;
        if (pts is null || pts.Count == 0 || w <= 0 || h <= 0) return;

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
        maxY = Math.Max(maxY * 1.15, Math.Max(Floor, Ceiling) * 1.3);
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

        // Floor
        if (Floor > 0 && Floor < maxY)
        {
            double fy = YPos(Floor);
            dc.DrawLine(FloorPen, new Point(mL, fy), new Point(w - mR, fy));
            var ft = MakeText($"{Floor:F1}' floor", 7, FloorBrush, dpi);
            dc.DrawText(ft, new Point(w - mR - ft.Width, fy - ft.Height - 1));
        }

        // Ceiling
        if (Ceiling > 0 && Ceiling < maxY)
        {
            double cy = YPos(Ceiling);
            dc.DrawLine(CeilingPen, new Point(mL, cy), new Point(w - mR, cy));
            var ft = MakeText($"{Ceiling:F1}' ceiling", 7, CeilingBrush, dpi);
            dc.DrawText(ft, new Point(w - mR - ft.Width, cy - ft.Height - 1));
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

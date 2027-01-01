using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Controls;

/// <summary>Shared inks of the plots on the operation screen.</summary>
internal static class PlotInk
{
    public static readonly IBrush Surface = Brush("#151B22"), Ink = Brush("#E3E9F0"), Muted = Brush("#93A1B1"), Critical = Brush("#E5605B"), Warning = Brush("#E0A33A");
    public static readonly Pen Grid = new(Brush("#26303B"), 1), Head = new(Brush("#E3E9F0"), 1), Faint = new(Brush("#3A4754"), 1);
    private static readonly Dictionary<string, IBrush> Known = [];
    public static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex)).ToImmutable();
    public static IBrush Of(string hex) => Known.TryGetValue(hex, out var b) ? b : Known[hex] = Brush(hex);
    public static FormattedText Text(string text, double size, IBrush ink, bool strong = false) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, strong ? FontWeight.SemiBold : FontWeight.Normal), size, ink);
    public static double Nice(double raw)
    {
        double p = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 1e-9)))), m = raw / p;
        return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * p;
    }
}

/// <summary>One quantity of all vehicles over the time of the operation. Colours belong to the vehicles.</summary>
public sealed class FleetChart : Control
{
    public static readonly StyledProperty<FleetMetric> MetricProperty = AvaloniaProperty.Register<FleetChart, FleetMetric>(nameof(Metric));
    private Point? _pointer;
    private double[][] _low = [], _high = [];
    private (FleetHistory? History, int Count, FleetMetric Metric, int Columns, double End) _cached;

    static FleetChart() => AffectsRender<FleetChart>(MetricProperty);
    public FleetMetric Metric { get => GetValue(MetricProperty); set => SetValue(MetricProperty, value); }
    public FleetViewModel? Fleet { get; set; }
    public event Action<double>? Seek;

    private Rect Plot => new(46, 28, Math.Max(0, Bounds.Width - 56), Math.Max(0, Bounds.Height - 48));
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _pointer = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _pointer = null; InvalidateVisual(); }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Fleet?.History is { } h && Plot.Width > 10) Seek?.Invoke(Math.Clamp((e.GetPosition(this).X - Plot.X) / Plot.Width, 0, 1) * h.EndSeconds);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(PlotInk.Surface, new Rect(Bounds.Size));
        var text = Localizer.Instance;
        var title = PlotInk.Text($"{text["fleet.metric." + Metric]} ({FleetHistory.Unit(Metric)})", 12, PlotInk.Ink, strong: true);
        context.DrawText(title, new Point(8, 5));
        var plot = Plot;
        if (Fleet is not { History: { T.Count: > 1 } h, Scene: { } scene } || plot.Width < 40 || plot.Height < 20) return;
        int columns = (int)plot.Width;
        double end = Math.Max(1, h.EndSeconds);
        Reduce(h, columns, end);
        double low = double.MaxValue, high = double.MinValue;
        for (int k = 0; k < _low.Length; k++)
            for (int c = 0; c < columns; c++)
                if (!double.IsNaN(_low[k][c])) (low, high) = (Math.Min(low, _low[k][c]), Math.Max(high, _high[k][c]));
        if (low > high) { context.DrawText(PlotInk.Text(text["chart.noData"], 11, PlotInk.Muted), new Point(plot.X, plot.Y + 6)); return; }
        if (Metric == FleetMetric.Energy) (low, high) = (0, 100);
        else if (low > 0 && low < high * 0.5) low = 0;
        double pad = Metric == FleetMetric.Energy ? 0 : Math.Max((high - low) * 0.06, 0.01);
        (low, high) = (low < 0 || low > 0 ? low - pad : low, high + pad);
        double Tx(double t) => plot.X + t / end * plot.Width;
        double Ty(double v) => plot.Bottom - (v - low) / (high - low) * plot.Height;
        double step = PlotInk.Nice((high - low) / Math.Max(2, plot.Height / 26));
        for (double v = Math.Ceiling(low / step) * step; v <= high + 1e-9; v += step)
        {
            double y = Math.Round(Ty(v)) + 0.5;
            context.DrawLine(PlotInk.Grid, new Point(plot.X, y), new Point(plot.Right, y));
            var t = PlotInk.Text((Math.Abs(v) < step / 2 ? 0 : v).ToString(step >= 1 ? "0" : step >= 0.1 ? "0.0" : "0.00", CultureInfo.InvariantCulture), 10, PlotInk.Muted);
            context.DrawText(t, new Point(plot.X - 5 - t.Width, y - t.Height / 2));
        }
        double seconds = PlotInk.Nice(end / 60 / Math.Max(2, plot.Width / 60)) * 60;
        for (double t = 0; t <= end + 1e-9; t += seconds)
        {
            var label = PlotInk.Text((t / 60).ToString(seconds >= 60 ? "0" : "0.0", CultureInfo.InvariantCulture) + (t == 0 ? " min" : ""), 10, PlotInk.Muted);
            context.DrawText(label, new Point(Math.Clamp(Tx(t) - (t == 0 ? 0 : label.Width / 2), plot.X, plot.Right - label.Width), plot.Bottom + 3));
        }
        // Drawn before the clip: a picture with another scale than 1 places what follows a clip wrongly.
        double read = _pointer is { } r && plot.Inflate(new Thickness(0, 24)).Contains(r) ? Math.Clamp((r.X - plot.X) / plot.Width, 0, 1) * end : Fleet.HeadSeconds;
        // Values at the cursor beside the colour of the vehicle.
        int at = h.IndexAt(read);
        double x = Bounds.Width - 10;
        // The names stand there only where all of them fit beside the title; the cards of the vehicles show which colour is whose.
        bool named = title.Width + 24 + scene.Vehicles.Sum(v => PlotInk.Text(v.Name + " 88.8", 11, PlotInk.Ink).Width + 22) < Bounds.Width;
        for (int n = h.Tracks.Count - 1; n >= 0; n--)
        {
            double v = at < 0 ? double.NaN : FleetHistory.Column(h.Tracks[n], Metric)[at];
            var t = PlotInk.Text((named ? scene.Vehicles[n].Name + " " : "") + (double.IsNaN(v) ? "—" : v.ToString(Math.Abs(v) >= 100 ? "0" : Math.Abs(v) >= 10 ? "0.0" : "0.00", CultureInfo.InvariantCulture)), 11, PlotInk.Ink);
            x -= t.Width;
            context.DrawText(t, new Point(x, 6));
            context.DrawEllipse(PlotInk.Of(FleetSceneBuilder.ColorOf(n)), null, new Point(x - 7, 13), 3.5, 3.5);
            x -= 22;
            using (context.PushClip(plot.Inflate(1)))
            for (int k = 0; k < _low.Length; k++)
            {
                var pen = new Pen(PlotInk.Of(FleetSceneBuilder.ColorOf(k)), 1.6, lineJoin: PenLineJoin.Round);
                var shape = new StreamGeometry();
                using (var g = shape.Open())
                {
                    bool open = false;
                    for (int c = 0; c < columns; c++)
                    {
                        if (double.IsNaN(_low[k][c])) { if (open) g.EndFigure(false); open = false; continue; }
                        var p = new Point(plot.X + c, Ty(_low[k][c]));
                        if (!open) { g.BeginFigure(p, false); open = true; } else g.LineTo(p);
                        if (_high[k][c] > _low[k][c]) g.LineTo(new Point(p.X, Ty(_high[k][c])));
                    }
                    if (open) g.EndFigure(false);
                }
                context.DrawGeometry(null, pen, shape);
            }
        double head = Tx(Fleet.HeadSeconds);
        if (head <= plot.Right + 0.5) context.DrawLine(PlotInk.Head, new Point(head, plot.Y), new Point(head, plot.Bottom));
        if (_pointer is { } q && plot.Inflate(new Thickness(0, 24)).Contains(q))
        {
            context.DrawLine(PlotInk.Faint, new Point(q.X, plot.Y), new Point(q.X, plot.Bottom));
        }
    }
    }

    /// <summary>Lowest and highest value for each column of pixels, so that a short peak stays visible.</summary>
    private void Reduce(FleetHistory h, int columns, double end)
    {
        if (_cached == (h, h.T.Count, Metric, columns, end)) return;
        _cached = (h, h.T.Count, Metric, columns, end);
        (_low, _high) = (new double[h.Tracks.Count][], new double[h.Tracks.Count][]);
        for (int k = 0; k < h.Tracks.Count; k++)
        {
            (_low[k], _high[k]) = (new double[columns], new double[columns]);
            Array.Fill(_low[k], double.NaN);
            Array.Fill(_high[k], double.NaN);
            var values = FleetHistory.Column(h.Tracks[k], Metric);
            for (int i = 0; i < h.T.Count; i++)
            {
                double v = values[i];
                if (double.IsNaN(v)) continue;
                int c = Math.Clamp((int)(h.T[i] / end * columns), 0, columns - 1);
                _low[k][c] = double.IsNaN(_low[k][c]) ? v : Math.Min(_low[k][c], v);
                _high[k][c] = double.IsNaN(_high[k][c]) ? v : Math.Max(_high[k][c], v);
            }
            // Columns between two samples keep the line closed.
            for (int c = 1, last = -1; c < columns; c++)
            {
                if (!double.IsNaN(_low[k][c - 1])) last = c - 1;
                if (double.IsNaN(_low[k][c]) && last >= 0 && c - last < columns / 40 + 3) (_low[k][c], _high[k][c]) = (_low[k][last], _low[k][last]);
            }
        }
    }
}

/// <summary>Phases, events and the shown time. A click or a drag seeks in a record.</summary>
public sealed class FleetTimeline : Control
{
    private static readonly IBrush[] Bands = [PlotInk.Brush("#22303C"), PlotInk.Brush("#1B2731")];
    public FleetViewModel? Fleet { get; set; }
    public event Action<double>? Seek;
    private bool _dragging;

    protected override void OnPointerPressed(PointerPressedEventArgs e) { base.OnPointerPressed(e); _dragging = true; e.Pointer.Capture(this); Go(e); }
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); if (_dragging) Go(e); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _dragging = false; e.Pointer.Capture(null); }
    private void Go(PointerEventArgs e) { if (Fleet is { } f && Bounds.Width > 20) Seek?.Invoke(Math.Clamp((e.GetPosition(this).X - 8) / (Bounds.Width - 16), 0, 1) * End(f)); }
    private static double End(FleetViewModel f) => f.IsReplay ? Math.Max(1, f.History?.EndSeconds ?? 1) : Math.Max(f.Scene?.NominalSeconds ?? 2700, f.History?.EndSeconds ?? 0);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(PlotInk.Surface, new Rect(Bounds.Size));
        if (Fleet is not { History: { } h } f || Bounds.Width < 60) return;
        double end = End(f), w = Bounds.Width - 16;
        double Tx(double t) => 8 + t / end * w;
        for (int i = 0; i < h.Phases.Count; i++)
        {
            double a = Tx(h.Phases[i].T), b = Tx(i + 1 < h.Phases.Count ? h.Phases[i + 1].T : h.EndSeconds);
            context.FillRectangle(Bands[i % 2], new Rect(a, 4, Math.Max(1, b - a), 18));
            var name = PlotInk.Text(Localizer.Instance.Find("fleet.phase." + h.Phases[i].Phase) ?? h.Phases[i].Phase, 10.5, PlotInk.Muted);
            if (name.Width < b - a - 8) context.DrawText(name, new Point(a + 4, 6));
        }
        foreach (var e in h.Events)
        {
            var ink = e.Kind switch { "Collision" or "HardLanding" or "NearMiss" or "lost" => PlotInk.Critical, "event" => PlotInk.Warning, "inspection" or "verdict" => PlotInk.Of("#3FB37F"), _ => null };
            if (ink is not null) context.FillRectangle(ink, new Rect(Tx(e.T) - 1, 24, 2, 8));
        }
        double head = Tx(f.HeadSeconds);
        context.DrawLine(new Pen(PlotInk.Ink, 2), new Point(head, 2), new Point(head, Bounds.Height - 2));
        var clock = PlotInk.Text($"{FleetViewModel.Clock(f.HeadSeconds)} / {FleetViewModel.Clock(end)}", 10.5, PlotInk.Ink);
        context.DrawText(clock, new Point(Math.Clamp(head + 6, 8, Bounds.Width - clock.Width - 6), Bounds.Height - clock.Height - 1));
    }
}

/// <summary>Chart of the area from above: depths, coast, solids, zones, tracks and everybody's present place.</summary>
public sealed class FleetMap : Control
{
    private WriteableBitmap? _ground;
    private FleetSceneV1? _of;
    public FleetViewModel? Fleet { get; set; }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(PlotInk.Surface, new Rect(Bounds.Size));
        if (Fleet is not { Scene: { } s, History: { } h } f) return;
        if (!ReferenceEquals(s, _of)) { _ground?.Dispose(); _ground = Shade(s); _of = s; }
        // The part of the area in which the operation works, with a margin.
        double west = s.Zones.Min(z => z.X - z.WidthM / 2), east = s.Zones.Max(z => z.X + z.WidthM / 2), north = s.Zones.Max(z => z.Y + z.HeightM / 2), south = Math.Min(s.Zones.Min(z => z.Y - z.HeightM / 2), Math.Min(s.Pad.Y, s.Dock.Y));
        double all = s.AreaHalfM + 60, half = Math.Min(all, Math.Max(east - west, north - south) / 2 + 45), cx = (east + west) / 2, cy = (north + south) / 2;
        double size = Math.Min(Bounds.Width, Bounds.Height), k = size / (2 * half);
        var o = new Point((Bounds.Width - size) / 2, (Bounds.Height - size) / 2);
        Point At(double x, double y) => new(o.X + (x - cx + half) * k, o.Y + (half - y + cy) * k);
        var area = new Rect(o, new Size(size, size));
        using var clip = context.PushClip(area);
        double pixels = s.GridColumns / (2 * all);
        context.DrawImage(_ground!, new Rect((cx - half + all) * pixels, (all - cy - half) * pixels, 2 * half * pixels, 2 * half * pixels), area);
        foreach (var z in s.Zones)
        {
            context.DrawRectangle(null, new Pen(PlotInk.Muted, 1), new Rect(At(z.X - z.WidthM / 2, z.Y + z.HeightM / 2), At(z.X + z.WidthM / 2, z.Y - z.HeightM / 2)));
            context.DrawText(PlotInk.Text(z.Id, 11, PlotInk.Ink, strong: true), At(z.X - z.WidthM / 2, z.Y + z.HeightM / 2) + new Point(3, 1));
        }
        foreach (var b in s.Solids) if (b.TopZ > -1.5) context.DrawEllipse(b.Charted ? PlotInk.Muted : PlotInk.Warning, null, At(b.X, b.Y), Math.Max(1.3, b.RadiusM * k), Math.Max(1.3, b.RadiusM * k));
        for (int v = 0; v < h.Tracks.Count; v++)
        {
            var t = h.Tracks[v];
            var line = new StreamGeometry();
            using (var g = line.Open())
            {
                bool open = false;
                Point last = default;
                for (int i = 0; i <= f.Index && i < t.X.Count; i++)
                {
                    if (double.IsNaN(t.X[i])) continue;
                    var p = At(t.X[i], t.Y[i]);
                    if (!open) { g.BeginFigure(p, false); open = true; last = p; }
                    else if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) > 1) { g.LineTo(p); last = p; }
                }
                if (open) g.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(PlotInk.Of(FleetSceneBuilder.ColorOf(v)), 1.4), line);
        }
        if (f.Frame is not { } frame) return;
        var names = new List<Rect>();
        foreach (var c in frame.Candidates ?? [])
        {
            var p = At(c.X, c.Y);
            context.DrawEllipse(null, new Pen(PlotInk.Of(FleetSceneBuilder.CandidateColor(c.Status)), 2), p, 4.5, 4.5);
            var name = PlotInk.Text(c.Id, 10, PlotInk.Ink);
            var box = new Rect(p + new Point(6, -7), new Size(name.Width, name.Height));
            if (names.Exists(n => n.Intersects(box))) box = box.Translate(new Vector(-box.Width - 12, 0));
            names.Add(box);
            context.DrawText(name, box.Position);
        }
        foreach (var b in frame.Boats) Arrow(context, At(b.X, b.Y), b.YawDeg, 5, PlotInk.Ink);
        for (int v = 0; v < frame.Vehicles.Length; v++)
        {
            var q = frame.Vehicles[v];
            string color = FleetSceneBuilder.ColorOf(Array.FindIndex(s.Vehicles, a => a.Id == q.Id));
            if (q.Detail?.Way is { Length: > 0 } way) context.DrawLine(new Pen(PlotInk.Of(color), 1, DashStyle.Dash), At(q.Position.X, q.Position.Y), At(way[^1].X, way[^1].Y));
            Arrow(context, At(q.Position.X, q.Position.Y), q.YawDeg, 9, PlotInk.Of(color));
        }
        double hundred = 100 * k;
        var foot = new Point(o.X + 10, o.Y + size - 10);
        context.DrawLine(new Pen(PlotInk.Ink, 2), foot, foot + new Point(hundred, 0));
        context.DrawText(PlotInk.Text("100 m", 10, PlotInk.Ink), foot + new Point(4, -15));
    }

    private static void Arrow(DrawingContext context, Point at, double yaw, double size, IBrush fill)
    {
        var (s, c) = Math.SinCos(yaw * Math.PI / 180);
        Point P(double forward, double left) => at + new Point(c * forward - s * left, -(s * forward + c * left)) * size;
        var g = new StreamGeometry();
        using (var x = g.Open()) { x.BeginFigure(P(1, 0), true); x.LineTo(P(-0.7, 0.6)); x.LineTo(P(-0.35, 0)); x.LineTo(P(-0.7, -0.6)); x.EndFigure(true); }
        context.DrawGeometry(fill, new Pen(PlotInk.Surface, 1), g);
    }

    /// <summary>Deeper water is darker, one hue. Land is grey green.</summary>
    private static WriteableBitmap Shade(FleetSceneV1 s)
    {
        var bitmap = new WriteableBitmap(new PixelSize(s.GridColumns, s.GridRows), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
        var pixels = new byte[s.GridColumns * s.GridRows * 4];
        for (int j = 0; j < s.GridRows; j++)
            for (int i = 0; i < s.GridColumns; i++)
            {
                double z = s.GroundZ[j * s.GridColumns + i], t = Math.Clamp(-z / 35, 0, 1);
                int at = ((s.GridRows - 1 - j) * s.GridColumns + i) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = z > 0 ? ((byte)74, (byte)82, (byte)70, (byte)255) : ((byte)(44 - 24 * t), (byte)(92 - 58 * t), (byte)(122 - 68 * t), (byte)255);
            }
        using var target = bitmap.Lock();
        for (int y = 0; y < s.GridRows; y++) Marshal.Copy(pixels, y * s.GridColumns * 4, target.Address + y * target.RowBytes, s.GridColumns * 4);
        return bitmap;
    }
}

/// <summary>Thrust of each actuator from the middle outwards, as reported by HydRust. A failed one is marked.</summary>
public sealed class ThrustBars : Control
{
    public static readonly StyledProperty<FleetVehicleCard?> CardProperty = AvaloniaProperty.Register<ThrustBars, FleetVehicleCard?>(nameof(Card));
    public FleetVehicleCard? Card { get => GetValue(CardProperty); set => SetValue(CardProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != CardProperty) return;
        if (change.OldValue is FleetVehicleCard old) old.PropertyChanged -= OnCard;
        if (change.NewValue is FleetVehicleCard now) now.PropertyChanged += OnCard;
        InvalidateVisual();
    }

    private void OnCard(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(FleetVehicleCard.Frame)) InvalidateVisual(); }

    public override void Render(DrawingContext context)
    {
        if (Card is not { } card || card.Frame?.Detail is not { ThrustersN: { Length: > 0 } n } d) return;
        double w = Bounds.Width / n.Length, mid = Bounds.Height / 2;
        context.DrawLine(PlotInk.Faint, new Point(0, mid), new Point(Bounds.Width, mid));
        for (int i = 0; i < n.Length; i++)
        {
            double limit = i < card.ThrusterLimitsN.Count && card.ThrusterLimitsN[i] > 0 ? card.ThrusterLimitsN[i] : Math.Max(1, n.Max(Math.Abs));
            double h = Math.Clamp(Math.Abs(n[i]) / limit, 0, 1) * (mid - 1);
            var bar = new Rect(i * w + 1.5, n[i] >= 0 ? mid - h : mid, Math.Max(2, w - 3), Math.Max(1, h));
            bool failed = i < d.ThrustersHealthy.Length && !d.ThrustersHealthy[i];
            if (failed) context.DrawRectangle(null, new Pen(PlotInk.Critical, 1.5), new Rect(i * w + 1.5, 1, Math.Max(2, w - 3), Bounds.Height - 2));
            context.DrawRectangle(failed ? PlotInk.Critical : PlotInk.Of(card.Color), null, bar, 1.5, 1.5);
        }
    }
}

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.ViewModels;

namespace Hydronom.Studio.Controls;

/// <summary>Time plot of recorded samples with one value axis, a playback cursor and a hover read-out.</summary>
public sealed class TelemetryChart : Control
{
    // Checked for adjacent-pair colour-vision separation and contrast on the panel surface; slots are never reordered.
    private static readonly Color[] Slots = [Color.Parse("#4C9BE8"), Color.Parse("#1FA890"), Color.Parse("#D08A2E"), Color.Parse("#C46BC0")];
    private static readonly IBrush Surface = Brush("#151B22"), Ink = Brush("#E3E9F0"), Muted = Brush("#93A1B1");
    private static readonly Pen Grid = new(Brush("#26303B"), 1), HeadLine = new(Brush("#E3E9F0"), 1), Hover = new(Brush("#5B6B7C"), 1);
    private static readonly Pen[] Lines = Slots.Select(c => new Pen(new SolidColorBrush(c), 2, lineJoin: PenLineJoin.Round)).ToArray();

    public static readonly StyledProperty<TelemetryChartModel?> ModelProperty = AvaloniaProperty.Register<TelemetryChart, TelemetryChartModel?>(nameof(Model));
    private readonly List<List<double>> _values = [];
    private SimulationRun? _run;
    private TelemetryChartModel? _cachedModel;
    private double _head;
    private Point? _pointer;

    static TelemetryChart() => AffectsRender<TelemetryChart>(ModelProperty);

    public TelemetryChartModel? Model { get => GetValue(ModelProperty); set => SetValue(ModelProperty, value); }

    /// <summary>The operator clicked a time on the chart.</summary>
    public event Action<double>? Seek;

    public void Show(SimulationRun? run, double headSeconds)
    {
        if (ReferenceEquals(run, _run) && _head == headSeconds && _values.Count > 0 && _values[0].Count == (run?.Count ?? 0)) return;
        if (!ReferenceEquals(run, _run)) _values.Clear();
        _run = run;
        _head = headSeconds;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _pointer = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _pointer = null; InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var plot = Plot;
        if (_run is { Count: > 1 } run && plot.Width > 10) Seek?.Invoke(Math.Clamp((e.GetPosition(this).X - plot.X) / plot.Width, 0, 1) * run.EndSeconds);
    }

    private Rect Plot => new(50, 42, Math.Max(0, Bounds.Width - 60), Math.Max(0, Bounds.Height - 62));

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Surface, new Rect(Bounds.Size));
        if (Model is not { } model || Bounds.Width < 120 || Bounds.Height < 80) return;
        context.DrawText(Label(model.Title, 12.5, Ink, FontWeight.SemiBold), new Point(10, 6));
        var plot = Plot;
        if (_run is not { Count: > 1 } run) return;

        Load(model, run);
        int n = _values[0].Count;
        var (low, high) = Range();
        if (low > high) return;
        double pad = Math.Max((high - low) * 0.08, 0.01);
        (low, high) = (low - pad, high + pad);
        double end = run.EndSeconds, start = run[0].Seconds;
        double Tx(double t) => plot.X + (t - 0) / end * plot.Width;
        double Ty(double v) => plot.Bottom - (v - low) / (high - low) * plot.Height;

        double step = NiceStep((high - low) / Math.Max(2, plot.Height / 34));
        string format = step >= 1 ? "0" : step >= 0.1 ? "0.0" : step >= 0.01 ? "0.00" : "0.000";
        for (double v = Math.Ceiling(low / step) * step; v <= high; v += step)
        {
            double y = Math.Round(Ty(v)) + 0.5;
            context.DrawLine(Grid, new Point(plot.X, y), new Point(plot.Right, y));
            var text = Label((Math.Abs(v) < step / 2 ? 0 : v).ToString(format, CultureInfo.InvariantCulture), 10.5, Muted);
            context.DrawText(text, new Point(plot.X - 6 - text.Width, y - text.Height / 2));
        }
        double seconds = NiceStep(end / Math.Max(2, plot.Width / 80));
        for (double t = 0; t <= end + 1e-9; t += seconds)
        {
            var text = Label(t.ToString(seconds < 1 ? "0.0" : "0", CultureInfo.InvariantCulture) + (t == 0 ? " s" : ""), 10.5, Muted);
            context.DrawText(text, new Point(Math.Min(Tx(t) - (t == 0 ? 0 : text.Width / 2), plot.Right - text.Width), plot.Bottom + 4));
        }

        using (context.PushClip(plot.Inflate(1)))
            for (int k = 0; k < _values.Count; k++) context.DrawGeometry(null, Lines[k], Trace(_values[k], model.Series[k].WrapsAt360, n, run, Tx, Ty, plot.Width));

        double cursor = Math.Clamp(Tx(_head), plot.X, plot.Right);
        context.DrawLine(HeadLine, new Point(cursor, plot.Y), new Point(cursor, plot.Bottom));
        double read = _head;
        if (_pointer is { } p && plot.Inflate(new Thickness(0, 30)).Contains(p))
        {
            read = Math.Clamp((p.X - plot.X) / plot.Width, 0, 1) * end;
            context.DrawLine(Hover, new Point(p.X, plot.Y), new Point(p.X, plot.Bottom));
        }
        int at = Math.Min(run.IndexAt(Math.Max(read, start)), n - 1);

        double x = 10;
        for (int k = 0; k < _values.Count; k++)
        {
            double v = _values[k][at];
            string name = model.Series.Count > 1 ? model.Series[k].Label + "  " : "";
            var text = Label(name + (double.IsNaN(v) ? "—" : v.ToString("0.00", CultureInfo.InvariantCulture)), 11, Ink);
            context.FillRectangle(new SolidColorBrush(Slots[k]), new Rect(x, 30, 10, 3), 1.5f);
            context.DrawText(text, new Point(x + 15, 24));
            x += text.Width + 31;
            if (!double.IsNaN(v)) context.DrawEllipse(new SolidColorBrush(Slots[k]), new Pen(Surface, 2), new Point(Tx(run[at].Seconds), Ty(v)), 4.5, 4.5);
        }
        var time = Label(run[at].Seconds.ToString("0.00", CultureInfo.InvariantCulture) + " s", 11, Muted);
        if (x + time.Width < plot.Right) context.DrawText(time, new Point(plot.Right - time.Width, 24));
    }

    private void Load(TelemetryChartModel model, SimulationRun run)
    {
        if (!ReferenceEquals(model, _cachedModel) || _values.Count != model.Series.Count)
        {
            _values.Clear();
            foreach (var _ in model.Series) _values.Add([]);
            _cachedModel = model;
        }
        int n = run.Count;
        for (int k = 0; k < model.Series.Count; k++)
            for (int i = _values[k].Count; i < n; i++) _values[k].Add(model.Series[k].Read(run, i) ?? double.NaN);
    }

    private (double Low, double High) Range()
    {
        double low = double.MaxValue, high = double.MinValue;
        foreach (var series in _values)
            foreach (double v in series)
                if (!double.IsNaN(v)) { low = Math.Min(low, v); high = Math.Max(high, v); }
        return (low, high);
    }

    /// <summary>Keeps the minimum and maximum of every pixel column so that short peaks stay visible.</summary>
    private static StreamGeometry Trace(List<double> values, bool wraps, int n, SimulationRun run, Func<double, double> tx, Func<double, double> ty, double width)
    {
        var geometry = new StreamGeometry();
        using var g = geometry.Open();
        int bucket = Math.Max(1, (int)(n / Math.Max(1, width)));
        bool open = false;
        double previous = double.NaN;
        void Add(int i)
        {
            double v = values[i];
            if (double.IsNaN(v)) { if (open) g.EndFigure(false); open = false; previous = v; return; }
            if (open && wraps && Math.Abs(v - previous) > 180) { g.EndFigure(false); open = false; }
            var p = new Point(tx(run[i].Seconds), ty(v));
            if (open) g.LineTo(p); else { g.BeginFigure(p, false); open = true; }
            previous = v;
        }
        for (int i = 0; i < n; i += bucket)
        {
            if (bucket == 1) { Add(i); continue; }
            int min = i, max = i;
            for (int j = i + 1; j < Math.Min(n, i + bucket); j++)
            {
                if (values[j] < values[min]) min = j;
                if (values[j] > values[max]) max = j;
            }
            Add(Math.Min(min, max));
            if (min != max) Add(Math.Max(min, max));
        }
        if (open) g.EndFigure(false);
        return geometry;
    }

    private static double NiceStep(double raw)
    {
        double power = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(raw, 1e-9)))), f = raw / power;
        return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * power;
    }

    private static FormattedText Label(string text, double size, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, brush);

    private static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));
}

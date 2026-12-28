using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Hydronom.Studio.Client.Localization;

namespace Hydronom.Studio.Controls;

/// <param name="Slot">Colour slot of the run. It stays with the run.</param>
/// <param name="Points">Points in drawing order. NaN leaves a gap.</param>
public sealed record PlotLine(int Slot, string Name, IReadOnlyList<Point> Points);

/// <summary>Lines of several runs over one shared axis, or their paths from above with equal scales.</summary>
public sealed class ComparisonPlot : Control
{
    private static readonly IBrush Surface = new SolidColorBrush(Color.Parse("#151B22")), Ink = new SolidColorBrush(Color.Parse("#E3E9F0")), Muted = new SolidColorBrush(Color.Parse("#93A1B1"));
    private static readonly Pen Grid = new(new SolidColorBrush(Color.Parse("#26303B")), 1), Hover = new(new SolidColorBrush(Color.Parse("#5B6B7C")), 1), Obstacle = new(new SolidColorBrush(Color.Parse("#93A1B1")), 1.5);
    // Equal runs lie on one another. Gaps in the upper lines let the lower ones show, and tell the runs apart without colour.
    private static readonly DashStyle?[] Dashes = [null, new([4, 4], 0), new([2, 6], 0), new([1, 3], 0)];
    private static readonly Pen[] Strokes = TelemetryChart.Fills.Select((f, i) => new Pen(f, 2, Dashes[i])).ToArray();
    private IReadOnlyList<PlotLine> _lines = [];
    private IReadOnlyList<(Point Center, double Radius)> _circles = [];
    private string _title = "", _axis = "";
    private Point? _pointer;

    /// <summary>One metre is equally long in both directions.</summary>
    public bool EqualScales { get; set; }

    public void Show(string title, string axis, IReadOnlyList<PlotLine> lines, IReadOnlyList<(Point, double)>? circles = null)
    {
        (_title, _axis, _lines, _circles) = (title, axis, lines, circles ?? []);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _pointer = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _pointer = null; InvalidateVisual(); }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Surface, new Rect(Bounds.Size));
        if (Bounds.Width < 160 || Bounds.Height < 120) return;
        context.DrawText(TelemetryChart.Label(_title, 12.5, Ink, FontWeight.SemiBold), new Point(10, 6));
        var plot = new Rect(52, 32, Bounds.Width - 66, Bounds.Height - 68);
        var all = _lines.SelectMany(l => l.Points).Where(p => !double.IsNaN(p.Y) && !double.IsNaN(p.X)).ToArray();
        if (all.Length < 2) { context.DrawText(TelemetryChart.Label(Localizer.Instance["compare.noData"], 11.5, Muted), new Point(plot.X, plot.Y + 8)); return; }
        double x0 = all.Min(p => p.X), x1 = all.Max(p => p.X), y0 = all.Min(p => p.Y), y1 = all.Max(p => p.Y);
        if (EqualScales)
        {
            foreach (var (c, r) in _circles) (x0, x1, y0, y1) = (Math.Min(x0, c.X - r), Math.Max(x1, c.X + r), Math.Min(y0, c.Y - r), Math.Max(y1, c.Y + r));
            double scale = Math.Max((x1 - x0) / plot.Width, (y1 - y0) / plot.Height) * 1.08 + 1e-6, cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
            (x0, x1, y0, y1) = (cx - scale * plot.Width / 2, cx + scale * plot.Width / 2, cy - scale * plot.Height / 2, cy + scale * plot.Height / 2);
        }
        else
        {
            double pad = Math.Max((y1 - y0) * 0.08, 0.005);
            (y0, y1, x1) = (y0 - pad, y1 + pad, Math.Max(x1, x0 + 1e-6));
        }
        double Tx(double x) => plot.X + (x - x0) / (x1 - x0) * plot.Width;
        double Ty(double y) => plot.Bottom - (y - y0) / (y1 - y0) * plot.Height;

        double sy = TelemetryChart.NiceStep((y1 - y0) / Math.Max(2, plot.Height / 34)), sx = TelemetryChart.NiceStep((x1 - x0) / Math.Max(2, plot.Width / 80));
        static string Text(double v, double step) => (Math.Abs(v) < step / 2 ? 0 : v).ToString(step >= 1 ? "0" : step >= 0.1 ? "0.0" : step >= 0.01 ? "0.00" : "0.0000", CultureInfo.InvariantCulture);
        for (double v = Math.Ceiling(y0 / sy) * sy; v <= y1; v += sy)
        {
            double y = Math.Round(Ty(v)) + 0.5;
            context.DrawLine(Grid, new Point(plot.X, y), new Point(plot.Right, y));
            var text = TelemetryChart.Label(Text(v, sy), 10.5, Muted);
            context.DrawText(text, new Point(plot.X - 6 - text.Width, y - text.Height / 2));
        }
        for (double v = Math.Ceiling(x0 / sx) * sx; v <= x1 + 1e-9; v += sx)
        {
            var text = TelemetryChart.Label(Text(v, sx), 10.5, Muted);
            context.DrawText(text, new Point(Math.Clamp(Tx(v) - text.Width / 2, plot.X, plot.Right - text.Width), plot.Bottom + 4));
        }
        var axis = TelemetryChart.Label(_axis, 10.5, Muted);
        context.DrawText(axis, new Point(plot.Right - axis.Width, plot.Bottom + 18));

        using (context.PushClip(plot.Inflate(1)))
        {
            foreach (var (c, r) in _circles) context.DrawEllipse(null, Obstacle, new Point(Tx(c.X), Ty(c.Y)), r / (x1 - x0) * plot.Width, r / (y1 - y0) * plot.Height);
            foreach (var line in _lines)
            {
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    bool open = false;
                    Point last = default;
                    for (int i = 0; i < line.Points.Count; i++)
                    {
                        var p = line.Points[i];
                        if (double.IsNaN(p.X) || double.IsNaN(p.Y)) { if (open) g.EndFigure(false); open = false; continue; }
                        var q = new Point(Tx(p.X), Ty(p.Y));
                        if (open && Math.Abs(q.X - last.X) + Math.Abs(q.Y - last.Y) < 0.4 && i < line.Points.Count - 1) continue;
                        if (open) g.LineTo(q); else { g.BeginFigure(q, false); open = true; }
                        last = q;
                    }
                    if (open) g.EndFigure(false);
                }
                context.DrawGeometry(null, Strokes[line.Slot], geometry);
            }
        }
        if (!EqualScales && _pointer is { } at && plot.Contains(at))
        {
            context.DrawLine(Hover, new Point(at.X, plot.Y), new Point(at.X, plot.Bottom));
            double x = x0 + (at.X - plot.X) / plot.Width * (x1 - x0), row = plot.Y + 4;
            foreach (var line in _lines)
            {
                var near = line.Points.Where(p => !double.IsNaN(p.X)).DefaultIfEmpty(new(double.NaN, double.NaN)).MinBy(p => Math.Abs(p.X - x));
                bool covered = !double.IsNaN(near.Y) && Math.Abs(near.X - x) < (x1 - x0) * 0.02;
                if (covered) context.DrawEllipse(TelemetryChart.Fills[line.Slot], new Pen(Surface, 2), new Point(Tx(near.X), Ty(near.Y)), 4.5, 4.5);
                var text = TelemetryChart.Label(covered ? near.Y.ToString("0.000", CultureInfo.InvariantCulture) : "—", 11, Ink);
                double left = at.X + 12 + 90 > plot.Right ? at.X - 80 : at.X + 12;
                context.FillRectangle(Surface, new Rect(left - 4, row, text.Width + 24, text.Height + 1));
                context.FillRectangle(TelemetryChart.Fills[line.Slot], new Rect(left, row + 6, 10, 3), 1.5f);
                context.DrawText(text, new Point(left + 15, row));
                row += text.Height + 1;
            }
        }
    }
}

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.Localization;

namespace Hydronom.Studio.Controls;

/// <summary>Small parts that the pages of the operation are made of.</summary>
internal static class PageKit
{
    /// <summary>The orange of YTÜ CORE. It marks what is chosen or what matters now, never a series or a state.</summary>
    public const string Core = "#F28C28";
    public static string Tr(string key) => Localizer.Instance[key];
    public static string Tr(string key, params object?[] values) => Localizer.Instance.Format(key, values);
    public static string N(double? v, string format = "0.0") => v is { } x && double.IsFinite(x) ? x.ToString(format, CultureInfo.InvariantCulture) is var s && s.StartsWith('-') && !s.Any(c => c is >= '1' and <= '9') ? s[1..] : s : "—"; // No minus before a zero.

    public static IBrush Ink(InsightTone tone) => tone switch { InsightTone.Good => PlotInk.Of("#3FB37F"), InsightTone.Warn => PlotInk.Warning, InsightTone.Bad => PlotInk.Critical, InsightTone.Absent => PlotInk.Of("#6B7A8B"), _ => PlotInk.Ink };
    public static string Sign(InsightTone tone) => tone switch { InsightTone.Good => "✓ ", InsightTone.Warn => "▲ ", InsightTone.Bad => "✗ ", _ => "" };

    public static InsightCell Cell(string text, InsightTone tone = InsightTone.Plain) => new(text, tone);

    public static TextBlock Text(string text, double size = 12, IBrush? ink = null, bool strong = false, bool wrap = false) => new()
    {
        Text = text, FontSize = size, Foreground = ink ?? PlotInk.Ink, FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontFeatures = [FontFeature.Parse("tnum")]
    };

    public static Border Card(string title, Control content, string? note = null)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 6), Children = { new Rectangle { Width = 3, Height = 14, Fill = PlotInk.Of(Core), RadiusX = 1.5, RadiusY = 1.5 }, Text(title, 13, strong: true) } };
        if (note is not null) head.Children.Add(Text(note, 11, PlotInk.Muted));
        var grid = new Grid { RowDefinitions = new("Auto,*") };
        Grid.SetRow(content, 1);
        grid.Children.Add(head);
        grid.Children.Add(content);
        return new Border { Background = PlotInk.Of("#171D25"), BorderBrush = PlotInk.Of("#2A3441"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 9), Child = grid };
    }

    public static Control Scroll(Control content) => new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

    public static Grid Lay(string columns, string rows, params (Control What, int Column, int Row, int ColumnSpan, int RowSpan)[] parts)
    {
        var g = new Grid { ColumnDefinitions = new(columns), RowDefinitions = new(rows), ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var p in parts)
        {
            Grid.SetColumn(p.What, p.Column);
            Grid.SetRow(p.What, p.Row);
            Grid.SetColumnSpan(p.What, p.ColumnSpan);
            Grid.SetRowSpan(p.What, p.RowSpan);
            g.Children.Add(p.What);
        }
        return g;
    }

    public static Ellipse Dot(string color, double size = 9) => new() { Width = size, Height = size, Fill = PlotInk.Of(color), VerticalAlignment = VerticalAlignment.Center };

    public static StackPanel Named(string name, string color, double size = 12, bool strong = false) => new() { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Dot(color), Text(name, size, strong: strong) } };
}

/// <summary>A table that is laid out again only when its content changed. Rows can be chosen with the mouse.</summary>
internal sealed class InsightTable : ScrollViewer
{
    private readonly Grid _grid = new() { ColumnSpacing = 18 };
    private readonly string _columns;
    private string _shown = "";
    public event Action<int>? Chosen;
    public string Empty { get; set; } = "fleet.page.none";

    public InsightTable(string columns)
    {
        _columns = columns;
        Content = _grid;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
    }

    public void Show(string[] heads, IReadOnlyList<InsightCell[]> rows, int chosen = -1, IReadOnlyList<string?>? colors = null)
    {
        string now = $"{chosen}|{string.Join('|', heads)}|{string.Join('\n', rows.Select(r => string.Join('|', r.Select(c => c.Text + (int)c.Tone))))}|{(colors is null ? "" : string.Join(',', colors))}";
        if (now == _shown) return;
        _shown = now;
        _grid.Children.Clear();
        _grid.ColumnDefinitions = new(_columns);
        _grid.RowDefinitions = new(string.Join(',', Enumerable.Repeat("Auto", Math.Max(2, rows.Count + 1))));
        for (int c = 0; c < heads.Length; c++) Put(PageKit.Text(heads[c], 11, PlotInk.Muted), c, 0);
        if (rows.Count == 0) { var none = PageKit.Text(PageKit.Tr(Empty), 12, PlotInk.Muted, wrap: true); Grid.SetColumnSpan(none, Math.Max(1, _grid.ColumnDefinitions.Count)); Put(none, 0, 1); }
        for (int r = 0; r < rows.Count; r++)
        {
            int row = r;
            var back = new Border { Background = r == chosen ? PlotInk.Of("#33291D") : r % 2 == 0 ? Brushes.Transparent : PlotInk.Of("#1A212A"), BorderBrush = PlotInk.Of(PageKit.Core), BorderThickness = new Thickness(r == chosen ? 2 : 0, 0, 0, 0), Margin = new Thickness(-4, 0) };
            if (Chosen is not null) { back.Cursor = new Cursor(StandardCursorType.Hand); back.PointerPressed += (_, _) => Chosen?.Invoke(row); }
            Grid.SetColumnSpan(back, Math.Max(1, _grid.ColumnDefinitions.Count));
            Put(back, 0, r + 1);
            for (int c = 0; c < rows[r].Length; c++)
            {
                var cell = rows[r][c];
                var text = PageKit.Text(PageKit.Sign(cell.Tone) + cell.Text, 12, PageKit.Ink(cell.Tone));
                ToolTip.SetTip(text, cell.Text);
                Control what = c == 0 && colors?[r] is { } color ? new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { PageKit.Dot(color), text } } : text;
                what.Margin = new Thickness(c == 0 ? 4 : 0, 3, 0, 3);
                what.IsHitTestVisible = Chosen is null;
                Put(what, c, r + 1);
            }
        }
    }

    private void Put(Control what, int column, int row)
    {
        Grid.SetColumn(what, column);
        Grid.SetRow(what, row);
        _grid.Children.Add(what);
    }
}

/// <summary>Lines of any columns over the time of the operation, with one axis, a cursor and the value at it.</summary>
internal sealed class SeriesPlot : Control
{
    private Point? _pointer;
    public string Title { get; set; } = "";
    public string Unit { get; set; } = "";
    public bool FromZero { get; set; } = true;
    public IReadOnlyList<(string Name, string Color, IReadOnlyList<double> T, IReadOnlyList<double> Values)> Lines { get; set; } = [];
    public double End { get; set; } = 1;
    public double Head { get; set; }
    public event Action<double>? Seek;
    private Rect Plot => new(46, 28, Math.Max(0, Bounds.Width - 56), Math.Max(0, Bounds.Height - 48));

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _pointer = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _pointer = null; InvalidateVisual(); }
    protected override void OnPointerPressed(PointerPressedEventArgs e) { base.OnPointerPressed(e); if (Plot.Width > 10) Seek?.Invoke(Math.Clamp((e.GetPosition(this).X - Plot.X) / Plot.Width, 0, 1) * End); }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(PlotInk.Surface, new Rect(Bounds.Size));
        context.DrawText(PlotInk.Text($"{Title} ({Unit})", 12, PlotInk.Ink, strong: true), new Point(8, 5));
        var plot = Plot;
        if (plot.Width < 40 || plot.Height < 20) return;
        double low = double.MaxValue, high = double.MinValue;
        foreach (var l in Lines) foreach (double v in l.Values) if (!double.IsNaN(v)) (low, high) = (Math.Min(low, v), Math.Max(high, v));
        if (low > high) { context.DrawText(PlotInk.Text(PageKit.Tr("chart.noData"), 11, PlotInk.Muted), new Point(plot.X, plot.Y + 6)); return; }
        if (FromZero) low = Math.Min(0, low);
        high += Math.Max((high - low) * 0.08, 0.01);
        double Tx(double t) => plot.X + Math.Clamp(t / End, 0, 1) * plot.Width;
        double Ty(double v) => plot.Bottom - (v - low) / (high - low) * plot.Height;
        double step = PlotInk.Nice((high - low) / Math.Max(2, plot.Height / 26));
        for (double v = Math.Ceiling(low / step) * step; v <= high + 1e-9; v += step)
        {
            double y = Math.Round(Ty(v)) + 0.5;
            context.DrawLine(PlotInk.Grid, new Point(plot.X, y), new Point(plot.Right, y));
            var t = PlotInk.Text((Math.Abs(v) < step / 2 ? 0 : v).ToString(step >= 1 ? "0" : step >= 0.1 ? "0.0" : "0.00", CultureInfo.InvariantCulture), 10, PlotInk.Muted);
            context.DrawText(t, new Point(plot.X - 5 - t.Width, y - t.Height / 2));
        }
        double seconds = PlotInk.Nice(End / 60 / Math.Max(2, plot.Width / 60)) * 60;
        for (double t = 0; t <= End + 1e-9; t += seconds)
        {
            var label = PlotInk.Text((t / 60).ToString(seconds >= 60 ? "0" : "0.0", CultureInfo.InvariantCulture) + (t == 0 ? " min" : ""), 10, PlotInk.Muted);
            context.DrawText(label, new Point(Math.Clamp(Tx(t) - (t == 0 ? 0 : label.Width / 2), plot.X, plot.Right - label.Width), plot.Bottom + 3));
        }
        double read = _pointer is { } r && plot.Inflate(new Thickness(0, 24)).Contains(r) ? Math.Clamp((r.X - plot.X) / plot.Width, 0, 1) * End : Head;
        double x = Bounds.Width - 10;
        for (int n = Lines.Count - 1; n >= 0; n--)
        {
            var l = Lines[n];
            int at = At(l.T, read);
            double v = at < 0 || at >= l.Values.Count ? double.NaN : l.Values[at];
            var t = PlotInk.Text((Lines.Count > 1 ? l.Name + " " : "") + (double.IsNaN(v) ? "—" : v.ToString(Math.Abs(v) >= 100 ? "0" : Math.Abs(v) >= 10 ? "0.0" : "0.00", CultureInfo.InvariantCulture)), 11, PlotInk.Ink);
            x -= t.Width;
            context.DrawText(t, new Point(x, 6));
            context.DrawEllipse(PlotInk.Of(l.Color), null, new Point(x - 7, 13), 3.5, 3.5);
            x -= 22;
            var shape = new StreamGeometry();
            using (var g = shape.Open())
            {
                bool open = false;
                double lastX = double.NegativeInfinity;
                for (int i = 0; i < l.Values.Count && i < l.T.Count; i++)
                {
                    if (double.IsNaN(l.Values[i])) { if (open) g.EndFigure(false); open = false; continue; }
                    double px = Tx(l.T[i]);
                    if (open && px - lastX < 0.7 && i < l.Values.Count - 1) continue;
                    var p = new Point(px, Ty(l.Values[i]));
                    if (!open) { g.BeginFigure(p, false); open = true; } else g.LineTo(p);
                    lastX = px;
                }
                if (open) g.EndFigure(false);
            }
            context.DrawGeometry(null, new Pen(PlotInk.Of(l.Color), 2, lineJoin: PenLineJoin.Round), shape);
        }
        context.DrawLine(PlotInk.Head, new Point(Tx(Head), plot.Y), new Point(Tx(Head), plot.Bottom));
        if (_pointer is { } q && plot.Contains(q)) context.DrawLine(PlotInk.Faint, new Point(q.X, plot.Y), new Point(q.X, plot.Bottom));
    }

    private static int At(IReadOnlyList<double> t, double time)
    {
        int low = 0, high = t.Count;
        while (low < high) { int mid = (low + high) / 2; if (t[mid] <= time) low = mid + 1; else high = mid; }
        return low - 1;
    }
}

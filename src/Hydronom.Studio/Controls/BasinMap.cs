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

[Flags]
public enum MapLayers { None = 0, Truth = 1, Known = 2, Tracks = 4, Plans = 8, Names = 16, Calls = 32, Ways = 64, Uncertainty = 128, All = 255 }

/// <summary>
/// The basin from above. It can show the world as it is, or only what one node knows: then people, broken bridges and blocked roads that this node never heard of are
/// missing, as they are for the node itself. The wheel zooms and a drag moves the map.
/// </summary>
public sealed class BasinMap : Control
{
    private WriteableBitmap? _ground;
    private (FleetSceneV1? Scene, double Rise) _shaded;
    private Point _centre;
    private double _half;
    private Point? _from;
    private Point? _pointer;
    private FleetSceneV1? _fitted;
    private readonly List<(Point At, double R, string Tip)> _tips = [];

    public FleetViewModel? Fleet { get; set; }
    public MapLayers Layers { get; set; } = MapLayers.All;
    /// <summary>GROUND or a vehicle: only its knowledge is drawn. Null draws what the station knows beside the truth.</summary>
    public string? Knower { get; set; }
    /// <summary>A small map has no pointer and fewer names.</summary>
    public bool Small { get; set; }
    public string? Chosen { get; set; }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Small) return;
        var p = e.GetPosition(this);
        double k = Scale, x = _centre.X + (p.X - Bounds.Width / 2) / k, y = _centre.Y - (p.Y - Bounds.Height / 2) / k;
        _half = Math.Clamp(_half * Math.Pow(0.85, e.Delta.Y), 40, 900);
        k = Scale;
        _centre = new(x - (p.X - Bounds.Width / 2) / k, y + (p.Y - Bounds.Height / 2) / k);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Small) return;
        if (e.ClickCount == 2) { _fitted = null; InvalidateVisual(); return; }
        _from = e.GetPosition(this);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Small) return;
        _pointer = e.GetPosition(this);
        if (_from is { } f) { var d = _pointer.Value - f; _centre = new(_centre.X - d.X / Scale, _centre.Y + d.Y / Scale); _from = _pointer; }
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _from = null; e.Pointer.Capture(null); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _pointer = null; InvalidateVisual(); }

    private double Scale => Math.Max(1, Math.Min(Bounds.Width, Bounds.Height)) / (2 * _half);

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(PlotInk.Surface, new Rect(Bounds.Size));
        if (Fleet is not { Scene: { Basin: { } basin } s, History: { } h } fleet || Bounds.Width < 30 || Bounds.Height < 30) return;
        var text = Localizer.Instance;
        var frame = fleet.Frame;
        if (!ReferenceEquals(_fitted, s)) (_fitted, _centre, _half) = (s, new(-10, 0), s.AreaHalfM * 0.9);
        double rise = frame?.Basin?.RiseM ?? 0;
        if (!ReferenceEquals(_shaded.Scene, s) || Math.Abs(_shaded.Rise - rise) > 0.1) { _ground?.Dispose(); _ground = Shade(s, basin, rise); _shaded = (s, rise); }
        double k = Scale, size = Math.Min(Bounds.Width, Bounds.Height);
        Point At(double x, double y) => new(Bounds.Width / 2 + (x - _centre.X) * k, Bounds.Height / 2 - (y - _centre.Y) * k);
        bool truth = Layers.HasFlag(MapLayers.Truth) && Knower is null, known = Layers.HasFlag(MapLayers.Known);
        _tips.Clear();
        using var clip = context.PushClip(new Rect(Bounds.Size));
        var (a, b) = (At(s.GridMinX - s.GridStepM / 2, s.GridMinY + (s.GridRows - 0.5) * s.GridStepM), At(s.GridMinX + (s.GridColumns - 0.5) * s.GridStepM, s.GridMinY - s.GridStepM / 2));
        context.DrawImage(_ground!, new Rect(0, 0, s.GridColumns, s.GridRows), new Rect(a, b));

        foreach (var road in basin.Roads)
        {
            var line = new StreamGeometry();
            using (var g = line.Open()) { g.BeginFigure(At(road.Line[0][0], road.Line[0][1]), false); for (int i = 1; i < road.Line.Length; i++) g.LineTo(At(road.Line[i][0], road.Line[i][1])); g.EndFigure(false); }
            context.DrawGeometry(null, new Pen(PlotInk.Of(road.Kind == "asphalt" ? "#8A8F96" : "#7A6A50"), Math.Max(1, road.WidthM * k * 0.8), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), line);
        }
        foreach (var house in basin.Buildings) context.DrawRectangle(PlotInk.Of("#A79A88"), null, new Rect(At(house.X, house.Y) - new Point(Math.Max(1, house.RadiusM * k * 0.7), Math.Max(1, house.RadiusM * k * 0.7)), new Size(Math.Max(2, house.RadiusM * k * 1.4), Math.Max(2, house.RadiusM * k * 1.4))));

        // What is said to be closed: the truth, or the word that this node has.
        IReadOnlyList<FleetKnownWayV1> ways = frame is null ? [] : Knower is { } who && who != "GROUND" ? FleetInsight.KnowledgeAt(h, who, frame.T)?.Detail.Ways ?? [] : FleetInsight.WaysAt(h, frame.T);
        foreach (var bridge in basin.Bridges)
        {
            bool down = truth ? frame?.Basin?.BridgesDown.Contains(bridge.Id) == true : ways.Any(w => w.Kind == "bridge-down" && Math.Sqrt(Math.Pow(w.X - bridge.X, 2) + Math.Pow(w.Y - bridge.Y, 2)) < bridge.HalfLengthM + 20);
            var (p, q) = (At(bridge.X - bridge.AlongX * bridge.HalfLengthM, bridge.Y - bridge.AlongY * bridge.HalfLengthM), At(bridge.X + bridge.AlongX * bridge.HalfLengthM, bridge.Y + bridge.AlongY * bridge.HalfLengthM));
            context.DrawLine(new Pen(PlotInk.Of(down ? "#E5605B" : "#D8DEE6"), Math.Max(2.5, 2 * bridge.HalfWidthM * k), down ? new DashStyle([0.8, 0.8], 0) : null), p, q);
            if (down) Cross(context, At(bridge.X, bridge.Y), 6, PlotInk.Critical);
            Tip(At(bridge.X, bridge.Y), 10, bridge.Name + (down ? " · " + text["fleet.way.bridge-down"] : ""));
        }
        if (truth && frame?.Basin is { } real)
            foreach (var solid in s.Solids.Where(x => real.Slides.Any(id => x.Id.StartsWith(id, StringComparison.Ordinal))))
                context.DrawEllipse(PlotInk.Of("#6E4B32"), new Pen(PlotInk.Warning, 1), At(solid.X, solid.Y), Math.Max(2, solid.RadiusM * k), Math.Max(2, solid.RadiusM * k));
        if (Layers.HasFlag(MapLayers.Ways) && !Small)
            foreach (var w in ways.Where(w => w.Kind is not "bridge-down"))
            {
                var p = At(w.X, w.Y);
                bool open = w.Kind == "clear";
                context.DrawEllipse(null, new Pen(open ? PlotInk.Of("#3FB37F") : PlotInk.Warning, 1.4), p, Math.Max(3, w.RadiusM * k), Math.Max(3, w.RadiusM * k));
                if (!open) Cross(context, p, 3, PlotInk.Warning);
                Tip(p, 8, $"{text.Find("fleet.way." + w.Kind) ?? w.Kind} · {text.Find("fleet.medium." + w.For) ?? w.For} · {ReliefText.Place(w.SeenBy, s, text)}");
            }

        if (Layers.HasFlag(MapLayers.Tracks))
            for (int v = 0; v < h.Tracks.Count; v++)
            {
                var t = h.Tracks[v];
                // Nobody has the whole way of another vehicle.
                if (Knower is { } own && own != "GROUND" && t.Id != own) continue;
                var line = new StreamGeometry();
                using (var g = line.Open())
                {
                    bool open = false;
                    Point last = default;
                    for (int i = 0; i <= fleet.Index && i < t.X.Count; i++)
                    {
                        if (double.IsNaN(t.X[i])) continue;
                        var p = At(t.X[i], t.Y[i]);
                        if (!open) { g.BeginFigure(p, false); open = true; last = p; }
                        else if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) > 1.5) { g.LineTo(p); last = p; }
                    }
                    if (open) g.EndFigure(false);
                }
                context.DrawGeometry(null, new Pen(PlotInk.Of(FleetSceneBuilder.ColorOf(v)), Small ? 1.2 : 1.6, lineJoin: PenLineJoin.Round), line);
            }

        var taken = new List<Rect>();
        if (frame is not null)
        {
            if (truth && frame.Basin is { } there)
                foreach (var person in there.People)
                {
                    var p = At(person.X, person.Y);
                    Diamond(context, p, Small ? 4 : 6, person.SuppliedS is not null ? PlotInk.Of("#3FB37F") : PlotInk.Of(PageKit.Core));
                    string name = ReliefText.Place(person.Id, s, text);
                    Tip(p, 10, name + (person.SuppliedS is { } at ? $" · {text["fleet.status.Served"]} {FleetViewModel.Clock(at)}" : ""));
                    if (!Small && Layers.HasFlag(MapLayers.Names)) Label(context, taken, name, p, 11, PlotInk.Of("#F7C48F"));
                }
            if (known)
                foreach (var (id, x, y, std, served) in Known(frame, h))
                {
                    var p = At(x, y);
                    var ink = served ? PlotInk.Of("#3FB37F") : PlotInk.Ink;
                    context.DrawEllipse(null, new Pen(ink, 1.6), p, Small ? 5 : 8, Small ? 5 : 8);
                    if (Layers.HasFlag(MapLayers.Uncertainty) && std * k > 9) context.DrawEllipse(null, new Pen(ink, 1, DashStyle.Dash), p, std * k, std * k);
                    Tip(p, 12, $"{ReliefText.Place(id, s, text)} · ±{std:F0} m");
                    if (!truth && !Small) Label(context, taken, ReliefText.Place(id, s, text), p, 11, PlotInk.Ink);
                }
            if (Layers.HasFlag(MapLayers.Calls))
                foreach (var call in (frame.Supports ?? []).Where(c => FleetInsight.IsOpen(c.State) && c.Helper is not null && c.Kind is not ("sweep" or "return")))
                    if (Array.Find(frame.Vehicles, v => v.Id == call.Helper) is { } helper)
                        context.DrawLine(new Pen(PlotInk.Of(PageKit.Core), call.Id == Chosen ? 2.5 : 1.2, new DashStyle([4, 3], 0)), At(helper.Position.X, helper.Position.Y), At(call.X, call.Y));
            foreach (var boat in frame.Boats) { Arrow(context, At(boat.X, boat.Y), boat.YawDeg, Small ? 3 : 5, PlotInk.Of("#B98F62")); Tip(At(boat.X, boat.Y), 7, text["fleet.map.drift"]); }
            for (int v = 0; v < frame.Vehicles.Length; v++)
            {
                var q = frame.Vehicles[v];
                int n = Array.FindIndex(s.Vehicles, x => x.Id == q.Id);
                string color = FleetSceneBuilder.ColorOf(n);
                // A node knows of another what it was told. Without a fresh word its place is not drawn as if it were known.
                if (Knower is { } only && only != q.Id && only != "GROUND" && frame.Vehicles.FirstOrDefault(x => x.Id == only)?.Detail is { Peers: { } peers, PeersHeardS: { } heard } && (Array.IndexOf(peers, q.Id) is var at0 && (at0 < 0 || frame.T - heard[at0] > 60))) continue;
                var p = At(q.Position.X, q.Position.Y);
                if (Layers.HasFlag(MapLayers.Plans))
                {
                    var route = q.Detail?.Route is { Length: > 0 } r ? r : q.Detail?.Target is { } target ? [target] : [];
                    var from = p;
                    foreach (var stop in route) { var to = At(stop.X, stop.Y); context.DrawLine(new Pen(PlotInk.Of(color), 1.2, DashStyle.Dash), from, to); from = to; }
                }
                Arrow(context, p, q.YawDeg, Small ? 7 : 11, PlotInk.Of(color));
                Tip(p, 12, $"{s.Vehicles[n].Name} · {(q.Detail is { } d ? text.Find("fleet.activity." + d.Activity) ?? d.Activity : "—")}");
                if (!Small) Label(context, taken, s.Vehicles[n].Name, p, 12.5, PlotInk.Ink, strong: true);
            }
        }
        if (Layers.HasFlag(MapLayers.Names))
            foreach (var place in basin.Places)
                if (!Small || place.Id is "umut-istasyonu" or "darbogaz" || Array.Exists(s.Zones, z => z.Id == place.Id)) Label(context, taken, place.Name, At(place.X, place.Y), Small ? 9.5 : 11.5, PlotInk.Of("#C9D3DE"), dot: true);

        double bar = PlotInk.Nice(size / k / 6);
        if (bar * k > size / 3) bar /= 2;
        var foot = new Point(12, Bounds.Height - 12);
        context.DrawLine(new Pen(PlotInk.Ink, 2), foot, foot + new Point(bar * k, 0));
        context.DrawText(PlotInk.Text($"{bar:0} m", 10, PlotInk.Ink), foot + new Point(4, -15));
        if (_pointer is { } cursor && _tips.Where(t => Distance(t.At, cursor) < t.R).OrderBy(t => Distance(t.At, cursor)).Select(t => t.Tip).FirstOrDefault() is { } tip)
        {
            var words = PlotInk.Text(tip, 12, PlotInk.Ink);
            var box = new Rect(Math.Clamp(cursor.X + 14, 0, Math.Max(0, Bounds.Width - words.Width - 16)), Math.Clamp(cursor.Y - 30, 0, Bounds.Height), words.Width + 14, words.Height + 8);
            context.DrawRectangle(PlotInk.Of("#1E2630"), new Pen(PlotInk.Of("#3A4754"), 1), box, 4, 4);
            context.DrawText(words, box.Position + new Point(7, 4));
        }

        void Tip(Point at, double r, string words) { if (!Small) _tips.Add((at, r, words)); }
    }

    private static double Distance(Point a, Point b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    private IEnumerable<(string Id, double X, double Y, double Std, bool Served)> Known(FleetFrameV1 frame, FleetHistory h) => Knower is { } who && who != "GROUND"
        ? (FleetInsight.KnowledgeAt(h, who, frame.T)?.Detail.People ?? []).Select(p => (p.Id, p.X, p.Y, p.StdM, p.Supplied))
        : (frame.Candidates ?? []).Where(c => c.Status is not "NothingThere").Select(c => (c.Id, c.X, c.Y, c.StdM, c.Status == "Served"));

    /// <summary>A name beside its place, where no other name is. Without room it is left out; the tip still tells it.</summary>
    private void Label(DrawingContext context, List<Rect> taken, string name, Point at, double size, IBrush ink, bool strong = false, bool dot = false)
    {
        if (at.X < -40 || at.Y < -20 || at.X > Bounds.Width + 40 || at.Y > Bounds.Height + 20) return;
        var words = PlotInk.Text(name, size, ink, strong);
        foreach (var off in (Point[])[new(10, -words.Height / 2), new(-10 - words.Width, -words.Height / 2), new(-words.Width / 2, -words.Height - 9), new(-words.Width / 2, 9)])
        {
            var box = new Rect(at + off, new Size(words.Width, words.Height));
            if (box.X < 2 || box.Right > Bounds.Width - 2 || box.Y < 2 || box.Bottom > Bounds.Height - 18 || taken.Exists(t => t.Intersects(box.Inflate(2)))) continue;
            taken.Add(box);
            context.DrawRectangle(PlotInk.Of("#A0141A21"), null, box.Inflate(new Thickness(3, 0)), 3, 3);
            context.DrawText(words, box.Position);
            if (dot) context.DrawEllipse(ink, null, at, 2, 2);
            return;
        }
    }

    private static void Cross(DrawingContext context, Point p, double r, IBrush ink)
    {
        var pen = new Pen(ink, 2);
        context.DrawLine(pen, p - new Point(r, r), p + new Point(r, r));
        context.DrawLine(pen, p + new Point(-r, r), p + new Point(r, -r));
    }

    private static void Diamond(DrawingContext context, Point p, double r, IBrush fill)
    {
        var g = new StreamGeometry();
        using (var x = g.Open()) { x.BeginFigure(p + new Point(0, -r), true); x.LineTo(p + new Point(r, 0)); x.LineTo(p + new Point(0, r)); x.LineTo(p + new Point(-r, 0)); x.EndFigure(true); }
        context.DrawGeometry(fill, new Pen(PlotInk.Surface, 1.2), g);
    }

    private static void Arrow(DrawingContext context, Point at, double yaw, double size, IBrush fill)
    {
        var (s, c) = Math.SinCos(yaw * Math.PI / 180);
        Point P(double forward, double left) => at + new Point(c * forward - s * left, -(s * forward + c * left)) * size;
        var g = new StreamGeometry();
        using (var x = g.Open()) { x.BeginFigure(P(1, 0), true); x.LineTo(P(-0.7, 0.6)); x.LineTo(P(-0.35, 0)); x.LineTo(P(-0.7, -0.6)); x.EndFigure(true); }
        context.DrawGeometry(fill, new Pen(PlotInk.Of("#0F1419"), 1.2), g);
    }

    /// <summary>Land by its cover and slope, water by its depth. What lies below the risen river is drawn as flooded.</summary>
    private static WriteableBitmap Shade(FleetSceneV1 s, FleetSceneBasinV1 basin, double rise)
    {
        (double R, double G, double B)[] cover = [(38, 84, 112), (70, 88, 58), (96, 92, 58), (44, 66, 48), (98, 96, 92), (88, 90, 94), (92, 80, 62), (96, 88, 80), (118, 108, 84)];
        var bitmap = new WriteableBitmap(new PixelSize(s.GridColumns, s.GridRows), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
        var pixels = new byte[s.GridColumns * s.GridRows * 4];
        float Z(int i, int j) => s.GroundZ[Math.Clamp(j, 0, s.GridRows - 1) * s.GridColumns + Math.Clamp(i, 0, s.GridColumns - 1)];
        double coverMin = -basin.CoverColumns * basin.CoverStepM / 2;
        for (int j = 0; j < s.GridRows; j++)
            for (int i = 0; i < s.GridColumns; i++)
            {
                double z = Z(i, j) - rise;
                (double R, double G, double B) c;
                if (z < 0)
                {
                    double t = Math.Clamp(-z / 9, 0, 1);
                    c = Z(i, j) > 0 ? (74, 104, 112) : (46 - 24 * t, 98 - 52 * t, 130 - 62 * t);
                }
                else
                {
                    int ci = Math.Clamp((int)((s.GridMinX + i * s.GridStepM - coverMin) / basin.CoverStepM), 0, basin.CoverColumns - 1), cj = Math.Clamp((int)((s.GridMinY + j * s.GridStepM - coverMin) / basin.CoverStepM), 0, basin.CoverColumns - 1);
                    c = cover[Math.Min(basin.Cover[cj * basin.CoverColumns + ci], (byte)(cover.Length - 1))];
                    // Light from the north-west.
                    double dx = (Z(i + 1, j) - Z(i - 1, j)) / (2 * s.GridStepM), dy = (Z(i, j + 1) - Z(i, j - 1)) / (2 * s.GridStepM), light = Math.Clamp(1 + 0.9 * (dx - dy) / Math.Sqrt(1 + dx * dx + dy * dy), 0.5, 1.6);
                    c = (c.R * light, c.G * light, c.B * light);
                }
                int at = ((s.GridRows - 1 - j) * s.GridColumns + i) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)Math.Clamp(c.R, 0, 255), (byte)Math.Clamp(c.G, 0, 255), (byte)Math.Clamp(c.B, 0, 255), 255);
            }
        using var target = bitmap.Lock();
        for (int y = 0; y < s.GridRows; y++) Marshal.Copy(pixels, y * s.GridColumns * 4, target.Address + y * target.RowBytes, s.GridColumns * 4);
        return bitmap;
    }
}

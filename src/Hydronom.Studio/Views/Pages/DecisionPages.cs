using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;
using static Hydronom.Studio.Controls.PageKit;

namespace Hydronom.Studio.Views.Pages;

/// <summary>Why a vehicle does what it does: the chain from the sensors to the motion, and the offers that were compared.</summary>
internal sealed class DecisionPage : FleetPage
{
    private readonly InsightTable _chain = new("150,3*,Auto"), _calls = new("Auto,Auto,Auto,Auto,Auto,*"), _offers = new("Auto,Auto,Auto,Auto,Auto,Auto,*"), _ways = new("Auto,Auto,Auto,Auto,*");
    private readonly TextBlock _title = Text("", 12, PlotInk.Muted, wrap: true);
    private string _who = "";
    private string? _call;
    private IReadOnlyList<(string Asker, FleetSupportV1 Call)> _rows = [];
    private int _shown = -1;

    public DecisionPage() => _calls.Chosen += i => { if (i < _rows.Count) { _call = _rows[i].Call.Id; _shown = -1; if (Fleet is { Scene: { } s, History: { } h, Frame: { } f }) Show(s, h, f); } };

    /// <summary>A vehicle, a request, or both with a slash between them.</summary>
    public override void Choose(string what)
    {
        foreach (string part in what.Split('/')) if (Fleet.Scene?.Vehicles.Any(v => v.Id == part) == true) _who = part; else _call = part;
        Content = Build();
    }

    protected override Control Build()
    {
        _shown = -1;
        if (Fleet.Scene is { } s && !s.Vehicles.Any(v => v.Id == _who)) _who = s.Vehicles.FirstOrDefault()?.Id ?? "";
        foreach (Control c in new Control[] { _chain, _calls, _offers, _ways, _title }) (c.Parent as Panel)?.Children.Remove(c);
        var chain = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 6, Children = { Choice(Nodes(false), _who, v => { _who = v; _shown = -1; }), _chain } };
        Grid.SetRow(_chain, 1);
        var offers = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 4, Children = { _title, _offers } };
        Grid.SetRow(_offers, 1);
        _offers.Empty = "fleet.decision.noOffers";
        _ways.Empty = "fleet.decision.noOptions";
        return Lay("*,*", "3*,2*,140", (Card(Tr("fleet.decision.chain"), chain, Tr("fleet.decision.chainNote")), 0, 0, 2, 1), (Card(Tr("fleet.decision.calls"), new Panel { Children = { _calls } }, Tr("fleet.decision.pick")), 0, 1, 1, 1),
            (Card(Tr("fleet.decision.offers"), offers), 1, 1, 1, 1), (Card(Tr("fleet.decision.energy"), new Panel { Children = { _ways } }, Tr("fleet.decision.energyNote")), 0, 2, 2, 1));
    }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame)
    {
        if (_shown == Fleet.Index) return;
        _shown = Fleet.Index;
        var v = Array.Find(frame.Vehicles, x => x.Id == _who);
        var known = FleetInsight.KnowledgeAt(history, _who, frame.T);
        var trace = Fleet.Recording?.TraceAt(_who, frame.T) ?? history.Tracks.FirstOrDefault(t => t.Id == _who)?.LastTrace;
        _chain.Show([Tr("fleet.decision.layer"), Tr("fleet.decision.value"), Tr("fleet.col.time")],
            [.. FleetInsight.Chain(trace?.Trace, v?.Detail, known?.Detail, T).Select(l => new InsightCell[] { Tr("fleet.chain." + l.Key), l.Value is { } value ? Cell(value) : Cell(Tr("fleet.chain.missing"), InsightTone.Absent), l.Time is { } at ? Cell(at) : Cell("—", InsightTone.Absent) })]);
        _rows = [.. FleetInsight.Calls(history, frame).Where(c => c.Call.Kind != "return" || FleetInsight.IsOpen(c.Call.State)).Take(40)];
        _calls.Show([Tr("fleet.thread.about"), Tr("fleet.decision.asker"), Tr("fleet.decision.urgency"), Tr("fleet.col.state"), Tr("fleet.decision.helper"), Tr("fleet.decision.reason")],
            [.. _rows.Select(c => new InsightCell[] { CallOf(c.Call.Id), NameOf(c.Asker), N(c.Call.Urgency), Cell(ReliefText.State(c.Call.State, T), ToneOf(c.Call.State)), c.Call.Helper is { } h ? Cell(NameOf(h)) : Cell("—", InsightTone.Absent), Cell(ReliefText.Reason(c.Call.Reason, scene, T)) })], Array.FindIndex([.. _rows], c => c.Call.Id == _call));
        var shown = _rows.FirstOrDefault(c => c.Call.Id == _call).Call ?? _rows.FirstOrDefault(c => c.Call.Offers.Length > 0).Call;
        _title.Text = shown is null ? "" : $"{CallOf(shown.Id)} · {ReliefText.State(shown.State, T)}";
        _offers.Show([Tr("fleet.decision.helper"), Tr("fleet.decision.arrives"), "Wh", Tr("fleet.decision.after"), Tr("fleet.decision.sure"), Tr("fleet.decision.cost"), Tr("fleet.decision.reason")],
            shown is null ? [] : [.. FleetInsight.Offers(shown).Select(o => new InsightCell[] { Cell(NameOf(o.Helper), o.Chosen ? InsightTone.Good : InsightTone.Plain), o.Possible ? Clock(o.ArrivesInS) : "—", o.Possible ? N(o.EnergyWh) : "—", o.Possible ? N(o.ReserveAfterWh) + " Wh" : "—", o.Possible ? (100 * o.Confidence).ToString("0") + " %" : "—", o.Cost is { } cost ? N(cost, "0") : "—",
                o.Possible ? Cell(Tr(o.Chosen ? "fleet.decision.chosen" : "fleet.decision.possible")) : Cell(ReliefText.Reason(o.Reason, scene, T), InsightTone.Warn) })]);
        var options = known?.Detail.Docking?.Options ?? scene.Vehicles.Select(x => FleetInsight.KnowledgeAt(history, x.Id, frame.T)?.Detail.Docking?.Options).FirstOrDefault(o => o is { Length: > 0 });
        _ways.Show([Tr("fleet.decision.option"), Tr("fleet.decision.ready"), Tr("fleet.decision.costs"), Tr("fleet.decision.gains"), Tr("fleet.decision.reason")],
            [.. (options ?? []).Select(o => new InsightCell[] { Cell(Tr("fleet.option." + o.Kind), o.Possible ? InsightTone.Good : InsightTone.Plain), o.ReadyInS is { } s ? Clock(s) : "—", N(o.EnergyWh) + " Wh", N(o.GainWh) + " Wh", o.Possible ? Cell(Tr("fleet.decision.possible")) : Cell(ReliefText.Reason(o.Reason, scene, T), InsightTone.Warn) })]);
    }
}

/// <summary>Who did what from when to when. A click goes to that moment.</summary>
internal sealed class TimelinePage : FleetPage
{
    private readonly MissionGantt _gantt = new();
    private readonly InsightTable _turns = new("Auto,Auto,3*");
    private int _shown = -1;

    public TimelinePage() => _gantt.Seek += t => Fleet.Seek(t);

    protected override Control Build()
    {
        _shown = -1;
        foreach (Control c in new Control[] { _gantt, _turns }) (c.Parent as Panel)?.Children.Remove(c);
        return Lay("*", "3*,2*", (Card(Tr("fleet.timeline.title"), new Panel { Children = { _gantt } }, Tr("fleet.timeline.note")), 0, 0, 1, 1), (Card(Tr("fleet.timeline.turns"), new Panel { Children = { _turns } }), 0, 1, 1, 1));
    }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame)
    {
        _gantt.Fleet = Fleet;
        _gantt.InvalidateVisual();
        if (_shown == Fleet.Index) return;
        _shown = Fleet.Index;
        string[] big = ["located", "supplied", "case-closed", "recall", "phase", "outcome"];
        var turns = history.Events.TakeWhile(e => e.T <= frame.T).Where(e => big.Contains(e.Kind) || e is { Source: "world", Kind: "event" } || e.Kind is "Collision" or "Grounding" or "NearMiss" || e.Kind == "deck").Reverse().Take(60).ToArray();
        _turns.Show([Tr("fleet.col.time"), Tr("fleet.col.kind"), Tr("fleet.col.what")],
            [.. turns.Select(e => new InsightCell[] { Clock(e.T), T.Find("fleet.source." + e.Source) ?? NameOf(e.Source), Cell(ReliefText.Event(e, scene, T) ?? FleetEventText.Of(e.Text, scene, T), e.Kind is "Collision" or "Grounding" ? InsightTone.Bad : e.Kind is "supplied" ? InsightTone.Good : e.Source == "world" && e.Kind == "event" ? InsightTone.Warn : InsightTone.Plain) })]);
    }
}

internal sealed class MissionGantt : Control
{
    private Point? _pointer;
    public FleetViewModel? Fleet { get; set; }
    public event Action<double>? Seek;
    private const double Left = 104;
    private double End => Math.Max(1, Fleet?.History?.EndSeconds ?? 1);
    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _pointer = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _pointer = null; InvalidateVisual(); }
    protected override void OnPointerPressed(PointerPressedEventArgs e) { base.OnPointerPressed(e); double x = e.GetPosition(this).X; if (x >= Left) Seek?.Invoke((x - Left) / Math.Max(1, Bounds.Width - Left - 8) * End); }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Fleet is not { Scene: { } s, History: { } h } f) return;
        var text = Hydronom.Studio.Client.Localization.Localizer.Instance;
        double width = Bounds.Width - Left - 8, rows = h.Tracks.Count + 2.4, row = Math.Min(76, (Bounds.Height - 22) / rows), bottom = Bounds.Height - 18;
        if (width < 60 || row < 12) return;
        double X(double t) => Left + Math.Clamp(t / End, 0, 1) * width;
        double step = PlotInk.Nice(End / 60 / Math.Max(2, width / 70)) * 60;
        for (double t = 0; t <= End; t += step)
        {
            context.DrawLine(PlotInk.Grid, new Point(X(t), 0), new Point(X(t), bottom));
            context.DrawText(PlotInk.Text($"{t / 60:0} min", 10, PlotInk.Muted), new Point(X(t) + 2, bottom + 2));
        }
        string? tip = null;
        void Box(double a, double b, double y, double height, IBrush fill, string words, string long_)
        {
            var r = new Rect(X(a), y, Math.Max(1.5, X(b) - X(a) - 1), height);
            context.DrawRectangle(fill, null, r, 3, 3);
            if (r.Width > 34) using (context.PushClip(r.Deflate(new Thickness(4, 0)))) { var t = PlotInk.Text(words, 11, PlotInk.Ink); context.DrawText(t, new Point(r.X + 5, y + height / 2 - t.Height / 2)); }
            if (_pointer is { } p && r.Inflate(1).Contains(p)) tip = long_;
        }
        for (int i = 0; i < h.Tracks.Count; i++)
        {
            var track = h.Tracks[i];
            double y = i * row + 2, height = row - 6;
            string color = FleetSceneBuilder.ColorOf(i);
            var name = PlotInk.Text(s.Vehicles[i].Name, 12.5, PlotInk.Ink, strong: true);
            context.DrawEllipse(PlotInk.Of(color), null, new Point(7, y + height / 2), 4.5, 4.5);
            context.DrawText(name, new Point(17, y + height / 2 - name.Height / 2));
            // Each work is one box; the steps inside it are finer lines.
            for (int k = 0; k < track.Spans.Count;)
            {
                int to = k;
                while (to + 1 < track.Spans.Count && track.Spans[to + 1].Task == track.Spans[k].Task) to++;
                var (from, until) = (track.Spans[k].From, track.Spans[to].To);
                bool idle = track.Spans[k].Task is null;
                string words = idle ? text["fleet.noTask"] : FleetViewModel.TaskName(track.Spans[k].Task!, text, s);
                Box(from, until, y, height, PlotInk.Of(idle ? "#222B35" : Dim(color)), idle ? "" : words, $"{words} · {FleetViewModel.Clock(from)}–{FleetViewModel.Clock(until)}{string.Concat(track.Spans.Skip(k).Take(to - k + 1).Select(q => text.Find("fleet.activity." + q.Activity) ?? q.Activity).Distinct().Take(6).Select(q => " · " + q))}");
                k = to + 1;
            }
        }
        double line = h.Tracks.Count * row + 4;
        var people = PlotInk.Text(text["fleet.timeline.people"], 11.5, PlotInk.Muted);
        context.DrawText(people, new Point(4, line + row * 0.3 - people.Height / 2));
        var world = PlotInk.Text(text["fleet.timeline.world"], 11.5, PlotInk.Muted);
        context.DrawText(world, new Point(4, line + row * 1.3 - world.Height / 2));
        foreach (var e in h.Events)
        {
            if (e.Kind is "located" or "supplied") Mark(e, line + row * 0.3, e.Kind == "supplied" ? PlotInk.Of("#3FB37F") : PlotInk.Of(PageKit.Core));
            else if (e is { Source: "world", Kind: "event" }) Mark(e, line + row * 1.3, PlotInk.Warning);
            else if (e.Kind is "Collision" or "Grounding") Mark(e, line + row * 1.3, PlotInk.Critical);
        }
        void Mark(FleetEventV1 e, double y, IBrush ink)
        {
            var p = new Point(X(e.T), y);
            context.DrawEllipse(ink, new Pen(PlotInk.Surface, 1.5), p, 5, 5);
            if (_pointer is { } q && Math.Abs(q.X - p.X) < 6 && Math.Abs(q.Y - p.Y) < 9) tip = $"{FleetViewModel.Clock(e.T)} · {ReliefText.Event(e, s, text) ?? ReliefText.World(e.Subject, s, text)}";
        }
        context.DrawLine(new Pen(PlotInk.Of(PageKit.Core), 1.6), new Point(X(f.HeadSeconds), 0), new Point(X(f.HeadSeconds), bottom));
        if (tip is null || _pointer is not { } at) return;
        var said = PlotInk.Text(tip, 12, PlotInk.Ink);
        var box = new Rect(Math.Clamp(at.X + 12, 0, Math.Max(0, Bounds.Width - said.Width - 14)), Math.Clamp(at.Y - 30, 0, Bounds.Height), said.Width + 14, said.Height + 8);
        context.DrawRectangle(PlotInk.Of("#1E2630"), new Pen(PlotInk.Of("#3A4754"), 1), box, 4, 4);
        context.DrawText(said, box.Position + new Point(7, 4));
    }

    /// <summary>The colour of the vehicle, dark enough for light words on it.</summary>
    private static string Dim(string hex) { var c = Color.Parse(hex); return Color.FromRgb((byte)(c.R * 0.55), (byte)(c.G * 0.55), (byte)(c.B * 0.55)).ToString(); }
}

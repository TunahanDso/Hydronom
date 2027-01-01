using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;
using static Hydronom.Studio.Controls.PageKit;

namespace Hydronom.Studio.Views.Pages;

/// <summary>Conversations by request: who asked, who answered what, and the packet behind each sentence.</summary>
internal sealed class TalkPage : FleetPage
{
    private readonly InsightTable _threads = new("Auto,2*,Auto,Auto,Auto"), _talks = new("Auto,Auto,Auto,Auto,Auto,3*,Auto");
    private readonly SelectableTextBlock _packet = new() { FontFamily = new("Cascadia Mono,Consolas,monospace"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _life = Text("", 12, wrap: true);
    private IReadOnlyList<TalkThread> _rows = [];
    private IReadOnlyList<FleetTalkRow> _said = [];
    private string? _thread, _message;
    private bool _rescueOnly = true;
    private CancellationTokenSource? _reading;

    public TalkPage()
    {
        _threads.Chosen += i => { if (i < _rows.Count) { _thread = _rows[i].Exchange == _thread ? null : _rows[i].Exchange; Again(); } };
        _talks.Chosen += i => { if (i < _said.Count) _ = OpenAsync(_said[i]); };
    }

    /// <summary>A request by its id.</summary>
    public override void Choose(string what)
    {
        _thread = Fleet.History?.Events.FirstOrDefault(e => e.Talk?.Exchange?.EndsWith("/" + what, StringComparison.Ordinal) == true)?.Talk!.Exchange;
        Again();
        if (_said.FirstOrDefault(t => t.MessageId.Length > 0) is { } last) _ = OpenAsync(last);
    }

    private void Again() { if (Fleet is { Scene: { } s, History: { } h, Frame: { } f }) Show(s, h, f); }

    protected override Control Build()
    {
        foreach (Control c in new Control[] { _threads, _talks, _packet, _life }) (c.Parent as Panel)?.Children.Remove(c);
        var only = new CheckBox { Content = Tr("fleet.thread.only"), IsChecked = _rescueOnly, MinHeight = 24 };
        only.IsCheckedChanged += (_, _) => { _rescueOnly = only.IsChecked == true; Again(); };
        var all = new Button { Content = Tr("fleet.thread.all"), MinHeight = 24 };
        all.Click += (_, _) => { _thread = null; Again(); };
        var talks = new Grid { RowDefinitions = new("Auto,Auto,*"), RowSpacing = 4, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { only, all } }, _life, _talks } };
        Grid.SetRow(_life, 1);
        Grid.SetRow(_talks, 2);
        var packet = new StackPanel { Children = { _packet } };
        return Lay("2*,3*", "3*,2*", (Card(Tr("fleet.thread.title"), new Panel { Children = { _threads } }, Tr("fleet.thread.note")), 0, 0, 1, 2), (Card(Tr("fleet.thread.messages"), talks), 1, 0, 1, 1), (Card(Tr("fleet.packet.title"), Scroll(packet), Tr("fleet.packet.note")), 1, 1, 1, 1));
    }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame)
    {
        int until = 0;
        for (; until < history.Events.Count && history.Events[until].T <= frame.T; until++) { }
        _rows = [.. FleetInsight.Threads(history.Events, until).Take(150)];
        _threads.Show([Tr("fleet.col.time"), Tr("fleet.thread.about"), Tr("fleet.thread.count"), Tr("fleet.thread.lost"), Tr("fleet.col.state")],
            [.. _rows.Select(r => new InsightCell[] { Clock(r.From), CallOf(r.Id), r.Messages.ToString(), r.Lost > 0 ? Cell(r.Lost.ToString(), InsightTone.Warn) : "0", Cell(ReliefText.State(r.State, T), ToneOf(r.State)) })], _thread is null ? -1 : Array.FindIndex([.. _rows], r => r.Exchange == _thread));
        var said = FleetConversationLog.At(history.Events, until, "", "", scene, T, exchange: _thread);
        _said = [.. said.Where(t => _thread is not null || !_rescueOnly || t.IsAid || ReliefText.IsRescue(t.MessageType) && t.MessageType is not ("BasinBulletin" or "DeckBeacon")).Take(140)];
        _life.Text = _thread is null ? "" : string.Join("  →  ", Steps(history, until));
        _talks.Show([Tr("fleet.col.time"), Tr("fleet.talk.from"), Tr("fleet.talk.to"), Tr("fleet.talk.link"), Tr("fleet.talk.type"), Tr("fleet.talk.words"), Tr("fleet.col.state")],
            [.. _said.Select(t => new InsightCell[] { t.Time, t.From, t.To, t.Channel, t.Kind, t.Words, Cell(t.State, t.Tone switch { FleetTalkTone.Good => InsightTone.Good, FleetTalkTone.Bad => InsightTone.Bad, FleetTalkTone.Waiting => InsightTone.Warn, _ => InsightTone.Plain }) })],
            Array.FindIndex([.. _said], t => t.Key == _message), [.. _said.Select(t => (string?)t.Color)]);
    }

    /// <summary>The states that the asker went through with this request, each once in a row.</summary>
    private IEnumerable<string> Steps(FleetHistory history, int until)
    {
        string id = _thread![(_thread!.IndexOf('/') + 1)..], last = "";
        foreach (var e in history.Events.Take(until).Where(e => e.Kind == "support" && e.Subject == id))
        {
            string state = e.Text.Split(' ')[0];
            if (state == last) continue;
            last = state;
            yield return $"{Clock(e.T)} {ReliefText.State(state, T)}";
        }
    }

    private async Task OpenAsync(FleetTalkRow row)
    {
        _message = row.Key;
        _reading?.Cancel();
        var stop = (_reading = new()).Token;
        _packet.Text = Tr("fleet.packet.reading");
        try
        {
            string raw = Fleet.Recording is { MessagesFile: not null } record ? string.Join("\n\n", (await Task.Run(() => record.Packet(row.MessageId, row.SentS, stop), stop)).Select(Pretty)) : "";
            if (!stop.IsCancellationRequested) _packet.Text = row.Tip + "\n\n" + (raw.Length > 0 ? raw : Tr("fleet.packet.none"));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { _packet.Text = row.Tip + "\n\n" + Tr("fleet.packet.failed", e.Message); }
        Again();
    }

    private static readonly JsonSerializerOptions Wide = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static string Pretty(string line) { try { using var d = JsonDocument.Parse(line); return JsonSerializer.Serialize(d.RootElement, Wide); } catch (JsonException) { return line; } }
}

/// <summary>Who hears whom now, over which medium, and how well.</summary>
internal sealed class NetworkPage : FleetPage
{
    private readonly NetworkGraph _graph = new();
    private readonly InsightTable _edges = new("Auto,Auto,Auto,Auto,Auto,Auto,Auto,*"), _heard = new("2*,Auto,Auto,Auto,Auto,Auto");
    private SeriesPlot _loss = null!;
    private int _shown = -1;

    protected override Control Build()
    {
        _shown = -1;
        foreach (Control c in new Control[] { _graph, _edges, _heard }) (c.Parent as Panel)?.Children.Remove(c);
        _loss = new() { Title = Tr("fleet.net.loss"), Unit = "%" };
        _loss.Seek += t => Fleet.Seek(t);
        return Lay("3*,2*", "3*,2*,140", (Card(Tr("fleet.net.title"), new Panel { Children = { _graph } }, Tr("fleet.net.note")), 0, 0, 1, 1), (Card(Tr("fleet.net.heard"), new Panel { Children = { _heard } }, Tr("fleet.net.heardNote")), 1, 0, 1, 1),
            (Card(Tr("fleet.net.links"), new Panel { Children = { _edges } }, Tr("fleet.net.window")), 0, 1, 2, 1), (_loss, 0, 2, 2, 1));
    }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame)
    {
        var w = history.World;
        (_loss.Lines, _loss.End, _loss.Head) = ([("", "#4C9BE8", w.T, Loss(w))], Math.Max(1, history.EndSeconds), Fleet.HeadSeconds);
        _loss.InvalidateVisual();
        if (_shown == Fleet.Index) return;
        _shown = Fleet.Index;
        int until = 0;
        for (; until < history.Events.Count && history.Events[until].T <= frame.T; until++) { }
        var edges = FleetTraffic.Edges(history.Events, until, frame.T);
        _graph.Nodes = [("GROUND", NameOf("GROUND"), "#D8DEE6", true), .. scene.Vehicles.Select((v, i) => (v.Id, v.Name, FleetSceneBuilder.ColorOf(i), Array.Find(frame.Vehicles, x => x.Id == v.Id)?.Online == true))];
        _graph.Edges = edges;
        _graph.InvalidateVisual();
        _edges.Show([Tr("fleet.net.link"), Tr("fleet.talk.link"), Tr("fleet.net.got"), Tr("fleet.thread.lost"), Tr("fleet.net.unreachable"), Tr("fleet.net.share"), Tr("fleet.net.latency"), Tr("fleet.net.last")],
            [.. edges.OrderByDescending(e => e.Delivered).Select(e => new InsightCell[] { $"{NameOf(e.From)} → {NameOf(e.To)}{(e.Relay ? " · " + Tr("fleet.net.relay") : "")}", T.Find("fleet.talk.link." + e.Link) ?? e.Link, e.Delivered.ToString(), e.Lost.ToString(), e.Unreachable.ToString(),
                e.Loss is { } l ? Cell((100 * l).ToString("0") + " %", l > 0.5 ? InsightTone.Bad : l > 0.2 ? InsightTone.Warn : InsightTone.Good) : Cell("—", InsightTone.Absent), e.LatencyMs is { } ms ? N(ms, "0") + " ms" : Cell("—", InsightTone.Absent), e.LastS is { } at ? N(frame.T - at, "0") + " s" : Cell("—", InsightTone.Absent) })]);
        InsightCell Age(double? s) => s is not { } a || a < 0 ? Cell("—", InsightTone.Absent) : Cell(N(a, "0") + " s", a > 60 ? InsightTone.Bad : a > 20 ? InsightTone.Warn : InsightTone.Good);
        _heard.Show([Tr("fleet.net.hears"), NameOf("GROUND"), .. scene.Vehicles.Select(v => v.Name)],
            [.. frame.Vehicles.Select(v => (InsightCell[])[NameOf(v.Id), Age(v.Detail is { GroundHeardS: > 0 } d ? frame.T - d.GroundHeardS : null), .. scene.Vehicles.Select(o => o.Id == v.Id ? new InsightCell("·", InsightTone.Absent) : Age(FleetSceneBuilder.Age(v, o.Id, frame.T)))])], -1, [.. frame.Vehicles.Select(v => (string?)ColorOf(v.Id))]);
    }

    private static double[] Loss(FleetWorldTrack w)
    {
        // The share of each minute before, from the counters of the medium.
        var share = new double[w.T.Count];
        int from = 0;
        for (int i = 0; i < share.Length; i++)
        {
            while (w.T[i] - w.T[from] > 60) from++;
            double lost = w.Lost[i] - w.Lost[from], got = w.Delivered[i] - w.Delivered[from];
            share[i] = lost + got > 0 ? 100 * lost / (lost + got) : double.NaN;
        }
        return share;
    }
}

internal sealed class NetworkGraph : Control
{
    public IReadOnlyList<(string Id, string Name, string Color, bool Online)> Nodes { get; set; } = [];
    public IReadOnlyList<TrafficEdge> Edges { get; set; } = [];

    public override void Render(DrawingContext context)
    {
        if (Nodes.Count == 0 || Bounds.Width < 80 || Bounds.Height < 80) return;
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double rx = Bounds.Width / 2 - 84, ry = Bounds.Height / 2 - 34;
        var at = new Dictionary<string, Point>();
        for (int i = 0; i < Nodes.Count; i++) { double a = -Math.PI / 2 + 2 * Math.PI * i / Nodes.Count; at[Nodes[i].Id] = centre + new Point(rx * Math.Cos(a), ry * Math.Sin(a)); }
        foreach (var e in Edges)
        {
            if (!at.TryGetValue(e.From, out var p) || !at.TryGetValue(e.To, out var q) || p == q) continue;
            var d = q - p;
            double length = Math.Sqrt(d.X * d.X + d.Y * d.Y);
            var side = new Point(-d.Y, d.X) / length * (e.Link == "acoustic" ? 22 : 9) * (e.Relay ? 2.4 : 1);
            var bend = p + d / 2 + side * 2;
            var ink = PlotInk.Of(e.Delivered == 0 ? "#E5605B" : e.Loss > 0.5 ? "#E5605B" : e.Loss > 0.2 ? "#E0A33A" : "#3FB37F");
            var pen = new Pen(ink, 1 + Math.Min(3.5, Math.Sqrt(e.Delivered) / 4), e.Link == "acoustic" ? new DashStyle([2, 2], 0) : e.Relay ? new DashStyle([6, 2], 0) : null, PenLineCap.Round);
            var g = new StreamGeometry();
            using (var x = g.Open()) { x.BeginFigure(p, false); x.QuadraticBezierTo(bend, q); x.EndFigure(false); }
            context.DrawGeometry(null, pen, g);
            // The arrow stands at two thirds of the way, where the two directions are apart.
            Point On(double t) => p * ((1 - t) * (1 - t)) + bend * (2 * t * (1 - t)) + q * (t * t);
            var (tip, back) = (On(0.68), On(0.64));
            var dir = tip - back;
            double n = Math.Max(1e-6, Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y));
            dir /= n;
            var arrow = new StreamGeometry();
            using (var x = arrow.Open()) { x.BeginFigure(tip + dir * 5, true); x.LineTo(tip - dir * 4 + new Point(-dir.Y, dir.X) * 4.5); x.LineTo(tip - dir * 4 - new Point(-dir.Y, dir.X) * 4.5); x.EndFigure(true); }
            context.DrawGeometry(ink, null, arrow);
            if (length > 180 && e.Loss is { } loss) { var t = PlotInk.Text($"{100 * loss:0} %", 10, PlotInk.Ink); var m = On(0.5); context.DrawRectangle(PlotInk.Of("#171D25"), null, new Rect(m - new Point(t.Width / 2 + 2, t.Height / 2), new Size(t.Width + 4, t.Height))); context.DrawText(t, m - new Point(t.Width / 2, t.Height / 2)); }
        }
        foreach (var n in Nodes)
        {
            var name = PlotInk.Text(n.Name, 13, PlotInk.Ink, strong: true);
            var box = new Rect(at[n.Id] - new Point(name.Width / 2 + 20, 14), new Size(name.Width + 34, 28));
            context.DrawRectangle(PlotInk.Of("#1E2630"), new Pen(PlotInk.Of(n.Online ? n.Color : "#E5605B"), 1.6), box, 14, 14);
            context.DrawEllipse(PlotInk.Of(n.Color), null, new Point(box.X + 13, box.Center.Y), 4.5, 4.5);
            context.DrawText(name, new Point(box.X + 23, box.Center.Y - name.Height / 2));
        }
    }
}

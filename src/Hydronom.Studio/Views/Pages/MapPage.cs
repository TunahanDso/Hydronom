using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;
using static Hydronom.Studio.Controls.PageKit;

namespace Hydronom.Studio.Views.Pages;

internal sealed class MapPage : FleetPage
{
    private readonly BasinMap _map = new();
    private readonly InsightTable _people = new("Auto,Auto,Auto,Auto,*");
    private MapLayers _layers = MapLayers.All;

    protected override Control Build()
    {
        _map.Fleet = Fleet;
        (_map.Parent as Panel)?.Children.Remove(_map);
        var layers = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var layer in Enum.GetValues<MapLayers>().Where(l => l is not MapLayers.None and not MapLayers.All))
        {
            var box = new CheckBox { Content = Tr("fleet.map.layer." + layer), IsChecked = _layers.HasFlag(layer), MinHeight = 24, Margin = new Thickness(0, 0, 12, 0) };
            box.IsCheckedChanged += (_, _) => { _layers = box.IsChecked == true ? _layers | layer : _layers & ~layer; _map.Layers = _layers; _map.InvalidateVisual(); };
            layers.Children.Add(box);
        }
        var who = Choice([("", Tr("fleet.map.world")), .. Nodes()], _map.Knower ?? "", v => { _map.Knower = v.Length == 0 ? null : v; _map.InvalidateVisual(); });
        var bar = new StackPanel { Spacing = 4, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { Text(Tr("fleet.map.knows"), 12, PlotInk.Muted), who } }, layers, Text(Tr("fleet.map.hint"), 11, PlotInk.Muted, wrap: true) } };
        _people.Empty = "fleet.map.nobody";
        (_people.Parent as Panel)?.Children.Remove(_people);
        return Lay("*", "Auto,*,150", (bar, 0, 0, 1, 1), (new Border { Child = new Panel { Children = { _map } }, CornerRadius = new CornerRadius(6), ClipToBounds = true }, 0, 1, 1, 1), (Card(Tr("fleet.map.cases"), new Panel { Children = { _people } }), 0, 2, 1, 1));
    }

    public override void Choose(string what) { _map.Knower = what.Length == 0 ? null : what; Content = Build(); }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame)
    {
        _map.InvalidateVisual();
        _people.Show([Tr("fleet.col.case"), Tr("fleet.col.position"), "±m", Tr("fleet.col.seenBy"), Tr("fleet.col.state")],
            [.. (frame.Candidates ?? []).Select(c => new InsightCell[] { NameOf(c.Id), $"{N(c.X, "0")}, {N(c.Y, "0")}", N(c.StdM), c.FirstSeenBy == "call" ? Tr("fleet.seen.call") : NameOf(c.FirstSeenBy), Cell(T.Find("fleet.status." + c.Status) ?? c.Status, c.Status is "Served" ? InsightTone.Good : c.Status is "Unreached" ? InsightTone.Bad : InsightTone.Plain) })]);
    }
}

internal sealed class WorldPage : FleetPage
{
    private readonly InsightTable _truth = new("Auto,Auto,Auto,Auto,Auto,*"), _events = new("Auto,2*,Auto");
    private SeriesPlot[] _plots = [];
    private string _who = "GROUND";
    private int _shown = -1;

    protected override Control Build()
    {
        _shown = -1;
        SeriesPlot P(string key, string unit, string color, Func<FleetWorldTrack, List<double>> of)
        {
            var p = new SeriesPlot { Title = Tr(key), Unit = unit, Tag = (color, of) };
            p.Seek += t => Fleet.Seek(t);
            return p;
        }
        _plots = [P("fleet.air.rise", "m", "#4C9BE8", w => w.RiseM), P("fleet.air.rain", "mm/h", "#4C9BE8", w => w.RainMmPerHour), P("fleet.air.wind", "m/s", "#4C9BE8", w => w.WindMps), P("fleet.air.sight", "m", "#4C9BE8", w => w.VisibilityM)];
        foreach (var t in new[] { _truth, _events }) (t.Parent as Panel)?.Children.Remove(t);
        var known = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 6 };
        known.Children.Add(Choice(Nodes(), _who, v => { _who = v; _shown = -1; }));
        Grid.SetRow(_truth, 1);
        (_truth.Parent as Panel)?.Children.Remove(_truth);
        known.Children.Add(_truth);
        return Lay("*,*", "150,150,2*,*", (_plots[0], 0, 0, 1, 1), (_plots[1], 1, 0, 1, 1), (_plots[2], 0, 1, 1, 1), (_plots[3], 1, 1, 1, 1),
            (Card(Tr("fleet.truth.title"), known, Tr("fleet.truth.note")), 0, 2, 2, 1), (Card(Tr("fleet.truth.events"), new Panel { Children = { _events } }), 0, 3, 2, 1));
    }

    public override void Choose(string what) { _who = what; Content = Build(); }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame)
    {
        foreach (var p in _plots)
        {
            var (color, of) = ((string, Func<FleetWorldTrack, List<double>>))p.Tag!;
            (p.Lines, p.End, p.Head) = ([("", color, history.World.T, of(history.World))], Math.Max(1, history.EndSeconds), Fleet.HeadSeconds);
            p.InvalidateVisual();
        }
        if (Fleet.Index == _shown) return;
        _shown = Fleet.Index;
        _truth.Show([Tr("fleet.col.what"), Tr("fleet.col.kind"), Tr("fleet.col.position"), Tr("fleet.truth.known"), Tr("fleet.truth.error"), Tr("fleet.col.state")],
            [.. FleetInsight.Truth(scene, frame, history, _who, T).Select(r => new InsightCell[] { r.Name, Tr("fleet.truth.kind." + r.Kind), $"{N(r.X, "0")}, {N(r.Y, "0")}",
                r.KnownAs is { } known ? Cell(NameOf(known), r.Kind == "phantom" ? InsightTone.Warn : InsightTone.Good) : Cell(Tr("fleet.truth.no"), InsightTone.Absent), r.ErrorM is { } e ? N(e) + " m" : Cell("—", InsightTone.Absent), r.State })]);
        _events.Show([Tr("fleet.col.time"), Tr("fleet.col.what"), Tr("fleet.col.state")],
            [.. history.Events.TakeWhile(e => e.T <= frame.T).Where(e => e.Source == "world" && e.Kind is "event" or "event-end").Reverse().Take(60)
                .Select(e => new InsightCell[] { Clock(e.T), ReliefText.World(e.Subject, scene, T), e.Kind == "event" ? Cell(Tr("fleet.truth.begins"), InsightTone.Warn) : Tr("fleet.truth.ends") })]);
    }
}

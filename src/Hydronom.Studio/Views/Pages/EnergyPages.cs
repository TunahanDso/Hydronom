using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;
using static Hydronom.Studio.Controls.PageKit;

namespace Hydronom.Studio.Views.Pages;

/// <summary>Where the energy is, where it went, and who carries what to whom.</summary>
internal sealed class EnergyPage : FleetPage
{
    private readonly BatteryBars _bars = new();
    private readonly InsightTable _account = new("Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto,*"), _goods = new("Auto,Auto,Auto,Auto,*"), _moved = new("Auto,Auto,Auto,Auto,*");
    private FleetChart _level = null!, _power = null!;
    private SeriesPlot _deck = null!;
    private int _shown = -1;

    protected override Control Build()
    {
        _shown = -1;
        foreach (Control c in new Control[] { _bars, _account, _goods, _moved }) (c.Parent as Panel)?.Children.Remove(c);
        (_level, _power) = (new() { Metric = FleetMetric.Energy, Fleet = Fleet }, new() { Metric = FleetMetric.Power, Fleet = Fleet });
        _deck = new() { Title = Tr("fleet.energyPage.deck"), Unit = "Wh" };
        foreach (var c in new[] { _level, _power }) c.Seek += t => Fleet.Seek(t);
        _deck.Seek += t => Fleet.Seek(t);
        _moved.Empty = "fleet.energyPage.noDeck";
        return Lay("*,*", "190,Auto,*,*", (Card(Tr("fleet.energyPage.batteries"), new Panel { Children = { _bars } }, Tr("fleet.energyPage.legend")), 0, 0, 2, 1),
            (Card(Tr("fleet.energyPage.account"), new Panel { Children = { _account } }, Tr("fleet.energyPage.accountNote")), 0, 1, 2, 1),
            (_level, 0, 2, 1, 1), (_deck, 1, 2, 1, 1), (Card(Tr("fleet.energyPage.goods"), new Panel { Children = { _goods } }), 0, 3, 1, 1), (Card(Tr("fleet.energyPage.moved"), new Panel { Children = { _moved } }), 1, 3, 1, 1));
    }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame)
    {
        _level.InvalidateVisual();
        var w = history.World;
        (_deck.Lines, _deck.End, _deck.Head) = ([(Tr("fleet.energyPage.from"), "#1FA890", w.T, w.FromWh), (Tr("fleet.energyPage.to"), "#4C9BE8", w.T, w.ToWh)], Math.Max(1, history.EndSeconds), Fleet.HeadSeconds);
        _deck.InvalidateVisual();
        if (_shown == Fleet.Index) return;
        _shown = Fleet.Index;
        var all = frame.Vehicles.Select(FleetInsight.Account).OfType<EnergyAccount>().ToArray();
        _bars.Rows = [.. all.Select(a => (NameOf(a.Vehicle), ColorOf(a.Vehicle), a))];
        _bars.InvalidateVisual();
        _account.Show([Tr("fleet.vehicle"), Tr("fleet.energyPage.start"), Tr("fleet.energyPage.charged"), Tr("fleet.energyPage.propulsion"), Tr("fleet.energyPage.sensors"), Tr("fleet.energyPage.compute"), Tr("fleet.energyPage.comms"), Tr("fleet.energyPage.other"), Tr("fleet.energyPage.left"), Tr("fleet.energyPage.unexplained")],
            [.. all.Select(a => new InsightCell[] { NameOf(a.Vehicle), N(a.InitialWh), a.ChargedWh == 0 ? "0" : a.ChargedWh.ToString("+0.0;−0.0", System.Globalization.CultureInfo.InvariantCulture), N(a.PropulsionWh), N(a.SensorsWh), N(a.ComputeWh), N(a.CommsWh), N(a.OtherWh), N(a.RemainingWh), Cell(N(a.UnexplainedWh, "0.00"), Math.Abs(a.UnexplainedWh) > 1 ? InsightTone.Warn : InsightTone.Plain) })], -1, [.. all.Select(a => (string?)ColorOf(a.Vehicle))]);
        _goods.Show([Tr("fleet.vehicle"), Tr("fleet.energyPage.kits"), Tr("fleet.energyPage.given"), Tr("fleet.energyPage.free"), Tr("fleet.energyPage.now")],
            [.. frame.Vehicles.Where(v => v.Detail is not null).Select(v =>
            {
                var k = FleetInsight.KnowledgeAt(history, v.Id, frame.T)?.Detail;
                int? first = history.Tracks.First(t => t.Id == v.Id).Knowledge is { Count: > 0 } n ? n[0].Detail.Kits : null;
                double free = FleetInsight.Account(v)!.FreeWh;
                return new InsightCell[] { NameOf(v.Id), k is null ? Cell("—", InsightTone.Absent) : Cell(k.Kits.ToString()), k is null || first is null ? Cell("—", InsightTone.Absent) : Cell((first.Value - k.Kits).ToString(), first > k.Kits ? InsightTone.Good : InsightTone.Plain),
                    Cell(N(free) + " Wh", free < 0 ? InsightTone.Bad : free < 5 ? InsightTone.Warn : InsightTone.Plain), Cell(T.Find("fleet.activity." + v.Detail!.Activity) ?? v.Detail.Activity) };
            })], -1, [.. frame.Vehicles.Where(v => v.Detail is not null).Select(v => (string?)ColorOf(v.Id))]);
        _moved.Show([Tr("fleet.col.state"), Tr("fleet.energyPage.pair"), Tr("fleet.energyPage.from"), Tr("fleet.energyPage.to"), Tr("fleet.energyPage.heat")],
            [.. (frame.Docks ?? []).Select(d => new InsightCell[] { d.Charging ? Cell(Tr("fleet.dock.Charging"), InsightTone.Good) : d.Clamped ? Cell(Tr("fleet.dock.Secured")) : Cell(Tr(d.Open ? "fleet.dock.open" : "fleet.dock.closed")), $"{NameOf(d.Boat)} → {NameOf(d.Aircraft)}", N(d.FromWh) + " Wh", N(d.ToWh) + " Wh", N(d.HeatWh) + " Wh" })]);
    }
}

/// <summary>A battery per vehicle: what is free to use, what the way home takes, and the reserve that nobody may touch.</summary>
internal sealed class BatteryBars : Control
{
    public IReadOnlyList<(string Name, string Color, EnergyAccount A)> Rows { get; set; } = [];

    public override void Render(DrawingContext context)
    {
        if (Rows.Count == 0) return;
        double row = Math.Min(34, Bounds.Height / Rows.Count), x0 = 96, width = Bounds.Width - x0 - 250;
        if (width < 60) return;
        for (int i = 0; i < Rows.Count; i++)
        {
            var (name, color, a) = Rows[i];
            double y = i * row + 5, h = row - 12, k = width / Math.Max(1, a.InitialWh);
            var label = PlotInk.Text(name, 12.5, PlotInk.Ink, strong: true);
            context.DrawEllipse(PlotInk.Of(color), null, new Point(6, y + h / 2), 4.5, 4.5);
            context.DrawText(label, new Point(16, y + h / 2 - label.Height / 2));
            context.DrawRectangle(PlotInk.Of("#1E2630"), null, new Rect(x0, y, width, h), 4, 4);
            double reserve = Math.Min(a.ReserveWh, a.RemainingWh), home = Math.Clamp(a.RemainingWh - reserve, 0, a.ReturnWh), free = Math.Max(0, a.RemainingWh - reserve - home), x = x0;
            void Part(double wh, IBrush fill) { if (wh * k < 0.5) return; context.DrawRectangle(fill, null, new Rect(x, y, Math.Max(1, wh * k - 2), h), 3, 3); x += wh * k; }
            Part(reserve, PlotInk.Of("#6B4A24"));
            Part(home, PlotInk.Of("#8B97A5"));
            Part(free, PlotInk.Of(color));
            double mark = x0 + a.ReserveWh * k;
            context.DrawLine(new Pen(PlotInk.Warning, 1.5), new Point(mark, y - 3), new Point(mark, y + h + 3));
            string words = $"{N(a.RemainingWh)} / {N(a.InitialWh, "0")} Wh   {Tr("fleet.energyPage.freeShort")} {N(a.FreeWh)}   {N(a.PowerW, "0")} W";
            var t = PlotInk.Text(words, 12, a.FreeWh < 0 ? PlotInk.Critical : PlotInk.Ink);
            context.DrawText(t, new Point(x0 + width + 10, y + h / 2 - t.Height / 2));
        }
    }
}

/// <summary>State of sensors, drives and programs as the vehicles themselves report it.</summary>
internal sealed class HealthPage : FleetPage
{
    private readonly InsightTable _sensors = new("Auto,Auto,Auto,*"), _drives = new("Auto,Auto,Auto,Auto,*"), _programs = new("Auto,Auto,Auto,Auto,Auto,Auto,*"), _faults = new("Auto,2*,Auto");
    private int _shown = -1;

    protected override Control Build()
    {
        _shown = -1;
        foreach (var t in new[] { _sensors, _drives, _programs, _faults }) (t.Parent as Panel)?.Children.Remove(t);
        return Lay("*,*", "3*,2*", (Card(Tr("fleet.healthPage.sensors"), new Panel { Children = { _sensors } }, Tr("fleet.healthPage.sensorsNote")), 0, 0, 1, 1), (Card(Tr("fleet.healthPage.drives"), new Panel { Children = { _drives } }, Tr("fleet.healthPage.drivesNote")), 1, 0, 1, 1),
            (Card(Tr("fleet.healthPage.programs"), new Panel { Children = { _programs } }), 0, 1, 1, 1), (Card(Tr("fleet.healthPage.faults"), new Panel { Children = { _faults } }, Tr("fleet.healthPage.faultsNote")), 1, 1, 1, 1));
    }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame)
    {
        if (_shown == Fleet.Index) return;
        _shown = Fleet.Index;
        string Kind(string vehicle, string sensor) => FleetViewModel.SensorKind(scene, vehicle, sensor);
        var sensors = scene.Vehicles.SelectMany(v => FleetInsight.Health(history, v.Id, frame.T).Select(h => (v.Id, h))).ToArray();
        _sensors.Show([Tr("fleet.vehicle"), Tr("fleet.healthPage.sensor"), Tr("fleet.col.state"), Tr("fleet.healthPage.since")],
            [.. sensors.Select(s => new InsightCell[] { NameOf(s.Id), Kind(s.Id, s.h.Sensor) is var kind && T.Find("fleet.word." + kind) is { } word ? word : T.Find("fleet.healthPage.part." + kind) ?? kind, s.h.State is "Simulated" or "Healthy" ? Cell(Tr("fleet.healthPage.works"), InsightTone.Good) : Cell(T.Find("fleet.health." + s.h.State) ?? s.h.State, s.h.State == "Stale" ? InsightTone.Warn : InsightTone.Bad), Clock(s.h.SinceS) })],
            -1, [.. sensors.Select(s => (string?)ColorOf(s.Id))]);
        var with = frame.Vehicles.Where(v => v.Detail is not null).ToArray();
        string?[] colors = [.. with.Select(v => (string?)ColorOf(v.Id))];
        _drives.Show([Tr("fleet.vehicle"), Tr("fleet.healthPage.working"), Tr("fleet.healthPage.load"), Tr("fleet.healthPage.shares"), Tr("fleet.healthPage.steers")],
            [.. with.Select(v =>
            {
                var d = v.Detail!;
                int good = d.ThrustersHealthy.Count(h => h);
                return new InsightCell[] { NameOf(v.Id), Cell($"{good} / {d.ThrustersHealthy.Length}", good == d.ThrustersHealthy.Length ? InsightTone.Good : InsightTone.Bad), Cell((100 * d.Saturation).ToString("0") + " %", d.Saturation > 0.95 ? InsightTone.Warn : InsightTone.Plain),
                    d.Drives is { } own ? Cell(string.Join(" · ", own.Shares.Select(s => (100 * s).ToString("0") + " %")), own.Shares.Any(s => s < 0.6) ? InsightTone.Warn : InsightTone.Plain) : Cell(Tr("fleet.healthPage.notEstimated"), InsightTone.Absent), d.Drives is { } m ? Cell(Tr(m.CanSteer ? "fleet.yes" : "fleet.no"), m.CanSteer ? InsightTone.Plain : InsightTone.Bad) : Cell("—", InsightTone.Absent) };
            })], -1, colors);
        _programs.Show([Tr("fleet.vehicle"), "Runtime PID", "HydRust PID", "ms", "MB", Tr("fleet.healthPage.commands"), Tr("fleet.healthPage.failed")],
            [.. with.Select(v => v.Detail!).Select((d, i) => new InsightCell[] { NameOf(with[i].Id), d.RuntimePid.ToString(), d.HydRustPid?.ToString() is { } pid ? Cell(pid) : Cell("—", InsightTone.Absent), N(d.ComputeMs, "0.00"), N(d.WorkingSetMb, "0"), d.HydRustCommands.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), d.HydRustFailed is { } f ? Cell(f.ToString(), f > 0 ? InsightTone.Bad : InsightTone.Good) : Cell("—", InsightTone.Absent) })], -1, colors);
        // What the event engine did to the equipment. The vehicles are not told; they have to notice it.
        string[] kinds = ["Loss", "Weak", "Stuck", "Slow", "Sensor", "Gnss", "Energy", "Outage", "Noise", "Battery", "Thruster", "Radio", "Camera", "Lidar", "Antenna"];
        _faults.Show([Tr("fleet.col.time"), Tr("fleet.col.what"), Tr("fleet.col.state")],
            [.. history.Events.TakeWhile(e => e.T <= frame.T).Where(e => e.Source == "world" && e.Kind is "event" or "event-end" && kinds.Any(k => e.Text.Contains(k, StringComparison.Ordinal))).Reverse().Take(40)
                .Select(e => new InsightCell[] { Clock(e.T), ReliefText.World(e.Subject, scene, T), e.Kind == "event" ? Cell(Tr("fleet.truth.begins"), InsightTone.Warn) : Cell(Tr("fleet.truth.ends")) })]);
    }
}

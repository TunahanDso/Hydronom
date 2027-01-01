using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Controls;
using static Hydronom.Studio.Controls.PageKit;

namespace Hydronom.Studio.Views.Pages;

/// <summary>Landing on a boat and charging there: the steps, what was measured, and the real contact.</summary>
internal sealed class DockingPage : FleetPage
{
    private readonly DeckPicture _picture = new();
    private readonly InsightTable _steps = new("Auto,Auto,Auto,*"), _now = new("Auto,Auto,*"), _contacts = new("Auto,*,3*");
    private SeriesPlot _energy = null!;
    private int _shown = -1;

    protected override Control Build()
    {
        _shown = -1;
        foreach (Control c in new Control[] { _picture, _steps, _now, _contacts }) (c.Parent as Panel)?.Children.Remove(c);
        _energy = new() { Title = Tr("fleet.energyPage.deck"), Unit = "Wh" };
        _energy.Seek += t => Fleet.Seek(t);
        _steps.Empty = _now.Empty = "fleet.docking.none";
        return Lay("*,*", "3*,2*,2*", (Card(Tr("fleet.docking.picture"), new Panel { Children = { _picture } }, Tr("fleet.docking.pictureNote")), 0, 0, 1, 1), (Card(Tr("fleet.docking.steps"), new Panel { Children = { _steps } }, Tr("fleet.docking.stepsNote")), 1, 0, 1, 2),
            (Card(Tr("fleet.docking.measured"), new Panel { Children = { _now } }), 0, 1, 1, 1), (_energy, 0, 2, 1, 1), (Card(Tr("fleet.docking.contacts"), new Panel { Children = { _contacts } }), 1, 2, 1, 1));
    }

    public override void Show(FleetSceneV1 scene, FleetHistory history, FleetFrameV1 frame)
    {
        var w = history.World;
        (_energy.Lines, _energy.End, _energy.Head) = ([(Tr("fleet.energyPage.from"), "#1FA890", w.T, w.FromWh), (Tr("fleet.energyPage.to"), "#4C9BE8", w.T, w.ToWh)], Math.Max(1, history.EndSeconds), Fleet.HeadSeconds);
        _energy.InvalidateVisual();
        if (_shown == Fleet.Index) return;
        _shown = Fleet.Index;
        _picture.Dock = frame.Docks?.OrderBy(d => d.Clamped ? 0 : 1).ThenBy(d => d.OffM).FirstOrDefault();
        if (_picture.Dock is { } shown)
            (_picture.Boat, _picture.Aircraft, _picture.Roll) = ((NameOf(shown.Boat), ColorOf(shown.Boat)), (NameOf(shown.Aircraft), ColorOf(shown.Aircraft)), Array.Find(frame.Vehicles, v => v.Id == shown.Boat)?.RollDeg ?? 0);
        _picture.InvalidateVisual();
        // The last state of each side, also when it is over: the steps stay readable.
        var sides = scene.Vehicles.Select(v => (v.Id, K: history.Tracks.First(t => t.Id == v.Id).Knowledge.FindLast(k => k.T <= frame.T && k.Detail.Docking is not null))).Where(x => x.K.Detail is not null).OrderByDescending(x => x.K.T).ToArray();
        var air = sides.FirstOrDefault(x => x.K.Detail.Docking!.Role == "aircraft").K.Detail?.Docking;
        var boat = sides.FirstOrDefault(x => x.K.Detail.Docking!.Role == "boat").K.Detail?.Docking;
        InsightCell M(double? v, string unit, string format = "0.00") => v is { } x ? Cell(N(x, format) + " " + unit) : Cell("—", InsightTone.Absent);
        InsightCell State(FleetDockingV1? d) => d is null ? Cell("—", InsightTone.Absent) : Cell(T.Find("fleet.dock." + d.State) ?? d.State, Tone(d.State));
        _now.Show(["", air is null ? "—" : NameOf(air.Aircraft), boat is null ? "—" : NameOf(boat.Boat)], air is null && boat is null ? [] :
            [[Tr("fleet.col.state"), State(air), State(boat)], [Tr("fleet.docking.off"), M(air?.OffM, "m"), M(boat?.OffM, "m")], [Tr("fleet.docking.up"), M(air?.UpM, "m"), M(boat?.UpM, "m")], [Tr("fleet.docking.relative"), M(air?.RelativeMps, "m/s"), M(boat?.RelativeMps, "m/s")],
             [Tr("fleet.docking.tilt"), M(Tilt(air), "°", "0.0"), M(Tilt(boat), "°", "0.0")], [Tr("fleet.docking.looks"), air?.LooksIn2S is { } l ? Cell(l.ToString()) : Cell("—", InsightTone.Absent), Cell("—", InsightTone.Absent)], [Tr("fleet.docking.attempts"), Cell(air?.Attempts.ToString() ?? "—"), Cell("—", InsightTone.Absent)], [Tr("fleet.docking.given"), M(air?.GivenWh, "Wh"), M(boat?.GivenWh, "Wh")]]);
        var steps = (air ?? boat)?.Steps ?? [];
        _steps.Show([Tr("fleet.col.time"), Tr("fleet.docking.step"), Tr("fleet.decision.reason"), Tr("fleet.docking.figures")],
            [.. steps.Reverse().Select(s => new InsightCell[] { Clock(s.AtS), Cell(T.Find("fleet.dock." + s.State) ?? s.State, Tone(s.State)), Cell(ReliefText.Reason(s.Reason, scene, T)), Cell(s.Figures is { Count: > 0 } f ? string.Join(" · ", f.Select(q => T.Find("fleet.figure." + q.Key) is not null ? T.Format("fleet.figure." + q.Key, N(q.Value, "0.##")) : $"{q.Key} {N(q.Value, "0.##")}")) : "—") })]);
        _contacts.Show([Tr("fleet.col.time"), Tr("fleet.col.kind"), Tr("fleet.col.what")],
            [.. history.Events.TakeWhile(e => e.T <= frame.T).Where(e => e.Kind is "deck" or "charge" || e.Source == "world" && (e.Text.StartsWith("Contact", StringComparison.Ordinal) || e.Text.StartsWith("Clamped", StringComparison.Ordinal) || e.Text.StartsWith("Left", StringComparison.Ordinal) || e.Text.StartsWith("Released", StringComparison.Ordinal))).Reverse().Take(30)
                .Select(e => new InsightCell[] { Clock(e.T), NameOf(e.Subject), Cell(ReliefText.Event(e, scene, T) ?? e.Text) })]);
    }

    private static double? Tilt(FleetDockingV1? d) => d is { DeckRollDeg: { } r, DeckPitchDeg: { } p } ? Math.Sqrt(r * r + p * p) : null;
    private static InsightTone Tone(string state) => state switch { "Secured" or "Charging" or "ChargeCompleted" or "MissionResumed" => InsightTone.Good, "Rejected" or "Aborted" or "PositionLost" or "DeckUnstable" or "EnergyInsufficient" or "CommunicationLost" or "ContactFailed" or "ChargingInterrupted" or "EmergencyRecovery" => InsightTone.Bad, _ => InsightTone.Plain };
}

/// <summary>The deck from the side and from above, drawn to scale from the true state of both bodies.</summary>
internal sealed class DeckPicture : Control
{
    public FleetDockFrameV1? Dock { get; set; }
    public (string Name, string Color) Boat { get; set; } = ("", "#1FA890");
    public (string Name, string Color) Aircraft { get; set; } = ("", "#4C9BE8");
    public double Roll { get; set; }

    public override void Render(DrawingContext context)
    {
        if (Dock is not { } d || Bounds.Width < 120 || Bounds.Height < 80) { context.DrawText(PlotInk.Text(Tr("fleet.docking.none"), 12, PlotInk.Muted), new Point(0, 4)); return; }
        double half = Bounds.Width / 2, water = Bounds.Height * 0.74, height = Math.Max(0, d.HeightM), top = Math.Clamp(height * 1.15, 2.6, 30), k = Math.Min((water - 26) / (top + 0.9), half / 5.4);
        bool near = d.OffM < 40;
        // From the side.
        context.DrawRectangle(PlotInk.Of("#173246"), null, new Rect(0, water, half - 10, Bounds.Height - water));
        var mid = new Point(half / 2 - 5, water);
        using (context.PushTransform(Matrix.CreateRotation(-Roll * Math.PI / 180) * Matrix.CreateTranslation(mid.X, mid.Y)))
        {
            var hull = new StreamGeometry();
            using (var g = hull.Open()) { g.BeginFigure(new(-2.1 * k, -0.3 * k), true); g.LineTo(new(2.1 * k, -0.3 * k)); g.LineTo(new(1.8 * k, 0.25 * k)); g.LineTo(new(-1.8 * k, 0.25 * k)); g.EndFigure(true); }
            context.DrawGeometry(PlotInk.Of(Boat.Color), null, hull);
            context.DrawRectangle(PlotInk.Of("#C9D3DE"), null, new Rect(-1.3 * k, -0.55 * k, 2.6 * k, Math.Max(2, 0.07 * k)));
            foreach (int side in new[] { -1, 1 }) context.DrawLine(new Pen(PlotInk.Of("#8B97A5"), 2), new Point(side * 1.1 * k, -0.52 * k), new Point(side * 1.1 * k, -0.3 * k));
        }
        if (near)
        {
            var body = mid + new Point(Math.Clamp(d.OffM, 0, 2.3) * k, -(0.55 + 0.22) * k - height * k);
            context.DrawRectangle(PlotInk.Of(Aircraft.Color), null, new Rect(body - new Point(0.3 * k, 0.09 * k), new Size(0.6 * k, 0.18 * k)), 3, 3);
            foreach (int side in new[] { -1, 1 })
            {
                context.DrawLine(new Pen(PlotInk.Of(Aircraft.Color), 2), body, body + new Point(side * 0.55 * k, -0.06 * k));
                context.DrawEllipse(PlotInk.Of("#8B97A5"), null, body + new Point(side * 0.55 * k, -0.1 * k), 0.28 * k, 1.6);
                context.DrawLine(new Pen(PlotInk.Of("#C9D3DE"), 1.5), body + new Point(side * 0.2 * k, 0.08 * k), body + new Point(side * 0.3 * k, 0.22 * k));
                if (d.Clamped) context.DrawRectangle(PlotInk.Of(PageKit.Core), null, new Rect(body + new Point(side * 0.3 * k - 3, 0.13 * k), new Size(6, 0.1 * k)));
            }
            if (d.Charging) context.DrawText(PlotInk.Text("⚡", 18, PlotInk.Of(PageKit.Core)), body + new Point(0.5 * k, -0.5 * k));
        }
        // From above.
        double u = Math.Min((half - 30) / 4.6, (Bounds.Height - 40) / 3);
        var centre = new Point(half * 1.5, Bounds.Height / 2);
        context.DrawRectangle(null, new Pen(PlotInk.Of(Boat.Color), 1.5), new Rect(centre - new Point(2.1 * u, 1.3 * u), new Size(4.2 * u, 2.6 * u)), 8, 8);
        context.DrawRectangle(PlotInk.Of("#1E2630"), new Pen(PlotInk.Of(d.Open ? "#3FB37F" : "#6B7A8B"), 2), new Rect(centre - new Point(1.3 * u, 1.2 * u), new Size(2.6 * u, 2.4 * u)));
        context.DrawEllipse(null, new Pen(PlotInk.Of("#C9D3DE"), 1.2), centre, 0.5 * u, 0.5 * u);
        if (d.OffM < 2.2) { context.DrawEllipse(PlotInk.Of(Aircraft.Color), new Pen(PlotInk.Surface, 1.5), centre + new Point(d.OffM * u, 0), 0.16 * u, 0.16 * u); context.DrawEllipse(null, new Pen(PlotInk.Of(Aircraft.Color), 1.2), centre + new Point(d.OffM * u, 0), 0.6 * u, 0.6 * u); }
        string[] words = [Tr(d.Clamped ? "fleet.dock.clamped" : d.Open ? "fleet.dock.open" : "fleet.dock.closed"), $"{Tr("fleet.docking.off")} {(near ? N(d.OffM, "0.00") + " m" : N(d.OffM, "0") + " m")}", $"{Tr("fleet.docking.up")} {N(d.HeightM, "0.00")} m", $"{Tr("fleet.docking.feet")} {d.Feet}"];
        context.DrawText(PlotInk.Text(string.Join("   ", words), 12, PlotInk.Ink), new Point(0, 0));
    }
}

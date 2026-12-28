using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Simulation;

namespace Hydronom.Studio.Client.ViewModels;

public enum InspectLink { Task, Gate, Sensors, Estimate, World, Decision, Proposal, Safety, Wrench, Actuators, Execution, Result }

/// <summary>Whether the chain has this link in the shown tick.</summary>
public enum LinkState { Reported, Partial, Pending, NotInThisMode }

public sealed record InspectRow(string Label, string Value, string Unit = "", bool IsWarning = false);

public sealed class InspectCard(InspectLink link, string? chart) : ObservableObject
{
    private IReadOnlyList<InspectRow> _rows = [];
    private LinkState _state = LinkState.Pending;
    private string _note = "";
    public InspectLink Link { get; } = link;
    /// <summary>Chart with the time series of this link.</summary>
    public string? Chart { get; } = chart;
    public bool HasChart => Chart != null;
    public string Title => Localizer.Instance["inspect." + Link];
    public IReadOnlyList<InspectRow> Rows { get => _rows; private set => Set(ref _rows, value); }
    public LinkState State => _state;
    public string StateText => _state switch { LinkState.Reported => "", LinkState.NotInThisMode => Localizer.Instance["inspect.notInMode"], LinkState.Pending => "PENDING_RUNTIME_DATA", _ => Localizer.Instance["inspect.partial"] };
    public bool IsMissing => _state != LinkState.Reported;
    /// <summary>What is missing, or the frame of the values.</summary>
    public string Note { get => _note; private set => Set(ref _note, value); }

    internal void Show(LinkState state, IReadOnlyList<InspectRow> rows, string note = "")
    {
        if (!_rows.SequenceEqual(rows)) Rows = rows;
        Note = note;
        if (_state == state) return;
        _state = state;
        Relabel();
    }

    internal void Relabel() { foreach (string n in new[] { nameof(Title), nameof(State), nameof(StateText), nameof(IsMissing) }) Raise(n); }
}

/// <summary>
/// Follows one recorded tick from the task to the next plant state. The cards repeat reported values. A link that the producer did not
/// report says so; nothing is filled in from another link.
/// </summary>
public sealed class EngineeringInspectorViewModel : ObservableObject
{
    private readonly StudioAppViewModel _studio;
    private SilObservationV1? _shown;
    private string _correlation = "", _tick = "";

    public EngineeringInspectorViewModel(StudioAppViewModel studio)
    {
        _studio = studio;
        static InspectCard Card(InspectLink link, string? chart = null) => new(link, chart);
        Cards =
        [
            Card(InspectLink.Task, "chart.crossTrack"), Card(InspectLink.Gate, "chart.confidence"), Card(InspectLink.Sensors, "chart.sensorAge"), Card(InspectLink.Estimate, "chart.estimateError"),
            Card(InspectLink.World), Card(InspectLink.Decision, "chart.targetXy"), Card(InspectLink.Proposal), Card(InspectLink.Safety), Card(InspectLink.Wrench, "chart.wrenchX"),
            Card(InspectLink.Actuators, "chart.thrust"), Card(InspectLink.Execution), Card(InspectLink.Result, "chart.speed")
        ];
        PreviousCommand = new(() => Jump(-1), () => _studio.Run is { Count: > 1 });
        NextCommand = new(() => Jump(1), () => _studio.Run is { Count: > 1 });
    }

    public IReadOnlyList<InspectCard> Cards { get; }
    public RelayCommand PreviousCommand { get; }
    public RelayCommand NextCommand { get; }
    /// <summary>Revisions that the decision chain guard compared. They tie the cards of one tick together.</summary>
    public string Correlation { get => _correlation; private set => Set(ref _correlation, value); }
    public string Tick { get => _tick; private set => Set(ref _tick, value); }

    public InspectCard this[InspectLink link] => Cards[(int)link];

    public void ShowChart(InspectCard card) { if (card.Chart is { } key) _studio.FocusChart(key); }

    /// <summary>What makes a tick a new decision: another intent, verdict or saturation.</summary>
    private static (string?, string?, bool?, bool?, bool, string?) Signature(SilObservationV1 s) => (s.ControlMode, s.Detail?.IntentKind + "/" + s.Detail?.IntentReason.Split(' ')[0], s.Detail?.Gate?.Authorized,
        s.Detail?.Chain?.Authorized, s.Detail?.Allocation?.Saturated == true, s.Detail?.Proposal?.Candidate);

    /// <summary>Index of the next or previous tick where the decision changed, or the end of the run.</summary>
    public static int NextChange(SimulationRun run, int index, int direction)
    {
        int i = Math.Clamp(index, 0, run.Count - 1);
        if (direction > 0)
        {
            for (int k = i + 1; k < run.Count; k++) if (Signature(run[k]) != Signature(run[k - 1])) return k;
            return run.Count - 1;
        }
        for (int k = i - 1; k > 0; k--) if (Signature(run[k]) != Signature(run[k - 1])) return k;
        return 0;
    }

    private void Jump(int direction)
    {
        if (_studio.Run is not { Count: > 1 } run) return;
        _studio.TimelineSeconds = run[NextChange(run, run.IndexAt(_studio.Head.Seconds), direction)].Seconds;
    }

    internal void Relabel()
    {
        _shown = null;
        foreach (var c in Cards) c.Relabel();
        Refresh();
    }

    public void Refresh()
    {
        var run = _studio.Run is { Count: > 0 } r ? r : null;
        int index = run?.IndexAt(_studio.Head.Seconds) ?? 0;
        var s = run?[index];
        if (ReferenceEquals(s, _shown) && s != null) return;
        bool had = _shown != null;
        _shown = s;
        if (had != (s != null)) { PreviousCommand.Refresh(); NextCommand.Refresh(); }
        if (run is null || s?.Detail is not { } d)
        {
            foreach (var c in Cards) c.Show(LinkState.Pending, [], L(run is null ? "chart.empty" : "inspect.noDetail"));
            Tick = Correlation = "";
            return;
        }
        Tick = Localizer.Instance.Format("inspect.tick", s.Sequence, s.Seconds);
        Correlation = d.Chain is { } link ? Localizer.Instance.Format("inspect.correlation", link.AuthorityEpoch, link.TaskRevision, link.PlanRevision, link.WorldRevision, link.EstimateRevision)
            : L("inspect.noCorrelation");
        Fill(run, index, s, d);
    }

    private static string L(string key) => Localizer.Instance[key];
    private static InspectRow Row(string key, string value, string unit = "", bool warning = false) => new(L("inspect." + key), value, value == "—" ? "" : unit, warning);
    private static string YesNo(bool? v) => v is { } b ? L(b ? "yes" : "no") : "—";
    private static string W(double? x, double? y, double? z, string format = "0.0") => $"{Show.N(x, format)}, {Show.N(y, format)}, {Show.N(z, format)}";

    private void Fill(SimulationRun run, int index, SilObservationV1 s, SilDetailV1 d)
    {
        bool integrated = d.Integrated != null;
        bool Missing(string quantity) => d.Unreported?.Contains(quantity) == true;

        // Task and target
        var leg = d.Task.WaypointIndex >= 0 && d.Task.WaypointIndex < run.Mission.Legs.Length ? run.Mission.Legs[d.Task.WaypointIndex] : null;
        this[InspectLink.Task].Show(Missing("ActiveWaypoint") ? LinkState.Pending : LinkState.Reported, Missing("ActiveWaypoint") ? [] :
        [
            Row("phase", d.Task.Phase), Row("reason", d.Task.Reason), Row("leg", $"{d.Task.WaypointIndex + 1} / {d.Task.WaypointCount}"),
            Row("target", leg is null ? "—" : W(leg.X, leg.Y, leg.Z, "0.00"), "m"), Row("distance", Show.N(d.Task.DistanceToWaypointM), "m")
        ], L("inspect.frame.world"));

        // Capability and observation gate
        var gate = d.Gate;
        this[InspectLink.Gate].Show(gate is null ? LinkState.Pending : LinkState.Reported, gate is null ? [] :
        [
            Row("objective", gate.Objective), Row("authorized", YesNo(gate.Authorized), warning: !gate.Authorized), Row("confidence", Show.N(gate.Confidence * 100, "0"), "%"),
            .. gate.Axes.Where(a => a.Required).Select(a => new InspectRow(a.Axis, $"{a.Mode} · {a.Reason}" + (a.AgeMs is { } age ? $" · {Show.N(age, "0")} ms" : ""), "", !a.Capable || !a.Valid))
        ]);

        // Sensors: health is reported, measurements are shown only when they came along.
        var sensors = d.Sensors ?? [];
        var rows = new List<InspectRow>();
        foreach (var q in sensors)
        {
            string used = L(q.UsedByFusion == true ? "inspect.used" : "inspect.unused");
            rows.Add(new($"{q.Id} · {q.Kind}", $"{q.Health} · t = {Show.N(q.SampleSeconds)} s · Δ {Show.N((s.Seconds - q.SampleSeconds) * 1000, "0")} ms · {used}", "", q.Errors > 0 || q.UsedByFusion == false));
            rows.AddRange(Measured(q.Measurement));
        }
        if (d.Fusion is { } f) rows.Add(Row("fusion", $"{f.Used} / {f.Samples} · {Show.N(f.Confidence * 100, "0")} % · {f.Engine}"));
        bool measured = sensors.Any(q => q.Measurement != null);
        this[InspectLink.Sensors].Show(sensors.Length == 0 ? LinkState.Pending : measured ? LinkState.Reported : LinkState.Partial, rows, sensors.Length > 0 && !measured ? L("inspect.noMeasurements") : "");

        // Estimate
        var e = d.Estimate;
        this[InspectLink.Estimate].Show(e is null ? LinkState.Pending : LinkState.Reported, e is null ? [] :
        [
            Row("position", W(e.Position.X, e.Position.Y, e.Position.Z, "0.00"), "m"), Row("attitude", W(e.RollDeg, e.PitchDeg, e.YawDeg), "°"),
            Row("velocity", W(e.VelocityMps.X, e.VelocityMps.Y, e.VelocityMps.Z, "0.00"), "m/s"), Row("errorToTruth", Show.N(SimulationRun.Distance(e.Position, s.Position), "0.000"), "m"),
            Row("source", d.Chain?.StateSource is { } source ? $"{source} · {d.Chain.StateReason}" : "—"), Row("truthReads", d.Chain?.DecisionTruthReads?.ToString(CultureInfo.InvariantCulture) ?? d.Integrated?.DecisionTruthReads?.ToString(CultureInfo.InvariantCulture) ?? "—")
        ], L("inspect.frame.world"));

        // World model
        var near = (run.Mission.Obstacles ?? []).Select(o => (o.Id, Edge: Math.Sqrt(Math.Pow(o.X - s.Position.X, 2) + Math.Pow(o.Y - s.Position.Y, 2)) - o.RadiusM)).OrderBy(o => o.Edge).ToArray();
        this[InspectLink.World].Show(LinkState.Partial,
        [
            Row("worldRevision", d.Chain?.WorldRevision.ToString(CultureInfo.InvariantCulture) ?? "—"), Row("obstacles", near.Length.ToString(CultureInfo.InvariantCulture)),
            Row("nearest", near.Length == 0 ? "—" : $"{near[0].Id} · {Show.N(near[0].Edge)}", "m")
        ], L("inspect.worldNote"));

        // Decision
        this[InspectLink.Decision].Show(d.Intent is null ? LinkState.Partial : LinkState.Reported,
        [
            Row("mode", s.ControlMode), Row("intent", d.IntentKind), Row("reason", d.IntentReason),
            .. d.Intent is not { } want ? [] : new[]
            {
                Row("target", W(want.TargetPosition.X, want.TargetPosition.Y, want.TargetPosition.Z, "0.00"), "m"), Row("heading", Show.N(want.TargetHeadingDeg, "0.0"), "°"),
                Row("speed", Show.N(want.ForwardSpeedMps), "m/s"), Row("depth", want.HoldDepth ? Show.N(want.DepthM) : "—", "m"), Row("risk", Show.N(want.Risk))
            }
        ], L(d.Intent is null ? "inspect.noTarget" : "inspect.noCandidates"));

        // Predictive proposal
        var i = d.Integrated;
        IReadOnlyList<InspectRow> proposal = d.Proposal is { } p
            ? [Row("candidate", p.Candidate), Row("changed", YesNo(p.Changed)), Row("reason", p.Divergence ?? p.Explanation)]
            : i?.ProposalEvaluated == true ? [Row("candidate", i.ProposalCandidate ?? "—"), Row("changed", YesNo(i.ProposalChanged)), Row("reason", i.ProposalReason ?? "—")] : [];
        this[InspectLink.Proposal].Show(proposal.Count > 0 ? LinkState.Reported : LinkState.NotInThisMode, proposal, proposal.Count > 0 ? "" : L("inspect.noProposal"));

        // Chain guard and limiter
        var limits = d.Limits?.Where(l => !l.StartsWith("Deadbanded", StringComparison.Ordinal)).ToArray();
        this[InspectLink.Safety].Show(d.Chain is null ? LinkState.Pending : LinkState.Reported, d.Chain is not { } chain ? [] :
        [
            Row("chain", $"{YesNo(chain.Authorized)} · {chain.Reason}", warning: chain.Authorized == false), Row("mismatched", chain.Mismatched.Length == 0 ? "—" : string.Join(", ", chain.Mismatched)),
            Row("limited", limits is null ? "—" : limits.Length == 0 ? L("no") : string.Join(", ", limits), warning: limits?.Length > 0)
        ]);

        // Wrench: every line says what it is; none of them is a force sensor.
        var got = d.Allocation?.Achieved ?? new(d.ForceBodyN.X, d.ForceBodyN.Y, d.ForceBodyN.Z, d.TorqueBodyNm.X, d.TorqueBodyNm.Y, d.TorqueBodyNm.Z);
        var wrench = new List<InspectRow>();
        void Force(string key, SilWrenchV1? w)
        {
            if (w is null) return;
            wrench.Add(new($"{L("inspect." + key)} F", W(w.Fx, w.Fy, w.Fz), "N"));
            wrench.Add(new($"{L("inspect." + key)} τ", W(w.Tx, w.Ty, w.Tz, "0.00"), "N·m"));
        }
        Force("commanded", d.Commanded);
        Force("requested", d.Requested);
        Force("achieved", got);
        Force("residual", d.Allocation?.Residual);
        if (d.Allocation is { } a)
            wrench.Add(Row("allocation", $"{a.Reason} · {L("inspect.error")} {Show.N(a.NormalizedError * 100, "0.0")} %", warning: !a.Success || a.AuthorityLimited));
        this[InspectLink.Wrench].Show(d.Allocation is null ? LinkState.Partial : LinkState.Reported, wrench, L("inspect.frame.body"));

        // Actuators
        bool noActuators = Missing("Thrusters");
        this[InspectLink.Actuators].Show(noActuators ? LinkState.Pending : LinkState.Reported,
        [
            .. d.Thrusters.Select(t => new InspectRow(t.Id, $"{Show.N(t.Command * 100, "0.0")} % · {Show.N(t.ThrustN, "0.0")} N" + (t.Healthy ? "" : " · " + L("inspect.failed")), "", !t.Healthy || Math.Abs(t.Command) >= SimulationScene.SaturatedCommand)),
            .. noActuators ? [] : new[] { Row("saturation", Show.N(d.SaturationRatio * 100, "0"), "%") }, .. d.Sail is { } sail ? new[] { Row("rudder", Show.N(sail.RudderDeg, "0.0"), "°"), Row("wind", Show.N(sail.WindNorthMps, "0.0"), "m/s") } : []
        ], noActuators ? "" : L("inspect.actuatorNote"));

        // hydrust-host
        this[InspectLink.Execution].Show(integrated ? LinkState.Reported : LinkState.NotInThisMode, i is null ? [] :
        [
            Row("pids", $"{i.RuntimePid} → {i.HydRustPid}"), Row("commands", i.HydRustCommands?.ToString(CultureInfo.InvariantCulture) ?? "—"), Row("channels", i.Channels?.ToString(CultureInfo.InvariantCulture) ?? "—"),
            Row("fault", $"{YesNo(i.FaultLatched)} · {i.Reason}", warning: i.FaultLatched == true), Row("neutral", YesNo(i.Neutralized)), Row("step", Show.N(i.StepNanoseconds / 1000.0, "0.0"), "µs"),
            Row("allocatorCalls", i.CSharpAllocatorCalls?.ToString(CultureInfo.InvariantCulture) ?? "—"), Row("physicalOutputs", i.PhysicalOutputs?.ToString(CultureInfo.InvariantCulture) ?? "—")
        ], integrated ? "" : L("inspect.standalone"));

        // Plant state after this tick
        var before = index > 0 ? run[index - 1] : null;
        this[InspectLink.Result].Show(LinkState.Reported,
        [
            Row("position", W(s.Position.X, s.Position.Y, s.Position.Z, "0.000"), "m"), Row("moved", before is null ? "—" : Show.N(SimulationRun.Distance(s.Position, before.Position) * 1000, "0.0"), "mm"),
            Row("attitude", $"{(Missing("Roll") ? "—" : Show.N(s.RollDeg, "0.0"))}, {(Missing("Pitch") ? "—" : Show.N(s.PitchDeg, "0.0"))}, {Show.N(s.YawDeg, "0.0")}", "°"),
            Row("velocity", W(d.VelocityWorldMps.X, d.VelocityWorldMps.Y, d.VelocityWorldMps.Z, "0.000"), "m/s"), Row("energy", Show.N(d.Energy?.TotalWh, "0.000"), "Wh")
        ], L("inspect.frame.world"));
    }

    private static IEnumerable<InspectRow> Measured(SilMeasurementV1? m)
    {
        if (m is null) yield break;
        if (m.PositionM is { } p) yield return Row("m.position", W(p.X, p.Y, p.Z, "0.00"), "m · " + m.Frame);
        if (m.AttitudeDeg is { } a) yield return Row("m.attitude", W(a.X, a.Y, a.Z), "° · " + m.Frame);
        if (m.AccelerationMps2 is { } g) yield return Row("m.acceleration", W(g.X, g.Y, g.Z, "0.00"), "m/s² · " + m.Frame);
        if (m.AngularVelocityDegSec is { } w) yield return Row("m.rate", W(w.X, w.Y, w.Z), "°/s · " + m.Frame);
        if (m.DepthM is { } depth) yield return Row("m.depth", Show.N(depth), "m");
        if (m.PressureKPa is { } pressure) yield return Row("m.pressure", Show.N(pressure), "kPa");
        if (m.AltitudeM is { } altitude) yield return Row("m.altitude", Show.N(altitude), "m");
        if (m.Scan is { } scan) yield return Row("m.scan", $"{scan.RangesM.Count(r => r != null)} / {scan.RangesM.Length} · min {Show.N(scan.RangesM.Min())}", "m · " + m.Frame);
    }
}

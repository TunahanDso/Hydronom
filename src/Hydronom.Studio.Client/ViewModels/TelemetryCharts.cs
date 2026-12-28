using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>One plotted quantity. A sample without the quantity returns null and leaves a gap.</summary>
public sealed record TelemetrySeries(string Name, bool NameIsKey, Func<SimulationRun, int, double?> Read, bool WrapsAt360 = false)
{
    public string Label => NameIsKey ? Localizer.Instance[Name] : Name;
}

/// <summary>Time range that all charts share. Null bounds show the whole run.</summary>
public sealed class ChartWindow
{
    private const double MinimumSeconds = 0.5;
    public double From { get; private set; }
    public double? To { get; private set; }
    public event Action? Changed;

    public (double From, double To) Within(double end) => To is { } to && From < end ? (From, Math.Min(to, Math.Max(end, From + MinimumSeconds))) : (0, end);

    /// <summary>Scales the range around a time. Zooming out past the run shows all of it again.</summary>
    public void Zoom(double around, double factor, double end)
    {
        var (from, to) = Within(end);
        double span = Math.Max(MinimumSeconds, (to - from) * factor);
        if (span >= end) { Reset(); return; }
        double start = Math.Clamp(around - (around - from) / Math.Max(1e-9, to - from) * span, 0, end - span);
        (From, To) = (start, start + span);
        Changed?.Invoke();
    }

    public void Pan(double seconds, double end)
    {
        if (To is null) return;
        var (from, to) = Within(end);
        double start = Math.Clamp(from + seconds, 0, Math.Max(0, end - (to - from)));
        (From, To) = (start, start + to - from);
        Changed?.Invoke();
    }

    public void Reset()
    {
        if (To is null) return;
        (From, To) = (0, null);
        Changed?.Invoke();
    }
}

public sealed record TelemetryChartModel(string TitleKey, IReadOnlyList<TelemetrySeries> Series)
{
    public const int MaxSeries = 4;
    /// <summary>Charts that a new installation shows.</summary>
    public static readonly IReadOnlyList<string> DefaultKeys = ["chart.speed", "chart.position", "chart.attitude", "chart.thrust", "chart.estimateError"];
    public string Title => Localizer.Instance[TitleKey] + (Group > 0 ? $" · {Group + 1}" : "");

    public static IReadOnlyList<TelemetryChartModel> For(VehicleProfileSummary? vehicle)
    {
        static TelemetrySeries Line(string name, Func<SilObservationV1, double?> read, bool wraps = false) => new(name, name.StartsWith("series.", StringComparison.Ordinal), (run, i) => read(run[i]), wraps);
        static TelemetrySeries Run(string name, Func<SimulationRun, int, double?> read) => new(name, name.StartsWith("series.", StringComparison.Ordinal), read);
        static TelemetrySeries[] Axes(Func<SilObservationV1, Vector3SiV1?> read) => [Line("X", s => read(s)?.X), Line("Y", s => read(s)?.Y), Line("Z", s => read(s)?.Z)];

        static bool Told(SilObservationV1 s, string quantity) => s.Detail?.Unreported?.Contains(quantity) != true;

        var thrusters = vehicle?.Actuators ?? [];
        string Short(string id) => id.EndsWith("_thruster", StringComparison.Ordinal) ? id[..^9] : id.StartsWith("thruster_", StringComparison.Ordinal) ? id[9..] : id;
        // More actuators than colours are shown in groups, so that every line keeps its own colour.
        var thrust = thrusters.Count == 0
            ? [new TelemetryChartModel("chart.thrust", [Line("series.peak", s => s.Detail?.Thrusters is { Length: > 0 } t ? t.Max(x => Math.Abs(x.ThrustN)) : null)])]
            : thrusters.Chunk(MaxSeries).Select((group, i) => new TelemetryChartModel("chart.thrust", group.Select(t =>
                Line(Short(t.Id), s => s.Detail is { } d ? Array.Find(d.Thrusters, x => x.Id == t.Id)?.ThrustN : null)).ToArray()) { Group = i }).ToArray();
        return
        [
            new("chart.speed", [Line("series.speed", s => s.Detail is { } d ? SimulationRun.Speed(d) : null)]),
            new("chart.position", Axes(s => s.Position)),
            new("chart.attitude", [Line("series.roll", s => Told(s, "Roll") ? s.RollDeg : null), Line("series.pitch", s => Told(s, "Pitch") ? s.PitchDeg : null), Line("series.yaw", s => s.YawDeg, true)]),
            new("chart.velocity", Axes(s => s.Detail?.VelocityWorldMps)),
            new("chart.rates", Axes(s => s.Detail?.AngularVelocityDegSec)),
            new("chart.targetXy",
            [
                Run("series.targetX", (r, i) => Target(r, i, vertical: false)?.X), Line("series.estimateX", s => s.Detail?.Estimate?.Position.X),
                Run("series.targetY", (r, i) => Target(r, i, vertical: false)?.Y), Line("series.estimateY", s => s.Detail?.Estimate?.Position.Y)
            ]),
            new("chart.targetZ", [Run("series.targetZ", (r, i) => Target(r, i, vertical: true)?.Z), Line("series.estimateZ", s => s.Detail?.Estimate?.Position.Z)]),
            new("chart.crossTrack", [Run("series.crossTrack", CrossTrack)]),
            new("chart.effort",
            [
                Line("series.command", s => s.Detail?.Thrusters is { Length: > 0 } t ? t.Average(x => Math.Abs(x.Command)) * 100 : null),
                Line("series.saturation", s => s.Detail?.SaturationRatio * 100)
            ]),
            new("chart.force", Axes(s => s.Detail?.ForceBodyN)),
            new("chart.wrenchX", [Line("series.requestedF", s => s.Detail?.Requested?.Fx), Line("series.achievedF", s => s.Detail is { } d ? d.ForceBodyN.X : null)]),
            new("chart.wrenchZ", [Line("series.requestedF", s => s.Detail?.Requested?.Fz), Line("series.achievedF", s => s.Detail is { } d ? d.ForceBodyN.Z : null)]),
            new("chart.wrenchYaw", [Line("series.requestedT", s => s.Detail?.Requested?.Tz), Line("series.achievedT", s => s.Detail is { } d ? d.TorqueBodyNm.Z : null)]),
            new("chart.torque", Axes(s => s.Detail?.TorqueBodyNm)),
            .. thrust,
            new("chart.rudder", [Line("series.rudder", s => s.Detail?.Sail?.RudderDeg)]),
            new("chart.energy",
            [
                Line("series.propulsion", s => s.Detail?.Energy?.PropulsionWh), Line("series.servo", s => s.Detail?.Energy?.ServoWh),
                Line("series.avionics", s => s.Detail?.Energy?.AvionicsWh)
            ]),
            new("chart.confidence", [Line("series.confidence", s => s.Detail?.Gate?.Confidence * 100)]),
            new("chart.estimateError", [Line("series.estimate", s => s.Detail?.Estimate is { } e ? SimulationRun.Distance(e.Position, s.Position) : null)]),
            new("chart.yawError",
            [
                Line("series.estimate", s => s.Detail?.Estimate is { } e ? Math.Abs(Math.IEEERemainder(e.YawDeg - s.YawDeg, 360)) : null),
                Run("series.twinError", (r, i) => r[i].Detail?.Twin is { } t && Plant(r, i, t) is { } p ? Math.Abs(Math.IEEERemainder(t.YawDeg - p.YawDeg, 360)) : null)
            ]),
            new("chart.depthError",
            [
                Line("series.estimate", s => s.Detail?.Estimate is { } e ? Math.Abs(e.Position.Z - s.Position.Z) : null),
                Run("series.twinError", (r, i) => r[i].Detail?.Twin is { } t && Plant(r, i, t) is { } p ? Math.Abs(t.Position.Z - p.Position.Z) : null)
            ]),
            new("chart.sensorAge", Sensors(vehicle)),
            new("chart.twinError", [Run("series.twinError", TwinError), Line("series.twinBound", s => s.Detail?.Twin is { PositionStdM: > 0 } t ? t.PositionStdM * 2 : null)])
        ];
    }

    /// <summary>Number of the actuator group in a repeated chart.</summary>
    public int Group { get; init; }

    /// <summary>The twin state is compared with the recorded plant position at the twin's own time.</summary>
    public static double? TwinError(SimulationRun run, int index) =>
        run[index].Detail?.Twin is { } t && Plant(run, index, t) is { } plant ? SimulationRun.Distance(t.Position, plant.Position) : null;

    private static SilObservationV1? Plant(SimulationRun run, int index, SilTwinStateV1 t) => t.Seconds <= run[index].Seconds + 1e-6 && t.Seconds >= run[0].Seconds ? run.Sample(t.Seconds) : null;

    /// <summary>Age of the last measurement of each kind of sensor, in milliseconds.</summary>
    private static TelemetrySeries[] Sensors(VehicleProfileSummary? vehicle) => new[] { "Imu", "Gps", "Depth", "Lidar" }.Select(kind => new TelemetrySeries(kind, false,
        (run, i) => run[i].Detail?.Sensors is { } all && Array.Find(all, q => q.Kind == kind)?.SampleSeconds is { } at ? (run[i].Seconds - at) * 1000 : null)).ToArray();

    private static SilLegV2? ActiveLeg(SimulationRun run, int index) =>
        run[index].Detail?.Task is { Completed: false } task && task.WaypointIndex >= 0 && task.WaypointIndex < run.Mission.Legs.Length ? run.Mission.Legs[task.WaypointIndex] : null;

    /// <summary>Target of the active leg. A vertical leg has no horizontal target.</summary>
    private static SilLegV2? Target(SimulationRun run, int index, bool vertical) => ActiveLeg(run, index) is { } leg && (vertical || !leg.IsVertical) ? leg : null;

    /// <summary>
    /// Horizontal distance of the true position from the line between the last horizontal target and the active one. Positive is left of the track.
    /// Studio computes it from the recording; the Runtime does not report it.
    /// </summary>
    public static double? CrossTrack(SimulationRun run, int index)
    {
        if (Target(run, index, vertical: false) is not { } to) return null;
        var from = run.Mission.Legs.Take(run[index].Detail!.Task.WaypointIndex).LastOrDefault(l => !l.IsVertical);
        double x0 = from?.X ?? run[0].Position.X, y0 = from?.Y ?? run[0].Position.Y, dx = to.X - x0, dy = to.Y - y0, length = Math.Sqrt(dx * dx + dy * dy);
        var p = run[index].Position;
        return length < 1e-6 ? null : (dx * (p.Y - y0) - dy * (p.X - x0)) / length;
    }
}

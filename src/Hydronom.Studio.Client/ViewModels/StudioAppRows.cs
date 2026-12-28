using System.Collections.ObjectModel;
using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>A labelled read-out. The label follows the language; the value is replaced in place.</summary>
public sealed class ValueRow(string labelKey, string value = "—", string unit = "") : ObservableObject
{
    private string _value = value, _unit = unit;
    public string LabelKey { get; } = labelKey;
    public string Label => Localizer.Instance[LabelKey];
    public string Value { get => _value; set => Set(ref _value, value); }
    public string Unit { get => _unit; set => Set(ref _unit, value); }
    public void Relabel() => Raise(nameof(Label));
}

public sealed record ValueGroup(string TitleKey, IReadOnlyList<ValueRow> Rows)
{
    public string Title => Localizer.Instance[TitleKey];
}

public sealed record LegKindOption(SilLegKindV2 Kind)
{
    public string Label => Localizer.Instance["leg." + Kind];
    public override string ToString() => Label;
}

public sealed class WaypointRow(int number, MissionPoint value, Action<WaypointRow> changed) : ObservableObject
{
    private MissionPoint _value = value;
    public MissionPoint Value => _value;
    public int Number { get; } = number;
    public double X { get => _value.X; set => Change(_value with { X = value }); }
    public double Y { get => _value.Y; set => Change(_value with { Y = value }); }
    public double Z { get => _value.Z; set => Change(_value with { Z = value }); }
    public double HoldSeconds { get => _value.HoldSeconds; set => Change(_value with { HoldSeconds = Math.Clamp(value, 0, SilLegV2.MaxHoldSeconds) }); }
    public IReadOnlyList<LegKindOption> Kinds { get; } = Enum.GetValues<SilLegKindV2>().Select(k => new LegKindOption(k)).ToArray();
    public LegKindOption Kind { get => new(_value.Kind); set { if (value != null) Change(_value with { Kind = value.Kind }); } }
    public bool HasPlanarTarget => _value.Kind == SilLegKindV2.Waypoint;
    public string Summary => (HasPlanarTarget ? $"{Show.N(X)}, {Show.N(Y)}, " : "Z ") + Show.N(Z) + " m" + (HoldSeconds > 0 ? $" · {Show.N(HoldSeconds, "0.#")} s" : "");

    private void Change(MissionPoint next)
    {
        if (next == _value || !double.IsFinite(next.X + next.Y + next.Z + next.HoldSeconds)) return;
        _value = next;
        changed(this);
        RaiseAll();
    }

    internal void Load(MissionPoint value)
    {
        if (value == _value) return;
        _value = value;
        RaiseAll();
    }

    internal void RaiseAll() { foreach (string n in new[] { nameof(X), nameof(Y), nameof(Z), nameof(HoldSeconds), nameof(Kind), nameof(HasPlanarTarget), nameof(Summary) }) Raise(n); }
}

/// <summary>What the Runtime's gate rules say about one kind of leg for the selected vehicle.</summary>
public sealed record LegSupportRow(SilLegSupportV2 Value)
{
    public string Kind => Localizer.Instance["leg." + Value.Kind];
    public bool Supported => Value.Supported;
    public string Reason => string.Join(", ", Value.Reason.Split(", ").Select(r => Localizer.Instance.Find("support." + r) ?? r));
}

public sealed class ObstacleRow(SilObstacleV1 value, Action<ObstacleRow> changed) : ObservableObject
{
    private SilObstacleV1 _value = value;
    public SilObstacleV1 Value => _value;
    public string Id => _value.Id;
    public double X { get => _value.X; set => Change(_value with { X = value }); }
    public double Y { get => _value.Y; set => Change(_value with { Y = value }); }
    public double RadiusM { get => _value.RadiusM; set => Change(_value with { RadiusM = value }); }

    private void Change(SilObstacleV1 next)
    {
        if (next == _value || !double.IsFinite(next.X + next.Y + next.RadiusM)) return;
        _value = next;
        changed(this);
    }

    internal void Load(SilObstacleV1 value)
    {
        if (value == _value) return;
        _value = value;
        Raise(nameof(X)); Raise(nameof(Y)); Raise(nameof(RadiusM));
    }
}

public enum LogLevel { Info, Warning, Error }

public sealed record LogEntry(string Time, LogLevel Level, string Text)
{
    public bool IsWarning => Level == LogLevel.Warning;
    public bool IsError => Level == LogLevel.Error;
}

public enum StudioNodeKind { Project, Vehicle, Folder, Device, Waypoint, Obstacle, Environment, Recording }

public sealed class StudioTreeNode(StudioNodeKind kind, string title, object? payload = null) : ObservableObject
{
    private bool _expanded = true, _selected;
    public StudioNodeKind Kind { get; } = kind;
    public string Title { get; } = title;
    public object? Payload { get; } = payload;
    public string Detail { get; init; } = "";
    public ObservableCollection<StudioTreeNode> Children { get; } = [];
    public bool IsExpanded { get => _expanded; set => Set(ref _expanded, value); }
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

public sealed record RecordingRow(SimulationRunArchive.Entry Entry)
{
    public string Title => Entry.Manifest is { } m ? $"{m.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {m.ProfileId}" : Path.GetFileName(Entry.Directory);
    public string ShortTitle => Entry.Manifest is { } m ? $"{m.StartedUtc.ToLocalTime():MM-dd HH:mm:ss}" : Path.GetFileName(Entry.Directory);
    public string Detail => Entry.Manifest is { } m
        ? $"{Localizer.Instance["result." + m.Result.Outcome]} · " + Localizer.Instance.Format("rec.columns", m.Result.SimulatedSeconds, m.Result.WaypointsReached, m.Result.WaypointCount)
        : Entry.Error ?? "";
    public bool CanOpen => Entry.Manifest != null;
    public bool Completed => Entry.Manifest?.Result.Outcome == SimulationOutcome.MissionCompleted;
}

/// <summary>One plotted quantity. A sample without the quantity returns null and leaves a gap.</summary>
public sealed record TelemetrySeries(string Name, bool NameIsKey, Func<SimulationRun, int, double?> Read, bool WrapsAt360 = false)
{
    public string Label => NameIsKey ? Localizer.Instance[Name] : Name;
}

public sealed record TelemetryChartModel(string TitleKey, IReadOnlyList<TelemetrySeries> Series)
{
    public const int MaxSeries = 4;
    public string Title => Localizer.Instance[TitleKey];

    public static IReadOnlyList<TelemetryChartModel> For(VehicleProfileSummary? vehicle)
    {
        static TelemetrySeries Line(string name, bool key, Func<SilObservationV1, double?> read, bool wraps = false) => new(name, key, (run, i) => read(run[i]), wraps);
        var thrusters = vehicle?.Actuators ?? [];
        var thrust = thrusters.Count is > 0 and <= MaxSeries
            ? new TelemetryChartModel("chart.thrust", thrusters.Select((t, slot) =>
                Line(t.Id.EndsWith("_thruster", StringComparison.Ordinal) ? t.Id[..^9] : t.Id, false, s => s.Detail is { } d ? Array.Find(d.Thrusters, x => x.Id == t.Id)?.ThrustN : null)).ToArray())
            : new TelemetryChartModel("chart.thrustPeak", [Line("series.peak", true, s => s.Detail?.Thrusters is { Length: > 0 } t ? t.Max(x => Math.Abs(x.ThrustN)) : null)]);
        return
        [
            new("chart.speed", [Line("series.speed", true, s => s.Detail is { } d ? SimulationRun.Speed(d) : null)]),
            new("chart.position", [Line("X", false, s => s.Position.X), Line("Y", false, s => s.Position.Y), Line("Z", false, s => s.Position.Z)]),
            new("chart.attitude", [Line("series.roll", true, s => s.RollDeg), Line("series.pitch", true, s => s.PitchDeg), Line("series.yaw", true, s => s.YawDeg, true)]),
            thrust,
            new("chart.estimateError",
            [
                Line("series.estimate", true, s => s.Detail?.Estimate is { } e ? SimulationRun.Distance(e.Position, s.Position) : null),
                new("series.twin", true, (run, i) => TwinError(run, i))
            ])
        ];
    }

    /// <summary>The twin runs behind the plant, so it is compared with the recorded plant position at the twin's own time.</summary>
    public static double? TwinError(SimulationRun run, int index) =>
        run[index].Detail?.Twin is { } t && t.Seconds <= run[index].Seconds + 1e-6 && t.Seconds >= run[0].Seconds && run.Sample(t.Seconds) is { } plant
            ? SimulationRun.Distance(t.Position, plant.Position) : null;
}

internal static class Show
{
    public static string N(double v, string format = "0.00") => double.IsFinite(v) ? v.ToString(format, CultureInfo.InvariantCulture) : "—";
    public static string N(double? v, string format = "0.00") => v is { } x ? N(x, format) : "—";
    public static string V(Vector3SiV1 v, string format = "0.00") => $"{N(v.X, format)}, {N(v.Y, format)}, {N(v.Z, format)}";
}

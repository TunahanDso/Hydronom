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
    /// <summary>Zero leaves the arrival distance to the Runtime.</summary>
    public double ToleranceM { get => _value.ToleranceM ?? 0; set => Change(_value with { ToleranceM = value > 0 ? Math.Min(value, SilLegV2.MaxToleranceM) : null }); }
    public IReadOnlyList<LegKindOption> Kinds { get; } = Enum.GetValues<SilLegKindV2>().Select(k => new LegKindOption(k)).ToArray();
    public LegKindOption Kind { get => new(_value.Kind); set { if (value != null) Change(_value with { Kind = value.Kind }); } }
    public bool HasPlanarTarget => _value.Kind == SilLegKindV2.Waypoint;
    public string Summary => (HasPlanarTarget ? $"{Show.N(X)}, {Show.N(Y)}, " : "Z ") + Show.N(Z) + " m" + (HoldSeconds > 0 ? $" · {Show.N(HoldSeconds, "0.#")} s" : "") + (ToleranceM > 0 ? $" · ±{Show.N(ToleranceM)}" : "");

    private void Change(MissionPoint next)
    {
        if (next == _value || !double.IsFinite(next.X + next.Y + next.Z + next.HoldSeconds + (next.ToleranceM ?? 0))) return;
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

    internal void RaiseAll() { foreach (string n in new[] { nameof(X), nameof(Y), nameof(Z), nameof(HoldSeconds), nameof(ToleranceM), nameof(Kind), nameof(HasPlanarTarget), nameof(Summary) }) Raise(n); }
}

/// <summary>What the Runtime's gate rules say about one kind of leg for the selected vehicle.</summary>
public sealed record LegSupportRow(SilLegSupportV2 Value)
{
    public string Kind => Localizer.Instance["leg." + Value.Kind];
    public bool Supported => Value.Supported;
    public string Reason => string.Join(", ", Value.Reason.Split(", ").Select(r => Localizer.Instance.Find("support." + r) ?? r));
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
    public override string ToString() => Title; // Screen readers read this.
    public string Title => Entry.Manifest is { } m ? $"{m.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {m.ProfileId}" : Path.GetFileName(Entry.Directory);
    public string ShortTitle => Entry.Manifest is { } m ? $"{m.StartedUtc.ToLocalTime():MM-dd HH:mm:ss}" : Path.GetFileName(Entry.Directory);
    public string Detail => Entry.Manifest is { } m
        ? $"{Localizer.Instance["result." + m.Result.Outcome]} · " + Localizer.Instance.Format("rec.columns", m.Result.SimulatedSeconds, m.Result.WaypointsReached, m.Result.WaypointCount) + $" · {m.Request?.TwinMode ?? "Shadow"}" + (m.PartOf is null ? "" : $" · {Localizer.Instance["rec.part"]}")
        : Entry.Error ?? "";
    public bool CanOpen => Entry.Manifest != null;
    public bool Completed => Entry.Manifest?.Result.Outcome == SimulationOutcome.MissionCompleted;
}

internal static class Show
{
    public static string N(double v, string format = "0.00") => double.IsFinite(v) ? v.ToString(format, CultureInfo.InvariantCulture) : "—";
    public static string N(double? v, string format = "0.00") => v is { } x ? N(x, format) : "—";
    public static string V(Vector3SiV1 v, string format = "0.00") => $"{N(v.X, format)}, {N(v.Y, format)}, {N(v.Z, format)}";
}

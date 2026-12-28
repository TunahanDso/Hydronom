using System.Collections.ObjectModel;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

public enum TwinLayerKind { Truth, Estimate, Twin, Uncertainty, Forecast, Planned, Executed }

/// <summary>One comparable source. It is switched on its own, and says when the Runtime gave no data for it.</summary>
public sealed class TwinLayerRow(TwinLayerKind kind, string color, bool isOn, Action changed) : ObservableObject
{
    private bool _isOn = isOn, _available;
    private string _state = "", _reason = "";
    public TwinLayerKind Kind { get; } = kind;
    /// <summary>Colour of the layer in the picture.</summary>
    public string Color { get; } = color;
    public string Label => Localizer.Instance["twinLayer." + Kind];
    public string Hint => Localizer.Instance["twinLayer." + Kind + ".hint"];
    public bool IsOn { get => _isOn; set { if (Set(ref _isOn, value)) changed(); } }
    public bool IsAvailable { get => _available; private set => Set(ref _available, value); }
    public string State { get => _state; private set => Set(ref _state, value); }
    /// <summary>Why the layer is unavailable.</summary>
    public string Reason { get => _reason; private set => Set(ref _reason, value); }

    internal void Update(bool available, string state)
    {
        IsAvailable = available;
        State = Localizer.Instance[available ? state : "twinState.unavailable"];
        Reason = available ? "" : Localizer.Instance[state];
    }

    internal void Relabel() { Raise(nameof(Label)); Raise(nameof(Hint)); }
}

/// <summary>One quantity from the three sources, with the differences to the simulated truth.</summary>
public sealed class TwinCompareRow(string labelKey) : ObservableObject
{
    private string _truth = "—", _estimate = "—", _twin = "—";
    public string Label => Localizer.Instance[labelKey];
    public string Truth { get => _truth; set => Set(ref _truth, value); }
    public string Estimate { get => _estimate; set => Set(ref _estimate, value); }
    public string Twin { get => _twin; set => Set(ref _twin, value); }
    internal void Relabel() => Raise(nameof(Label));
}

/// <summary>
/// Compares simulation truth, estimated state and digital twin. It only reads recorded observations of the open run, so
/// nothing that it shows can reach the Runtime. A source without data stays unavailable; it is never replaced by another.
/// </summary>
public sealed class TwinWorkspaceViewModel : ObservableObject, ISceneSource
{
    public const string ModeDisabled = "Disabled", ModeShadow = "Shadow", ModeAdvisory = "PredictiveAdvisory";
    private readonly StudioAppViewModel _studio;
    private string _mode = "";

    public TwinWorkspaceViewModel(StudioAppViewModel studio)
    {
        _studio = studio;
        void Changed() => Raise(nameof(Layers));
        Rows =
        [
            new(TwinLayerKind.Truth, "#EDF0F2", true, Changed), new(TwinLayerKind.Estimate, "#FFE45C", true, Changed), new(TwinLayerKind.Twin, "#B36BF2", true, Changed),
            new(TwinLayerKind.Uncertainty, "#C785FA", true, Changed), new(TwinLayerKind.Forecast, "#93A1B1", true, Changed),
            new(TwinLayerKind.Planned, "#33DBCC", true, Changed), new(TwinLayerKind.Executed, "#478FFF", true, Changed)
        ];
        Camera.Select(ViewportCameraKind.Follow, 1);
        Camera.Zoom(4);
        Refresh();
    }

    public IReadOnlyList<TwinLayerRow> Rows { get; }
    public IReadOnlyList<TwinCompareRow> Compare { get; } = [.. new[] { "twinCompare.time", "twinCompare.x", "twinCompare.y", "twinCompare.z", "twinCompare.yaw", "twinCompare.speed", "twinCompare.difference", "twinCompare.depthError", "twinCompare.yawError", "twinCompare.speedError", "twinCompare.age", "twinCompare.std", "twinCompare.model" }.Select(k => new TwinCompareRow(k))];
    private TwinLayerRow this[TwinLayerKind kind] => Rows[(int)kind];

    // ---- Mode ------------------------------------------------------------------------------------------------
    /// <summary>Mode of the shown run: as reported by the twin, else as requested. Without a run, the mode of the next one.</summary>
    public string Mode => _studio.Run is { } run ? run.Count > 0 && run[run.IndexAt(_studio.Head.Seconds)].Detail?.Twin?.Mode is { } reported ? reported : run.Mission.TwinMode ?? ModeShadow : _studio.TwinMode;
    public bool IsOff => Mode == ModeDisabled;
    public bool IsShadow => Mode == ModeShadow;
    public bool IsAdvisory => Mode == ModeAdvisory;
    public string ModeText => Localizer.Instance.Find("twinMode." + Mode) ?? Mode;

    // ---- Scene -----------------------------------------------------------------------------------------------
    public ViewportCamera Camera { get; } = new();
    public ViewportAtmosphere Atmosphere => _studio.Atmosphere;
    public byte[]? VehicleModel => _studio.VehicleModel;
    public string EmptyText => Localizer.Instance["chart.empty"];
    /// <summary>Without observations there is nothing to compare, so no preview vehicle is shown.</summary>
    public StudioSceneFrame? NextFrame() => _studio.Run is { Count: > 0 } ? _studio.NextFrame() : null;

    public ViewportLayers Layers
    {
        get
        {
            ViewportLayers On(TwinLayerKind kind, ViewportLayers layer) => this[kind].IsOn ? layer : 0;
            return ViewportLayers.Obstacles | On(TwinLayerKind.Estimate, ViewportLayers.Estimate) | On(TwinLayerKind.Twin, ViewportLayers.Twin) |
                On(TwinLayerKind.Uncertainty, ViewportLayers.Uncertainty) | On(TwinLayerKind.Planned, ViewportLayers.Route) | On(TwinLayerKind.Executed, ViewportLayers.Trail) |
                On(TwinLayerKind.Forecast, ViewportLayers.Forecast) | (this[TwinLayerKind.Truth].IsOn ? 0 : ViewportLayers.HideTruth);
        }
    }

    /// <summary>Reads the shown time again.</summary>
    public void Refresh()
    {
        var run = _studio.Run is { Count: > 0 } r ? r : null;
        int index = run?.IndexAt(_studio.Head.Seconds) ?? 0;
        var s = run?[index];
        var (estimate, twin) = (s?.Detail?.Estimate, s?.Detail?.Twin);
        string missing = run is null ? "twinState.noRun" : "twinState.notReported";
        void Put(TwinLayerKind kind, bool available, string state = "twinState.available", string? absent = null) => this[kind].Update(available, available ? state : absent ?? missing);
        Put(TwinLayerKind.Truth, s != null);
        Put(TwinLayerKind.Estimate, estimate != null);
        string? off = run != null && IsOff ? "twinState.off" : null;
        Put(TwinLayerKind.Twin, twin != null, twin?.IsFresh == false ? "twinState.stale" : "twinState.available", off);
        Put(TwinLayerKind.Uncertainty, twin is { PositionStdM: > 0 }, absent: off);
        Put(TwinLayerKind.Forecast, s?.Detail?.Forecasts is { Length: > 0 }, absent: off ?? "twinState.noForecast");
        Put(TwinLayerKind.Planned, _studio.Project?.Waypoints.Count > 0 || run?.Mission.Legs.Length > 0, absent: "twinState.noMission");
        Put(TwinLayerKind.Executed, run is { Count: > 1 });

        var plant = run != null && twin != null && twin.Seconds >= run[0].Seconds && twin.Seconds <= s!.Seconds + 1e-6 ? run.Sample(twin.Seconds) : null;
        void Row(int i, string truth, string est, string tw) { Compare[i].Truth = truth; Compare[i].Estimate = est; Compare[i].Twin = tw; }
        Row(0, Show.N(s?.Seconds), estimate is null ? "—" : Show.N(s?.Seconds), Show.N(twin?.Seconds));
        Row(1, Show.N(s?.Position.X, "0.000"), Show.N(estimate?.Position.X, "0.000"), Show.N(twin?.Position.X, "0.000"));
        Row(2, Show.N(s?.Position.Y, "0.000"), Show.N(estimate?.Position.Y, "0.000"), Show.N(twin?.Position.Y, "0.000"));
        Row(3, Show.N(s?.Position.Z, "0.000"), Show.N(estimate?.Position.Z, "0.000"), Show.N(twin?.Position.Z, "0.000"));
        Row(4, Show.N(s?.YawDeg), Show.N(estimate?.YawDeg), Show.N(twin?.YawDeg));
        Row(5, s?.Detail is { } d ? Show.N(SimulationRun.Speed(d)) : "—", estimate is null ? "—" : Show.N(SimulationRun.Length(estimate.VelocityMps)), "—");
        Row(6, "—", estimate is null ? "—" : Show.N(SimulationRun.Distance(estimate.Position, s!.Position), "0.000"), plant is null ? "—" : Show.N(SimulationRun.Distance(twin!.Position, plant.Position), "0.000"));
        // Each source is compared with the plant at its own time.
        Row(7, "—", Show.N(estimate is null ? null : Math.Abs(estimate.Position.Z - s!.Position.Z), "0.000"), Show.N(plant is null ? null : Math.Abs(twin!.Position.Z - plant.Position.Z), "0.000"));
        Row(8, "—", Show.N(estimate is null ? null : Math.Abs(Math.IEEERemainder(estimate.YawDeg - s!.YawDeg, 360))), Show.N(plant is null ? null : Math.Abs(Math.IEEERemainder(twin!.YawDeg - plant.YawDeg, 360))));
        Row(9, "—", Show.N(estimate is null || s?.Detail is null ? null : Math.Abs(SimulationRun.Length(estimate.VelocityMps) - SimulationRun.Speed(s.Detail)), "0.000"), "—");
        Row(10, "—", "—", Show.N(s?.Seconds - twin?.Seconds, "0.000"));
        Row(11, "—", "—", Show.N(twin?.PositionStdM, "0.000"));
        Row(12, "—", "—", twin?.ModelHash is { Length: > 7 } hash ? hash[..7] : "—");
        BuildForecast(run, s);
        if (_mode == Mode) return;
        _mode = Mode;
        RaiseMode();
    }

    // ---- Forecast --------------------------------------------------------------------------------------------
    private IReadOnlyList<InspectRow> _forecast = [];
    /// <summary>Errors of forecasts whose target time was reached at the shown time.</summary>
    public IReadOnlyList<InspectRow> Forecast { get => _forecast; private set { if (!_forecast.SequenceEqual(value)) Set(ref _forecast, value); } }

    private void BuildForecast(SimulationRun? run, SilObservationV1? s)
    {
        static InspectRow Line(string key, string value, string unit = "") => new(Localizer.Instance["forecast." + key], value, unit);
        if (run is null || s is null) { Forecast = []; return; }
        if (!run.HasForecasts) { Forecast = [Line("state", "PENDING_RUNTIME_DATA")]; return; }
        var done = ForecastEvaluation.Of(run, s.Seconds);
        var last = done.Count > 0 ? done[^1] : null;
        Forecast =
        [
            Line("compared", done.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)), Line("made", Show.N(last?.Forecast.CreatedSeconds), "s"), Line("target", Show.N(last?.Forecast.TargetSeconds), "s"),
            Line("horizon", Show.N(last?.HorizonSeconds), "s"), Line("error", Show.N(last?.PositionErrorM, "0.000"), "m"), Line("rmse", Show.N(done.Count == 0 ? null : Math.Sqrt(done.Average(e => e.PositionErrorM * e.PositionErrorM)), "0.000"), "m"),
            Line("yaw", Show.N(last?.YawErrorDeg), "°"), Line("speed", Show.N(last?.SpeedErrorMps, "0.000"), "m/s"), Line("depth", Show.N(last?.DepthErrorM, "0.000"), "m"),
            Line("model", last is null ? "—" : $"{last.Forecast.Model} {last.Forecast.ModelVersion}"), Line("confidence", Show.N(last?.Forecast.Confidence * 100, "0"), "%")
        ];
    }

    private void RaiseMode() { foreach (string n in new[] { nameof(Mode), nameof(ModeText), nameof(IsOff), nameof(IsShadow), nameof(IsAdvisory) }) Raise(n); }

    internal void Relabel()
    {
        foreach (var row in Rows) row.Relabel();
        foreach (var row in Compare) row.Relabel();
        RaiseMode();
        Refresh();
    }
}

/// <summary>Shows the same scene through a camera of its own.</summary>
public sealed class SecondView(ISceneSource main) : ISceneSource
{
    public ViewportCamera Camera { get; } = new();
    public ViewportAtmosphere Atmosphere => main.Atmosphere;
    public ViewportLayers Layers => main.Layers;
    public byte[]? VehicleModel => main.VehicleModel;
    public string EmptyText => main.EmptyText;
    public StudioSceneFrame? NextFrame() => main.NextFrame();
}

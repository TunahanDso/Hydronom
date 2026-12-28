using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

/// <param name="Color">Colour of the vector in the picture.</param>
/// <param name="Frame">Axes of the vector and what the value is: model output, derived or measured.</param>
public sealed record LegendRow(string Color, string Name, string Value, string Unit, string Frame, bool IsMissing = false);

/// <summary>Names every vector of the shown engineering layers with its magnitude, unit and frame. A layer without data says so.</summary>
public static class SceneLegend
{
    // The same colours as in overlay.rs of the renderer.
    private const string Thrust = "#FA852E", Limit = "#FF3D33", Achieved = "#FFCC40", Requested = "#8CD9FF", Velocity = "#73F266", Wind = "#EBF0F7", Apparent = "#FA9EDB", Current = "#4D8CFF",
        Measured = "#59FF9E", Forecast = "#99ADC7", Axes = "#93A1B1";

    public static IReadOnlyList<LegendRow> Build(SimulationRun? run, double seconds, ViewportLayers layers)
    {
        if (run is not { Count: > 0 } || run[run.IndexAt(seconds)] is not { Detail: { } d } s) return [];
        var rows = new List<LegendRow>();
        void Add(string color, string key, double? value, string unit, string frame) => rows.Add(value is { } v
            ? new(color, L("legend." + key), Show.N(v), unit, L("legend.frame." + frame)) : new(color, L("legend." + key), "PENDING_RUNTIME_DATA", "", "", true));
        void None(string color, string key, string why) => rows.Add(new(color, L("legend." + key), L("legend." + why), "", ""));
        static double Size(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);

        if (layers.HasFlag(ViewportLayers.Forces))
        {
            if (d.Unreported?.Contains("Thrusters") == true) Add(Thrust, "thrust", null, "", "");
            else foreach (var t in d.Thrusters)
                rows.Add(new(!t.Healthy || Math.Abs(t.Command) >= SimulationScene.SaturatedCommand ? Limit : Thrust, t.Id, Show.N(t.ThrustN, "0.0"), "N", L(t.Healthy ? "legend.frame.mount" : "inspect.failed"), !t.Healthy));
        }
        if (layers.HasFlag(ViewportLayers.Wrench))
        {
            Add(Requested, "requestedForce", d.Requested is { Fx: { } x, Fy: { } y, Fz: { } z } ? Size(x, y, z) : null, "N", "body");
            Add(Achieved, "achievedForce", SimulationRun.Length(d.ForceBodyN), "N", "body");
            Add(Requested, "requestedTorque", d.Requested is { Tz: { } tz } w ? Size(w.Tx ?? 0, w.Ty ?? 0, tz) : null, "N·m", "body");
            Add(Achieved, "achievedTorque", SimulationRun.Length(d.TorqueBodyNm), "N·m", "body");
        }
        if (layers.HasFlag(ViewportLayers.Velocity)) Add(Velocity, "velocity", SimulationRun.Speed(d), "m/s", "world");
        if (layers.HasFlag(ViewportLayers.Flow))
        {
            double north = d.Sail?.WindNorthMps ?? run.Mission.Environment?.WindNorthMps ?? 0;
            var (east, up) = (run.Mission.Environment?.CurrentEastMps ?? 0, run.Mission.Environment?.CurrentNorthMps ?? 0);
            if (north == 0 && east == 0 && up == 0) None(Wind, "wind", "calm");
            if (north != 0)
            {
                Add(Wind, "wind", Math.Abs(north), "m/s", "input");
                Add(Apparent, "apparent", Size(d.VelocityWorldMps.X, north - d.VelocityWorldMps.Y, d.VelocityWorldMps.Z), "m/s", "derived");
            }
            if (east != 0 || up != 0) Add(Current, "current", Size(east, up, 0), "m/s", "input");
        }
        if (layers.HasFlag(ViewportLayers.Measurements))
        {
            var with = (d.Sensors ?? []).Where(q => q.Measurement is { } m && (m.PositionM != null || m.Scan != null)).ToArray();
            if (with.Length == 0) Add(Measured, "measurement", null, "", "");
            foreach (var q in with) rows.Add(new(Measured, q.Id, Show.N((s.Seconds - q.Measurement!.Seconds) * 1000, "0"), "ms", L("legend.frame.age")));
        }
        if (layers.HasFlag(ViewportLayers.Forecast)) Add(Forecast, "forecast", d.Forecasts is { Length: > 0 } f ? f.Max(q => q.TargetSeconds) - s.Seconds : null, "s", "ahead");
        if (rows.Count > 0 && (layers & (ViewportLayers.Axes | ViewportLayers.WorldAxes)) != 0) rows.Add(new(Axes, L("legend.axes"), L("legend.axesColors"), "", ""));
        return rows;
    }

    private static string L(string key) => Localizer.Instance[key];
}

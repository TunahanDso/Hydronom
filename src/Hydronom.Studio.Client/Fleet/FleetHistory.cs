using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Fleet;

/// <summary>What the charts and trails need of every frame of one vehicle. A value that no frame reported is NaN, never zero.</summary>
public sealed class FleetTrack(string id)
{
    public string Id { get; } = id;
    public List<double> X { get; } = [];
    public List<double> Y { get; } = [];
    public List<double> Z { get; } = [];
    public List<double> SpeedMps { get; } = [];
    public List<double> EnergyPercent { get; } = [];
    public List<double> PowerW { get; } = [];
    public List<double> EstimateErrorM { get; } = [];
    public List<double> CrossTrackM { get; } = [];
    public List<double> TwinErrorM { get; } = [];
    public List<double> Saturation { get; } = [];
    public List<double> ComputeMs { get; } = [];

    internal void Add(FleetVehicleFrameV1? v)
    {
        var d = v?.Detail;
        X.Add(v?.Position.X ?? double.NaN);
        Y.Add(v?.Position.Y ?? double.NaN);
        Z.Add(v?.Position.Z ?? double.NaN);
        SpeedMps.Add(v is null ? double.NaN : Math.Sqrt(v.Velocity.X * v.Velocity.X + v.Velocity.Y * v.Velocity.Y + v.Velocity.Z * v.Velocity.Z));
        EnergyPercent.Add(d is { Energy.InitialWh: > 0 } ? 100 * d.Energy.RemainingWh / d.Energy.InitialWh : double.NaN);
        PowerW.Add(d?.PowerW ?? double.NaN);
        EstimateErrorM.Add(v?.EstimateErrorM ?? double.NaN);
        CrossTrackM.Add(v?.CrossTrackM ?? double.NaN);
        TwinErrorM.Add(d?.Twin.LastErrorM ?? double.NaN);
        Saturation.Add(d is null ? double.NaN : 100 * d.Saturation);
        ComputeMs.Add(d?.ComputeMs ?? double.NaN);
    }
}

public enum FleetMetric { Energy, Speed, Height, EstimateError, CrossTrack, TwinError, Power, Saturation, Compute }

/// <summary>Columns of an operation for charts, trails and the event list. It grows during a live run and is complete after loading a record.</summary>
public sealed class FleetHistory(FleetSceneV1 scene)
{
    public List<double> T { get; } = [];
    public IReadOnlyList<FleetTrack> Tracks { get; } = scene.Vehicles.Select(v => new FleetTrack(v.Id)).ToArray();
    public List<FleetEventV1> Events { get; } = [];
    public List<(double T, string Phase)> Phases { get; } = [];
    public double EndSeconds => T.Count > 0 ? T[^1] : 0;

    public void Add(FleetFrameV1 frame)
    {
        if (T.Count > 0 && frame.T <= T[^1]) return;
        T.Add(frame.T);
        foreach (var track in Tracks) track.Add(Array.Find(frame.Vehicles, v => v.Id == track.Id));
        if (Phases.Count == 0 || Phases[^1].Phase != frame.Phase) Phases.Add((frame.T, frame.Phase));
    }

    /// <summary>Index of the last frame at or before a time, or -1.</summary>
    public int IndexAt(double t)
    {
        int i = T.BinarySearch(t);
        return i >= 0 ? i : ~i - 1;
    }

    public static IReadOnlyList<double> Column(FleetTrack track, FleetMetric metric) => metric switch
    {
        FleetMetric.Energy => track.EnergyPercent, FleetMetric.Speed => track.SpeedMps, FleetMetric.Height => track.Z, FleetMetric.EstimateError => track.EstimateErrorM,
        FleetMetric.CrossTrack => track.CrossTrackM, FleetMetric.TwinError => track.TwinErrorM, FleetMetric.Power => track.PowerW, FleetMetric.Saturation => track.Saturation, _ => track.ComputeMs
    };

    public static string Unit(FleetMetric metric) => metric switch
    {
        FleetMetric.Energy or FleetMetric.Saturation => "%", FleetMetric.Speed => "m/s", FleetMetric.Power => "W", FleetMetric.Compute => "ms", _ => "m"
    };
}

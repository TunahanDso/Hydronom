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
    /// <summary>What the vehicle did from when to when, and for which task.</summary>
    public List<FleetSpan> Spans { get; } = [];
    /// <summary>What it knew and had asked for in a rescue, as often as it said so.</summary>
    public List<(double T, FleetReliefDetailV1 Detail)> Knowledge { get; } = [];
    /// <summary>Changes of what it said about its sensors.</summary>
    public List<(double T, string[] Health)> Sensors { get; } = [];
    public (double T, FleetCausalTraceV1 Trace)? LastTrace { get; private set; }
    internal List<(double T, int Frame)> Traces { get; } = [];

    internal void Note(double t, int frame, FleetNodeDetailV1? d)
    {
        if (d is null) return;
        if (Spans.Count == 0 || Spans[^1].Activity != d.Activity || Spans[^1].Task != d.TaskId)
        {
            if (Spans.Count > 0) Spans[^1] = Spans[^1] with { To = t };
            Spans.Add(new(t, t, d.Activity, d.TaskId));
        }
        else Spans[^1] = Spans[^1] with { To = t };
        if (d.Relief is { } r && (Knowledge.Count == 0 || t - Knowledge[^1].T >= (r.Docking is null ? 4.5 : 0.9))) Knowledge.Add((t, r));
        if (d.SensorHealth is { } h && (Sensors.Count == 0 || !Sensors[^1].Health.SequenceEqual(h))) Sensors.Add((t, h));
        if (d.Trace is { } trace) { LastTrace = (t, trace); Traces.Add((t, frame)); }
    }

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

public sealed record FleetSpan(double From, double To, string Activity, string? Task);

/// <summary>Columns of the basin and of the radio. Empty for an operation at sea or for a record without them.</summary>
public sealed class FleetWorldTrack
{
    public List<double> T { get; } = [];
    public List<double> RiseM { get; } = [];
    public List<double> RainMmPerHour { get; } = [];
    public List<double> Flow { get; } = [];
    public List<double> VisibilityM { get; } = [];
    public List<double> WindMps { get; } = [];
    /// <summary>Energy from deck to aircraft: what left the boat, and what arrived.</summary>
    public List<double> FromWh { get; } = [];
    public List<double> ToWh { get; } = [];
    public List<double> Lost { get; } = [];
    public List<double> Delivered { get; } = [];
}

public enum FleetMetric { Energy, Speed, Height, EstimateError, CrossTrack, TwinError, Power, Saturation, Compute }

/// <summary>Columns of an operation for charts, trails and the event list. It grows during a live run and is complete after loading a record.</summary>
public sealed class FleetHistory(FleetSceneV1 scene)
{
    public List<double> T { get; } = [];
    public IReadOnlyList<FleetTrack> Tracks { get; } = scene.Vehicles.Select(v => new FleetTrack(v.Id)).ToArray();
    public List<FleetEventV1> Events { get; } = [];
    public List<(double T, string Phase)> Phases { get; } = [];
    public FleetWorldTrack World { get; } = new();
    public double EndSeconds => T.Count > 0 ? T[^1] : 0;

    public void Add(FleetFrameV1 frame)
    {
        if (T.Count > 0 && frame.T <= T[^1]) return;
        T.Add(frame.T);
        foreach (var track in Tracks)
        {
            var v = Array.Find(frame.Vehicles, v => v.Id == track.Id);
            track.Add(v);
            track.Note(frame.T, T.Count - 1, v?.Detail);
        }
        World.T.Add(frame.T);
        World.RiseM.Add(frame.Basin?.RiseM ?? double.NaN);
        World.RainMmPerHour.Add(frame.Basin?.RainMmPerHour ?? double.NaN);
        World.Flow.Add(frame.Basin?.FlowFactor ?? double.NaN);
        World.VisibilityM.Add(frame.Basin?.VisibilityM ?? frame.Sea.VisibilityM);
        World.WindMps.Add(Math.Sqrt(frame.Sea.WindEast * frame.Sea.WindEast + frame.Sea.WindNorth * frame.Sea.WindNorth));
        World.FromWh.Add(frame.Docks?.Sum(d => d.FromWh) ?? double.NaN);
        World.ToWh.Add(frame.Docks?.Sum(d => d.ToWh) ?? double.NaN);
        World.Lost.Add(frame.Links.Lost);
        World.Delivered.Add(frame.Links.Delivered);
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

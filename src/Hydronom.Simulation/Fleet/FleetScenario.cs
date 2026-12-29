using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Fleet;

/// <summary>One upright solid of the shared world: rock, buoy, pier pile, mast. It reaches from <see cref="BottomZ"/> to <see cref="TopZ"/>.</summary>
/// <param name="Charted">True when it stands in the chart that the vehicles get before the mission. Others must be found by a sensor.</param>
public sealed record FleetSolid(string Id, string Kind, double X, double Y, double RadiusM, double BottomZ, double TopZ, bool Charted);

/// <summary>A civil boat on a closed or open course. It does not react to the vehicles.</summary>
public sealed record FleetBoat(string Id, string Kind, double LengthM, double BeamM, double HeightM, double DraftM, double SpeedMps, double[][] Course, bool Loop = true, double StartS = 0, bool Ais = true);

/// <summary>
/// A place with something to look at. The surface mark and the thing on the bottom are separate, so a mark may turn out to be nothing.
/// The signatures are the mean of the score that a sensor measures there: positive speaks for a real anomaly.
/// </summary>
/// <param name="AppearsAtS">Simulation second from which the mark is there. 0 = from the start.</param>
public sealed record FleetSite(string Id, string Zone, double X, double Y, string MarkKind, string ObjectKind, double AerialSignature, double SurfaceSignature,
    double UnderwaterSignature, double MarkRadiusM, double AppearsAtS = 0, string? AppearsWith = null);

public sealed record FleetZone(string Id, double X, double Y, double WidthM, double HeightM);

/// <summary>A gaussian rise (positive height) or hollow of the bottom.</summary>
public sealed record FleetBump(double X, double Y, double HeightM, double SigmaM);

/// <summary>
/// Something that changes during the mission. It starts at a time, or when the operation reaches a state, whichever its trigger names.
/// </summary>
/// <param name="Trigger">"time", "phase:Name", "task-completed:prefix", "task-active:prefix" or "progress:0.4".</param>
/// <param name="Kind">Wind, Current, Waves, Visibility, RfOutage, AcousticNoise, GnssDegraded, GnssLost, DelayedSensor, ActuatorLoss, EnergyDrop, SensorLost, RuntimeCrash, Site.</param>
/// <param name="Target">Vehicle id, site id or link, as the kind needs it.</param>
public sealed record FleetEvent(string Id, string Kind, string Trigger, double DelayS, double DurationS, string? Target = null, double A = 0, double B = 0, double C = 0);

public sealed record FleetVehicleSpec(string Id, string Name, string ProfileId, double X, double Y, double Z, double YawDeg, double BatteryWh, string BatterySource,
    double CruiseMps, double SurgeForceShare, double HalfHeightM, double WindAreaM2, string[] Links);

public sealed record FleetSeaState(double WindEastMps, double WindNorthMps, double CurrentEastMps, double CurrentNorthMps, double SignificantWaveM, double WavePeriodS,
    double WaveDirectionDeg, double VisibilityM, double WaterVisibilityM);

public sealed record FleetScenario(string Id, string Name, int Version, double NominalSeconds, double MaxSeconds, double AreaHalfM, double ShoreY, double DeepestM,
    double BaseX, double BaseY, double BaseMastZ, double[] Pad, double[] Dock, double[] SurfaceStage, double[] UnderwaterStage, double[] RecoveryPoint,
    FleetSeaState Sea, FleetZone[] Zones, FleetBump[] Bumps, FleetSolid[] Solids, FleetBoat[] Boats, FleetSite[] Sites, FleetEvent[] Events, FleetVehicleSpec[] Vehicles,
    Dictionary<string, FleetLinkSpec> Links, string[]? Notes = null)
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true
    };

    public static FleetScenario Load(string path)
    {
        var s = System.Text.Json.JsonSerializer.Deserialize<FleetScenario>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Empty scenario");
        s.Validate();
        return s;
    }

    public void Validate()
    {
        if (Version != 1) throw new InvalidDataException($"Unknown scenario version {Version}");
        if (string.IsNullOrWhiteSpace(Id) || NominalSeconds <= 0 || MaxSeconds < NominalSeconds) throw new InvalidDataException("Scenario needs an id and valid times");
        if (Vehicles.Length == 0 || Vehicles.Select(v => v.Id).Distinct(StringComparer.Ordinal).Count() != Vehicles.Length) throw new InvalidDataException("Vehicle ids must be unique");
        var solids = Solids.Select(o => o.Id).Concat(Boats.Select(b => b.Id)).Concat(Sites.Select(p => p.Id)).ToArray();
        if (solids.Distinct(StringComparer.Ordinal).Count() != solids.Length) throw new InvalidDataException("Object ids must be unique");
        foreach (var o in Solids)
            if (!(o.RadiusM > 0) || !(o.TopZ > o.BottomZ)) throw new InvalidDataException($"Bad solid {o.Id}");
        foreach (var v in Vehicles)
            foreach (var link in v.Links)
                if (!Links.ContainsKey(link)) throw new InvalidDataException($"Vehicle {v.Id} uses the unknown link {link}");
    }

    private double Shore(double x) => ShoreY + 22 * Math.Sin(x / 130) + 9 * Math.Sin(x / 47 + 1.3);

    /// <summary>Height of the ground: land south of the shore, the sea bed north of it.</summary>
    public double GroundZ(double x, double y)
    {
        double d = y - Shore(x);
        if (d <= 0) return Math.Min(14, -d * 0.16); // Beach and low land.
        double z = -DeepestM * (1 - Math.Exp(-d / 150)) + 0.6 * Math.Sin(x / 23) * Math.Sin(y / 31);
        foreach (var b in Bumps)
        {
            double r2 = (x - b.X) * (x - b.X) + (y - b.Y) * (y - b.Y);
            z += b.HeightM * Math.Exp(-r2 / (2 * b.SigmaM * b.SigmaM));
        }
        return Math.Min(z, d < 25 ? -0.05 * d : -1.2);
    }
}

/// <summary>Properties of one kind of link. All values are assumptions of the scenario and are written down in it.</summary>
/// <param name="Medium">"air" needs both antennas above the surface, "water" needs both transducers in the water.</param>
public sealed record FleetLinkSpec(string Medium, double RangeM, double BitsPerSecond, double PropagationMps, double BaseLatencyS, double JitterS, double BaseLoss,
    double DuplicateShare, double JoulesPerByte, string Source);

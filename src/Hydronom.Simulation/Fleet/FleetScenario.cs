using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Fleet;

/// <summary>One upright solid of the shared world: rock, buoy, pier pile, mast. It reaches from <see cref="BottomZ"/> to <see cref="TopZ"/>.</summary>
/// <param name="Charted">True when it stands in the chart that the vehicles get before the mission. Others must be found by a sensor.</param>
public sealed record FleetSolid(string Id, string Kind, double X, double Y, double RadiusM, double BottomZ, double TopZ, bool Charted)
{
    /// <summary>Id of the event that brings it, such as a landslide. Null: it is there from the start.</summary>
    public string? AppearsWith { get; init; }
}

/// <summary>A civil boat on a closed or open course. It does not react to the vehicles.</summary>
public sealed record FleetBoat(string Id, string Kind, double LengthM, double BeamM, double HeightM, double DraftM, double SpeedMps, double[][] Course, bool Loop = true, double StartS = 0, bool Ais = true);

/// <summary>
/// A place with something to look at. The surface mark and the thing on the bottom are separate, so a mark may turn out to be nothing.
/// The signatures are the mean of the score that a sensor measures there: positive speaks for a real anomaly.
/// </summary>
/// <param name="AppearsAtS">Simulation second from which the mark is there. 0 = from the start.</param>
public sealed record FleetSite(string Id, string Zone, double X, double Y, string MarkKind, string ObjectKind, double AerialSignature, double SurfaceSignature,
    double UnderwaterSignature, double MarkRadiusM, double AppearsAtS = 0, string? AppearsWith = null)
{
    /// <summary>Somebody who needs help is there. Only the world and the referee know it.</summary>
    public bool Person { get; init; }
    /// <summary>Drifts with the water, or walks: way per second to the east and to the north, from the time it appears.</summary>
    public bool Drifts { get; init; }
    public double WalksEastMps { get; init; }
    public double WalksNorthMps { get; init; }
    public double WalksForS { get; init; }
}

/// <summary>A call for help as it reaches the station: somebody saw or heard something, about there. It may be wrong.</summary>
/// <param name="SiteId">What the call is really about. Only the referee reads it. Null: there is nothing.</param>
/// <param name="Adrift">The caller sees that it drifts on the river.</param>
public sealed record FleetCall(string Id, double AtS, double X, double Y, double StdM, string Text, int People, double Urgency, string? SiteId = null, string? With = null, bool Adrift = false);

public sealed record FleetSupply(string VehicleId, int Kits);

public sealed record FleetZone(string Id, double X, double Y, double WidthM, double HeightM);

/// <summary>A gaussian rise (positive height) or hollow of the bottom.</summary>
public sealed record FleetBump(double X, double Y, double HeightM, double SigmaM);

/// <summary>
/// Something that changes during the mission. It starts at a time, or when the operation reaches a state, whichever its trigger names.
/// </summary>
/// <param name="Trigger">"time", "phase:Name", "task-completed:prefix", "task-active:prefix" or "progress:0.4".</param>
/// <param name="Kind">Wind, Current, Waves, Visibility, RfOutage, AcousticNoise, GnssDegraded, GnssLost, DelayedSensor, ActuatorLoss, EnergyDrop, SensorLost, RuntimeCrash, Site.
/// Drives that fail without a report: ActuatorWeak (A channel, B share of the order that is left), ActuatorStuck (A channel, B thrust in N, C other than 0 keeps the last thrust), ActuatorSlow (A channel, B delay in s).</param>
/// WeakAntenna leaves its target (a vehicle or GROUND) the share A of the range of its radio; the latest one that is active counts.
/// <param name="Target">Vehicle id, site id or link, as the kind needs it.</param>
public sealed record FleetEvent(string Id, string Kind, string Trigger, double DelayS, double DurationS, string? Target = null, double A = 0, double B = 0, double C = 0);

public sealed record FleetVehicleSpec(string Id, string Name, string ProfileId, double X, double Y, double Z, double YawDeg, double BatteryWh, string BatterySource,
    double CruiseMps, double SurgeForceShare, double HalfHeightM, double WindAreaM2, string[] Links)
{
    public FleetDeckSpec? Deck { get; init; }
    /// <summary>What the battery holds at the start. Null: it is full.</summary>
    public double? StartWh { get; init; }
    /// <summary>Its home is where it begins, not the dock of the station: it has its post there. The referee measures the way home from there too.</summary>
    public bool HomeIsStart { get; init; }
}

public sealed record FleetSeaState(double WindEastMps, double WindNorthMps, double CurrentEastMps, double CurrentNorthMps, double SignificantWaveM, double WavePeriodS,
    double WaveDirectionDeg, double VisibilityM, double WaterVisibilityM);

/// <summary>What the true state of a vehicle must be when a kind of task ends.</summary>
/// <param name="Kind">PassThrough, Stop, Hold, Surface, Landing or Return.</param>
/// <param name="MaxSpeedMps">Null where the vehicle passes on without stopping.</param>
/// <param name="MaxHeightErrorM">Surface: greatest depth. Landing: greatest height over the ground. Hold: off the ordered depth or height.</param>
public sealed record FleetArrival(string Kind, double RadiusM, double? MaxSpeedMps = null, double MaxHeightErrorM = 0.5);

public sealed record FleetFinalState(string VehicleId, double X, double Y, FleetArrival Arrival);

/// <summary>
/// The conditions of a completed mission. They stand in the manifest, so they are fixed before a run and the same for all runs.
/// Only the evaluation of a finished run reads them; no vehicle and no station gets them.
/// </summary>
public sealed record FleetAcceptance(string Basis, double MatchRadiusM, double MaxLocalizationErrorM, double MinCorrectShare, int MaxMissed, int MaxWrongClassifications, int MaxUnresolved, int MaxFalsePositives,
    int MaxDuplicates, int MinThreeVehicleObjectives, double MinSeconds, Dictionary<string, FleetArrival> TaskArrivals, FleetFinalState[] FinalStates);

public sealed record FleetScenario(string Id, string Name, int Version, double NominalSeconds, double MaxSeconds, double AreaHalfM, double ShoreY, double DeepestM,
    double BaseX, double BaseY, double BaseMastZ, double[] Pad, double[] Dock, double[] SurfaceStage, double[] UnderwaterStage, double[] RecoveryPoint,
    FleetSeaState Sea, FleetZone[] Zones, FleetBump[] Bumps, FleetSolid[] Solids, FleetBoat[] Boats, FleetSite[] Sites, FleetEvent[] Events, FleetVehicleSpec[] Vehicles,
    Dictionary<string, FleetLinkSpec> Links, string[]? Notes = null, FleetAcceptance? Acceptance = null)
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
        if (Shadows.Any(s => !(s.RadiusM > 0 && s.Loss is >= 0 and <= 1) || !double.IsFinite(s.X + s.Y + s.RadiusM)))
            throw new InvalidDataException("Invalid RF shadow");
        if (Version != 1) throw new InvalidDataException($"Unknown scenario version {Version}");
        if (string.IsNullOrWhiteSpace(Id) || NominalSeconds <= 0 || MaxSeconds < NominalSeconds) throw new InvalidDataException("Scenario needs an id and valid times");
        if (Vehicles.Length == 0 || Vehicles.Select(v => v.Id).Distinct(StringComparer.Ordinal).Count() != Vehicles.Length) throw new InvalidDataException("Vehicle ids must be unique");
        var solids = Solids.Select(o => o.Id).Concat(Boats.Select(b => b.Id)).Concat(Sites.Select(p => p.Id)).ToArray();
        if (solids.Distinct(StringComparer.Ordinal).Count() != solids.Length) throw new InvalidDataException("Object ids must be unique");
        if (Acceptance is { } a)
        {
            string[] kinds = ["PassThrough", "Stop", "Hold", "Surface", "Landing", "Return"];
            foreach (var arrival in a.TaskArrivals.Values.Concat(a.FinalStates.Select(f => f.Arrival)))
                if (!kinds.Contains(arrival.Kind) || !(arrival.RadiusM > 0)) throw new InvalidDataException($"Bad arrival {arrival.Kind}");
            if (!a.FinalStates.Select(f => f.VehicleId).Order().SequenceEqual(Vehicles.Select(v => v.Id).Order())) throw new InvalidDataException("The acceptance needs one final state for each vehicle");
        }
        foreach (var o in Solids)
            if (!(o.RadiusM > 0) || !(o.TopZ > o.BottomZ)) throw new InvalidDataException($"Bad solid {o.Id}");
        foreach (var v in Vehicles)
            foreach (var link in v.Links)
                if (!Links.ContainsKey(link)) throw new InvalidDataException($"Vehicle {v.Id} uses the unknown link {link}");
    }

    private double Shore(double x) => ShoreY + 22 * Math.Sin(x / 130) + 9 * Math.Sin(x / 47 + 1.3);

    /// <summary>The landing pad is a platform of this size, also where it reaches over the water's edge: the landing tolerance and the radius of the aircraft. A scenario may name another.</summary>
    public double PadRadiusM { get; init; } = 5;

    public FleetShadow[] Shadows { get; init; } = [];

    /// <summary>The mountain basin that takes the place of the sea and its bumps. Null for the operations at sea.</summary>
    public Basin.BasinSpec? Basin { get; init; }
    public FleetCall[] Calls { get; init; } = [];
    public FleetSupply[] Supplies { get; init; } = [];
    public FleetCharger[] Chargers { get; init; } = [];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Lazy<Basin.RiverBasin>> Built = [];
    [System.Text.Json.Serialization.JsonIgnore]
    public Basin.RiverBasin? Land => Basin is { } b ? Built.GetOrAdd(b.Seed, s => new(() => new(s))).Value : null;

    /// <summary>True where an aircraft that comes down meets the sea and neither land nor its pad.</summary>
    public bool IsSea(double x, double y) => GroundZ(x, y) < -0.05 && Math.Sqrt(Math.Pow(x - Pad[0], 2) + Math.Pow(y - Pad[1], 2)) > PadRadiusM;

    /// <summary>Height of the ground: land south of the shore, the sea bed north of it.</summary>
    public double GroundZ(double x, double y)
    {
        if (Land is { } land) return land.GroundZ(x, y);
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

public sealed record FleetShadow(double X, double Y, double RadiusM, double Loss);

/// <summary>Properties of one kind of link. All values are assumptions of the scenario and are written down in it.</summary>
/// <param name="Medium">"air" needs both antennas above the surface, "water" needs both transducers in the water.</param>
public sealed record FleetLinkSpec(string Medium, double RangeM, double BitsPerSecond, double PropagationMps, double BaseLatencyS, double JitterS, double BaseLoss,
    double DuplicateShare, double JoulesPerByte, string Source);

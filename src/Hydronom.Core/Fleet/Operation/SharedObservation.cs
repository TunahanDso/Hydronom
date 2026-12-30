using Hydronom.Core.Domain;

namespace Hydronom.Core.Fleet.Operation;

/// <summary>
/// One measurement of one sensor that a vehicle shares with the fleet. Its evidence belongs to the first observer for ever: whoever passes it on
/// changes neither the id, the source nor the capture time.
/// </summary>
/// <param name="CaptureSeconds">Simulation second of the measurement, not of the message.</param>
/// <param name="PositionStdM">Error of the observer's own position together with that of the sensor.</param>
/// <param name="LogLikelihoodRatio">How strongly this one measurement speaks for a real object (positive) or against it (negative).</param>
/// <param name="Provenance">How the value came about, for example "geometric-camera-model/own-estimate".</param>
/// <param name="ViewBearingDeg">From where the sensor looked. Looks from the same side are not independent.</param>
public sealed record SharedObservation(string ObservationId, string SourceVehicleId, string SensorId, string SensorKind, double CaptureSeconds, string CoordinateFrame,
    Vec3 Position, double PositionStdM, double LogLikelihoodRatio, string Provenance, double ExpiresAtSeconds, double ViewBearingDeg = 0, double RangeM = 0,
    string? CandidateHint = null)
{
    /// <summary>Frames of the look in which something returned from the place. 0 from a sender that does not count them.</summary>
    public int Hits { get; init; }
    /// <summary>Something was there, whatever it was. The ratio may still speak against the object that is looked for.</summary>
    public bool IsSight => Hits > 0 || LogLikelihoodRatio > 0;
    public double Confidence => 1 / (1 + Math.Exp(-LogLikelihoodRatio));
    public bool IsValid => !string.IsNullOrWhiteSpace(ObservationId) && !string.IsNullOrWhiteSpace(SourceVehicleId) && double.IsFinite(CaptureSeconds) &&
        double.IsFinite(Position.X) && double.IsFinite(Position.Y) && double.IsFinite(Position.Z) && double.IsFinite(PositionStdM) && PositionStdM > 0 &&
        double.IsFinite(LogLikelihoodRatio) && ExpiresAtSeconds > CaptureSeconds;
}

/// <summary>What a node believes about one place, built from its own and from received measurements.</summary>
public sealed class ObservationTrack
{
    internal readonly List<SharedObservation> Evidence = [];
    private readonly Dictionary<string, double> _belief = [];
    private double _weight, _x, _y, _z;

    public ObservationTrack(string id) => Id = id;

    public string Id { get; }
    public Vec3 Position => new(_x, _y, _z);
    public double PositionStdM => _weight > 0 ? 1 / Math.Sqrt(_weight) : double.PositiveInfinity;
    public int EvidenceCount => Evidence.Count;
    public double FirstSeconds { get; private set; } = double.PositiveInfinity;
    public double LastSeconds { get; private set; }
    public double LogOdds => _belief.Values.Sum();
    public double Confidence => 1 / (1 + Math.Exp(-LogOdds));
    public IReadOnlyCollection<string> Sources => Evidence.Select(e => e.SourceVehicleId).Distinct().ToArray();

    /// <summary>Belief from one kind of sensor alone, for example what the surface camera says about a mark that was first seen from the air.</summary>
    public double LogOddsOf(string sensorKind) => _belief.GetValueOrDefault(sensorKind);
    public int CountOf(string sensorKind) => Evidence.Count(e => e.SensorKind == sensorKind);
    /// <summary>Looks in which something returned from here, and the frames in all of them.</summary>
    public (int Looks, int Hits) SightsOf(string sensorKind)
    {
        var s = Evidence.Where(e => e.SensorKind == sensorKind && e.IsSight).ToArray();
        return (s.Length, s.Sum(e => Math.Max(1, e.Hits)));
    }

    /// <summary>
    /// A flash of light is there for one frame. What returns from the same place in look after look is a thing, also when its picture is too poor to tell which.
    /// Such a mark is an open question and never "nothing".
    /// </summary>
    public bool IsLasting(string sensorKind) => SightsOf(sensorKind) is (>= 2, >= 4);

    public double AspectSpanDeg(string sensorKind)
    {
        var b = Evidence.Where(e => e.SensorKind == sensorKind && e.LogLikelihoodRatio > 0).Select(e => (e.ViewBearingDeg % 360 + 360) % 360).Order().ToArray();
        if (b.Length < 2) return 0;
        double gap = 360 - b[^1] + b[0];
        for (int i = 1; i < b.Length; i++) gap = Math.Max(gap, b[i] - b[i - 1]);
        return 360 - gap;
    }

    /// <summary>What one vehicle measured here with one kind of sensor.</summary>
    public IEnumerable<SharedObservation> EvidenceOf(string vehicleId, string sensorKind) => Evidence.Where(e => e.SourceVehicleId == vehicleId && e.SensorKind == sensorKind);

    internal void Assume(Vec3 at, double stdM) => (_x, _y, _z, _weight) = (at.X, at.Y, at.Z, 1 / (stdM * stdM));

    internal void Add(SharedObservation o)
    {
        Evidence.Add(o);
        (FirstSeconds, LastSeconds) = (Math.Min(FirstSeconds, o.CaptureSeconds), Math.Max(LastSeconds, o.CaptureSeconds));
        // Measurements of one sensor kind share its systematic errors. Together they may not say more than the limit.
        _belief[o.SensorKind] = Math.Clamp(_belief.GetValueOrDefault(o.SensorKind) + o.LogLikelihoodRatio, -ObservationStore.MaxBeliefPerSensor, ObservationStore.MaxBeliefPerSensor);
        if (!o.IsSight) return; // "Nothing there" says nothing about where it would be.
        // The errors of one observer's position are common to all its looks, so more looks of it help little.
        int same = Evidence.Count(e => e.SourceVehicleId == o.SourceVehicleId && e.IsSight);
        double w = 1 / (o.PositionStdM * o.PositionStdM * same), total = _weight + w;
        (_x, _y, _z) = ((_x * _weight + o.Position.X * w) / total, (_y * _weight + o.Position.Y * w) / total, (_z * _weight + o.Position.Z * w) / total);
        _weight = total;
    }
}

/// <summary>
/// World knowledge of one node. It keeps apart what the node measured itself and what it was told, counts every measurement once, no matter how often
/// and over whom it arrives, and refuses expired or foreign-frame data.
/// </summary>
public sealed class ObservationStore(string nodeId, string frame = "map", double gateM = 14)
{
    public const double MaxBeliefPerSensor = 6.0;
    // Two looks from the same side within this time see the same moment and count once.
    private const double SameLookSeconds = 2.0;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly List<ObservationTrack> _tracks = [];
    private int _next = 1;

    public IReadOnlyList<ObservationTrack> Tracks => _tracks;
    public int LocalCount { get; private set; }
    public int SharedCount { get; private set; }
    public int DuplicateCount { get; private set; }
    public int ExpiredCount { get; private set; }
    public int RejectedCount { get; private set; }

    public (ObservationTrack? Track, string Reason) Add(SharedObservation o, double nowSeconds)
    {
        if (!o.IsValid || o.CaptureSeconds > nowSeconds + 0.1) { RejectedCount++; return (null, "INVALID"); }
        if (!string.Equals(o.CoordinateFrame, frame, StringComparison.Ordinal)) { RejectedCount++; return (null, "FOREIGN_FRAME"); }
        if (o.ExpiresAtSeconds < nowSeconds) { ExpiredCount++; return (null, "EXPIRED"); }
        if (!_seen.Add(o.ObservationId)) { DuplicateCount++; return (null, "DUPLICATE"); }
        if (o.SourceVehicleId == nodeId) LocalCount++; else SharedCount++;

        var track = Nearest(o.Position, Math.Max(gateM, 3 * o.PositionStdM));
        if (track is null)
        {
            if (o.LogLikelihoodRatio <= 0 && o.Hits < 2) return (null, "NOTHING_THERE");
            _tracks.Add(track = new($"{nodeId}#{_next++}"));
        }
        else if (track.Evidence.Any(e => e.SourceVehicleId == o.SourceVehicleId && e.SensorId == o.SensorId && Math.Abs(e.CaptureSeconds - o.CaptureSeconds) < SameLookSeconds))
            return (track, "SAME_LOOK");
        track.Add(o);
        return (track, "ADDED");
    }

    /// <summary>A place that somebody else named. Without it a node that never heard the first sight could not believe that nothing is there.</summary>
    public ObservationTrack Expect(Vec3 position, double stdM = 10)
    {
        if (Nearest(position, gateM) is { } known) return known;
        var track = new ObservationTrack($"{nodeId}#{_next++}");
        track.Assume(position, stdM);
        _tracks.Add(track);
        return track;
    }

    public ObservationTrack? Nearest(Vec3 position, double withinM) => _tracks
        .Select(t => (Track: t, D: Math.Sqrt(Math.Pow(t.Position.X - position.X, 2) + Math.Pow(t.Position.Y - position.Y, 2))))
        .Where(t => t.D <= withinM).OrderBy(t => t.D).Select(t => t.Track).FirstOrDefault();
}

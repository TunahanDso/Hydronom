using Hydronom.Core.Domain;

namespace Hydronom.Core.Fleet.Operation;

/// <summary>What one sensor of one vehicle saw of somebody in one short look. It carries its own evidence only, never what its sender heard from others.</summary>
/// <param name="LogRatio">How much more likely the look is with a person there than without.</param>
public sealed record PersonReport(string ReportId, string SeenBy, string Sensor, double AtS, double X, double Y, double StdM, double LogRatio)
{
    /// <summary>Kits were handed over there. The place needs no other carrier.</summary>
    public bool Supplied { get; init; }
}

/// <summary>Something that changes where vehicles can go: a blocked road, a missing bridge, a passage that was measured.</summary>
/// <param name="Kind">blocked, bridge-down, clear or shallow.</param>
/// <param name="For">land, surface or underwater: whom it concerns.</param>
public sealed record WayNotice(string NoticeId, string SeenBy, double AtS, string Kind, string For, double X, double Y, double RadiusM)
{
    /// <summary>Measured gap for "clear": its middle is the place, and this is its width.</summary>
    public double WidthM { get; init; }
}

/// <summary>The station reads its river gauge and its weather mast and tells everybody.</summary>
public sealed record BasinBulletin(double AtS, double RiseM, double RainMmPerHour, double WindEastMps, double WindNorthMps)
{
    /// <summary>Share of the pores of the soil that are full of water, from the probe beside the mast. Null when the station has none.</summary>
    public double? SoilWater { get; init; }
}

/// <summary>Place and motion of a deck, as the boat that carries it measures them.</summary>
public sealed record DeckBeacon(string VehicleId, double AtS, double X, double Y, double DeckZ, double East, double North, double YawDeg, double YawRateDegS, double RollDeg, double PitchDeg, double StdM, bool Ready)
{
    public string CallId { get; init; } = "";
    /// <summary>coming, open, wait, clear, contact, clamped, charging, release or released.</summary>
    public string State { get; init; } = "";
    /// <summary>Why the deck is not clear, or why no current flows.</summary>
    public string Reason { get; init; } = "";
    public double GivenWh { get; init; }
    public double MayGiveWh { get; init; }
}

/// <summary>What an aircraft wants from the boat below it. It says so again and again; a boat that hears nothing stops the current and gives no clearance.</summary>
/// <param name="Want">come, land, clamp, charge, release or off.</param>
/// <param name="OffM">From the middle of the deck, as the aircraft sees it.</param>
public sealed record DeckRequest(string CallId, string VehicleId, double AtS, string State, string Want, double StoredWh, double NeedWh, double OffM, double RelativeMps, double UpM);

/// <summary>
/// Joins looks of several sensors and vehicles into people that may stand, walk or drift. A look counts once, however often its report arrives. Looks of one
/// sensor share an unknown error, so its belief has a limit; only another kind of sensor or a look from close by can lift it further.
/// </summary>
public sealed class PersonTracker
{
    public const double Likely = 3.0, MaxPerSensor = 6;
    /// <summary>Speed that somebody without a known motion may have, and how fast that can change.</summary>
    private const double UnknownSpeedMps = 0.35, WanderM2PerS3 = 1e-5;
    /// <summary>
    /// A small speed from a few looks is mostly the error of the looks. Carried on for minutes it would move somebody who stands still. It counts for so many
    /// seconds, and after that the place only gets less certain, by this much, as with somebody who takes a few steps now and then.
    /// </summary>
    private const double SpeedLastsS = 20, StepsM2PerS = 0.02, NewSpeedMps = 0.12;

    public sealed class Person
    {
        public required string Id { get; init; }
        public double X, Y, East, North, AtS;
        internal double Pxx, Pxv, Pvv; // The same for both axes: the reports are round.
        public Dictionary<string, double> Odds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> SeenBy { get; } = new(StringComparer.Ordinal);
        public int Looks { get; internal set; }
        public double FirstS { get; internal init; }
        public bool Supplied { get; internal set; }
        public double LogOdds => Odds.Values.Sum();
        public double StdM => Math.Sqrt(Pxx);
        public double SpeedMps => Math.Sqrt(East * East + North * North);
        /// <summary>The motion stands out clearly from the error of the looks: a drifting boat, or somebody who walks.</summary>
        public bool Moves => SpeedMps > 0.12 && SpeedMps > 3 * Math.Sqrt(Pvv);
        internal double Lasts(double dt) => dt <= 0 || Moves ? dt : SpeedLastsS * (1 - Math.Exp(-dt / SpeedLastsS));
        public (double X, double Y) At(double t) { double s = Lasts(t - AtS); return (X + East * s, Y + North * s); }
        public double StdAt(double t)
        {
            double dt = Math.Max(0, t - AtS), s = Lasts(dt);
            return Math.Sqrt(Pxx + 2 * s * Pxv + s * s * Pvv + (Moves ? WanderM2PerS3 * dt * dt * dt / 3 : StepsM2PerS * dt));
        }
        public double OddsOf(string sensor) => Odds.GetValueOrDefault(sensor);
    }

    private readonly List<Person> _people = [];
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private int _number;
    public IReadOnlyList<Person> People => _people;
    public int Doubles { get; private set; }

    /// <param name="prefix">Name of the one who keeps this list; it makes the ids different from those of others.</param>
    public Person? Add(PersonReport r, string prefix)
    {
        if (!double.IsFinite(r.X + r.Y + r.StdM + r.LogRatio + r.AtS) || r.StdM <= 0) return null;
        if (!_known.Add(r.ReportId)) { Doubles++; return null; }
        double var = r.StdM * r.StdM;
        var p = _people.Select(q => (Q: q, D: Distance(q, r), S: Math.Sqrt(Math.Pow(q.StdAt(r.AtS), 2) + var))).Where(q => q.D < Math.Max(5, 3 * q.S) && q.D < 45).OrderBy(q => q.D / q.S).ThenBy(q => q.Q.Id, StringComparer.Ordinal).Select(q => q.Q).FirstOrDefault();
        if (p is null)
            _people.Add(p = new() { Id = $"{prefix}-{++_number}", X = r.X, Y = r.Y, AtS = r.AtS, Pxx = var, Pvv = UnknownSpeedMps * UnknownSpeedMps, FirstS = r.AtS });
        else
        {
            double dt = r.AtS - p.AtS;
            if (dt > 0)
            {
                const double q = WanderM2PerS3;
                double lasts = p.Lasts(dt);
                (p.X, p.Y, p.AtS) = (p.X + p.East * lasts, p.Y + p.North * lasts, r.AtS);
                if (p.Moves)
                {
                    p.Pxx += 2 * dt * p.Pxv + dt * dt * p.Pvv + q * dt * dt * dt / 3;
                    p.Pxv += dt * p.Pvv + q * dt * dt / 2;
                    p.Pvv += q * dt;
                }
                else
                {
                    double keeps = Math.Exp(-dt / SpeedLastsS);
                    p.Pxx += 2 * lasts * p.Pxv + lasts * lasts * p.Pvv + StepsM2PerS * dt;
                    p.Pxv = keeps * (p.Pxv + lasts * p.Pvv);
                    p.Pvv = keeps * keeps * p.Pvv + (1 - keeps * keeps) * NewSpeedMps * NewSpeedMps;
                    (p.East, p.North) = (p.East * keeps, p.North * keeps);
                }
            }
            // A late report is used where the person was then; its motion since is part of its doubt.
            else if (dt < 0) var += dt * dt * p.Pvv;
            var (ax, ay) = dt < 0 ? p.At(r.AtS) : (p.X, p.Y);
            double s = p.Pxx + var, kx = p.Pxx / s, kv = p.Pxv / s, ex = r.X - ax, ey = r.Y - ay;
            (p.X, p.Y, p.East, p.North) = (p.X + kx * ex, p.Y + kx * ey, p.East + kv * ex, p.North + kv * ey);
            (p.Pxx, p.Pxv, p.Pvv) = ((1 - kx) * p.Pxx, (1 - kx) * p.Pxv, p.Pvv - kv * p.Pxv);
        }
        p.Looks++;
        p.SeenBy.Add(r.SeenBy);
        p.Supplied |= r.Supplied;
        p.Odds[r.Sensor] = Math.Clamp(p.Odds.GetValueOrDefault(r.Sensor) + r.LogRatio, -MaxPerSensor, MaxPerSensor);
        return Join(p, r.AtS);
    }

    private readonly Dictionary<string, string> _joined = new(StringComparer.Ordinal);

    /// <summary>The name under which somebody is kept now, also when two lists of looks turned out to be of one person.</summary>
    public string Resolve(string id) { while (_joined.TryGetValue(id, out string? next)) id = next; return id; }

    /// <summary>
    /// A first look with a large error, or a wrong guess of a motion, may begin a second track beside somebody who is known already. When both have come as near
    /// to each other as their doubts allow they are one person, and what was done for one of them was done for both.
    /// </summary>
    private Person Join(Person p, double at)
    {
        var here = p.At(at);
        var q = _people.Where(q => q != p && q.At(at) is var a && Math.Sqrt(Math.Pow(a.X - here.X, 2) + Math.Pow(a.Y - here.Y, 2)) is var d && d < Math.Max(5, 2 * Math.Sqrt(Math.Pow(q.StdAt(at), 2) + Math.Pow(p.StdAt(at), 2))) && d < 20)
            .OrderBy(q => q.FirstS).ThenBy(q => q.Id, StringComparer.Ordinal).FirstOrDefault();
        if (q is null) return p;
        var (old, late) = q.FirstS <= p.FirstS ? (q, p) : (p, q);
        // The place of the one that is known better, and the looks of both.
        if (late.StdAt(at) < old.StdAt(at))
            (old.X, old.Y, old.East, old.North, old.AtS, old.Pxx, old.Pxv, old.Pvv) = (late.X, late.Y, late.East, late.North, late.AtS, late.Pxx, late.Pxv, late.Pvv);
        foreach (var (sensor, odds) in late.Odds) old.Odds[sensor] = Math.Clamp(old.Odds.GetValueOrDefault(sensor) + odds, -MaxPerSensor, MaxPerSensor);
        old.SeenBy.UnionWith(late.SeenBy);
        old.Looks += late.Looks;
        old.Supplied |= late.Supplied;
        _people.Remove(late);
        _joined[late.Id] = old.Id;
        return old;
    }

    private static double Distance(Person p, PersonReport r) { var (x, y) = p.At(r.AtS); return Math.Sqrt((x - r.X) * (x - r.X) + (y - r.Y) * (y - r.Y)); }

    /// <summary>
    /// The one near a place who was seen last. Somebody who lay at a bank and is carried on by the river leaves a well known track behind where nobody is any more.
    /// </summary>
    public Person? Latest(double x, double y, double radiusM, double now, double leastOdds, Func<Person, bool>? of = null)
    {
        var near = _people.Where(p => p.LogOdds >= leastOdds && of?.Invoke(p) != false && p.At(now) is var a && Math.Pow(a.X - x, 2) + Math.Pow(a.Y - y, 2) < radiusM * radiusM).ToArray();
        double last = near.Select(p => p.AtS).DefaultIfEmpty().Max();
        return near.Where(p => p.AtS > last - 4).OrderByDescending(p => p.LogOdds).ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>The likeliest person near a place.</summary>
    public Person? Near(double x, double y, double radiusM, double now, double leastOdds = double.NegativeInfinity, Func<Person, bool>? of = null) =>
        _people.Where(p => p.LogOdds >= leastOdds && of?.Invoke(p) != false && p.At(now) is var a && Math.Pow(a.X - x, 2) + Math.Pow(a.Y - y, 2) < radiusM * radiusM).OrderByDescending(p => p.LogOdds).ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
}

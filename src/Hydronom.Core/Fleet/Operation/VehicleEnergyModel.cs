namespace Hydronom.Core.Fleet.Operation;

/// <summary>What a vehicle expects one way to cost.</summary>
public readonly record struct EnergyForecast(double Seconds, double EnergyWh);

/// <summary>
/// Power and speed that a vehicle plans with. The nominal values come from its profile. The measured ones come from its own energy account and its own
/// estimate while it moves. Which of them a decision uses is up to the caller; both are always there to compare.
/// </summary>
public sealed class VehicleEnergyModel(double nominalMovingW, double nominalIdleW, double nominalSpeedMps)
{
    // About two minutes of motion. A gust must not change the plan, a lasting current should.
    private const double MemorySeconds = 120;
    private double _seconds;

    public double NominalMovingW { get; } = nominalMovingW;
    public double NominalSpeedMps { get; } = nominalSpeedMps;
    public double IdleW { get; } = nominalIdleW;
    public double MeasuredMovingW { get; private set; } = nominalMovingW;
    public double MeasuredSpeedMps { get; private set; } = nominalSpeedMps;
    /// <summary>Power that the vehicle needs more against the east and the north axis than along it: the current and the wind as its own meter shows them, W.</summary>
    public (double East, double North) DirectionW => (_x[1], _x[2]);
    /// <summary>Seconds of motion that the measured values rest on.</summary>
    public double EvidenceSeconds => _seconds;

    // Power = mean + east * ux + north * uy, for a way in the direction u. Before any motion the profile is the only source, and it can be wrong by a good part.
    private readonly double[] _x = [nominalMovingW, 0, 0];
    private readonly double[,] _p = Diagonal(Math.Pow(0.25 * nominalMovingW, 2), Math.Pow(0.2 * nominalMovingW, 2));
    private const double DirectionMemoryS = 3600;
    // Way and time of all motion under way, for forecasts over a long way. The two minutes above are full of starts after a few short legs and make a long way look too long.
    private double _sailedM, _sailedS;
    /// <summary>Mean speed over the way sailed so far, starts and turns included.</summary>
    public double UsualSpeedMps => _sailedS < 60 ? Math.Min(MeasuredSpeedMps, NominalSpeedMps) : _sailedM / _sailedS;
    /// <summary>Spread of the power of a single second around the mean: turns, waves, starts.</summary>
    private const double SecondSpread = 0.35, Sigmas = 1.64;

    private static double[,] Diagonal(double mean, double direction) => new[,] { { mean, 0, 0 }, { 0, direction, 0 }, { 0, 0, direction } };

    /// <param name="ux">Direction over ground of this motion, east.</param>
    /// <param name="uy">North.</param>
    public void Learn(double seconds, double powerW, double speedMps, bool underWay, double ux, double uy)
    {
        Learn(seconds, powerW, speedMps, underWay);
        if (!underWay || !(seconds > 0) || !double.IsFinite(powerW + ux + uy) || !(speedMps >= 0.05)) return;
        double keep = Math.Exp(-seconds / DirectionMemoryS);
        (_sailedM, _sailedS) = (keep * _sailedM + speedMps * seconds, keep * _sailedS + seconds);
        // Old knowledge fades towards what the profile allows, never beyond it: a vehicle that always went east must not think that it knows the way west.
        double fade = Math.Exp(seconds / DirectionMemoryS), most = Math.Pow(0.25 * NominalMovingW, 2);
        double strongest = Math.Max(_p[0, 0], Math.Max(_p[1, 1], _p[2, 2]));
        if (strongest * fade < most) for (int i = 0; i < 3; i++) for (int k = 0; k < 3; k++) _p[i, k] *= fade;
        double[] h = [1, ux, uy], ph = new double[3];
        // Neighbouring seconds err together, so a second counts as a tenth.
        double noise = 10 * Math.Pow(SecondSpread * NominalMovingW, 2) / seconds, spread = noise, expected = 0;
        for (int i = 0; i < 3; i++) for (int k = 0; k < 3; k++) ph[i] += _p[i, k] * h[k];
        for (int i = 0; i < 3; i++) (spread, expected) = (spread + h[i] * ph[i], expected + h[i] * _x[i]);
        double off = powerW - expected;
        for (int i = 0; i < 3; i++) _x[i] += ph[i] / spread * off;
        for (int i = 0; i < 3; i++) for (int k = 0; k < 3; k++) _p[i, k] -= ph[i] * ph[k] / spread;
    }

    /// <summary>
    /// What a way costs at most with a probability of 95 %. For questions of safety only: how a vehicle plans its work is another matter. It never counts on less than
    /// the profile says. A way with bends costs the same as a straight one with the same length and the same ends, because a steady current adds up to that.
    /// </summary>
    /// <param name="dx">Metres between the ends, east.</param>
    public EnergyForecast Cautious(double meters, double dx, double dy, double workSeconds)
    {
        double speed = Math.Max(0.05, Math.Min(UsualSpeedMps, NominalSpeedMps)), straight = Math.Sqrt(dx * dx + dy * dy);
        if (straight > meters && straight > 0) (dx, dy) = (dx * meters / straight, dy * meters / straight);
        double[] h = [meters / speed + workSeconds, dx / speed, dy / speed];
        double mean = 0, variance = 0;
        for (int i = 0; i < 3; i++) for (int k = 0; k < 3; k++) variance += h[i] * _p[i, k] * h[k];
        for (int i = 0; i < 3; i++) mean += h[i] * _x[i];
        double cost = Math.Max(mean, NominalMovingW * h[0]) + Sigmas * Math.Sqrt(Math.Max(0, variance));
        return new(h[0], cost / 3600);
    }

    public void Learn(double seconds, double powerW, double speedMps, bool underWay)
    {
        if (!underWay || !(seconds > 0) || !double.IsFinite(powerW) || !double.IsFinite(speedMps) || speedMps < 0.05) return;
        _seconds += seconds;
        double k = Math.Min(1, seconds / Math.Min(MemorySeconds, _seconds + 20));
        (MeasuredMovingW, MeasuredSpeedMps) = (MeasuredMovingW + k * (powerW - MeasuredMovingW), MeasuredSpeedMps + k * (speedMps - MeasuredSpeedMps));
    }

    public EnergyForecast Way(double meters, double workSeconds, bool measured)
    {
        double seconds = meters / Math.Max(0.05, measured ? MeasuredSpeedMps : NominalSpeedMps);
        return new(seconds + workSeconds, ((measured ? MeasuredMovingW : NominalMovingW) * (seconds + workSeconds)) / 3600);
    }
}

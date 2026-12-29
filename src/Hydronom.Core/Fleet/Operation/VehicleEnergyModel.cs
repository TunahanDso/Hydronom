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
    /// <summary>Seconds of motion that the measured values rest on.</summary>
    public double EvidenceSeconds => _seconds;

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

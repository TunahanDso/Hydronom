namespace Hydronom.FleetAcceptance;

/// <summary>
/// Splits wall and simulation time into active mission, idle, and post-mission.
/// Time after the operation ends and the vehicles stop is never active mission time.
/// </summary>
public sealed class MissionClock
{
    public const double StoppedSpeedMps = 0.15;

    public double ActiveMissionS { get; private set; }
    public double IdleS { get; private set; }
    public double PostMissionS { get; private set; }
    public double ObservedS { get; private set; }
    public bool MissionEnded { get; private set; }
    public bool VehiclesStoppedAfterEnd { get; private set; }

    public void Observe(double dtS, bool operationRunning, IReadOnlyList<VehicleMotion> vehicles)
    {
        if (dtS <= 0 || !double.IsFinite(dtS)) return;
        ObservedS += dtS;
        bool anyMoving = vehicles.Any(v => v.Online && v.SpeedMps > StoppedSpeedMps);
        bool anyTask = vehicles.Any(v => v.Online && !string.IsNullOrEmpty(v.TaskId));
        if (!operationRunning) MissionEnded = true;

        if (MissionEnded && !anyMoving)
        {
            VehiclesStoppedAfterEnd = true;
            PostMissionS += dtS;
            IdleS += dtS;
            return;
        }

        if (operationRunning && (anyMoving || anyTask))
        {
            ActiveMissionS += dtS;
            return;
        }

        IdleS += dtS;
    }
}

public readonly record struct VehicleMotion(string Id, bool Online, double SpeedMps, string? TaskId);

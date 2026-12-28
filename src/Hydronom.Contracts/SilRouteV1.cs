namespace Hydronom.Contracts;

// Local pipe protocol. No socket addresses, controller overrides or physical output fields.
// Optional members are additive: a V1 peer that omits them keeps its original behaviour.
public sealed record SilRouteV1(int Version, string ProfileId, double RadiusM, Vector3SiV1[] Points,
    SilEnvironmentV1? Environment = null, SilObstacleV1[]? Obstacles = null, int? Seed = null, string? TwinMode = null)
{
    public const int MaxObstacles = 64;

    public bool IsValid() => Version == 1 && !string.IsNullOrWhiteSpace(ProfileId) &&
        double.IsFinite(RadiusM) && RadiusM > 0 && Points is { Length: > 0 and <= 256 } &&
        Points.All(p => p != null && p.IsFinite() && p.Z == 0 && Math.Sqrt(p.X*p.X + p.Y*p.Y) <= RadiusM) &&
        Environment?.IsValid() != false &&
        (Obstacles is null || (Obstacles.Length <= MaxObstacles && Obstacles.All(o => o?.IsValid() == true) &&
            Obstacles.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count() == Obstacles.Length)) &&
        TwinMode is null or "Disabled" or "Shadow" or "PredictiveAdvisory";
}

/// <summary>Only quantities that the Runtime physics consumes. Waves, fog and light are visual and never travel here.</summary>
public sealed record SilEnvironmentV1(double CurrentEastMps, double CurrentNorthMps, double WindNorthMps = 0)
{
    public bool IsValid() => Bounded(CurrentEastMps, 3) && Bounded(CurrentNorthMps, 3) && Bounded(WindNorthMps, 30);
    private static bool Bounded(double value, double limit) => double.IsFinite(value) && Math.Abs(value) <= limit;
}

public sealed record SilObstacleV1(string Id, double X, double Y, double RadiusM)
{
    public bool IsValid() => !string.IsNullOrWhiteSpace(Id) && double.IsFinite(X) && double.IsFinite(Y) &&
        double.IsFinite(RadiusM) && RadiusM is > 0 and <= 50;
}

// Position and attitude are the simulated plant state. Detail.Estimate is what the autonomy believes.
public sealed record SilObservationV1(int Version, string ProfileId, string VehicleId, long Sequence,
    double Seconds, Vector3SiV1 Position, double RollDeg, double PitchDeg, double YawDeg, string ControlMode,
    SilDetailV1? Detail = null);

public sealed record SilDetailV1(
    Vector3SiV1 VelocityWorldMps, Vector3SiV1 AngularVelocityDegSec, Vector3SiV1 ForceBodyN, Vector3SiV1 TorqueBodyNm,
    SilEstimateV1? Estimate, SilTaskProgressV1 Task, SilThrusterV1[] Thrusters, SilTwinStateV1? Twin,
    string IntentKind, string IntentReason, double SaturationRatio, double StepComputeMs);

public sealed record SilEstimateV1(Vector3SiV1 Position, double RollDeg, double PitchDeg, double YawDeg,
    Vector3SiV1 VelocityMps);

public sealed record SilTaskProgressV1(string Phase, string Reason, int WaypointIndex, int WaypointCount,
    double DistanceToWaypointM, bool Completed);

public sealed record SilThrusterV1(string Id, double Command, double ThrustN, bool Healthy);

/// <summary>Accepted twin state at its own simulation time. It is not a forecast of future motion.</summary>
public sealed record SilTwinStateV1(string Mode, double Seconds, Vector3SiV1 Position, double YawDeg,
    double PositionStdM, double VelocityStdMps, bool IsFresh, string ModelHash);

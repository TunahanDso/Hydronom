namespace Hydronom.Core.Fleet.Operation;

public enum FleetSensorState { Unknown, Available, Healthy, Degraded, Stale, Offline, Unavailable, Uncalibrated }

public sealed record SensorEvidence(string Kind, FleetSensorState State, double? LastSweepS)
{
    public static FleetSensorState Parse(string state) => state.ToLowerInvariant() switch
    {
        "healthy" => FleetSensorState.Healthy,
        "degraded" => FleetSensorState.Degraded,
        "stale" => FleetSensorState.Stale,
        "unavailable" or "disabled" => FleetSensorState.Unavailable,
        "offline" or "faulted" => FleetSensorState.Offline,
        "uncalibrated" => FleetSensorState.Uncalibrated,
        "available" => FleetSensorState.Available,
        _ => FleetSensorState.Unknown
    };

    public static FleetSensorState Sweep(double? at, double now) => at is null ? FleetSensorState.Available :
        !double.IsFinite(at.Value) || at.Value > now ? FleetSensorState.Unknown :
        now - at.Value > 15 ? FleetSensorState.Stale : FleetSensorState.Healthy;
}

public sealed record SensorBulletin(double PublishedS, SensorEvidence[] Sensors)
{
    public bool Permits(string kind, double now) => now - PublishedS is >= 0 and < 45 &&
        Sensors.Any(s => s.Kind == kind && s.State == FleetSensorState.Healthy &&
            (s.LastSweepS is null || SensorEvidence.Sweep(s.LastSweepS, now) == FleetSensorState.Healthy));
}

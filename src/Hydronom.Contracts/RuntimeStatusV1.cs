namespace Hydronom.Contracts;

/// <summary>Gateway observations, not a hardware safety or command-authority assertion.</summary>
public sealed record RuntimeStatusV1
{
    public const int Version = 1;
    public const string Path = "/api/v1/runtime/status";
    public required int SchemaVersion { get; init; }
    public required DateTimeOffset ObservedUtc { get; init; }
    public required bool RuntimeConnected { get; init; }
    public required DateTimeOffset? LastIngressUtc { get; init; }
    public required DateTimeOffset? LastVehicleTelemetryUtc { get; init; }
    public required string? ObservedVehicleId { get; init; }
    public required long ReceivedMessages { get; init; }
    public required bool? RuntimeSensorHealthy { get; init; }
    public required DateTimeOffset? LastRuntimeSensorObservationUtc { get; init; }

    public bool IsValid() =>
        SchemaVersion == Version && ObservedUtc != default &&
        ObservedUtc.Offset == TimeSpan.Zero && ReceivedMessages >= 0 &&
        ValidTimestamp(LastIngressUtc) && ValidTimestamp(LastVehicleTelemetryUtc) &&
        ValidTimestamp(LastRuntimeSensorObservationUtc) &&
        (RuntimeSensorHealthy.HasValue == LastRuntimeSensorObservationUtc.HasValue) &&
        (ObservedVehicleId is null || LastVehicleTelemetryUtc.HasValue);

    private bool ValidTimestamp(DateTimeOffset? time) =>
        !time.HasValue || (time.Value.Offset == TimeSpan.Zero &&
                           time.Value != default && time.Value <= ObservedUtc);
}

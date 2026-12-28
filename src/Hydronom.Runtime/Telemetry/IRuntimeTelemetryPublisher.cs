namespace Hydronom.Runtime.Telemetry;

/// <summary>
/// Runtime telemetry özetlerini dış tüketicilere yayınlayan ortak sözleşme.
/// Normal C# Primary akışta bu sensör verisini runtime'a almak için değil,
/// runtime'ın kendi operasyonel özetini Gateway/Ops tarafına taşımak için kullanılır.
/// </summary>
public interface IRuntimeTelemetryPublisher
{
    Task PublishAsync(RuntimeTelemetrySummary summary, CancellationToken cancellationToken = default);
}

/// <summary>
/// No-op telemetry summary sink used when Runtime operates with SensorSource:Type=None
/// (no TCP broadcast server) so the Sensor -> Fusion -> VehicleStateStore -> ObservabilityGate
/// pipeline still executes normally.
/// </summary>
public sealed class NullRuntimeTelemetryPublisher : IRuntimeTelemetryPublisher
{
    public static readonly NullRuntimeTelemetryPublisher Instance = new();

    private NullRuntimeTelemetryPublisher() { }

    public Task PublishAsync(RuntimeTelemetrySummary summary, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
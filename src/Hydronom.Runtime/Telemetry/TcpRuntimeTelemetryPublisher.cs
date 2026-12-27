using System.Text.Json;

namespace Hydronom.Runtime.Telemetry;

/// <summary>
/// RuntimeTelemetrySummary bilgisini TcpJsonServer üzerinden NDJSON olarak yayınlar.
/// Gateway tarafı type="RuntimeTelemetrySummary" alanı ile bu mesajı tanır.
/// </summary>
public sealed class TcpRuntimeTelemetryPublisher : IRuntimeTelemetryPublisher
{
    private readonly TcpJsonServer _server;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public TcpRuntimeTelemetryPublisher(TcpJsonServer server)
    {
        _server = server ?? throw new ArgumentNullException(nameof(server));
    }

    public Task PublishAsync(RuntimeTelemetrySummary summary, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        var payload = BuildPayload(summary);

        /*
         * TcpJsonServer.BroadcastAsync(object) kendi içinde JSON serialize edip
         * bağlı client'lara tek satır NDJSON olarak yazar.
         */
        return _server.BroadcastAsync(payload);
    }

    /// <summary>
    /// TelemetryBridge sözleşmesiyle birebir uyumlu, sürümlü ve kayıpsız NDJSON yükünü üretir.
    /// </summary>
    public static object BuildPayload(RuntimeTelemetrySummary summary)
    {
        var safe = summary.Sanitized();

        return new
        {
            type = "RuntimeTelemetrySummary",
            schemaVersion = safe.SchemaVersion,

            runtimeId = safe.RuntimeId,
            timestampUtc = safe.TimestampUtc,
            overallHealth = safe.OverallHealth,
            hasCriticalIssue = safe.HasCriticalIssue,
            hasWarnings = safe.HasWarnings,

            sensorCount = safe.SensorCount,
            healthySensorCount = safe.HealthySensorCount,
            anySensorSimulated = safe.AnySensorSimulated,
            allSensorsSimulated = safe.AllSensorsSimulated,
            anySensorReplay = safe.AnySensorReplay,

            capabilityCount = safe.CapabilityCount,
            availableCapabilityCount = safe.AvailableCapabilityCount,
            degradedCapabilityCount = safe.DegradedCapabilityCount,
            missingCapabilityCount = safe.MissingCapabilityCount,
            hasGlobalPositionCapability = safe.HasGlobalPositionCapability,
            hasLocalPositionCapability = safe.HasLocalPositionCapability,
            hasAttitudeCapability = safe.HasAttitudeCapability,
            hasDepthCapability = safe.HasDepthCapability,
            hasObstacleDetectionCapability = safe.HasObstacleDetectionCapability,
            capabilitySummary = safe.CapabilitySummary,

            fusionEngineName = safe.FusionEngineName,
            fusionProducedCandidate = safe.FusionProducedCandidate,
            fusionConfidence = safe.FusionConfidence,

            vehicleId = safe.VehicleId,
            activeProfileId = safe.ActiveProfileId,
            hasState = safe.HasState,
            stateTimestampUtc = safe.StateTimestampUtc,
            stateX = safe.StateX,
            stateY = safe.StateY,
            stateZ = safe.StateZ,
            stateYawDeg = safe.StateYawDeg,
            stateConfidence = safe.StateConfidence,

            lastStateDecision = safe.LastStateDecision,
            lastStateAccepted = safe.LastStateAccepted,
            acceptedStateUpdateCount = safe.AcceptedStateUpdateCount,
            rejectedStateUpdateCount = safe.RejectedStateUpdateCount,

            temporalEvidence = safe.TemporalEvidence is { } te ? ProjectTemporalEvidence(te) : null,

            summary = safe.Summary
        };
    }

    private static object ProjectTemporalEvidence(RuntimeTelemetryTemporalEvidence te) => new
    {
        domain = te.Domain,
        evaluatedUtc = te.EvaluatedUtc,
        cohortStartUtc = te.CohortStartUtc,
        cohortEndUtc = te.CohortEndUtc,
        oldestObservationUtc = te.OldestObservationUtc,
        horizontalPosition = ProjectComponent(te.HorizontalPosition),
        verticalPosition = ProjectComponent(te.VerticalPosition),
        yaw = ProjectComponent(te.Yaw),
        roll = ProjectComponent(te.Roll),
        pitch = ProjectComponent(te.Pitch),
        horizontalVelocity = ProjectComponent(te.HorizontalVelocity),
        verticalVelocity = ProjectComponent(te.VerticalVelocity),
        angularVelocity = ProjectComponent(te.AngularVelocity)
    };

    private static object ProjectComponent(RuntimeTelemetryComponentEvidence component) => new
    {
        mode = component.Mode,
        observation = component.Observation is { } obs ? ProjectObservation(obs) : null,
        previousObservation = component.PreviousObservation is { } prev ? ProjectObservation(prev) : null
    };

    private static object ProjectObservation(RuntimeTelemetryObservation observation) => new
    {
        sampleId = observation.SampleId,
        sensorId = observation.SensorId,
        sourceId = observation.SourceId,
        dataKind = observation.DataKind,
        captureUtc = observation.CaptureUtc,
        truthTraceId = observation.TruthTraceId
    };
}
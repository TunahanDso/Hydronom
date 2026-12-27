using System.Text.Json;

namespace Hydronom.Contracts;

/// <summary>
/// Versioned transport-independent envelope wrapping any Hydronom V1 telemetry payload.
/// Explicitly separates logical domain timestamps from real physical wall-clock UTC.
/// </summary>
public sealed record TelemetryEnvelopeV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.telemetry_envelope.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string MessageId { get; init; }
    public required string VehicleId { get; init; }
    public required long Sequence { get; init; }
    public required DomainProvenanceV1 Provenance { get; init; }
    public required DateTimeOffset DomainTimestampUtc { get; init; }
    public DateTimeOffset? RealWallClockUtc { get; init; }
    public double? SimulationElapsedSeconds { get; init; }
    public required string PayloadSchemaId { get; init; }
    public required int PayloadSchemaVersion { get; init; }
    public required JsonElement Payload { get; init; }

    public bool IsValid()
    {
        if (SchemaVersion != Version ||
            !string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) ||
            !ContractValidation.IsNonEmptyId(MessageId) ||
            !ContractValidation.IsValidVehicleId(VehicleId) ||
            Sequence < 0 ||
            Provenance is null || !Provenance.IsValid() ||
            !ContractValidation.IsNonEmptyId(PayloadSchemaId) ||
            PayloadSchemaVersion < 1 ||
            Payload.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!ContractValidation.IsValidClockSeparation(
                Provenance.ClockDomain,
                DomainTimestampUtc,
                RealWallClockUtc,
                SimulationElapsedSeconds))
        {
            return false;
        }

        if (Provenance.ClockDomain is ClockDomainV1.Simulation or ClockDomainV1.Replay &&
            !SimulationElapsedSeconds.HasValue)
        {
            return false;
        }

        return true;
    }

    public static TelemetryEnvelopeV1 Wrap<TPayload>(
        string messageId,
        string vehicleId,
        long sequence,
        DomainProvenanceV1 provenance,
        DateTimeOffset domainTimestampUtc,
        string payloadSchemaId,
        int payloadSchemaVersion,
        TPayload payload,
        DateTimeOffset? realWallClockUtc = null,
        double? simulationElapsedSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var element = JsonSerializer.SerializeToElement(payload, HydronomContractJson.DefaultOptions);

        return new TelemetryEnvelopeV1
        {
            SchemaVersion = Version,
            SchemaId = SchemaIdValue,
            MessageId = messageId,
            VehicleId = vehicleId,
            Sequence = sequence,
            Provenance = provenance,
            DomainTimestampUtc = domainTimestampUtc,
            RealWallClockUtc = realWallClockUtc,
            SimulationElapsedSeconds = simulationElapsedSeconds,
            PayloadSchemaId = payloadSchemaId,
            PayloadSchemaVersion = payloadSchemaVersion,
            Payload = element
        };
    }

    public bool TryUnwrap<TPayload>(out TPayload? payload)
    {
        if (Payload.ValueKind != JsonValueKind.Object)
        {
            payload = default;
            return false;
        }

        try
        {
            payload = Payload.Deserialize<TPayload>(HydronomContractJson.DefaultOptions);
            return payload is not null;
        }
        catch (JsonException)
        {
            payload = default;
            return false;
        }
    }
}

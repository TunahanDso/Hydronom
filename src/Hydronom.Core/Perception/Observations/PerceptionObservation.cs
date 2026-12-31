using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Hardware;

namespace Hydronom.Core.Perception.Observations;

/// <summary>
/// P13 Section 10: Platform- and sensor-independent common perception observation model.
/// Carries all 15 mandatory fields and strictly NEVER carries hidden simulation truth entity IDs
/// into Runtime decision-making or multi-vehicle tracking.
/// </summary>
public sealed record PerceptionObservation(
    string ObservationId,
    string SourceVehicleId,
    string SensorId,
    string SensorType,
    DateTime CaptureTimestampUtc,
    DateTime ReceivedTimestampUtc,
    string CoordinateFrame,
    Vec3 PositionEstimate,
    Vec3? VelocityEstimate,
    double MeasurementUncertaintyM,
    double Confidence01,
    WorldSarObjectCategory Classification,
    HardwareEvidenceSource Provenance,
    bool IsValid,
    DateTime ExpirationUtc,
    string DetectionLevel = "GeometryBasedDetection",
    string ModelFidelity = "PhysicalGeometricModel",
    double? VelocityUncertaintyMps = null,
    string? InvalidReason = null,
    IReadOnlyList<string>? RelayVehicleChain = null,
    string? SharedErrorSourceTag = null)
{
    /// <summary>
    /// Canonical origin key used by multi-vehicle tracking to prevent echo / relay confidence inflation
    /// when peers forward the same sensor observation across the fleet network.
    /// </summary>
    public string CanonicalOriginKey =>
        $"{SourceVehicleId.Trim().ToLowerInvariant()}|{SensorId.Trim().ToLowerInvariant()}|{CaptureTimestampUtc.ToUniversalTime().Ticks}|{(int)Classification}";

    public bool IsExpiredAt(DateTime utcNow) => utcNow > ExpirationUtc;

    public bool HasValidContract(out string? failureReason)
    {
        if (string.IsNullOrWhiteSpace(ObservationId))
        {
            failureReason = "MISSING_OBSERVATION_ID";
            return false;
        }
        if (string.IsNullOrWhiteSpace(SourceVehicleId))
        {
            failureReason = "MISSING_SOURCE_VEHICLE_ID";
            return false;
        }
        if (string.IsNullOrWhiteSpace(SensorId))
        {
            failureReason = "MISSING_SENSOR_ID";
            return false;
        }
        if (string.IsNullOrWhiteSpace(SensorType))
        {
            failureReason = "MISSING_SENSOR_TYPE";
            return false;
        }
        if (string.IsNullOrWhiteSpace(CoordinateFrame))
        {
            failureReason = "MISSING_COORDINATE_FRAME";
            return false;
        }
        if (CaptureTimestampUtc == default || CaptureTimestampUtc.Kind != DateTimeKind.Utc)
        {
            failureReason = "INVALID_CAPTURE_TIMESTAMP_UTC";
            return false;
        }
        if (ReceivedTimestampUtc == default || ReceivedTimestampUtc.Kind != DateTimeKind.Utc || ReceivedTimestampUtc < CaptureTimestampUtc)
        {
            failureReason = "INVALID_RECEIVED_TIMESTAMP_UTC";
            return false;
        }
        if (ExpirationUtc == default || ExpirationUtc.Kind != DateTimeKind.Utc || ExpirationUtc <= CaptureTimestampUtc)
        {
            failureReason = "INVALID_EXPIRATION_UTC";
            return false;
        }
        if (!double.IsFinite(PositionEstimate.X) || !double.IsFinite(PositionEstimate.Y) || !double.IsFinite(PositionEstimate.Z))
        {
            failureReason = "NON_FINITE_POSITION";
            return false;
        }
        if (VelocityEstimate is { } v && (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z)))
        {
            failureReason = "NON_FINITE_VELOCITY";
            return false;
        }
        if (!double.IsFinite(MeasurementUncertaintyM) || MeasurementUncertaintyM < 0.0)
        {
            failureReason = "INVALID_UNCERTAINTY";
            return false;
        }
        if (!double.IsFinite(Confidence01) || Confidence01 is < 0.0 or > 1.0)
        {
            failureReason = "INVALID_CONFIDENCE";
            return false;
        }
        if (!Enum.IsDefined(Provenance))
        {
            failureReason = "UNKNOWN_PROVENANCE";
            return false;
        }
        if (!IsValid)
        {
            failureReason = string.IsNullOrWhiteSpace(InvalidReason) ? "OBSERVATION_MARKED_INVALID" : InvalidReason;
            return false;
        }

        failureReason = null;
        return true;
    }

    /// <summary>
    /// Creates a relayed copy of this observation forwarded by another peer vehicle while preserving
    /// the original SourceVehicleId, SensorId, and CaptureTimestampUtc so anti-echo guards work.
    /// </summary>
    public PerceptionObservation CreateRelayedCopy(string relayingVehicleId, DateTime relayedReceivedUtc, string? newRelayObservationId = null)
    {
        var chain = new List<string>();
        if (RelayVehicleChain is not null) chain.AddRange(RelayVehicleChain);
        if (!string.IsNullOrWhiteSpace(relayingVehicleId)) chain.Add(relayingVehicleId.Trim());

        return this with
        {
            ObservationId = string.IsNullOrWhiteSpace(newRelayObservationId) ? ObservationId : newRelayObservationId.Trim(),
            ReceivedTimestampUtc = relayedReceivedUtc < CaptureTimestampUtc ? CaptureTimestampUtc : relayedReceivedUtc,
            RelayVehicleChain = chain
        };
    }
}

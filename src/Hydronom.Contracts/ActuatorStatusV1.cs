namespace Hydronom.Contracts;

/// <summary>
/// Platform-independent single actuator channel telemetry (thruster, rudder, wheel, rotor, servo, joint).
/// </summary>
public sealed record ActuatorChannelStatusV1
{
    public required string ActuatorId { get; init; }
    public required string ActuatorKind { get; init; }
    public required string FrameId { get; init; }
    public required bool IsEnabled { get; init; }
    public required bool IsHealthy { get; init; }
    public required double NormalizedCommand { get; init; }
    public double? EffortSi { get; init; }
    public string? EffortUnit { get; init; }
    public required bool IsSaturated { get; init; }
    public required bool IsReverseClamped { get; init; }
    public double? TemperatureC { get; init; }
    public string? FaultCode { get; init; }

    public bool IsValid() =>
        ContractValidation.IsNonEmptyId(ActuatorId) &&
        ContractValidation.IsNonEmptyId(ActuatorKind) &&
        ContractValidation.IsValidFrameId(FrameId) &&
        double.IsFinite(NormalizedCommand) &&
        NormalizedCommand >= -1.0 && NormalizedCommand <= 1.0 &&
        (!EffortSi.HasValue
            ? EffortUnit is null
            : double.IsFinite(EffortSi.Value) &&
              (string.Equals(EffortUnit, "N", StringComparison.Ordinal) ||
               string.Equals(EffortUnit, "N*m", StringComparison.Ordinal))) &&
        (!TemperatureC.HasValue || double.IsFinite(TemperatureC.Value));
}

/// <summary>
/// Versioned 6-DoF actuation and safety-limiter status telemetry contract in SI units (N, N*m).
/// </summary>
public sealed record ActuatorStatusV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.actuator_status.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string VehicleId { get; init; }
    public required DomainProvenanceV1 Provenance { get; init; }
    public required DateTimeOffset ObservedUtc { get; init; }
    public DateTimeOffset? RealWallClockUtc { get; init; }
    public required string BodyFrameId { get; init; }
    public required string BodyConvention { get; init; }
    public required string ForceUnit { get; init; }
    public required string TorqueUnit { get; init; }
    public required bool Armed { get; init; }
    public required bool EmergencyStopActive { get; init; }
    public required bool SafetyLimiterActive { get; init; }
    public required bool AnySaturated { get; init; }
    public required Vector3SiV1 RequestedForceN { get; init; }
    public required Vector3SiV1 RequestedTorqueNm { get; init; }
    public required Vector3SiV1 AppliedForceN { get; init; }
    public required Vector3SiV1 AppliedTorqueNm { get; init; }
    public required IReadOnlyList<ActuatorChannelStatusV1> Channels { get; init; }

    public bool IsValid()
    {
        if (SchemaVersion != Version ||
            !string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) ||
            !ContractValidation.IsValidVehicleId(VehicleId) ||
            Provenance is null || !Provenance.IsValid() ||
            !ContractValidation.IsValidClockSeparation(Provenance.ClockDomain, ObservedUtc, RealWallClockUtc) ||
            !ContractValidation.IsValidFrameId(BodyFrameId) ||
            !ContractValidation.IsValidBodyConvention(BodyConvention) ||
            !string.Equals(ForceUnit, "N", StringComparison.Ordinal) ||
            !string.Equals(TorqueUnit, "N*m", StringComparison.Ordinal) ||
            RequestedForceN is null || !RequestedForceN.IsFinite() ||
            RequestedTorqueNm is null || !RequestedTorqueNm.IsFinite() ||
            AppliedForceN is null || !AppliedForceN.IsFinite() ||
            AppliedTorqueNm is null || !AppliedTorqueNm.IsFinite() ||
            Channels is null)
        {
            return false;
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool anyChannelSaturated = false;
        foreach (var ch in Channels)
        {
            if (ch is null || !ch.IsValid() || !seenIds.Add(ch.ActuatorId))
            {
                return false;
            }

            if (ch.IsSaturated)
            {
                anyChannelSaturated = true;
            }
        }

        if (anyChannelSaturated && !AnySaturated)
        {
            return false;
        }

        return true;
    }
}

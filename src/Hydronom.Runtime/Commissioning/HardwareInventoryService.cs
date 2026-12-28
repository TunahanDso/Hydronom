using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Contracts;

namespace Hydronom.Runtime.Commissioning;

public sealed record HardwareProbeObservation(
    string ComponentId,
    string Kind,
    string Bus,
    string Address,
    string Unit,
    bool IsActuatorChannel,
    bool Responded,
    string? HardwareSignature,
    bool ObservedMotionOrCurrent,
    DateTimeOffset ObservedAtUtc,
    string? FrameId = null,
    Vector3SiV1? MountingPositionM = null,
    Vector3SiV1? MountingAxisDirection = null);

/// <summary>
/// HYD-AC-06: Host-side hardware inventory classifier mirroring <c>hydrust_core::inventory</c> invariants.
/// - PWM channel existence NEVER counts as proof of an attached motor.
/// - Missing bus response NEVER counts as confirmed hardware absence (recorded as Unknown + NoResponse).
/// - Address collisions and swapped hardware signatures are explicitly flagged.
/// </summary>
public sealed class HardwareInventoryService
{
    private readonly Dictionary<string, (ComponentEvidenceV1 Evidence, string? Signature)> _records = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ComponentEvidenceV1> Snapshot() =>
        _records.Values.Select(v => v.Evidence).OrderBy(e => e.ComponentId, StringComparer.Ordinal).ToArray();

    public ComponentEvidenceV1 RecordProbe(HardwareProbeObservation probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (string.IsNullOrWhiteSpace(probe.ComponentId))
            throw new ArgumentException("ComponentId required.", nameof(probe));

        // Check address collision with a distinct component on the same physical bus
        bool collision = !string.IsNullOrWhiteSpace(probe.Address) &&
            _records.Values.Any(existing =>
                !string.Equals(existing.Evidence.ComponentId, probe.ComponentId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.Evidence.Bus, probe.Bus, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.Evidence.Address, probe.Address, StringComparison.OrdinalIgnoreCase));

        bool swapped = _records.TryGetValue(probe.ComponentId, out var prev) &&
            probe.Responded &&
            !string.IsNullOrWhiteSpace(prev.Signature) &&
            !string.IsNullOrWhiteSpace(probe.HardwareSignature) &&
            !string.Equals(prev.Signature, probe.HardwareSignature, StringComparison.OrdinalIgnoreCase);

        EvidenceProvenanceKind provenance;
        ComponentHealthCodeV1 health;
        MotorPresenceEvidenceV1 motorEvidence;
        string? unknownReason = null;

        if (collision)
        {
            provenance = EvidenceProvenanceKind.Unknown;
            health = ComponentHealthCodeV1.Faulted;
            motorEvidence = probe.IsActuatorChannel ? MotorPresenceEvidenceV1.UnknownSilent : MotorPresenceEvidenceV1.NotApplicable;
            unknownReason = $"BUS_ADDRESS_COLLISION:{probe.Bus}@{probe.Address}";
        }
        else if (swapped)
        {
            provenance = EvidenceProvenanceKind.HardwareReported;
            health = ComponentHealthCodeV1.Degraded;
            motorEvidence = probe.IsActuatorChannel ? MotorPresenceEvidenceV1.UnverifiedChannelOnly : MotorPresenceEvidenceV1.NotApplicable;
            unknownReason = $"HARDWARE_IDENTITY_SWAPPED:{prev.Signature}->{probe.HardwareSignature}";
        }
        else if (probe.IsActuatorChannel)
        {
            if (probe.ObservedMotionOrCurrent)
            {
                provenance = EvidenceProvenanceKind.Measured;
                health = ComponentHealthCodeV1.Healthy;
                motorEvidence = MotorPresenceEvidenceV1.ConfirmedByCurrentOrMotion;
            }
            else
            {
                provenance = EvidenceProvenanceKind.HardwareReported;
                health = ComponentHealthCodeV1.Unknown;
                motorEvidence = MotorPresenceEvidenceV1.UnverifiedChannelOnly;
                unknownReason = "PWM_CHANNEL_DECLARED_NO_MOTOR_EVIDENCE";
            }
        }
        else if (probe.Responded && !string.IsNullOrWhiteSpace(probe.HardwareSignature))
        {
            provenance = EvidenceProvenanceKind.HardwareReported;
            health = ComponentHealthCodeV1.Healthy;
            motorEvidence = MotorPresenceEvidenceV1.NotApplicable;
        }
        else
        {
            provenance = EvidenceProvenanceKind.Unknown;
            health = ComponentHealthCodeV1.NoResponse;
            motorEvidence = MotorPresenceEvidenceV1.NotApplicable;
            unknownReason = "NO_RESPONSE_DOES_NOT_PROVE_ABSENCE";
        }

        var evidence = new ComponentEvidenceV1(
            SchemaVersion: 1,
            ComponentId: probe.ComponentId.Trim(),
            Kind: probe.Kind.Trim(),
            Bus: probe.Bus.Trim(),
            Address: probe.Address.Trim(),
            FrameId: probe.FrameId,
            Unit: probe.Unit.Trim(),
            ObservedAtUtc: probe.ObservedAtUtc,
            Provenance: provenance,
            Uncertainty: null,
            ValidMin: null,
            ValidMax: null,
            Health: health,
            MotorEvidence: motorEvidence,
            UnknownReason: unknownReason,
            MountingPositionM: probe.MountingPositionM,
            MountingAxisDirection: probe.MountingAxisDirection);

        _records[evidence.ComponentId] = (evidence, probe.HardwareSignature);
        return evidence;
    }
}

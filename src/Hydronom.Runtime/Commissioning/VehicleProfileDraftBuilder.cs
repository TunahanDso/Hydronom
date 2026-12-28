using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Core.Vehicles.Sensors;

namespace Hydronom.Runtime.Commissioning;

public sealed record MinimalUserPrompt(
    string ComponentId,
    string MissingField,
    string Question,
    EvidenceProvenanceKind CurrentProvenance);

public sealed record DraftComponentGeometry(
    string ComponentId,
    string Kind,
    string? FrameId,
    Vector3SiV1? MountingPositionM,
    Vector3SiV1? MountingAxisDirection,
    EvidenceProvenanceKind GeometryProvenance,
    string? UnknownReason);

public sealed record MissionEligibilityEntry(
    string MissionObjective,
    bool Eligible,
    string Reason);

public sealed record VehicleProfileDraftReport(
    string VehicleId,
    string DraftProfileId,
    IReadOnlyList<DraftComponentGeometry> Components,
    IReadOnlyList<MinimalUserPrompt> RequiredUserPrompts,
    IReadOnlyList<MissionEligibilityEntry> MissionEligibility,
    bool ReadyForStrictProfileMaterialization);

/// <summary>
/// HYD-AC-07: Builds an inspectable vehicle profile draft, minimal user prompt list, and mission
/// eligibility report from discovered <see cref="ComponentEvidenceV1"/>.
/// Strict invariants:
/// - Unknown lever arm or axis direction stays <c>null</c> (NEVER defaults to 0.0!).
/// - Missing capability blocks ONLY the affected mission objective (e.g. missing GNSS blocks GlobalWaypoint, not HeadingHold).
/// - Dual IMUs or inverted/unknown axes emit explicit minimal user prompts.
/// </summary>
public sealed class VehicleProfileDraftBuilder
{
    public VehicleProfileDraftReport BuildDraft(
        string vehicleId,
        string draftProfileId,
        IReadOnlyList<ComponentEvidenceV1> discoveredComponents)
    {
        ArgumentNullException.ThrowIfNull(discoveredComponents);
        var components = new List<DraftComponentGeometry>();
        var prompts = new List<MinimalUserPrompt>();

        int healthyImus = 0;
        bool hasHealthyGnss = false;
        bool hasHealthyDepth = false;
        bool hasVerifiedThrust = false;
        bool hasYawAuthority = false;

        foreach (var comp in discoveredComponents)
        {
            bool posKnown = comp.MountingPositionM is not null;
            bool axisKnown = comp.MountingAxisDirection is not null;
            var geomProv = (posKnown && axisKnown)
                ? comp.Provenance
                : EvidenceProvenanceKind.Unknown;

            string? unknownReason = null;
            if (!posKnown)
            {
                unknownReason = "MOUNTING_POSITION_UNKNOWN";
                prompts.Add(new MinimalUserPrompt(
                    comp.ComponentId,
                    "MountingPositionM",
                    $"Specify mounting position [x,y,z] in base_link metres for '{comp.ComponentId}' ({comp.Kind}).",
                    EvidenceProvenanceKind.Unknown));
            }
            if (!axisKnown)
            {
                unknownReason = unknownReason is null ? "MOUNTING_AXIS_UNKNOWN" : $"{unknownReason}|MOUNTING_AXIS_UNKNOWN";
                prompts.Add(new MinimalUserPrompt(
                    comp.ComponentId,
                    "MountingAxisDirection",
                    $"Specify unit orientation/thrust axis for '{comp.ComponentId}' ({comp.Kind}).",
                    EvidenceProvenanceKind.Unknown));
            }
            if (comp.MotorEvidence == MotorPresenceEvidenceV1.UnverifiedChannelOnly)
            {
                prompts.Add(new MinimalUserPrompt(
                    comp.ComponentId,
                    "MotorAttachment",
                    $"Confirm whether a physical actuator/ESC is attached to channel '{comp.ComponentId}' (PWM presence alone is unverified).",
                    EvidenceProvenanceKind.Unknown));
            }

            components.Add(new DraftComponentGeometry(
                comp.ComponentId,
                comp.Kind,
                comp.FrameId,
                comp.MountingPositionM, // Strictly null when unknown — NEVER defaulted to (0,0,0)!
                comp.MountingAxisDirection,
                geomProv,
                unknownReason));

            if (comp.Health == ComponentHealthCodeV1.Healthy)
            {
                if (comp.Kind.Equals("Imu", StringComparison.OrdinalIgnoreCase)) healthyImus++;
                if (comp.Kind.Equals("Gps", StringComparison.OrdinalIgnoreCase) || comp.Kind.Equals("Gnss", StringComparison.OrdinalIgnoreCase)) hasHealthyGnss = true;
                if (comp.Kind.Equals("DepthSensor", StringComparison.OrdinalIgnoreCase)) hasHealthyDepth = true;
            }

            if (comp.MotorEvidence == MotorPresenceEvidenceV1.ConfirmedByCurrentOrMotion && posKnown && axisKnown)
            {
                hasVerifiedThrust = true;
                var p = comp.MountingPositionM!;
                var d = comp.MountingAxisDirection!;
                double tz = p.X * d.Y - p.Y * d.X;
                if (Math.Abs(tz) > 1e-4)
                    hasYawAuthority = true;
            }
        }

        if (healthyImus > 1)
        {
            prompts.Add(new MinimalUserPrompt(
                "imu_selection",
                "PrimaryImuId",
                $"Detected {healthyImus} healthy IMUs; designate primary IMU for attitude fusion.",
                EvidenceProvenanceKind.Unknown));
        }

        var eligibility = new List<MissionEligibilityEntry>
        {
            new("AttitudeStabilize", healthyImus >= 1, healthyImus >= 1 ? "ELIGIBLE" : "MISSING_HEALTHY_IMU"),
            new("HeadingHold", healthyImus >= 1 && hasYawAuthority,
                healthyImus < 1 ? "MISSING_HEALTHY_IMU" : (!hasYawAuthority ? "MISSING_VERIFIED_YAW_AUTHORITY" : "ELIGIBLE")),
            new("DepthHold", healthyImus >= 1 && hasHealthyDepth,
                !hasHealthyDepth ? "MISSING_DEPTH_SENSOR" : (healthyImus < 1 ? "MISSING_HEALTHY_IMU" : "ELIGIBLE")),
            new("GlobalWaypoint", healthyImus >= 1 && hasHealthyGnss && hasVerifiedThrust && hasYawAuthority,
                !hasHealthyGnss ? "MISSING_GNSS_ONLY_BLOCKS_GLOBAL_WAYPOINT"
                    : (!hasVerifiedThrust ? "MISSING_VERIFIED_THRUST"
                        : (!hasYawAuthority ? "MISSING_VERIFIED_YAW_AUTHORITY" : "ELIGIBLE")))
        };

        return new VehicleProfileDraftReport(
            VehicleId: vehicleId.Trim(),
            DraftProfileId: draftProfileId.Trim(),
            Components: components,
            RequiredUserPrompts: prompts,
            MissionEligibility: eligibility,
            ReadyForStrictProfileMaterialization: prompts.Count == 0 && healthyImus >= 1);
    }
}

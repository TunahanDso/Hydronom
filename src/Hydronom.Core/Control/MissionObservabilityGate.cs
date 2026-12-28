using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;

namespace Hydronom.Core.Control
{
    [Flags]
    public enum RequiredMotionAxes
    {
        None = 0,
        HorizontalPosition = 1 << 0,
        VerticalPosition = 1 << 1,
        Heading = 1 << 2,
        Attitude = 1 << 3,
        HorizontalVelocity = 1 << 4,
        VerticalVelocity = 1 << 5,
        AngularVelocity = 1 << 6
    }

    public enum MissionObjectiveKind
    {
        HeadingHold = 0,
        DepthHold = 1,
        AttitudeStabilize = 2,
        HoldStation = 3,
        GlobalWaypoint = 4,
        ThreeDimensionalWaypoint = 5
    }

    public sealed record MissionObservabilityRequirement(
        MissionObjectiveKind ObjectiveKind,
        RequiredMotionAxes RequiredAxes,
        double MaxObservationAgeMs = 2_000.0,
        double MinAggregateConfidence = 0.45,
        bool AllowHeldHorizontal = false,
        bool AllowHeldVertical = false,
        bool RequireActuationCapability = true)
    {
        public static MissionObservabilityRequirement ForObjective(
            MissionObjectiveKind kind,
            double maxObservationAgeMs = 2_000.0,
            double minAggregateConfidence = 0.45)
        {
            var axes = kind switch
            {
                MissionObjectiveKind.HeadingHold => RequiredMotionAxes.Heading,
                MissionObjectiveKind.DepthHold => RequiredMotionAxes.VerticalPosition | RequiredMotionAxes.Heading,
                MissionObjectiveKind.AttitudeStabilize => RequiredMotionAxes.Attitude | RequiredMotionAxes.Heading,
                MissionObjectiveKind.HoldStation => RequiredMotionAxes.HorizontalPosition | RequiredMotionAxes.Heading,
                MissionObjectiveKind.GlobalWaypoint => RequiredMotionAxes.HorizontalPosition | RequiredMotionAxes.Heading,
                MissionObjectiveKind.ThreeDimensionalWaypoint =>
                    RequiredMotionAxes.HorizontalPosition | RequiredMotionAxes.VerticalPosition | RequiredMotionAxes.Heading,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), $"Unsupported objective kind '{kind}'.")
            };

            return new MissionObservabilityRequirement(
                ObjectiveKind: kind,
                RequiredAxes: axes,
                MaxObservationAgeMs: maxObservationAgeMs,
                MinAggregateConfidence: minAggregateConfidence,
                AllowHeldHorizontal: false,
                AllowHeldVertical: false,
                RequireActuationCapability: true);
        }
    }

    public sealed record AxisObservabilityCheck(
        string AxisName,
        bool Required,
        bool ProfileCapable,
        bool ObservationValid,
        FusionComponentMode Mode,
        double? ObservationAgeMs,
        string Reason);

    public sealed record MissionObservabilityDecision(
        bool IsAuthorized,
        MissionObjectiveKind ObjectiveKind,
        double AggregateConfidence,
        bool AggregateConfidenceMet,
        IReadOnlyList<AxisObservabilityCheck> AxisChecks,
        IReadOnlyList<string> FailureReasons,
        string Summary);

    /// <summary>
    /// Separates scalar fusion confidence (e.g. 0.45 degraded threshold) from per-axis
    /// observation freshness, measurement mode, and vehicle profile capability (HYD-B03).
    ///
    /// Guarantees:
    /// - A GPS-less vehicle with valid IMU + Depth can authorize DepthHold / HeadingHold.
    /// - The same vehicle CANNOT authorize GlobalWaypoint solely because aggregate confidence >= 0.45.
    /// - A stale or held horizontal observation rejects GlobalWaypoint even when IMU keeps aggregate confidence high.
    /// </summary>
    public static class MissionObservabilityGate
    {
        public static MissionObservabilityDecision Evaluate(
            MissionObservabilityRequirement requirement,
            VehicleProfile profile,
            FusedState state,
            DateTime evaluationUtc)
        {
            return EvaluateCore(
                requirement: requirement,
                profile: profile,
                stateValid: state.IsValid,
                confidenceInput: state.Quality.Confidence,
                stateTimestampUtc: state.TimestampUtc,
                temporalEvidence: state.TemporalEvidence,
                evaluationUtc: evaluationUtc);
        }

        public static MissionObservabilityDecision Evaluate(
            MissionObservabilityRequirement requirement,
            VehicleProfile profile,
            VehicleOperationalState state,
            DateTime evaluationUtc)
        {
            var isValid = state.IsFinite &&
                          state.TimestampUtc != default &&
                          state.TimestampUtc.Kind == DateTimeKind.Utc &&
                          state.SourceKind != VehicleStateSourceKind.Unknown;

            return EvaluateCore(
                requirement: requirement,
                profile: profile,
                stateValid: isValid,
                confidenceInput: state.Confidence,
                stateTimestampUtc: state.TimestampUtc,
                temporalEvidence: state.TemporalEvidence,
                evaluationUtc: evaluationUtc);
        }

        private static MissionObservabilityDecision EvaluateCore(
            MissionObservabilityRequirement requirement,
            VehicleProfile profile,
            bool stateValid,
            double confidenceInput,
            DateTime stateTimestampUtc,
            FusionTemporalEvidence? temporalEvidence,
            DateTime evaluationUtc)
        {
            ArgumentNullException.ThrowIfNull(requirement);
            ArgumentNullException.ThrowIfNull(profile);

            if (!double.IsFinite(requirement.MaxObservationAgeMs) || requirement.MaxObservationAgeMs <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(requirement), "MaxObservationAgeMs must be finite and positive.");
            if (!double.IsFinite(requirement.MinAggregateConfidence) || requirement.MinAggregateConfidence < 0.0 || requirement.MinAggregateConfidence > 1.0)
                throw new ArgumentOutOfRangeException(nameof(requirement), "MinAggregateConfidence must be within [0, 1].");
            if (evaluationUtc == default || evaluationUtc.Kind != DateTimeKind.Utc)
                throw new ArgumentException("evaluationUtc must be a valid UTC timestamp.", nameof(evaluationUtc));

            var failures = new List<string>();
            var checks = new List<AxisObservabilityCheck>();

            var confidence = double.IsFinite(confidenceInput) ? confidenceInput : 0.0;
            var aggregateConfidenceMet = stateValid && confidence >= requirement.MinAggregateConfidence;
            if (!stateValid)
                failures.Add("FUSED_STATE_INVALID");
            if (!aggregateConfidenceMet)
                failures.Add($"CONFIDENCE_BELOW_THRESHOLD:{confidence:F3}<{requirement.MinAggregateConfidence:F3}");

            if (temporalEvidence is not { } evidence || !evidence.IsValidFor(stateTimestampUtc))
            {
                failures.Add("TEMPORAL_EVIDENCE_MISSING_OR_INVALID");
                return new MissionObservabilityDecision(
                    IsAuthorized: false,
                    ObjectiveKind: requirement.ObjectiveKind,
                    AggregateConfidence: confidence,
                    AggregateConfidenceMet: aggregateConfidenceMet,
                    AxisChecks: checks,
                    FailureReasons: failures,
                    Summary: $"REJECTED({requirement.ObjectiveKind}): {string.Join(", ", failures)}");
            }

            var capability = VehicleCapabilityProfileFactory.FromVehicleProfile(profile);
            var hasSailWindPropulsion =
                profile.Actuation.Enabled &&
                profile.Actuation.HasSailAuthority &&
                profile.Actuation.HasRudderAuthority;
            var hasForwardActuation = capability.PositiveSurgeAuthority > 1e-6 || hasSailWindPropulsion;
            var hasYawActuation = capability.CanGenerateYawMoment ||
                (profile.Actuation.Enabled && profile.Actuation.HasRudderAuthority);
            var hasVerticalActuation =
                profile.Actuation.Enabled &&
                profile.Actuation.ActiveThrusters.Any(t =>
                    Math.Abs(t.Direction.Z) > 1e-3 && t.MaxForwardThrustN > 0.0);

            CheckAxis(
                axisName: "HorizontalPosition",
                required: requirement.RequiredAxes.HasFlag(RequiredMotionAxes.HorizontalPosition),
                profileCapable: profile.Sensors.Enabled && profile.Sensors.HasGps &&
                                (!requirement.RequireActuationCapability || hasForwardActuation),
                component: evidence.HorizontalPosition,
                allowHeld: requirement.AllowHeldHorizontal,
                maxAgeMs: requirement.MaxObservationAgeMs,
                evaluationUtc: evaluationUtc,
                checks: checks,
                failures: failures);

            CheckAxis(
                axisName: "VerticalPosition",
                required: requirement.RequiredAxes.HasFlag(RequiredMotionAxes.VerticalPosition),
                profileCapable: profile.Sensors.Enabled && profile.Sensors.HasDepthSensor &&
                                (!requirement.RequireActuationCapability || hasVerticalActuation),
                component: evidence.VerticalPosition,
                allowHeld: requirement.AllowHeldVertical,
                maxAgeMs: requirement.MaxObservationAgeMs,
                evaluationUtc: evaluationUtc,
                checks: checks,
                failures: failures);

            CheckAxis(
                axisName: "Heading",
                required: requirement.RequiredAxes.HasFlag(RequiredMotionAxes.Heading),
                profileCapable: profile.Sensors.Enabled && profile.Sensors.HasImu &&
                                (!requirement.RequireActuationCapability || hasYawActuation),
                component: evidence.Yaw,
                allowHeld: false,
                maxAgeMs: requirement.MaxObservationAgeMs,
                evaluationUtc: evaluationUtc,
                checks: checks,
                failures: failures);

            if (requirement.RequiredAxes.HasFlag(RequiredMotionAxes.Attitude))
            {
                var imuCapable = profile.Sensors.Enabled && profile.Sensors.HasImu;
                CheckAxis("Roll", true, imuCapable, evidence.Roll, false, requirement.MaxObservationAgeMs, evaluationUtc, checks, failures);
                CheckAxis("Pitch", true, imuCapable, evidence.Pitch, false, requirement.MaxObservationAgeMs, evaluationUtc, checks, failures);
            }

            if (requirement.RequiredAxes.HasFlag(RequiredMotionAxes.HorizontalVelocity))
            {
                CheckAxis("HorizontalVelocity", true, profile.Sensors.Enabled && profile.Sensors.HasGps,
                    evidence.HorizontalVelocity, false, requirement.MaxObservationAgeMs, evaluationUtc, checks, failures);
            }

            if (requirement.RequiredAxes.HasFlag(RequiredMotionAxes.VerticalVelocity))
            {
                CheckAxis("VerticalVelocity", true, profile.Sensors.Enabled && profile.Sensors.HasDepthSensor,
                    evidence.VerticalVelocity, false, requirement.MaxObservationAgeMs, evaluationUtc, checks, failures);
            }

            if (requirement.RequiredAxes.HasFlag(RequiredMotionAxes.AngularVelocity))
            {
                CheckAxis("AngularVelocity", true, profile.Sensors.Enabled && profile.Sensors.HasImu,
                    evidence.AngularVelocity, false, requirement.MaxObservationAgeMs, evaluationUtc, checks, failures);
            }

            var authorized = aggregateConfidenceMet && failures.Count == 0;
            var summary = authorized
                ? $"AUTHORIZED({requirement.ObjectiveKind}): confidence={confidence:F2}, axes={checks.Count(c => c.Required)}/{checks.Count(c => c.Required)} valid"
                : $"REJECTED({requirement.ObjectiveKind}): {string.Join(", ", failures)}";

            return new MissionObservabilityDecision(
                IsAuthorized: authorized,
                ObjectiveKind: requirement.ObjectiveKind,
                AggregateConfidence: confidence,
                AggregateConfidenceMet: aggregateConfidenceMet,
                AxisChecks: checks,
                FailureReasons: failures,
                Summary: summary);
        }

        private static void CheckAxis(
            string axisName,
            bool required,
            bool profileCapable,
            FusionComponentEvidence component,
            bool allowHeld,
            double maxAgeMs,
            DateTime evaluationUtc,
            List<AxisObservabilityCheck> checks,
            List<string> failures)
        {
            double? ageMs = null;
            if (component.Observation is { } obs && obs.CaptureUtc != default && obs.CaptureUtc.Kind == DateTimeKind.Utc)
                ageMs = (evaluationUtc - obs.CaptureUtc).TotalMilliseconds;

            if (!required)
            {
                checks.Add(new AxisObservabilityCheck(axisName, false, profileCapable, true, component.Mode, ageMs, "NOT_REQUIRED"));
                return;
            }

            if (!profileCapable)
            {
                var reason = $"PROFILE_CAPABILITY_MISSING:{axisName}";
                failures.Add(reason);
                checks.Add(new AxisObservabilityCheck(axisName, true, false, false, component.Mode, ageMs, reason));
                return;
            }

            if (component.Mode == FusionComponentMode.Unavailable)
            {
                var reason = $"AXIS_UNAVAILABLE:{axisName}";
                failures.Add(reason);
                checks.Add(new AxisObservabilityCheck(axisName, true, true, false, component.Mode, ageMs, reason));
                return;
            }

            if (component.Mode == FusionComponentMode.Held && !allowHeld)
            {
                var reason = $"AXIS_HELD_NOT_OBSERVED:{axisName}";
                failures.Add(reason);
                checks.Add(new AxisObservabilityCheck(axisName, true, true, false, component.Mode, ageMs, reason));
                return;
            }

            if (!ageMs.HasValue || !double.IsFinite(ageMs.Value) || ageMs.Value < 0.0)
            {
                var reason = $"AXIS_TIMESTAMP_INVALID:{axisName}";
                failures.Add(reason);
                checks.Add(new AxisObservabilityCheck(axisName, true, true, false, component.Mode, ageMs, reason));
                return;
            }

            if (ageMs.Value > maxAgeMs)
            {
                var reason = $"AXIS_OBSERVATION_STALE:{axisName}:{ageMs.Value:F0}ms>{maxAgeMs:F0}ms";
                failures.Add(reason);
                checks.Add(new AxisObservabilityCheck(axisName, true, true, false, component.Mode, ageMs, reason));
                return;
            }

            checks.Add(new AxisObservabilityCheck(axisName, true, true, true, component.Mode, ageMs, "OK"));
        }
    }
}

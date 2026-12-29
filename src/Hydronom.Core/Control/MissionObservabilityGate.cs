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
        /// <summary>Axes that the vehicle must be able to move in. The other required axes are only observed.</summary>
        public RequiredMotionAxes ControlledAxes { get; init; } = RequiredAxes;
        /// <summary>The vehicle must be able to stay at a point, for a hold in the plane or in space.</summary>
        public bool RequiresStationKeeping { get; init; } = ObjectiveKind == MissionObjectiveKind.HoldStation;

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
                RequireActuationCapability: true)
            {
                // A height hold keeps the attitude but turns nowhere, so it only needs to see the heading.
                ControlledAxes = kind == MissionObjectiveKind.DepthHold ? RequiredMotionAxes.VerticalPosition : axes
            };
        }
    }

    /// <summary>One capability that the mission needs and the profile does not have.</summary>
    /// <param name="Observation">True when a sensor is missing, false when the vehicle cannot move that way.</param>
    /// <param name="Reason">The evaluator's own reason (<see cref="PlatformCapabilityEvaluator"/>).</param>
    public sealed record MissionCapabilityGap(string Axis, bool Observation, string Reason)
    {
        public string Code => $"PROFILE_CAPABILITY_MISSING:{Axis}:{(Observation ? "NOT_OBSERVABLE" : "NOT_CONTROLLABLE")}:{Reason}";
    }

    public sealed record AxisObservabilityCheck(
        string AxisName,
        bool Required,
        bool ProfileCapable,
        bool ObservationValid,
        FusionComponentMode Mode,
        double? ObservationAgeMs,
        string Reason)
    {
        /// <summary>Whether the vehicle can move in this axis, apart from seeing it. Null for axes that are only measured.</summary>
        public bool? Controllable { get; init; }
    }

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
        /// <summary>
        /// The static half of the gate: what the profile lacks for this mission. The running gate, the SIL profile report and Studio all use it,
        /// so they cannot disagree. It looks at sensors and forces only, never at a name or a vehicle type.
        /// </summary>
        public static IReadOnlyList<MissionCapabilityGap> CapabilityGaps(MissionObservabilityRequirement requirement, PlatformCapabilityReport platform)
        {
            ArgumentNullException.ThrowIfNull(requirement);
            ArgumentNullException.ThrowIfNull(platform);
            var gaps = new List<MissionCapabilityGap>();
            void Axis(RequiredMotionAxes axis, PlatformCapabilityStatus observed, PlatformCapabilityStatus controlled)
            {
                if (!requirement.RequiredAxes.HasFlag(axis)) return;
                if (!observed.ProfileSupported) gaps.Add(new(axis.ToString(), true, observed.Reason));
                if (requirement.RequireActuationCapability && requirement.ControlledAxes.HasFlag(axis) && !controlled.ProfileSupported)
                    gaps.Add(new(axis.ToString(), false, controlled.Reason));
            }
            Axis(RequiredMotionAxes.HorizontalPosition, platform.HorizontalPositionObservable, platform.ControlledForwardMotion);
            Axis(RequiredMotionAxes.VerticalPosition, platform.VerticalPositionObservable, platform.ControlledVerticalMotion);
            Axis(RequiredMotionAxes.Heading, platform.HeadingObservable, platform.ControlledHeadingChange);
            if (requirement.RequiresStationKeeping && gaps.Count == 0 && !platform.StationKeeping.ProfileSupported)
                gaps.Add(new("StationKeeping", false, platform.StationKeeping.Reason));
            return gaps;
        }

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

            var platformCap = PlatformCapabilityEvaluator.EvaluateStatic(profile);
            var gaps = CapabilityGaps(requirement, platformCap);
            string? Gap(string axis) => gaps.Where(g => g.Axis == axis).Select(g => g.Code).DefaultIfEmpty(null).Aggregate((a, b) => a + ", " + b);

            CheckAxis(
                axisName: "HorizontalPosition",
                required: requirement.RequiredAxes.HasFlag(RequiredMotionAxes.HorizontalPosition),
                capabilityGap: Gap("HorizontalPosition"),
                observable: platformCap.HorizontalPositionObservable.ProfileSupported,
                controllable: platformCap.ControlledForwardMotion.ProfileSupported,
                component: evidence.HorizontalPosition,
                allowHeld: requirement.AllowHeldHorizontal,
                maxAgeMs: requirement.MaxObservationAgeMs,
                evaluationUtc: evaluationUtc,
                checks: checks,
                failures: failures);

            CheckAxis(
                axisName: "VerticalPosition",
                required: requirement.RequiredAxes.HasFlag(RequiredMotionAxes.VerticalPosition),
                capabilityGap: Gap("VerticalPosition"),
                observable: platformCap.VerticalPositionObservable.ProfileSupported,
                controllable: platformCap.ControlledVerticalMotion.ProfileSupported,
                component: evidence.VerticalPosition,
                allowHeld: requirement.AllowHeldVertical,
                maxAgeMs: requirement.MaxObservationAgeMs,
                evaluationUtc: evaluationUtc,
                checks: checks,
                failures: failures);

            CheckAxis(
                axisName: "Heading",
                required: requirement.RequiredAxes.HasFlag(RequiredMotionAxes.Heading),
                capabilityGap: Gap("Heading"),
                observable: platformCap.HeadingObservable.ProfileSupported,
                controllable: platformCap.ControlledHeadingChange.ProfileSupported,
                component: evidence.Yaw,
                allowHeld: false,
                maxAgeMs: requirement.MaxObservationAgeMs,
                evaluationUtc: evaluationUtc,
                checks: checks,
                failures: failures);

            if (Gap("StationKeeping") is { } station) failures.Add(station);

            string? Lacks(bool capable, string axis) => capable ? null : $"PROFILE_CAPABILITY_MISSING:{axis}:NOT_OBSERVABLE:NO_SENSOR";
            if (requirement.RequiredAxes.HasFlag(RequiredMotionAxes.Attitude))
            {
                var imuCapable = profile.Sensors.Enabled && profile.Sensors.HasImu;
                CheckAxis("Roll", true, Lacks(imuCapable, "Roll"), true, null, evidence.Roll, false, requirement.MaxObservationAgeMs, evaluationUtc, checks, failures);
                CheckAxis("Pitch", true, Lacks(imuCapable, "Pitch"), true, null, evidence.Pitch, false, requirement.MaxObservationAgeMs, evaluationUtc, checks, failures);
            }

            if (requirement.RequiredAxes.HasFlag(RequiredMotionAxes.HorizontalVelocity))
            {
                CheckAxis("HorizontalVelocity", true, Lacks(profile.Sensors.Enabled && profile.Sensors.HasGps, "HorizontalVelocity"), true, null,
                    evidence.HorizontalVelocity, false, requirement.MaxObservationAgeMs, evaluationUtc, checks, failures);
            }

            if (requirement.RequiredAxes.HasFlag(RequiredMotionAxes.VerticalVelocity))
            {
                CheckAxis("VerticalVelocity", true, Lacks(profile.Sensors.Enabled && profile.Sensors.HasDepthSensor, "VerticalVelocity"), true, null,
                    evidence.VerticalVelocity, false, requirement.MaxObservationAgeMs, evaluationUtc, checks, failures);
            }

            if (requirement.RequiredAxes.HasFlag(RequiredMotionAxes.AngularVelocity))
            {
                CheckAxis("AngularVelocity", true, Lacks(profile.Sensors.Enabled && profile.Sensors.HasImu, "AngularVelocity"), true, null,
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
            string? capabilityGap,
            bool observable,
            bool? controllable,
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
                Add(false, observable && controllable != false, true, "NOT_REQUIRED");
                return;
            }

            if (capabilityGap is not null)
            {
                failures.Add(capabilityGap);
                Add(true, false, false, capabilityGap);
                return;
            }

            if (component.Mode == FusionComponentMode.Unavailable)
            {
                var reason = $"AXIS_UNAVAILABLE:{axisName}";
                failures.Add(reason);
                Add(true, true, false, reason);
                return;
            }

            if (component.Mode == FusionComponentMode.Held && !allowHeld)
            {
                var reason = $"AXIS_HELD_NOT_OBSERVED:{axisName}";
                failures.Add(reason);
                Add(true, true, false, reason);
                return;
            }

            if (!ageMs.HasValue || !double.IsFinite(ageMs.Value) || ageMs.Value < 0.0)
            {
                var reason = $"AXIS_TIMESTAMP_INVALID:{axisName}";
                failures.Add(reason);
                Add(true, true, false, reason);
                return;
            }

            if (ageMs.Value > maxAgeMs)
            {
                var reason = $"AXIS_OBSERVATION_STALE:{axisName}:{ageMs.Value:F0}ms>{maxAgeMs:F0}ms";
                failures.Add(reason);
                Add(true, true, false, reason);
                return;
            }

            Add(true, true, true, "OK");

            void Add(bool needed, bool capable, bool valid, string reason) =>
                checks.Add(new AxisObservabilityCheck(axisName, needed, capable, valid, component.Mode, ageMs, reason) { Controllable = controllable });
        }
    }
}

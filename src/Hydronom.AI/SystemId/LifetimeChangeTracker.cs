using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.AI.SystemId;

public enum LifetimeDriftClassification
{
    Nominal,
    TransientDisturbanceIgnored,
    PersistentPayloadOrDragShift,
    SensorBiasDrift,
    ActuatorFaultOrThrustLoss,
    AmbiguousDeviation
}

public sealed record ResidualWindowSample(
    double WindowStartSeconds,
    double MeanPositionResidualM,
    double MeanVelocityResidualMps,
    double MeanSensorInnovationM,
    double ThrustAsymmetryRatio,
    double AmbientDisturbanceMps);

public sealed record LifetimeChangeAssessment(
    LifetimeDriftClassification Classification,
    bool RecommendRecalibration,
    bool MutateProfileAutomatically,
    bool BlockNominalModelLearning,
    string AffectedModelSection,
    string Reason);

/// <summary>
/// HYD-AC-17: Lifetime change &amp; degradation tracker separating transient environmental disturbances,
/// persistent payload/drag shifts, sensor bias drift, actuator thrust loss/faults, and ambiguous deviations.
/// - Transient gusts NEVER alter profile versions.
/// - Actuator faults explicitly BLOCK nominal dynamics learning (never learn a broken thruster as normal!).
/// - Ambiguous signals remain explicitly AmbiguousDeviation.
/// </summary>
public sealed class LifetimeChangeTracker
{
    public LifetimeChangeAssessment Evaluate(IReadOnlyList<ResidualWindowSample> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        if (windows.Count == 0)
            return new LifetimeChangeAssessment(LifetimeDriftClassification.Nominal, false, false, false, "none", "NO_SAMPLES");

        int elevatedCount = windows.Count(w =>
            Math.Abs(w.MeanPositionResidualM) > 0.25 ||
            Math.Abs(w.MeanVelocityResidualMps) > 0.15 ||
            Math.Abs(w.MeanSensorInnovationM) > 0.20 ||
            Math.Abs(w.ThrustAsymmetryRatio) > 0.25);

        if (elevatedCount == 0)
            return new LifetimeChangeAssessment(LifetimeDriftClassification.Nominal, false, false, false, "none", "RESIDUALS_WITHIN_NOMINAL_ENVELOPE");

        // 1. Actuator fault / asymmetric thrust loss -> BLOCK nominal model learning immediately!
        int faultWindows = windows.Count(w => Math.Abs(w.ThrustAsymmetryRatio) > 0.30);
        if (faultWindows >= 2)
        {
            return new LifetimeChangeAssessment(
                LifetimeDriftClassification.ActuatorFaultOrThrustLoss,
                RecommendRecalibration: false,
                MutateProfileAutomatically: false,
                BlockNominalModelLearning: true,
                AffectedModelSection: "actuation.thrusters",
                Reason: "PERSISTENT_THRUST_LOSS_FAULT_BLOCKED_FROM_MODEL_LEARNING");
        }

        // 2. Transient disturbance (brief spike correlated with ambient gust, < 50% of windows) -> ignore!
        bool transientOnly = elevatedCount <= Math.Max(1, windows.Count / 3) &&
            windows.Any(w => Math.Abs(w.AmbientDisturbanceMps) > 1.0);
        if (transientOnly)
        {
            return new LifetimeChangeAssessment(
                LifetimeDriftClassification.TransientDisturbanceIgnored,
                RecommendRecalibration: false,
                MutateProfileAutomatically: false,
                BlockNominalModelLearning: false,
                AffectedModelSection: "environment",
                Reason: "TRANSIENT_ENVIRONMENTAL_DISTURBANCE_NO_PROFILE_CHANGE");
        }

        // 3. Sensor drift (persistent sensor innovation without symmetric velocity/thrust anomaly)
        int sensorDriftWindows = windows.Count(w => Math.Abs(w.MeanSensorInnovationM) > 0.25 && Math.Abs(w.MeanVelocityResidualMps) < 0.12);
        if (sensorDriftWindows >= Math.Max(3, windows.Count * 2 / 3))
        {
            return new LifetimeChangeAssessment(
                LifetimeDriftClassification.SensorBiasDrift,
                RecommendRecalibration: true,
                MutateProfileAutomatically: false,
                BlockNominalModelLearning: true,
                AffectedModelSection: "sensors.calibration",
                Reason: "PERSISTENT_SENSOR_INNOVATION_DRIFT");
        }

        // 4. Persistent payload/drag change across >= 2/3 of calm windows
        int dragShiftWindows = windows.Count(w =>
            Math.Abs(w.MeanVelocityResidualMps) > 0.18 &&
            Math.Abs(w.AmbientDisturbanceMps) < 0.5 &&
            Math.Abs(w.ThrustAsymmetryRatio) < 0.15);
        if (dragShiftWindows >= Math.Max(3, windows.Count * 2 / 3))
        {
            return new LifetimeChangeAssessment(
                LifetimeDriftClassification.PersistentPayloadOrDragShift,
                RecommendRecalibration: true,
                MutateProfileAutomatically: false,
                BlockNominalModelLearning: false,
                AffectedModelSection: "physical.mass_and_drag",
                Reason: "PERSISTENT_MASS_OR_DRAG_SHIFT_RECOMMEND_REIDENTIFICATION");
        }

        // 5. Ambiguous deviation -> remains explicitly ambiguous!
        return new LifetimeChangeAssessment(
            LifetimeDriftClassification.AmbiguousDeviation,
            RecommendRecalibration: false,
            MutateProfileAutomatically: false,
            BlockNominalModelLearning: true,
            AffectedModelSection: "unknown",
            Reason: "AMBIGUOUS_DEVIATION_REQUIRES_DIAGNOSTIC_INSPECTION");
    }
}

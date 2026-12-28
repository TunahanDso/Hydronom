using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Experiments;

public sealed record CalibrationTrajectorySample(
    string SampleId,
    double TimeSec,
    Vec3 PositionM,
    Vec3 VelocityMps,
    double YawRad);

public sealed record CalibrationLossMetrics(
    int SampleCount,
    double PositionRmsErrorM,
    double MaxPositionErrorM,
    double VelocityRmsErrorM,
    double YawRmsErrorRad,
    double WeightedLoss);

public sealed record CalibrationCandidateEvaluation(
    IReadOnlyDictionary<string, double> Parameters,
    CalibrationLossMetrics CalibrationMetrics,
    CalibrationLossMetrics HoldoutMetrics);

public sealed record ParameterCalibrationResult(
    CalibrationCandidateEvaluation BestCandidate,
    IReadOnlyList<CalibrationCandidateEvaluation> EvaluatedCandidates);

/// <summary>
/// Deterministic parameter calibration &amp; residual evaluator with strict calibration-vs-holdout separation
/// so calibration trajectories never contaminate acceptance/validation evaluation (HYD-F06-05 / HYD-P07).
/// </summary>
public static class ParameterCalibrationEvaluator
{
    public static CalibrationLossMetrics EvaluateTrajectoryError(
        IReadOnlyList<CalibrationTrajectorySample> observed,
        IReadOnlyList<CalibrationTrajectorySample> predicted,
        double velocityWeight = 0.25,
        double yawWeight = 0.50)
    {
        ArgumentNullException.ThrowIfNull(observed);
        ArgumentNullException.ThrowIfNull(predicted);
        if (observed.Count == 0)
            throw new ArgumentException("At least one trajectory sample is required.", nameof(observed));
        if (observed.Count != predicted.Count)
            throw new ArgumentException($"Observed sample count ({observed.Count}) does not match predicted ({predicted.Count}).");
        if (!double.IsFinite(velocityWeight) || velocityWeight < 0.0 || !double.IsFinite(yawWeight) || yawWeight < 0.0)
            throw new ArgumentOutOfRangeException(nameof(velocityWeight), "Weights must be finite and non-negative.");

        double sumPosSq = 0.0;
        double maxPosErr = 0.0;
        double sumVelSq = 0.0;
        double sumYawSq = 0.0;

        for (int i = 0; i < observed.Count; i++)
        {
            var o = observed[i];
            var p = predicted[i];
            ValidateSample(o);
            ValidateSample(p);

            double posErr = (p.PositionM - o.PositionM).Length;
            double velErr = (p.VelocityMps - o.VelocityMps).Length;
            double yawErr = WrapAngleRad(p.YawRad - o.YawRad);

            sumPosSq += posErr * posErr;
            if (posErr > maxPosErr) maxPosErr = posErr;
            sumVelSq += velErr * velErr;
            sumYawSq += yawErr * yawErr;
        }

        int n = observed.Count;
        double posRms = Math.Sqrt(sumPosSq / n);
        double velRms = Math.Sqrt(sumVelSq / n);
        double yawRms = Math.Sqrt(sumYawSq / n);
        double loss = posRms + velocityWeight * velRms + yawWeight * yawRms;

        return new CalibrationLossMetrics(n, posRms, maxPosErr, velRms, yawRms, loss);
    }

    /// <summary>
    /// Sweeps candidate parameter dictionaries deterministically, selecting the best candidate ONLY on
    /// calibration observations while independently scoring a strictly disjoint holdout set.
    /// </summary>
    public static ParameterCalibrationResult CalibrateCandidates(
        IReadOnlyList<IReadOnlyDictionary<string, double>> candidateParameterSets,
        IReadOnlyList<CalibrationTrajectorySample> calibrationObserved,
        IReadOnlyList<CalibrationTrajectorySample> holdoutObserved,
        Func<IReadOnlyDictionary<string, double>, IReadOnlyList<CalibrationTrajectorySample>, IReadOnlyList<CalibrationTrajectorySample>> simulator)
    {
        ArgumentNullException.ThrowIfNull(candidateParameterSets);
        ArgumentNullException.ThrowIfNull(calibrationObserved);
        ArgumentNullException.ThrowIfNull(holdoutObserved);
        ArgumentNullException.ThrowIfNull(simulator);

        if (candidateParameterSets.Count == 0)
            throw new ArgumentException("At least one candidate parameter set is required.", nameof(candidateParameterSets));
        if (calibrationObserved.Count == 0 || holdoutObserved.Count == 0)
            throw new ArgumentException("Both calibration and holdout sample sets must be non-empty.");

        var calIds = calibrationObserved.Select(s => s.SampleId).ToHashSet(StringComparer.Ordinal);
        var overlap = holdoutObserved.Where(s => calIds.Contains(s.SampleId)).Select(s => s.SampleId).ToArray();
        if (overlap.Length > 0)
            throw new InvalidOperationException($"CALIBRATION_HOLDOUT_LEAKAGE: Overlapping sample IDs detected ({string.Join(", ", overlap)}).");

        var evaluations = new List<CalibrationCandidateEvaluation>(candidateParameterSets.Count);
        foreach (var candidate in candidateParameterSets)
        {
            if (candidate is null || candidate.Count == 0)
                throw new ArgumentException("Candidate parameter set cannot be null or empty.");
            foreach (var kv in candidate)
            {
                if (!double.IsFinite(kv.Value))
                    throw new ArgumentException($"Candidate parameter '{kv.Key}' must be finite.");
            }

            var calPred = simulator(candidate, calibrationObserved);
            var holdPred = simulator(candidate, holdoutObserved);

            var calMetrics = EvaluateTrajectoryError(calibrationObserved, calPred);
            var holdMetrics = EvaluateTrajectoryError(holdoutObserved, holdPred);

            evaluations.Add(new CalibrationCandidateEvaluation(
                new SortedDictionary<string, double>(candidate.ToDictionary(k => k.Key, k => k.Value, StringComparer.Ordinal), StringComparer.Ordinal),
                calMetrics,
                holdMetrics));
        }

        // Select best candidate strictly by calibration loss (never peeks at holdout to choose!)
        var best = evaluations.OrderBy(e => e.CalibrationMetrics.WeightedLoss).First();
        return new ParameterCalibrationResult(best, evaluations);
    }

    private static void ValidateSample(CalibrationTrajectorySample s)
    {
        if (string.IsNullOrWhiteSpace(s.SampleId))
            throw new ArgumentException("SampleId is required.");
        if (!double.IsFinite(s.TimeSec) || !double.IsFinite(s.YawRad) ||
            !double.IsFinite(s.PositionM.X) || !double.IsFinite(s.PositionM.Y) || !double.IsFinite(s.PositionM.Z) ||
            !double.IsFinite(s.VelocityMps.X) || !double.IsFinite(s.VelocityMps.Y) || !double.IsFinite(s.VelocityMps.Z))
        {
            throw new ArgumentException($"Sample '{s.SampleId}' contains non-finite values.");
        }
    }

    private static double WrapAngleRad(double angleRad)
    {
        double a = (angleRad + Math.PI) % (2.0 * Math.PI);
        if (a < 0.0) a += 2.0 * Math.PI;
        return a - Math.PI;
    }
}

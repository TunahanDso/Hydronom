using System;
using System.Collections.Generic;
using Hydronom.Contracts;

namespace Hydronom.Data.Replay;

public sealed record AxisDriftMetrics(
    string AxisName,
    double MaxAbsError,
    double Rmse,
    double SignedErrorAtPeak,
    long PeakStepIndex);

public sealed record DigitalTwinComparisonReport(
    int ComparedSteps,
    bool IsExactDeterministicMatch,
    double Tolerance,
    long? FirstDivergenceStepIndex,
    string DominantDriftAxis,
    double DominantDriftMagnitude,
    double MaxPositionErrorM,
    double MaxVelocityErrorMps,
    double MaxQuaternionError,
    IReadOnlyList<AxisDriftMetrics> PerAxisMetrics);

/// <summary>
/// HYD-F13-02: Compares two aligned <see cref="VehicleMotionV1"/> trajectories (e.g. recorded archive vs
/// deterministic replay, or baseline digital twin vs perturbed-parameter digital twin).
/// Reports per-axis max error, RMSE, dominant drift axis, magnitude, and exact first divergence step.
/// </summary>
public static class DigitalTwinComparator
{
    public static DigitalTwinComparisonReport CompareEnvelopes(
        IReadOnlyList<TelemetryEnvelopeV1> baseline,
        IReadOnlyList<TelemetryEnvelopeV1> candidate,
        double tolerance = 1e-12)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);
        if (tolerance < 0.0 || !double.IsFinite(tolerance))
            throw new ArgumentOutOfRangeException(nameof(tolerance));

        int count = Math.Min(baseline.Count, candidate.Count);
        var baseMotions = new List<VehicleMotionV1>(count);
        var candMotions = new List<VehicleMotionV1>(count);

        for (int i = 0; i < count; i++)
        {
            if (baseline[i].TryUnwrap<VehicleMotionV1>(out var bm) && bm is not null &&
                candidate[i].TryUnwrap<VehicleMotionV1>(out var cm) && cm is not null)
            {
                baseMotions.Add(bm);
                candMotions.Add(cm);
            }
        }

        return CompareMotions(baseMotions, candMotions, tolerance);
    }

    public static DigitalTwinComparisonReport CompareMotions(
        IReadOnlyList<VehicleMotionV1> baseline,
        IReadOnlyList<VehicleMotionV1> candidate,
        double tolerance = 1e-12)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);

        int n = Math.Min(baseline.Count, candidate.Count);
        if (n == 0)
        {
            return new DigitalTwinComparisonReport(
                ComparedSteps: 0,
                IsExactDeterministicMatch: baseline.Count == candidate.Count,
                Tolerance: tolerance,
                FirstDivergenceStepIndex: null,
                DominantDriftAxis: "None",
                DominantDriftMagnitude: 0.0,
                MaxPositionErrorM: 0.0,
                MaxVelocityErrorMps: 0.0,
                MaxQuaternionError: 0.0,
                PerAxisMetrics: Array.Empty<AxisDriftMetrics>());
        }

        string[] axisNames =
        {
            "Position.X", "Position.Y", "Position.Z",
            "Velocity.X", "Velocity.Y", "Velocity.Z",
            "AngularVelocity.X", "AngularVelocity.Y", "AngularVelocity.Z"
        };

        double[] maxAbs = new double[axisNames.Length];
        double[] sumSq = new double[axisNames.Length];
        double[] signedAtPeak = new double[axisNames.Length];
        long[] peakStep = new long[axisNames.Length];

        long? firstDiv = null;
        double maxPosErr = 0.0;
        double maxVelErr = 0.0;
        double maxQuatErr = 0.0;

        for (int i = 0; i < n; i++)
        {
            var b = baseline[i];
            var c = candidate[i];

            double[] diffs =
            {
                c.PositionM.X - b.PositionM.X,
                c.PositionM.Y - b.PositionM.Y,
                c.PositionM.Z - b.PositionM.Z,
                c.LinearVelocityMps.X - b.LinearVelocityMps.X,
                c.LinearVelocityMps.Y - b.LinearVelocityMps.Y,
                c.LinearVelocityMps.Z - b.LinearVelocityMps.Z,
                c.AngularVelocityRadPerSec.X - b.AngularVelocityRadPerSec.X,
                c.AngularVelocityRadPerSec.Y - b.AngularVelocityRadPerSec.Y,
                c.AngularVelocityRadPerSec.Z - b.AngularVelocityRadPerSec.Z
            };

            double posNorm = Math.Sqrt(diffs[0] * diffs[0] + diffs[1] * diffs[1] + diffs[2] * diffs[2]);
            double velNorm = Math.Sqrt(diffs[3] * diffs[3] + diffs[4] * diffs[4] + diffs[5] * diffs[5]);
            double qDot = Math.Abs(
                b.Orientation.W * c.Orientation.W +
                b.Orientation.X * c.Orientation.X +
                b.Orientation.Y * c.Orientation.Y +
                b.Orientation.Z * c.Orientation.Z);
            double quatErr = Math.Max(0.0, 1.0 - Math.Min(1.0, qDot));

            if (posNorm > maxPosErr) maxPosErr = posNorm;
            if (velNorm > maxVelErr) maxVelErr = velNorm;
            if (quatErr > maxQuatErr) maxQuatErr = quatErr;

            bool stepDiverged = posNorm > tolerance || velNorm > tolerance || quatErr > tolerance;
            for (int a = 0; a < diffs.Length; a++)
            {
                double absVal = Math.Abs(diffs[a]);
                sumSq[a] += diffs[a] * diffs[a];
                if (absVal > maxAbs[a])
                {
                    maxAbs[a] = absVal;
                    signedAtPeak[a] = diffs[a];
                    peakStep[a] = i;
                }
                if (absVal > tolerance)
                    stepDiverged = true;
            }

            if (stepDiverged && firstDiv is null)
                firstDiv = i;
        }

        var metrics = new List<AxisDriftMetrics>(axisNames.Length);
        int dominantIdx = 0;
        for (int a = 0; a < axisNames.Length; a++)
        {
            metrics.Add(new AxisDriftMetrics(
                AxisName: axisNames[a],
                MaxAbsError: maxAbs[a],
                Rmse: Math.Sqrt(sumSq[a] / n),
                SignedErrorAtPeak: signedAtPeak[a],
                PeakStepIndex: peakStep[a]));

            if (maxAbs[a] > maxAbs[dominantIdx])
                dominantIdx = a;
        }

        bool exactMatch = firstDiv is null && baseline.Count == candidate.Count;
        string dominantAxis = maxAbs[dominantIdx] > 0.0 ? axisNames[dominantIdx] : "None";

        return new DigitalTwinComparisonReport(
            ComparedSteps: n,
            IsExactDeterministicMatch: exactMatch,
            Tolerance: tolerance,
            FirstDivergenceStepIndex: firstDiv,
            DominantDriftAxis: dominantAxis,
            DominantDriftMagnitude: maxAbs[dominantIdx],
            MaxPositionErrorM: maxPosErr,
            MaxVelocityErrorMps: maxVelErr,
            MaxQuaternionError: maxQuatErr,
            PerAxisMetrics: metrics);
    }
}

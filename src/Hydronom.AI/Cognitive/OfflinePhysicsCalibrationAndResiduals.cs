namespace Hydronom.AI.Cognitive;

public sealed record SurgeMotionSample(
    double SpeedMps,
    double AppliedThrustN,
    double MeasuredAccelerationMps2);

public sealed record DragCalibrationCandidateResult(
    bool Succeeded,
    double EstimatedLinearDrag,
    double EstimatedQuadraticDrag,
    double HeldOutRmseMps2,
    double BaselineHeldOutRmseMps2,
    bool AutoAppliedToLivePhysics,
    string Reason);

public sealed record BoundedResidualPrediction(
    double NominalAccelerationMps2,
    double BoundedResidualMps2,
    double TotalAccelerationMps2,
    bool UsedNominalFallback,
    string Reason);

/// <summary>
/// Offline physically-constrained parameter identification (PINN / system-ID foundation)
/// and bounded learned-residual evaluator (Neural ODE / LNN / CfC contract) (HYD-F11-03 / HYD-A06..A08).
/// Strictly enforces positive physical bounds and NEVER auto-overwrites live physics profiles.
/// </summary>
public static class OfflinePhysicsCalibrationEngine
{
    /// <summary>
    /// Recovers linear drag (d_l) and quadratic drag (d_q) from surge motion trajectories
    /// governed by <c>m * a = F - d_l * v - d_q * |v| * v</c> via constrained least squares,
    /// then evaluates on a separate held-out sample set. Never auto-applies to live physics!
    /// </summary>
    public static DragCalibrationCandidateResult IdentifySurgeDragCoefficients(
        double knownMassKg,
        double initialLinearDrag,
        double initialQuadraticDrag,
        IReadOnlyList<SurgeMotionSample> calibrationSamples,
        IReadOnlyList<SurgeMotionSample> heldOutSamples,
        double minDrag = 0.01,
        double maxDrag = 500.0)
    {
        if (knownMassKg <= 0.0 || !double.IsFinite(knownMassKg) || calibrationSamples.Count < 4 || heldOutSamples.Count < 2)
        {
            return new DragCalibrationCandidateResult(false, initialLinearDrag, initialQuadraticDrag, double.NaN, double.NaN, false,
                "Insufficient calibration/held-out samples or invalid mass.");
        }

        // Solve 2x2 normal equations for y = F - m*a = d_l * v + d_q * (|v| * v)
        double s11 = 0.0, s12 = 0.0, s22 = 0.0, b1 = 0.0, b2 = 0.0;
        foreach (var s in calibrationSamples)
        {
            double x1 = s.SpeedMps;
            double x2 = Math.Abs(s.SpeedMps) * s.SpeedMps;
            double y = s.AppliedThrustN - (knownMassKg * s.MeasuredAccelerationMps2);
            s11 += x1 * x1;
            s12 += x1 * x2;
            s22 += x2 * x2;
            b1 += x1 * y;
            b2 += x2 * y;
        }

        double det = s11 * s22 - s12 * s12;
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-12)
        {
            return new DragCalibrationCandidateResult(false, initialLinearDrag, initialQuadraticDrag, double.NaN, double.NaN, false,
                "Design matrix is singular (insufficient speed excitation for identifiability).");
        }

        double estLin = Math.Clamp((s22 * b1 - s12 * b2) / det, minDrag, maxDrag);
        double estQuad = Math.Clamp((-s12 * b1 + s11 * b2) / det, minDrag, maxDrag);

        double baselineRmse = ComputeAccelerationRmse(knownMassKg, initialLinearDrag, initialQuadraticDrag, heldOutSamples);
        double candidateRmse = ComputeAccelerationRmse(knownMassKg, estLin, estQuad, heldOutSamples);

        return new DragCalibrationCandidateResult(
            Succeeded: candidateRmse < baselineRmse,
            EstimatedLinearDrag: estLin,
            EstimatedQuadraticDrag: estQuad,
            HeldOutRmseMps2: candidateRmse,
            BaselineHeldOutRmseMps2: baselineRmse,
            AutoAppliedToLivePhysics: false,
            Reason: candidateRmse < baselineRmse
                ? "Offline drag parameters recovered within physical bounds and verified on held-out dataset (requires governed promotion)."
                : "Candidate did not beat baseline on held-out dataset; rejected.");
    }

    /// <summary>
    /// Evaluates a learned dynamics residual (Neural ODE / LNN / CfC) strictly bounded by physical safety
    /// envelope and OOD guard, automatically falling back to pure nominal physics when OOD or disabled.
    /// </summary>
    public static BoundedResidualPrediction EvaluateBoundedResidual(
        double nominalAccelerationMps2,
        double? rawLearnedResidualMps2,
        bool isWithinOperationalEnvelope,
        bool workerHealthy,
        double maxAllowedResidualMps2 = 0.75)
    {
        if (!workerHealthy || !isWithinOperationalEnvelope || !rawLearnedResidualMps2.HasValue || !double.IsFinite(rawLearnedResidualMps2.Value))
        {
            return new BoundedResidualPrediction(
                nominalAccelerationMps2, 0.0, nominalAccelerationMps2, UsedNominalFallback: true,
                "Out-of-domain, worker unavailable, or non-finite residual: fell back cleanly to nominal physics.");
        }

        double clamped = Math.Clamp(rawLearnedResidualMps2.Value, -maxAllowedResidualMps2, maxAllowedResidualMps2);
        return new BoundedResidualPrediction(
            nominalAccelerationMps2, clamped, nominalAccelerationMps2 + clamped, UsedNominalFallback: false,
            "Bounded learned residual applied within validated operational envelope.");
    }

    private static double ComputeAccelerationRmse(double massKg, double dLin, double dQuad, IReadOnlyList<SurgeMotionSample> samples)
    {
        double sumSq = 0.0;
        foreach (var s in samples)
        {
            double predAccel = (s.AppliedThrustN - dLin * s.SpeedMps - dQuad * Math.Abs(s.SpeedMps) * s.SpeedMps) / massKg;
            double err = predAccel - s.MeasuredAccelerationMps2;
            sumSq += err * err;
        }

        return Math.Sqrt(sumSq / samples.Count);
    }
}

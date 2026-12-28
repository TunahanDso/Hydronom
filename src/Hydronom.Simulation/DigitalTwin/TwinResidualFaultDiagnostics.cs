using Hydronom.Core.Domain;

namespace Hydronom.Simulation.DigitalTwin;

/// <summary>
/// Diagnostic fault hypothesis classification shared by Active Digital Twin (R3 HYD-ADT-04)
/// and AI anomaly detection (R5).
/// </summary>
public enum TwinFaultHypothesisKind
{
    NominalModel = 0,
    EnvironmentalDisturbance = 1,
    SensorFault = 2,
    ActuatorDegradation = 3,
    ModelOutOfScope = 4,
    AmbiguousIndistinguishable = 5,
    InsufficientDataAbstained = 6
}

/// <summary>
/// Time- and frame-aligned residual input sample comparing observed operational signals against
/// nominal twin predictions weighted by uncertainty and observation quality.
/// </summary>
public sealed record TwinResidualSample(
    string VehicleId,
    string ProfileId,
    double TimeSeconds,
    string ExpectedFrameId,
    string ObservedFrameId,
    bool HasStateObservation,
    bool IsSensorFrozen,
    bool HasActuationFeedback,
    bool HasEnergyMeasurement,
    bool IsWithinModelEnvelope,
    Vec3 PredictedPositionWorldM,
    Vec3? ObservedPositionWorldM,
    Vec3 PredictedVelocityWorldMps,
    Vec3? ObservedVelocityWorldMps,
    double PositionUncertaintyStdM,
    double VelocityUncertaintyStdMps,
    Vec3 CommandedForceBodyN,
    Vec3? MeasuredForceBodyN,
    double ExpectedPowerW,
    double? MeasuredPowerW,
    double ObservationQuality = 1.0);

public sealed record TwinDiagnosticReport(
    string VehicleId,
    string ProfileId,
    double TimeSeconds,
    TwinFaultHypothesisKind Classification,
    double? StateResidualZScore,
    double? ActuationResidualRatio,
    double? EnergyResidualRatio,
    double Confidence,
    IReadOnlyList<TwinFaultHypothesisKind> CompetingHypotheses,
    bool GrantsExecutionAuthority,
    string Explanation);

public sealed record TwinDiagnosticRefereeSummary(
    int TotalCases,
    int CleanCases,
    int FalseAlarms,
    int FaultCases,
    int MissedFaults,
    int AmbiguousCasesCorrectlyAbstained,
    double FalseAlarmRate,
    double MissRate,
    IReadOnlyDictionary<(TwinFaultHypothesisKind Expected, TwinFaultHypothesisKind Actual), int> ConfusionMatrix);

/// <summary>
/// Uncertainty-weighted residual &amp; fault diagnostics engine (HYD-ADT-04).
/// - Evaluates time/frame-aligned state, actuation, and energy residuals weighted by covariance &amp; quality.
/// - Discriminates nominal operation, environmental disturbance, sensor fault, actuator degradation,
///   and out-of-scope operation.
/// - Explicitly reports <see cref="TwinFaultHypothesisKind.AmbiguousIndistinguishable"/> when causes
///   cannot be uniquely separated, and <see cref="TwinFaultHypothesisKind.InsufficientDataAbstained"/>
///   when required observations are missing (NEVER fabricates zero error or definitive diagnosis!).
/// - NEVER grants execution/actuation authority.
/// </summary>
public sealed class TwinResidualFaultDiagnostics
{
    public double StateZScoreThreshold { get; }
    public double ActuationMismatchThreshold { get; }
    public double EnergyMismatchThreshold { get; }

    public TwinResidualFaultDiagnostics(
        double stateZScoreThreshold = 3.0,
        double actuationMismatchThreshold = 0.25,
        double energyMismatchThreshold = 0.30)
    {
        StateZScoreThreshold = stateZScoreThreshold;
        ActuationMismatchThreshold = actuationMismatchThreshold;
        EnergyMismatchThreshold = energyMismatchThreshold;
    }

    public TwinDiagnosticReport Evaluate(TwinResidualSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);

        // 1. Frame alignment & missing-data check: NEVER fabricate zero residual when data is absent or misaligned!
        if (!string.Equals(sample.ExpectedFrameId?.Trim(), sample.ObservedFrameId?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return BuildReport(
                sample,
                TwinFaultHypothesisKind.InsufficientDataAbstained,
                stateZ: null,
                actRatio: null,
                energyRatio: null,
                confidence: 0.0,
                competing: Array.Empty<TwinFaultHypothesisKind>(),
                explanation: $"Frame mismatch ({sample.ObservedFrameId} != {sample.ExpectedFrameId}); abstained without fabricating residual.");
        }

        if (!sample.HasStateObservation ||
            !sample.ObservedPositionWorldM.HasValue ||
            !sample.ObservedVelocityWorldMps.HasValue ||
            sample.ObservationQuality <= 0.15)
        {
            // Explicit sensor dropout with completely missing state observation cannot fabricate zero error.
            if (!sample.HasStateObservation && !sample.HasActuationFeedback && !sample.HasEnergyMeasurement)
            {
                return BuildReport(
                    sample,
                    TwinFaultHypothesisKind.InsufficientDataAbstained,
                    stateZ: null,
                    actRatio: null,
                    energyRatio: null,
                    confidence: 0.0,
                    competing: Array.Empty<TwinFaultHypothesisKind>(),
                    explanation: "All observation channels missing; abstained without fabricating zero residual or definitive diagnosis.");
            }

            if (sample.ObservationQuality <= 0.15 && !sample.HasStateObservation)
            {
                return BuildReport(
                    sample,
                    TwinFaultHypothesisKind.SensorFault,
                    stateZ: null,
                    actRatio: ComputeActuationRatio(sample),
                    energyRatio: ComputeEnergyRatio(sample),
                    confidence: 0.85,
                    competing: new[] { TwinFaultHypothesisKind.SensorFault },
                    explanation: "State sensor dropout detected while vehicle telemetry/actuation channels remain active.");
            }

            return BuildReport(
                sample,
                TwinFaultHypothesisKind.InsufficientDataAbstained,
                stateZ: null,
                actRatio: ComputeActuationRatio(sample),
                energyRatio: ComputeEnergyRatio(sample),
                confidence: 0.0,
                competing: Array.Empty<TwinFaultHypothesisKind>(),
                explanation: "Incomplete state observation; abstained without fabricating zero error.");
        }

        // 2. Compute uncertainty-weighted state residual Z-score, actuation residual ratio, and energy residual ratio.
        double posErr = (sample.ObservedPositionWorldM.Value - sample.PredictedPositionWorldM).Length;
        double velErr = (sample.ObservedVelocityWorldMps.Value - sample.PredictedVelocityWorldMps).Length;
        double posStd = Math.Max(0.05, sample.PositionUncertaintyStdM);
        double velStd = Math.Max(0.05, sample.VelocityUncertaintyStdMps);
        double qualityWeight = Math.Clamp(sample.ObservationQuality, 0.25, 1.0);
        double stateZ = Math.Sqrt((posErr / posStd) * (posErr / posStd) + (velErr / velStd) * (velErr / velStd)) * qualityWeight;

        double? actRatio = ComputeActuationRatio(sample);
        double? energyRatio = ComputeEnergyRatio(sample);

        bool stateAnomalous = stateZ >= StateZScoreThreshold;
        bool actAnomalous = actRatio.HasValue && actRatio.Value >= ActuationMismatchThreshold;
        bool energyAnomalous = energyRatio.HasValue && energyRatio.Value >= EnergyMismatchThreshold;

        // 3. Out-of-model-envelope check (takes precedence when profile dynamics envelope is explicitly exceeded).
        if (!sample.IsWithinModelEnvelope)
        {
            return BuildReport(
                sample,
                TwinFaultHypothesisKind.ModelOutOfScope,
                stateZ,
                actRatio,
                energyRatio,
                confidence: 0.90,
                competing: new[] { TwinFaultHypothesisKind.ModelOutOfScope },
                explanation: "Vehicle operating state exceeded validated nominal model envelope; classified as ModelOutOfScope.");
        }

        // 4. Frozen sensor signature: stale constant reading while commanded actuation expects motion.
        if (sample.IsSensorFrozen)
        {
            return BuildReport(
                sample,
                TwinFaultHypothesisKind.SensorFault,
                stateZ,
                actRatio,
                energyRatio,
                confidence: 0.92,
                competing: new[] { TwinFaultHypothesisKind.SensorFault },
                explanation: "Frozen sensor observation detected with non-zero predicted dynamics.");
        }

        // 5. Clean nominal operation.
        if (!stateAnomalous && !actAnomalous && !energyAnomalous)
        {
            return BuildReport(
                sample,
                TwinFaultHypothesisKind.NominalModel,
                stateZ,
                actRatio,
                energyRatio,
                confidence: 0.95,
                competing: new[] { TwinFaultHypothesisKind.NominalModel },
                explanation: "All state, actuation, and energy residuals lie within uncertainty-weighted nominal bounds.");
        }

        // 6. Actuator degradation: measured actuation feedback directly confirms thrust/torque shortfall.
        if (actAnomalous)
        {
            // If sensor is also wildly contradictory with zero energy drop and extreme jump, check ambiguity.
            if (stateZ > 15.0 && energyRatio.HasValue && energyRatio.Value < 0.05)
            {
                return BuildReport(
                    sample,
                    TwinFaultHypothesisKind.AmbiguousIndistinguishable,
                    stateZ,
                    actRatio,
                    energyRatio,
                    confidence: 0.45,
                    competing: new[] { TwinFaultHypothesisKind.ActuatorDegradation, TwinFaultHypothesisKind.SensorFault },
                    explanation: "Contradictory actuation shortfall and extreme state jump with nominal energy draw; causes cannot be uniquely separated.");
            }

            return BuildReport(
                sample,
                TwinFaultHypothesisKind.ActuatorDegradation,
                stateZ,
                actRatio,
                energyRatio,
                confidence: 0.90,
                competing: new[] { TwinFaultHypothesisKind.ActuatorDegradation },
                explanation: $"Measured actuation deviated by {actRatio!.Value * 100.0:F1}% from commanded force with consistent dynamic residual.");
        }

        // 7. State residual anomalous, actuation feedback is present & nominal:
        //    - If velocity & position diverge consistently -> EnvironmentalDisturbance (current / wind / slope drag)
        //    - If position jumps wildly while velocity stays nominal -> SensorFault (GNSS multipath/jump)
        if (stateAnomalous && sample.HasActuationFeedback && !actAnomalous)
        {
            bool posJumpOnly = (posErr / posStd) >= StateZScoreThreshold && (velErr / velStd) < 1.2;
            if (posJumpOnly)
            {
                return BuildReport(
                    sample,
                    TwinFaultHypothesisKind.SensorFault,
                    stateZ,
                    actRatio,
                    energyRatio,
                    confidence: 0.88,
                    competing: new[] { TwinFaultHypothesisKind.SensorFault },
                    explanation: "Abrupt position residual jump with nominal velocity and actuation feedback indicates position sensor fault.");
            }

            return BuildReport(
                sample,
                TwinFaultHypothesisKind.EnvironmentalDisturbance,
                stateZ,
                actRatio,
                energyRatio,
                confidence: 0.86,
                competing: new[] { TwinFaultHypothesisKind.EnvironmentalDisturbance },
                explanation: "Consistent velocity/position drift while measured actuation matches command indicates environmental disturbance.");
        }

        // 8. State residual anomalous WITHOUT actuation feedback (e.g., thruster loss vs headwind/current cannot be separated!).
        if (stateAnomalous && !sample.HasActuationFeedback)
        {
            return BuildReport(
                sample,
                TwinFaultHypothesisKind.AmbiguousIndistinguishable,
                stateZ,
                actRatio,
                energyRatio,
                confidence: 0.40,
                competing: new[] { TwinFaultHypothesisKind.EnvironmentalDisturbance, TwinFaultHypothesisKind.ActuatorDegradation },
                explanation: "State residual anomalous without measured actuation feedback: cannot uniquely separate external disturbance from actuator degradation.");
        }

        // 9. Energy residual alone without kinematic/actuation confirmation -> ambiguous between actuator friction/efficiency vs payload draw.
        return BuildReport(
            sample,
            TwinFaultHypothesisKind.AmbiguousIndistinguishable,
            stateZ,
            actRatio,
            energyRatio,
            confidence: 0.45,
            competing: new[] { TwinFaultHypothesisKind.ActuatorDegradation, TwinFaultHypothesisKind.EnvironmentalDisturbance },
            explanation: "Isolated energy anomaly without corroborating state/actuation residual; abstaining from single-cause claim.");
    }

    /// <summary>
    /// Independent referee computing confusion matrix, false-alarm rate, and miss rate across
    /// a batch of labelled scenarios (HYD-ADT-04).
    /// </summary>
    public TwinDiagnosticRefereeSummary EvaluateBatchWithReferee(
        IReadOnlyList<(TwinResidualSample Sample, TwinFaultHypothesisKind Expected)> cases)
    {
        ArgumentNullException.ThrowIfNull(cases);

        var matrix = new Dictionary<(TwinFaultHypothesisKind, TwinFaultHypothesisKind), int>();
        int cleanCount = 0;
        int falseAlarms = 0;
        int faultCount = 0;
        int missedFaults = 0;
        int ambiguousCorrect = 0;

        foreach (var (sample, expected) in cases)
        {
            var report = Evaluate(sample);
            var key = (expected, report.Classification);
            matrix[key] = matrix.TryGetValue(key, out int c) ? c + 1 : 1;

            if (expected == TwinFaultHypothesisKind.NominalModel)
            {
                cleanCount++;
                if (report.Classification != TwinFaultHypothesisKind.NominalModel)
                {
                    falseAlarms++;
                }
            }
            else if (expected == TwinFaultHypothesisKind.AmbiguousIndistinguishable)
            {
                if (report.Classification == TwinFaultHypothesisKind.AmbiguousIndistinguishable)
                {
                    ambiguousCorrect++;
                }
            }
            else if (expected != TwinFaultHypothesisKind.InsufficientDataAbstained)
            {
                faultCount++;
                if (report.Classification == TwinFaultHypothesisKind.NominalModel)
                {
                    missedFaults++;
                }
            }
        }

        double far = cleanCount > 0 ? (double)falseAlarms / cleanCount : 0.0;
        double mr = faultCount > 0 ? (double)missedFaults / faultCount : 0.0;

        return new TwinDiagnosticRefereeSummary(
            TotalCases: cases.Count,
            CleanCases: cleanCount,
            FalseAlarms: falseAlarms,
            FaultCases: faultCount,
            MissedFaults: missedFaults,
            AmbiguousCasesCorrectlyAbstained: ambiguousCorrect,
            FalseAlarmRate: far,
            MissRate: mr,
            ConfusionMatrix: matrix);
    }

    private static double? ComputeActuationRatio(TwinResidualSample sample)
    {
        if (!sample.HasActuationFeedback || !sample.MeasuredForceBodyN.HasValue)
        {
            return null;
        }

        double cmdMag = sample.CommandedForceBodyN.Length;
        if (cmdMag < 1e-3)
        {
            return sample.MeasuredForceBodyN.Value.Length > 1.0 ? 1.0 : 0.0;
        }

        return (sample.CommandedForceBodyN - sample.MeasuredForceBodyN.Value).Length / cmdMag;
    }

    private static double? ComputeEnergyRatio(TwinResidualSample sample)
    {
        if (!sample.HasEnergyMeasurement || !sample.MeasuredPowerW.HasValue || sample.ExpectedPowerW < 1e-3)
        {
            return null;
        }

        return Math.Abs(sample.MeasuredPowerW.Value - sample.ExpectedPowerW) / sample.ExpectedPowerW;
    }

    private static TwinDiagnosticReport BuildReport(
        TwinResidualSample sample,
        TwinFaultHypothesisKind classification,
        double? stateZ,
        double? actRatio,
        double? energyRatio,
        double confidence,
        IReadOnlyList<TwinFaultHypothesisKind> competing,
        string explanation) =>
        new(
            VehicleId: sample.VehicleId,
            ProfileId: sample.ProfileId,
            TimeSeconds: sample.TimeSeconds,
            Classification: classification,
            StateResidualZScore: stateZ,
            ActuationResidualRatio: actRatio,
            EnergyResidualRatio: energyRatio,
            Confidence: confidence,
            CompetingHypotheses: competing,
            GrantsExecutionAuthority: false,
            Explanation: explanation);
}

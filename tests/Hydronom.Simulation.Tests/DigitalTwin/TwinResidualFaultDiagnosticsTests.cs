using Hydronom.Core.Domain;
using Hydronom.Simulation.DigitalTwin;
using Xunit;

namespace Hydronom.Simulation.Tests.DigitalTwin;

/// <summary>
/// HYD-ADT-04: Residual &amp; Fault Diagnostics acceptance and negative tests across all five vehicle families.
/// </summary>
public sealed class TwinResidualFaultDiagnosticsTests
{
    private static readonly (string VehicleId, string ProfileId)[] AllFiveFamilies =
    {
        ("mavera-usv-2026", "hydronom_usv_mavera_2026"),
        ("hydronom-uuv-main", "hydronom_uuv_main_2026"),
        ("hydronom-ugv-arazi-ref", "hydronom_ugv_arazi_ref"),
        ("hydronom-vtol-demirag-01", "hydronom_vtol_demirag_2026"),
        ("hydronom-sailboat-yelkin-01", "hydronom_sailboat_yelkin_2026")
    };

    [Fact]
    public void Adt04_FiveVehicleFamilies_CleanFaultedAmbiguousAndMissingData_VerifiedByIndependentReferee()
    {
        var diagnostics = new TwinResidualFaultDiagnostics();
        var batch = new List<(TwinResidualSample Sample, TwinFaultHypothesisKind Expected)>();

        foreach (var (vehicleId, profileId) in AllFiveFamilies)
        {
            // 1. Clean nominal counter-example (must NOT raise false alarm!).
            batch.Add((new TwinResidualSample(
                vehicleId, profileId, 1.0, "odom", "odom",
                HasStateObservation: true, IsSensorFrozen: false, HasActuationFeedback: true, HasEnergyMeasurement: true, IsWithinModelEnvelope: true,
                PredictedPositionWorldM: new Vec3(10, 0, 0), ObservedPositionWorldM: new Vec3(10.04, -0.02, 0),
                PredictedVelocityWorldMps: new Vec3(2.0, 0, 0), ObservedVelocityWorldMps: new Vec3(1.98, 0.01, 0),
                PositionUncertaintyStdM: 0.15, VelocityUncertaintyStdMps: 0.10,
                CommandedForceBodyN: new Vec3(25, 0, 0), MeasuredForceBodyN: new Vec3(24.5, 0, 0),
                ExpectedPowerW: 120.0, MeasuredPowerW: 124.0),
                TwinFaultHypothesisKind.NominalModel));

            // 2. Environmental disturbance (drift/current/wind with matching actuation feedback).
            batch.Add((new TwinResidualSample(
                vehicleId, profileId, 2.0, "odom", "odom",
                HasStateObservation: true, IsSensorFrozen: false, HasActuationFeedback: true, HasEnergyMeasurement: true, IsWithinModelEnvelope: true,
                PredictedPositionWorldM: new Vec3(10, 0, 0), ObservedPositionWorldM: new Vec3(8.5, 1.2, 0),
                PredictedVelocityWorldMps: new Vec3(2.0, 0, 0), ObservedVelocityWorldMps: new Vec3(1.1, 0.8, 0),
                PositionUncertaintyStdM: 0.15, VelocityUncertaintyStdMps: 0.10,
                CommandedForceBodyN: new Vec3(25, 0, 0), MeasuredForceBodyN: new Vec3(24.8, 0, 0),
                ExpectedPowerW: 120.0, MeasuredPowerW: 122.0),
                TwinFaultHypothesisKind.EnvironmentalDisturbance));

            // 3. Actuator degradation (50% thrust loss confirmed by measured actuation feedback).
            batch.Add((new TwinResidualSample(
                vehicleId, profileId, 3.0, "odom", "odom",
                HasStateObservation: true, IsSensorFrozen: false, HasActuationFeedback: true, HasEnergyMeasurement: true, IsWithinModelEnvelope: true,
                PredictedPositionWorldM: new Vec3(10, 0, 0), ObservedPositionWorldM: new Vec3(8.2, 0, 0),
                PredictedVelocityWorldMps: new Vec3(2.0, 0, 0), ObservedVelocityWorldMps: new Vec3(1.0, 0, 0),
                PositionUncertaintyStdM: 0.15, VelocityUncertaintyStdMps: 0.10,
                CommandedForceBodyN: new Vec3(25, 0, 0), MeasuredForceBodyN: new Vec3(12.0, 0, 0),
                ExpectedPowerW: 120.0, MeasuredPowerW: 72.0),
                TwinFaultHypothesisKind.ActuatorDegradation));

            // 4. Sensor fault (frozen sensor).
            batch.Add((new TwinResidualSample(
                vehicleId, profileId, 4.0, "odom", "odom",
                HasStateObservation: true, IsSensorFrozen: true, HasActuationFeedback: true, HasEnergyMeasurement: true, IsWithinModelEnvelope: true,
                PredictedPositionWorldM: new Vec3(12, 0, 0), ObservedPositionWorldM: new Vec3(10, 0, 0),
                PredictedVelocityWorldMps: new Vec3(2.0, 0, 0), ObservedVelocityWorldMps: new Vec3(0.0, 0, 0),
                PositionUncertaintyStdM: 0.15, VelocityUncertaintyStdMps: 0.10,
                CommandedForceBodyN: new Vec3(25, 0, 0), MeasuredForceBodyN: new Vec3(25.0, 0, 0),
                ExpectedPowerW: 120.0, MeasuredPowerW: 120.0),
                TwinFaultHypothesisKind.SensorFault));

            // 5. Out-of-scope model envelope violation.
            batch.Add((new TwinResidualSample(
                vehicleId, profileId, 5.0, "odom", "odom",
                HasStateObservation: true, IsSensorFrozen: false, HasActuationFeedback: true, HasEnergyMeasurement: true, IsWithinModelEnvelope: false,
                PredictedPositionWorldM: new Vec3(12, 0, 0), ObservedPositionWorldM: new Vec3(14, 2, 0),
                PredictedVelocityWorldMps: new Vec3(2.0, 0, 0), ObservedVelocityWorldMps: new Vec3(4.5, 1.5, 0),
                PositionUncertaintyStdM: 0.15, VelocityUncertaintyStdMps: 0.10,
                CommandedForceBodyN: new Vec3(25, 0, 0), MeasuredForceBodyN: new Vec3(25.0, 0, 0),
                ExpectedPowerW: 120.0, MeasuredPowerW: 120.0),
                TwinFaultHypothesisKind.ModelOutOfScope));

            // 6. Ambiguous indistinguishable: state drop WITHOUT actuation feedback (disturbance vs actuator loss inseparable!).
            batch.Add((new TwinResidualSample(
                vehicleId, profileId, 6.0, "odom", "odom",
                HasStateObservation: true, IsSensorFrozen: false, HasActuationFeedback: false, HasEnergyMeasurement: false, IsWithinModelEnvelope: true,
                PredictedPositionWorldM: new Vec3(10, 0, 0), ObservedPositionWorldM: new Vec3(8.0, 0, 0),
                PredictedVelocityWorldMps: new Vec3(2.0, 0, 0), ObservedVelocityWorldMps: new Vec3(0.9, 0, 0),
                PositionUncertaintyStdM: 0.15, VelocityUncertaintyStdMps: 0.10,
                CommandedForceBodyN: new Vec3(25, 0, 0), MeasuredForceBodyN: null,
                ExpectedPowerW: 120.0, MeasuredPowerW: null),
                TwinFaultHypothesisKind.AmbiguousIndistinguishable));

            // 7. Missing data: NEVER fabricate zero residual or definitive diagnosis!
            batch.Add((new TwinResidualSample(
                vehicleId, profileId, 7.0, "odom", "odom",
                HasStateObservation: false, IsSensorFrozen: false, HasActuationFeedback: false, HasEnergyMeasurement: false, IsWithinModelEnvelope: true,
                PredictedPositionWorldM: new Vec3(10, 0, 0), ObservedPositionWorldM: null,
                PredictedVelocityWorldMps: new Vec3(2.0, 0, 0), ObservedVelocityWorldMps: null,
                PositionUncertaintyStdM: 0.15, VelocityUncertaintyStdMps: 0.10,
                CommandedForceBodyN: new Vec3(25, 0, 0), MeasuredForceBodyN: null,
                ExpectedPowerW: 120.0, MeasuredPowerW: null),
                TwinFaultHypothesisKind.InsufficientDataAbstained));
        }

        // Verify per-report architectural invariants (never grants execution authority; missing data returns null residual!).
        foreach (var (sample, expected) in batch)
        {
            var report = diagnostics.Evaluate(sample);
            Assert.False(report.GrantsExecutionAuthority);
            Assert.Equal(expected, report.Classification);
            if (expected == TwinFaultHypothesisKind.InsufficientDataAbstained)
            {
                Assert.Null(report.StateResidualZScore);
                Assert.Null(report.ActuationResidualRatio);
            }
        }

        var referee = diagnostics.EvaluateBatchWithReferee(batch);
        Assert.Equal(35, referee.TotalCases); // 5 families x 7 scenarios
        Assert.Equal(0, referee.FalseAlarms);
        Assert.Equal(0, referee.MissedFaults);
        Assert.Equal(0.0, referee.FalseAlarmRate);
        Assert.Equal(0.0, referee.MissRate);
        Assert.Equal(5, referee.AmbiguousCasesCorrectlyAbstained);
    }
}

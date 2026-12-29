using Hydronom.Discovery;
using Xunit;

namespace Hydronom.Discovery.Tests;

public sealed class CalibrationRecoveryTests
{
    public static IEnumerable<object[]> Seeds => new[] { 20261229, 7, 99, 12345 }.Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(Seeds))]
    public void EachKind_RecoversSyntheticParameters_AndHoldoutAccepts(int seed)
    {
        var truth = SyntheticMeasurements.DefaultTruth(seed);
        var engine = new CalibrationEngine();
        foreach (CalibrationKind kind in Enum.GetValues<CalibrationKind>())
        {
            var request = SyntheticMeasurements.BuildRequest(kind, "DEV-1", "dev-1", truth, true);
            var candidate = engine.Estimate(request, 1, null);
            Assert.Equal(CalibrationRecordState.Candidate, candidate.State);
            var evaluated = engine.Evaluate(candidate, request.Holdout, MaxHoldout(kind));
            Assert.True(evaluated.State == CalibrationRecordState.Validated, $"{kind} seed {seed}: {evaluated.Reason} q={evaluated.QualityMetric}");
            Assert.NotNull(candidate.Uncertainty);
            Assert.All(candidate.Uncertainty!.ParameterStd.Where(kv => kv.Key != "yawRad"), kv => Assert.True(kv.Value is > 0));
        }

        var bias = engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "DEV-1", "dev-1", truth, false), 1, null);
        Assert.InRange(bias.Parameters["gyroBiasZRadS"]!.Value, truth.GyroBiasZ - 0.003, truth.GyroBiasZ + 0.003);
        var accel = engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.AccelerometerOffset, "DEV-1", "dev-1", truth, false), 1, null);
        Assert.InRange(accel.Parameters["accelOffsetXMps2"]!.Value, truth.AccelOffsetX - 0.04, truth.AccelOffsetX + 0.04);
        Assert.InRange(accel.Parameters["accelScaleX"]!.Value, 0.97, 1.03);
        var mag = engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.MagnetometerCalibration, "DEV-1", "dev-1", truth, false), 1, null);
        Assert.InRange(mag.Parameters["hardIronX"]!.Value, truth.MagHardIronX - 1.5, truth.MagHardIronX + 1.5);
        var pressure = engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.PressureOffset, "DEV-1", "dev-1", truth, false), 1, null);
        Assert.InRange(pressure.Parameters["pressureOffsetPa"]!.Value, truth.PressureOffsetPa - 2.0, truth.PressureOffsetPa + 2.0);
        var time = engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.SensorTimeOffset, "DEV-1", "dev-1", truth, false), 1, null);
        Assert.InRange(time.Parameters["timeOffsetSeconds"]!.Value, truth.TimeOffsetSeconds - 1e-9, truth.TimeOffsetSeconds + 1e-9);
        var drift = engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.DriftEstimation, "DEV-1", "dev-1", truth, false), 1, null);
        Assert.InRange(drift.Parameters["driftPerSecond"]!.Value, truth.DriftPerSecond - 0.0003, truth.DriftPerSecond + 0.0003);
        Assert.True(drift.Uncertainty!.ParameterStd["driftPerSecond"] > 0);
    }

    [Fact]
    public void Evaluate_RejectsWhenHoldoutMissing()
    {
        var truth = SyntheticMeasurements.DefaultTruth(1);
        var engine = new CalibrationEngine();
        var request = SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "DEV-1", "dev-1", truth, false);
        var candidate = engine.Estimate(request, 1, null);
        var evaluated = engine.Evaluate(candidate, null, 0.03);
        Assert.Equal(CalibrationRecordState.Rejected, evaluated.State);
        Assert.Equal("HOLDOUT_REQUIRED", evaluated.Reason);
    }

    [Fact]
    public void RejectionCases_CoverEachKind()
    {
        var truth = SyntheticMeasurements.DefaultTruth(3);
        var engine = new CalibrationEngine();

        Assert.Equal("SUDDEN_BIAS_CHANGE", engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "D", "d", truth, false) with
        {
            GyroSamples = SyntheticMeasurements.GyroWindow(truth, suddenBias: true)
        }, 1, null).Reason);

        Assert.Equal("INSUFFICIENT_ORIENTATIONS", engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.AccelerometerOffset, "D", "d", truth, false) with
        {
            AccelPoses = SyntheticMeasurements.SixFace(truth, incomplete: true)
        }, 1, null).Reason);

        Assert.Equal("LOW_OBSERVABILITY_MAG_COVERAGE", engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.MagnetometerCalibration, "D", "d", truth, false) with
        {
            MagSamples = SyntheticMeasurements.MagnetometerSweep(truth, lowObservability: true)
        }, 1, null).Reason);

        Assert.Equal("PRESSURE_REFERENCE_REQUIRED", engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.PressureOffset, "D", "d", truth, false) with
        {
            PressureReferencePa = null
        }, 1, null).Reason);

        var delayed = SyntheticMeasurements.TimeEvents(truth, delayedUnstable: true);
        Assert.Equal("DELAYED_OR_UNSTABLE_TIMESTAMPS", engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.SensorTimeOffset, "D", "d", truth, false) with
        {
            SensorEvents = delayed.Sensor,
            ReferenceEvents = delayed.Reference
        }, 1, null).Reason);

        Assert.Equal("ALIGNMENT_WINDOW_REQUIRED", engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.CoordinateAlignment, "D", "d", truth, false) with
        {
            AlignmentGravityWindow = SyntheticMeasurements.AlignmentWindow(truth, 3)
        }, 1, null).Reason);

        Assert.Equal("INSUFFICIENT_SAMPLES", engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.NoiseEstimation, "D", "d", truth, false) with
        {
            NoiseSamples = SyntheticMeasurements.NoiseWindow(truth, 5)
        }, 1, null).Reason);

        Assert.Equal("LOW_OBSERVABILITY_SHORT_WINDOW", engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.DriftEstimation, "D", "d", truth, false) with
        {
            DriftSamples = SyntheticMeasurements.DriftWindow(truth, 30, 0.05)
        }, 1, null).Reason);
    }

    [Fact]
    public void MultiSeedRecoveryExperiment_ReportsFiniteErrors()
    {
        var engine = new CalibrationEngine();
        var errors = new List<double>();
        foreach (int seed in new[] { 11, 22, 33, 44, 55 })
        {
            var truth = SyntheticMeasurements.DefaultTruth(seed);
            var bias = engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "D", "d", truth, false), 1, null);
            errors.Add(Math.Abs(bias.Parameters["gyroBiasZRadS"]!.Value - truth.GyroBiasZ));
        }
        Assert.All(errors, e => Assert.InRange(e, 0, 0.003));
        Assert.True(errors.Average() < 0.002);
    }

    private static double MaxHoldout(CalibrationKind kind) => kind switch
    {
        CalibrationKind.ImuBias => 0.03,
        CalibrationKind.AccelerometerOffset => 0.15,
        CalibrationKind.MagnetometerCalibration => 2.0,
        CalibrationKind.PressureOffset => 8.0,
        CalibrationKind.SensorTimeOffset => 0.01,
        CalibrationKind.CoordinateAlignment => 0.25,
        CalibrationKind.NoiseEstimation => 0.003,
        CalibrationKind.DriftEstimation => 0.002,
        _ => 1.0
    };
}

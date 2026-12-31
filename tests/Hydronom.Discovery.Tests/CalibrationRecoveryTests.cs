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
        }

        var bias = engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "DEV-1", "dev-1", truth, false), 1, null);
        Assert.InRange(bias.Parameters["gyroBiasZRadS"]!.Value, truth.GyroBiasZ - 0.003, truth.GyroBiasZ + 0.003);
        var time = engine.Estimate(SyntheticMeasurements.BuildRequest(CalibrationKind.SensorTimeOffset, "DEV-1", "dev-1", truth, false), 1, null);
        Assert.InRange(time.Parameters["timeOffsetSeconds"]!.Value, truth.TimeOffsetSeconds - 0.005, truth.TimeOffsetSeconds + 0.005);
        Assert.True(time.Parameters["timeOffsetSeconds"]!.Value != truth.TimeOffsetSeconds || time.Uncertainty!.ResidualRms > 0);
    }

    [Fact]
    public void CombinedRollAndPitch_AreRecoveredWithSameHoldoutConvention()
    {
        var truth = SyntheticMeasurements.DefaultTruth(42);
        var engine = new CalibrationEngine();
        var request = SyntheticMeasurements.BuildRequest(CalibrationKind.CoordinateAlignment, "DEV-1", "dev-1", truth, true);
        var candidate = engine.Estimate(request, 1, null);
        Assert.InRange(candidate.Parameters["rollRad"]!.Value, truth.AlignRollRad - 0.02, truth.AlignRollRad + 0.02);
        Assert.InRange(candidate.Parameters["pitchRad"]!.Value, truth.AlignPitchRad - 0.02, truth.AlignPitchRad + 0.02);
        Assert.True(candidate.Uncertainty!.ParameterStd["rollRad"] < 0.05);
        Assert.Null(candidate.Uncertainty.ParameterStd["yawRad"]);
        var evaluated = engine.Evaluate(candidate, request.Holdout, 0.25);
        Assert.Equal(CalibrationRecordState.Validated, evaluated.State);
    }

    [Fact]
    public void Evaluate_RejectsMissingHoldout()
    {
        var truth = SyntheticMeasurements.DefaultTruth(1);
        var engine = new CalibrationEngine();
        var request = SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "DEV-1", "dev-1", truth, false);
        var candidate = engine.Estimate(request, 1, null);
        Assert.Equal("HOLDOUT_REQUIRED", engine.Evaluate(candidate, null, 0.03).Reason);
    }

    [Fact]
    public void Evaluate_RejectsHoldoutFromDifferentDevice()
    {
        var truth = SyntheticMeasurements.DefaultTruth(2);
        var engine = new CalibrationEngine();
        var request = SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "DEV-1", "dev-1", truth, true);
        var candidate = engine.Estimate(request, 1, null);
        var other = request.Holdout! with { InventoryKey = "other-device" };
        Assert.Equal("HOLDOUT_DEVICE_OR_KIND_MISMATCH", engine.Evaluate(candidate, other, 0.03).Reason);
    }

    [Fact]
    public void Evaluate_RejectsHoldoutIdenticalToTraining()
    {
        var truth = SyntheticMeasurements.DefaultTruth(2);
        var engine = new CalibrationEngine();
        var request = SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "DEV-1", "dev-1", truth, false);
        var candidate = engine.Estimate(request, 1, null);
        Assert.Equal("HOLDOUT_IDENTICAL_TO_TRAINING", engine.Evaluate(candidate, request, 0.03).Reason);
    }

    [Fact]
    public void Reject_SuddenBiasChange()
    {
        var truth = SyntheticMeasurements.DefaultTruth(3);
        Assert.Equal("SUDDEN_BIAS_CHANGE", new CalibrationEngine().Estimate(
            SyntheticMeasurements.BuildRequest(CalibrationKind.ImuBias, "D", "d", truth, false) with
            { GyroSamples = SyntheticMeasurements.GyroWindow(truth, suddenBias: true) }, 1, null).Reason);
    }

    [Fact]
    public void Reject_IncompleteAccelFaces()
    {
        var truth = SyntheticMeasurements.DefaultTruth(3);
        Assert.Equal("INSUFFICIENT_ORIENTATIONS", new CalibrationEngine().Estimate(
            SyntheticMeasurements.BuildRequest(CalibrationKind.AccelerometerOffset, "D", "d", truth, false) with
            { AccelPoses = SyntheticMeasurements.SixFace(truth, incomplete: true) }, 1, null).Reason);
    }

    [Fact]
    public void Reject_LowObservabilityMagnetometer()
    {
        var truth = SyntheticMeasurements.DefaultTruth(3);
        Assert.Equal("LOW_OBSERVABILITY_MAG_COVERAGE", new CalibrationEngine().Estimate(
            SyntheticMeasurements.BuildRequest(CalibrationKind.MagnetometerCalibration, "D", "d", truth, false) with
            { MagSamples = SyntheticMeasurements.MagnetometerSweep(truth, lowObservability: true) }, 1, null).Reason);
    }

    [Fact]
    public void Reject_MissingPressureReference()
    {
        var truth = SyntheticMeasurements.DefaultTruth(3);
        Assert.Equal("PRESSURE_REFERENCE_REQUIRED", new CalibrationEngine().Estimate(
            SyntheticMeasurements.BuildRequest(CalibrationKind.PressureOffset, "D", "d", truth, false) with
            { PressureReferencePa = null }, 1, null).Reason);
    }

    [Fact]
    public void Reject_DelayedUnstableTimeOffset()
    {
        var truth = SyntheticMeasurements.DefaultTruth(3);
        var delayed = SyntheticMeasurements.TimeEvents(truth, delayedUnstable: true);
        var delayedRecord = new CalibrationEngine().Estimate(
            SyntheticMeasurements.BuildRequest(CalibrationKind.SensorTimeOffset, "D", "d", truth, false) with
            { SensorEvents = delayed.Sensor, ReferenceEvents = delayed.Reference }, 1, null);
        Assert.Equal(CalibrationRecordState.Rejected, delayedRecord.State);
        Assert.Contains(delayedRecord.Reason, new[] { "DELAYED_OR_UNSTABLE_TIMESTAMPS", "EVENT_MATCHING_FAILED" });
    }

    [Fact]
    public void Reject_ShortAlignmentWindow()
    {
        var truth = SyntheticMeasurements.DefaultTruth(3);
        Assert.Equal("ALIGNMENT_WINDOW_REQUIRED", new CalibrationEngine().Estimate(
            SyntheticMeasurements.BuildRequest(CalibrationKind.CoordinateAlignment, "D", "d", truth, false) with
            { AlignmentGravityWindow = SyntheticMeasurements.AlignmentWindow(truth, 3) }, 1, null).Reason);
    }

    [Fact]
    public void Reject_ShortNoiseWindow()
    {
        var truth = SyntheticMeasurements.DefaultTruth(3);
        Assert.Equal("INSUFFICIENT_SAMPLES", new CalibrationEngine().Estimate(
            SyntheticMeasurements.BuildRequest(CalibrationKind.NoiseEstimation, "D", "d", truth, false) with
            { NoiseSamples = SyntheticMeasurements.NoiseWindow(truth, 5) }, 1, null).Reason);
    }

    [Fact]
    public void Reject_ShortDriftWindow()
    {
        var truth = SyntheticMeasurements.DefaultTruth(3);
        Assert.Equal("LOW_OBSERVABILITY_SHORT_WINDOW", new CalibrationEngine().Estimate(
            SyntheticMeasurements.BuildRequest(CalibrationKind.DriftEstimation, "D", "d", truth, false) with
            { DriftSamples = SyntheticMeasurements.DriftWindow(truth, 30, 0.05) }, 1, null).Reason);
    }

    private static double MaxHoldout(CalibrationKind kind) => kind switch
    {
        CalibrationKind.ImuBias => 0.03,
        CalibrationKind.AccelerometerOffset => 0.15,
        CalibrationKind.MagnetometerCalibration => 2.0,
        CalibrationKind.PressureOffset => 8.0,
        CalibrationKind.SensorTimeOffset => 0.02,
        CalibrationKind.CoordinateAlignment => 0.25,
        CalibrationKind.NoiseEstimation => 0.50,
        CalibrationKind.DriftEstimation => 0.08,
        _ => 1.0
    };
}

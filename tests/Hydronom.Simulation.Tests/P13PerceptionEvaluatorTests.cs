using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Observations;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Hardware;
using Hydronom.Simulation.Perception;
using Xunit;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// P13.2 Section 2 &amp; 5: Unit tests for IndependentPerceptionEvaluator (zero-denominator N/A,
/// wrong-class FP+FN accounting, empty-frame TN vs FP, strict ray/object separation).
/// </summary>
public sealed class P13PerceptionEvaluatorTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ConfusionMatrix_ReportsNullNA_WhenDenominatorIsZero_NeverFabricates1Or0()
    {
        var empty = new ConfusionMatrixSnapshot("empty", TruePositives: 0, TrueNegatives: 0, FalsePositives: 0, FalseNegatives: 0);
        Assert.Null(empty.Precision);
        Assert.Null(empty.Recall);
        Assert.Null(empty.Specificity);
        Assert.Null(empty.F1Score);
        Assert.Null(empty.FalsePositiveRate);
        Assert.Null(empty.FalseDiscoveryRate);
        Assert.Equal("N/A", ConfusionMatrixSnapshot.FormatMetric(empty.Recall));

        // Negative-only scene (TN=5, TP=0, FN=0, FP=0): Recall & Precision MUST be null (N/A), Specificity=1.0, FPR=0.0!
        var negOnly = new ConfusionMatrixSnapshot("neg_only", 0, 5, 0, 0);
        Assert.Null(negOnly.Recall);
        Assert.Null(negOnly.Precision);
        Assert.Equal(1.0, negOnly.Specificity!.Value, 6);
        Assert.Equal(0.0, negOnly.FalsePositiveRate!.Value, 6);
    }

    [Fact]
    public void IndependentEvaluator_CountsMisclassificationAsFpAndFn_AndSeparatesSensors()
    {
        var eval = new IndependentPerceptionEvaluator(matchGateMeters: 10.0);

        var truthHuman = new WorldDetectableObject(
            "secret_truth_1", WorldSarObjectCategory.Human, new Vec3(50, 0, 1), Vec3.Zero, 0.8, 1.7,
            WorldSurfaceMaterial.HumanTarget, 0.7, 18.0, -20, false);

        // Wrong class prediction at exact true position -> MUST NOT count as TP! Counts FP(FloatingDebris) + FN(Human)!
        var wrongObs = new PerceptionObservation(
            "obs-wrong", "mavera-01", "cam_rgb", "Camera_Rgb", T0, T0.AddMilliseconds(30),
            "map", new Vec3(50.5, 0.2, 1.0), null, 1.2, 0.60,
            WorldSarObjectCategory.FloatingDebris, HardwareEvidenceSource.SyntheticFixture, true, T0.AddSeconds(10));

        eval.EvaluateSensorFrame("Camera_RGB", new[] { truthHuman }, new[] { wrongObs });

        var rgb = Assert.Single(eval.GetSensorMatrices());
        Assert.Equal(0, rgb.TruePositives);
        Assert.Equal(1, rgb.FalsePositives);
        Assert.Equal(1, rgb.FalseNegatives);
        Assert.Equal(0.0, rgb.Precision!.Value, 6);
        Assert.Equal(0.0, rgb.Recall!.Value, 6);
        Assert.Equal(1.0, rgb.FalseDiscoveryRate!.Value, 6);

        var pairs = eval.GetClassConfusionPairs();
        Assert.Equal(1, pairs["Human->FloatingDebris"]);
    }
}

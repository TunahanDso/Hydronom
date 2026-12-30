using System;
using System.Text.Json;
using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// P13.3 Section 8: Validates all 8 cooperative perception &amp; localization V1 contracts
/// and StudioPerceptionOperatorBriefV1 projection answering all 10 Studio operator questions.
/// </summary>
public sealed class P13_3CooperativeContractsTests
{
    [Fact]
    public void CooperativeContractsV1_RoundTripJson_AndAnswerAll10StudioOperatorQuestions()
    {
        var now = new DateTimeOffset(2026, 6, 1, 10, 5, 12, TimeSpan.Zero);

        var relPose = new RelativeVehiclePoseV1("map", 0.4, -5.0, -46.5, 0.0, 1.2, 1.2, 1.8, 3.0);
        var coopObs = new CooperativeLocalizationObservationV1(
            CooperativeLocalizationObservationV1.CurrentSchemaVersion,
            "coop-001", "demirag-01", "mavera-01", "demirag_rgb", "VisualRelativePose",
            now, now.AddMilliseconds(60), "map",
            410.0, 5.0, 48.0, 0.9, relPose,
            410.4, 0.0, 1.5, 1.5, 1.5, 2.0, 0.86,
            new[] { "demirag-01" });
        Assert.True(coopObs.IsValid());

        // Self-observation MUST be rejected by contract validation
        Assert.False((coopObs with { TargetVehicleId = "demirag-01" }).IsValid());

        var evidence = new DetectionEvidenceV1(
            DetectionEvidenceV1.CurrentSchemaVersion,
            "vis-001", "cam_thermal", "demirag-01", now,
            120, 80, 28, 44, 0.89,
            180.2, 20.1, 0.5, 1.4, 1.4, 2.0,
            VisionTargetClassV1.HumanInWater,
            VisionSourceProvenanceV1.SyntheticImage,
            PerceptionDetectionLevelV1.ImageProcessing,
            4.2,
            new[] { "FogVisibility45m" });
        Assert.True(evidence.IsValid());

        var locHealth = new LocalizationHealthV1(
            LocalizationHealthV1.CurrentSchemaVersion,
            "mavera-01", "gnss_denied_eskf_v2", now,
            "AidedDeadReckoning", true, 0.81, 45.0, false,
            1.6, 0.18, 0.12, 1.1,
            new[] { "PositionX", "PositionY" },
            new[] { "dvl_mavera", "coop:demirag-01" },
            new[] { "gnss_mavera:UNDER_BRIDGE" },
            "Under bridge cooperative-aided localization.");

        var track = new SharedPerceptionTrackV1(
            SharedPerceptionTrackV1.CurrentSchemaVersion,
            "trk-00001", "map", SarTargetClassV1.Human, "Moving",
            180.2, 20.1, 0.5, 0.3, 0.0, 0.0,
            1.1, 0.91, TrackLifecycleStateV1.Confirmed,
            "demirag-01",
            new[] { "demirag-01", "mavera-01" },
            new[] { "demirag-01:cam_thermal", "mavera-01:cam_rgb" },
            3, 1, 0, now.AddSeconds(-4), now);

        var visSnap = new SensorVisibilitySnapshotV1(
            SensorVisibilitySnapshotV1.CurrentSchemaVersion,
            "mavera-01", "cam_rgb", "Camera_RGB", now,
            38.0, 140.0, 0.32, 0.15, 0.10, 1.8,
            new[] { PerceptionFailureReasonV1.EnvironmentalDegradationFog });

        var evAccepted = new LocalizationCorrectionEventV1(
            LocalizationCorrectionEventV1.CurrentSchemaVersion,
            "evt-1", "mavera-01", "demirag-01", "coop-001", now,
            true, PerceptionFailureReasonV1.None, "CI fused omega=0.62",
            "CovarianceIntersection", 0.62, 6.4, 1.6, 4.1, 6.2, 1.4);

        var evRejected = new LocalizationCorrectionEventV1(
            LocalizationCorrectionEventV1.CurrentSchemaVersion,
            "evt-2", "mavera-01", "arazi-01", "coop-loop-9", now,
            false, PerceptionFailureReasonV1.CircularDependency, "mavera-01 already in dependency chain",
            "CovarianceIntersection", null, 1.6, 1.6, 0.0);

        var envHealth = new EnvironmentalPerceptionHealthV1(
            EnvironmentalPerceptionHealthV1.CurrentSchemaVersion,
            "mavera-01", now, locHealth,
            new[] { track },
            new[] { visSnap },
            new[] { evAccepted, evRejected },
            new[] { PerceptionFailureReasonV1.EnvironmentalDegradationFog, PerceptionFailureReasonV1.GnssDenied });
        Assert.True(envHealth.IsValid());

        string json = JsonSerializer.Serialize(envHealth);
        var roundTrip = JsonSerializer.Deserialize<EnvironmentalPerceptionHealthV1>(json);
        Assert.NotNull(roundTrip);
        Assert.True(roundTrip!.IsValid());

        // Verify all 10 Studio operator questions answered cleanly
        var brief = StudioPerceptionOperatorBriefV1.Project(roundTrip);
        Assert.Equal("mavera-01", brief.VehicleId);
        Assert.Single(brief.WhatVehicleSees);
        Assert.Equal(2, brief.ObservingSensors.Count);
        Assert.Equal(0.91, brief.MaxTrackConfidence01, 4);
        Assert.Contains("demirag-01", brief.InformationSourceVehicles);
        Assert.Equal(1.6, brief.HorizontalAccuracyStdM, 4);
        Assert.Equal(1, brief.RejectedObservationCount);
        Assert.Contains("coop-loop-9:CircularDependency", brief.RejectionReasons);
        Assert.Contains("cam_rgb:EnvironmentalDegradationFog", brief.SensorEnvironmentalImpairments);
        Assert.Contains("demirag-01->mavera-01", brief.AssistingVehicles);
        Assert.Equal(4.8, brief.TotalCooperativeErrorReductionM!.Value, 4);
    }
}

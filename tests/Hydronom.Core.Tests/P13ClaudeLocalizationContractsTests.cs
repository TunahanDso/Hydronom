using System;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Localization;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// P13.2 Section 8: Validates Claude P12 integration contracts for localization health,
/// per-axis observability, sensor environment queries, and visual odometry adapter contract.
/// </summary>
public sealed class P13ClaudeLocalizationContractsTests
{
    [Fact]
    public void LocalizationHealthAndSensorEnvironmentV1_RoundTripJson_AndValidateBounds()
    {
        var now = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);

        var healthDto = new LocalizationHealthV1(
            SchemaVersion: LocalizationHealthV1.CurrentSchemaVersion,
            VehicleId: "derun-01",
            EstimatorName: "gnss_denied_eskf",
            TimestampUtc: now,
            HealthMode: LocalizationHealthMode.AidedDeadReckoning.ToString(),
            EstimateAvailable: true,
            Confidence01: 0.78,
            GnssOutageDurationSeconds: 45.0,
            IsReacquiringGnss: false,
            HorizontalPositionStdM: 1.45,
            VerticalPositionStdM: 0.14,
            VelocityStdNormMps: 0.18,
            YawStdDeg: 1.2,
            UnobservableAxes: new[] { "PositionX", "PositionY" },
            ActiveAidingSensors: new[] { "dvl_derun", "depth_ms5837", "imu_main" },
            FaultedOrRejectedSensors: new[] { "gnss_main:UNDERWATER_RF_ATTENUATION" },
            DiagnosticsSummary: "Submerged DVL+Depth aided dead reckoning; global XY unbounded without external fix.");

        Assert.True(healthDto.IsValid());

        string json = JsonSerializer.Serialize(healthDto);
        var back = JsonSerializer.Deserialize<LocalizationHealthV1>(json);
        Assert.NotNull(back);
        Assert.Equal("derun-01", back!.VehicleId);
        Assert.Equal(2, back.UnobservableAxes.Count);
        Assert.True(back.IsValid());

        // Reject out-of-range confidence or negative outage duration
        Assert.False((healthDto with { Confidence01 = 1.2 }).IsValid());
        Assert.False((healthDto with { GnssOutageDurationSeconds = -1.0 }).IsValid());

        var envDto = new SensorEnvironmentQueryV1(
            SchemaVersion: SensorEnvironmentQueryV1.CurrentSchemaVersion,
            WorldId: "operation_confluence_ref_12km",
            PositionX: 410.0, PositionY: 0.0, PositionZ: 1.5,
            SimTimeSeconds: 12.5,
            TerrainElevationM: -11.8,
            IsInWater: true, WaterDepthM: 11.8,
            SkyViewFactor01: 0.12, HorizonElevationMaskDeg: 35.0,
            UnderBridge: true, InTunnel: false,
            ForestCanopyDensity01: 0.0,
            RainRateMmPerHr: 5.0, FogVisibilityM: 250.0,
            AmbientLightLux: 12000.0, WaterTurbidityNtu: 6.0);
        Assert.True(envDto.IsValid());
        Assert.False((envDto with { FogVisibilityM = 0.0 }).IsValid());
    }

    [Fact]
    public void VisualOdometryDelta_AndAxisObservability_EnforceExplicitContracts()
    {
        var t0 = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        var vo = new VisualOdometryDelta(
            "vo_stereo", t0, t0.AddMilliseconds(100),
            new Vec3(0.25, 0.01, -0.02), 0.005,
            PositionStdM: 0.04, YawStdRad: 0.003,
            TrackedFeatureInliers: 84, Valid: true);
        Assert.True(vo.IsFinite);

        var badVo = vo with { PositionStdM = 0.0 };
        Assert.False(badVo.IsFinite);

        var obs = new LocalizationAxisObservability(
            PositionX: AxisObservabilityStatus.Unobservable,
            PositionY: AxisObservabilityStatus.Unobservable,
            PositionZ: AxisObservabilityStatus.Observable,
            VelocityX: AxisObservabilityStatus.Observable,
            VelocityY: AxisObservabilityStatus.Observable,
            VelocityZ: AxisObservabilityStatus.Observable,
            Roll: AxisObservabilityStatus.Observable,
            Pitch: AxisObservabilityStatus.Observable,
            Yaw: AxisObservabilityStatus.WeaklyObservable,
            UnobservableAxes: new[] { "PositionX", "PositionY" },
            ReasonSummary: "GNSS denied; DVL constrains body velocity, depth constrains Z, global XY unanchored.");
        Assert.False(obs.HorizontalPositionObservable);
        Assert.True(obs.VerticalPositionObservable);
    }
}

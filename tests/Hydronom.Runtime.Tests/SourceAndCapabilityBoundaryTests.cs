using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Time;
using Hydronom.Runtime.Simulation.Physics;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.Vehicles.Loading;
using Xunit;

namespace Hydronom.Runtime.Tests;

/// <summary>
/// HYD-B03 Mission x Observation Validity Matrix tests using real VehicleProfiles,
/// VehicleProfileSensorMapper, and CapabilityDrivenStateEstimator (CDSE):
/// 1) GPS-less UUV with valid IMU + Depth authorizes DepthHold / HeadingHold even at degraded confidence (~0.48),
///    but REJECTS GlobalWaypoint despite confidence >= 0.45!
/// 2) Surface boat with valid GPS + IMU authorizes GlobalWaypoint, but REJECTS DepthHold (no depth sensor/heave).
/// 3) Surface boat with stale/held horizontal GPS observation REJECTS GlobalWaypoint even when fresh IMU keeps
///    aggregate confidence >= 0.45!
/// </summary>
public sealed class SourceAndCapabilityBoundaryTests
{
    private static readonly DateTime FixedEpochUtc = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task GpsLessUuv_WithValidImuAndDepth_AuthorizesDepthHold_RejectsGlobalWaypointDespiteConfidenceAboveThreshold()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var loader = new VehicleProfilePackageLoader();
        var uuv = loader.LoadProfile(FindProfileDir("hydronom_uuv_main_2026"));

        var truthProvider = new PhysicsTruthProvider("uuv-b03-truth");
        var controlState = new SimulationControlState(uuv.VehicleId, false);
        controlState.CommitSynthetic(VehicleState.Zero with { Position = new Vec3(0, 0, -1.5) }, clock.UtcNow);
        Assert.True(controlState.Current.TryCreatePhysicsTruth(out var truth));
        truthProvider.Publish(truth);

        var sensorRuntime = VehicleProfileSensorMapper.BuildSensorRuntime(uuv, truthProvider, timeSource: clock, randomSeedBase: 11);
        try
        {
            await sensorRuntime.StartAsync();
            var samples = await sensorRuntime.ReadBatchAsync();

            var estimator = new CapabilityDrivenStateEstimator();
            var context = FusionContext.Create(uuv.VehicleId, clock, frameId: "map", maxSampleAgeMs: 2_000.0);
            var fused = estimator.Fuse(samples, context);

            Assert.NotNull(fused);
            Assert.True(fused!.Value.Quality.Confidence >= 0.45, $"Expected degraded IMU+Depth confidence >= 0.45, got {fused.Value.Quality.Confidence}.");

            // Matrix row 1: DepthHold -> AUTHORIZED (VerticalPosition + Heading both measured & fresh)
            var depthDecision = MissionObservabilityGate.Evaluate(
                MissionObservabilityRequirement.ForObjective(MissionObjectiveKind.DepthHold, maxObservationAgeMs: 2_000.0, minAggregateConfidence: 0.45),
                uuv,
                fused.Value,
                clock.UtcNow);
            Assert.True(depthDecision.IsAuthorized, depthDecision.Summary);

            // Matrix row 2: HeadingHold -> AUTHORIZED
            var headingDecision = MissionObservabilityGate.Evaluate(
                MissionObservabilityRequirement.ForObjective(MissionObjectiveKind.HeadingHold, maxObservationAgeMs: 2_000.0, minAggregateConfidence: 0.45),
                uuv,
                fused.Value,
                clock.UtcNow);
            Assert.True(headingDecision.IsAuthorized, headingDecision.Summary);

            // Matrix row 3 (Negative counter-example): GlobalWaypoint -> MUST BE REJECTED even though AggregateConfidenceMet == true!
            var globalDecision = MissionObservabilityGate.Evaluate(
                MissionObservabilityRequirement.ForObjective(MissionObjectiveKind.GlobalWaypoint, maxObservationAgeMs: 2_000.0, minAggregateConfidence: 0.45),
                uuv,
                fused.Value,
                clock.UtcNow);
            Assert.True(globalDecision.AggregateConfidenceMet);
            Assert.False(globalDecision.IsAuthorized, "GPS-less UUV must NEVER authorize GlobalWaypoint solely from aggregate confidence >= 0.45.");
            Assert.Contains(globalDecision.FailureReasons, r => r.Contains("HorizontalPosition", StringComparison.Ordinal));
        }
        finally
        {
            await sensorRuntime.StopAsync();
        }
    }

    [Fact]
    public async Task SurfaceVehicle_WithFreshGpsAndImu_AuthorizesGlobalWaypoint_RejectsDepthHold_AndRejectsStaleHorizontalGps()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var loader = new VehicleProfilePackageLoader();
        var surface = loader.LoadProfile(FindProfileDir("hydronom_surface_mk1"));

        var truthProvider = new PhysicsTruthProvider("surface-b03-truth");
        var controlState = new SimulationControlState(surface.VehicleId, false);
        controlState.CommitSynthetic(VehicleState.Zero with { Position = new Vec3(4.0, 2.0, 0.0) }, clock.UtcNow);
        Assert.True(controlState.Current.TryCreatePhysicsTruth(out var truth1));
        truthProvider.Publish(truth1);

        var sensorRuntime = VehicleProfileSensorMapper.BuildSensorRuntime(surface, truthProvider, timeSource: clock, randomSeedBase: 22);
        try
        {
            await sensorRuntime.StartAsync();
            var samples1 = await sensorRuntime.ReadBatchAsync();

            var estimator = new CapabilityDrivenStateEstimator();
            var context1 = FusionContext.Create(surface.VehicleId, clock, frameId: "map", maxSampleAgeMs: 2_000.0);
            var fused1 = estimator.Fuse(samples1, context1);

            Assert.NotNull(fused1);

            // Matrix row 4: Fresh GPS + IMU on surface vehicle -> GlobalWaypoint AUTHORIZED
            var globalOk = MissionObservabilityGate.Evaluate(
                MissionObservabilityRequirement.ForObjective(MissionObjectiveKind.GlobalWaypoint, maxObservationAgeMs: 1_000.0),
                surface,
                fused1!.Value,
                clock.UtcNow);
            Assert.True(globalOk.IsAuthorized, globalOk.Summary);

            // Matrix row 5 (Negative): DepthHold on surface vehicle (no depth sensor, no heave) -> REJECTED
            var depthRejected = MissionObservabilityGate.Evaluate(
                MissionObservabilityRequirement.ForObjective(MissionObjectiveKind.DepthHold, maxObservationAgeMs: 1_000.0),
                surface,
                fused1.Value,
                clock.UtcNow);
            Assert.False(depthRejected.IsAuthorized);
            Assert.Contains(depthRejected.FailureReasons, r => r.Contains("VerticalPosition", StringComparison.Ordinal));

            // Matrix row 6 (Negative): Advance clock so GPS observation becomes stale, then fuse IMU-only (held horizontal)
            clock.Step(TimeSpan.FromMilliseconds(800));
            controlState.CommitSynthetic(VehicleState.Zero with { Position = new Vec3(5.0, 2.0, 0.0) }, clock.UtcNow);
            Assert.True(controlState.Current.TryCreatePhysicsTruth(out var truth2));
            truthProvider.Publish(truth2);

            var samples2 = await sensorRuntime.ReadBatchAsync();
            var imuOnlySamples = samples2.Where(s => s.DataKind == SensorDataKind.Imu).ToArray();
            var context2 = FusionContext.Create(surface.VehicleId, clock, frameId: "map", maxSampleAgeMs: 2_000.0);
            var fusedHeld = estimator.Fuse(imuOnlySamples, context2);

            Assert.NotNull(fusedHeld);
            Assert.Equal(FusionComponentMode.Held, fusedHeld!.Value.TemporalEvidence!.Value.HorizontalPosition.Mode);

            // Held horizontal observation MUST be rejected for GlobalWaypoint even if within 2000ms hold window!
            var heldRejected = MissionObservabilityGate.Evaluate(
                MissionObservabilityRequirement.ForObjective(MissionObjectiveKind.GlobalWaypoint, maxObservationAgeMs: 2_000.0, minAggregateConfidence: 0.20),
                surface,
                fusedHeld.Value,
                clock.UtcNow);
            Assert.False(heldRejected.IsAuthorized, "Held (non-measured) horizontal position must not authorize GlobalWaypoint.");
            Assert.Contains(heldRejected.FailureReasons, r => r.StartsWith("AXIS_HELD_NOT_OBSERVED:HorizontalPosition", StringComparison.Ordinal));

            // Matrix row 7 (Negative): Evaluate fused1 after horizontal observation exceeds maxObservationAgeMs -> STALE REJECTED
            var staleRejected = MissionObservabilityGate.Evaluate(
                MissionObservabilityRequirement.ForObjective(MissionObjectiveKind.GlobalWaypoint, maxObservationAgeMs: 500.0),
                surface,
                fused1.Value,
                clock.UtcNow);
            Assert.False(staleRejected.IsAuthorized);
            Assert.Contains(staleRejected.FailureReasons, r => r.StartsWith("AXIS_OBSERVATION_STALE:HorizontalPosition", StringComparison.Ordinal));
        }
        finally
        {
            await sensorRuntime.StopAsync();
        }
    }

    private static string FindProfileDir(string profileId)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles", profileId);
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Hydronom repository root.");
    }
}

using System.Text.Json;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Modules;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.State.Authority;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Actuation;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.FusionRuntime;
using Hydronom.Runtime.Operations.Snapshots;
using Hydronom.Runtime.Simulation.Physics;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Telemetry;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.Vehicles.Loading;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Runtime.Tests;

public sealed class VehicleProfileEndToEndIntegrationTests
{
    private static readonly DateTime FixedEpochUtc = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SameCommand_DifferentProfiles_ProducesDifferentPhysicalMotionDueToMassAndDrag()
    {
        var loader = new VehicleProfilePackageLoader();
        var profilesRoot = FindProfilesRoot();

        var uuv = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_uuv_main_2026"));
        var surface = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_surface_mk1"));
        var miniRov = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_mini_rov_2026"));

        var uuvRun = SimulateStraightSurge(uuv, requestedFxN: 4.0, steps: 25, dtSeconds: 0.02);
        var surfaceRun = SimulateStraightSurge(surface, requestedFxN: 4.0, steps: 25, dtSeconds: 0.02);
        var miniRun = SimulateStraightSurge(miniRov, requestedFxN: 4.0, steps: 25, dtSeconds: 0.02);

        // Same requested surge force is achieved on all three profiles.
        Assert.InRange(uuvRun.AchievedFxN, 3.99, 4.01);
        Assert.InRange(surfaceRun.AchievedFxN, 3.99, 4.01);
        Assert.InRange(miniRun.AchievedFxN, 3.99, 4.01);

        // First-step linear velocity from rest matches the exact continuous Riccati ODE solution
        // m * dv/dt = F - d1 * v - d2 * v^2 (v(0) = 0) integrated by 2nd-order RK2 midpoint stepping,
        // and lies strictly below the dragless Newton upper bound (F / m) * dt when hydrodynamic drag is active.
        var uuvPhys = VehicleProfilePhysicsResolver.Resolve(uuv);
        var surfacePhys = VehicleProfilePhysicsResolver.Resolve(surface);
        var miniPhys = VehicleProfilePhysicsResolver.Resolve(miniRov);

        var expectedUuvVx = ExactStraightSurgeVelocityFromRest(uuvRun.AchievedFxN, uuvPhys.MassKg, uuvPhys.LinearDragBody.X, uuvPhys.QuadraticDragBody.X, 0.02);
        var expectedSurfaceVx = ExactStraightSurgeVelocityFromRest(surfaceRun.AchievedFxN, surfacePhys.MassKg, surfacePhys.LinearDragBody.X, surfacePhys.QuadraticDragBody.X, 0.02);
        var expectedMiniVx = ExactStraightSurgeVelocityFromRest(miniRun.AchievedFxN, miniPhys.MassKg, miniPhys.LinearDragBody.X, miniPhys.QuadraticDragBody.X, 0.02);

        Assert.InRange(uuvRun.FirstStepVx, expectedUuvVx - 1e-6, expectedUuvVx + 1e-6);
        Assert.InRange(surfaceRun.FirstStepVx, expectedSurfaceVx - 1e-6, expectedSurfaceVx + 1e-6);
        Assert.InRange(miniRun.FirstStepVx, expectedMiniVx - 1e-6, expectedMiniVx + 1e-6);

        Assert.True(uuvRun.FirstStepVx < (uuvRun.AchievedFxN / uuvPhys.MassKg) * 0.02);
        Assert.True(surfaceRun.FirstStepVx < (surfaceRun.AchievedFxN / surfacePhys.MassKg) * 0.02);
        Assert.True(miniRun.FirstStepVx < (miniRun.AchievedFxN / miniPhys.MassKg) * 0.02);

        // Lighter & lower-drag vehicles strictly accelerate faster and travel farther under identical thrust.
        Assert.True(
            miniRun.FinalPositionX > surfaceRun.FinalPositionX &&
            surfaceRun.FinalPositionX > uuvRun.FinalPositionX,
            $"Expected miniRov ({miniRun.FinalPositionX:F4} m) > surface ({surfaceRun.FinalPositionX:F4} m) > uuv ({uuvRun.FinalPositionX:F4} m).");

        Assert.True(
            miniRun.FinalVx > surfaceRun.FinalVx &&
            surfaceRun.FinalVx > uuvRun.FinalVx,
            $"Expected miniRov Vx ({miniRun.FinalVx:F4}) > surface Vx ({surfaceRun.FinalVx:F4}) > uuv Vx ({uuvRun.FinalVx:F4}).");
    }

    [Fact]
    public void AsymmetricForwardAndReverseThrustLimits_AreEnforcedIndependentlyPerThruster()
    {
        var loader = new VehicleProfilePackageLoader();
        var profilesRoot = FindProfilesRoot();
        var clock = new DeterministicSimulationClock(FixedEpochUtc);

        // 1) hydronom_uuv_main_2026: surge 2x(18/-12), heave 2x(14/-10), sway 2x(10/-8)
        var uuv = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_uuv_main_2026"));
        using (var manager = VehicleProfileActuationMapper.CreateActuatorManager(uuv, new MockMotorController(), clock))
        {
            manager.OutputSlewRatePerSec = 0.0;
            Assert.Equal(18.0, manager.MaxThrustN, precision: 6);

            manager.Apply(new DecisionCommand(fx: 100.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0));
            Assert.True(manager.LastAllocationReport.HadSaturation);
            Assert.InRange(manager.LastForceBody.X, 35.999, 36.001);

            clock.Step(TimeSpan.FromMilliseconds(20));
            manager.Apply(new DecisionCommand(fx: -100.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0));
            Assert.True(manager.LastAllocationReport.HadSaturation);
            Assert.InRange(manager.LastForceBody.X, -24.001, -23.999);

            clock.Step(TimeSpan.FromMilliseconds(20));
            manager.Apply(new DecisionCommand(fx: 0, fy: 0, fz: 100.0, tx: 0, ty: 0, tz: 0));
            Assert.True(manager.LastAllocationReport.HadSaturation);
            Assert.InRange(manager.LastForceBody.Z, 27.999, 28.001);

            clock.Step(TimeSpan.FromMilliseconds(20));
            manager.Apply(new DecisionCommand(fx: 0, fy: 0, fz: -100.0, tx: 0, ty: 0, tz: 0));
            Assert.True(manager.LastAllocationReport.HadSaturation);
            Assert.InRange(manager.LastForceBody.Z, -20.001, -19.999);

            clock.Step(TimeSpan.FromMilliseconds(20));
            manager.Apply(new DecisionCommand(fx: 0, fy: 100.0, fz: 0, tx: 0, ty: 0, tz: 0));
            Assert.True(manager.LastAllocationReport.HadSaturation);
            Assert.InRange(manager.LastForceBody.Y, 19.999, 20.001);

            clock.Step(TimeSpan.FromMilliseconds(20));
            manager.Apply(new DecisionCommand(fx: 0, fy: -100.0, fz: 0, tx: 0, ty: 0, tz: 0));
            Assert.True(manager.LastAllocationReport.HadSaturation);
            Assert.InRange(manager.LastForceBody.Y, -16.001, -15.999);
        }

        // 2) hydronom_surface_mk1: 2x one-way propellers (22 N forward, 0 N reverse, CanReverse=false)
        var surface = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_surface_mk1"));
        using (var manager = VehicleProfileActuationMapper.CreateActuatorManager(surface, new MockMotorController(), clock))
        {
            manager.OutputSlewRatePerSec = 0.0;
            Assert.Equal(22.0, manager.MaxThrustN, precision: 6);

            manager.Apply(new DecisionCommand(fx: 100.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0));
            Assert.True(manager.LastAllocationReport.HadSaturation);
            Assert.InRange(manager.LastForceBody.X, 43.999, 44.001);

            clock.Step(TimeSpan.FromMilliseconds(20));
            manager.Apply(new DecisionCommand(fx: -20.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0));
            Assert.InRange(manager.LastForceBody.X, -1e-9, 1e-9);
            Assert.All(manager.Thrusters, t => Assert.True(t.Current >= -1e-9, $"One-way thruster {t.Id} received reverse command {t.Current}."));
        }

        // 3) hydronom_mini_rov_2026: 2x 45-deg canted horizontal thrusters (5.0 / 3.5 N)
        var miniRov = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_mini_rov_2026"));
        using (var manager = VehicleProfileActuationMapper.CreateActuatorManager(miniRov, new MockMotorController(), clock))
        {
            manager.OutputSlewRatePerSec = 0.0;
            Assert.Equal(5.0, manager.MaxThrustN, precision: 6);

            var expectedMaxFwdSurge = 2.0 * 5.0 * Math.Sqrt(0.5);
            var expectedMaxRevSurge = -2.0 * 3.5 * Math.Sqrt(0.5);

            manager.Apply(new DecisionCommand(fx: 50.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0));
            Assert.True(manager.LastAllocationReport.HadSaturation);
            Assert.InRange(manager.LastForceBody.X, expectedMaxFwdSurge - 1e-3, expectedMaxFwdSurge + 1e-3);

            clock.Step(TimeSpan.FromMilliseconds(20));
            manager.Apply(new DecisionCommand(fx: -50.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0));
            Assert.True(manager.LastAllocationReport.HadSaturation);
            Assert.InRange(manager.LastForceBody.X, expectedMaxRevSurge - 1e-3, expectedMaxRevSurge + 1e-3);
        }
    }

    [Fact]
    public void ThrusterDirectionAndMountPosition_AffectTorqueAndCoupledMotion()
    {
        var loader = new VehicleProfilePackageLoader();
        var profilesRoot = FindProfilesRoot();
        var clock = new DeterministicSimulationClock(FixedEpochUtc);

        // Differential thrust yaw torque on surface boat (y = -0.18 and +0.18, dir = +X)
        var surface = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_surface_mk1"));
        var surfacePhysics = VehicleProfilePhysicsResolver.Resolve(surface);
        using (var surfaceManager = VehicleProfileActuationMapper.CreateActuatorManager(surface, new MockMotorController(), clock))
        {
            var state = VehicleState.Zero;
            var cmd = new DecisionCommand(fx: 8.0, fy: 0.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 1.0);

            for (var i = 0; i < 20; i++)
            {
                surfaceManager.Apply(cmd);
                state = surfacePhysics.IntegrateBodyWrench(state, surfaceManager.LastForceBody, surfaceManager.LastTorqueBody, 0.02);
                clock.Step(TimeSpan.FromMilliseconds(20));
            }

            Assert.True(surfaceManager.LastTorqueBody.Z > 0.5, $"Expected positive yaw torque, got {surfaceManager.LastTorqueBody.Z}.");
            Assert.True(state.AngularVelocity.Z > 0.1, $"Expected positive yaw rate, got {state.AngularVelocity.Z}.");
            Assert.True(state.Orientation.YawDeg > 0.1, $"Expected positive yaw change, got {state.Orientation.YawDeg}.");
            Assert.NotEqual(surfaceManager.Thrusters[0].Current, surfaceManager.Thrusters[1].Current);

            // Surface boat has purely +X thrusters -> zero lateral force capability.
            surfaceManager.Apply(new DecisionCommand(fx: 0.0, fy: 4.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 0.0));
            Assert.InRange(surfaceManager.LastForceBody.Y, -1e-9, 1e-9);
        }

        // Canted 45-degree thrusters on mini ROV CAN produce lateral force & motion.
        var miniRov = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_mini_rov_2026"));
        var miniPhysics = VehicleProfilePhysicsResolver.Resolve(miniRov);
        using (var miniManager = VehicleProfileActuationMapper.CreateActuatorManager(miniRov, new MockMotorController(), clock))
        {
            var state = VehicleState.Zero;
            var swayCmd = new DecisionCommand(fx: 0.0, fy: 2.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 0.0);

            for (var i = 0; i < 20; i++)
            {
                miniManager.Apply(swayCmd);
                state = miniPhysics.IntegrateBodyWrench(state, miniManager.LastForceBody, miniManager.LastTorqueBody, 0.02);
                clock.Step(TimeSpan.FromMilliseconds(20));
            }

            Assert.True(miniManager.LastForceBody.Y > 0.5, $"Expected positive lateral force from canted thrusters, got {miniManager.LastForceBody.Y}.");
            Assert.True(state.Position.Y > 0.01, $"Expected lateral displacement Y > 0.01 m, got {state.Position.Y}.");
        }
    }

    [Fact]
    public async Task SensorRuntime_ChangesAccordingToSelectedVehicleProfile()
    {
        var loader = new VehicleProfilePackageLoader();
        var profilesRoot = FindProfilesRoot();
        var clock = new DeterministicSimulationClock(FixedEpochUtc);

        var uuv = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_uuv_main_2026"));
        var surface = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_surface_mk1"));
        var miniRov = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_mini_rov_2026"));

        var uuvBinding = VehicleProfileSensorMapper.Resolve(uuv, randomSeedBase: 100);
        var surfaceBinding = VehicleProfileSensorMapper.Resolve(surface, randomSeedBase: 200);
        var miniBinding = VehicleProfileSensorMapper.Resolve(miniRov, randomSeedBase: 300);

        Assert.True(uuvBinding.Options.EnableImu);
        Assert.True(uuvBinding.Options.EnableDepth);
        Assert.False(uuvBinding.Options.EnableGps);
        Assert.Equal(100.0, uuvBinding.ImuOptions!.RateHz);
        Assert.Equal(30.0, uuvBinding.DepthOptions!.RateHz);

        Assert.True(surfaceBinding.Options.EnableImu);
        Assert.True(surfaceBinding.Options.EnableGps);
        Assert.False(surfaceBinding.Options.EnableDepth);
        Assert.Equal(50.0, surfaceBinding.ImuOptions!.RateHz);
        Assert.Equal(5.0, surfaceBinding.GpsOptions!.RateHz);

        Assert.True(miniBinding.Options.EnableImu);
        Assert.True(miniBinding.Options.EnableDepth);
        Assert.False(miniBinding.Options.EnableGps);
        Assert.Equal(50.0, miniBinding.ImuOptions!.RateHz);
        Assert.Equal(20.0, miniBinding.DepthOptions!.RateHz);

        var uuvTruth = new PhysicsTruthProvider("uuv-truth");
        var surfaceTruth = new PhysicsTruthProvider("surface-truth");
        PublishControlTruth(uuvTruth, uuv.VehicleId, VehicleState.Zero with { Position = new Vec3(0, 0, -1.2) }, clock.UtcNow);
        PublishControlTruth(surfaceTruth, surface.VehicleId, VehicleState.Zero with { Position = new Vec3(2.5, 1.0, 0.0) }, clock.UtcNow);

        var uuvRuntime = VehicleProfileSensorMapper.BuildSensorRuntime(uuvBinding, uuvTruth, timeSource: clock);
        var surfaceRuntime = VehicleProfileSensorMapper.BuildSensorRuntime(surfaceBinding, surfaceTruth, timeSource: clock);

        try
        {
            await uuvRuntime.StartAsync();
            await surfaceRuntime.StartAsync();

            var uuvSamples = await uuvRuntime.ReadBatchAsync();
            var surfaceSamples = await surfaceRuntime.ReadBatchAsync();

            var uuvKinds = uuvSamples.Select(s => s.DataKind).OrderBy(k => k).ToArray();
            var surfaceKinds = surfaceSamples.Select(s => s.DataKind).OrderBy(k => k).ToArray();

            Assert.Equal(new[] { SensorDataKind.Imu, SensorDataKind.Depth }, uuvKinds);
            Assert.Equal(new[] { SensorDataKind.Imu, SensorDataKind.Gps }, surfaceKinds);
        }
        finally
        {
            await uuvRuntime.StopAsync();
            await surfaceRuntime.StopAsync();
        }
    }

    [Fact]
    public async Task EndToEndTelemetryPipeline_ReportsActiveProfileIdVehicleIdAndCapabilities_AcrossProfiles()
    {
        var loader = new VehicleProfilePackageLoader();
        var profilesRoot = FindProfilesRoot();

        var uuv = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_uuv_main_2026"));
        var surface = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_surface_mk1"));

        var uuvSummary = await RunClosedLoopPipelineAsync(uuv, requestedFxN: 6.0, ticks: 5, dtSeconds: 0.05);
        var surfaceSummary = await RunClosedLoopPipelineAsync(surface, requestedFxN: 6.0, ticks: 5, dtSeconds: 0.05);

        // UUV: IMU + Depth (no GPS), active profile & vehicle identity reported accurately.
        Assert.Equal("hydronom-uuv-main", uuvSummary.VehicleId);
        Assert.Equal("hydronom_uuv_main_2026", uuvSummary.ActiveProfileId);
        Assert.True(uuvSummary.HasAttitudeCapability);
        Assert.True(uuvSummary.HasDepthCapability);
        Assert.False(uuvSummary.HasGlobalPositionCapability);
        Assert.True(uuvSummary.AnySensorSimulated);
        Assert.True(uuvSummary.AllSensorsSimulated);
        Assert.True(uuvSummary.LastStateAccepted);

        // Surface boat: IMU + GPS (no Depth), active profile & vehicle identity reported accurately.
        Assert.Equal("hydronom-surface-mk1", surfaceSummary.VehicleId);
        Assert.Equal("hydronom_surface_mk1", surfaceSummary.ActiveProfileId);
        Assert.True(surfaceSummary.HasAttitudeCapability);
        Assert.True(surfaceSummary.HasGlobalPositionCapability);
        Assert.False(surfaceSummary.HasDepthCapability);
        Assert.True(surfaceSummary.AnySensorSimulated);
        Assert.True(surfaceSummary.AllSensorsSimulated);
        Assert.True(surfaceSummary.LastStateAccepted);
        Assert.True(surfaceSummary.StateX > 0.0, $"Expected positive forward progress on surface vehicle, got StateX={surfaceSummary.StateX}.");

        // Verify NDJSON payload carries activeProfileId and vehicleId consistently.
        var uuvJson = JsonSerializer.Serialize(TcpRuntimeTelemetryPublisher.BuildPayload(uuvSummary));
        var surfaceJson = JsonSerializer.Serialize(TcpRuntimeTelemetryPublisher.BuildPayload(surfaceSummary));
        Assert.Contains("\"activeProfileId\":\"hydronom_uuv_main_2026\"", uuvJson);
        Assert.Contains("\"vehicleId\":\"hydronom-uuv-main\"", uuvJson);
        Assert.Contains("\"activeProfileId\":\"hydronom_surface_mk1\"", surfaceJson);
        Assert.Contains("\"vehicleId\":\"hydronom-surface-mk1\"", surfaceJson);
    }

    [Fact]
    public void InvalidProfile_CannotStartPhysicsActuationSensorsOrBootstrap()
    {
        var loader = new VehicleProfilePackageLoader();
        var profilesRoot = FindProfilesRoot();
        var valid = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_uuv_main_2026"));

        var negativeMass = valid with
        {
            Physical = valid.Physical with
            {
                Mass = valid.Physical.Mass with { MassKg = -3.0 }
            }
        };
        Assert.Throws<VehicleProfileValidationException>(() => VehicleProfilePhysicsResolver.Resolve(negativeMass));
        Assert.Throws<VehicleProfileValidationException>(() => VehicleProfileActuationMapper.ToThrusterDescriptions(negativeMass));
        Assert.Throws<VehicleProfileValidationException>(() => VehicleProfileSensorMapper.Resolve(negativeMass));

        var zeroDirectionThruster = valid with
        {
            Actuation = valid.Actuation with
            {
                Thrusters = new[]
                {
                    valid.Actuation.Thrusters[0] with { Direction = Vec3.Zero }
                }
            }
        };
        Assert.Throws<VehicleProfileValidationException>(() => VehicleProfileActuationMapper.CreateActuatorManager(zeroDirectionThruster));

        var duplicateChannels = valid with
        {
            Actuation = valid.Actuation with
            {
                Thrusters = new[]
                {
                    valid.Actuation.Thrusters[0] with { Id = "t1", Channel = "pwm_1" },
                    valid.Actuation.Thrusters[1] with { Id = "t2", Channel = "pwm_1" }
                }
            }
        };
        Assert.Throws<InvalidOperationException>(() => VehicleProfileActuationMapper.ToThrusterDescriptions(duplicateChannels));

        var emptyEnabledActuation = valid with
        {
            Actuation = valid.Actuation with
            {
                Enabled = true,
                Thrusters = Array.Empty<VehicleThrusterProfile>()
            }
        };
        Assert.Throws<InvalidOperationException>(() => VehicleProfileActuationMapper.ToThrusterDescriptions(emptyEnabledActuation));

        var unknownBootstrapConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfilesRoot"] = profilesRoot,
                ["VehicleProfile:ProfileId"] = "nonexistent_profile_xyz"
            })
            .Build();
        Assert.Throws<InvalidOperationException>(() => VehicleProfileRuntimeBootstrapper.Bootstrap(unknownBootstrapConfig));
    }

    [Fact]
    public void SafetyLimiter_RemainsEnforcedAheadOfProfileActuatorManager()
    {
        var loader = new VehicleProfilePackageLoader();
        var profilesRoot = FindProfilesRoot();
        var uuv = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_uuv_main_2026"));
        var clock = new DeterministicSimulationClock(FixedEpochUtc);

        var limiter = new SafetyLimiter(throttleRatePerSec: 10.0, rudderRatePerSec: 5.0);
        limiter.SetAxisAbsoluteLimits(enabled: true, fx: 12.0, fy: 6.0, fz: 8.0, tx: 2.0, ty: 2.0, tz: 3.0);

        using var manager = VehicleProfileActuationMapper.CreateActuatorManager(uuv, new MockMotorController(), clock);

        // Initialize limiter history at zero (matching Runtime startup) so step demand is rate-limited.
        _ = limiter.LimitAdvanced(DecisionCommand.Zero, 0.1);

        // First step with dt=0.1s: rate limit caps Fx to <= 1.0 N (10 N/s * 0.1 s).
        var step1 = limiter.LimitAdvanced(new DecisionCommand(fx: 50.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0), 0.1);
        manager.Apply(step1.Output);
        Assert.InRange(manager.LastForceBody.X, 0.99, 1.01);

        // After sustained demand, absolute SafetyLimiter cap (12 N) holds strictly below UUV's 36 N thruster ceiling.
        DecisionCommand lastLimited = step1.Output;
        for (var i = 0; i < 30; i++)
        {
            clock.Step(TimeSpan.FromMilliseconds(100));
            lastLimited = limiter.LimitAdvanced(new DecisionCommand(fx: 50.0, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0), 0.1).Output;
            manager.Apply(lastLimited);
        }

        Assert.InRange(lastLimited.Fx, 11.99, 12.01);
        Assert.InRange(manager.LastForceBody.X, 11.99, 12.01);
        Assert.False(manager.LastAllocationReport.HadSaturation);
    }

    /// <summary>
    /// Exact closed-form analytical Riccati ODE solution for 1D surge from rest:
    /// m * dv/dt = F - d1 * v - d2 * v^2, v(0) = 0, F &gt; 0, d1 &gt;= 0, d2 &gt;= 0.
    /// </summary>
    private static double ExactStraightSurgeVelocityFromRest(
        double forceN,
        double massKg,
        double linearDrag,
        double quadraticDrag,
        double dtSeconds)
    {
        if (quadraticDrag <= 1e-12)
        {
            return linearDrag <= 1e-12
                ? (forceN / massKg) * dtSeconds
                : (forceN / linearDrag) * (1.0 - Math.Exp(-(linearDrag / massKg) * dtSeconds));
        }

        double delta = Math.Sqrt(linearDrag * linearDrag + 4.0 * quadraticDrag * forceN);
        double t = Math.Tanh((delta / (2.0 * massKg)) * dtSeconds);
        return (2.0 * forceN * t) / (delta + linearDrag * t);
    }

    private static (double AchievedFxN, double FirstStepVx, double FinalVx, double FinalPositionX) SimulateStraightSurge(
        VehicleProfile profile,
        double requestedFxN,
        int steps,
        double dtSeconds)
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var physics = VehicleProfilePhysicsResolver.Resolve(profile);
        var limiter = new SafetyLimiter(throttleRatePerSec: 1_000.0, rudderRatePerSec: 1_000.0);
        using var manager = VehicleProfileActuationMapper.CreateActuatorManager(profile, new MockMotorController(), clock);

        var state = VehicleState.Zero;
        double achievedFx = 0.0;
        double firstStepVx = 0.0;

        for (var i = 0; i < steps; i++)
        {
            var limited = limiter.LimitAdvanced(new DecisionCommand(fx: requestedFxN, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0), dtSeconds).Output;
            manager.Apply(limited);
            achievedFx = manager.LastForceBody.X;

            state = physics.IntegrateBodyWrench(state, manager.LastForceBody, manager.LastTorqueBody, dtSeconds);
            if (i == 0)
                firstStepVx = state.LinearVelocity.X;

            clock.StepSeconds(dtSeconds);
        }

        return (achievedFx, firstStepVx, state.LinearVelocity.X, state.Position.X);
    }

    private static async Task<RuntimeTelemetrySummary> RunClosedLoopPipelineAsync(
        VehicleProfile profile,
        double requestedFxN,
        int ticks,
        double dtSeconds)
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc);
        var physics = VehicleProfilePhysicsResolver.Resolve(profile);
        var limiter = new SafetyLimiter(throttleRatePerSec: 1_000.0, rudderRatePerSec: 1_000.0);
        using var manager = VehicleProfileActuationMapper.CreateActuatorManager(profile, new MockMotorController(), clock);

        var controlState = new SimulationControlState(profile.VehicleId, false);
        var truthProvider = new PhysicsTruthProvider($"truth-{profile.ProfileId}");

        var sensorRuntime = VehicleProfileSensorMapper.BuildSensorRuntime(
            profile: profile,
            truthProvider: truthProvider,
            timeSource: clock,
            staleSampleMs: 2_000.0,
            randomSeedBase: 42);

        var policy = StateAuthorityPolicy.Simulation with
        {
            AllowPhysicsTruthAsAuthorityInSimulation = false,
            MaxStateAgeMs = 2_000.0,
            MinConfidence = 0.45,
            RequireFrameMatch = true
        };

        var authority = new StateAuthorityManager(policy);
        var stateStore = new VehicleStateStore(profile.VehicleId, StateAuthorityMode.Simulation);
        var statePipeline = new StateUpdatePipeline(authority, stateStore);
        var fusionHost = new FusionRuntimeHost(
            estimatorRunner: new StateEstimatorRunner(new CapabilityDrivenStateEstimator()),
            statePipeline: statePipeline,
            stateStore: stateStore,
            stateTelemetryBridge: new StateTelemetryBridge(),
            timeSource: clock);

        var publisher = new CapturingTelemetryPublisher();
        var telemetryHost = new RuntimeTelemetryHost(
            snapshotBuilder: new RuntimeOperationSnapshotBuilder("hydronom_test_runtime"),
            telemetryBridge: new TelemetryBridge(),
            publisher: publisher,
            activeProfileId: profile.ProfileId);

        await using var pipeline = new RuntimeTelemetryPipeline(
            sensorRuntime: sensorRuntime,
            fusionHost: fusionHost,
            stateStore: stateStore,
            telemetryHost: telemetryHost,
            vehicleId: profile.VehicleId,
            frameId: SimulationControlSnapshot.FrameId,
            maxSampleAgeMs: 2_000.0,
            maxInterSampleSkewMs: 250.0,
            timeSource: clock);

        var state = VehicleState.Zero with
        {
            Position = profile.IsUnderwater ? new Vec3(0.0, 0.0, -1.0) : Vec3.Zero
        };

        for (var i = 0; i < ticks; i++)
        {
            var limited = limiter.LimitAdvanced(new DecisionCommand(fx: requestedFxN, fy: 0, fz: 0, tx: 0, ty: 0, tz: 0), dtSeconds).Output;
            manager.Apply(limited);
            state = physics.IntegrateBodyWrench(state, manager.LastForceBody, manager.LastTorqueBody, dtSeconds);

            clock.StepSeconds(dtSeconds);
            controlState.CommitSynthetic(state, clock.UtcNow);
            Assert.True(controlState.Current.TryCreatePhysicsTruth(out var truth));
            truthProvider.Publish(truth);

            var tickResult = await pipeline.TickAsync();
            Assert.True(tickResult.Executed);
            Assert.True(tickResult.Published);
        }

        Assert.NotNull(publisher.LastSummary);
        return publisher.LastSummary!.Value;
    }

    private static void PublishControlTruth(
        PhysicsTruthProvider provider,
        string vehicleId,
        VehicleState state,
        DateTime timestampUtc)
    {
        var controlState = new SimulationControlState(vehicleId, false);
        controlState.CommitSynthetic(state, timestampUtc);
        Assert.True(controlState.Current.TryCreatePhysicsTruth(out var truth));
        provider.Publish(truth);
    }

    private static string FindProfilesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Hydronom repository root from test output directory.");
    }

    private sealed class CapturingTelemetryPublisher : IRuntimeTelemetryPublisher
    {
        public RuntimeTelemetrySummary? LastSummary { get; private set; }

        public Task PublishAsync(RuntimeTelemetrySummary summary, CancellationToken cancellationToken = default)
        {
            LastSummary = summary;
            return Task.CompletedTask;
        }
    }
}

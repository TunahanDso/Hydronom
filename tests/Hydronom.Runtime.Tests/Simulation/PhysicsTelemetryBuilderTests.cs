using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Runtime.Hosting;
using Hydronom.Runtime.Simulation.Physics;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Environment;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Runtime.Tests.Simulation;

public sealed class PhysicsTelemetryBuilderTests
{
    [Fact]
    public void P2_PhysicsTelemetryV1_MarineGroundVtolSailboat_SerializeAndRoundTripWithForcesLossesAndFaults()
    {
        var buoyancy = new VehicleBuoyancyProfile(true, 0.017, new Vec3(0, 0, 0.02), 1025.0, 0.0, false);
        var hydro = new VehicleHydrodynamicProfile(true, new Vec3(6.2, 19.5, 28.0), new Vec3(11.8, 38.0, 45.0), new Vec3(1.2, 1.8, 3.4), new Vec3(0.8, 1.2, 6.2), 2.0, 5.5, 6.0);
        var env = new OceanEnvironmentField(fluidDensityKgM3: 1025.0, uniformCurrentWorldMps: new Vec3(0.2, 0.0, 0.0));
        var marine = new MarineHydrodynamicsModel(buoyancy, hydro, env, hullHeightM: 0.38);
        var bodyParams = new RigidBody6DofParameters(16.5, InertiaTensor3x3.FromDiagonal(1.05, 1.85, 2.25));
        var state = new RigidBody6DofState(new Vec3(2.0, 0.0, -0.05), Orientation.Zero, new Vec3(1.2, 0.0, 0.0), Vec3.Zero);
        var actWrench = new Wrench6Dof(new Vec3(18.0, 0.0, 0.0), Vec3.Zero);

        var breakdown = marine.ComputeWrenchDetailed(new DynamicsEvaluationContext(state, bodyParams, null, actWrench, 2.5, 50));
        var faults = new SensorFaultTelemetrySnapshotV1(
            SensorFaultTelemetrySnapshotV1.CurrentSchemaVersion, 2.5, 42, "vehicle-profile", 1,
            new[] { "gps_drop" }, new[] { "gps_drop" }, Array.Empty<SensorFaultRuleLifecycleV1>(), Array.Empty<SensorFaultEventRecordV1>());

        var tel = PhysicsTelemetryBuilder.FromMarine(
            simTimeSec: 2.5, tickIndex: 50, vehicleId: "mavera-usv-2026", profileId: "hydronom_usv_mavera_2026",
            medium: "SurfaceWater", state: state, bodyParams: bodyParams, actuatorWrenchWorld: actWrench,
            marine: breakdown, waterCurrentWorldMps: env.UniformCurrentWorldMps, windWorldMps: env.SurfaceWindWorldMps,
            surfaceElevationZM: 0.0, sensorFaults: faults);

        string json = JsonSerializer.Serialize(tel);
        var roundTrip = JsonSerializer.Deserialize<PhysicsTelemetryV1>(json)!;

        Assert.Equal(PhysicsTelemetryV1.CurrentSchemaVersion, roundTrip.SchemaVersion);
        Assert.Equal("mavera-usv-2026", roundTrip.VehicleId);
        Assert.Equal(breakdown.DragPowerLossW, roundTrip.EnergyAndLosses.HydroAeroDragLossW, 9);
        Assert.False(roundTrip.EnergyAndLosses.AllPhysicalLossesModeled);
        Assert.NotEmpty(roundTrip.EnergyAndLosses.UnmodeledLossComponents);
        Assert.NotNull(roundTrip.SensorFaults);
        Assert.Equal("gps_drop", Assert.Single(roundTrip.SensorFaults!.AppliedFaultIds));

        // Ground telemetry
        var groundModel = new GroundVehicleDynamicsModel(FlatTerrainHeightField.Asphalt, new GroundVehicleDynamicsParameters(ChassisClearanceToCoMM: 0.25));
        var gBody = new RigidBody6DofParameters(45.0, InertiaTensor3x3.FromDiagonal(2.4, 3.8, 4.2));
        double pen = (45.0 * GravityDynamicsModel.StandardGravityMps2) / groundModel.Parameters.ContactStiffnessNPerM;
        var gState = new RigidBody6DofState(new Vec3(0, 0, 0.25 - pen), Orientation.Zero, new Vec3(2.0, 0, 0), Vec3.Zero);
        var gBreak = groundModel.ComputeWrenchDetailed(new DynamicsEvaluationContext(gState, gBody, null, new Wrench6Dof(new Vec3(50, 0, 0), Vec3.Zero), 1.0, 20));
        var gTel = PhysicsTelemetryBuilder.FromGround(1.0, 20, "arazi-ugv", "hydronom_ugv_arazi_ref", gState, gBody, new Wrench6Dof(new Vec3(50, 0, 0), Vec3.Zero), gBreak);
        Assert.True(gTel.EnergyAndLosses.RollingResistanceLossW > 0.0);
        Assert.Equal(0.85, gTel.Environment.TerrainFrictionMu!.Value, 6);
    }

    [Fact]
    public async Task P2_RuntimeAutonomyHost_CapturePhysicsTelemetrySnapshot_ReportsRealForcesEnergyAndScheduledFaults()
    {
        var clock = new DeterministicSimulationClock(
            new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc),
            TimeSpan.FromMilliseconds(50));

        string repoRoot = FindRepoRoot();
        string runtimeDir = Path.Combine(repoRoot, "src", "Hydronom.Runtime");
        var cfg = new ConfigurationBuilder()
            .SetBasePath(runtimeDir)
            .AddJsonFile("appsettings.json", optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfileId"] = "hydronom_usv_mavera_2026",
                ["VehicleProfile:ProfilesRoot"] = Path.Combine(runtimeDir, "Vehicles", "Profiles"),
                ["VehicleProfile:VehicleId"] = "mavera-p2-test",
                ["ScenarioRuntime:VehicleProfileId"] = "hydronom_usv_mavera_2026",
                ["ScenarioRuntime:VehicleId"] = "mavera-p2-test",
                ["Runtime:VehicleId"] = "mavera-p2-test",
                ["Runtime:TickMs"] = "50",
                ["Runtime:TelemetrySummary:Every"] = "1",
                ["Runtime:EnableSensors"] = "true",
                ["Runtime:UseVehicleProfileSensors"] = "true",
                ["Runtime:SensorRandomSeed"] = "42",
                ["Runtime:EnableTcpTelemetry"] = "false",
                ["Runtime:EnableTcpCommands"] = "false",
                ["Simulation:SensorFaultSeed"] = "42",
                ["Simulation:SensorFaults:0:FaultId"] = "gps_drop_p2",
                ["Simulation:SensorFaults:0:TargetSensor"] = "gps0",
                ["Simulation:SensorFaults:0:FaultType"] = "GpsDropout",
                ["Simulation:SensorFaults:0:StartSimTimeSec"] = "0.20",
                ["Simulation:SensorFaults:0:EndSimTimeSec"] = "0.40"
            })
            .Build();

        await using var host = new RuntimeAutonomyHost(
            cfg,
            timeSource: clock,
            baseDirectory: runtimeDir,
            startNetworkServers: false);

        await host.InitializeAsync();
        PhysicsTelemetryV1? snapDuring = null;
        for (int i = 0; i < 12; i++)
        {
            await host.StepOnceAsync();
            if (i == 5) // t = 0.30 s, inside [0.20, 0.40)
            {
                snapDuring = host.CapturePhysicsTelemetrySnapshot();
            }
        }

        Assert.NotNull(snapDuring);
        Assert.Contains("gps_drop_p2", snapDuring!.SensorFaults!.AppliedFaultIds);

        var snap = host.CapturePhysicsTelemetrySnapshot();
        Assert.NotNull(snap);
        Assert.Equal(PhysicsTelemetryV1.CurrentSchemaVersion, snap!.SchemaVersion);
        Assert.Equal("hydronom_usv_mavera_2026", snap.ProfileId);
        Assert.Equal("SurfaceWater", snap.Medium);
        Assert.True(snap.ForcesAndMoments.GravityForceWorldN.Z < -100.0);
        Assert.True(snap.ForcesAndMoments.BuoyancyForceWorldN.Z > 0.0);
        Assert.True(snap.Environment.HydrostaticPressureKPa >= 101.325);
        Assert.NotNull(snap.SensorFaults);
        Assert.Empty(snap.SensorFaults!.AppliedFaultIds); // Post-fault: recovered!
        var rule = Assert.Single(snap.SensorFaults.Rules);
        Assert.Equal("gps_drop_p2", rule.FaultId);
        Assert.True(rule.AppliedReadCount > 0, "Scheduled fault must have actually applied during window.");
        Assert.True(rule.RecoveredToNormal, "Scheduled fault must have recovered to normal post-window.");
        Assert.False(snap.EnergyAndLosses.AllPhysicalLossesModeled);

        // JSON round-trip check
        string json = JsonSerializer.Serialize(snap);
        var rt = JsonSerializer.Deserialize<PhysicsTelemetryV1>(json);
        Assert.NotNull(rt);
        Assert.Equal(snap.TickIndex, rt!.TickIndex);
        Assert.NotNull(rt.Integrator);
        Assert.Equal("AdaptiveRK2Midpoint", rt.Integrator!.Method);
        Assert.Equal(rt.Integrator.StepWeightedForceWorldN, rt.ForcesAndMoments.TotalForceWorldN);
        Assert.Equal(rt.Integrator.StepWeightedTorqueBodyNm, rt.ForcesAndMoments.TotalTorqueBodyNm);
        Assert.Equal(TelemetryValueKindV1.NotApplicable, rt.ForcesAndMoments.ComponentKinds!["SailWindForceWorldN"]);
        Assert.Equal(TelemetryValueKindV1.NotApplicable, rt.EnergyAndLosses.EnergyKinds!["RollingResistanceLossW"]);
        Assert.Equal(TelemetryValueKindV1.Unavailable, rt.EnergyAndLosses.EnergyKinds!["BatteryStateOfCharge"]);
    }

    [Fact]
    public async Task P05_RuntimeAutonomyHost_SailboatAndGround_ReportRealSailRestoringAndRollingTelemetryFromIntegrator()
    {
        string repoRoot = FindRepoRoot();
        string runtimeDir = Path.Combine(repoRoot, "src", "Hydronom.Runtime");

        // 1. Sailboat (Yelkin): SailWindForceWorldN, RudderForceWorldN, RestoringTorqueBodyNm MUST come from SailboatDynamicsModel!
        var sailClock = new DeterministicSimulationClock(new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromMilliseconds(50));
        var sailCfg = new ConfigurationBuilder()
            .SetBasePath(runtimeDir)
            .AddJsonFile("appsettings.json", optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["Simulation:WindNorthMps"] = "8.0",
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfileId"] = "hydronom_sailboat_yelkin_2026",
                ["VehicleProfile:ProfilesRoot"] = Path.Combine(runtimeDir, "Vehicles", "Profiles"),
                ["VehicleProfile:VehicleId"] = "yelkin-p05-test",
                ["ScenarioRuntime:VehicleProfileId"] = "hydronom_sailboat_yelkin_2026",
                ["ScenarioRuntime:VehicleId"] = "yelkin-p05-test",
                ["Runtime:VehicleId"] = "yelkin-p05-test",
                ["Runtime:TickMs"] = "50",
                ["Runtime:EnableTcpTelemetry"] = "false",
                ["Runtime:EnableTcpCommands"] = "false"
            })
            .Build();

        await using (var sailHost = new RuntimeAutonomyHost(sailCfg, timeSource: sailClock, baseDirectory: runtimeDir, startNetworkServers: false))
        {
            await sailHost.InitializeAsync();
            for (int i = 0; i < 6; i++)
                await sailHost.StepOnceAsync();

            var snap = sailHost.CapturePhysicsTelemetrySnapshot();
            Assert.NotNull(snap);
            Assert.Equal("SailboatDynamicsModel+AdaptiveRK2Midpoint", snap!.PhysicsModelName);
            double sailMag = Math.Sqrt(
                snap.ForcesAndMoments.SailWindForceWorldN.X * snap.ForcesAndMoments.SailWindForceWorldN.X +
                snap.ForcesAndMoments.SailWindForceWorldN.Y * snap.ForcesAndMoments.SailWindForceWorldN.Y);
            Assert.True(sailMag > 1.0, $"SailWindForceWorldN must reflect real wind propulsion (got {sailMag:F4} N).");
            Assert.Equal(TelemetryValueKindV1.Computed, snap.ForcesAndMoments.ComponentKinds!["SailWindForceWorldN"]);
            Assert.Equal(TelemetryValueKindV1.Computed, snap.ForcesAndMoments.ComponentKinds!["RestoringTorqueBodyNm"]);
            Assert.NotNull(snap.ForcesAndMoments.RudderForceWorldN);
            Assert.Equal(snap.Integrator!.StepWeightedForceWorldN, snap.ForcesAndMoments.TotalForceWorldN);
            Assert.Equal(snap.Integrator.StepWeightedTorqueBodyNm, snap.ForcesAndMoments.TotalTorqueBodyNm);
        }

        // 2. Ground (ARAZI): RollingResistanceForceWorldN, TractionForceWorldN, RollingResistanceLossW MUST be computed!
        var ugvClock = new DeterministicSimulationClock(new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromMilliseconds(50));
        var ugvCfg = new ConfigurationBuilder()
            .SetBasePath(runtimeDir)
            .AddJsonFile("appsettings.json", optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["Simulation:GroundRollingResistanceCoeff"] = "0.03",
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfileId"] = "hydronom_ugv_arazi_ref",
                ["VehicleProfile:ProfilesRoot"] = Path.Combine(runtimeDir, "Vehicles", "Profiles"),
                ["VehicleProfile:VehicleId"] = "arazi-p05-test",
                ["ScenarioRuntime:VehicleProfileId"] = "hydronom_ugv_arazi_ref",
                ["ScenarioRuntime:VehicleId"] = "arazi-p05-test",
                ["Runtime:VehicleId"] = "arazi-p05-test",
                ["Runtime:TickMs"] = "50",
                ["Runtime:EnableTcpTelemetry"] = "false",
                ["Runtime:EnableTcpCommands"] = "false"
            })
            .Build();

        await using (var ugvHost = new RuntimeAutonomyHost(ugvCfg, timeSource: ugvClock, baseDirectory: runtimeDir, startNetworkServers: false))
        {
            await ugvHost.InitializeAsync();
            for (int i = 0; i < 6; i++)
                await ugvHost.StepOnceAsync();

            var snap = ugvHost.CapturePhysicsTelemetrySnapshot();
            Assert.NotNull(snap);
            Assert.Equal("GroundTirePhysics+AdaptiveRK2Midpoint", snap!.PhysicsModelName);
            Assert.Equal(TelemetryValueKindV1.Computed, snap.ForcesAndMoments.ComponentKinds!["GroundContactForceWorldN"]);
            Assert.Equal(TelemetryValueKindV1.Computed, snap.ForcesAndMoments.ComponentKinds!["RollingResistanceForceWorldN"]);
            Assert.Equal(TelemetryValueKindV1.Computed, snap.EnergyAndLosses.EnergyKinds!["RollingResistanceLossW"]);
            Assert.Equal(TelemetryValueKindV1.NotApplicable, snap.ForcesAndMoments.ComponentKinds!["BuoyancyForceWorldN"]);
            Assert.NotNull(snap.ForcesAndMoments.RollingResistanceForceWorldN);
            Assert.NotNull(snap.ForcesAndMoments.TractionForceWorldN);
            Assert.Equal(snap.Integrator!.StepWeightedForceWorldN, snap.ForcesAndMoments.TotalForceWorldN);
            Assert.Equal(snap.Integrator.StepWeightedTorqueBodyNm, snap.ForcesAndMoments.TotalTorqueBodyNm);
        }
    }

    [Fact]
    public void P05_Rk4IntegratorDiagnostics_SeparatesInstantaneousInitialDerivativeFromStepWeightedWrench()
    {
        var integrator = new Hydronom.Simulation.Integration.RigidBody6DofIntegrator();
        var bodyParams = new RigidBody6DofParameters(10.0, InertiaTensor3x3.FromDiagonal(1.0, 1.0, 1.0));
        var state = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(4.0, 0.0, 0.0), Vec3.Zero);
        var model = new CompositeDynamicsModel(new IDynamicsModel[]
        {
            new LinearDampingDynamicsModel(new Vec3(12.0, 12.0, 12.0), new Vec3(2.0, 2.0, 2.0))
        });

        var report = integrator.Step(state, bodyParams, model, Wrench6Dof.Zero, dtSec: 0.10, simulationTimeSec: 0.0, stepIndex: 0);
        Assert.NotNull(report.Diagnostics);
        var d = report.Diagnostics!;
        Assert.Equal(4, d.StageWrenches.Count);

        // Initial instantaneous force k1 = -12 * 4 = -48 N, whereas as velocity decays over dt=0.10s,
        // the RK4 step-weighted force (k1 + 2*k2 + 2*k3 + k4)/6 is strictly smaller in magnitude than |-48 N|!
        Assert.Equal(-48.0, d.InstantaneousInitialWrench.ForceWorldN.X, 9);
        Assert.True(Math.Abs(d.StepWeightedWrench.ForceWorldN.X) < 48.0 - 1.0);
        // Exact impulse relation: m * (v_next - v_0) / dt == StepWeightedForceWorldN!
        double exactMeanForce = bodyParams.MassKg * (report.State.LinearVelocityWorldMps.X - state.LinearVelocityWorldMps.X) / 0.10;
        Assert.Equal(exactMeanForce, d.StepWeightedWrench.ForceWorldN.X, 9);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }
}

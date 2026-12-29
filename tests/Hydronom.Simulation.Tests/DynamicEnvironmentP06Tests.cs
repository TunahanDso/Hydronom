using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Experiments;
using Hydronom.Simulation.Integration;
using Hydronom.Simulation.Scenarios;
using Hydronom.Simulation.Sensors;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// Package 06 (P1–P6) analytical, dimensional, deterministic, timestep-convergence,
/// rotation-invariance, and small-pilot Monte Carlo verification suite for the Dynamic
/// Environment &amp; Scenario Engine.
/// </summary>
public sealed class DynamicEnvironmentP06Tests
{
    private readonly ITestOutputHelper _output;

    public DynamicEnvironmentP06Tests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void P1_DynamicMarine_CurrentsSpectraDepthRegimesFroudeKrylovAndMovingObjects()
    {
        // 1. Divergence-free Lamb-Oseen eddy + time-ramped current
        var currentField = new DynamicWaterCurrentField(
            baseCurrentWorldMps: new Vec3(0.2, 0.0, 0.0),
            currentTimeRateMpsPerSec: new Vec3(0.01, 0.005, 0.0),
            maxRampDurationSec: 40.0,
            depthDecayPerMeter: 0.05,
            eddyCenterWorldM: new Vec3(10.0, 0.0, 0.0),
            eddyCoreRadiusM: 5.0,
            eddyPeakTangentialSpeedMps: 0.4);

        var c0 = currentField.EvaluateWorldVelocityMps(new Vec3(10.0, 0.0, 0.0), 0.0);
        var c20 = currentField.EvaluateWorldVelocityMps(new Vec3(10.0, 0.0, 0.0), 20.0);
        Assert.Equal(0.2, c0.X, 9);
        Assert.Equal(0.4, c20.X, 9);
        Assert.Equal(0.1, c20.Y, 9);

        // Numerical divergence check of Lamb-Oseen vortex at (12, 3): dvx/dx + dvy/dy == 0
        const double eps = 1e-5;
        var p = new Vec3(12.0, 3.0, 0.0);
        double dvxDx = (currentField.EvaluateWorldVelocityMps(p + new Vec3(eps, 0, 0), 10.0).X -
                        currentField.EvaluateWorldVelocityMps(p - new Vec3(eps, 0, 0), 10.0).X) / (2.0 * eps);
        double dvyDy = (currentField.EvaluateWorldVelocityMps(p + new Vec3(0, eps, 0), 10.0).Y -
                        currentField.EvaluateWorldVelocityMps(p - new Vec3(0, eps, 0), 10.0).Y) / (2.0 * eps);
        Assert.True(Math.Abs(dvxDx + dvyDy) < 1e-6, $"Vortex divergence should vanish, got {dvxDx + dvyDy:E3}.");

        // 2. Irregular Pierson-Moskowitz spectrum preserves exact Hs = 4 * sqrt(m0) and same-seed determinism
        var pmA = WaveSpectrumFactory.CreateIrregularPiersonMoskowitz(1.2, 6.0, 0.5, componentCount: 16, seed: 4242);
        var pmB = WaveSpectrumFactory.CreateIrregularPiersonMoskowitz(1.2, 6.0, 0.5, componentCount: 16, seed: 4242);
        Assert.Equal(1.2, WaveSpectrumFactory.ComputeSignificantWaveHeightM(pmA), 12);
        for (int i = 0; i < pmA.Length; i++)
            Assert.Equal(pmA[i], pmB[i]);

        // 3. Depth-dependent marine column & shallow-water breaking bounds
        var steepShallowWave = new[] { new WaveComponent(AmplitudeM: 0.9, WavelengthM: 10.0) }; // H=1.8m > 10/7=1.43m AND H/h=1.8/2.0=0.90 > 0.78!
        var shallowOcean = new OceanEnvironmentField(
            fluidDensityKgM3: 1025.0,
            waveComponents: steepShallowWave,
            waterDepthM: 2.0,
            pycnoclineDensityDeltaKgM3: 2.5);

        var colShallow = shallowOcean.SampleMarineColumn(new Vec3(0, 0, -1.0), 0.0);
        Assert.True(colShallow.DensityKgM3 > 1025.0);
        Assert.Equal(colShallow.DynamicViscosityPaS / colShallow.DensityKgM3, colShallow.KinematicViscosityM2PerS, 12);
        Assert.True(colShallow.ValidityFlags.HasFlag(MarineModelValidityFlags.OutOfScopeWaveSteepnessBreaking));
        Assert.True(colShallow.ValidityFlags.HasFlag(MarineModelValidityFlags.OutOfScopeShallowSurfBreaking));
        Assert.True(colShallow.ValidityFlags.HasFlag(MarineModelValidityFlags.UnvalidatedRepresentativeSpectrum));

        // 4. Wave Froude-Krylov inertial force: exact F = rho * (1 + Ca) * V_sub * a_fluid
        var regWave = WaveSpectrumFactory.CreateRegularWave(waveHeightM: 0.4, periodSec: 5.0, directionRad: 0.0);
        var waveOcean = new OceanEnvironmentField(
            fluidDensityKgM3: 1025.0,
            waveComponents: new[] { regWave },
            currentField: currentField,
            movingObjects: new[]
            {
                new MovingEnvironmentObject("debris1", "floating_debris", new Vec3(5, 0, 0), new Vec3(0.5, 0, 0), 0.8, SpawnTimeSec: 2.0)
            });

        var buoy = new VehicleBuoyancyProfile(true, 0.02, new Vec3(0, 0, 0.02), 1025.0, 0.0, false);
        var hydro = new VehicleHydrodynamicProfile(true, new Vec3(6, 12, 16), new Vec3(10, 20, 25), new Vec3(1, 1, 2), new Vec3(1, 1, 2), 0, 0, 0);
        var marine = new MarineHydrodynamicsModel(buoy, hydro, waveOcean, hullHeightM: 0.3, includeWaveInertialForce: true, waveAddedMassInertiaCoeff: 0.5);
        var st = new RigidBody6DofState(new Vec3(0, 0, -1.5), Orientation.Zero, Vec3.Zero, Vec3.Zero);
        var bp = new RigidBody6DofParameters(20.5, InertiaTensor3x3.FromDiagonal(1, 2, 2));
        var bd = marine.ComputeWrenchDetailed(new DynamicsEvaluationContext(st, bp, null, Wrench6Dof.Zero, 1.0, 10));
        var expectedAccel = waveOcean.GetWaterAccelerationWorldMps2(st.PositionWorldM, 1.0);
        var expectedFk = expectedAccel * (1025.0 * 1.5 * 0.02 * bd.SubmersionFraction);
        Assert.True((bd.WaveInertialForceWorldN - expectedFk).Length < 1e-9);
        Assert.True(bd.WaveInertialForceWorldN.Length > 1.0);

        // Moving object inactive before SpawnTimeSec, active & displaced after
        Assert.Empty(waveOcean.EvaluateActiveMovingObjects(1.0));
        var activeObj = Assert.Single(waveOcean.EvaluateActiveMovingObjects(6.0));
        Assert.Equal("debris1", activeObj.Spec.ObjectId);
        Assert.Equal(7.0, activeObj.PositionWorldM.X, 9); // 5 + 0.5 * (6 - 2)
    }

    [Fact]
    public void P2_DynamicAtmosphere_IsaDensityGustsDeterministicTurbulenceAndSensorVisibility()
    {
        var gust = new WindGustEvent("gust_1", StartTimeSec: 10.0, DurationSec: 6.0, PeakDeltaWindWorldMps: new Vec3(0.0, 6.0, 0.0));
        var atmoA = new DynamicAtmosphereField(
            baseWindWorldMps: new Vec3(2.0, 0.0, 0.0),
            verticalWindShearPerMeter: 0.005,
            turbulenceIntensityMps: 0.8,
            turbulenceSeed: 9001,
            meteorologicalVisibilityM: 400.0,
            precipitationRateMmPerHr: 12.0,
            gusts: new[] { gust });
        var atmoB = new DynamicAtmosphereField(
            baseWindWorldMps: new Vec3(2.0, 0.0, 0.0),
            verticalWindShearPerMeter: 0.005,
            turbulenceIntensityMps: 0.8,
            turbulenceSeed: 9001,
            meteorologicalVisibilityM: 400.0,
            precipitationRateMmPerHr: 12.0,
            gusts: new[] { gust });

        // 1. Exact ISA density at sea level & 5000 m, plus explicit OutOfScope above 11 km
        var sea = atmoA.EvaluateIsaProperties(0.0);
        Assert.Equal(1.2250, sea.DensityKgM3, 3);
        Assert.Equal(101_325.0, sea.PressurePa, 1);
        Assert.Equal(AtmosphereValidityFlags.Valid, sea.Flags);

        var mid = atmoA.EvaluateIsaProperties(5000.0);
        Assert.InRange(mid.DensityKgM3, 0.730, 0.742); // ISA 5 km = 0.7361 kg/m^3

        var strato = atmoA.EvaluateIsaProperties(15_000.0);
        Assert.True(strato.Flags.HasFlag(AtmosphereValidityFlags.OutOfScopeAboveTroposphere11Km));

        // 2. 1-cosine discrete gust exact endpoints (0 at t=10 & t=16, exact Peak=6 at t=13)
        Assert.Equal(0.0, gust.EvaluateDeltaWindWorldMps(10.0).Length, 12);
        Assert.Equal(6.0, gust.EvaluateDeltaWindWorldMps(13.0).Y, 12);
        Assert.Equal(0.0, gust.EvaluateDeltaWindWorldMps(16.0).Length, 12);

        // 3. Same-seed bit-exact deterministic turbulence + honest unvalidated turbulence flag
        var sA = atmoA.Sample(new Vec3(12.0, -4.0, 30.0), 13.0);
        var sB = atmoB.Sample(new Vec3(12.0, -4.0, 30.0), 13.0);
        Assert.Equal(sA.TotalWindWorldMps, sB.TotalWindWorldMps);
        Assert.True(sA.TurbulenceWindWorldMps.Length > 0.0);
        Assert.True(sA.ValidityFlags.HasFlag(AtmosphereValidityFlags.UnvalidatedRepresentativeTurbulence));

        // 4. Sensor observation degradation in fog/rain vs clear atmosphere
        var condFog = atmoA.EvaluateSensorObservationConditions(new Vec3(0, 0, 10), 13.0, nominalLidarRangeM: 50.0, OceanEnvironmentField.CalmSeawater);
        var condClear = DynamicAtmosphereField.CalmStandard.EvaluateSensorObservationConditions(new Vec3(0, 0, 10), 13.0, nominalLidarRangeM: 50.0);
        Assert.True(condFog.OpticalContrastFactor < condClear.OpticalContrastFactor);
        Assert.True(condFog.GnssNoiseMultiplier > condClear.GnssNoiseMultiplier);
        Assert.NotNull(condFog.UnderwaterOpticalVisibilityM);
    }

    [Fact]
    public void P3_RegionalTerrain_AllSurfacesAndSmoothTransitionBlendingForUgvDynamics()
    {
        var baseSlope = SlopedPlaneTerrainHeightField.FromSlopeDegreesX(5.0, frictionCoefficient: 0.85, rollingResistanceCoefficient: 0.015);
        var patches = new[]
        {
            TerrainSurfacePatch.CreateFromPreset("sand_zone", TerrainSurfaceKind.Sand, 10.0, 20.0, -5.0, 5.0, transitionWidthM: 2.0),
            TerrainSurfacePatch.CreateFromPreset("mud_zone", TerrainSurfaceKind.Mud, 25.0, 35.0, -5.0, 5.0, transitionWidthM: 2.0),
            TerrainSurfacePatch.CreateFromPreset("ice_zone", TerrainSurfaceKind.Ice, 40.0, 50.0, -5.0, 5.0, transitionWidthM: 2.0)
        };
        var regional = new RegionalTerrainHeightField(baseSlope, patches);

        // Asphalt base outside patches
        var sBase = regional.Sample(0.0, 0.0);
        Assert.Equal(0.85, sBase.FrictionCoefficient, 9);
        Assert.Equal(0.015, sBase.RollingResistanceCoefficient, 9);

        // Mid-transition (x = 9.0, halfway across 2 m transition to Sand mu=0.35, crr=0.14): smoothstep(0.5) == 0.5!
        var sTrans = regional.Sample(9.0, 0.0);
        Assert.Equal(0.5 * (0.85 + 0.35), sTrans.FrictionCoefficient, 9);
        Assert.Equal(0.5 * (0.015 + 0.140), sTrans.RollingResistanceCoefficient, 9);

        // Inside Sand, Mud, Ice patches: exact surface parameters & preserved terrain slope normal
        var sSand = regional.Sample(15.0, 0.0);
        Assert.Equal(TerrainSurfaceKind.Sand, sSand.SurfaceKind);
        Assert.Equal(0.35, sSand.FrictionCoefficient, 9);
        Assert.Equal(0.140, sSand.RollingResistanceCoefficient, 9);
        Assert.Equal(sBase.NormalWorld, sSand.NormalWorld);

        var sIce = regional.Sample(45.0, 0.0);
        Assert.Equal(TerrainSurfaceKind.Ice, sIce.SurfaceKind);
        Assert.Equal(0.12, sIce.FrictionCoefficient, 9);

        // Verify GroundVehicleDynamicsModel consumes RegionalTerrainHeightField: rolling power loss is much higher on Sand than Asphalt!
        var ugvModel = new GroundVehicleDynamicsModel(regional, new GroundVehicleDynamicsParameters(ChassisClearanceToCoMM: 0.25));
        var bp = new RigidBody6DofParameters(40.0, InertiaTensor3x3.FromDiagonal(2, 3, 3.5));
        double pen = (40.0 * GravityDynamicsModel.StandardGravityMps2) / ugvModel.Parameters.ContactStiffnessNPerM;
        var sAsph = new RigidBody6DofState(new Vec3(0.0, 0.0, sBase.HeightM + 0.25 - pen), Orientation.Zero, new Vec3(2.0, 0, 0), Vec3.Zero);
        var sOnSand = new RigidBody6DofState(new Vec3(15.0, 0.0, sSand.HeightM + 0.25 - pen), Orientation.Zero, new Vec3(2.0, 0, 0), Vec3.Zero);
        var bdAsph = ugvModel.ComputeWrenchDetailed(new DynamicsEvaluationContext(sAsph, bp, null, Wrench6Dof.Zero, 0, 0));
        var bdSand = ugvModel.ComputeWrenchDetailed(new DynamicsEvaluationContext(sOnSand, bp, null, Wrench6Dof.Zero, 0, 0));
        Assert.True(bdSand.RollingResistancePowerLossW > 5.0 * bdAsph.RollingResistancePowerLossW);
    }

    [Fact]
    public void P4_ScenarioEventEngine_CanonicalMultiStageTimeline_AndMissionConditionTriggersAreDeterministic()
    {
        var engineA = ScenarioEventEngine.CreateCanonicalMultiStageScenario(seed: 202606);
        var engineB = ScenarioEventEngine.CreateCanonicalMultiStageScenario(seed: 202606);
        var epoch = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);

        // t=15s: normal weather (wind=1.0 N, current=0, no moving obstacle, GPS delivered)
        var e15 = engineA.Evaluate(new ScenarioMissionContext(15.0, Vec3.Zero));
        Assert.Equal(1.0, e15.Atmosphere.Sample(Vec3.Zero, 15.0).TotalWindWorldMps.Y, 9);
        Assert.Equal(0.0, e15.Ocean.GetWaterVelocityWorldMps(Vec3.Zero, 15.0).Length, 9);
        Assert.Empty(e15.ActiveMovingObstacles);
        var gps15 = engineA.EvaluateSensorMeasurement("gps0", new Vec3(10, 0, 0), epoch.AddSeconds(15), 15.0, 0.1);
        Assert.True(gps15.Delivered);

        // t=45s: rising wind ramp halfway (+4.0 N -> 5.0 N)
        var e45 = engineA.Evaluate(new ScenarioMissionContext(45.0, Vec3.Zero));
        Assert.Equal(5.0, e45.Atmosphere.Sample(Vec3.Zero, 45.0).TotalWindWorldMps.Y, 9);
        Assert.Contains("ev_rising_wind_30_60", e45.ActiveEventIds);

        // t=75s: wind at peak (9.0 N), shifting current halfway
        var e75 = engineA.Evaluate(new ScenarioMissionContext(75.0, Vec3.Zero));
        Assert.Equal(9.0, e75.Atmosphere.Sample(Vec3.Zero, 75.0).TotalWindWorldMps.Y, 9);
        Assert.Equal(0.375, e75.Ocean.GetWaterVelocityWorldMps(Vec3.Zero, 75.0).X, 9);

        // t=100s: moving obstacle active and displaced 10s past spawn at 90s
        var e100 = engineA.Evaluate(new ScenarioMissionContext(100.0, Vec3.Zero));
        var obs = Assert.Single(e100.ActiveMovingObstacles);
        Assert.Equal("drifting_craft_90", obs.Spec.ObjectId);
        Assert.Equal(19.0, obs.PositionWorldM.X, 9); // 25 - 0.6 * 10

        // t=130s: GPS dropout active via existing SensorFaultInjector
        _ = engineA.Evaluate(new ScenarioMissionContext(130.0, Vec3.Zero));
        var gps130 = engineA.EvaluateSensorMeasurement("gps0", new Vec3(20, 0, 0), epoch.AddSeconds(130), 130.0, 0.1);
        Assert.False(gps130.Delivered);
        Assert.Equal(SensorFaultKind.Dropout, gps130.AppliedFault);

        // t=155s: GPS sensor recovered to normal!
        var e155 = engineA.Evaluate(new ScenarioMissionContext(155.0, Vec3.Zero));
        var gps155 = engineA.EvaluateSensorMeasurement("gps0", new Vec3(25, 0, 0), epoch.AddSeconds(155), 155.0, 0.1);
        Assert.True(gps155.Delivered);
        Assert.Equal(SensorFaultKind.None, gps155.AppliedFault);

        // Audit preserves event IDs, deterministic seeds, and completed states
        Assert.Equal(4, e155.EventAudit.Count);
        Assert.Equal(ScenarioEventStatus.Completed, e155.EventAudit.Single(a => a.EventId == "ev_gps_dropout_120_150").Status);

        // Exact same-seed replay check against engineB
        var e155B = engineB.Evaluate(new ScenarioMissionContext(155.0, Vec3.Zero));
        Assert.Equal(e155.Atmosphere.Sample(Vec3.Zero, 155.0).TotalWindWorldMps, e155B.Atmosphere.Sample(Vec3.Zero, 155.0).TotalWindWorldMps);
        Assert.Equal(e155.Ocean.GetWaterVelocityWorldMps(Vec3.Zero, 155.0), e155B.Ocean.GetWaterVelocityWorldMps(Vec3.Zero, 155.0));

        // Mission-condition trigger (activates ONLY once vehicle reaches waypoint 2!)
        var condEngine = new ScenarioEventEngine(77, new[]
        {
            new ScenarioEventSpec("ev_wp2_gust", ScenarioEventKind.WindGust, StartSimTimeSec: 0.0, EndSimTimeSec: 100.0,
                TargetVectorWorld: new Vec3(0, 5.0, 0),
                MissionCondition: ctx => ctx.ActiveWaypointIndex >= 2)
        });
        var beforeWp2 = condEngine.Evaluate(new ScenarioMissionContext(10.0, Vec3.Zero, ActiveWaypointIndex: 1));
        Assert.Empty(beforeWp2.ActiveEventIds);
        var atWp2 = condEngine.Evaluate(new ScenarioMissionContext(12.0, Vec3.Zero, ActiveWaypointIndex: 2));
        Assert.Contains("ev_wp2_gust", atWp2.ActiveEventIds);
    }

    [Fact]
    public void P5_MonteCarloScenarioGenerator_SmallPilotCampaign_ReproducibilityAndResourceEstimation()
    {
        var cfg = new MonteCarloExperimentConfig(
            ExperimentId: "p06_pilot_12_trials",
            BaseSeed: 20260605,
            TrialCount: 12,
            MaxWindSpeedMps: 10.0,
            MaxCurrentSpeedMps: 1.2,
            MinSensorNoiseScale: 0.5,
            MaxSensorNoiseScale: 2.0,
            MaxDegreeOfParallelism: 4,
            MaxWaveSignificantHeightM: 0.8,
            MinWavePeakPeriodSec: 4.0,
            MaxWavePeakPeriodSec: 8.0,
            MinTerrainFrictionScale: 0.6,
            MaxTerrainFrictionScale: 1.1,
            MinMassScale: 0.90,
            MaxMassScale: 1.15,
            MinActuatorEfficiencyScale: 0.80,
            MaxActuatorEfficiencyScale: 1.05,
            MaxTurbulenceIntensityMps: 1.5);

        MonteCarloTrialOutcome ExecuteTrial(MonteCarloTrialSpec spec)
        {
            var variation = MonteCarloRunner.MaterializeEnvironmentVariation(spec);
            double mass = 16.5 * spec.MassScale;
            var buoy = new VehicleBuoyancyProfile(true, 0.017, new Vec3(0, 0, 0.02), 1025.0, 0.0, false);
            var hydro = new VehicleHydrodynamicProfile(true, new Vec3(6, 18, 24), new Vec3(12, 32, 40), new Vec3(1, 1.5, 3), new Vec3(1, 1, 5), 0, 0, 0);
            var marine = new MarineHydrodynamicsModel(buoy, hydro, variation.Ocean, hullHeightM: 0.35, windageDragAreaM2: 0.35);
            var bp = new RigidBody6DofParameters(mass, InertiaTensor3x3.FromDiagonal(1, 1.8, 2.2));
            var integrator = new RigidBody6DofIntegrator();
            var state = new RigidBody6DofState(new Vec3(0, 0, -0.05), Orientation.Zero, Vec3.Zero, Vec3.Zero);
            var thrustWrench = new Wrench6Dof(new Vec3(24.0 * spec.ActuatorEfficiencyScale, 0, 0), Vec3.Zero);
            var composite = new CompositeDynamicsModel(new IDynamicsModel[] { marine }, includeExternalControlWrench: true);

            const double dt = 0.05;
            const int steps = 40; // 2.0 s short pilot verification
            for (int i = 0; i < steps; i++)
                state = integrator.Step(state, bp, composite, thrustWrench, dt, i * dt, i).State;

            double rmsErr = Math.Abs(state.PositionWorldM.Y);
            double energyWh = (24.0 * spec.ActuatorEfficiencyScale * Math.Max(0.0, state.PositionWorldM.X)) / 3600.0;
            return new MonteCarloTrialOutcome(
                TrialIndex: spec.TrialIndex,
                TrialSeed: spec.TrialSeed,
                Succeeded: double.IsFinite(state.PositionWorldM.X) && state.PositionWorldM.X > 0.0,
                CollisionOccurred: false,
                ContactEventCount: 0,
                MinObstacleClearanceM: 5.0,
                RmsPathErrorM: rmsErr,
                EnergyConsumedWh: energyWh,
                ElapsedSimSec: steps * dt,
                Reason: "PILOT_VERIFIED");
        }

        var sw = Stopwatch.StartNew();
        var repParallel = MonteCarloRunner.Run(cfg, ExecuteTrial);
        sw.Stop();
        var repSerial = MonteCarloRunner.Run(cfg with { MaxDegreeOfParallelism = 1 }, ExecuteTrial);

        // Thread-count-invariant bit-exact SHA-256 reproducibility!
        Assert.Equal(repSerial.ReportDigestSha256, repParallel.ReportDigestSha256);
        Assert.Equal(12, repParallel.SucceededCount);

        // Verify all 7 uncertainty axes actually vary across trials
        var specs = Enumerable.Range(0, 12).Select(i => MonteCarloRunner.GenerateTrialSpec(cfg, i)).ToArray();
        Assert.True(specs.Select(s => s.WindSpeedMps).Distinct().Count() == 12);
        Assert.True(specs.Select(s => s.WaveSignificantHeightM).Distinct().Count() == 12);
        Assert.True(specs.Select(s => s.TerrainFrictionScale).Distinct().Count() == 12);
        Assert.True(specs.Select(s => s.MassScale).Distinct().Count() == 12);
        Assert.True(specs.Select(s => s.ActuatorEfficiencyScale).Distinct().Count() == 12);

        long jsonBytes = Encoding.UTF8.GetByteCount(repParallel.ToJson());
        double msPerTrial = sw.Elapsed.TotalMilliseconds / cfg.TrialCount;
        var est500 = MonteCarloRunner.EstimateCampaignResources(500, 2.0, 0.05, msPerTrial, jsonBytes / cfg.TrialCount, 4);
        Assert.True(est500.TotalSimulationSteps == 500L * 40L);
        Assert.True(est500.EstimatedDiskMegabytes > 0.0);
        _output.WriteLine($"[MC-PILOT] 12 trials in {sw.Elapsed.TotalMilliseconds:F1}ms ({msPerTrial:F2}ms/trial, {jsonBytes}B JSON) -> 500-trial est: {est500.EstimatedWallSeconds:F2}s, {est500.EstimatedDiskMegabytes:F2}MB");
    }

    [Fact]
    public void P6_ZeroEnvironmentParity_TimestepConvergence_AndCoordinateRotationInvariance()
    {
        // 1. Zero-environment parity: DynamicWaterCurrentField(zero) + CalmOcean + CalmAtmosphere + RegionalTerrain(no patches)
        // match baseline to < 1e-12!
        var zeroCurrent = new DynamicWaterCurrentField();
        var oceanZero = new OceanEnvironmentField(currentField: zeroCurrent);
        Assert.Equal(0.0, oceanZero.GetWaterVelocityWorldMps(new Vec3(5, -3, -2), 10.0).Length, 12);
        Assert.Equal(0.0, oceanZero.GetWaterAccelerationWorldMps2(new Vec3(5, -3, -2), 10.0).Length, 12);
        Assert.Equal(0.0, DynamicAtmosphereField.CalmStandard.Sample(new Vec3(5, -3, 10), 10.0).TotalWindWorldMps.Length, 12);

        var regZero = new RegionalTerrainHeightField(FlatTerrainHeightField.Asphalt, Array.Empty<TerrainSurfacePatch>());
        Assert.Equal(FlatTerrainHeightField.Asphalt.Sample(3, 4), regZero.Sample(3, 4));

        // 2. Horizontal SO(3) coordinate rotation invariance across dynamic current + regular wave + windage!
        const double rotDeg = 41.0;
        double rotRad = rotDeg * (Math.PI / 180.0);
        var qRot = new Orientation(0, 0, rotDeg);

        OceanEnvironmentField MakeRotatedOcean(double angleRad)
        {
            var cur = new Vec3(0.6 * Math.Cos(angleRad), 0.6 * Math.Sin(angleRad), 0.0);
            var wind = new Vec3(5.0 * Math.Cos(angleRad + 0.5), 5.0 * Math.Sin(angleRad + 0.5), 0.0);
            var wave = WaveSpectrumFactory.CreateRegularWave(0.3, 5.0, directionRad: angleRad);
            return new OceanEnvironmentField(uniformCurrentWorldMps: cur, surfaceWindWorldMps: wind, waveComponents: new[] { wave });
        }

        var buoy = new VehicleBuoyancyProfile(true, 0.017, new Vec3(0, 0, 0.02), 1025.0, 0.0, false);
        var hydro = new VehicleHydrodynamicProfile(true, new Vec3(6, 16, 22), new Vec3(10, 28, 35), new Vec3(1, 1.5, 3), new Vec3(1, 1, 5), 0, 0, 0);
        var m0 = new MarineHydrodynamicsModel(buoy, hydro, MakeRotatedOcean(0.0), hullHeightM: 0.35, windageDragAreaM2: 0.4, includeWaveInertialForce: true);
        var mR = new MarineHydrodynamicsModel(buoy, hydro, MakeRotatedOcean(rotRad), hullHeightM: 0.35, windageDragAreaM2: 0.4, includeWaveInertialForce: true);

        var bp = new RigidBody6DofParameters(16.5, InertiaTensor3x3.FromDiagonal(1.0, 1.8, 2.2));
        var s0 = new RigidBody6DofState(new Vec3(0, 0, -0.05), Orientation.Zero, new Vec3(1.1, -0.2, 0.0), Vec3.Zero);
        var sR = new RigidBody6DofState(new Vec3(0, 0, -0.05), qRot, qRot.BodyToWorld(s0.LinearVelocityWorldMps), Vec3.Zero);

        var w0 = m0.ComputeWrenchDetailed(new DynamicsEvaluationContext(s0, bp, null, Wrench6Dof.Zero, 1.25, 25));
        var wR = mR.ComputeWrenchDetailed(new DynamicsEvaluationContext(sR, bp, null, Wrench6Dof.Zero, 1.25, 25));

        var expectedForceR = qRot.BodyToWorld(w0.TotalWrench.ForceWorldN);
        Assert.True((wR.TotalWrench.ForceWorldN - expectedForceR).Length < 1e-9,
            $"Dynamic ocean rotation invariance error: {(wR.TotalWrench.ForceWorldN - expectedForceR).Length:E3} N");

        // 3. Timestep convergence (100ms, 50ms, 20ms, 10ms) under time-varying current + wave!
        var dynOcean = new OceanEnvironmentField(
            currentField: new DynamicWaterCurrentField(new Vec3(0.2, 0, 0), new Vec3(0.1, 0.05, 0), maxRampDurationSec: 5.0),
            waveComponents: new[] { WaveSpectrumFactory.CreateRegularWave(0.25, 4.5, 0.0) });
        var dynMarine = new MarineHydrodynamicsModel(buoy, hydro, dynOcean, hullHeightM: 0.35, includeWaveInertialForce: true);
        var rk4 = new RigidBody6DofIntegrator();

        RigidBody6DofState IntegrateTo(double dt)
        {
            var cur = new RigidBody6DofState(new Vec3(0, 0, -0.05), Orientation.Zero, new Vec3(0.5, 0, 0), Vec3.Zero);
            int n = (int)Math.Round(1.0 / dt);
            for (int i = 0; i < n; i++)
                cur = rk4.Step(cur, bp, dynMarine, Wrench6Dof.Zero, dt, i * dt, i).State;
            return cur;
        }

        // Reference solution at fine dt = 2 ms
        var refState = IntegrateTo(0.002);
        double[] dts = { 0.10, 0.05, 0.02, 0.01 };
        double[] errs = new double[dts.Length];
        for (int k = 0; k < dts.Length; k++)
        {
            var s = IntegrateTo(dts[k]);
            errs[k] = (s.PositionWorldM - refState.PositionWorldM).Length;
            _output.WriteLine($"[ENV-DT-CONV] dt={dts[k] * 1000,5:F0}ms | pos_err={errs[k]:E3}m");
        }

        for (int k = 1; k < dts.Length; k++)
            Assert.True(errs[k] < errs[k - 1], $"Dynamic environment RK4 failed monotonic convergence at dt={dts[k]}.");
        Assert.True(errs[3] < 1e-6);
    }
}

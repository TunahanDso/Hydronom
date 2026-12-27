using System;
using System.IO;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Integration;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class MarineHydrodynamicsTests
{
    [Fact]
    public void NeutrallyBuoyantUuv_AtSubmergedDepth_DoesNotDrift()
    {
        const double massKg = 25.0;
        const double rho = 1025.0;
        double neutralVolumeM3 = massKg / rho;

        var buoyancy = new VehicleBuoyancyProfile(
            Enabled: true,
            DisplacedVolumeM3: neutralVolumeM3,
            CenterOfBuoyancyM: new Vec3(0.0, 0.0, 0.05),
            FluidDensityKgM3: rho,
            NeutralBuoyancyErrorKg: 0.0,
            IsApproximatelyNeutrallyBuoyant: true);

        var hydro = new VehicleHydrodynamicProfile(
            Enabled: true,
            LinearDrag: new Vec3(10.0, 20.0, 25.0),
            QuadraticDrag: new Vec3(15.0, 30.0, 40.0),
            AngularLinearDrag: new Vec3(2.0, 2.0, 3.0),
            AngularQuadraticDrag: new Vec3(1.0, 1.0, 1.5),
            AddedMassSurgeKg: 4.0,
            AddedMassSwayKg: 8.0,
            AddedMassHeaveKg: 10.0);

        var env = new OceanEnvironmentField(fluidDensityKgM3: rho);
        var model = new CompositeDynamicsModel(new IDynamicsModel[]
        {
            new MarineHydrodynamicsModel(buoyancy, hydro, env, hullHeightM: 0.4, includeGravity: true)
        });

        var parameters = new RigidBody6DofParameters(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(1.5, 2.0, 2.5),
            AddedMassBodyKg: new Vec3(4.0, 8.0, 10.0));

        var initial = RigidBody6DofState.Zero with { PositionWorldM = new Vec3(0.0, 0.0, -5.0) };
        var engine = new SimulationEngine(
            parameters,
            dynamicsModel: model,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)),
            initialState: initial);

        var snap = engine.StepMultiple(1000); // 10 seconds submerged
        Assert.True(Math.Abs(snap.Report.State.PositionWorldM.Z - (-5.0)) < 1e-12,
            $"Neutrally buoyant UUV drifted to Z={snap.Report.State.PositionWorldM.Z:R}");
        Assert.True(snap.Report.State.LinearVelocityWorldMps.Length < 1e-12);
    }

    [Fact]
    public void PositivelyBuoyantUuv_ConvergesToAnalyticalTerminalAscentVelocity()
    {
        // Net upward buoyancy force F_net = (rho * V - m) * g
        // At terminal velocity v_t > 0: D_L * v_t + D_Q * v_t^2 = F_net
        // => v_t = (-D_L + sqrt(D_L^2 + 4 * D_Q * F_net)) / (2 * D_Q)
        const double massKg = 20.0;
        const double rho = 1025.0;
        const double extraBuoyantMassKg = 2.0; // +2 kg net buoyancy
        double volumeM3 = (massKg + extraBuoyantMassKg) / rho;
        const double dlZ = 8.0;
        const double dqZ = 30.0;

        var buoyancy = new VehicleBuoyancyProfile(
            Enabled: true,
            DisplacedVolumeM3: volumeM3,
            CenterOfBuoyancyM: new Vec3(0.0, 0.0, 0.04),
            FluidDensityKgM3: rho,
            NeutralBuoyancyErrorKg: extraBuoyantMassKg,
            IsApproximatelyNeutrallyBuoyant: false);

        var hydro = new VehicleHydrodynamicProfile(
            Enabled: true,
            LinearDrag: new Vec3(5.0, 10.0, dlZ),
            QuadraticDrag: new Vec3(10.0, 20.0, dqZ),
            AngularLinearDrag: new Vec3(1.0, 1.0, 1.0),
            AngularQuadraticDrag: Vec3.Zero,
            AddedMassSurgeKg: 2.0,
            AddedMassSwayKg: 4.0,
            AddedMassHeaveKg: 6.0);

        var env = new OceanEnvironmentField(fluidDensityKgM3: rho);
        var model = new CompositeDynamicsModel(new IDynamicsModel[]
        {
            new MarineHydrodynamicsModel(buoyancy, hydro, env, hullHeightM: 0.4, includeGravity: true)
        });

        var parameters = new RigidBody6DofParameters(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(1.0, 1.5, 2.0),
            AddedMassBodyKg: new Vec3(2.0, 4.0, 6.0));

        // Start deep (-40 m) so it stays fully submerged while reaching terminal ascent velocity
        var initial = RigidBody6DofState.Zero with { PositionWorldM = new Vec3(0.0, 0.0, -40.0) };
        var engine = new SimulationEngine(
            parameters,
            dynamicsModel: model,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)),
            initialState: initial);

        var snap = engine.StepMultiple(1200); // 12 seconds of submerged ascent

        double fNet = extraBuoyantMassKg * env.GravityMps2;
        double expectedTerminalVz = (-dlZ + Math.Sqrt(dlZ * dlZ + 4.0 * dqZ * fNet)) / (2.0 * dqZ);
        double actualVz = snap.Report.State.LinearVelocityWorldMps.Z;
        double relErr = Math.Abs(actualVz - expectedTerminalVz) / expectedTerminalVz;

        Assert.True(snap.Report.State.PositionWorldM.Z < -1.0, "Vehicle must remain fully submerged for terminal-speed comparison.");
        Assert.True(relErr < 0.005, $"Terminal ascent velocity {actualVz:F5} differed from analytical {expectedTerminalVz:F5} (relErr={relErr:P3}).");
    }

    [Fact]
    public void UniformWaterCurrent_FreeDriftingVehicle_MatchesAnalyticalDriftUnder2Percent()
    {
        const double massKg = 20.0;
        const double rho = 1025.0;
        var currentMps = new Vec3(1.2, -0.5, 0.0);

        var buoyancy = new VehicleBuoyancyProfile(
            Enabled: true,
            DisplacedVolumeM3: massKg / rho,
            CenterOfBuoyancyM: new Vec3(0.0, 0.0, 0.05),
            FluidDensityKgM3: rho,
            NeutralBuoyancyErrorKg: 0.0,
            IsApproximatelyNeutrallyBuoyant: true);

        var hydro = new VehicleHydrodynamicProfile(
            Enabled: true,
            LinearDrag: new Vec3(25.0, 35.0, 30.0),
            QuadraticDrag: new Vec3(20.0, 30.0, 25.0),
            AngularLinearDrag: new Vec3(3.0, 3.0, 3.0),
            AngularQuadraticDrag: Vec3.Zero,
            AddedMassSurgeKg: 3.0,
            AddedMassSwayKg: 5.0,
            AddedMassHeaveKg: 6.0);

        var env = new OceanEnvironmentField(
            fluidDensityKgM3: rho,
            uniformCurrentWorldMps: currentMps);

        var model = new CompositeDynamicsModel(new IDynamicsModel[]
        {
            new MarineHydrodynamicsModel(buoyancy, hydro, env, hullHeightM: 0.4, includeGravity: true)
        });

        var parameters = new RigidBody6DofParameters(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(1.5, 2.0, 2.5),
            AddedMassBodyKg: new Vec3(3.0, 5.0, 6.0));

        var initial = RigidBody6DofState.Zero with { PositionWorldM = new Vec3(0.0, 0.0, -4.0) };
        var engine = new SimulationEngine(
            parameters,
            dynamicsModel: model,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)),
            initialState: initial);

        var snap = engine.StepMultiple(1500); // 15 seconds in steady current

        double velocityRelErr = (snap.Report.State.LinearVelocityWorldMps - currentMps).Length / currentMps.Length;
        Assert.True(velocityRelErr < 0.02, $"Drift velocity {snap.Report.State.LinearVelocityWorldMps} vs current {currentMps}: relErr={velocityRelErr:P3}");
    }

    [Fact]
    public void CobAboveCom_HydrostaticRestoringMoment_StabilizesInitialRollAndPitchTilt()
    {
        const double massKg = 25.0;
        const double rho = 1025.0;

        var buoyancy = new VehicleBuoyancyProfile(
            Enabled: true,
            DisplacedVolumeM3: massKg / rho,
            CenterOfBuoyancyM: new Vec3(0.0, 0.0, 0.12), // 12 cm metacentric height above CoM
            FluidDensityKgM3: rho,
            NeutralBuoyancyErrorKg: 0.0,
            IsApproximatelyNeutrallyBuoyant: true);

        var hydro = new VehicleHydrodynamicProfile(
            Enabled: true,
            LinearDrag: new Vec3(15.0, 25.0, 25.0),
            QuadraticDrag: new Vec3(10.0, 15.0, 15.0),
            AngularLinearDrag: new Vec3(4.5, 5.0, 3.0),
            AngularQuadraticDrag: new Vec3(2.0, 2.0, 1.5),
            AddedMassSurgeKg: 0.0,
            AddedMassSwayKg: 0.0,
            AddedMassHeaveKg: 0.0);

        var env = new OceanEnvironmentField(fluidDensityKgM3: rho);
        var model = new CompositeDynamicsModel(new IDynamicsModel[]
        {
            new MarineHydrodynamicsModel(buoyancy, hydro, env, hullHeightM: 0.4, includeGravity: true)
        });

        var parameters = new RigidBody6DofParameters(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(1.8, 2.2, 2.8));

        var initial = new RigidBody6DofState(
            PositionWorldM: new Vec3(0.0, 0.0, -4.0),
            Orientation: new Orientation(rollDeg: 25.0, pitchDeg: -18.0, yawDeg: 0.0),
            LinearVelocityWorldMps: Vec3.Zero,
            AngularVelocityBodyRadPerSec: Vec3.Zero);

        var engine = new SimulationEngine(
            parameters,
            dynamicsModel: model,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)),
            initialState: initial);

        var snap = engine.StepMultiple(1500); // 15 seconds passive hydrostatic self-righting
        Assert.True(Math.Abs(snap.Report.State.Orientation.RollDeg) < 1.0,
            $"Expected roll to right within 1 deg, got {snap.Report.State.Orientation.RollDeg:F2} deg.");
        Assert.True(Math.Abs(snap.Report.State.Orientation.PitchDeg) < 1.0,
            $"Expected pitch to right within 1 deg, got {snap.Report.State.Orientation.PitchDeg:F2} deg.");
    }

    [Fact]
    public void AddedMass_ReducesInitialSurgeAccelerationByExactAnalyticalRatio()
    {
        const double massKg = 30.0;
        const double addedSurgeKg = 15.0;
        const double forceX = 90.0;

        var paramsWithAddedMass = new RigidBody6DofParameters(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(2.0, 3.0, 4.0),
            AddedMassBodyKg: new Vec3(addedSurgeKg, 0.0, 0.0));

        var engine = new SimulationEngine(
            paramsWithAddedMass,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)));

        var snap = engine.StepMultiple(100, (_, _) => new Wrench6Dof(new Vec3(forceX, 0.0, 0.0), Vec3.Zero)); // 1.0 s
        double expectedAccel = forceX / (massKg + addedSurgeKg); // 90 / 45 = 2.0 m/s^2
        double expectedVx = expectedAccel * 1.0;

        double relErr = Math.Abs(snap.Report.State.LinearVelocityWorldMps.X - expectedVx) / expectedVx;
        Assert.True(relErr < 1e-9, $"Added-mass surge velocity error {relErr:E3}.");
    }

    [Fact]
    public void SurfaceVesselWithWavesAndWind_ProducesBoundedDeterministicMotion()
    {
        var profilesDir = FindProfilesDirectory();
        var profile = new VehicleProfileJsonLoader().LoadProfile(Path.Combine(profilesDir, "hydronom_surface_mk1"));
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);

        var env = new OceanEnvironmentField(
            waterSurfaceZ: 0.0,
            fluidDensityKgM3: 1025.0,
            uniformCurrentWorldMps: new Vec3(0.25, 0.0, 0.0),
            surfaceWindWorldMps: new Vec3(6.0, 2.0, 0.0),
            waveComponents: new[]
            {
                new WaveComponent(AmplitudeM: 0.15, WavelengthM: 12.0, DirectionRad: 0.0, PhaseRad: 0.0),
                new WaveComponent(AmplitudeM: 0.08, WavelengthM: 7.5, DirectionRad: 0.4, PhaseRad: 1.1)
            });

        var marineModel = MarineHydrodynamicsModel.FromDigitalTwin(
            twin,
            environment: env,
            hullHeightM: profile.Physical.HeightM,
            useEnvironmentDensity: true,
            windageDragAreaM2: 0.35,
            windCenterOfEffortOffsetZM: 0.25);

        var dynamics = new CompositeDynamicsModel(new IDynamicsModel[] { marineModel });

        var engineA = SimulationEngine.FromDigitalTwin(
            twin,
            dynamicsModel: dynamics,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)),
            includeAddedMass: true);

        var engineB = SimulationEngine.FromDigitalTwin(
            twin,
            dynamicsModel: dynamics,
            clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)),
            includeAddedMass: true);

        var snapA = engineA.StepMultiple(500);
        var snapB = engineB.StepMultiple(500);

        Assert.True(snapA.Report.State.IsFinite);
        Assert.True(snapA.Report.State.PositionWorldM.X > 0.5, "Wind + current should produce positive downwind/downcurrent drift.");
        Assert.Equal(snapA.Report.State.PositionWorldM, snapB.Report.State.PositionWorldM);
        Assert.Equal(snapA.Report.State.Orientation, snapB.Report.State.Orientation);
    }

    [Fact]
    public void OceanEnvironmentAndHydrodynamics_RejectInvalidInputs()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OceanEnvironmentField(fluidDensityKgM3: 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OceanEnvironmentField(fluidDensityKgM3: -1025.0));
        Assert.Throws<ArgumentException>(() => new OceanEnvironmentField(uniformCurrentWorldMps: new Vec3(double.NaN, 0, 0)));
        Assert.Throws<ArgumentException>(() => new OceanEnvironmentField(surfaceWindWorldMps: new Vec3(0, double.PositiveInfinity, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WaveComponent(AmplitudeM: -0.1, WavelengthM: 10.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new WaveComponent(AmplitudeM: 0.1, WavelengthM: 0.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MarineHydrodynamicsModel(VehicleBuoyancyProfile.Disabled, VehicleHydrodynamicProfile.Disabled, hullHeightM: -1.0));
    }

    private static string FindProfilesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/Hydronom.Runtime/Vehicles/Profiles.");
    }
}

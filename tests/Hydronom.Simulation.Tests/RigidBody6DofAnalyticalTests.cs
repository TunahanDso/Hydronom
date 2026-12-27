using System;
using System.IO;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Hydronom.Simulation.Integration;
using Xunit;

namespace Hydronom.Simulation.Tests;

public sealed class RigidBody6DofAnalyticalTests
{
    [Theory]
    [InlineData(IntegrationMethod.RungeKutta4, 1e-10)]
    [InlineData(IntegrationMethod.SemiImplicitEuler, 5e-3)]
    public void ConstantForce_MatchesAnalyticalKinematics(IntegrationMethod method, double maxRelativeError)
    {
        // F = (25, -10, 5) N, m = 12.5 kg => a = (2.0, -0.8, 0.4) m/s^2
        const double massKg = 12.5;
        var forceN = new Vec3(25.0, -10.0, 5.0);
        var accel = forceN / massKg;

        var parameters = new RigidBody6DofParameters(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(2.0, 3.0, 4.0));

        var clock = new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10));
        var engine = new SimulationEngine(parameters, clock: clock, method: method);

        const int steps = 500; // T = 5.0 s
        var snapshot = engine.StepMultiple(steps, (_, _) => new Wrench6Dof(forceN, Vec3.Zero));

        double t = 5.0;
        var expectedPos = 0.5 * accel * (t * t);
        var expectedVel = accel * t;

        double posRelErr = (snapshot.Report.State.PositionWorldM - expectedPos).Length / expectedPos.Length;
        double velRelErr = (snapshot.Report.State.LinearVelocityWorldMps - expectedVel).Length / expectedVel.Length;

        Assert.True(posRelErr < maxRelativeError, $"Position relative error {posRelErr:E3} exceeded {maxRelativeError:E3} for {method}.");
        Assert.True(velRelErr < maxRelativeError, $"Velocity relative error {velRelErr:E3} exceeded {maxRelativeError:E3} for {method}.");
        Assert.Equal(steps, snapshot.StepIndex);
        Assert.Equal(t, snapshot.ElapsedSeconds, precision: 9);
    }

    [Fact]
    public void LinearViscousDamping_Rk4MatchesAnalyticalExponentialDecayUnder1e4()
    {
        // m * dv/dt = -c * v => v(t) = v0 * exp(-(c/m) * t), x(t) = (m*v0/c) * (1 - exp(-(c/m) * t))
        const double massKg = 20.0;
        const double dampingX = 8.0;
        const double dampingY = 12.0;
        const double v0x = 4.0;
        const double v0y = -2.5;

        var parameters = new RigidBody6DofParameters(
            MassKg: massKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(3.0, 4.0, 5.0));

        var damping = new LinearDampingDynamicsModel(new Vec3(dampingX, dampingY, 5.0));
        var initial = RigidBody6DofState.Zero with
        {
            LinearVelocityWorldMps = new Vec3(v0x, v0y, 0.0)
        };

        var clock = new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10));
        var engine = new SimulationEngine(
            parameters,
            dynamicsModel: damping,
            clock: clock,
            initialState: initial,
            method: IntegrationMethod.RungeKutta4);

        const int steps = 400; // T = 4.0 s
        var snapshot = engine.StepMultiple(steps);
        double t = 4.0;

        double expectedVx = v0x * Math.Exp(-(dampingX / massKg) * t);
        double expectedVy = v0y * Math.Exp(-(dampingY / massKg) * t);
        double expectedX = (massKg * v0x / dampingX) * (1.0 - Math.Exp(-(dampingX / massKg) * t));
        double expectedY = (massKg * v0y / dampingY) * (1.0 - Math.Exp(-(dampingY / massKg) * t));

        double relVx = Math.Abs(snapshot.Report.State.LinearVelocityWorldMps.X - expectedVx) / Math.Abs(expectedVx);
        double relVy = Math.Abs(snapshot.Report.State.LinearVelocityWorldMps.Y - expectedVy) / Math.Abs(expectedVy);
        double relX = Math.Abs(snapshot.Report.State.PositionWorldM.X - expectedX) / Math.Abs(expectedX);
        double relY = Math.Abs(snapshot.Report.State.PositionWorldM.Y - expectedY) / Math.Abs(expectedY);

        Assert.True(relVx < 1e-4, $"Vx relative error {relVx:E3} >= 1e-4");
        Assert.True(relVy < 1e-4, $"Vy relative error {relVy:E3} >= 1e-4");
        Assert.True(relX < 1e-4, $"X relative error {relX:E3} >= 1e-4");
        Assert.True(relY < 1e-4, $"Y relative error {relY:E3} >= 1e-4");
    }

    [Fact]
    public void TorqueFreeAsymmetric3x3Rotation_ConservesEnergyAndWorldAngularMomentum()
    {
        // Full asymmetric 3x3 inertia tensor with non-zero off-diagonal products of inertia.
        // Under zero external torque, Euler's equation produces gyroscopic precession (omega_b changes)
        // while both rotational kinetic energy T = 0.5 * w^T I w and world angular momentum L_w = R(q) I w
        // are invariants of motion.
        var inertia = new InertiaTensor3x3(
            Ixx: 1.8,
            Iyy: 3.4,
            Izz: 5.1,
            Ixy: 0.25,
            Ixz: -0.15,
            Iyz: 0.20);

        var parameters = new RigidBody6DofParameters(MassKg: 15.0, InertiaBody: inertia);

        var initial = new RigidBody6DofState(
            PositionWorldM: Vec3.Zero,
            Orientation: new Orientation(12.0, -7.0, 25.0),
            LinearVelocityWorldMps: Vec3.Zero,
            AngularVelocityBodyRadPerSec: new Vec3(0.9, 1.4, -0.6));

        double initialEnergy = initial.RotationalKineticEnergyJ(inertia);
        var initialLWorld = initial.AngularMomentumWorldNms(inertia);

        var clock = new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5));
        var engine = new SimulationEngine(
            parameters,
            clock: clock,
            initialState: initial,
            method: IntegrationMethod.RungeKutta4);

        const int steps = 2000; // 10 seconds of coupled 3D precession
        var snapshot = engine.StepMultiple(steps);

        // Confirm genuine gyroscopic coupling occurred (body angular velocity evolved significantly).
        double omegaDelta = (snapshot.Report.State.AngularVelocityBodyRadPerSec - initial.AngularVelocityBodyRadPerSec).Length;
        Assert.True(omegaDelta > 0.2, $"Expected significant gyroscopic precession, got delta={omegaDelta:F4}.");

        // Energy conservation (< 1e-4 relative error; RK4 achieves ~1e-9).
        double energyRelErr = Math.Abs(snapshot.Report.RotationalKineticEnergyJ - initialEnergy) / initialEnergy;
        Assert.True(energyRelErr < 1e-4, $"Rotational energy drift {energyRelErr:E3} >= 1e-4.");

        // World-frame angular momentum vector conservation (< 1e-4 relative error).
        double momentumRelErr = (snapshot.Report.AngularMomentumWorldNms - initialLWorld).Length / initialLWorld.Length;
        Assert.True(momentumRelErr < 1e-4, $"World angular momentum drift {momentumRelErr:E3} >= 1e-4.");

        // Quaternion remains strictly unit norm.
        var q = snapshot.Report.State.Orientation;
        double qNorm = Math.Sqrt(q.Qw * q.Qw + q.Qx * q.Qx + q.Qy * q.Qy + q.Qz * q.Qz);
        Assert.True(Math.Abs(qNorm - 1.0) < 1e-12, $"Quaternion norm drifted to {qNorm:R}.");
    }

    [Fact]
    public void AnisotropicAddedMass_ForceFreeCoupledMotion_ConservesTotalKineticEnergy()
    {
        var parameters = new RigidBody6DofParameters(
            MassKg: 10.0,
            InertiaBody: InertiaTensor3x3.FromDiagonal(2.0, 3.0, 4.0),
            AddedMassBodyKg: new Vec3(2.0, 6.0, 8.0));

        var initial = new RigidBody6DofState(
            PositionWorldM: Vec3.Zero,
            Orientation: Orientation.Zero,
            LinearVelocityWorldMps: new Vec3(1.5, 0.8, -0.4),
            AngularVelocityBodyRadPerSec: new Vec3(0.2, -0.3, 0.5));

        double initialTotalEnergy = initial.TotalKineticEnergyJ(parameters);
        var clock = new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(5));
        var engine = new SimulationEngine(parameters, clock: clock, initialState: initial, method: IntegrationMethod.RungeKutta4);

        var snapshot = engine.StepMultiple(1000);
        double relEnergyErr = Math.Abs(snapshot.Report.TotalKineticEnergyJ - initialTotalEnergy) / initialTotalEnergy;
        Assert.True(relEnergyErr < 1e-4, $"Added-mass coupled total kinetic energy drifted by {relEnergyErr:E3}.");
    }

    [Theory]
    [InlineData(IntegrationMethod.RungeKutta4)]
    [InlineData(IntegrationMethod.SemiImplicitEuler)]
    public void TenThousandSteps_RemainsNumericallyStableAndBitIdenticalOnReplay(IntegrationMethod method)
    {
        var parameters = new RigidBody6DofParameters(
            MassKg: 35.0,
            InertiaBody: new InertiaTensor3x3(4.2, 6.8, 8.5, 0.1, -0.05, 0.12));

        var dynamics = new CompositeDynamicsModel(new IDynamicsModel[]
        {
            new LinearDampingDynamicsModel(new Vec3(12.0, 24.0, 30.0), new Vec3(2.0, 3.0, 4.0)),
            new GravityDynamicsModel()
        });

        static Wrench6Dof DeterministicControl(long step, RigidBody6DofState _)
        {
            double phase = step * 0.01;
            return new Wrench6Dof(
                ForceWorldN: new Vec3(
                    45.0 * Math.Cos(phase),
                    20.0 * Math.Sin(0.5 * phase),
                    35.0 * GravityDynamicsModel.StandardGravityMps2 + 5.0 * Math.Sin(0.2 * phase)),
                TorqueBodyNm: new Vec3(
                    0.8 * Math.Sin(0.3 * phase),
                    -0.6 * Math.Cos(0.25 * phase),
                    2.5 * Math.Sin(0.15 * phase)));
        }

        var epoch = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var dt = TimeSpan.FromMilliseconds(10);

        var engineA = new SimulationEngine(parameters, dynamics, new DeterministicSimulationClock(epoch, dt), method: method);
        var engineB = new SimulationEngine(parameters, dynamics, new DeterministicSimulationClock(epoch, dt), method: method);

        const int totalSteps = 10_000;
        var finalA = engineA.StepMultiple(totalSteps, DeterministicControl);
        var finalB = engineB.StepMultiple(totalSteps, DeterministicControl);

        Assert.True(finalA.Report.State.IsFinite);
        Assert.True(double.IsFinite(finalA.Report.TotalKineticEnergyJ));
        Assert.Equal(totalSteps, finalA.StepIndex);
        Assert.Equal(100.0, finalA.ElapsedSeconds, precision: 9);

        // Bit-for-bit identical determinism across independent engines
        Assert.Equal(finalA.Report.State.PositionWorldM, finalB.Report.State.PositionWorldM);
        Assert.Equal(finalA.Report.State.LinearVelocityWorldMps, finalB.Report.State.LinearVelocityWorldMps);
        Assert.Equal(finalA.Report.State.AngularVelocityBodyRadPerSec, finalB.Report.State.AngularVelocityBodyRadPerSec);
        Assert.Equal(finalA.Report.State.Orientation, finalB.Report.State.Orientation);

        // Bit-for-bit identical determinism after Reset()
        engineA.Reset();
        var replayedA = engineA.StepMultiple(totalSteps, DeterministicControl);
        Assert.Equal(finalA.Report.State.PositionWorldM, replayedA.Report.State.PositionWorldM);
        Assert.Equal(finalA.Report.State.LinearVelocityWorldMps, replayedA.Report.State.LinearVelocityWorldMps);
        Assert.Equal(finalA.Report.State.Orientation, replayedA.Report.State.Orientation);
    }

    [Fact]
    public void DigitalTwinView_DrivesSimulationEngineWithoutHardwarePinsAndDistinguishesProfiles()
    {
        var profilesDir = FindProfilesDirectory();
        var loader = new VehicleProfileJsonLoader();
        var surface = loader.LoadProfile(Path.Combine(profilesDir, "hydronom_surface_mk1"));
        var uuv = loader.LoadProfile(Path.Combine(profilesDir, "hydronom_uuv_main_2026"));

        var surfaceTwin = VehicleProfileViewProjector.ProjectDigitalTwinView(surface);
        var uuvTwin = VehicleProfileViewProjector.ProjectDigitalTwinView(uuv);

        var engineSurface = SimulationEngine.FromDigitalTwin(surfaceTwin, clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)));
        var engineUuv = SimulationEngine.FromDigitalTwin(uuvTwin, clock: new DeterministicSimulationClock(fixedStep: TimeSpan.FromMilliseconds(10)));

        var identicalThrust = new Wrench6Dof(new Vec3(30.0, 0.0, 0.0), new Vec3(0.0, 0.0, 4.0));
        var snapSurface = engineSurface.StepMultiple(200, (_, _) => identicalThrust);
        var snapUuv = engineUuv.StepMultiple(200, (_, _) => identicalThrust);

        Assert.Equal(surfaceTwin.ProfileId, snapSurface.ProfileId);
        Assert.Equal(surfaceTwin.ProfileDigest, snapSurface.ProfileDigest);
        Assert.Equal(uuvTwin.ProfileId, snapUuv.ProfileId);
        Assert.NotEqual(surfaceTwin.ProfileDigest, uuvTwin.ProfileDigest);

        // Distinct physical masses/inertias must yield measurably different trajectories under identical wrench.
        Assert.True(
            Math.Abs(snapSurface.Report.State.PositionWorldM.X - snapUuv.Report.State.PositionWorldM.X) > 0.05,
            "Distinct vehicle digital twins must produce distinct physical displacements under identical wrench.");
    }

    [Fact]
    public void InvalidParametersStateWrenchAndTimeSteps_AreStrictlyRejected()
    {
        var validParams = new RigidBody6DofParameters(10.0, InertiaTensor3x3.FromDiagonal(1.0, 2.0, 3.0));
        var integrator = new RigidBody6DofIntegrator();

        // Invalid mass
        Assert.Throws<ArgumentOutOfRangeException>(() => new RigidBody6DofParameters(0.0, InertiaTensor3x3.FromDiagonal(1, 2, 3)).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RigidBody6DofParameters(-5.0, InertiaTensor3x3.FromDiagonal(1, 2, 3)).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new RigidBody6DofParameters(double.NaN, InertiaTensor3x3.FromDiagonal(1, 2, 3)).Validate());

        // Invalid inertia (zero diagonal, non-SPD off-diagonal, NaN)
        Assert.Throws<ArgumentException>(() => InertiaTensor3x3.FromDiagonal(0.0, 1.0, 1.0).Validate());
        Assert.Throws<ArgumentException>(() => new InertiaTensor3x3(1.0, 1.0, 1.0, Ixy: 1.5).Validate());
        Assert.Throws<ArgumentException>(() => new InertiaTensor3x3(double.PositiveInfinity, 1.0, 1.0).Validate());

        // Invalid added mass
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new RigidBody6DofParameters(10.0, InertiaTensor3x3.FromDiagonal(1, 2, 3), AddedMassBodyKg: new Vec3(-1, 0, 0)).Validate());

        // Invalid dt
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            integrator.Step(RigidBody6DofState.Zero, validParams, ExternalWrenchOnlyDynamicsModel.Instance, Wrench6Dof.Zero, 0.0, 0.0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            integrator.Step(RigidBody6DofState.Zero, validParams, ExternalWrenchOnlyDynamicsModel.Instance, Wrench6Dof.Zero, -0.01, 0.0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            integrator.Step(RigidBody6DofState.Zero, validParams, ExternalWrenchOnlyDynamicsModel.Instance, Wrench6Dof.Zero, double.NaN, 0.0, 1));

        // Non-finite state & wrench
        var nanState = RigidBody6DofState.Zero with { PositionWorldM = new Vec3(double.NaN, 0, 0) };
        Assert.Throws<ArgumentException>(() =>
            integrator.Step(nanState, validParams, ExternalWrenchOnlyDynamicsModel.Instance, Wrench6Dof.Zero, 0.01, 0.0, 1));

        var infWrench = new Wrench6Dof(new Vec3(double.PositiveInfinity, 0, 0), Vec3.Zero);
        Assert.Throws<ArgumentException>(() =>
            integrator.Step(RigidBody6DofState.Zero, validParams, ExternalWrenchOnlyDynamicsModel.Instance, infWrench, 0.01, 0.0, 1));

        // Non-finite dynamics model output must be rejected rather than propagated
        var brokenModel = new BrokenNanDynamicsModel();
        Assert.Throws<ArgumentException>(() =>
            integrator.Step(RigidBody6DofState.Zero, validParams, brokenModel, Wrench6Dof.Zero, 0.01, 0.0, 1));

        // Paused clock must reject engine step
        var pausedClock = new DeterministicSimulationClock(startPaused: true);
        var engine = new SimulationEngine(validParams, clock: pausedClock);
        Assert.Throws<InvalidOperationException>(() => engine.Step());
    }

    private sealed class BrokenNanDynamicsModel : IDynamicsModel
    {
        public string Name => "BrokenNaN";
        public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context)
            => new(new Vec3(double.NaN, 0.0, 0.0), Vec3.Zero);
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

        throw new DirectoryNotFoundException("Could not locate src/Hydronom.Runtime/Vehicles/Profiles from test base directory.");
    }
}

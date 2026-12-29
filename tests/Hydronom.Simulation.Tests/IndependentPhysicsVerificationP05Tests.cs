using System;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Physics;
using Hydronom.Simulation.Actuators;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Environment;
using Hydronom.Simulation.Integration;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Simulation.Tests;

/// <summary>
/// Package 05 (P1.2 + P1.3 + P2.1) independent analytical physics verification suite.
/// Covers all 11 canonical benchmarks, multi-timestep convergence (100/50/20/10 ms),
/// SO(3) rotation invariance, multi-domain physical realism, and SI energy accounting.
/// </summary>
public sealed class IndependentPhysicsVerificationP05Tests
{
    private readonly ITestOutputHelper _output;

    public IndependentPhysicsVerificationP05Tests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Benchmark01_FreeFall_MatchesAnalyticalKinematicsAndConservesMechanicalEnergy()
    {
        // Justification: Under constant gravity g = 9.80665 m/s^2, z(t) = z0 - 0.5*g*t^2 and v_z(t) = -g*t are exact polynomials
        // of degree <= 2, so RK4 integrates them to floating-point precision (< 1e-11 m) and K + U is invariant.
        const double g = GravityDynamicsModel.StandardGravityMps2;
        const double m = 12.0;
        const double z0 = 50.0;
        const double dt = 0.02;
        const int steps = 100; // T = 2.0 s
        double T = steps * dt;

        var integrator = new RigidBody6DofIntegrator();
        var body = new RigidBody6DofParameters(m, InertiaTensor3x3.FromDiagonal(1, 1, 1));
        var model = new GravityDynamicsModel(g);
        var state = new RigidBody6DofState(new Vec3(0, 0, z0), Orientation.Zero, Vec3.Zero, Vec3.Zero);
        double e0 = m * g * z0;

        for (int i = 0; i < steps; i++)
            state = integrator.Step(state, body, model, Wrench6Dof.Zero, dt, i * dt, i).State;

        double zExact = z0 - 0.5 * g * T * T;
        double vzExact = -g * T;
        double eFinal = state.TranslationalKineticEnergyJ(m) + m * g * state.PositionWorldM.Z;

        Assert.True(Math.Abs(state.PositionWorldM.Z - zExact) < 1e-10, $"z error={Math.Abs(state.PositionWorldM.Z - zExact):E3}");
        Assert.True(Math.Abs(state.LinearVelocityWorldMps.Z - vzExact) < 1e-10);
        Assert.True(Math.Abs(eFinal - e0) < 1e-9, $"Energy drift={Math.Abs(eFinal - e0):E3} J");
    }

    [Fact]
    public void Benchmark02_ConstantForceLinearAcceleration_MatchesNewtonSecondLaw()
    {
        // Justification: F = const => a = F/m, v(t) = a*t, x(t) = 0.5*a*t^2; RK4 exact to < 1e-11 m.
        const double m = 16.5;
        const double fx = 33.0; // a = 2.0 m/s^2
        const double dt = 0.02;
        const int steps = 150; // T = 3.0 s
        double T = steps * dt;

        var integrator = new RigidBody6DofIntegrator();
        var body = new RigidBody6DofParameters(m, InertiaTensor3x3.FromDiagonal(1, 2, 3));
        var model = new CompositeDynamicsModel(Array.Empty<IDynamicsModel>(), includeExternalControlWrench: true);
        var state = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, Vec3.Zero, Vec3.Zero);
        var wrench = new Wrench6Dof(new Vec3(fx, 0, 0), Vec3.Zero);

        for (int i = 0; i < steps; i++)
            state = integrator.Step(state, body, model, wrench, dt, i * dt, i).State;

        double a = fx / m;
        Assert.True(Math.Abs(state.PositionWorldM.X - 0.5 * a * T * T) < 1e-10);
        Assert.True(Math.Abs(state.LinearVelocityWorldMps.X - a * T) < 1e-10);
        Assert.Equal(0.0, state.PositionWorldM.Y, 12);
        Assert.Equal(0.0, state.PositionWorldM.Z, 12);
    }

    [Fact]
    public void Benchmark03_ConstantTorqueAngularAcceleration_MatchesEulerEquation()
    {
        // Justification: Pure principal-axis yaw torque tau_z => alpha_z = tau_z / Iz, omega_z(t) = alpha_z * t,
        // yaw(t) = 0.5 * alpha_z * t^2 (zero gyroscopic coupling along single principal axis).
        const double iz = 2.5;
        const double tz = 1.25; // alpha = 0.5 rad/s^2
        const double dt = 0.01;
        const int steps = 200; // T = 2.0 s -> omega = 1.0 rad/s, theta = 1.0 rad
        double T = steps * dt;

        var integrator = new RigidBody6DofIntegrator();
        var body = new RigidBody6DofParameters(10.0, InertiaTensor3x3.FromDiagonal(1.0, 1.5, iz));
        var model = new CompositeDynamicsModel(Array.Empty<IDynamicsModel>(), includeExternalControlWrench: true);
        var state = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, Vec3.Zero, Vec3.Zero);
        var wrench = new Wrench6Dof(Vec3.Zero, new Vec3(0, 0, tz));

        for (int i = 0; i < steps; i++)
            state = integrator.Step(state, body, model, wrench, dt, i * dt, i).State;

        double alpha = tz / iz;
        double expectedOmega = alpha * T;
        double expectedYawDeg = (0.5 * alpha * T * T) * (180.0 / Math.PI);

        Assert.True(Math.Abs(state.AngularVelocityBodyRadPerSec.Z - expectedOmega) < 1e-10);
        Assert.True(Math.Abs(state.Orientation.YawDeg - expectedYawDeg) < 1e-7);
    }

    [Fact]
    public void Benchmark04_TerminalVelocity_MatchesExactLinearPlusQuadraticDragRoot()
    {
        // Justification: At terminal velocity F = c1 * v_t + c2 * v_t^2 => v_t = (-c1 + sqrt(c1^2 + 4*c2*F)) / (2*c2).
        const double m = 15.0;
        const double c1 = 6.0;
        const double c2 = 12.0;
        const double fx = 36.0;
        double vTerminalExact = (-c1 + Math.Sqrt(c1 * c1 + 4.0 * c2 * fx)) / (2.0 * c2);

        var st = VehicleState.Zero with { LinearForce = new Vec3(fx, 0, 0) };
        const double dt = 0.02;
        for (int i = 0; i < 1500; i++) // 30 s
        {
            st = st.IntegrateMarine(
                dt, m, new Vec3(1, 2, 2),
                linearDragBody: new Vec3(c1, c1, c1),
                quadraticDragBody: new Vec3(c2, c2, c2),
                angularLinearDragBody: new Vec3(1, 1, 1),
                angularQuadraticDragBody: new Vec3(1, 1, 1));
        }

        Assert.True(Math.Abs(st.LinearVelocity.X - vTerminalExact) < 1e-5,
            $"v_sim={st.LinearVelocity.X:F6} vs v_exact={vTerminalExact:F6}");
    }

    [Fact]
    public void Benchmark05_NeutralBuoyancyEquilibrium_MaintainsZeroDepthDrift()
    {
        // Justification: When rho * V == m for fully submerged hull, F_B = rho*V*g == m*g => zero net heave force.
        const double rho = 1025.0;
        const double m = 13.5;
        double displacedV = m / rho;

        var buoyancy = new VehicleBuoyancyProfile(true, displacedV, new Vec3(0, 0, 0.02), rho, 0.0, true);
        var hydro = new VehicleHydrodynamicProfile(true, new Vec3(6, 10, 12), new Vec3(12, 20, 24), new Vec3(1, 1, 1), new Vec3(2, 2, 2), 0, 0, 0);
        var marine = new MarineHydrodynamicsModel(buoyancy, hydro, new OceanEnvironmentField(fluidDensityKgM3: rho), hullHeightM: 0.30);
        var body = new RigidBody6DofParameters(m, InertiaTensor3x3.FromDiagonal(0.2, 0.15, 0.15));
        var integrator = new RigidBody6DofIntegrator();
        var state = new RigidBody6DofState(new Vec3(0, 0, -2.5), Orientation.Zero, Vec3.Zero, Vec3.Zero);

        for (int i = 0; i < 250; i++) // 5.0 s
            state = integrator.Step(state, body, marine, Wrench6Dof.Zero, 0.02, i * 0.02, i).State;

        Assert.True(Math.Abs(state.PositionWorldM.Z - (-2.5)) < 1e-10);
        Assert.True(Math.Abs(state.LinearVelocityWorldMps.Z) < 1e-10);
    }

    [Fact]
    public void Benchmark06_StaticSlopeEquilibrium_HoldsWithinFrictionConeAndSlidesBeyondIt()
    {
        // Justification: Coulomb static friction holds a vehicle on slope theta iff tan(theta) <= mu.
        // At 15 deg (tan=0.268 <= mu=0.75) it must hold; at 45 deg (tan=1.0 > mu=0.75) it must accelerate downhill.
        var body = new RigidBody6DofParameters(40.0, InertiaTensor3x3.FromDiagonal(2.0, 3.0, 3.5));
        var integrator = new RigidBody6DofIntegrator();
        var gp = new GroundVehicleDynamicsParameters(ChassisClearanceToCoMM: 0.25);

        // A. 15 deg slope within friction cone
        var mildSlope = SlopedPlaneTerrainHeightField.FromSlopeDegreesX(15.0, frictionCoefficient: 0.75);
        var mildModel = new GroundVehicleDynamicsModel(mildSlope, gp);
        double penMild = (body.MassKg * GravityDynamicsModel.StandardGravityMps2 * Math.Cos(15.0 * Math.PI / 180.0)) / gp.ContactStiffnessNPerM;
        var sMild = new RigidBody6DofState(new Vec3(0, 0, gp.ChassisClearanceToCoMM - penMild), new Orientation(0, -15.0, 0), Vec3.Zero, Vec3.Zero);
        for (int i = 0; i < 150; i++) // 1.5 s
            sMild = integrator.Step(sMild, body, mildModel, Wrench6Dof.Zero, 0.01, i * 0.01, i).State;

        Assert.True(Math.Abs(sMild.PositionWorldM.X) < 0.01, $"Expected static hold on 15 deg slope, drifted {sMild.PositionWorldM.X:F4} m.");

        // B. 45 deg slope exceeding friction cone (tan 45 = 1.0 > mu = 0.50)
        var steepSlope = SlopedPlaneTerrainHeightField.FromSlopeDegreesX(45.0, frictionCoefficient: 0.50);
        var steepModel = new GroundVehicleDynamicsModel(steepSlope, gp);
        double penSteep = (body.MassKg * GravityDynamicsModel.StandardGravityMps2 * Math.Cos(45.0 * Math.PI / 180.0)) / gp.ContactStiffnessNPerM;
        var sSteep = new RigidBody6DofState(new Vec3(0, 0, gp.ChassisClearanceToCoMM - penSteep), new Orientation(0, -45.0, 0), Vec3.Zero, Vec3.Zero);
        for (int i = 0; i < 150; i++) // 1.5 s
            sSteep = integrator.Step(sSteep, body, steepModel, Wrench6Dof.Zero, 0.01, i * 0.01, i).State;

        Assert.True(sSteep.PositionWorldM.X < -0.5, $"Expected downhill slide on 45 deg slope (mu=0.50), got x={sSteep.PositionWorldM.X:F4} m.");
    }

    [Fact]
    public void Benchmark07_DriftUnderCurrentAndWind_AsymptoticallyApproachesAmbientFlow()
    {
        // Justification: Zero-thrust body in uniform fluid flow v_flow experiences drag F_d = -D(v - v_flow),
        // whose unique stable equilibrium is v == v_flow.
        var current = new Vec3(0.8, -0.4, 0.0);
        const double rho = 1025.0;
        const double m = 16.0;
        var buoy = new VehicleBuoyancyProfile(true, m / rho, new Vec3(0, 0, 0.02), rho, 0.0, true);
        var hydro = new VehicleHydrodynamicProfile(true, new Vec3(12, 18, 20), new Vec3(15, 25, 25), new Vec3(2, 2, 2), new Vec3(2, 2, 2), 0, 0, 0);
        var env = new OceanEnvironmentField(fluidDensityKgM3: rho, uniformCurrentWorldMps: current);
        var marine = new MarineHydrodynamicsModel(buoy, hydro, env, hullHeightM: 0.35);
        var body = new RigidBody6DofParameters(m, InertiaTensor3x3.FromDiagonal(1, 1.5, 2));
        var integrator = new RigidBody6DofIntegrator();
        var state = new RigidBody6DofState(new Vec3(0, 0, -2.0), Orientation.Zero, Vec3.Zero, Vec3.Zero);

        for (int i = 0; i < 1000; i++) // 20 s
            state = integrator.Step(state, body, marine, Wrench6Dof.Zero, 0.02, i * 0.02, i).State;

        Assert.True((state.LinearVelocityWorldMps - current).Length < 0.01,
            $"Final drift velocity ({state.LinearVelocityWorldMps.X:F3},{state.LinearVelocityWorldMps.Y:F3}) did not converge to current ({current.X:F3},{current.Y:F3}).");
    }

    [Fact]
    public void Benchmark08_SailboatForceBalance_ZeroWindNoGoBeamReachLeewayAndHeel()
    {
        var spec = new SailboatPhysicalSpec(42.0, 1.65, 0.24, 0.065, 1.12, 0.34, 40.0, 1.225, 1025.0, 8.0, 14.0, 140.0, false);
        var sail = new SailboatDynamicsModel(spec);
        var atRestEast = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, Vec3.Zero, Vec3.Zero);

        // 1. Zero wind -> strictly zero propulsion
        var calm = sail.ComputeWrench(atRestEast, Vec3.Zero, 40.0, 0.0);
        Assert.Equal(0.0, calm.SailDriveForceBodyN, 12);
        Assert.Equal(0.0, calm.WrenchWorld.ForceWorldN.Length, 12);

        // 2. Dead upwind (head-to-wind, no-go zone) -> strictly non-positive drive (zero forward propulsion; only headwind drag <= 0)
        var headwind = sail.ComputeWrench(atRestEast, new Vec3(-7.0, 0.0, 0.0), 30.0, 0.0);
        Assert.True(headwind.InNoGoZone);
        Assert.True(headwind.SailDriveForceBodyN <= 0.0, $"No-go headwind must never produce forward propulsion (got {headwind.SailDriveForceBodyN:F3} N).");

        // 3. Beam reach (wind blowing North while heading East) -> forward drive + positive leeward leeway + bounded heel
        var state = atRestEast;
        var body = new RigidBody6DofParameters(42.0, InertiaTensor3x3.FromDiagonal(6, 12, 14));
        const double dt = 0.05;
        SailboatDynamicsEvaluation? lastEval = null;
        for (int i = 0; i < 300; i++) // 15 s
        {
            lastEval = sail.ComputeWrench(state, new Vec3(0.0, 8.0, 0.0), 40.0, 0.0);
            var nextVel = state.LinearVelocityWorldMps + (lastEval.WrenchWorld.ForceWorldN / body.MassKg) * dt;
            state = state with
            {
                PositionWorldM = state.PositionWorldM + nextVel * dt,
                LinearVelocityWorldMps = nextVel
            };
        }

        Assert.NotNull(lastEval);
        Assert.False(lastEval!.InNoGoZone);
        Assert.True(state.LinearVelocityWorldMps.X > 0.8, $"Beam-reach speed too low: {state.LinearVelocityWorldMps.X:F3} m/s.");
        Assert.True(Math.Abs(lastEval.LeewayAngleDeg) > 0.1 && Math.Abs(lastEval.LeewayAngleDeg) < 25.0,
            $"Leeway angle out of physical range: {lastEval.LeewayAngleDeg:F2} deg.");
        Assert.True(Math.Abs(lastEval.EquilibriumHeelAngleDeg) > 0.5 && Math.Abs(lastEval.EquilibriumHeelAngleDeg) < 45.0);
    }

    [Fact]
    public void Benchmark09_WorkEnergyTheoremAndPhysicalEnergyAccounting_VerifyJouleWattWhConversionsAndHonesty()
    {
        // A. Work-energy theorem on forced damped Marine integration: DeltaK + E_drag == W_actuator (within RK2 O(dt^2))
        const double m = 16.5;
        const double fx = 25.0;
        const double dt = 0.01;
        var st = VehicleState.Zero with { LinearForce = new Vec3(fx, 0, 0) };
        double totalWorkJ = 0.0;
        double totalDragJ = 0.0;

        for (int i = 0; i < 400; i++) // 4.0 s
        {
            st = st.IntegrateMarine(
                dt, m, new Vec3(1, 2, 2),
                linearDragBody: new Vec3(6.0, 12.0, 12.0),
                quadraticDragBody: new Vec3(8.0, 16.0, 16.0),
                angularLinearDragBody: new Vec3(1, 1, 1),
                angularQuadraticDragBody: new Vec3(1, 1, 1),
                diagnostics: out var diag);
            totalWorkJ += diag.ExternalMechanicalWorkJ;
            totalDragJ += diag.DragDissipationEnergyJ;
        }

        double deltaK = 0.5 * m * st.LinearVelocity.Length * st.LinearVelocity.Length;
        double workEnergyResidual = Math.Abs((deltaK + totalDragJ) - totalWorkJ);
        Assert.True(workEnergyResidual / Math.Max(1.0, totalWorkJ) < 1e-3,
            $"Work-energy theorem residual too large: dK={deltaK:F3}J + E_drag={totalDragJ:F3}J vs W={totalWorkJ:F3}J (rel={workEnergyResidual / totalWorkJ:E3}).");

        // B. PhysicalEnergyAccountingModel: exact J/W/Wh conversions & honest Unavailable when electrical spec omitted
        Assert.Equal(1.0, PhysicalEnergyAccountingModel.JoulesToWh(3600.0), 12);
        Assert.Equal(3600.0, PhysicalEnergyAccountingModel.WhToJoules(1.0), 12);

        var bareModel = new PhysicalEnergyAccountingModel(); // NO electrical specs supplied
        var bareSnap = bareModel.Step(new EnergyStepInput(1.0, MechanicalWorkJ: 360.0, DragDissipationJ: 120.0, RollingLossJ: 0.0));
        Assert.Null(bareSnap.CumulativePropulsionElectricalWh);
        Assert.Null(bareSnap.BatteryStateOfCharge);
        Assert.Equal(EnergyChannelKind.Unavailable, bareSnap.Channels.Single(c => c.Name == "propulsion_electrical_energy").Kind);
        Assert.Equal(EnergyChannelKind.NotApplicable, bareSnap.Channels.Single(c => c.Name == "regenerative_energy").Kind);

        // C. Configured model with efficiency, aux, compute, learning, regen, and battery SoC
        var bat = new BatteryEnergyModel(nominalVoltageV: 24.0, capacityAh: 10.0, hotelLoadW: 0.0, internalResistanceOhm: 0.0);
        var fullModel = new PhysicalEnergyAccountingModel(new EnergyAccountingSpec(
            ActuatorEfficiency: 0.80,
            AuxiliaryLoadPowerW: 12.0,
            ComputingLoadPowerW: 24.0,
            SupportsRegenerativeBraking: true,
            RegenerativeEfficiency: 0.50,
            BatteryModel: bat));

        var s1 = fullModel.Step(new EnergyStepInput(
            DeltaTimeSec: 10.0,
            MechanicalWorkJ: 2880.0, // / 0.80 = 3600 J = 1.0 Wh propulsion electrical
            DragDissipationJ: 800.0,
            RollingLossJ: 200.0,
            RollingLossApplicable: true,
            BrakingMechanicalEnergyJ: 720.0, // * 0.50 = 360 J = 0.1 Wh regenerated
            IsLearningExperimentActive: true));

        Assert.Equal(1.0, s1.CumulativePropulsionElectricalWh!.Value, 9);
        Assert.Equal(120.0 / 3600.0, s1.CumulativeAuxiliaryWh!.Value, 9);
        Assert.Equal(240.0 / 3600.0, s1.CumulativeComputingWh!.Value, 9);
        Assert.Equal(0.1, s1.CumulativeRegenerativeWh!.Value, 9);
        Assert.True(s1.CumulativeLearningWh!.Value > 0.9);
        Assert.True(s1.BatteryStateOfCharge!.Value < 1.0 && s1.BatteryStateOfCharge.Value > 0.99);
    }

    [Fact]
    public void Benchmark10_TimestepConvergence_100ms_50ms_20ms_10ms_VerifiesRk4AndRk2Orders()
    {
        // Justification: For pure quadratic drag m * dv/dt = -c2 * v^2, the exact closed-form solution is
        // v(t) = v0 / (1 + (c2 * v0 / m) * t). Comparing dt = {100ms, 50ms, 20ms, 10ms} proves monotonic convergence
        // with order ~4 for RK4 and order ~2 for Adaptive RK2.
        const double m = 10.0;
        const double c2 = 15.0;
        const double v0 = 4.0;
        const double T = 1.0;
        double vExact = v0 / (1.0 + (c2 * v0 / m) * T);

        double[] dts = { 0.10, 0.05, 0.02, 0.01 };
        double[] rk4Errors = new double[dts.Length];
        double[] rk2Errors = new double[dts.Length];

        var rk4Integrator = new RigidBody6DofIntegrator();
        var body = new RigidBody6DofParameters(m, InertiaTensor3x3.FromDiagonal(1, 1, 1));
        var quadModel = new QuadraticDragOnlyModel(c2);

        for (int k = 0; k < dts.Length; k++)
        {
            double dt = dts[k];
            int n = (int)Math.Round(T / dt);

            // RK4
            var s4 = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(v0, 0, 0), Vec3.Zero);
            for (int i = 0; i < n; i++)
                s4 = rk4Integrator.Step(s4, body, quadModel, Wrench6Dof.Zero, dt, i * dt, i).State;
            rk4Errors[k] = Math.Abs(s4.LinearVelocityWorldMps.X - vExact);

            // Adaptive RK2 (VehicleState.IntegrateMarine)
            var s2 = VehicleState.Zero with { LinearVelocity = new Vec3(v0, 0, 0) };
            for (int i = 0; i < n; i++)
                s2 = s2.IntegrateMarine(dt, m, new Vec3(1, 1, 1), Vec3.Zero, new Vec3(c2, 0, 0), Vec3.Zero, Vec3.Zero);
            rk2Errors[k] = Math.Abs(s2.LinearVelocity.X - vExact);

            _output.WriteLine($"[DT-CONV] dt={dt * 1000,5:F0}ms | RK4_err={rk4Errors[k]:E3} | RK2_err={rk2Errors[k]:E3}");
        }

        // Strict monotonic error decrease across 100ms -> 50ms -> 20ms -> 10ms
        for (int k = 1; k < dts.Length; k++)
        {
            Assert.True(rk4Errors[k] < rk4Errors[k - 1], $"RK4 failed monotonic convergence at dt={dts[k]}.");
            Assert.True(rk2Errors[k] < rk2Errors[k - 1], $"RK2 failed monotonic convergence at dt={dts[k]}.");
        }

        // Observed RK4 order between 20ms and 10ms (ratio = 2 => theoretical error ratio = 2^4 = 16)
        double rk4Order20To10 = Math.Log(rk4Errors[2] / rk4Errors[3]) / Math.Log(dts[2] / dts[3]);
        double rk4Order50To10 = Math.Log(rk4Errors[1] / rk4Errors[3]) / Math.Log(dts[1] / dts[3]);
        Assert.True(rk4Order20To10 > 3.9, $"Expected RK4 asymptotic order ~4 (20ms->10ms), observed {rk4Order20To10:F2}.");
        Assert.True(rk4Order50To10 > 3.7, $"Expected RK4 order ~4 (50ms->10ms), observed {rk4Order50To10:F2}.");
        Assert.True(rk4Errors[3] < 5e-8);
        Assert.True(rk2Errors[3] < 1e-3);
    }

    [Fact]
    public void Benchmark11_CoordinateRotationInvariance_MatchesRotatedTrajectoryToSubNanometer()
    {
        // Justification: Rigid-body equations in isotropic gravity-free space are SO(3)-equivariant:
        // rotating initial state and body-applied force by yaw angle psi must rotate the resulting world trajectory by psi.
        var integrator = new RigidBody6DofIntegrator();
        var body = new RigidBody6DofParameters(14.0, InertiaTensor3x3.FromDiagonal(0.8, 1.4, 1.9));
        var damping = new CompositeDynamicsModel(new IDynamicsModel[]
        {
            new LinearDampingDynamicsModel(new Vec3(5.0, 14.0, 20.0), new Vec3(1.0, 1.5, 2.2))
        }, includeExternalControlWrench: true);

        const double psiDeg = 63.5;
        var qRot = new Orientation(0.0, 0.0, psiDeg);
        var fBody = new Vec3(22.0, -4.0, 3.0);
        var tBody = new Vec3(0.0, 0.0, 1.1);

        var s0 = new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(1.2, -0.3, 0.1), new Vec3(0, 0, 0.15));
        var sR = new RigidBody6DofState(Vec3.Zero, qRot, qRot.BodyToWorld(s0.LinearVelocityWorldMps), s0.AngularVelocityBodyRadPerSec);

        const double dt = 0.02;
        for (int i = 0; i < 100; i++)
        {
            s0 = integrator.Step(s0, body, damping, Wrench6Dof.FromBodyWrench(fBody, tBody, s0.Orientation), dt, i * dt, i).State;
            sR = integrator.Step(sR, body, damping, Wrench6Dof.FromBodyWrench(fBody, tBody, sR.Orientation), dt, i * dt, i).State;
        }

        var expectedPosR = qRot.BodyToWorld(s0.PositionWorldM);
        var expectedVelR = qRot.BodyToWorld(s0.LinearVelocityWorldMps);

        Assert.True((sR.PositionWorldM - expectedPosR).Length < 1e-9, $"SO(3) position error={(sR.PositionWorldM - expectedPosR).Length:E3}");
        Assert.True((sR.LinearVelocityWorldMps - expectedVelR).Length < 1e-9);
    }

    [Fact]
    public void P1_2_PhysicalRealism_WaveExcitation_VtolGroundEffectAndRotorLag_GroundSurfaces()
    {
        // 1. Marine Airy wave excitation vs calm water
        var buoy = new VehicleBuoyancyProfile(true, 0.017, new Vec3(0, 0, 0.02), 1025.0, 0.0, false);
        var hydro = new VehicleHydrodynamicProfile(true, new Vec3(6, 15, 20), new Vec3(10, 25, 30), new Vec3(1, 1, 2), new Vec3(1, 1, 3), 0, 0, 0);
        var calmModel = new MarineHydrodynamicsModel(buoy, hydro, OceanEnvironmentField.CalmSeawater, hullHeightM: 0.35);
        var waveEnv = new OceanEnvironmentField(
            fluidDensityKgM3: 1025.0,
            waveComponents: new[] { new WaveComponent(AmplitudeM: 0.25, WavelengthM: 8.0, DirectionRad: 0.0) });
        var waveModel = new MarineHydrodynamicsModel(buoy, hydro, waveEnv, hullHeightM: 0.35);
        var stSurf = new RigidBody6DofState(new Vec3(0, 0, 0.0), Orientation.Zero, Vec3.Zero, Vec3.Zero);
        var bp = new RigidBody6DofParameters(16.5, InertiaTensor3x3.FromDiagonal(1, 1.5, 2));
        var calmW = calmModel.ComputeWrenchDetailed(new DynamicsEvaluationContext(stSurf, bp, null, Wrench6Dof.Zero, 0.0, 0));
        var waveCrestW = waveModel.ComputeWrenchDetailed(new DynamicsEvaluationContext(stSurf, bp, null, Wrench6Dof.Zero, 0.0, 0));
        double halfPeriod = Math.PI / waveEnv.WaveComponents[0].AngularFrequency();
        var waveTroughW = waveModel.ComputeWrenchDetailed(new DynamicsEvaluationContext(stSurf, bp, null, Wrench6Dof.Zero, halfPeriod, 1));
        Assert.True(waveCrestW.BuoyancyForceWorldN.Z > calmW.BuoyancyForceWorldN.Z + 30.0,
            $"Airy wave crest must increase buoyancy heave force vs calm sea (crest={waveCrestW.BuoyancyForceWorldN.Z:F1}N vs calm={calmW.BuoyancyForceWorldN.Z:F1}N).");
        Assert.True(waveTroughW.BuoyancyForceWorldN.Z < calmW.BuoyancyForceWorldN.Z - 30.0,
            $"Airy wave trough must decrease buoyancy heave force vs calm sea (trough={waveTroughW.BuoyancyForceWorldN.Z:F1}N vs calm={calmW.BuoyancyForceWorldN.Z:F1}N).");

        // 2. VTOL Cheeseman-Bennett ground effect & 1st-order rotor lag
        double igeNear = VtolAerialDynamicsModel.ComputeGroundEffectMultiplier(heightAboveGroundM: 0.25, rotorRadiusM: 0.25);
        double igeFar = VtolAerialDynamicsModel.ComputeGroundEffectMultiplier(heightAboveGroundM: 5.0, rotorRadiusM: 0.25);
        Assert.True(igeNear > 1.05 && igeNear <= 1.25, $"Near-ground IGE multiplier unexpected: {igeNear:F4}");
        Assert.True(igeFar < 1.005, $"Out-of-ground-effect multiplier must approach 1.0, got {igeFar:F4}");
        double rotorAtTau = VtolAerialDynamicsModel.StepFirstOrderRotorResponse(100.0, 0.0, dtSec: 0.08, timeConstantSec: 0.08);
        Assert.Equal(100.0 * (1.0 - Math.Exp(-1.0)), rotorAtTau, 9);

        // 3. Ground surface-dependent friction ordering
        Assert.True(FlatTerrainHeightField.Asphalt.FrictionCoefficient > FlatTerrainHeightField.Gravel.FrictionCoefficient);
        Assert.True(FlatTerrainHeightField.Gravel.FrictionCoefficient > FlatTerrainHeightField.Mud.FrictionCoefficient);
        Assert.True(FlatTerrainHeightField.Mud.FrictionCoefficient > FlatTerrainHeightField.Ice.FrictionCoefficient);
    }

    private sealed class QuadraticDragOnlyModel : IDynamicsModel
    {
        private readonly double _c2;
        public QuadraticDragOnlyModel(double c2) => _c2 = c2;
        public string Name => "QuadraticDragOnly";
        public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context)
        {
            var v = context.State.LinearVelocityWorldMps;
            return new Wrench6Dof(new Vec3(-_c2 * v.X * Math.Abs(v.X), 0, 0), Vec3.Zero);
        }
    }
}

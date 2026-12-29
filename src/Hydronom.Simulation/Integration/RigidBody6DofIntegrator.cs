using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;

namespace Hydronom.Simulation.Integration;

public enum IntegrationMethod
{
    RungeKutta4 = 0,
    SemiImplicitEuler = 1
}

public sealed record RigidBodyStepDiagnostics(
    IntegrationMethod Method,
    double DeltaTimeSec,
    Wrench6Dof InstantaneousInitialWrench,
    Wrench6Dof StepWeightedWrench,
    System.Collections.Generic.IReadOnlyList<Wrench6Dof> StageWrenches,
    Vec3 StepWeightedAccelerationWorldMps2,
    Vec3 StepWeightedAngularAccelerationBodyRadPerSec2,
    string AggregationSemantics);

public sealed record RigidBodyStepReport(
    RigidBody6DofState State,
    Wrench6Dof AppliedWrench,
    double TranslationalKineticEnergyJ,
    double RotationalKineticEnergyJ,
    double TotalKineticEnergyJ,
    Vec3 AngularMomentumWorldNms,
    IntegrationMethod Method,
    double DeltaTimeSec,
    RigidBodyStepDiagnostics? Diagnostics = null);

/// <summary>
/// Deterministic 6-DoF Newton-Euler rigid-body integrator supporting classical RK4 and Semi-Implicit Euler.
///
/// Equations of motion (right-handed SI frames):
/// - dp_w / dt = v_w
/// - Without added mass: dv_w / dt = F_w / m
/// - With anisotropic body-frame added mass M_a = diag(m_ax, m_ay, m_az):
///     (m·I + M_a) dv_b / dt + ω_b × ((m·I + M_a) v_b) = F_b
///     dv_w / dt = R(q) (dv_b / dt + ω_b × v_b)
/// - dq / dt = 1/2 · q ⊗ (0, ω_b)   (consistent with Orientation.IntegrateBodyAngularVelocityRad)
/// - I · dω_b / dt + ω_b × (I · ω_b) = τ_b  =>  dω_b / dt = I⁻¹ (τ_b - ω_b × (I · ω_b))
/// </summary>
public sealed class RigidBody6DofIntegrator
{
    public const double MaxAllowedTimeStepSec = 1.0;

    private readonly record struct RawQuaternion(double W, double X, double Y, double Z)
    {
        public static RawQuaternion FromOrientation(Orientation o) => new(o.Qw, o.Qx, o.Qy, o.Qz);

        public static RawQuaternion operator +(RawQuaternion a, RawQuaternion b)
            => new(a.W + b.W, a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static RawQuaternion operator *(RawQuaternion q, double s)
            => new(q.W * s, q.X * s, q.Y * s, q.Z * s);

        public Orientation ToNormalizedOrientation()
        {
            double normSq = (W * W) + (X * X) + (Y * Y) + (Z * Z);
            if (!double.IsFinite(normSq) || normSq < 1e-24)
                throw new InvalidOperationException("Quaternion norm collapsed or became non-finite during 6-DoF integration.");

            double invNorm = 1.0 / Math.Sqrt(normSq);
            return new Orientation(W * invNorm, X * invNorm, Y * invNorm, Z * invNorm, fromQuaternion: true);
        }
    }

    private readonly record struct StateDerivative(
        Vec3 VelocityWorld,
        Vec3 AccelerationWorld,
        RawQuaternion QuaternionRate,
        Vec3 AngularAccelerationBody,
        Wrench6Dof Wrench);

    public (RigidBody6DofState NextState, Wrench6Dof AppliedWrench) StepStateOnly(
        RigidBody6DofState state,
        RigidBody6DofParameters parameters,
        IDynamicsModel dynamicsModel,
        Wrench6Dof externalControlWrench,
        double dtSec,
        double simulationTimeSec,
        long stepIndex,
        IntegrationMethod method = IntegrationMethod.RungeKutta4,
        VehicleDigitalTwinView? digitalTwin = null)
    {
        var (nextState, reportedWrench, _) = StepCore(
            state, parameters, dynamicsModel, externalControlWrench, dtSec, simulationTimeSec, stepIndex, method, digitalTwin);
        return (nextState, reportedWrench);
    }

    private static (RigidBody6DofState NextState, Wrench6Dof AppliedWrench, RigidBodyStepDiagnostics Diagnostics) StepCore(
        RigidBody6DofState state,
        RigidBody6DofParameters parameters,
        IDynamicsModel dynamicsModel,
        Wrench6Dof externalControlWrench,
        double dtSec,
        double simulationTimeSec,
        long stepIndex,
        IntegrationMethod method,
        VehicleDigitalTwinView? digitalTwin)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(dynamicsModel);

        state.Validate(nameof(state));
        parameters.Validate();
        externalControlWrench.Validate(nameof(externalControlWrench));

        if (!double.IsFinite(dtSec) || dtSec <= 0.0 || dtSec > MaxAllowedTimeStepSec)
            throw new ArgumentOutOfRangeException(
                nameof(dtSec),
                dtSec,
                $"Time step must be finite and in (0, {MaxAllowedTimeStepSec}] seconds.");

        if (!double.IsFinite(simulationTimeSec))
            throw new ArgumentOutOfRangeException(nameof(simulationTimeSec), simulationTimeSec, "Simulation time must be finite.");

        var (nextState, reportedWrench, diag) = method switch
        {
            IntegrationMethod.RungeKutta4 => StepRungeKutta4(
                state, parameters, dynamicsModel, externalControlWrench, dtSec, simulationTimeSec, stepIndex, digitalTwin),
            IntegrationMethod.SemiImplicitEuler => StepSemiImplicitEuler(
                state, parameters, dynamicsModel, externalControlWrench, dtSec, simulationTimeSec, stepIndex, digitalTwin),
            _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Unsupported integration method.")
        };

        nextState = ApplyOptionalSpeedCaps(nextState, parameters);
        nextState.Validate("nextState");
        return (nextState, reportedWrench, diag);
    }

    public RigidBodyStepReport Step(
        RigidBody6DofState state,
        RigidBody6DofParameters parameters,
        IDynamicsModel dynamicsModel,
        Wrench6Dof externalControlWrench,
        double dtSec,
        double simulationTimeSec,
        long stepIndex,
        IntegrationMethod method = IntegrationMethod.RungeKutta4,
        VehicleDigitalTwinView? digitalTwin = null)
    {
        var (nextState, reportedWrench, diagnostics) = StepCore(
            state, parameters, dynamicsModel, externalControlWrench, dtSec, simulationTimeSec, stepIndex, method, digitalTwin);

        double tTrans = nextState.TranslationalKineticEnergyJ(parameters.MassKg);
        double tRot = nextState.RotationalKineticEnergyJ(parameters.InertiaBody);
        double tTotal = nextState.TotalKineticEnergyJ(parameters);
        var angularMomentumWorld = nextState.AngularMomentumWorldNms(parameters.InertiaBody);

        if (!double.IsFinite(tTotal))
            throw new InvalidOperationException("Numerical instability detected: non-finite kinetic energy after integration step.");

        return new RigidBodyStepReport(
            State: nextState,
            AppliedWrench: reportedWrench,
            TranslationalKineticEnergyJ: tTrans,
            RotationalKineticEnergyJ: tRot,
            TotalKineticEnergyJ: tTotal,
            AngularMomentumWorldNms: angularMomentumWorld,
            Method: method,
            DeltaTimeSec: dtSec,
            Diagnostics: diagnostics);
    }

    private static (RigidBody6DofState NextState, Wrench6Dof AppliedWrench, RigidBodyStepDiagnostics Diagnostics) StepRungeKutta4(
        RigidBody6DofState state,
        RigidBody6DofParameters parameters,
        IDynamicsModel dynamicsModel,
        Wrench6Dof externalControlWrench,
        double dt,
        double t0,
        long stepIndex,
        VehicleDigitalTwinView? digitalTwin)
    {
        var q0 = RawQuaternion.FromOrientation(state.Orientation);

        var k1 = EvaluateDerivative(state, q0, parameters, dynamicsModel, externalControlWrench, t0, stepIndex, digitalTwin);

        var s2 = AdvanceLinear(state, q0, k1, 0.5 * dt, out var q2);
        var k2 = EvaluateDerivative(s2, q2, parameters, dynamicsModel, externalControlWrench, t0 + 0.5 * dt, stepIndex, digitalTwin);

        var s3 = AdvanceLinear(state, q0, k2, 0.5 * dt, out var q3);
        var k3 = EvaluateDerivative(s3, q3, parameters, dynamicsModel, externalControlWrench, t0 + 0.5 * dt, stepIndex, digitalTwin);

        var s4 = AdvanceLinear(state, q0, k3, dt, out var q4);
        var k4 = EvaluateDerivative(s4, q4, parameters, dynamicsModel, externalControlWrench, t0 + dt, stepIndex, digitalTwin);

        double sixthDt = dt / 6.0;
        const double invSix = 1.0 / 6.0;

        var weightedAccel = (k1.AccelerationWorld + (2.0 * k2.AccelerationWorld) + (2.0 * k3.AccelerationWorld) + k4.AccelerationWorld) * invSix;
        var weightedAlpha = (k1.AngularAccelerationBody + (2.0 * k2.AngularAccelerationBody) + (2.0 * k3.AngularAccelerationBody) + k4.AngularAccelerationBody) * invSix;

        var nextPos = state.PositionWorldM + (k1.VelocityWorld + (2.0 * k2.VelocityWorld) + (2.0 * k3.VelocityWorld) + k4.VelocityWorld) * sixthDt;
        var nextVel = state.LinearVelocityWorldMps + weightedAccel * dt;
        var nextOmega = state.AngularVelocityBodyRadPerSec + weightedAlpha * dt;

        var dq = (k1.QuaternionRate + (k2.QuaternionRate * 2.0) + (k3.QuaternionRate * 2.0) + k4.QuaternionRate) * sixthDt;
        var nextOrientation = (q0 + dq).ToNormalizedOrientation();

        var weightedWrench = new Wrench6Dof(
            ForceWorldN: (k1.Wrench.ForceWorldN + (2.0 * k2.Wrench.ForceWorldN) + (2.0 * k3.Wrench.ForceWorldN) + k4.Wrench.ForceWorldN) * invSix,
            TorqueBodyNm: (k1.Wrench.TorqueBodyNm + (2.0 * k2.Wrench.TorqueBodyNm) + (2.0 * k3.Wrench.TorqueBodyNm) + k4.Wrench.TorqueBodyNm) * invSix);

        var diag = new RigidBodyStepDiagnostics(
            Method: IntegrationMethod.RungeKutta4,
            DeltaTimeSec: dt,
            InstantaneousInitialWrench: k1.Wrench,
            StepWeightedWrench: weightedWrench,
            StageWrenches: new[] { k1.Wrench, k2.Wrench, k3.Wrench, k4.Wrench },
            StepWeightedAccelerationWorldMps2: weightedAccel,
            StepWeightedAngularAccelerationBodyRadPerSec2: weightedAlpha,
            AggregationSemantics: "rk4_weighted=(k1+2*k2+2*k3+k4)/6; instantaneous_initial=k1");

        var nextState = new RigidBody6DofState(nextPos, nextOrientation, nextVel, nextOmega);
        return (nextState, k1.Wrench, diag);
    }

    private static (RigidBody6DofState NextState, Wrench6Dof AppliedWrench, RigidBodyStepDiagnostics Diagnostics) StepSemiImplicitEuler(
        RigidBody6DofState state,
        RigidBody6DofParameters parameters,
        IDynamicsModel dynamicsModel,
        Wrench6Dof externalControlWrench,
        double dt,
        double t0,
        long stepIndex,
        VehicleDigitalTwinView? digitalTwin)
    {
        var q0 = RawQuaternion.FromOrientation(state.Orientation);
        var deriv = EvaluateDerivative(state, q0, parameters, dynamicsModel, externalControlWrench, t0, stepIndex, digitalTwin);

        var nextVel = state.LinearVelocityWorldMps + (deriv.AccelerationWorld * dt);
        var nextOmega = state.AngularVelocityBodyRadPerSec + (deriv.AngularAccelerationBody * dt);
        var nextPos = state.PositionWorldM + (nextVel * dt);

        var nextOrientation = state.Orientation.IntegrateBodyAngularVelocityRad(nextOmega, dt);
        var diag = new RigidBodyStepDiagnostics(
            Method: IntegrationMethod.SemiImplicitEuler,
            DeltaTimeSec: dt,
            InstantaneousInitialWrench: deriv.Wrench,
            StepWeightedWrench: deriv.Wrench,
            StageWrenches: new[] { deriv.Wrench },
            StepWeightedAccelerationWorldMps2: deriv.AccelerationWorld,
            StepWeightedAngularAccelerationBodyRadPerSec2: deriv.AngularAccelerationBody,
            AggregationSemantics: "semi_implicit_euler_single_stage");

        var nextState = new RigidBody6DofState(nextPos, nextOrientation, nextVel, nextOmega);
        return (nextState, deriv.Wrench, diag);
    }

    private static RigidBody6DofState AdvanceLinear(
        RigidBody6DofState baseState,
        RawQuaternion q0,
        in StateDerivative deriv,
        double dt,
        out RawQuaternion nextRawQ)
    {
        var pos = baseState.PositionWorldM + (deriv.VelocityWorld * dt);
        var vel = baseState.LinearVelocityWorldMps + (deriv.AccelerationWorld * dt);
        var omega = baseState.AngularVelocityBodyRadPerSec + (deriv.AngularAccelerationBody * dt);
        var q = q0 + (deriv.QuaternionRate * dt);
        var normalized = q.ToNormalizedOrientation();
        nextRawQ = RawQuaternion.FromOrientation(normalized);
        return new RigidBody6DofState(pos, normalized, vel, omega);
    }

    private static StateDerivative EvaluateDerivative(
        RigidBody6DofState state,
        RawQuaternion rawQ,
        RigidBody6DofParameters parameters,
        IDynamicsModel dynamicsModel,
        Wrench6Dof externalControlWrench,
        double timeSec,
        long stepIndex,
        VehicleDigitalTwinView? digitalTwin)
    {
        var context = new DynamicsEvaluationContext(
            State: state,
            Parameters: parameters,
            DigitalTwin: digitalTwin,
            ExternalControlWrench: externalControlWrench,
            SimulationTimeSec: timeSec,
            StepIndex: stepIndex);

        var wrench = dynamicsModel.ComputeWrench(in context);
        wrench.Validate(dynamicsModel.Name);

        var omega = state.AngularVelocityBodyRadPerSec;

        // Translational acceleration in inertial world frame and Kirchhoff/Fossen added-mass Coriolis coupling.
        Vec3 accelWorld;
        Vec3 munkMomentBody = Vec3.Zero;
        if (!parameters.HasAddedMass)
        {
            accelWorld = wrench.ForceWorldN / parameters.MassKg;
        }
        else
        {
            var forceBody = state.Orientation.WorldToBody(wrench.ForceWorldN);
            var vb = state.Orientation.WorldToBody(state.LinearVelocityWorldMps);
            double mx = parameters.MassKg + parameters.AddedMassBodyKg.X;
            double my = parameters.MassKg + parameters.AddedMassBodyKg.Y;
            double mz = parameters.MassKg + parameters.AddedMassBodyKg.Z;

            var momentumBody = new Vec3(mx * vb.X, my * vb.Y, mz * vb.Z);
            var addedMomentumBody = new Vec3(
                parameters.AddedMassBodyKg.X * vb.X,
                parameters.AddedMassBodyKg.Y * vb.Y,
                parameters.AddedMassBodyKg.Z * vb.Z);

            var coriolisBody = Vec3.Cross(omega, momentumBody);
            var netBody = forceBody - coriolisBody;
            var accelBody = new Vec3(netBody.X / mx, netBody.Y / my, netBody.Z / mz);
            accelWorld = state.Orientation.BodyToWorld(accelBody + Vec3.Cross(omega, vb));

            // Munk moment v_b × (M_a v_b) preserves exact skew-symmetry of Fossen's C_A(nu) matrix
            // and guarantees total kinetic energy conservation in ideal force/torque-free fluid motion.
            munkMomentBody = Vec3.Cross(vb, addedMomentumBody);
        }

        // Euler-Kirchhoff rotational equation: I * d(omega)/dt + omega × (I * omega) + v_b × (M_a * v_b) = tau_b
        var angularMomentumBody = parameters.InertiaBody.Multiply(omega);
        var gyroscopicTorque = Vec3.Cross(omega, angularMomentumBody);
        var netTorqueBody = wrench.TorqueBodyNm - gyroscopicTorque - munkMomentBody;
        var alphaBody = parameters.InverseInertiaBody.Multiply(netTorqueBody);

        // Quaternion kinematics: dq/dt = 0.5 * q ⊗ (0, omega_b)
        var qDot = new RawQuaternion(
            W: 0.5 * (-rawQ.X * omega.X - rawQ.Y * omega.Y - rawQ.Z * omega.Z),
            X: 0.5 * (rawQ.W * omega.X + rawQ.Y * omega.Z - rawQ.Z * omega.Y),
            Y: 0.5 * (rawQ.W * omega.Y - rawQ.X * omega.Z + rawQ.Z * omega.X),
            Z: 0.5 * (rawQ.W * omega.Z + rawQ.X * omega.Y - rawQ.Y * omega.X));

        return new StateDerivative(
            VelocityWorld: state.LinearVelocityWorldMps,
            AccelerationWorld: accelWorld,
            QuaternionRate: qDot,
            AngularAccelerationBody: alphaBody,
            Wrench: wrench);
    }

    private static RigidBody6DofState ApplyOptionalSpeedCaps(
        RigidBody6DofState state,
        RigidBody6DofParameters parameters)
    {
        var vel = state.LinearVelocityWorldMps;
        if (parameters.MaxLinearSpeedMps is double maxLin)
        {
            double speed = vel.Length;
            if (speed > maxLin && speed > 1e-12)
                vel = vel * (maxLin / speed);
        }

        var omega = state.AngularVelocityBodyRadPerSec;
        if (parameters.MaxAngularSpeedRadPerSec is double maxAng)
        {
            double rate = omega.Length;
            if (rate > maxAng && rate > 1e-12)
                omega = omega * (maxAng / rate);
        }

        return state with
        {
            LinearVelocityWorldMps = vel,
            AngularVelocityBodyRadPerSec = omega
        };
    }
}

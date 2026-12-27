using System;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Core;

/// <summary>
/// Full 6-DoF rigid-body kinematic and dynamic state in pure SI units:
/// - PositionWorldM: world-frame position [m]
/// - Orientation: unit quaternion mapping body frame -> world frame
/// - LinearVelocityWorldMps: world-frame linear velocity [m/s]
/// - AngularVelocityBodyRadPerSec: body-frame angular velocity [rad/s]
/// </summary>
public readonly record struct RigidBody6DofState(
    Vec3 PositionWorldM,
    Orientation Orientation,
    Vec3 LinearVelocityWorldMps,
    Vec3 AngularVelocityBodyRadPerSec)
{
    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;

    public static RigidBody6DofState Zero => new(
        Vec3.Zero,
        Orientation.Zero,
        Vec3.Zero,
        Vec3.Zero);

    public Vec3 LinearVelocityBodyMps => Orientation.WorldToBody(LinearVelocityWorldMps);

    public bool IsFinite =>
        IsFiniteVec(PositionWorldM) &&
        Orientation.IsFinite &&
        IsFiniteVec(LinearVelocityWorldMps) &&
        IsFiniteVec(AngularVelocityBodyRadPerSec);

    public void Validate(string paramName = "state")
    {
        if (!IsFinite)
            throw new ArgumentException("RigidBody6DofState contains non-finite values.", paramName);

        double qNormSq = (Orientation.Qw * Orientation.Qw)
            + (Orientation.Qx * Orientation.Qx)
            + (Orientation.Qy * Orientation.Qy)
            + (Orientation.Qz * Orientation.Qz);

        if (!double.IsFinite(qNormSq) || qNormSq < 1e-12)
            throw new ArgumentException("RigidBody6DofState orientation quaternion has degenerate norm.", paramName);
    }

    public double TranslationalKineticEnergyJ(double massKg)
    {
        double vSq = Vec3.Dot(LinearVelocityWorldMps, LinearVelocityWorldMps);
        return 0.5 * massKg * vSq;
    }

    public double RotationalKineticEnergyJ(in InertiaTensor3x3 inertiaBody)
        => inertiaBody.RotationalKineticEnergyJ(AngularVelocityBodyRadPerSec);

    public double TotalKineticEnergyJ(RigidBody6DofParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (!parameters.HasAddedMass)
            return TranslationalKineticEnergyJ(parameters.MassKg) + RotationalKineticEnergyJ(parameters.InertiaBody);

        var vb = LinearVelocityBodyMps;
        double mx = parameters.MassKg + parameters.AddedMassBodyKg.X;
        double my = parameters.MassKg + parameters.AddedMassBodyKg.Y;
        double mz = parameters.MassKg + parameters.AddedMassBodyKg.Z;
        double tTrans = 0.5 * ((mx * vb.X * vb.X) + (my * vb.Y * vb.Y) + (mz * vb.Z * vb.Z));
        return tTrans + RotationalKineticEnergyJ(parameters.InertiaBody);
    }

    public Vec3 AngularMomentumBodyNms(in InertiaTensor3x3 inertiaBody)
        => inertiaBody.Multiply(AngularVelocityBodyRadPerSec);

    public Vec3 AngularMomentumWorldNms(in InertiaTensor3x3 inertiaBody)
        => Orientation.BodyToWorld(AngularMomentumBodyNms(inertiaBody));

    public VehicleState ToVehicleState(Wrench6Dof appliedWrench = default) => new(
        Position: PositionWorldM,
        Orientation: Orientation,
        LinearVelocity: LinearVelocityWorldMps,
        AngularVelocity: AngularVelocityBodyRadPerSec * RadToDeg,
        LinearForce: appliedWrench.ForceWorldN,
        AngularTorque: appliedWrench.TorqueBodyNm);

    public static RigidBody6DofState FromVehicleState(VehicleState vehicleState)
    {
        var state = new RigidBody6DofState(
            PositionWorldM: vehicleState.Position,
            Orientation: vehicleState.Orientation,
            LinearVelocityWorldMps: vehicleState.LinearVelocity,
            AngularVelocityBodyRadPerSec: vehicleState.AngularVelocity * DegToRad);
        state.Validate(nameof(vehicleState));
        return state;
    }

    private static bool IsFiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

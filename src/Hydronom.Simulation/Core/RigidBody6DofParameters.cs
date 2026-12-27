using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Views;

namespace Hydronom.Simulation.Core;

/// <summary>
/// Immutable physical parameters for a 6-DoF rigid body in SI units.
/// Can be constructed directly for analytical experiments or projected from <see cref="VehicleDigitalTwinView"/>
/// without any hardware pin or channel dependencies.
/// </summary>
public sealed record RigidBody6DofParameters(
    double MassKg,
    InertiaTensor3x3 InertiaBody,
    Vec3 CenterOfMassBodyM = default,
    Vec3 AddedMassBodyKg = default,
    double? MaxLinearSpeedMps = null,
    double? MaxAngularSpeedRadPerSec = null)
{
    public InertiaTensor3x3 InverseInertiaBody { get; } = ComputeValidatedInverse(InertiaBody);

    public bool HasAddedMass =>
        AddedMassBodyKg.X > 0.0 ||
        AddedMassBodyKg.Y > 0.0 ||
        AddedMassBodyKg.Z > 0.0;

    public static RigidBody6DofParameters FromDigitalTwinView(
        VehicleDigitalTwinView digitalTwin,
        bool includeAddedMass = false,
        bool enforceSpeedCaps = false)
    {
        ArgumentNullException.ThrowIfNull(digitalTwin);

        var addedMass = includeAddedMass && digitalTwin.Hydrodynamics.Enabled
            ? new Vec3(
                digitalTwin.Hydrodynamics.AddedMassSurgeKg,
                digitalTwin.Hydrodynamics.AddedMassSwayKg,
                digitalTwin.Hydrodynamics.AddedMassHeaveKg)
            : Vec3.Zero;

        double? maxLin = enforceSpeedCaps && digitalTwin.Simulation.MaxSimulationSpeedMps > 0.0
            ? digitalTwin.Simulation.MaxSimulationSpeedMps
            : null;

        double? maxAng = enforceSpeedCaps && digitalTwin.Simulation.MaxSimulationAngularSpeedDegps > 0.0
            ? digitalTwin.Simulation.MaxSimulationAngularSpeedDegps * (Math.PI / 180.0)
            : null;

        var parameters = new RigidBody6DofParameters(
            MassKg: digitalTwin.MassKg,
            InertiaBody: InertiaTensor3x3.FromDiagonal(digitalTwin.InertiaKgM2),
            CenterOfMassBodyM: digitalTwin.CenterOfMassM,
            AddedMassBodyKg: addedMass,
            MaxLinearSpeedMps: maxLin,
            MaxAngularSpeedRadPerSec: maxAng);

        parameters.Validate();
        return parameters;
    }

    public void Validate()
    {
        if (!double.IsFinite(MassKg) || MassKg <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MassKg), MassKg, "Rigid-body mass must be finite and strictly positive [kg].");

        InertiaBody.Validate(nameof(InertiaBody));

        if (!IsFiniteVec(CenterOfMassBodyM))
            throw new ArgumentException("Center of mass must contain finite coordinates [m].", nameof(CenterOfMassBodyM));

        if (!IsFiniteVec(AddedMassBodyKg) || AddedMassBodyKg.X < 0.0 || AddedMassBodyKg.Y < 0.0 || AddedMassBodyKg.Z < 0.0)
            throw new ArgumentOutOfRangeException(nameof(AddedMassBodyKg), AddedMassBodyKg, "Added mass components must be finite and non-negative [kg].");

        if (MaxLinearSpeedMps is double maxLin && (!double.IsFinite(maxLin) || maxLin <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(MaxLinearSpeedMps), maxLin, "MaxLinearSpeedMps must be finite and strictly positive when specified.");

        if (MaxAngularSpeedRadPerSec is double maxAng && (!double.IsFinite(maxAng) || maxAng <= 0.0))
            throw new ArgumentOutOfRangeException(nameof(MaxAngularSpeedRadPerSec), maxAng, "MaxAngularSpeedRadPerSec must be finite and strictly positive when specified.");
    }

    private static InertiaTensor3x3 ComputeValidatedInverse(InertiaTensor3x3 inertia)
        => inertia.IsSymmetricPositiveDefinite ? inertia.Invert() : default;

    private static bool IsFiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

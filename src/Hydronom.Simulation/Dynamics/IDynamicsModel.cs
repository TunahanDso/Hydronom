using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Simulation.Core;

namespace Hydronom.Simulation.Dynamics;

/// <summary>
/// Read-only context supplied to <see cref="IDynamicsModel"/> at each integrator stage (e.g., RK4 k1..k4).
/// Models must be pure functions of this context to guarantee RK4 accuracy and deterministic replay.
/// </summary>
public readonly record struct DynamicsEvaluationContext(
    RigidBody6DofState State,
    RigidBody6DofParameters Parameters,
    VehicleDigitalTwinView? DigitalTwin,
    Wrench6Dof ExternalControlWrench,
    double SimulationTimeSec,
    long StepIndex);

/// <summary>
/// Platform-agnostic force/torque dynamics model evaluated at rigid-body integration stages.
/// </summary>
public interface IDynamicsModel
{
    string Name { get; }
    Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context);
}

/// <summary>
/// Passes through only the external control wrench (pure rigid-body baseline).
/// </summary>
public sealed class ExternalWrenchOnlyDynamicsModel : IDynamicsModel
{
    public static ExternalWrenchOnlyDynamicsModel Instance { get; } = new();

    public string Name => "ExternalWrenchOnly";

    public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context)
        => context.ExternalControlWrench;
}

/// <summary>
/// Superposes the external control wrench with zero or more deterministic force/torque contributor models.
/// </summary>
public sealed class CompositeDynamicsModel : IDynamicsModel
{
    private readonly IReadOnlyList<IDynamicsModel> _contributors;
    private readonly bool _includeExternalControlWrench;

    public CompositeDynamicsModel(
        IEnumerable<IDynamicsModel> contributors,
        bool includeExternalControlWrench = true,
        string? name = null)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        _contributors = contributors.Where(c => c is not null).ToArray();
        _includeExternalControlWrench = includeExternalControlWrench;
        Name = string.IsNullOrWhiteSpace(name) ? "CompositeDynamics" : name.Trim();
    }

    public string Name { get; }

    public IReadOnlyList<IDynamicsModel> Contributors => _contributors;

    public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context)
    {
        var total = _includeExternalControlWrench ? context.ExternalControlWrench : Wrench6Dof.Zero;
        for (int i = 0; i < _contributors.Count; i++)
        {
            var contribution = _contributors[i].ComputeWrench(in context);
            contribution.Validate(_contributors[i].Name);
            total += contribution;
        }

        return total;
    }
}

/// <summary>
/// Linear viscous damping model in body frame: F_drag_b = -C_lin ⊙ v_b, τ_drag_b = -C_ang ⊙ ω_b.
/// </summary>
public sealed class LinearDampingDynamicsModel : IDynamicsModel
{
    public LinearDampingDynamicsModel(Vec3 linearDampingNsPerM, Vec3 angularDampingNmsPerRad = default)
    {
        if (!IsNonNegativeFinite(linearDampingNsPerM))
            throw new ArgumentOutOfRangeException(nameof(linearDampingNsPerM), "Linear damping coefficients must be finite and non-negative.");
        if (!IsNonNegativeFinite(angularDampingNmsPerRad))
            throw new ArgumentOutOfRangeException(nameof(angularDampingNmsPerRad), "Angular damping coefficients must be finite and non-negative.");

        LinearDampingNsPerM = linearDampingNsPerM;
        AngularDampingNmsPerRad = angularDampingNmsPerRad;
    }

    public string Name => "LinearDamping";
    public Vec3 LinearDampingNsPerM { get; }
    public Vec3 AngularDampingNmsPerRad { get; }

    public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context)
    {
        var vb = context.State.LinearVelocityBodyMps;
        var wb = context.State.AngularVelocityBodyRadPerSec;

        var forceBody = new Vec3(
            -LinearDampingNsPerM.X * vb.X,
            -LinearDampingNsPerM.Y * vb.Y,
            -LinearDampingNsPerM.Z * vb.Z);

        var torqueBody = new Vec3(
            -AngularDampingNmsPerRad.X * wb.X,
            -AngularDampingNmsPerRad.Y * wb.Y,
            -AngularDampingNmsPerRad.Z * wb.Z);

        return Wrench6Dof.FromBodyWrench(forceBody, torqueBody, context.State.Orientation);
    }

    private static bool IsNonNegativeFinite(Vec3 v) =>
        double.IsFinite(v.X) && v.X >= 0.0 &&
        double.IsFinite(v.Y) && v.Y >= 0.0 &&
        double.IsFinite(v.Z) && v.Z >= 0.0;
}

/// <summary>
/// Uniform gravitational field model acting in world -Z (right-handed Z-up convention): F_g = (0, 0, -m·g).
/// </summary>
public sealed class GravityDynamicsModel : IDynamicsModel
{
    public const double StandardGravityMps2 = 9.80665;

    public GravityDynamicsModel(double gravityMps2 = StandardGravityMps2)
    {
        if (!double.IsFinite(gravityMps2) || gravityMps2 < 0.0)
            throw new ArgumentOutOfRangeException(nameof(gravityMps2), gravityMps2, "Gravity acceleration must be finite and non-negative.");
        GravityMps2 = gravityMps2;
    }

    public string Name => "Gravity";
    public double GravityMps2 { get; }

    public Wrench6Dof ComputeWrench(in DynamicsEvaluationContext context)
        => new(new Vec3(0.0, 0.0, -context.Parameters.MassKg * GravityMps2), Vec3.Zero);
}

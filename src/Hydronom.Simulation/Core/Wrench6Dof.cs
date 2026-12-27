using System;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Core;

/// <summary>
/// 6-DoF force and torque wrench:
/// - ForceWorldN: net linear force expressed in the inertial world frame [N]
/// - TorqueBodyNm: net angular torque expressed in the vehicle body frame about CoM [N·m]
/// </summary>
public readonly record struct Wrench6Dof(Vec3 ForceWorldN, Vec3 TorqueBodyNm)
{
    public static Wrench6Dof Zero => new(Vec3.Zero, Vec3.Zero);

    public bool IsFinite =>
        double.IsFinite(ForceWorldN.X) &&
        double.IsFinite(ForceWorldN.Y) &&
        double.IsFinite(ForceWorldN.Z) &&
        double.IsFinite(TorqueBodyNm.X) &&
        double.IsFinite(TorqueBodyNm.Y) &&
        double.IsFinite(TorqueBodyNm.Z);

    public static Wrench6Dof FromBodyWrench(Vec3 forceBodyN, Vec3 torqueBodyNm, Orientation orientation)
        => new(orientation.BodyToWorld(forceBodyN), torqueBodyNm);

    public static Wrench6Dof FromWorldForceAndTorque(Vec3 forceWorldN, Vec3 torqueWorldNm, Orientation orientation)
        => new(forceWorldN, orientation.WorldToBody(torqueWorldNm));

    public static Wrench6Dof operator +(Wrench6Dof a, Wrench6Dof b)
        => new(a.ForceWorldN + b.ForceWorldN, a.TorqueBodyNm + b.TorqueBodyNm);

    public static Wrench6Dof operator -(Wrench6Dof a, Wrench6Dof b)
        => new(a.ForceWorldN - b.ForceWorldN, a.TorqueBodyNm - b.TorqueBodyNm);

    public void Validate(string paramName = "wrench")
    {
        if (!IsFinite)
            throw new ArgumentException($"Wrench contains non-finite values: Force={ForceWorldN}, Torque={TorqueBodyNm}.", paramName);
    }
}

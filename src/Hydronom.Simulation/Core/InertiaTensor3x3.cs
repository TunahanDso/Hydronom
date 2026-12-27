using System;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Core;

/// <summary>
/// Symmetric 3x3 rigid-body inertia tensor expressed in the vehicle body frame [kg·m²].
///
/// Matrix layout:
///   [ Ixx  Ixy  Ixz ]
///   [ Ixy  Iyy  Iyz ]
///   [ Ixz  Iyz  Izz ]
/// </summary>
public readonly record struct InertiaTensor3x3(
    double Ixx,
    double Iyy,
    double Izz,
    double Ixy = 0.0,
    double Ixz = 0.0,
    double Iyz = 0.0)
{
    private const double MinDeterminant = 1e-18;

    public static InertiaTensor3x3 FromDiagonal(double ixx, double iyy, double izz)
        => new(ixx, iyy, izz, 0.0, 0.0, 0.0);

    public static InertiaTensor3x3 FromDiagonal(Vec3 diagonalKgM2)
        => new(diagonalKgM2.X, diagonalKgM2.Y, diagonalKgM2.Z, 0.0, 0.0, 0.0);

    public bool IsFinite =>
        double.IsFinite(Ixx) &&
        double.IsFinite(Iyy) &&
        double.IsFinite(Izz) &&
        double.IsFinite(Ixy) &&
        double.IsFinite(Ixz) &&
        double.IsFinite(Iyz);

    /// <summary>
    /// Evaluates Sylvester's criterion for strict symmetric positive-definiteness.
    /// </summary>
    public bool IsSymmetricPositiveDefinite
    {
        get
        {
            if (!IsFinite)
                return false;

            if (Ixx <= 0.0 || Iyy <= 0.0 || Izz <= 0.0)
                return false;

            double minor2 = (Ixx * Iyy) - (Ixy * Ixy);
            if (!double.IsFinite(minor2) || minor2 <= 0.0)
                return false;

            double det = Determinant;
            return double.IsFinite(det) && det > MinDeterminant;
        }
    }

    public double Determinant =>
        Ixx * (Iyy * Izz - Iyz * Iyz)
        - Ixy * (Ixy * Izz - Iyz * Ixz)
        + Ixz * (Ixy * Iyz - Iyy * Ixz);

    public void Validate(string paramName = "inertia")
    {
        if (!IsFinite)
            throw new ArgumentException("Inertia tensor contains non-finite elements.", paramName);

        if (!IsSymmetricPositiveDefinite)
            throw new ArgumentException(
                $"Inertia tensor must be symmetric positive-definite (Ixx={Ixx}, Iyy={Iyy}, Izz={Izz}, det={Determinant}).",
                paramName);
    }

    /// <summary>Computes I · v in body frame.</summary>
    public Vec3 Multiply(Vec3 v) => new(
        Ixx * v.X + Ixy * v.Y + Ixz * v.Z,
        Ixy * v.X + Iyy * v.Y + Iyz * v.Z,
        Ixz * v.X + Iyz * v.Y + Izz * v.Z);

    /// <summary>Computes I⁻¹ (exact symmetric 3x3 inverse).</summary>
    public InertiaTensor3x3 Invert()
    {
        Validate(nameof(InertiaTensor3x3));

        double c00 = (Iyy * Izz) - (Iyz * Iyz);
        double c11 = (Ixx * Izz) - (Ixz * Ixz);
        double c22 = (Ixx * Iyy) - (Ixy * Ixy);
        double c01 = (Ixz * Iyz) - (Ixy * Izz);
        double c02 = (Ixy * Iyz) - (Ixz * Iyy);
        double c12 = (Ixy * Ixz) - (Ixx * Iyz);

        double det = (Ixx * c00) + (Ixy * c01) + (Ixz * c02);
        if (!double.IsFinite(det) || det <= MinDeterminant)
            throw new InvalidOperationException($"Inertia tensor is singular or ill-conditioned (det={det}).");

        double invDet = 1.0 / det;
        return new InertiaTensor3x3(
            Ixx: c00 * invDet,
            Iyy: c11 * invDet,
            Izz: c22 * invDet,
            Ixy: c01 * invDet,
            Ixz: c02 * invDet,
            Iyz: c12 * invDet);
    }

    /// <summary>Solves I · x = rhs for x = I⁻¹ · rhs.</summary>
    public Vec3 Solve(Vec3 rhs) => Invert().Multiply(rhs);

    /// <summary>Rotational kinetic energy T_rot = 1/2 · ωᵀ · I · ω [J].</summary>
    public double RotationalKineticEnergyJ(Vec3 angularVelocityBodyRadPerSec)
    {
        var momentum = Multiply(angularVelocityBodyRadPerSec);
        return 0.5 * Vec3.Dot(angularVelocityBodyRadPerSec, momentum);
    }
}

using Hydronom.Core.Domain;

namespace Hydronom.Core.Coordinates;

/// <summary>
/// Explicit right-handed 3D coordinate axis conventions.
/// Hydronom forbids silent mixing between incompatible conventions (e.g. ENU vs NED, FLU vs FRD).
/// </summary>
public enum CoordinateConvention
{
    Unknown = 0,

    /// <summary>World right-handed: +X East, +Y North, +Z Up (Hydronom canonical map/odom).</summary>
    Enu = 1,

    /// <summary>Body/sensor right-handed: +X Forward, +Y Left, +Z Up (Hydronom canonical base_link).</summary>
    Flu = 2,

    /// <summary>World right-handed: +X North, +Y East, +Z Down.</summary>
    Ned = 3,

    /// <summary>Body/sensor right-handed: +X Forward, +Y Right, +Z Down.</summary>
    Frd = 4,

    /// <summary>Camera optical right-handed: +X Right, +Y Down, +Z Forward.</summary>
    Optical = 5
}

/// <summary>
/// Axis convention compatibility guards and explicit right-handed conversion transforms.
/// </summary>
public static class CoordinateConventionRules
{
    private static readonly double InvSqrt2 = 1.0 / Math.Sqrt(2.0);

    /// <summary>
    /// Exact right-handed 180° rotation about X: FLU (+X Fwd, +Y Left, +Z Up) <-> FRD (+X Fwd, +Y Right, +Z Down).
    /// Self-inverse (R = R^T, det = +1).
    /// </summary>
    public static RigidTransform3D FluToFrd { get; } =
        RigidTransform3D.FromTranslationAndQuaternion(Vec3.Zero, qw: 0.0, qx: 1.0, qy: 0.0, qz: 0.0);

    public static RigidTransform3D FrdToFlu => FluToFrd;

    /// <summary>
    /// Exact right-handed 180° rotation about axis (1/sqrt(2), 1/sqrt(2), 0):
    /// ENU (e, n, u) <-> NED (n, e, -u). Self-inverse (R = R^T, det = +1).
    /// </summary>
    public static RigidTransform3D EnuToNed { get; } =
        RigidTransform3D.FromTranslationAndQuaternion(Vec3.Zero, qw: 0.0, qx: InvSqrt2, qy: InvSqrt2, qz: 0.0);

    public static RigidTransform3D NedToEnu => EnuToNed;

    /// <summary>
    /// Exact right-handed transform mapping a point/vector expressed in Optical (+X Right, +Y Down, +Z Forward)
    /// into FLU (+X Forward, +Y Left, +Z Up): (x_opt, y_opt, z_opt) -> (z_opt, -x_opt, -y_opt).
    /// </summary>
    public static RigidTransform3D FluFromOptical { get; } =
        RigidTransform3D.FromTranslationAndQuaternion(Vec3.Zero, qw: 0.5, qx: -0.5, qy: 0.5, qz: -0.5);

    /// <summary>
    /// Exact right-handed transform mapping a point/vector expressed in FLU (+X Forward, +Y Left, +Z Up)
    /// into Optical (+X Right, +Y Down, +Z Forward): (x_flu, y_flu, z_flu) -> (-y_flu, -z_flu, x_flu).
    /// </summary>
    public static RigidTransform3D OpticalFromFlu { get; } = FluFromOptical.Inverse();

    public static bool IsDefinedRightHanded(CoordinateConvention convention) =>
        convention is CoordinateConvention.Enu
            or CoordinateConvention.Flu
            or CoordinateConvention.Ned
            or CoordinateConvention.Frd
            or CoordinateConvention.Optical;

    /// <summary>
    /// Returns true if two conventions belong to the same Z-axis handedness family
    /// (Z-up: ENU/FLU, Z-down: NED/FRD, or identical Optical/Unknown).
    /// Mixing Z-up with Z-down or Optical without an explicit convention conversion is rejected.
    /// </summary>
    public static bool AreDirectlyCompatible(CoordinateConvention a, CoordinateConvention b)
    {
        if (a == CoordinateConvention.Unknown || b == CoordinateConvention.Unknown)
        {
            return true;
        }

        if (a == b)
        {
            return true;
        }

        return (a, b) switch
        {
            (CoordinateConvention.Enu, CoordinateConvention.Flu) => true,
            (CoordinateConvention.Flu, CoordinateConvention.Enu) => true,
            (CoordinateConvention.Ned, CoordinateConvention.Frd) => true,
            (CoordinateConvention.Frd, CoordinateConvention.Ned) => true,
            _ => false
        };
    }
}

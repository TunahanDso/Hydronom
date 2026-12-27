using Hydronom.Core.Domain;

namespace Hydronom.Core.Coordinates;

/// <summary>
/// Canonical SI unit definitions and numeric validation helpers for Hydronom geometry and transforms.
///
/// Standard SI base/derived units across Hydronom.Core.Coordinates:
/// - Length / position: meter (m)
/// - Angle / rotation: radian (rad)
/// - Time: second (s)
/// - Linear velocity: meter per second (m/s)
/// - Angular velocity: radian per second (rad/s)
/// - Mass: kilogram (kg)
/// - Force: newton (N)
/// - Torque: newton-meter (N*m)
/// </summary>
public static class SiUnits
{
    public const string Meter = "m";
    public const string Radian = "rad";
    public const string Second = "s";
    public const string MeterPerSecond = "m/s";
    public const string RadianPerSecond = "rad/s";
    public const string Kilogram = "kg";
    public const string Newton = "N";
    public const string NewtonMeter = "N*m";

    public const double DegreesToRadiansFactor = Math.PI / 180.0;
    public const double RadiansToDegreesFactor = 180.0 / Math.PI;
    public const double StandardGravityMps2 = 9.80665;

    /// <summary>
    /// Hydronom canonical world/map/odom right-handed convention:
    /// +X East, +Y North, +Z Up (depth = max(0, -Z)).
    /// </summary>
    public const CoordinateConvention CanonicalWorldConvention = CoordinateConvention.Enu;

    /// <summary>
    /// Hydronom canonical vehicle body (base_link) right-handed convention:
    /// +X Forward, +Y Left, +Z Up (aligned with Orientation.BodyToWorld and CCW +yaw about +Z).
    /// </summary>
    public const CoordinateConvention CanonicalBodyConvention = CoordinateConvention.Flu;

    public static double DegreesToRadians(double degrees, string paramName = "degrees")
    {
        EnsureFinite(degrees, paramName);
        return degrees * DegreesToRadiansFactor;
    }

    public static double RadiansToDegrees(double radians, string paramName = "radians")
    {
        EnsureFinite(radians, paramName);
        return radians * RadiansToDegreesFactor;
    }

    public static void EnsureFinite(double value, string paramName)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException($"Value must be finite (not NaN or Infinity), got '{value}'.", paramName);
        }
    }

    public static void EnsureFinite(Vec3 vector, string paramName)
    {
        if (!double.IsFinite(vector.X) || !double.IsFinite(vector.Y) || !double.IsFinite(vector.Z))
        {
            throw new ArgumentException(
                $"Vector components must be finite, got ({vector.X}, {vector.Y}, {vector.Z}).",
                paramName);
        }
    }

    public static void EnsurePositiveFinite(double value, string paramName)
    {
        if (!double.IsFinite(value) || value <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                $"Value must be finite and strictly positive, got '{value}'.");
        }
    }
}

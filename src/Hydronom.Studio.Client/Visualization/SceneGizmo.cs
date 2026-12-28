using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Visualization;

public sealed record SceneRay(Vector3SiV1 Origin, Vector3SiV1 Direction);

/// <summary>Handles for moving along, or turning around, three axes.</summary>
/// <param name="Axes">Three unit vectors in the world.</param>
public sealed record SceneGizmo(Vector3SiV1 Origin, IReadOnlyList<Vector3SiV1> Axes, double LengthM, bool Turns);

/// <summary>A measured line in the picture.</summary>
public sealed record SceneMark(Vector3SiV1 From, Vector3SiV1 To, string Label);

/// <summary>Geometry of the gizmo. Rotations use the convention of the Runtime: yaw about Z, then pitch about Y, then roll about X.</summary>
public static class GizmoMath
{
    public static double Dot(Vector3SiV1 a, Vector3SiV1 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static Vector3SiV1 Cross(Vector3SiV1 a, Vector3SiV1 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static Vector3SiV1 Add(Vector3SiV1 a, Vector3SiV1 b, double k = 1) => new(a.X + b.X * k, a.Y + b.Y * k, a.Z + b.Z * k);
    public static double Length(Vector3SiV1 v) => Math.Sqrt(Dot(v, v));
    public static Vector3SiV1 Unit(Vector3SiV1 v) => Length(v) is > 1e-12 and var n ? new(v.X / n, v.Y / n, v.Z / n) : new(1, 0, 0);

    /// <summary>Place on the axis that is nearest to the line of sight. Null when one looks along the axis.</summary>
    public static double? AlongAxis(SceneRay ray, Vector3SiV1 origin, Vector3SiV1 axis)
    {
        double b = Dot(axis, ray.Direction), span = 1 - b * b;
        if (span < 1e-3) return null;
        var w = Add(origin, ray.Origin, -1);
        return (b * Dot(ray.Direction, w) - Dot(axis, w)) / span;
    }

    /// <summary>Angle in degrees of the point where the line of sight meets the plane across the axis. Null when the plane is seen from its edge.</summary>
    public static double? AngleAround(SceneRay ray, Vector3SiV1 origin, Vector3SiV1 axis)
    {
        double across = Dot(axis, ray.Direction);
        if (Math.Abs(across) < 0.05) return null;
        var p = Add(Add(ray.Origin, ray.Direction, Dot(axis, Add(origin, ray.Origin, -1)) / across), origin, -1);
        var (u, v) = Across(axis);
        return Math.Atan2(Dot(p, v), Dot(p, u)) * 180 / Math.PI;
    }

    /// <summary>Two unit vectors that complete the axis to a right-handed frame.</summary>
    public static (Vector3SiV1 U, Vector3SiV1 V) Across(Vector3SiV1 axis)
    {
        var u = Unit(Cross(Math.Abs(axis.Z) < 0.9 ? new(0, 0, 1) : new(1, 0, 0), axis));
        return (u, Cross(axis, u));
    }

    public static Vector3SiV1 Turn(Vector3SiV1 v, Vector3SiV1 axis, double degrees)
    {
        var (s, c) = Math.SinCos(degrees * Math.PI / 180);
        return Add(Add(new(v.X * c, v.Y * c, v.Z * c), Cross(axis, v), s), axis, Dot(axis, v) * (1 - c));
    }

    /// <summary>The body axes of a mount with the given roll, pitch and yaw.</summary>
    public static Vector3SiV1[] Frame(Vector3SiV1 rollPitchYawDeg)
    {
        const double R = Math.PI / 180;
        var (sr, cr) = Math.SinCos(rollPitchYawDeg.X * R);
        var (sp, cp) = Math.SinCos(rollPitchYawDeg.Y * R);
        var (sy, cy) = Math.SinCos(rollPitchYawDeg.Z * R);
        return [new(cy * cp, sy * cp, -sp), new(cy * sp * sr - sy * cr, sy * sp * sr + cy * cr, cp * sr), new(cy * sp * cr + sy * sr, sy * sp * cr - cy * sr, cp * cr)];
    }

    public static Vector3SiV1 RollPitchYaw(IReadOnlyList<Vector3SiV1> frame)
    {
        const double D = 180 / Math.PI;
        double sp = Math.Clamp(-frame[0].Z, -1, 1), pitch = Math.Asin(sp) * D;
        // At 90 degrees of pitch, roll and yaw turn about the same axis. The whole turn is given to yaw.
        return Math.Abs(sp) > 1 - 1e-9 ? new(0, pitch, Math.Atan2(-frame[1].X, frame[1].Y) * D)
            : new(Math.Atan2(frame[1].Z, frame[2].Z) * D, pitch, Math.Atan2(frame[0].Y, frame[0].X) * D);
    }

    public static double Snap(double value, double step, int decimals = 3) => Math.Round(step > 0 ? Math.Round(value / step) * step : value, decimals);
}

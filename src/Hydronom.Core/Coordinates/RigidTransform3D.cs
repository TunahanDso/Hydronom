using Hydronom.Core.Domain;
using Hydronom.Core.State.Models;

namespace Hydronom.Core.Coordinates;

/// <summary>
/// Proper rigid 3D transformation in SE(3) expressed in SI units (meters, unit quaternion / radians).
///
/// Convention:
/// A transform T_target_source maps coordinates from the source frame into the target frame:
///   p_target = R_target_from_source * p_source + t_target_from_source
///   v_target = R_target_from_source * v_source
///
/// Rotation convention is mathematically identical to <see cref="Orientation"/>:
/// intrinsic Z-Y-X (yaw about +Z, pitch about +Y, roll about +X) right-handed quaternion rotation.
/// </summary>
public readonly record struct RigidTransform3D
{
    private const double MinQuaternionNorm = 1e-12;

    public Vec3 TranslationM { get; }
    public double Qw { get; }
    public double Qx { get; }
    public double Qy { get; }
    public double Qz { get; }

    public static RigidTransform3D Identity { get; } = new(Vec3.Zero, 1.0, 0.0, 0.0, 0.0);

    public bool IsFinite =>
        double.IsFinite(TranslationM.X) &&
        double.IsFinite(TranslationM.Y) &&
        double.IsFinite(TranslationM.Z) &&
        double.IsFinite(Qw) &&
        double.IsFinite(Qx) &&
        double.IsFinite(Qy) &&
        double.IsFinite(Qz);

    public bool IsValid
    {
        get
        {
            if (!IsFinite)
            {
                return false;
            }

            double normSq = Qw * Qw + Qx * Qx + Qy * Qy + Qz * Qz;
            return double.IsFinite(normSq) && Math.Abs(normSq - 1.0) <= 1e-9;
        }
    }

    private RigidTransform3D(Vec3 translationM, double qw, double qx, double qy, double qz)
    {
        TranslationM = translationM;
        Qw = qw;
        Qx = qx;
        Qy = qy;
        Qz = qz;
    }

    public static RigidTransform3D FromTranslation(Vec3 translationM)
    {
        SiUnits.EnsureFinite(translationM, nameof(translationM));
        return new RigidTransform3D(translationM, 1.0, 0.0, 0.0, 0.0);
    }

    public static RigidTransform3D FromTranslationAndQuaternion(
        Vec3 translationM,
        double qw,
        double qx,
        double qy,
        double qz)
    {
        SiUnits.EnsureFinite(translationM, nameof(translationM));
        SiUnits.EnsureFinite(qw, nameof(qw));
        SiUnits.EnsureFinite(qx, nameof(qx));
        SiUnits.EnsureFinite(qy, nameof(qy));
        SiUnits.EnsureFinite(qz, nameof(qz));

        double norm = Math.Sqrt(qw * qw + qx * qx + qy * qy + qz * qz);
        if (!double.IsFinite(norm) || norm < MinQuaternionNorm)
        {
            throw new ArgumentException(
                "Quaternion cannot be zero-length or non-finite.",
                nameof(qw));
        }

        return new RigidTransform3D(
            translationM,
            qw / norm,
            qx / norm,
            qy / norm,
            qz / norm);
    }

    /// <summary>
    /// Creates a rigid transform from translation [m] and intrinsic Z-Y-X Euler angles [rad],
    /// matching <see cref="Orientation.FromEuler(double, double, double)"/>.
    /// </summary>
    public static RigidTransform3D FromTranslationAndRpyRad(
        Vec3 translationM,
        double rollRad,
        double pitchRad,
        double yawRad)
    {
        SiUnits.EnsureFinite(translationM, nameof(translationM));
        SiUnits.EnsureFinite(rollRad, nameof(rollRad));
        SiUnits.EnsureFinite(pitchRad, nameof(pitchRad));
        SiUnits.EnsureFinite(yawRad, nameof(yawRad));

        double cy = Math.Cos(yawRad * 0.5);
        double sy = Math.Sin(yawRad * 0.5);
        double cp = Math.Cos(pitchRad * 0.5);
        double sp = Math.Sin(pitchRad * 0.5);
        double cr = Math.Cos(rollRad * 0.5);
        double sr = Math.Sin(rollRad * 0.5);

        double qw = cr * cp * cy + sr * sp * sy;
        double qx = sr * cp * cy - cr * sp * sy;
        double qy = cr * sp * cy + sr * cp * sy;
        double qz = cr * cp * sy - sr * sp * cy;

        return FromTranslationAndQuaternion(translationM, qw, qx, qy, qz);
    }

    public static RigidTransform3D FromTranslationAndRpyDeg(
        Vec3 translationM,
        double rollDeg,
        double pitchDeg,
        double yawDeg)
    {
        return FromTranslationAndRpyRad(
            translationM,
            SiUnits.DegreesToRadians(rollDeg, nameof(rollDeg)),
            SiUnits.DegreesToRadians(pitchDeg, nameof(pitchDeg)),
            SiUnits.DegreesToRadians(yawDeg, nameof(yawDeg)));
    }

    /// <summary>
    /// Creates a world-from-body rigid transform directly from position [m] and <see cref="Orientation"/>.
    /// </summary>
    public static RigidTransform3D FromOrientation(Vec3 translationM, Orientation orientation)
    {
        if (!orientation.IsFinite)
        {
            throw new ArgumentException("Orientation contains non-finite values.", nameof(orientation));
        }

        return FromTranslationAndQuaternion(
            translationM,
            orientation.Qw,
            orientation.Qx,
            orientation.Qy,
            orientation.Qz);
    }

    /// <summary>
    /// Creates a world-from-base_link rigid transform from operational pose (and optional roll/pitch attitude).
    /// </summary>
    public static RigidTransform3D FromVehiclePose(VehiclePose pose, VehicleAttitude? attitude = null)
    {
        if (!pose.IsFinite)
        {
            throw new ArgumentException("VehiclePose contains non-finite values.", nameof(pose));
        }

        double rollDeg = 0.0;
        double pitchDeg = 0.0;
        if (attitude is { } att)
        {
            if (!att.IsFinite)
            {
                throw new ArgumentException("VehicleAttitude contains non-finite values.", nameof(attitude));
            }

            rollDeg = att.RollDeg;
            pitchDeg = att.PitchDeg;
        }

        return FromTranslationAndRpyDeg(
            new Vec3(pose.X, pose.Y, pose.Z),
            rollDeg,
            pitchDeg,
            pose.YawDeg);
    }

    public Orientation ToOrientation()
    {
        EnsureValid();
        return new Orientation(Qw, Qx, Qy, Qz, fromQuaternion: true);
    }

    public (double RollRad, double PitchRad, double YawRad) ToRpyRad()
    {
        EnsureValid();

        double sinrCosp = 2.0 * (Qw * Qx + Qy * Qz);
        double cosrCosp = 1.0 - 2.0 * (Qx * Qx + Qy * Qy);
        double roll = Math.Atan2(sinrCosp, cosrCosp);

        double sinp = 2.0 * (Qw * Qy - Qz * Qx);
        double pitch = Math.Abs(sinp) >= 1.0
            ? Math.CopySign(Math.PI * 0.5, sinp)
            : Math.Asin(sinp);

        double sinyCosp = 2.0 * (Qw * Qz + Qx * Qy);
        double cosyCosp = 1.0 - 2.0 * (Qy * Qy + Qz * Qz);
        double yaw = Math.Atan2(sinyCosp, cosyCosp);

        return (roll, pitch, yaw);
    }

    /// <summary>
    /// Transforms a 3D point [m] from the source frame into the target frame: p_target = R * p_source + t.
    /// </summary>
    public Vec3 TransformPoint(Vec3 pointInSourceM)
    {
        EnsureValid();
        SiUnits.EnsureFinite(pointInSourceM, nameof(pointInSourceM));
        var rotated = RotateVectorUnchecked(Qw, Qx, Qy, Qz, pointInSourceM);
        return rotated + TranslationM;
    }

    /// <summary>
    /// Rotates a free 3D vector (e.g. velocity, acceleration, force, direction) without applying translation: v_target = R * v_source.
    /// </summary>
    public Vec3 TransformVector(Vec3 vectorInSource)
    {
        EnsureValid();
        SiUnits.EnsureFinite(vectorInSource, nameof(vectorInSource));
        return RotateVectorUnchecked(Qw, Qx, Qy, Qz, vectorInSource);
    }

    /// <summary>
    /// Exact SE(3) inverse: T^{-1} = (R^T, -R^T * t).
    /// </summary>
    public RigidTransform3D Inverse()
    {
        EnsureValid();
        var invT = RotateVectorUnchecked(Qw, -Qx, -Qy, -Qz, TranslationM) * -1.0;
        return FromTranslationAndQuaternion(invT, Qw, -Qx, -Qy, -Qz);
    }

    /// <summary>
    /// Exact SE(3) composition: (T_A_B).Compose(T_B_C) = T_A_C.
    /// </summary>
    public RigidTransform3D Compose(RigidTransform3D right)
    {
        EnsureValid();
        right.EnsureValid();

        var composedTranslation = TranslationM + RotateVectorUnchecked(Qw, Qx, Qy, Qz, right.TranslationM);

        double qw = Qw * right.Qw - Qx * right.Qx - Qy * right.Qy - Qz * right.Qz;
        double qx = Qw * right.Qx + Qx * right.Qw + Qy * right.Qz - Qz * right.Qy;
        double qy = Qw * right.Qy - Qx * right.Qz + Qy * right.Qw + Qz * right.Qx;
        double qz = Qw * right.Qz + Qx * right.Qy - Qy * right.Qx + Qz * right.Qw;

        return FromTranslationAndQuaternion(composedTranslation, qw, qx, qy, qz);
    }

    public static RigidTransform3D operator *(RigidTransform3D left, RigidTransform3D right) =>
        left.Compose(right);

    /// <summary>
    /// Geodesic rotational distance in SI radians within [0, pi], invariant to quaternion sign double-cover (q == -q).
    /// </summary>
    public double AngularDistanceRad(RigidTransform3D other)
    {
        EnsureValid();
        other.EnsureValid();

        double dot = Math.Abs(Qw * other.Qw + Qx * other.Qx + Qy * other.Qy + Qz * other.Qz);
        double clamped = Math.Clamp(dot, 0.0, 1.0);
        return 2.0 * Math.Acos(clamped);
    }

    public bool IsApproximatelyEqual(
        RigidTransform3D other,
        double translationToleranceM = 1e-12,
        double angularToleranceRad = 1e-12)
    {
        if (!IsValid || !other.IsValid)
        {
            return false;
        }

        return (TranslationM - other.TranslationM).Length <= translationToleranceM &&
               AngularDistanceRad(other) <= angularToleranceRad;
    }

    private void EnsureValid()
    {
        if (!IsValid)
        {
            throw new InvalidOperationException(
                "RigidTransform3D is uninitialized or invalid (default struct cannot be used as a valid transform; use RigidTransform3D.Identity).");
        }
    }

    private static Vec3 RotateVectorUnchecked(double qw, double qx, double qy, double qz, Vec3 v)
    {
        double tx = 2.0 * (qy * v.Z - qz * v.Y);
        double ty = 2.0 * (qz * v.X - qx * v.Z);
        double tz = 2.0 * (qx * v.Y - qy * v.X);

        double cx = qy * tz - qz * ty;
        double cy = qz * tx - qx * tz;
        double cz = qx * ty - qy * tx;

        return new Vec3(
            v.X + qw * tx + cx,
            v.Y + qw * ty + cy,
            v.Z + qw * tz + cz);
    }
}

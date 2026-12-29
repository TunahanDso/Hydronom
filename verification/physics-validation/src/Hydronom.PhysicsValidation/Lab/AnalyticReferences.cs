namespace Hydronom.PhysicsValidation;

/// <summary>
/// Independent closed-form references. These functions never call Hydronom
/// production integrators, drag helpers, or family dynamics models.
/// </summary>
public static class AnalyticReferences
{
    public const double StandardGravityMps2 = 9.80665;

    public static double ConstantForceVelocity(double forceN, double massKg, double timeSec, double v0 = 0.0)
        => v0 + (forceN / massKg) * timeSec;

    public static double ConstantForcePosition(double forceN, double massKg, double timeSec, double x0 = 0.0, double v0 = 0.0)
        => x0 + v0 * timeSec + 0.5 * (forceN / massKg) * timeSec * timeSec;

    public static double ConstantTorqueOmega(double torqueNm, double inertiaKgM2, double timeSec, double omega0 = 0.0)
        => omega0 + (torqueNm / inertiaKgM2) * timeSec;

    public static double ConstantTorqueAngle(double torqueNm, double inertiaKgM2, double timeSec, double theta0 = 0.0, double omega0 = 0.0)
        => theta0 + omega0 * timeSec + 0.5 * (torqueNm / inertiaKgM2) * timeSec * timeSec;

    public static double FreeFallVelocity(double timeSec, double vz0 = 0.0, double g = StandardGravityMps2)
        => vz0 - g * timeSec;

    public static double FreeFallPosition(double timeSec, double z0 = 0.0, double vz0 = 0.0, double g = StandardGravityMps2)
        => z0 + vz0 * timeSec - 0.5 * g * timeSec * timeSec;

    public static double LinearDragTerminalVelocity(double forceN, double linearDragNsPerM)
        => forceN / linearDragNsPerM;

    public static double QuadraticDragTerminalVelocity(double forceN, double quadraticDrag)
        => Math.Sqrt(forceN / quadraticDrag);

    public static double MixedDragTerminalVelocity(double forceN, double linearDrag, double quadraticDrag)
    {
        if (quadraticDrag <= 0.0)
            return LinearDragTerminalVelocity(forceN, linearDrag);
        // c v + c2 v^2 = F, v > 0
        double disc = linearDrag * linearDrag + 4.0 * quadraticDrag * forceN;
        return (-linearDrag + Math.Sqrt(disc)) / (2.0 * quadraticDrag);
    }

    public static double LinearDragVelocity(double timeSec, double massKg, double linearDrag, double forceN, double v0 = 0.0)
    {
        if (linearDrag <= 0.0)
            return ConstantForceVelocity(forceN, massKg, timeSec, v0);
        double vInf = forceN / linearDrag;
        return vInf + (v0 - vInf) * Math.Exp(-linearDrag * timeSec / massKg);
    }

    public static double LinearDragForcedPositionZ(double timeSec, double massKg, double linearDrag, double forceZ, double z0, double vz0)
        => LinearDragPosition(timeSec, massKg, linearDrag, forceZ, z0, vz0);

    public static double LinearDragPosition(double timeSec, double massKg, double linearDrag, double forceN, double x0 = 0.0, double v0 = 0.0)
    {
        if (linearDrag <= 0.0)
            return ConstantForcePosition(forceN, massKg, timeSec, x0, v0);
        double vInf = forceN / linearDrag;
        double tau = massKg / linearDrag;
        return x0 + vInf * timeSec + (v0 - vInf) * tau * (1.0 - Math.Exp(-timeSec / tau));
    }

    public static double QuadraticDragCoastVelocity(double timeSec, double massKg, double quadraticDrag, double v0)
    {
        if (Math.Abs(v0) < 1e-15)
            return 0.0;
        double sign = Math.Sign(v0);
        double speed = Math.Abs(v0) / (1.0 + (quadraticDrag / massKg) * Math.Abs(v0) * timeSec);
        return sign * speed;
    }

    public static double QuadraticDragThrustVelocity(double timeSec, double massKg, double quadraticDrag, double forceN, double v0 = 0.0)
    {
        if (forceN <= 0.0)
            return QuadraticDragCoastVelocity(timeSec, massKg, quadraticDrag, v0);
        double vt = QuadraticDragTerminalVelocity(forceN, quadraticDrag);
        double k = quadraticDrag * vt / massKg;
        double clamped = Math.Clamp(v0 / vt, -0.999999, 0.999999);
        return vt * Math.Tanh(k * timeSec + Atanh(clamped));
    }

    public static double BuoyancyNetForceN(double massKg, double volumeM3, double densityKgM3, double g = StandardGravityMps2)
        => (densityKgM3 * volumeM3 - massKg) * g;

    public static double NeutralVolumeM3(double massKg, double densityKgM3)
        => massKg / densityKgM3;

    public static double HydrostaticRestoringMomentNm(double densityKgM3, double volumeM3, double gmM, double heelRad, double g = StandardGravityMps2)
        => -densityKgM3 * volumeM3 * g * gmM * Math.Sin(heelRad);

    public static double RelativeSpeed(double vehicleSpeed, double currentSpeed)
        => vehicleSpeed - currentSpeed;

    public static double TranslationalKineticEnergyJ(double massKg, double speedMps)
        => 0.5 * massKg * speedMps * speedMps;

    public static double RotationalKineticEnergyJ(double inertia, double omegaRadPerSec)
        => 0.5 * inertia * omegaRadPerSec * omegaRadPerSec;

    public static double LinearMomentum(double massKg, double velocity)
        => massKg * velocity;

    public static double QuaternionNorm(double w, double x, double y, double z)
        => Math.Sqrt(w * w + x * x + y * y + z * z);

    public static (double X, double Y) RotateYaw(double x, double y, double yawRad)
    {
        double c = Math.Cos(yawRad);
        double s = Math.Sin(yawRad);
        return (c * x - s * y, s * x + c * y);
    }

    public static double ApparentWindSpeed(double windX, double windY, double boatVx, double boatVy)
    {
        double ax = windX - boatVx;
        double ay = windY - boatVy;
        return Math.Sqrt(ax * ax + ay * ay);
    }

    public static double SlopeParallelForceN(double massKg, double slopeRad, double g = StandardGravityMps2)
        => massKg * g * Math.Sin(slopeRad);

    public static double SlopeNormalForceN(double massKg, double slopeRad, double g = StandardGravityMps2)
        => massKg * g * Math.Cos(slopeRad);

    public static bool HoldsOnSlope(double slopeRad, double frictionMu)
        => Math.Tan(Math.Abs(slopeRad)) < frictionMu;

    public static double HoverThrustN(double massKg, double g = StandardGravityMps2)
        => massKg * g;

    public static double SemiImplicitEulerPositionLead(double accel, double dt, double duration)
        => 0.5 * accel * dt * duration;

    public static double IntegrateVerticalDisplacement(
        double durationSec,
        double massKg,
        double netForceN,
        double linearDrag,
        double quadraticDrag,
        double dtSec = 0.0005)
    {
        double z = 0.0;
        double v = 0.0;
        int n = Math.Max(1, (int)Math.Round(durationSec / dtSec));
        double dt = durationSec / n;
        for (int i = 0; i < n; i++)
        {
            double Acc(double speed)
            {
                double drag = linearDrag * speed + quadraticDrag * speed * Math.Abs(speed);
                return (netForceN - drag) / massKg;
            }

            double k1v = Acc(v);
            double k1z = v;
            double k2v = Acc(v + 0.5 * dt * k1v);
            double k2z = v + 0.5 * dt * k1v;
            double k3v = Acc(v + 0.5 * dt * k2v);
            double k3z = v + 0.5 * dt * k2v;
            double k4v = Acc(v + dt * k3v);
            double k4z = v + dt * k3v;
            v += dt * (k1v + 2 * k2v + 2 * k3v + k4v) / 6.0;
            z += dt * (k1z + 2 * k2z + 2 * k3z + k4z) / 6.0;
        }
        return z;
    }

    public static double SemiImplicitEulerPosition(double forceN, double massKg, double dt, double duration)
    {
        int n = Math.Max(1, (int)Math.Round(duration / dt));
        double a = forceN / massKg;
        return a * dt * dt * n * (n + 1) / 2.0;
    }

    public static double ObservedOrder(double errorCoarse, double errorFine)
    {
        if (errorCoarse <= 0.0 || errorFine <= 0.0)
            return double.NaN;
        return Math.Log(errorCoarse / errorFine) / Math.Log(2.0);
    }

    private static double Atanh(double x)
        => 0.5 * Math.Log((1.0 + x) / (1.0 - x));
}

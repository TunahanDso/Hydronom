using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Simulation.Core;

namespace Hydronom.Simulation.Dynamics;

/// <summary>
/// Physical parameters of a wind-propelled autonomous sailboat (HYD-Y01).
/// Zero auxiliary motor force is produced unless explicitly fitted and active.
/// </summary>
public sealed record SailboatPhysicalSpec(
    double MassKg,
    double SailAreaM2,
    double KeelAreaM2,
    double RudderAreaM2,
    double RudderLeverArmM,
    double MetacentricHeightM,
    double NoGoHalfAngleDeg,
    double AirDensityKgM3,
    double WaterDensityKgM3,
    double HullSurgeDragLinear,
    double HullSurgeDragQuad,
    double HullSwayDragQuad,
    bool HasAuxiliaryMotor)
{
    public static SailboatPhysicalSpec FromProfile(VehicleProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        double ParseTag(string key, double fallback)
        {
            if (profile.Physical.Tags.TryGetValue(key, out var raw) &&
                double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var val) &&
                double.IsFinite(val) && val > 0.0)
            {
                return val;
            }

            return fallback;
        }

        return new SailboatPhysicalSpec(
            MassKg: profile.Physical.Mass.MassKg,
            SailAreaM2: ParseTag("sailAreaM2", 1.65),
            KeelAreaM2: ParseTag("keelAreaM2", 0.24),
            RudderAreaM2: 0.065,
            RudderLeverArmM: 1.12,
            MetacentricHeightM: ParseTag("metacentricHeightM", 0.34),
            NoGoHalfAngleDeg: ParseTag("noGoHalfAngleDeg", 40.0),
            AirDensityKgM3: 1.225,
            WaterDensityKgM3: 1025.0,
            HullSurgeDragLinear: profile.Physical.Hydrodynamics?.LinearDrag.X ?? 8.0,
            HullSurgeDragQuad: profile.Physical.Hydrodynamics?.QuadraticDrag.X ?? 14.0,
            HullSwayDragQuad: profile.Physical.Hydrodynamics?.QuadraticDrag.Y ?? 140.0,
            HasAuxiliaryMotor: profile.Actuation.HasAnyActiveThruster);
    }
}

public sealed record SailboatDynamicsEvaluation(
    Wrench6Dof WrenchWorld,
    Vec3 ApparentWindWorldMps,
    double ApparentWindSpeedMps,
    double TrueWindAngleDeg,
    double ApparentWindAngleDeg,
    bool InNoGoZone,
    double SailDriveForceBodyN,
    double SailHeelForceBodyN,
    double KeelLateralForceBodyN,
    double RudderYawTorqueNm,
    double EquilibriumHeelAngleDeg,
    double PolarTargetSpeedMps,
    double HullSurgeDragBodyN = 0.0,
    double HydroDragPowerLossW = 0.0,
    double RollTorqueBodyNm = 0.0,
    double LeewayAngleDeg = 0.0);

/// <summary>
/// Wind-propelled sailboat dynamics model coupling apparent wind, polar performance table,
/// no-go dead-zone, keel lateral resistance, heel equilibrium, and hydrodynamic rudder yaw (HYD-Y01).
/// Strictly produces ZERO fake motor propulsion when true wind speed is zero.
/// </summary>
public sealed class SailboatDynamicsModel
{
    public const double GravityMps2 = 9.80665;

    public SailboatPhysicalSpec Spec { get; }

    public SailboatDynamicsModel(SailboatPhysicalSpec spec)
    {
        Spec = spec ?? throw new ArgumentNullException(nameof(spec));
    }

    /// <summary>
    /// Interpolates polar speed ratio (boatSpeed / trueWindSpeed) from True Wind Angle (0..180 deg).
    /// Inside the no-go zone (|TWA| &lt; NoGoHalfAngleDeg), polar forward drive is strictly 0.
    /// </summary>
    public double EvaluatePolarSpeedFactor(double absTrueWindAngleDeg)
    {
        double a = Math.Clamp(absTrueWindAngleDeg, 0.0, 180.0);
        if (a < Spec.NoGoHalfAngleDeg)
        {
            return 0.0;
        }

        // Smooth piecewise polar curve typical of a 2.4 m displacement autonomous sailboat.
        // 40° close-hauled -> 0.28, 60° close reach -> 0.42, 90° beam reach -> 0.52,
        // 135° broad reach -> 0.48, 180° dead run -> 0.36
        (double Angle, double Ratio)[] table =
        {
            (Spec.NoGoHalfAngleDeg, 0.28),
            (60.0, 0.42),
            (90.0, 0.52),
            (135.0, 0.48),
            (180.0, 0.36)
        };

        for (int i = 0; i < table.Length - 1; i++)
        {
            if (a >= table[i].Angle && a <= table[i + 1].Angle)
            {
                double frac = (a - table[i].Angle) / (table[i + 1].Angle - table[i].Angle);
                return table[i].Ratio + frac * (table[i + 1].Ratio - table[i].Ratio);
            }
        }

        return table[^1].Ratio;
    }

    /// <summary>
    /// Computes 6-DOF sailboat hydrodynamic &amp; aerodynamic forces.
    /// <paramref name="trueWindVelocityWorldMps"/> is the velocity vector of the moving air mass in world ENU
    /// (e.g., wind blowing FROM North TOWARD South is (0, -6, 0)).
    /// </summary>
    public SailboatDynamicsEvaluation ComputeWrench(
        RigidBody6DofState state,
        Vec3 trueWindVelocityWorldMps,
        double sailTrimAngleDeg,
        double rudderDeflectionDeg,
        Vec3 waterCurrentWorldMps = default,
        bool includeRollHeelTorque = false)
    {
        double yawRad = state.Orientation.YawDeg * (Math.PI / 180.0);
        double cosY = Math.Cos(yawRad);
        double sinY = Math.Sin(yawRad);

        // Boat water-relative linear velocity in body FLU frame (X forward, Y port/left).
        double vRelWorldX = state.LinearVelocityWorldMps.X - waterCurrentWorldMps.X;
        double vRelWorldY = state.LinearVelocityWorldMps.Y - waterCurrentWorldMps.Y;
        double vSurge = vRelWorldX * cosY + vRelWorldY * sinY;
        double vSway = -vRelWorldX * sinY + vRelWorldY * cosY;

        // Apparent wind velocity vector = true wind velocity - boat ground velocity.
        Vec3 apparentWindWorld = new(
            trueWindVelocityWorldMps.X - state.LinearVelocityWorldMps.X,
            trueWindVelocityWorldMps.Y - state.LinearVelocityWorldMps.Y,
            0.0);
        double trueWindSpeed = Math.Sqrt(
            trueWindVelocityWorldMps.X * trueWindVelocityWorldMps.X +
            trueWindVelocityWorldMps.Y * trueWindVelocityWorldMps.Y);
        double apparentWindSpeed = Math.Sqrt(
            apparentWindWorld.X * apparentWindWorld.X +
            apparentWindWorld.Y * apparentWindWorld.Y);

        // Wind-from direction in world frame is -windVelocity; express in body frame to get TWA / AWA.
        double twaDeg = 180.0;
        if (trueWindSpeed > 1e-6)
        {
            double windFromX = -trueWindVelocityWorldMps.X;
            double windFromY = -trueWindVelocityWorldMps.Y;
            double bodyFromX = windFromX * cosY + windFromY * sinY;
            double bodyFromY = -windFromX * sinY + windFromY * cosY;
            twaDeg = Math.Atan2(bodyFromY, bodyFromX) * (180.0 / Math.PI);
        }

        double awaDeg = 180.0;
        if (apparentWindSpeed > 1e-6)
        {
            double awFromX = -apparentWindWorld.X;
            double awFromY = -apparentWindWorld.Y;
            double bodyAwX = awFromX * cosY + awFromY * sinY;
            double bodyAwY = -awFromX * sinY + awFromY * cosY;
            awaDeg = Math.Atan2(bodyAwY, bodyAwX) * (180.0 / Math.PI);
        }

        double absTwa = Math.Abs(twaDeg);
        double absAwa = Math.Abs(awaDeg);
        bool inNoGo = trueWindSpeed > 1e-6 && absTwa < Spec.NoGoHalfAngleDeg;

        double sailDriveBodyN = 0.0;
        double sailHeelBodyN = 0.0;
        double polarTargetSpeed = 0.0;

        // Strict zero-wind law: when true wind == 0 and no auxiliary motor exists, ZERO propulsion force!
        if (trueWindSpeed > 1e-6)
        {
            double polarFactor = EvaluatePolarSpeedFactor(absTwa);
            polarTargetSpeed = trueWindSpeed * polarFactor;

            double qAir = 0.5 * Spec.AirDensityKgM3 * apparentWindSpeed * apparentWindSpeed;
            double trimRad = Math.Clamp(Math.Abs(sailTrimAngleDeg), 0.0, 85.0) * (Math.PI / 180.0);
            double trimEfficiency = Math.Clamp(0.45 + 0.55 * Math.Sin(trimRad + 0.35), 0.25, 1.0);

            if (inNoGo)
            {
                // Head-to-wind luffing/drag pushes boat slightly backward; never drives forward.
                sailDriveBodyN = -qAir * Spec.SailAreaM2 * 0.18;
                sailHeelBodyN = 0.0;
            }
            else
            {
                // Smooth apparent-wind luffing cutoff: if boat forward speed pulls |AWA| below 18 deg, sail luffs.
                double awaLuffFactor = absAwa >= 22.0
                    ? 1.0
                    : Math.Clamp((absAwa - 14.0) / 8.0, 0.0, 1.0);
                double cDrive = polarFactor * 1.45 * trimEfficiency * awaLuffFactor;
                double cSide = Math.Sin(absTwa * Math.PI / 180.0) * 0.95 * trimEfficiency * awaLuffFactor;
                double leewardSign = twaDeg >= 0.0 ? -1.0 : 1.0;

                sailDriveBodyN = qAir * Spec.SailAreaM2 * cDrive;
                sailHeelBodyN = leewardSign * qAir * Spec.SailAreaM2 * cSide;
            }
        }

        // Keel lateral hydrodynamic resistance counters water-relative leeway sway.
        double qWaterSway = 0.5 * Spec.WaterDensityKgM3 * Math.Abs(vSway) * vSway;
        double keelLateralBodyN = -qWaterSway * Spec.KeelAreaM2 * 2.8 - Spec.HullSwayDragQuad * Math.Abs(vSway) * vSway - 35.0 * vSway;

        // Hull hydrodynamic surge drag relative to water flow.
        double hullSurgeDragBodyN = -Spec.HullSurgeDragLinear * vSurge - Spec.HullSurgeDragQuad * Math.Abs(vSurge) * vSurge;

        // Hydrodynamic rudder yaw torque requires water flow past the rudder (proportional to vRelSurge^2).
        double rudderRad = Math.Clamp(rudderDeflectionDeg, -35.0, 35.0) * (Math.PI / 180.0);
        double flowSpeedSq = vSurge * Math.Abs(vSurge);
        double rudderLiftN = 0.5 * Spec.WaterDensityKgM3 * flowSpeedSq * Spec.RudderAreaM2 * 2.4 * Math.Sin(rudderRad);
        double rudderYawTorqueNm = rudderLiftN * Spec.RudderLeverArmM;

        // Static heel equilibrium angle and optional 6-DoF roll heeling + metacentric righting torque.
        double ceHeightM = 0.95;
        double rightingStiffness = Spec.MassKg * GravityMps2 * Spec.MetacentricHeightM;
        double sinHeel = rightingStiffness > 1e-6
            ? Math.Clamp((sailHeelBodyN * ceHeightM) / rightingStiffness, -0.75, 0.75)
            : 0.0;
        double heelDeg = Math.Asin(sinHeel) * (180.0 / Math.PI);

        double rollRad = state.Orientation.RollDeg * (Math.PI / 180.0);
        double rollTorqueNm = -sailHeelBodyN * ceHeightM
                              - rightingStiffness * Math.Sin(rollRad)
                              - 12.0 * state.AngularVelocityBodyRadPerSec.X;

        double totalBodyX = sailDriveBodyN + hullSurgeDragBodyN;
        double totalBodyY = sailHeelBodyN + keelLateralBodyN;

        // Transform body horizontal force to ENU world frame.
        double fxWorld = totalBodyX * cosY - totalBodyY * sinY;
        double fyWorld = totalBodyX * sinY + totalBodyY * cosY;

        double yawDampingNm = -10.0 * state.AngularVelocityBodyRadPerSec.Z;
        double hydroDragPowerLossW = Math.Max(0.0,
            -hullSurgeDragBodyN * vSurge - keelLateralBodyN * vSway - yawDampingNm * state.AngularVelocityBodyRadPerSec.Z);

        var wrench = new Wrench6Dof(
            ForceWorldN: new Vec3(fxWorld, fyWorld, 0.0),
            TorqueBodyNm: new Vec3(includeRollHeelTorque ? rollTorqueNm : 0.0, 0.0, rudderYawTorqueNm + yawDampingNm));

        double leewayDeg = (Math.Abs(vSurge) > 1e-4 || Math.Abs(vSway) > 1e-4)
            ? Math.Atan2(vSway, Math.Max(1e-4, Math.Abs(vSurge))) * (180.0 / Math.PI)
            : 0.0;

        return new SailboatDynamicsEvaluation(
            WrenchWorld: wrench,
            ApparentWindWorldMps: apparentWindWorld,
            ApparentWindSpeedMps: apparentWindSpeed,
            TrueWindAngleDeg: twaDeg,
            ApparentWindAngleDeg: awaDeg,
            InNoGoZone: inNoGo,
            SailDriveForceBodyN: sailDriveBodyN,
            SailHeelForceBodyN: sailHeelBodyN,
            KeelLateralForceBodyN: keelLateralBodyN,
            RudderYawTorqueNm: rudderYawTorqueNm,
            EquilibriumHeelAngleDeg: heelDeg,
            PolarTargetSpeedMps: polarTargetSpeed,
            HullSurgeDragBodyN: hullSurgeDragBodyN,
            HydroDragPowerLossW: hydroDragPowerLossW,
            RollTorqueBodyNm: rollTorqueNm,
            LeewayAngleDeg: leewayDeg);
    }
}

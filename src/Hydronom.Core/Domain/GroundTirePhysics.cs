using System;

namespace Hydronom.Core.Domain
{
    /// <summary>
    /// Ground-vehicle tire physics helper used by Runtime SIL integration and verification tests.
    /// Models lateral cornering grip (dissipative opposing force against sideways slip velocity)
    /// and terrain wheel-slip attenuation (e.g. gravel/mud patches degrading both tractive and lateral grip).
    /// </summary>
    public static class GroundTirePhysics
    {
        public const double MaxSlipFactor = 0.75;
        public const double NominalLateralCorneringStiffnessNPerMps = 55.0;
        public const double MaxLateralTireForceN = 120.0;

        /// <summary>
        /// Slip ratio of a driven wheel: kappa = (omega r - v) / max(|v|, eps). The live vehicle plant turns it into grip, see <see cref="VehiclePlant.GripShare"/>.
        /// </summary>
        public static double SlipRatio(double wheelSpeedRadPerSec, double wheelRadiusM, double groundSpeedMps) => VehiclePlant.SlipRatio(wheelSpeedRadPerSec * wheelRadiusM, groundSpeedMps);

        /// <summary>
        /// Decomposed ground-tire force breakdown for single-source-of-truth telemetry reporting.
        /// </summary>
        public readonly record struct GroundTireForceBreakdown(
            Vec3 EffectiveTractionForceBodyN,
            Vec3 LateralCorneringForceBodyN,
            Vec3 RollingResistanceForceBodyN,
            Vec3 NetForceBodyN,
            double RollingResistancePowerLossW,
            double LateralSlipPowerLossW,
            double GripScale);

        /// <summary>
        /// Computes dissipative lateral cornering grip, terrain wheel-slip attenuation, and optional
        /// rolling resistance alongside the exact decomposed breakdown.
        /// When <paramref name="rollingResistanceCoeff"/> is 0 (default), preserves exact backward-compatible force output.
        /// </summary>
        public static GroundTireForceBreakdown ComputeDetailed(
            Vec3 forceBody,
            Vec3 velocityBody,
            double slipFactor,
            double massKg = 0.0,
            double rollingResistanceCoeff = 0.0,
            double gravityMps2 = 9.80665)
        {
            double slip = double.IsFinite(slipFactor) ? Math.Clamp(slipFactor, 0.0, MaxSlipFactor) : 0.0;
            double grip = 1.0 - slip;
            double vx = double.IsFinite(velocityBody.X) ? velocityBody.X : 0.0;
            double vy = double.IsFinite(velocityBody.Y) ? velocityBody.Y : 0.0;
            double lateralTireForceN = -Math.Clamp(
                vy * NominalLateralCorneringStiffnessNPerMps * grip,
                -MaxLateralTireForceN,
                MaxLateralTireForceN);

            var tractionBody = new Vec3(forceBody.X * grip, forceBody.Y * grip, forceBody.Z);
            var lateralBody = new Vec3(0.0, lateralTireForceN, 0.0);

            double rollMag = (massKg > 0.0 && rollingResistanceCoeff > 0.0 && Math.Abs(vx) > 1e-4)
                ? rollingResistanceCoeff * massKg * gravityMps2
                : 0.0;
            double rollX = rollMag > 0.0 ? -Math.Sign(vx) * rollMag : 0.0;
            var rollBody = new Vec3(rollX, 0.0, 0.0);

            var netBody = tractionBody + lateralBody + rollBody;
            double rollLossW = Math.Max(0.0, -rollX * vx);
            double lateralLossW = Math.Max(0.0, -lateralTireForceN * vy);

            return new GroundTireForceBreakdown(
                EffectiveTractionForceBodyN: tractionBody,
                LateralCorneringForceBodyN: lateralBody,
                RollingResistanceForceBodyN: rollBody,
                NetForceBodyN: netBody,
                RollingResistancePowerLossW: rollLossW,
                LateralSlipPowerLossW: lateralLossW,
                GripScale: grip);
        }

        /// <summary>
        /// Applies dissipative lateral cornering grip and terrain wheel-slip attenuation to a body-frame force vector.
        /// Guarantees passivity: the added lateral tire force always opposes lateral velocity (<c>F_tire_y * v_y &lt;= 0</c>)
        /// and never injects artificial kinetic energy.
        /// </summary>
        public static Vec3 ApplyLateralGripAndSlip(Vec3 forceBody, Vec3 velocityBody, double slipFactor) =>
            ComputeDetailed(forceBody, velocityBody, slipFactor).NetForceBodyN;
    }
}

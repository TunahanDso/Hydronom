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
        /// Applies dissipative lateral cornering grip and terrain wheel-slip attenuation to a body-frame force vector.
        /// Guarantees passivity: the added lateral tire force always opposes lateral velocity (<c>F_tire_y * v_y &lt;= 0</c>)
        /// and never injects artificial kinetic energy.
        /// </summary>
        public static Vec3 ApplyLateralGripAndSlip(Vec3 forceBody, Vec3 velocityBody, double slipFactor)
        {
            double slip = double.IsFinite(slipFactor) ? Math.Clamp(slipFactor, 0.0, MaxSlipFactor) : 0.0;
            double grip = 1.0 - slip;
            double vy = double.IsFinite(velocityBody.Y) ? velocityBody.Y : 0.0;
            double lateralTireForceN = -Math.Clamp(
                vy * NominalLateralCorneringStiffnessNPerMps * grip,
                -MaxLateralTireForceN,
                MaxLateralTireForceN);

            return new Vec3(
                forceBody.X * grip,
                forceBody.Y * grip + lateralTireForceN,
                forceBody.Z);
        }
    }
}

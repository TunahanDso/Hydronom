using System;

namespace Hydronom.Core.Domain
{
    /// <summary>
    /// Aerial rotorcraft / VTOL flight physics helper used by Runtime SIL integration and verification tests.
    /// Applies real world-Z gravity (<c>-m * g</c> transformed into body frame) and linear fuselage aerodynamic drag
    /// so upward-only lift rotors hover at <c>Fz == m * g</c>, climb at <c>Fz &gt; m * g</c>, and descend physically
    /// at <c>0 &lt;= Fz &lt; m * g</c> without unphysical downward thrust.
    /// </summary>
    public static class AerialFlightPhysics
    {
        public const double StandardGravityMps2 = 9.80665;
        public const double MinFuselageLinearDragX = 1.5;
        public const double MinFuselageLinearDragY = 3.0;
        public const double MinFuselageLinearDragZ = 4.0;

        /// <summary>
        /// Decomposed aerial flight force breakdown for single-source-of-truth telemetry reporting.
        /// </summary>
        public readonly record struct AerialFlightForceBreakdown(
            Vec3 ActuatorForceBodyN,
            Vec3 GravityForceBodyN,
            Vec3 AeroDragForceBodyN,
            Vec3 NetForceBodyN,
            double AeroDragPowerLossW);

        /// <summary>
        /// Computes body-frame gravity and fuselage aerodynamic drag alongside the exact decomposed breakdown.
        /// </summary>
        public static AerialFlightForceBreakdown ComputeDetailed(
            Vec3 actuatorForceBody,
            Orientation orientation,
            Vec3 linearVelocityWorld,
            double massKg,
            Vec3? profileHydroLinearDrag = null,
            Vec3 windWorldMps = default)
        {
            double safeMass = double.IsFinite(massKg) && massKg > 0.0 ? massKg : 1.0;
            var gravBody = orientation.WorldToBody(new Vec3(0.0, 0.0, -safeMass * StandardGravityMps2));
            // The fuselage meets the air, not the ground: drag follows the speed against the wind.
            var vBody = orientation.WorldToBody(linearVelocityWorld - windWorldMps);
            var c = FuselageDragNPerMps(profileHydroLinearDrag);
            var dragBody = new Vec3(-c.X * vBody.X, -c.Y * vBody.Y, -c.Z * vBody.Z);
            var netBody = actuatorForceBody + gravBody + dragBody;
            double dragLossW = Math.Max(0.0, -Vec3.Dot(dragBody, vBody));
            return new AerialFlightForceBreakdown(actuatorForceBody, gravBody, dragBody, netBody, dragLossW);
        }

        /// <summary>Forward drag of the fuselage in N per m/s, for the simulation and for the controller that has to coast to a stop.</summary>
        public static double SurgeDragNPerMps(Vec3? profileHydroLinearDrag) =>
            profileHydroLinearDrag is { } h ? Math.Max(MinFuselageLinearDragX, h.X * 6.0) : 2.0;

        /// <summary>Drag of the fuselage along its three axes in N per m/s of airspeed.</summary>
        public static Vec3 FuselageDragNPerMps(Vec3? profileHydroLinearDrag) => new(
            SurgeDragNPerMps(profileHydroLinearDrag),
            profileHydroLinearDrag is { } y ? Math.Max(MinFuselageLinearDragY, y.Y * 6.0) : 3.5,
            profileHydroLinearDrag is { } z ? Math.Max(MinFuselageLinearDragZ, z.Z * 6.0) : MinFuselageLinearDragZ);

        /// <summary>
        /// Adds body-frame gravity and fuselage aerodynamic drag to the applied thruster wrench force.
        /// </summary>
        public static Vec3 ApplyGravityAndAerodynamicDrag(
            Vec3 actuatorForceBody,
            Orientation orientation,
            Vec3 linearVelocityWorld,
            double massKg,
            Vec3? profileHydroLinearDrag = null,
            Vec3 windWorldMps = default) =>
            ComputeDetailed(actuatorForceBody, orientation, linearVelocityWorld, massKg, profileHydroLinearDrag, windWorldMps).NetForceBodyN;

        /// <summary>
        /// Computes exact hover gravity-trim thrust in Newtons for a given mass.
        /// </summary>
        public static double ComputeHoverThrustN(double massKg) =>
            double.IsFinite(massKg) && massKg > 0.0 ? massKg * StandardGravityMps2 : 0.0;
    }
}

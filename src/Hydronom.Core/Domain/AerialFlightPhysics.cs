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
        /// Adds body-frame gravity and fuselage aerodynamic drag to the applied thruster wrench force.
        /// </summary>
        public static Vec3 ApplyGravityAndAerodynamicDrag(
            Vec3 actuatorForceBody,
            Orientation orientation,
            Vec3 linearVelocityWorld,
            double massKg,
            Vec3? profileHydroLinearDrag = null)
        {
            double safeMass = double.IsFinite(massKg) && massKg > 0.0 ? massKg : 1.0;
            var gravBody = orientation.WorldToBody(new Vec3(0.0, 0.0, -safeMass * StandardGravityMps2));
            var vBody = orientation.WorldToBody(linearVelocityWorld);

            double dLinX = SurgeDragNPerMps(profileHydroLinearDrag);
            double dLinY = profileHydroLinearDrag is { } h2
                ? Math.Max(MinFuselageLinearDragY, h2.Y * 6.0)
                : 3.5;
            double dLinZ = profileHydroLinearDrag is { } h3
                ? Math.Max(MinFuselageLinearDragZ, h3.Z * 6.0)
                : MinFuselageLinearDragZ;

            return new Vec3(
                actuatorForceBody.X + gravBody.X - dLinX * vBody.X,
                actuatorForceBody.Y + gravBody.Y - dLinY * vBody.Y,
                actuatorForceBody.Z + gravBody.Z - dLinZ * vBody.Z);
        }

        /// <summary>Forward drag of the fuselage in N per m/s, for the simulation and for the controller that has to coast to a stop.</summary>
        public static double SurgeDragNPerMps(Vec3? profileHydroLinearDrag) =>
            profileHydroLinearDrag is { } h ? Math.Max(MinFuselageLinearDragX, h.X * 6.0) : 2.0;

        /// <summary>
        /// Computes exact hover gravity-trim thrust in Newtons for a given mass.
        /// </summary>
        public static double ComputeHoverThrustN(double massKg) =>
            double.IsFinite(massKg) && massKg > 0.0 ? massKg * StandardGravityMps2 : 0.0;
    }
}

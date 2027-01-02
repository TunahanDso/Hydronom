using System;

namespace Hydronom.Core.Domain
{
    /// <summary>
    /// What a vehicle can know beforehand about turning on wheels that do not steer: its tyres are dragged sideways, and that takes a moment. Used by the
    /// control and by the predictions. The simulated body computes the forces of each tyre itself.
    /// </summary>
    public static class SkidSteer
    {
        /// <summary>Grip that a vehicle plans with before it has turned on the ground. An assumption between dry soil and wet grass.</summary>
        public const double PlannedGrip = 0.55;

        /// <summary>Moment at which all four tyres slide.</summary>
        public static double ScrubMomentNm(double gripN, double halfBaseM, double halfTrackM)
        {
            double reach = Math.Sqrt(halfBaseM * halfBaseM + halfTrackM * halfTrackM);
            return reach > 0 ? gripN * halfBaseM * halfTrackM / reach : 0;
        }

        /// <summary>
        /// Share of that moment that a steady turn needs. While the vehicle rolls ahead its tyres creep sideways, and a slow turn takes less: at first in
        /// proportion to the creep, as each tyre by itself, and at last the whole moment, when all the grip is used for sliding and driving together.
        /// </summary>
        public static double ScrubShare(double yawRateRad, double speedMps, double halfBaseM, double halfTrackM)
        {
            double sideways = Math.Abs(yawRateRad) * halfBaseM, rolling = Math.Max(0.1, Math.Max(Math.Abs(speedMps), Math.Abs(yawRateRad) * halfTrackM));
            double reach = Math.Sqrt(halfBaseM * halfBaseM + halfTrackM * halfTrackM);
            return halfTrackM > 0 ? sideways / (sideways + rolling * VehiclePlant.HalfGripSlip * halfTrackM / reach) : 0;
        }

        /// <summary>Yaw rate after a step. Solved for the end of the step, because the moment of the tyres stops a turn within milliseconds.</summary>
        public static double YawRateAfter(double yawRateRad, double momentNm, double inertiaKgM2, double scrubNm, double dampingNms, double speedMps, double halfBaseM, double halfTrackM, double dt)
        {
            double free = yawRateRad + momentNm * dt / inertiaKgM2, side = Math.Sign(free), low = 0, high = Math.Abs(free);
            for (int i = 0; i < 40; i++)
            {
                double w = 0.5 * (low + high);
                if (w + dt / inertiaKgM2 * (scrubNm * ScrubShare(w, speedMps, halfBaseM, halfTrackM) + dampingNms * w) > Math.Abs(free)) high = w; else low = w;
            }
            return side * 0.5 * (low + high);
        }
    }
}

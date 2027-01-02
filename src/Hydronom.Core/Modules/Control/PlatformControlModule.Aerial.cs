using System;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Modules.Control
{
    public sealed partial class PlatformControlModule
    {
        // Share of the possible braking that the plan uses. The rest is for estimation errors and the lag of the drives.
        private const double AirBrakingShare = 0.8;
        private const double AirYawRateGain = 2.0;
        private const double CalmLayerM = 0.8;
        private bool _touchesDown;

        /// <summary>Height of the ground or the deck below a flying vehicle, as its host knows it. 0 at the coast, where every pad lies at the level of the sea.</summary>
        public double GroundZ { get; set; }
        private const double MaxAirYawRateRad = 1.0;

        /// <summary>
        /// Forward force and yaw moment of a vehicle that hangs on its rotors. The gains above are made for water, which stops a hull by itself.
        /// In the air only the drag slows a vehicle without reverse thrust, and only its own yaw moment stops a turn. Speed and turn rate
        /// therefore stay below what the vehicle can still stop from. Both follow from mass, drag, inertia and moment, not from a vehicle type.
        /// </summary>
        private DecisionCommand MoveInAir(DecisionCommand command, VehicleState state, double headingErrorDeg, double speedMps, double? stopDistanceM,
            bool allowReverse, VehicleCapabilityProfile capability, double aheadShare = 1.0, double driftAheadMps = 0.0)
        {
            var dynamics = DynamicsModel;
            if (dynamics.HoverGravityTrimN <= 0.0) return command;

            if (dynamics.AirYawInertiaKgM2 > 0.0)
            {
                double momentNm = Math.Min(MaxTzNm, Math.Min(capability.PositiveYawAuthority, capability.NegativeYawAuthority));
                double error = headingErrorDeg * Math.PI / 180.0, rate = Safe(state.AngularVelocity.Z) * Math.PI / 180.0;
                double braking = AirBrakingShare * 0.5 * momentNm / dynamics.AirYawInertiaKgM2; // Half: the rotors also carry the vehicle.
                double wanted = Math.Sign(error) * Math.Min(Math.Min(Math.Sqrt(2.0 * braking * Math.Abs(error)), 0.5 * AirYawRateGain * Math.Abs(error)), MaxAirYawRateRad);
                command = command with { Tz = Math.Clamp(dynamics.AirYawInertiaKgM2 * AirYawRateGain * (wanted - rate), -momentNm, momentNm) };
            }

            // Near the ground the wind falls away, and with it what the push was for. A vehicle that cannot push back must not gain speed there.
            if (_touchesDown && state.Position.Z - GroundZ < CalmLayerM) (speedMps, driftAheadMps) = (0.0, 0.0);
            bool canBrake = allowReverse && capability.HasReverseAuthority && capability.NegativeSurgeAuthority > 0.05;
            if (dynamics.AirSurgeDragNPerMps > 0.0 && !canBrake)
            {
                double massKg = dynamics.HoverGravityTrimN / AerialFlightPhysics.StandardGravityMps2;
                double coastMPerMps = massKg / dynamics.AirSurgeDragNPerMps; // Way that it drifts per m/s after the thrust ends.
                if (stopDistanceM is { } stop) speedMps = Math.Min(speedMps, AirBrakingShare * Math.Max(0.0, stop) / coastMPerMps);
                speedMps *= Math.Max(0.0, Math.Cos(headingErrorDeg * Math.PI / 180.0)); // Speed away from the target cannot be taken back.
                speedMps *= aheadShare;
                double forward = Safe(state.Orientation.WorldToBody(state.LinearVelocity).X);
                double fx = dynamics.AirSurgeDragNPerMps * (speedMps - driftAheadMps) + massKg * SpeedKp * (speedMps - forward);
                command = command with { Fx = Math.Clamp(fx, 0.0, Math.Min(MaxForwardFxN, capability.PositiveSurgeAuthority)) };
            }

            return command;
        }
    }
}

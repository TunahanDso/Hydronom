using System;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Modules.Control
{
    /// <summary>A place that may move, such as a deck, over which a vehicle on rotors stays.</summary>
    /// <param name="VelocityMps">Speed of that place over ground.</param>
    public readonly record struct HoverGoal(Vec3 Position, Vec3 VelocityMps, double YawDeg);

    public sealed partial class PlatformControlModule
    {
        // The turn of the thrust takes about a quarter of a second. Speed and place are corrected clearly slower than that, so the three do not disturb each other.
        private const double HoverSpeedGain = 1.6, HoverPlaceGain = 0.7, HoverSteadyGain = 0.45, HoverPushTimeS = 1.5;
        private const double HoverClosingMps = 1.4, MaxSteadyMps2 = 3.0;
        /// <summary>A side wind of 5 m/s alone needs 12 degrees. Whoever can turn the nose into the wind needs next to none.</summary>
        private const double MaxLeanDeg = 16.0;
        private double _steadyEast, _steadyNorth, _pushN;

        /// <summary>
        /// Flying to a point, a vehicle with a pusher turns its nose to it and coasts. That ends some half a meter beside it, too far for a deck. With a goal here the
        /// rotors lean a few degrees and correct in every direction at once, like those of a multicopter. What the wind asks for all the time goes to the pusher,
        /// as far as it lies ahead. Null: it flies as on any way.
        /// </summary>
        public HoverGoal? Hover { get; set; }

        private ControlOutput Lean(ControlOutput output, HoverGoal goal, VehicleState state, double dt, VehicleCapabilityProfile capability)
        {
            double massKg = DynamicsModel.HoverGravityTrimN / AerialFlightPhysics.StandardGravityMps2;
            double ex = Safe(goal.Position.X - state.Position.X), ey = Safe(goal.Position.Y - state.Position.Y), off = Math.Sqrt(ex * ex + ey * ey);
            double closing = off < 1e-6 ? 0.0 : Math.Min(HoverPlaceGain * off, HoverClosingMps) / off;
            double lackEast = Safe(goal.VelocityMps.X) + closing * ex - Safe(state.LinearVelocity.X), lackNorth = Safe(goal.VelocityMps.Y) + closing * ey - Safe(state.LinearVelocity.Y);
            double east = HoverSpeedGain * lackEast + _steadyEast, north = HoverSpeedGain * lackNorth + _steadyNorth;

            double yaw = state.Orientation.YawDeg * Math.PI / 180.0, c = Math.Cos(yaw), s = Math.Sin(yaw);
            double ahead = east * c + north * s, left = -east * s + north * c;
            double push = Math.Min(MaxForwardFxN, capability.PositiveSurgeAuthority);
            _pushN += (Math.Clamp(massKg * ahead, 0.0, push) - _pushN) * Math.Min(1.0, dt / HoverPushTimeS);
            double pitchWanted = Math.Atan((ahead - _pushN / massKg) / AerialFlightPhysics.StandardGravityMps2) * 180.0 / Math.PI;
            double rollWanted = -Math.Atan(left / AerialFlightPhysics.StandardGravityMps2) * 180.0 / Math.PI;
            double pitch = Math.Clamp(pitchWanted, -MaxLeanDeg, MaxLeanDeg), roll = Math.Clamp(rollWanted, -MaxLeanDeg, MaxLeanDeg);
            // At the limit of the lean more memory of the wind would only carry it past the place later. Neither does a long way there say anything about the wind.
            if (pitch == pitchWanted && roll == rollWanted && off < 3.0)
            {
                _steadyEast = Math.Clamp(_steadyEast + HoverSteadyGain * lackEast * dt, -MaxSteadyMps2, MaxSteadyMps2);
                _steadyNorth = Math.Clamp(_steadyNorth + HoverSteadyGain * lackNorth * dt, -MaxSteadyMps2, MaxSteadyMps2);
            }

            var command = MoveInAir(output.Command, state, NormalizeDeg(goal.YawDeg - state.Orientation.YawDeg), 0.0, null, false, capability);
            double tx = ((roll - state.Orientation.RollDeg) * RollKp - Safe(state.AngularVelocity.X) * RollKd) * MaxTxNm;
            double ty = ((pitch - state.Orientation.PitchDeg) * PitchKp - Safe(state.AngularVelocity.Y) * PitchKd) * MaxTyNm;
            return output with { Command = ClampCommand(command with { Fx = _pushN, Fy = 0.0, Tx = tx, Ty = ty }) };
        }

        private void ForgetHover() => (_steadyEast, _steadyNorth, _pushN) = (0.0, 0.0, 0.0);
    }
}

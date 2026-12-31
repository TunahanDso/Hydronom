using System;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Modules.Control
{
    public sealed partial class PlatformControlModule
    {
        private const double WheelSpeedGain = 1.5, WheelTurnGain = 4.0, MaxWheelTurnRad = 0.9;
        private double _wheelHoldN, _scrubShare = 1.0;

        private bool OnWheels => DynamicsModel.WheelGripN > 0.0;

        /// <summary>
        /// Forward force and yaw moment of a vehicle that steers by driving its two sides differently. Its tyres hold it against every turn, so a gain that
        /// is made for water leaves it standing. The moment that scrubs the tyres sideways comes from the grip and the place of the wheels; how much of it the
        /// ground really asks for is learned while turning. What slope and soft ground take is learned the same way from the speed.
        /// </summary>
        private DecisionCommand MoveOnWheels(DecisionCommand command, VehicleState state, double headingErrorDeg, double speedMps, double dt, VehicleCapabilityProfile capability, bool holds)
        {
            if (!OnWheels) return command;
            var d = DynamicsModel;
            double yawAuthority = Math.Min(capability.PositiveYawAuthority, capability.NegativeYawAuthority), push = Math.Min(capability.PositiveSurgeAuthority, d.WheelGripN);
            double error = headingErrorDeg * Math.PI / 180.0, rate = Safe(state.AngularVelocity.Z) * Math.PI / 180.0, forward = Safe(state.Orientation.WorldToBody(state.LinearVelocity).X);

            // A vehicle that stands where it should stand locks its wheels.
            bool still = holds && Math.Abs(speedMps) < 0.08 && Math.Abs(headingErrorDeg) < 3.0 && Math.Abs(forward) < 0.15 && Math.Abs(rate) < 0.05;
            if (still) { _wheelHoldN = 0.0; return command with { Fx = 0.0, Tz = 0.0 }; }

            double stall = SkidSteer.ScrubMomentNm(d.WheelGripN, d.WheelHalfBaseM, d.WheelHalfTrackM);
            double inertia = Math.Max(d.YawInertiaKgM2, 0.1), braking = 0.3 * yawAuthority / inertia;
            double wanted = Math.Abs(error) < 0.01 ? 0.0 : Math.Sign(error) * Math.Min(Math.Min(Math.Sqrt(2.0 * braking * Math.Abs(error)), 1.6 * Math.Abs(error)), MaxWheelTurnRad);
            double scrub = stall * SkidSteer.ScrubShare(wanted, forward, d.WheelHalfBaseM, d.WheelHalfTrackM);
            if (Math.Abs(wanted) > 0.05) _scrubShare = Math.Clamp(_scrubShare + 2.0 * dt * (wanted - rate) / wanted, 0.05, 1.6);
            double tz = Math.Sign(wanted) * scrub * _scrubShare + inertia * WheelTurnGain * (wanted - rate);

            // Turning needs the grip first. What is left drives.
            double mass = Math.Max(d.SurgeMassKg, 1.0), speedError = speedMps - forward;
            double drive = mass * WheelSpeedGain * speedError + _wheelHoldN;
            if (Math.Abs(drive) < push) _wheelHoldN = Math.Clamp(_wheelHoldN + mass * 1.2 * speedError * dt, -push, push);
            return command with { Fx = Math.Clamp(drive, -Math.Min(push, capability.NegativeSurgeAuthority), push), Tz = Math.Clamp(tz, -0.95 * yawAuthority, 0.95 * yawAuthority) };
        }
    }
}

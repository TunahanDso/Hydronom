using System;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Control
{
    /// <summary>One wind measurement. <paramref name="FromDeg"/> is the world direction that the wind comes from.</summary>
    public sealed record WindObservation(double FromDeg, double SpeedMps, DateTime ObservedUtc, string SourceId)
    {
        public bool IsUsable => double.IsFinite(FromDeg) && double.IsFinite(SpeedMps) && SpeedMps > 0.0;
    }

    public enum SailManeuver
    {
        /// <summary>The target can be sailed to on a straight course.</summary>
        Direct = 0,
        /// <summary>The target lies upwind: sail close-hauled on the current tack.</summary>
        Beat = 1,
        /// <summary>Turn through the wind with enough speed.</summary>
        Tack = 2,
        /// <summary>Turn away from the wind, because the speed does not carry the vehicle through it.</summary>
        Wear = 3,
        /// <summary>The vehicle lies in the no-go zone without steerage speed and falls off to the nearer side.</summary>
        EscapeIrons = 4
    }

    /// <param name="WindAngleDeg">Signed angle of the target bearing to the wind direction.</param>
    /// <param name="LeewayDeg">Estimated course over ground minus heading.</param>
    /// <param name="Side">Planned tack: 1 or -1, the sign of the heading relative to the wind direction.</param>
    public sealed record SailGuidanceDecision(double HeadingDeg, SailManeuver Maneuver, double BearingDeg, double WindAngleDeg, double LeewayDeg, int Side);

    /// <summary>
    /// Turns a target into a heading that a wind-propelled vehicle can sail. It uses the estimated state, a wind measurement and the
    /// no-go half angle of the profile only; the vehicle name plays no part. It produces no force, rudder or sail command.
    /// </summary>
    public sealed class SailGuidance
    {
        /// <summary>Distance that the commanded heading keeps from the no-go zone.</summary>
        public const double NoGoMarginDeg = 8.0;
        public const double MinTackSpeedMps = 0.5;
        public const double MinSteerageSpeedMps = 0.25;
        /// <summary>Extra angle beyond the layline before the vehicle changes to the other tack, so that leeway does not force one more tack.</summary>
        public const double OverstandDeg = 4.0;
        private const double MaxLeewayDeg = 25.0;
        private const double LeewaySmoothing = 0.15;

        private int _side;
        private double _leewayDeg;
        private bool _tacking;

        /// <param name="freeWayM">Way that a course over ground leaves free, m. Null when no obstacle is known.</param>
        /// <param name="tackRoomM">Way that the vehicle needs to change to the other tack.</param>
        public SailGuidanceDecision Resolve(VehicleState state, Vec3 target, WindObservation wind, double noGoHalfAngleDeg, Func<double, double>? freeWayM = null, double tackRoomM = 0.0)
        {
            ArgumentNullException.ThrowIfNull(wind);
            if (!wind.IsUsable) throw new ArgumentException("The wind measurement is not usable.", nameof(wind));
            if (!double.IsFinite(noGoHalfAngleDeg) || noGoHalfAngleDeg is <= 0.0 or >= 90.0) throw new ArgumentOutOfRangeException(nameof(noGoHalfAngleDeg));

            double yaw = state.Orientation.YawDeg;
            double surge = state.Orientation.WorldToBody(state.LinearVelocity).X;
            double bearing = Math.Atan2(target.Y - state.Position.Y, target.X - state.Position.X) * 180.0 / Math.PI;
            double bearingToWind = Normalize(bearing - wind.FromDeg), yawToWind = Normalize(yaw - wind.FromDeg);

            if (surge > MinSteerageSpeedMps)
            {
                double course = Math.Atan2(state.LinearVelocity.Y, state.LinearVelocity.X) * 180.0 / Math.PI;
                _leewayDeg += LeewaySmoothing * (Math.Clamp(Normalize(course - yaw), -MaxLeewayDeg, MaxLeewayDeg) - _leewayDeg);
            }

            double closest = noGoHalfAngleDeg + NoGoMarginDeg;
            // Leeway pushes the course away from the wind, so an upwind target is reachable directly only beyond this angle.
            double reachable = closest + Math.Abs(_leewayDeg);
            if (_side == 0) _side = SideOf(Math.Abs(yawToWind) >= noGoHalfAngleDeg ? yawToWind : bearingToWind);
            bool direct = Math.Abs(bearingToWind) >= reachable + (SideOf(bearingToWind) == _side ? 0.0 : OverstandDeg);
            if (direct) _side = SideOf(bearingToWind);
            // Close-hauled the vehicle does not follow the route, only its tack. It must leave that while there is still room to turn.
            else if (freeWayM is not null)
            {
                double Free(int side) => freeWayM(wind.FromDeg + side * reachable);
                double ahead = Free(_side);
                if (ahead < tackRoomM && Free(-_side) > ahead) _side = -_side;
            }

            double wanted = _side * closest;
            if (direct)
            {
                wanted = Normalize(bearingToWind - _leewayDeg);
                if (Math.Abs(wanted) < closest) wanted = _side * closest;
            }
            var maneuver = direct ? SailManeuver.Direct : SailManeuver.Beat;

            double turn = Normalize(wanted - yawToWind);
            bool throughWind = SideOf(wanted) != SideOf(yawToWind) && Math.Abs(wanted) + Math.Abs(yawToWind) < 180.0;
            if (Math.Abs(yawToWind) < noGoHalfAngleDeg && surge < MinSteerageSpeedMps)
            {
                // Without steerage speed the vehicle drifts astern, where the rudder acts the other way round.
                _tacking = false;
                double fallOff = SideOf(yawToWind) * closest - yawToWind;
                turn = surge < 0.0 ? -fallOff : fallOff;
                maneuver = SailManeuver.EscapeIrons;
            }
            else if (!throughWind)
            {
                _tacking = false;
            }
            else if (_tacking || surge >= MinTackSpeedMps)
            {
                _tacking = true;
                maneuver = SailManeuver.Tack;
            }
            else
            {
                turn = SideOf(yawToWind) * Math.Min(90.0, 360.0 - Math.Abs(turn));
                maneuver = SailManeuver.Wear;
            }

            return new SailGuidanceDecision(Normalize(yaw + turn), maneuver, bearing, bearingToWind, _leewayDeg, _side);
        }

        private static int SideOf(double angleDeg) => angleDeg < 0.0 ? -1 : 1;
        private static double Normalize(double deg) => Math.IEEERemainder(deg, 360.0);
    }
}

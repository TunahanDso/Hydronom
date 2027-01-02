using System;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Modules.Control
{
    public sealed partial class PlatformControlModule
    {
        // Slow enough to leave out gusts, waves and the slip of a turn, fast enough for a change of the current along a route.
        private const double DriftTimeConstantS = 5.0;
        private const double DriftTurnRateDegPerS = 12.0;
        private const double MaxCrabInWaterDeg = 50.0;

        private double _speedThroughMedium;

        /// <summary>
        /// Counters wind and current. The controller compares the speed that its own push should give with the speed that the estimate shows; the rest is
        /// drift. Nothing but the estimate, the command and the profile goes into it. Off by default: earlier hosts keep their behaviour.
        /// </summary>
        public bool CompensatesDrift { get; init; }

        /// <summary>Estimated motion of the vehicle with the medium, in the world frame. Zero until it has been observed.</summary>
        public Vec3 DriftWorldMps { get; private set; }

        /// <summary>For a forecast: it takes over the drift that the driving controller has seen and does not observe one of its own.</summary>
        public void AssumeDrift(Vec3 worldMps) => (DriftWorldMps, _driftIsGiven) = (worldMps, true);
        private bool _driftIsGiven;

        /// <summary>False while nothing measures the speed over ground. The zero in the estimate then says nothing about the wind, and the last known drift stays.</summary>
        public bool SeesGroundSpeed { get; set; } = true;

        private bool InAir => DynamicsModel.HoverGravityTrimN > 0.0;

        private void ObserveDrift(VehicleState state, double dt)
        {
            if (!CompensatesDrift || _driftIsGiven) return;
            var d = DynamicsModel;
            double mass = InAir ? d.HoverGravityTrimN / AerialFlightPhysics.StandardGravityMps2 : d.SurgeMassKg;
            double linear = InAir ? d.AirSurgeDragNPerMps : d.SurgeDragLinear, quadratic = InAir ? 0.0 : d.SurgeDragQuadratic;
            if (mass <= 0.0 || linear + quadratic <= 0.0) return;
            _speedThroughMedium = (_speedThroughMedium + dt * Safe(LastOutput.Command.Fx) / mass) / (1.0 + dt * (linear + quadratic * Math.Abs(_speedThroughMedium)) / mass);
            if (Math.Abs(Safe(state.AngularVelocity.Z)) > DriftTurnRateDegPerS) return;
            if (!SeesGroundSpeed) return;
            double yaw = state.Orientation.YawDeg * Math.PI / 180.0, cos = Math.Cos(yaw), sin = Math.Sin(yaw);
            double east = Safe(state.LinearVelocity.X) - _speedThroughMedium * cos, north = Safe(state.LinearVelocity.Y) - _speedThroughMedium * sin;
            double k = Math.Min(1.0, dt / DriftTimeConstantS);
            DriftWorldMps += new Vec3((east - DriftWorldMps.X) * k, (north - DriftWorldMps.Y) * k, 0.0);
        }

        /// <summary>Heading that gives the wanted course over ground, and the share of the ground speed that then lies ahead of the vehicle.</summary>
        /// <param name="opens">Before its place a slow boat turns into the current as far as it takes. On the way there it must not: with the bow against the water a guidance that waits for
        /// the turn asks for a slow start, and a slow start asks for the bow against the water, so whoever wants to go downstream would hang in the river.</param>
        /// <param name="astern">The bow points against the course. The water then carries the stern first, and the bow has to lean the other way.</param>
        private (double HeadingDeg, double AheadShare, double DriftAheadMps) Crab(double courseDeg, double groundSpeedMps, bool astern = false, bool opens = true)
        {
            if (!CompensatesDrift || DriftWorldMps.Length < 0.02) return (courseDeg, 1.0, 0.0);
            double c = courseDeg * Math.PI / 180.0, speed = Math.Max(0.15, groundSpeedMps);
            double side = astern ? -1.0 : 1.0, east = speed * Math.Cos(c) - side * DriftWorldMps.X, north = speed * Math.Sin(c) - side * DriftWorldMps.Y;
            double heading = courseDeg;
            if (east * east + north * north > 0.01)
            {
                double off = NormalizeDeg(Math.Atan2(north, east) * 180.0 / Math.PI - courseDeg);
                // On the water the bow stays near the course: what lies ahead of it is what the vehicle can see.
                // A slow boat before its place has to turn into the current as far as it takes: with its side to the water it would be carried away.
                double most = opens ? CrabLimitDeg(speed) : MaxCrabInWaterDeg;
                heading = NormalizeDeg(courseDeg + (InAir ? off : Math.Clamp(off, -most, most)));
            }
            double h = heading * Math.PI / 180.0;
            return (heading, Math.Cos(h - c), DriftWorldMps.X * Math.Cos(h) + DriftWorldMps.Y * Math.Sin(h));
        }

        private static double CrabLimitDeg(double groundSpeedMps) => MaxCrabInWaterDeg + (180.0 - MaxCrabInWaterDeg) * Math.Clamp((1.0 - groundSpeedMps) / 0.5, 0.0, 1.0);

        private const double BeforePlaceM = 12.0;

        /// <summary>A hull that can only push along its length, in water that carries it away.</summary>
        private bool HoldsAgainstTheWater(VehicleCapabilityProfile capability) =>
            CompensatesDrift && !InAir && !OnWheels && !capability.CanGenerateLateralForce && DriftWorldMps.Length > 0.2;

        /// <summary>Ground speed with which the vehicle still comes to rest at the end of the way.</summary>
        private double SpeedForCrab(double wantedMps, double? stopDistanceM, double brakingMps2)
        {
            double speed = Math.Min(Math.Abs(wantedMps), CruiseCeilingMps);
            if (stopDistanceM is not { } way) return speed;
            way = Math.Max(0.0, way);
            return Math.Min(speed, InAir ? AirBrakingShare * way * DynamicsModel.AirSurgeDragNPerMps * AerialFlightPhysics.StandardGravityMps2 / DynamicsModel.HoverGravityTrimN : SpeedToStopWithinMps(way, brakingMps2));
        }
    }
}

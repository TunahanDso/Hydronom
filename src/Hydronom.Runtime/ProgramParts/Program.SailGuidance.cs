using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Planners;

partial class Program
{
    internal sealed partial class RuntimeHostEngine
    {
        /// <summary>Time that a turn through the wind takes, measured in simulation at 0.75 m/s: 3 s and a second to regain the course.</summary>
        private const double TackSeconds = 4.0;
        private readonly SailGuidance _sailGuidance = new();

        /// <summary>Last sail decision. Null when the vehicle is not wind-propelled or no wind measurement exists.</summary>
        public SailGuidanceDecision? LastSailGuidance { get; private set; }

        /// <summary>
        /// Wind as the wind sensor of the profile measures it. Null without such a sensor or without a wind source: the wind is never assumed.
        /// In simulation the source is the simulated environment, because the sensor pipeline has no wind sample yet.
        /// </summary>
        private WindObservation? ObserveWind(PlatformCapabilityReport capability, DateTime nowUtc)
        {
            if (!_runtime.SimMode || capability.WindSensorId is not { } sensor || ReadSimulatedWindNorthMps() is not { } north || north == 0.0)
                return null;
            // The air mass moves to (0, north), so the wind comes from the opposite direction.
            return new WindObservation(north > 0.0 ? -90.0 : 90.0, Math.Abs(north), nowUtc, sensor);
        }

        /// <summary>Production sail plan for every execution path: gives the travel intent a heading that the sail can drive.</summary>
        private ControlIntent ApplySailGuidance(ControlIntent intent, VehicleState estimate, DateTime nowUtc)
        {
            LastSailGuidance = null;
            if (_activeVehicleContext.Profile is not { } profile || intent.Kind is not (ControlIntentKind.Navigate or ControlIntentKind.AvoidObstacle))
                return intent;
            var capability = PlatformCapabilityEvaluator.EvaluateStatic(profile);
            if (!capability.WindPropulsion.ProfileSupported || profile.Actuation.HasAnyActiveThruster)
                return intent;
            if (capability.SailNoGoHalfAngleDeg is not { } noGo || ObserveWind(capability, nowUtc) is not { } wind)
                return intent with { Reason = $"{intent.Reason}|SAIL_GUIDANCE_UNAVAILABLE:WIND_OR_NO_GO_ANGLE_UNKNOWN" };

            double hullM = profile.Physical.CollisionRadiusM;
            var sail = _sailGuidance.Resolve(estimate, intent.TargetPosition, wind, noGo,
                course => ObstacleStopRule.FreeWayM(estimate.Position, course, hullM, _loopWorld.ActiveObjects, nowUtc),
                // One length of the hull to turn in, and the way that it makes while it turns.
                2.0 * hullM + TackSeconds * estimate.LinearVelocity.Length);
            LastSailGuidance = sail;
            return intent with
            {
                TargetHeadingDeg = sail.HeadingDeg,
                Reason = $"{intent.Reason}|SAIL:{sail.Maneuver} windAngle={sail.WindAngleDeg:F0} leeway={sail.LeewayDeg:F0}"
            };
        }
    }
}

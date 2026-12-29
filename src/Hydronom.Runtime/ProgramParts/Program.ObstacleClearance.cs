using System;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Planners;

partial class Program
{
    internal sealed partial class RuntimeHostEngine
    {
        /// <summary>
        /// Least predicted distance for a turn when the vehicle cannot drive back. More than twice the largest measured error of the estimate
        /// (0.042 m). With less it stops, which is safe but can leave it without room to turn.
        /// </summary>
        private const double TightTurnReserveM = 0.1;
        private const double StandingMps = 0.15;
        private bool _turnCommitted, _noTurningRoom;

        /// <summary>Last verdict about the distance to obstacles. Null when nothing was judged. For display only.</summary>
        public Hydronom.Contracts.SilClearanceV1? LastClearance { get; private set; }
        public Hydronom.Runtime.Planning.RuntimePlanningSnapshot PlanningSnapshot => _planningCache.Snapshot(NowUtc());

        /// <summary>
        /// Decides between turning on and stopping in front of an obstacle, from the hull, the speed, the turn that the vehicle can make and the way
        /// that it needs to stop.
        /// </summary>
        private ControlIntent KeepClearOfObstacles(ControlIntent intent, VehicleState state, bool routeKeepsClear, DateTime nowUtc)
        {
            _noTurningRoom = false;
            LastClearance = null;
            if (_activeVehicleContext.Profile is not { } profile) return intent;
            double hullM = profile.Physical.CollisionRadiusM;
            var turn = BuildTurnModel();
            // A vehicle that cannot brake must stop within the distance that its plan keeps from obstacles. Otherwise one that appears late is hit.
            if (turn is not null && !_controlCapability.HasReverseAuthority)
                intent = intent with { DesiredForwardSpeedMps = Math.Min(intent.DesiredForwardSpeedMps, ObstacleStopRule.CoastingSpeedMps(
                    ReadDouble(_config, "Planning:SafetyMarginMeters", 1.25), turn.MassKg, turn.SurgeDragLinear, turn.SurgeDragQuadratic)) };
            var contact = ObstacleStopRule.DistanceToContactM(state, hullM, _loopWorld.ActiveObjects, nowUtc);
            bool turnsByPushing = _controlCapability.SurgeNPerYawNm > 0.0;
            // A vehicle that turns only by driving on must know its turn also at rest, before it starts to push.
            double? clearance = (turnsByPushing ? intent.Kind != ControlIntentKind.HoldPosition : intent.Kind == ControlIntentKind.Navigate && routeKeepsClear && contact is not null)
                ? turn?.PredictedClearanceM(state, intent.TargetPosition, intent.DesiredForwardSpeedMps, hullM, _loopWorld.ActiveObjects, nowUtc) : null;
            if (clearance is { } free)
            {
                // Giving up a turn half way is worse than ending it, so a turn that has begun goes on as long as it stays free.
                double wanted = !turnsByPushing ? ObstacleStopRule.ReserveM : _turnCommitted ? 0.0 : TightTurnReserveM;
                _turnCommitted = turnsByPushing && contact is not null && free >= wanted;
                LastClearance = new(double.IsFinite(free) ? free : null, contact, free >= wanted, false);
                if (free >= wanted) return contact is null ? intent : intent with { TurnKeepsClear = true };
                if (turnsByPushing)
                {
                    intent = intent with { TurnKeepsClear = false };
                    _noTurningRoom = state.LinearVelocity.Length < StandingMps;
                    LastClearance = LastClearance with { NoTurningRoom = _noTurningRoom };
                }
            }
            else _turnCommitted = false;
            if (LastClearance is null && contact is { } ahead) LastClearance = new(null, ahead, null, false);
            return contact is { } way ? intent with { DistanceToStopM = Math.Min(way, intent.DistanceToStopM ?? way) } : intent;
        }
    }
}

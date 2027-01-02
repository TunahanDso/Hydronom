using System;
using System.Linq;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Planners;
using Hydronom.Runtime.Scenarios.Runtime;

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
            // The way out of a boat's course has weighed all that moves. To stop in it for the boat itself would leave the vehicle where the boat goes.
            bool escaping = intent.Reason?.StartsWith(EscapeReason, StringComparison.Ordinal) == true;
            if (escaping) intent = intent with { DistanceToStopM = null };
            var objects = escaping ? _loopWorld.ActiveObjects.Where(o => !Moves(o)).ToArray() : _loopWorld.ActiveObjects;
            var contact = ObstacleStopRule.DistanceToContactM(state, hullM, objects, nowUtc);
            bool turnsByPushing = _controlCapability.SurgeNPerYawNm > 0.0;
            // A vehicle that turns only by driving on must know its turn also at rest, before it starts to push.
            double? clearance = (turnsByPushing ? intent.Kind != ControlIntentKind.HoldPosition : intent.Kind == ControlIntentKind.Navigate && routeKeepsClear && contact is not null)
                ? turn?.PredictedClearanceM(state, intent.TargetPosition, intent.DesiredForwardSpeedMps, hullM, objects, nowUtc) : null;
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

        /// <summary>The water carries a boat without side thrust onto the nearest obstacle, see <see cref="WayOutRule.BeginsNow"/>.</summary>
        private bool IsSetOnto(VehicleState state, RuntimeScenarioGeometrySnapshot geometry)
        {
            if (WaterBelowM is null || _controlCapability.CanGenerateLateralForce || !_controlCapability.CanGenerateYawMoment || !geometry.SoftBlocked || geometry.CollisionCandidate) return false;
            double x = geometry.NearestObstacleX - state.Position.X, y = geometry.NearestObstacleY - state.Position.Y, d = Math.Sqrt(x * x + y * y);
            if (d < 1e-3) return false;
            Vec3 drift = DriftWorldMps, v = state.LinearVelocity;
            return WayOutRule.BeginsNow(geometry.NearestClearanceMeters, (drift.X * x + drift.Y * y) / d, (v.X * x + v.Y * y) / d, Math.Sqrt(v.X * v.X + v.Y * v.Y));
        }

        private const string EscapeReason = "GEOMETRY_MOVING_OBSTACLE_ESCAPE";
        private double? _escapeCourseDeg;

        private static bool Moves(Hydronom.Core.World.Models.HydronomWorldObject o) => o.VelocityX * o.VelocityX + o.VelocityY * o.VelocityY >= 0.3 * 0.3;

        /// <summary>True when the object comes within the radius of a fixed place in the next 8 s.</summary>
        private static bool RunsOver(Hydronom.Core.World.Models.HydronomWorldObject o, Vec3 place, double radiusM, DateTime nowUtc)
        {
            var (x, y) = o.PositionAt(nowUtc);
            double rx = place.X - x, ry = place.Y - y, t = Math.Clamp((rx * o.VelocityX + ry * o.VelocityY) / (o.VelocityX * o.VelocityX + o.VelocityY * o.VelocityY), 0.0, 8.0);
            return t > 0.0 && Math.Pow(rx - o.VelocityX * t, 2) + Math.Pow(ry - o.VelocityY * t, 2) < radiusM * radiusM;
        }

        /// <summary>
        /// Way out of the safety distance of something that moves. Backing off slowly is right for a post; a boat comes after it. So the vehicle takes the course
        /// that keeps the greatest distance over the next seconds and uses the speed that it has. Null when the nearest obstacle stands still.
        /// </summary>
        private ControlIntent? EscapeFromMovingObstacle(VehicleState state, RuntimeScenarioGeometrySnapshot geometry, DateTime nowUtc)
        {
            const double horizonS = 14.0, turnDegPerS = 30.0;
            var objects = _loopWorld.ActiveObjects;
            double hull = _activeVehicleContext.Profile?.Physical.CollisionRadiusM ?? 0.5;
            // Either it is inside the safety distance already, or it soon runs over the place where the vehicle is, whether that stops or not.
            var nearest = geometry.CollisionCandidate ? objects.FirstOrDefault(o => o.Id == geometry.NearestObstacleId)
                : objects.Where(o => o.BlocksWay && Moves(o) && RunsOver(o, state.Position, o.FootprintRadiusM + hull + ObstacleStopRule.ReserveM, nowUtc))
                    .MinBy(o => { var (x, y) = o.PositionAt(nowUtc); return Math.Pow(x - state.Position.X, 2) + Math.Pow(y - state.Position.Y, 2); });
            if (nearest is null || !Moves(nearest) || !_controlCapability.CanGenerateYawMoment)
            {
                _escapeCourseDeg = null;
                return null;
            }
            double speed = ReadDouble(_config, "Planning:DesiredCruiseSpeedMps", 1.2), yaw = state.Orientation.YawDeg;
            var around = objects.Where(o => o.BlocksWay && o.FootprintRadiusM > 0.01).Select(o => (At: o.PositionAt(nowUtc), o.VelocityX, o.VelocityY, R: o.FootprintRadiusM + hull))
                .Where(o => Math.Abs(o.At.X - state.Position.X) < 60 && Math.Abs(o.At.Y - state.Position.Y) < 60).ToArray();
            double Worth(double courseDeg)
            {
                double c = Math.Cos(courseDeg * Math.PI / 180.0), s = Math.Sin(courseDeg * Math.PI / 180.0), turnS = Math.Abs(NormalizeAngleDegLocal(courseDeg - yaw)) / turnDegPerS, least = double.PositiveInfinity, last = 0.0;
                for (double t = 1.0; t <= horizonS; t += 1.0)
                {
                    double way = Math.Max(0.0, t - turnS) * speed, x = state.Position.X + c * way, y = state.Position.Y + s * way;
                    last = around.Min(o => Math.Sqrt(Math.Pow(o.At.X + o.VelocityX * t - x, 2) + Math.Pow(o.At.Y + o.VelocityY * t - y, 2)) - o.R);
                    least = Math.Min(least, last);
                }
                return least + 0.2 * Math.Min(20.0, last);
            }
            double best = Enumerable.Range(0, 24).Select(k => k * 15.0).MaxBy(Worth);
            // A vehicle that changes its mind while it turns stays where it is.
            if (_escapeCourseDeg is not { } kept || Worth(best) > Worth(kept) + 1.5) _escapeCourseDeg = kept = best;
            var to = new Vec3(state.Position.X + Math.Cos(kept * Math.PI / 180.0) * 12.0, state.Position.Y + Math.Sin(kept * Math.PI / 180.0) * 12.0, state.Position.Z);
            // The risk stands in the report of the geometry. In the intent it would only take the speed that the way out needs.
            return new ControlIntent(ControlIntentKind.Navigate, to, NormalizeAngleDegLocal(kept), speed, state.Position.Z, 0.0, true, true, false, 0.5,
                $"{EscapeReason} nearest={nearest.Id} clear={geometry.NearestClearanceMeters:F2}");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Abstractions;
using Hydronom.Core.Planning.Models;
using Hydronom.Core.World.Models;

namespace Hydronom.Core.Planning.Planners
{
    /// <summary>
    /// The one place that decides on which side of an obstacle the vehicle passes. It gives the direct path while that is free, otherwise the
    /// shortest way around, and an invalid path with the reason when there is none. One instance follows one vehicle: it remembers its route,
    /// so that two ways of nearly the same length do not alternate.
    /// </summary>
    public sealed class ObstacleAwareGlobalPlanner : IGlobalPlanner
    {
        private const double MovingMps = 0.05, EncounterHorizonS = 12.0, SweepS = 12.0, SweepStepS = 1.0, PaceMemoryS = 10.0, LeastWaterM = 0.4;

        private readonly DirectGlobalPlanner _direct = new();
        private IReadOnlyList<(double X, double Y)>? _route;
        private RouteStatus _status;
        private int _revision;
        private double? _paceMps;
        private DateTime? _pacedUtc;

        public PlannedPath PlanGlobal(PlanningContext context)
        {
            var safe = (context ?? PlanningContext.Idle).Sanitized();
            var direct = _direct.PlanGlobal(safe);
            if (direct.Points.Count < 2 || !direct.IsValid)
            {
                _route = null;
                return direct;
            }
            var start = direct.Points[0].Position;
            var target = direct.Points[^1];
            var goal = safe.Goal;
            var obstacles = Obstacles(safe, start, target.Position, out var ahead);
            ObstacleRoute Find(IReadOnlyList<RouteObstacle> those) => ObstacleRouteFinder.Find((start.X, start.Y), (target.Position.X, target.Position.Y),
                goal.AcceptanceRadiusMeters, those, safe.VehicleRadiusMeters, safe.SafetyMarginMeters, _route);
            // Better behind a moving obstacle than ahead of it. That is a preference: it never makes a target unreachable.
            var found = Find(ahead.Count > 0 ? [.. obstacles, .. ahead] : obstacles);
            if (!found.Found && ahead.Count > 0) found = Find(obstacles);
            if (found.Status == RouteStatus.Around && safe.WaterBelowM is { } water) found = AroundWithWater(found, water, start, target.Position, obstacles, Find);
            bool another = found.Status == RouteStatus.Around ? _route is null || !ObstacleRouteFinder.SameWay((start.X, start.Y), _route, found.Points, obstacles) : !found.Found && _status != found.Status;
            if (another) _revision++;
            found = found with { Revision = _revision };
            _status = found.Status;
            // A direct stretch in between does not end the way around. Another target or a lost way does.
            if (found.Status == RouteStatus.Around) _route = found.Points;
            else if (!found.Found || (_route is not null && Flat(target.Position, _route[^1].X, _route[^1].Y) > goal.AcceptanceRadiusMeters)) _route = null;
            if (!found.Found)
                return direct with
                {
                    Points = [],
                    IsValid = false,
                    RequiresReplan = true,
                    Route = found,
                    Source = nameof(ObstacleAwareGlobalPlanner),
                    Summary = Reason(found)
                };

            var points = new List<PlannedPathPoint> { direct.Points[0] };
            var from = start;
            double total = Math.Max(1e-6, RouteLength(start, found.Points)), way = 0.0;
            for (int i = 0; i < found.Points.Count; i++)
            {
                bool last = i == found.Points.Count - 1;
                var (x, y) = found.Points[i];
                way += Flat(from, x, y);
                // Height changes evenly along the way, so a flying or diving vehicle does not drop to the target height at the first corner.
                var at = new Vec3(x, y, last ? target.Position.Z : start.Z + (target.Position.Z - start.Z) * way / total);
                double heading = Flat(from, x, y) < 0.05 ? target.PreferredHeadingDeg : Math.Atan2(y - from.Y, x - from.X) * 180.0 / Math.PI;
                points.Add(last ? target with { Position = at, PreferredHeadingDeg = heading, ClearanceMeters = found.ClearanceM }
                    : new PlannedPathPoint
                    {
                        Id = $"route-{i}",
                        Position = at,
                        PreferredHeadingDeg = heading,
                        PreferredSpeedMps = goal.DesiredCruiseSpeedMps,
                        AcceptanceRadiusMeters = goal.AcceptanceRadiusMeters,
                        ClearanceMeters = found.ClearanceM,
                        IsMandatory = true,
                        Reason = "GLOBAL_ROUTE_POINT"
                    }.Sanitized());
                from = at;
            }
            points[0] = points[0] with { PreferredHeadingDeg = points[1].PreferredHeadingDeg };
            return direct with
            {
                Points = points,
                Risk = Risk(found, safe.SafetyMarginMeters, obstacles.Count),
                Route = found,
                Source = nameof(ObstacleAwareGlobalPlanner),
                Summary = found.Status == RouteStatus.Direct ? direct.Summary
                    : FormattableString.Invariant($"GLOBAL_ROUTE points={found.Points.Count} length={total:F1}m clear={found.ClearanceM:F2}m margin={found.MarginM:F2}m")
            };
        }

        /// <summary>
        /// A way around an obstacle leaves the way that the mission chose, and with it the water that was chosen. Where it comes over ground that is known to be too shallow,
        /// that ground is one more obstacle, and the way is searched again. Without such a way the shorter one stays: the vehicle still measures the depth itself.
        /// Negative infinity stands for a place where it cannot go at all, such as the river beside a bridge for wheels. Then there is no way around.
        /// </summary>
        private static ObstacleRoute AroundWithWater(ObstacleRoute found, Func<double, double, double> water, Vec3 start, Vec3 target, List<RouteObstacle> obstacles, Func<IReadOnlyList<RouteObstacle>, ObstacleRoute> find)
        {
            var those = new List<RouteObstacle>(obstacles);
            var way = found;
            for (int round = 0; round < 6; round++)
            {
                var shallow = Shallow(way.Points, water, start, target);
                if (shallow is not { } at) return way;
                those.Add(new($"shoal-{round}", at.X, at.Y, 0.5));
                way = find(those);
                if (!way.Found) break;
            }
            return Shallow(found.Points, water, start, target) is { } closed && double.IsNegativeInfinity(water(closed.X, closed.Y))
                ? new(RouteStatus.NoRoute, [], double.NaN, found.MarginM, obstacles.MinBy(o => Flat(start, o.X, o.Y)).Id) : found;
        }

        /// <summary>The shallowest place on a way that has too little water. Close to its ends nothing can be chosen: there the vehicle is, or was sent.</summary>
        private static (double X, double Y)? Shallow(IReadOnlyList<(double X, double Y)> points, Func<double, double, double> water, Vec3 start, Vec3 target)
        {
            (double X, double Y)? worst = null;
            double least = LeastWaterM, x = start.X, y = start.Y;
            foreach (var p in points)
            {
                double length = Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
                for (double s = 1.5; s <= length + 1.4; s += 1.5)
                {
                    double u = Math.Min(1, s / Math.Max(1e-6, length)), qx = x + (p.X - x) * u, qy = y + (p.Y - y) * u;
                    if (Flat(start, qx, qy) < 4 || Flat(target, qx, qy) < 4) continue;
                    if (water(qx, qy) is var w && w < least) (least, worst) = (w, (qx, qy));
                }
                (x, y) = p;
            }
            return worst;
        }

        /// <summary>Machine-readable reason of a missing route.</summary>
        public static string Reason(ObstacleRoute route) =>
            $"{(route.Status == RouteStatus.TargetOccupied ? "TARGET_OCCUPIED" : "NO_ROUTE")}:{route.BlockedBy ?? "unknown"}";

        private static PlanningRiskReport Risk(ObstacleRoute route, double wantedMarginM, int considered)
        {
            bool narrow = route.ClearanceM < wantedMarginM * 0.75;
            // A route is only given when it is free. A narrow one asks for care, never for a stop.
            double risk = considered == 0 ? 0.0 : !narrow ? 0.10
                : Math.Clamp(0.20 + 0.45 * (1.0 - route.ClearanceM / Math.Max(0.01, wantedMarginM)), 0.20, 0.65);
            return new PlanningRiskReport
            {
                RiskScore = risk,
                ObstacleRisk = risk,
                MinimumClearanceMeters = route.ClearanceM,
                ConsideredObjectCount = considered,
                RequiresSlowMode = narrow,
                Summary = narrow ? "ROUTE_NARROW" : "ROUTE_CLEAR"
            }.Sanitized();
        }

        /// <summary>
        /// Speed that the vehicle keeps on its way. It follows a higher speed at once and a lower one slowly: a vehicle that only slows down for a corner
        /// would otherwise expect to meet a moving obstacle later, plan a longer way around it, and slow down again.
        /// </summary>
        private double Pace(PlanningContext context)
        {
            var motion = context.VehicleState.LinearVelocity;
            double speed = Math.Sqrt(motion.X * motion.X + motion.Y * motion.Y), planned = Math.Min(context.MaxPlanSpeedMps, context.Goal.DesiredCruiseSpeedMps);
            double seconds = _pacedUtc is { } then ? (context.TimestampUtc - then).TotalSeconds : 0.0;
            _pacedUtc = context.TimestampUtc;
            if (_paceMps is not { } pace || seconds is < 0.0 or > PaceMemoryS) _paceMps = planned;
            else _paceMps = speed >= pace ? speed : pace - (pace - speed) * Math.Min(1.0, seconds / PaceMemoryS);
            return Math.Min(planned, Math.Max(_paceMps.Value, 0.3));
        }

        private List<RouteObstacle> Obstacles(PlanningContext context, Vec3 start, Vec3 goal, out List<RouteObstacle> ahead)
        {
            var list = new List<RouteObstacle>();
            ahead = [];
            double gx = goal.X - start.X, gy = goal.Y - start.Y, distance = Math.Max(1e-6, Math.Sqrt(gx * gx + gy * gy));
            double cruise = Pace(context);
            foreach (var o in context.WorldObjects)
            {
                double radius = o.FootprintRadiusM;
                if (!o.BlocksWay || radius <= 0.01) continue;
                var (x, y) = o.PositionAt(context.TimestampUtc);
                if (Math.Sqrt(o.VelocityX * o.VelocityX + o.VelocityY * o.VelocityY) <= MovingMps)
                {
                    list.Add(new(o.Id, x, y, radius));
                    continue;
                }
                // A moving obstacle counts where it will be when the vehicle comes near it, not where it is now.
                double vx = o.VelocityX - gx / distance * cruise, vy = o.VelocityY - gy / distance * cruise;
                double rx = x - start.X, ry = y - start.Y, closing = vx * vx + vy * vy;
                double t = closing < 1e-6 ? 0 : Math.Clamp(-(rx * vx + ry * vy) / closing, 0, EncounterHorizonS);
                list.Add(new(o.Id, x + o.VelocityX * t, y + o.VelocityY * t, radius, o.VelocityX, o.VelocityY));
                for (double later = SweepStepS; later <= SweepS; later += SweepStepS)
                    ahead.Add(new(o.Id, x + o.VelocityX * (t + later), y + o.VelocityY * (t + later), radius, o.VelocityX, o.VelocityY));
                double near = radius + context.VehicleRadiusMeters + context.SafetyMarginMeters;
                if (t > 0.5 && rx * rx + ry * ry < 4 * near * near) list.Add(new(o.Id, x, y, radius));
            }
            return list;
        }

        private static double RouteLength(Vec3 start, IReadOnlyList<(double X, double Y)> points)
        {
            double sum = 0, x = start.X, y = start.Y;
            foreach (var p in points)
            {
                sum += Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
                (x, y) = p;
            }
            return sum;
        }

        private static double Flat(Vec3 a, double x, double y) => Math.Sqrt((a.X - x) * (a.X - x) + (a.Y - y) * (a.Y - y));
    }
}

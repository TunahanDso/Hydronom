using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.World.Models;

namespace Hydronom.Core.Planning.Planners
{
    /// <summary>
    /// A vehicle that turns only by driving on needs room behind a waypoint to turn to the next one. Where an obstacle takes that room, it must come to
    /// the waypoint from another side. This class predicts both turns, into the waypoint and out of it, and gives the point to come from.
    /// </summary>
    public static class WaypointApproach
    {
        public const double EntryToleranceM = 0.5;
        private const int Directions = 24;
        private static readonly double[] Lengths = [2.5, 4.0];

        /// <returns>Null when the direct way is free, or when no other way is better.</returns>
        public static Vec3? EntryPoint(VehicleState state, Vec3 waypoint, Vec3 next, double toleranceM, TurnModel turn, double speedMps, double hullRadiusM,
            double wantedMarginM, IReadOnlyList<HydronomWorldObject> objects, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(turn);
            ArgumentNullException.ThrowIfNull(objects);
            // Where a moving obstacle will be on arrival is not known well enough to plan a manoeuvre between it and another one.
            var still = objects.Where(o => o.BlocksWay && o.FootprintRadiusM > 0.01 && o.VelocityX == 0.0 && o.VelocityY == 0.0).ToArray();
            if (!turn.IsKnown || still.Length == 0) return null;
            var obstacles = still.Select(o => new RouteObstacle(o.Id, o.X, o.Y, o.FootprintRadiusM)).ToArray();

            ObstacleRoute Way(Vec3 from, Vec3 to, double tolerance) => ObstacleRouteFinder.Find((from.X, from.Y), (to.X, to.Y), tolerance, obstacles, hullRadiusM, wantedMarginM);
            // The turn onto the way to the next waypoint, from the state in which this one is reached.
            bool LeavesFree(VehicleState there) => Way(there.Position, next, toleranceM) is { Found: true } way && way.Points.Count > 0 &&
                turn.Predict(there, new Vec3(way.Points[0].X, way.Points[0].Y, 0), speedMps, hullRadiusM, 0.5, still, nowUtc) is { ClearanceM: >= ObstacleStopRule.ReserveM };
            VehicleState Before(Vec3 point, double headingRad, double backM) => VehicleState.Zero with
            {
                Position = new Vec3(point.X - Math.Cos(headingRad) * backM, point.Y - Math.Sin(headingRad) * backM, 0),
                Orientation = new Orientation(0, 0, headingRad * 180.0 / Math.PI),
                LinearVelocity = new Vec3(Math.Cos(headingRad) * speedMps, Math.Sin(headingRad) * speedMps, 0)
            };

            if (Way(state.Position, waypoint, toleranceM) is not { Found: true } direct || direct.Points.Count == 0) return null;
            if (LeavesFree(Before(waypoint, LastHeading(state.Position, direct), toleranceM))) return null;

            Vec3? best = null;
            double shortest = double.PositiveInfinity;
            foreach (double length in Lengths)
                for (int i = 0; i < Directions; i++)
                {
                    double heading = 2.0 * Math.PI * i / Directions;
                    var entry = Before(waypoint, heading, length + toleranceM).Position;
                    if (Way(state.Position, entry, EntryToleranceM) is not { Found: true } way || way.Points.Count == 0) continue;
                    double total = length + Length(state.Position, way);
                    if (total >= shortest) continue;
                    var into = turn.Predict(Before(entry, LastHeading(state.Position, way), EntryToleranceM), waypoint, speedMps, hullRadiusM, toleranceM, still, nowUtc);
                    if (into is not { Reached: true, ClearanceM: >= ObstacleStopRule.ReserveM } || !LeavesFree(into.End)) continue;
                    (best, shortest) = (new Vec3(entry.X, entry.Y, waypoint.Z), total);
                }
            return best;
        }

        private static double LastHeading(Vec3 from, ObstacleRoute way)
        {
            var end = way.Points[^1];
            var before = way.Points.Count > 1 ? way.Points[^2] : (from.X, from.Y);
            return Math.Atan2(end.Y - before.Item2, end.X - before.Item1);
        }

        private static double Length(Vec3 from, ObstacleRoute way)
        {
            double sum = 0.0, x = from.X, y = from.Y;
            foreach (var p in way.Points)
            {
                sum += Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y));
                (x, y) = p;
            }
            return sum;
        }
    }
}

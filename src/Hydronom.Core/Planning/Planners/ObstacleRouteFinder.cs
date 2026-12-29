using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.Core.Planning.Planners
{
    /// <summary>A round area in the horizontal plane that the hull must stay out of.</summary>
    public readonly record struct RouteObstacle(string Id, double X, double Y, double RadiusM, double VelocityX = 0, double VelocityY = 0);

    public enum RouteStatus
    {
        /// <summary>The straight line to the target keeps the wanted distance.</summary>
        Direct = 0,
        /// <summary>The route goes around at least one obstacle.</summary>
        Around = 1,
        /// <summary>An obstacle covers the target so far that the vehicle cannot come within the tolerance.</summary>
        TargetOccupied = 2,
        /// <summary>Obstacles close every way, even with the smallest distance.</summary>
        NoRoute = 3
    }

    /// <param name="Points">Points after the start. The last one is the target, or the nearest free point within its tolerance.</param>
    /// <param name="ClearanceM">Smallest distance between hull and obstacle on the way. Infinite without obstacles.</param>
    /// <param name="MarginM">Distance that the route was planned with. Less than the wanted one only where the way is narrow.</param>
    /// <param name="BlockedBy">Obstacle that covers the target or stands in the direct way when there is no route.</param>
    public sealed record ObstacleRoute(RouteStatus Status, IReadOnlyList<(double X, double Y)> Points, double ClearanceM, double MarginM, string? BlockedBy)
    {
        /// <summary>Counts the decisions for another way: the first way around, a change of side, or the loss of every way.</summary>
        public int Revision { get; init; }

        public bool Found => Status is RouteStatus.Direct or RouteStatus.Around;
    }

    /// <summary>
    /// Shortest way around round obstacles. It searches the corners of polygons drawn around the obstacles, so it finds every way out of a pocket
    /// or around a wall, and a missing way is a proven result and not a time-out. No randomness: the same input gives the same route.
    /// </summary>
    public static class ObstacleRouteFinder
    {
        /// <summary>The collision guard of the Runtime takes over at 0.55 m between hull and obstacle. A route must stay outside of that.</summary>
        public const double SmallestMarginM = 0.7;

        private const int Corners = 12;
        // The vehicle never follows a route exactly. Its first leg may use this much of the margin, or it would have to return to each corner.
        private const double FollowSlackM = 0.3;
        // A new way must save this much. Otherwise two ways of equal length make the vehicle swing between them.
        private const double SwitchGainM = 0.5, SwitchGainShare = 0.1;
        private const double CrossingMps = 0.1;

        /// <param name="previous">Points of the route that the vehicle follows now. It is kept while it stays free and is not clearly longer.</param>
        public static ObstacleRoute Find((double X, double Y) start, (double X, double Y) goal, double goalToleranceM,
            IReadOnlyList<RouteObstacle> obstacles, double hullRadiusM, double wantedMarginM, IReadOnlyList<(double X, double Y)>? previous = null)
        {
            ArgumentNullException.ThrowIfNull(obstacles);
            wantedMarginM = Math.Max(wantedMarginM, SmallestMarginM);
            if (NearestFree(goal, goalToleranceM, obstacles, hullRadiusM, out string? cover) is not { } target)
                return new(RouteStatus.TargetOccupied, [], double.NaN, wantedMarginM, cover);

            foreach (double margin in new[] { wantedMarginM, (wantedMarginM + SmallestMarginM) / 2, SmallestMarginM }.Distinct())
            {
                var field = new Field(start, target, obstacles, hullRadiusM, margin);
                if (field.FreeFromStart(target)) return field.Route([target]);
                var kept = previous is null ? null : field.Keep(previous);
                var fresh = field.Search();
                if (fresh is null) continue;
                // The corners of a moving obstacle move too. The vehicle still passes on the side that it chose, as long as that costs little.
                if (kept is null && previous is { Count: > 0 } && Distance(previous[^1], target) <= 0.05 && Between(start, previous, fresh, obstacles) is { Count: > 0 } between)
                    kept = field.SearchOnTheOtherSide(fresh, between);
                double freshLength = Length(start, fresh);
                // Staying ahead of a crossing obstacle is a race. As soon as there is a way behind it, that way is better.
                if (kept is not null && PassesAhead(start, target, kept, obstacles) && !PassesAhead(start, target, fresh, obstacles)) kept = null;
                bool keep = kept is not null && Length(start, kept) <= freshLength * (1 + SwitchGainShare) + SwitchGainM;
                return field.Route(keep ? kept! : fresh);
            }
            return new(RouteStatus.NoRoute, [], double.NaN, SmallestMarginM, FirstOnLine(start, target, obstacles, hullRadiusM + SmallestMarginM));
        }

        /// <summary>Two ways are the same when no obstacle lies between them. Corners shift while the vehicle moves, so they say nothing about the side.</summary>
        internal static bool SameWay((double X, double Y) start, IReadOnlyList<(double X, double Y)> one, IReadOnlyList<(double X, double Y)> other, IReadOnlyList<RouteObstacle> obstacles) =>
            Between(start, one, other, obstacles).Count == 0;

        private static List<int> Between((double X, double Y) start, IReadOnlyList<(double X, double Y)> one, IReadOnlyList<(double X, double Y)> other, IReadOnlyList<RouteObstacle> obstacles)
        {
            List<(double X, double Y)> loop = [start, .. one, .. other.Reverse()];
            return [.. Enumerable.Range(0, obstacles.Count).Where(i => Turns(loop, obstacles[i]) != 0)];
        }

        private static bool PassesAhead((double X, double Y) start, (double X, double Y) goal, IReadOnlyList<(double X, double Y)> way, IReadOnlyList<RouteObstacle> obstacles)
        {
            double gx = goal.X - start.X, gy = goal.Y - start.Y, distance = Math.Max(1e-6, Math.Sqrt(gx * gx + gy * gy));
            foreach (var o in obstacles)
            {
                double across = (gx * o.VelocityY - gy * o.VelocityX) / distance;
                if (Math.Abs(across) < CrossingMps) continue;
                var p = NearestOn(start, way, (o.X, o.Y));
                double side = (gx * (p.Y - o.Y) - gy * (p.X - o.X)) / distance;
                if (side * across > 0) return true;
            }
            return false;
        }

        private static (double X, double Y) NearestOn((double X, double Y) start, IReadOnlyList<(double X, double Y)> way, (double X, double Y) to)
        {
            var nearest = start;
            foreach (var b in way)
            {
                var p = Nearest(start, b, to);
                if (Distance(p, to) < Distance(nearest, to)) nearest = p;
                start = b;
            }
            return nearest;
        }

        private static int Turns(List<(double X, double Y)> loop, RouteObstacle around)
        {
            double sum = 0;
            for (int i = 0; i < loop.Count; i++)
            {
                var (a, b) = (loop[i], loop[(i + 1) % loop.Count]);
                double ax = a.X - around.X, ay = a.Y - around.Y, bx = b.X - around.X, by = b.Y - around.Y;
                sum += Math.Atan2(ax * by - ay * bx, ax * bx + ay * by);
            }
            return (int)Math.Round(sum / (2 * Math.PI));
        }

        private static (double X, double Y)? NearestFree((double X, double Y) goal, double toleranceM, IReadOnlyList<RouteObstacle> obstacles,
            double hullRadiusM, out string? cover)
        {
            cover = null;
            var p = goal;
            for (int round = 0; round < 8; round++)
            {
                RouteObstacle? worst = null;
                double depth = 1e-6;
                foreach (var o in obstacles)
                {
                    double inside = o.RadiusM + hullRadiusM + SmallestMarginM - Distance(p, (o.X, o.Y));
                    if (inside > depth) (worst, depth) = (o, inside);
                }
                if (worst is not { } hit) return p;
                cover = hit.Id;
                double away = Distance(p, (hit.X, hit.Y)), reach = away + depth + 1e-3;
                p = away < 1e-6 ? (hit.X - reach, hit.Y) : (hit.X + (p.X - hit.X) / away * reach, hit.Y + (p.Y - hit.Y) / away * reach);
                // Stay well inside the tolerance. The arrival rule decides with the position error included.
                if (Distance(p, goal) > toleranceM * 0.6) return null;
            }
            return null;
        }

        private static string? FirstOnLine((double X, double Y) a, (double X, double Y) b, IReadOnlyList<RouteObstacle> obstacles, double grow) =>
            obstacles.Where(o => Distance(a, b, (o.X, o.Y)) < o.RadiusM + grow).OrderBy(o => Distance(a, (o.X, o.Y))).Select(o => o.Id).FirstOrDefault();

        private sealed class Field
        {
            private readonly (double X, double Y) _start, _goal;
            private readonly IReadOnlyList<RouteObstacle> _obstacles;
            private readonly double[] _keepOut, _keepOutFromStart;
            private readonly double _hull, _margin;
            private readonly List<(int Obstacle, (double X, double Y) End)> _barriers = [];

            public Field((double X, double Y) start, (double X, double Y) goal, IReadOnlyList<RouteObstacle> obstacles, double hull, double margin)
            {
                (_start, _goal, _obstacles, _hull, _margin) = (start, goal, obstacles, hull, margin);
                _keepOut = new double[obstacles.Count];
                _keepOutFromStart = new double[obstacles.Count];
                double loose = Math.Max(SmallestMarginM, margin - FollowSlackM);
                for (int i = 0; i < obstacles.Count; i++)
                {
                    var o = obstacles[i];
                    // Start or target may lie inside the wanted distance. The way must then lead out, never further in.
                    double target = Distance(goal, (o.X, o.Y)) - 1e-3;
                    _keepOut[i] = Math.Max(0, Math.Min(o.RadiusM + hull + margin, target));
                    _keepOutFromStart[i] = Math.Max(0, Math.Min(Math.Min(o.RadiusM + hull + loose, target), Distance(start, (o.X, o.Y)) - 1e-3));
                }
            }

            public bool FreeFromStart((double X, double Y) to) => Blocker(_start, to, _keepOutFromStart) < 0;

            private int Blocker((double X, double Y) a, (double X, double Y) b, double[] keepOut)
            {
                for (int i = 0; i < keepOut.Length; i++)
                    if (Distance(a, b, (_obstacles[i].X, _obstacles[i].Y)) < keepOut[i]) return i;
                foreach (var (obstacle, end) in _barriers)
                    if (Crosses(a, b, (_obstacles[obstacle].X, _obstacles[obstacle].Y), end)) return obstacle;
                return -1;
            }

            /// <summary>The rest of a former route from the last point that is in sight. Null when an obstacle has moved into it.</summary>
            public List<(double X, double Y)>? Keep(IReadOnlyList<(double X, double Y)> previous)
            {
                if (previous.Count == 0 || Distance(previous[^1], _goal) > 0.05) return null;
                int seen = previous.Count - 1;
                while (seen >= 0 && !FreeFromStart(previous[seen])) seen--;
                for (int k = Math.Max(0, seen); k + 1 < previous.Count; k++)
                    if (Blocker(previous[k], previous[k + 1], _keepOut) >= 0) return null;
                if (seen >= 0) return [.. previous.Skip(seen)];
                // The vehicle drifted a little and no longer sees its next corner. It goes to that corner, not to the other side of the obstacle.
                var back = previous.Count < 2 ? null : new Field(_start, previous[0], _obstacles, _hull, _margin).Search();
                return back is null ? null : [.. back, .. previous.Skip(1)];
            }

            /// <summary>A way that passes the given obstacles on the side where <paramref name="way"/> does not.</summary>
            public List<(double X, double Y)>? SearchOnTheOtherSide(IReadOnlyList<(double X, double Y)> way, List<int> obstacles)
            {
                foreach (int i in obstacles)
                {
                    var (x, y) = (_obstacles[i].X, _obstacles[i].Y);
                    var nearest = NearestOn(_start, way, (x, y));
                    double away = Distance(nearest, (x, y));
                    if (away > 1e-6) _barriers.Add((i, (x + (nearest.X - x) / away * 1e4, y + (nearest.Y - y) / away * 1e4)));
                }
                var found = Search();
                _barriers.Clear();
                return found;
            }

            private static bool Crosses((double X, double Y) a, (double X, double Y) b, (double X, double Y) c, (double X, double Y) d)
            {
                static double Side((double X, double Y) p, (double X, double Y) q, (double X, double Y) r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
                return Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0;
            }

            public List<(double X, double Y)>? Search()
            {
                // Only obstacles that stand in a way matter. Adding them one by one keeps the search small.
                var used = new HashSet<int>();
                int first = Blocker(_start, _goal, _keepOutFromStart);
                if (first >= 0) used.Add(first);
                while (true)
                {
                    var hits = new HashSet<int>();
                    var way = Search(used, hits);
                    hits.ExceptWith(used);
                    if (hits.Count == 0) return way;
                    used.UnionWith(hits);
                }
            }

            private List<(double X, double Y)>? Search(HashSet<int> used, HashSet<int> hits)
            {
                var nodes = new List<(double X, double Y)> { _start, _goal };
                foreach (int i in used.Order())
                {
                    double r = _keepOut[i] / Math.Cos(Math.PI / Corners) + 1e-3;
                    for (int k = 0; k < Corners; k++)
                    {
                        double angle = 2 * Math.PI * k / Corners;
                        var p = (_obstacles[i].X + r * Math.Cos(angle), _obstacles[i].Y + r * Math.Sin(angle));
                        int cover = Blocker(p, p, _keepOut);
                        if (cover < 0) nodes.Add(p); else hits.Add(cover);
                    }
                }
                var cost = Enumerable.Repeat(double.PositiveInfinity, nodes.Count).ToArray();
                var from = new int[nodes.Count];
                var done = new bool[nodes.Count];
                var open = new PriorityQueue<int, (double, int)>();
                cost[0] = 0;
                open.Enqueue(0, (Distance(_start, _goal), 0));
                while (open.TryDequeue(out int n, out _))
                {
                    if (done[n]) continue;
                    done[n] = true;
                    if (n == 1)
                    {
                        var way = new List<(double X, double Y)>();
                        for (int k = 1; k != 0; k = from[k]) way.Insert(0, nodes[k]);
                        return way;
                    }
                    for (int m = 1; m < nodes.Count; m++)
                    {
                        double next = cost[n] + Distance(nodes[n], nodes[m]);
                        if (done[m] || next >= cost[m] - 1e-9) continue;
                        int hit = Blocker(nodes[n], nodes[m], n == 0 ? _keepOutFromStart : _keepOut);
                        if (hit >= 0) { hits.Add(hit); continue; }
                        (cost[m], from[m]) = (next, n);
                        open.Enqueue(m, (next + Distance(nodes[m], _goal), m));
                    }
                }
                return null;
            }

            public ObstacleRoute Route(IReadOnlyList<(double X, double Y)> points)
            {
                double clearance = double.PositiveInfinity;
                var a = _start;
                foreach (var b in points)
                {
                    foreach (var o in _obstacles) clearance = Math.Min(clearance, Distance(a, b, (o.X, o.Y)) - o.RadiusM - _hull);
                    a = b;
                }
                return new(points.Count == 1 ? RouteStatus.Direct : RouteStatus.Around, points, clearance, _margin, null);
            }
        }

        private static double Length((double X, double Y) start, IReadOnlyList<(double X, double Y)> points)
        {
            double sum = 0;
            foreach (var p in points) { sum += Distance(start, p); start = p; }
            return sum;
        }

        private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        private static double Distance((double X, double Y) a, (double X, double Y) b, (double X, double Y) p) => Distance(Nearest(a, b, p), p);

        private static (double X, double Y) Nearest((double X, double Y) a, (double X, double Y) b, (double X, double Y) p)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, squared = dx * dx + dy * dy;
            double t = squared < 1e-12 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / squared, 0, 1);
            return (a.X + t * dx, a.Y + t * dy);
        }
    }
}

using System.Globalization;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Vehicles;

namespace Hydronom.Studio.Client.Projects;

/// <param name="Target">Handle of the waypoint or object that it is about, or empty.</param>
public sealed record ScenarioFinding(bool Blocks, string Key, string Target, params object[] Values)
{
    public string Text => Localizer.Instance.Format(Key, Values);
    public override string ToString() => Text;
}

/// <summary>
/// Looks for mistakes in a scenario before it runs. Only findings that block stop a run. The rest are geometry facts; they do not predict
/// what the Runtime's planner will do.
/// </summary>
public static class ScenarioCheck
{
    /// <summary>The Runtime's own arrival threshold (Task:ArriveThresholdM). A smaller tolerance has no effect.</summary>
    public const double RuntimeArrivalThresholdM = 0.75;

    public static IReadOnlyList<ScenarioFinding> Run(StudioProject project, VehicleProfileSummary? vehicle)
    {
        var found = project.Problems().Select(p => new ScenarioFinding(true, p, "")).ToList();
        if (project.World.Any(o => !o.IsValid()) || project.Waypoints.Any(w => !w.ToLeg().IsValid())) return found; // The rest needs sound numbers.
        void Note(string key, string target, params object[] values) => found.Add(new(false, key, target, values));
        static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        double clear = vehicle?.CollisionRadiusM ?? 0, width = vehicle?.WidthM ?? 0;
        var solid = project.World.Where(o => o.AffectsRuntime).ToArray();
        var gates = project.World.Where(o => o.Kind == WorldObjectKind.Gate).ToArray();

        foreach (var o in solid.Where(o => Math.Sqrt(o.X * o.X + o.Y * o.Y) <= o.RadiusM + clear)) Note("scenario.startBlocked", "ob:" + o.Id, o.Id);
        foreach (var o in project.World.Where(o => Math.Sqrt(o.X * o.X + o.Y * o.Y) > project.GeofenceRadiusM)) Note("scenario.outside", "ob:" + o.Id, o.Id);
        foreach (var g in gates.Where(g => width > 0 && g.WidthM < width * 1.5)) Note("scenario.gateNarrow", "ob:" + g.Id, g.Id, N(g.WidthM), N(width));
        foreach (var pair in solid.SelectMany((a, i) => solid.Skip(i + 1).Select(b => (a, b))).Where(p => width > 0 && Gap(p.a, p.b) is > 0 and var gap && gap < 2 * clear))
            Note("scenario.gapNarrow", "ob:" + pair.b.Id, pair.a.Id, pair.b.Id, N(Gap(pair.a, pair.b)));

        double x = 0, y = 0, z = 0, length = 0, waiting = 0;
        var passed = new HashSet<string>();
        for (int i = 0; i < project.Waypoints.Count; i++)
        {
            var w = project.Waypoints[i];
            string target = $"wp:{i + 1}";
            bool vertical = w.ToLeg().IsVertical;
            var (nx, ny) = vertical ? (x, y) : (w.X, w.Y);
            double leg = Math.Sqrt(Math.Pow(nx - x, 2) + Math.Pow(ny - y, 2) + Math.Pow(w.Z - z, 2));
            length += leg;
            waiting += w.HoldSeconds;
            if (!vertical)
            {
                foreach (var o in solid)
                {
                    double toPoint = Math.Sqrt(Math.Pow(nx - o.X, 2) + Math.Pow(ny - o.Y, 2));
                    if (toPoint > o.RadiusM && toPoint <= o.RadiusM + clear) Note("scenario.pointClose", target, i + 1, o.Id, N(toPoint - o.RadiusM), N(clear));
                    else if (toPoint > o.RadiusM && ToSegment(o.X, o.Y, x, y, nx, ny) < o.RadiusM) Note("scenario.legCrosses", target, i + 1, o.Id);
                }
                foreach (var g in gates.Where(g => Crosses(g, x, y, nx, ny))) passed.Add(g.Id);
                if (i > 0 && leg < 0.01) Note("scenario.samePoint", target, i + 1, i);
                else if (w.ToleranceM is { } t && i > 0 && leg <= t) Note("scenario.toleranceSkips", target, i + 1, N(t), N(leg));
            }
            if (w.ToleranceM < RuntimeArrivalThresholdM) Note("scenario.toleranceSmall", target, i + 1, N(w.ToleranceM!.Value), N(RuntimeArrivalThresholdM));
            (x, y, z) = (nx, ny, w.Z);
        }
        foreach (var g in gates.Where(g => !passed.Contains(g.Id))) Note("scenario.gateMissed", "ob:" + g.Id, g.Id);
        if (vehicle?.MaxForwardSpeedMps is > 0 and var top && length / top + waiting is var least && least > project.TimeLimitSeconds)
            Note("scenario.timeShort", "", N(project.TimeLimitSeconds), N(length), N(top), N(least));
        return found;
    }

    private static double Gap(WorldObject a, WorldObject b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2)) - a.RadiusM - b.RadiusM;

    private static double ToSegment(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay, l = dx * dx + dy * dy, t = l > 0 ? Math.Clamp(((px - ax) * dx + (py - ay) * dy) / l, 0, 1) : 0;
        return Math.Sqrt(Math.Pow(px - ax - dx * t, 2) + Math.Pow(py - ay - dy * t, 2));
    }

    /// <summary>The straight leg goes through the opening in the direction of the gate.</summary>
    private static bool Crosses(WorldObject g, double ax, double ay, double bx, double by)
    {
        var (s, c) = Math.SinCos(g.YawDeg * Math.PI / 180);
        double along(double x, double y) => (x - g.X) * c + (y - g.Y) * s;
        double side(double x, double y) => (y - g.Y) * c - (x - g.X) * s;
        double from = along(ax, ay), to = along(bx, by);
        return from < 0 && to >= 0 && Math.Abs(side(ax, ay) + (side(bx, by) - side(ax, ay)) * from / (from - to)) <= g.WidthM / 2;
    }
}

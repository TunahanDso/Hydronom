using System.Text.Json;

namespace Hydronom.AutonomyBenchmark;

public static class ScenarioCatalog
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    public static IReadOnlyList<ScenarioDefinition> LoadDirectory(string directory)
    {
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"Scenario directory not found: {directory}");

        var list = new List<ScenarioDefinition>();
        foreach (var path in Directory.GetFiles(directory, "*.json").OrderBy(p => p, StringComparer.Ordinal))
            list.Add(LoadFile(path));

        var families = list.Select(s => s.Family).Distinct().OrderBy(x => x).ToArray();
        if (list.Count < 20)
            throw new InvalidOperationException($"At least 20 scenario definitions are required, found {list.Count}.");
        for (int family = 1; family <= 20; family++)
        {
            if (!families.Contains(family))
                throw new InvalidOperationException($"Scenario family {family} is missing.");
        }

        return list;
    }

    public static ScenarioDefinition LoadFile(string path)
    {
        var json = File.ReadAllText(path);
        var scenario = JsonSerializer.Deserialize<ScenarioDefinition>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Scenario file deserialized to null: {path}");
        Validate(scenario, path);
        return scenario;
    }

    public static void Validate(ScenarioDefinition scenario, string path)
    {
        if (string.IsNullOrWhiteSpace(scenario.ScenarioId))
            throw new InvalidOperationException($"ScenarioId missing in {path}");
        if (scenario.Family is < 1 or > 20)
            throw new InvalidOperationException($"Family must be 1..20 in {path}");
        if (scenario.Mission.Waypoints.Count == 0)
            throw new InvalidOperationException($"Waypoints missing in {path}");
        if (scenario.RequiredInterfaces.Count == 0)
            throw new InvalidOperationException($"RequiredInterfaces missing in {path}");
        if (scenario.Acceptance.RequireEnclosedChannel && scenario.ChannelInnerWidthM is null)
            throw new InvalidOperationException($"Enclosed channel scenario {scenario.ScenarioId} must declare ChannelInnerWidthM.");
        if (scenario.Family == 1)
        {
            if (scenario.Mission.Obstacles.Count < 8)
                throw new InvalidOperationException("Narrow channel must be enclosed by a wall chain, not two open buoys.");
            bool hasPort = scenario.Mission.Obstacles.Any(o => o.Y > 0.5);
            bool hasStbd = scenario.Mission.Obstacles.Any(o => o.Y < -0.5);
            bool hasAft = scenario.Mission.Obstacles.Any(o => o.X < -1.0);
            bool hasFwd = scenario.Mission.Obstacles.Any(o => o.X > 14.0);
            if (!hasPort || !hasStbd || !hasAft || !hasFwd)
                throw new InvalidOperationException("Narrow channel walls must enclose port, starboard, aft and forward so the vehicle cannot go around.");
        }
        if (scenario.Family is 5 or 19)
        {
            var mover = scenario.Mission.Obstacles.FirstOrDefault(o =>
                Math.Abs(o.VelocityXMps ?? 0) > 1e-9 || Math.Abs(o.VelocityYMps ?? 0) > 1e-9);
            if (mover is null)
                throw new InvalidOperationException($"{scenario.ScenarioId} must declare a moving obstacle with non-zero velocity.");
            if (!PathIntersection.CrossesTransit(mover, scenario.Mission.Waypoints[^1]))
                throw new InvalidOperationException($"{scenario.ScenarioId} moving obstacle does not intersect the vehicle transit.");
        }
    }
}

public static class PathIntersection
{
    public static bool CrossesTransit(ObstacleSpec obstacle, WaypointSpec goal)
    {
        double vx = obstacle.VelocityXMps ?? 0;
        double vy = obstacle.VelocityYMps ?? 0;
        if (Math.Abs(vx) < 1e-12 && Math.Abs(vy) < 1e-12)
            return false;

        // Transit is the straight segment from origin to the goal in XY.
        double gx = goal.X, gy = goal.Y;
        double glen = Math.Sqrt(gx * gx + gy * gy);
        if (glen < 1e-6)
            return false;

        for (int i = 0; i <= 400; i++)
        {
            double t = i * 0.25;
            double ox = obstacle.X + vx * t;
            double oy = obstacle.Y + vy * t;
            double proj = (ox * gx + oy * gy) / glen;
            if (proj < 0 || proj > glen)
                continue;
            double cx = gx * (proj / glen);
            double cy = gy * (proj / glen);
            double dist = Math.Sqrt((ox - cx) * (ox - cx) + (oy - cy) * (oy - cy));
            if (dist <= obstacle.RadiusM + 0.8)
                return true;
        }
        return false;
    }
}

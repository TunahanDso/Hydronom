namespace Hydronom.Core.World.Models;

/// <summary>
/// Runtime içinde kullanılan genel dünya objesi.
/// Scenario objeleri bu modele bind edilir.
/// </summary>
public sealed record HydronomWorldObject
{
    public string Id { get; init; } = string.Empty;

    public string Kind { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Layer { get; init; } = "mission";

    public double X { get; init; }

    public double Y { get; init; }

    public double Z { get; init; }

    public double Radius { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    public double YawDeg { get; init; }

    /// <summary>Observed motion in the horizontal plane. Zero for a fixed object.</summary>
    public double VelocityX { get; init; }

    public double VelocityY { get; init; }

    /// <summary>Time that the position belongs to. Null for a charted object.</summary>
    public DateTime? ObservedUtc { get; init; }

    public bool IsActive { get; init; } = true;

    public bool IsBlocking { get; init; }

    public Dictionary<string, string> Tags { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Radius of the circle that covers the object in the horizontal plane. Planner and collision guard use the same one.</summary>
    public double FootprintRadiusM => Math.Max(Radius, Math.Max(Width, Height) * 0.5);

    /// <summary>
    /// The vehicle must keep away from it. Guidance marks count only when they are blocking themselves, and an object can declare that it is no obstacle.
    /// </summary>
    public bool BlocksWay => IsActive && IsObstacleLike &&
        (Kind.Equals("no_go_zone", StringComparison.OrdinalIgnoreCase) || Tag("isNoGoZone", "true") ||
         !(Tag("geometryObstacle", "false") || Tag("collisionObstacle", "false") || Tag("treatAsObstacle", "false") ||
           (Tag("isCompleted", "true") && Tag("missionMarker", "true"))));

    private bool Tag(string key, string value) => Tags.TryGetValue(key, out var found) && value.Equals(found, StringComparison.OrdinalIgnoreCase);

    /// <summary>Position at a time near the observation. A position that is old does not run on for ever.</summary>
    public (double X, double Y) PositionAt(DateTime utc)
    {
        double age = ObservedUtc is { } seen && utc > seen ? Math.Min(5.0, (utc - seen).TotalSeconds) : 0.0;
        return (X + VelocityX * age, Y + VelocityY * age);
    }

    public bool IsObstacleLike =>
        IsBlocking ||
        Kind.Equals("obstacle", StringComparison.OrdinalIgnoreCase) ||
        Kind.Equals("buoy", StringComparison.OrdinalIgnoreCase) ||
        Kind.Equals("no_go_zone", StringComparison.OrdinalIgnoreCase);
}
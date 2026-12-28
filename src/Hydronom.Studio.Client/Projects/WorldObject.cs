using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Projects;

public enum WorldObjectKind { Buoy, Obstacle, NoGoZone, Gate, StartZone, FinishZone, MissionObject }

/// <summary>State of one layer of the world editor. A hidden object still reaches the Runtime.</summary>
public sealed record WorldLayer(string Name, bool Visible = true, bool Locked = false);

/// <summary>
/// Something placed in the world. Buoys, obstacles and no-go zones reach the Runtime as circles (X, Y, radius), which it
/// senses and plans around. Every other member and every other kind only changes the picture and Studio's own evaluation.
/// </summary>
/// <param name="WidthM">Opening of a gate.</param>
/// <param name="YawDeg">Direction in which a gate is passed.</param>
/// <param name="Group">Objects of one group are selected and moved together. Empty means no group.</param>
/// <param name="Layer">Layer of the editor. Empty is the default layer.</param>
public sealed record WorldObject(string Id, WorldObjectKind Kind, double X, double Y, double Z = 0, double RadiusM = 0.4, double HeightM = 0.8,
    double WidthM = 0, double YawDeg = 0, string Note = "", string Group = "", string Layer = "")
{
    public const int MaxScenery = 256;

    public bool AffectsRuntime => Kinds.AffectsRuntime(Kind);
    public SilObstacleV1 ToObstacle() => new(Id, X, Y, RadiusM, Kinds.Wire(Kind));
    public VizObstacleNodeV1 ToNode() => new(Id, X, Y, Z, RadiusM, HeightM, Kinds.Wire(Kind), WidthM, YawDeg);

    public bool IsValid() => Enum.IsDefined(Kind) && Group != null && Layer != null && !string.IsNullOrWhiteSpace(Id) && double.IsFinite(X + Y + Z + YawDeg) && RadiusM is > 0 and <= 50 &&
        HeightM is > 0 and <= 500 && WidthM is >= 0 and <= 500 && (Kind != WorldObjectKind.Gate || WidthM > 0);

    public static WorldObject Create(WorldObjectKind kind, string id, double x, double y) => kind switch
    {
        WorldObjectKind.Obstacle => new(id, kind, x, y, 0, 0.8, 1.5),
        WorldObjectKind.NoGoZone => new(id, kind, x, y, 0, 3, 1.5),
        WorldObjectKind.Gate => new(id, kind, x, y, 0, 0.2, 1.6, 3),
        WorldObjectKind.StartZone or WorldObjectKind.FinishZone => new(id, kind, x, y, 0, 2, 0.5),
        WorldObjectKind.MissionObject => new(id, kind, x, y, 0, 0.3, 0.6),
        _ => new(id, kind, x, y)
    };

    /// <summary>Older projects and recordings do not tell buoys from other obstacles, but Studio named its buoys.</summary>
    public static WorldObject From(SilObstacleV1 o)
    {
        var kind = o.Kind switch
        {
            SilObstacleV1.NoGoZone => WorldObjectKind.NoGoZone,
            SilObstacleV1.Obstacle when !o.Id.StartsWith("buoy", StringComparison.OrdinalIgnoreCase) => WorldObjectKind.Obstacle,
            _ => WorldObjectKind.Buoy
        };
        return new(o.Id, kind, o.X, o.Y, 0, o.RadiusM, Math.Clamp(o.RadiusM * 1.6, 0.6, 4));
    }

    public static class Kinds
    {
        public static bool AffectsRuntime(WorldObjectKind kind) => kind is WorldObjectKind.Buoy or WorldObjectKind.Obstacle or WorldObjectKind.NoGoZone;

        public static string Wire(WorldObjectKind kind) => kind switch
        {
            WorldObjectKind.Obstacle => VizObjectKindV1.Obstacle,
            WorldObjectKind.NoGoZone => VizObjectKindV1.NoGoZone,
            WorldObjectKind.Gate => VizObjectKindV1.Gate,
            WorldObjectKind.StartZone => VizObjectKindV1.StartZone,
            WorldObjectKind.FinishZone => VizObjectKindV1.FinishZone,
            WorldObjectKind.MissionObject => VizObjectKindV1.MissionObject,
            _ => VizObjectKindV1.Buoy
        };

        public static string IdStem(WorldObjectKind kind) => kind switch
        {
            WorldObjectKind.NoGoZone => "zone", WorldObjectKind.StartZone => "start", WorldObjectKind.FinishZone => "finish", WorldObjectKind.MissionObject => "object",
            _ => kind.ToString().ToLowerInvariant()
        };
    }
}

using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>What a click in the edited world does. A null kind with <paramref name="PlacesWaypoint"/> unset only selects.</summary>
public sealed record WorldTool(WorldObjectKind? Kind, bool PlacesWaypoint = false)
{
    public string Label => Localizer.Instance[PlacesWaypoint ? "tool.waypoint" : Kind is { } k ? "object." + k : "tool.select"];
    /// <summary>Tells whether the Runtime will know the placed object.</summary>
    public string Effect => Localizer.Instance[PlacesWaypoint ? "tool.waypointEffect" : Kind is not { } k ? "tool.selectEffect" : WorldObject.Kinds.AffectsRuntime(k) ? "tool.affects" : "tool.picture"];
    public override string ToString() => Label; // Read by screen readers.
    public bool AffectsRuntime => PlacesWaypoint || Kind is { } k && WorldObject.Kinds.AffectsRuntime(k);
}

public sealed class WorldRow(WorldObject value, Action<WorldRow> changed) : ObservableObject
{
    private WorldObject _value = value;
    public WorldObject Value => _value;
    public string Id => _value.Id;
    public WorldObjectKind Kind => _value.Kind;
    public string KindText => Localizer.Instance["object." + Kind];
    public bool AffectsRuntime => _value.AffectsRuntime;
    public string Effect => Localizer.Instance[AffectsRuntime ? "tool.affects" : "tool.picture"];
    public override string ToString() => Id;
    public bool IsGate => Kind == WorldObjectKind.Gate;
    public bool HasRadius => !IsGate;
    public double X { get => _value.X; set => Change(_value with { X = value }); }
    public double Y { get => _value.Y; set => Change(_value with { Y = value }); }
    public double Z { get => _value.Z; set => Change(_value with { Z = value }); }
    public double RadiusM { get => _value.RadiusM; set => Change(_value with { RadiusM = value }); }
    public double HeightM { get => _value.HeightM; set => Change(_value with { HeightM = value }); }
    public double WidthM { get => _value.WidthM; set => Change(_value with { WidthM = value }); }
    public double YawDeg { get => _value.YawDeg; set => Change(_value with { YawDeg = value }); }
    public string Note { get => _value.Note; set => Change(_value with { Note = value ?? "" }); }

    private void Change(WorldObject next)
    {
        if (next == _value || !double.IsFinite(next.X + next.Y + next.Z + next.RadiusM + next.HeightM + next.WidthM + next.YawDeg)) return;
        _value = next;
        changed(this);
    }

    internal void Load(WorldObject value)
    {
        if (value == _value) return;
        _value = value;
        RaiseAll();
    }

    internal void RaiseAll()
    {
        foreach (string n in new[] { nameof(X), nameof(Y), nameof(Z), nameof(RadiusM), nameof(HeightM), nameof(WidthM), nameof(YawDeg), nameof(Note), nameof(KindText), nameof(Effect) }) Raise(n);
    }
}

/// <summary>The world editor: placing, picking, moving and deleting objects and waypoints in the simulation viewport.</summary>
public sealed partial class StudioAppViewModel
{
    private bool _objectIsLatest;
    private WorldTool _tool = AllTools[1];
    private static readonly WorldTool[] AllTools = [new(null), new(null, PlacesWaypoint: true), .. Enum.GetValues<WorldObjectKind>().Select(k => new WorldTool(k))];

    public IReadOnlyList<WorldTool> Tools => [.. AllTools];
    public WorldTool Tool { get => _tool; set { if (value != null) Set(ref _tool, value); } }

    // ---- Picking in the viewport -----------------------------------------------------------------------------
    public bool CanPlace => EditRoute && (Tool.PlacesWaypoint || Tool.Kind != null);

    public IReadOnlyList<SceneHandle> Handles
    {
        get
        {
            if (!EditRoute) return [];
            var points = Waypoints.Where(w => w.HasPlanarTarget).Select(w => new SceneHandle($"wp:{w.Number}", w.X, w.Y, w.Z, $"WP {w.Number}", !_objectIsLatest && ReferenceEquals(w, SelectedWaypoint), true));
            return [.. points, .. World.Select(o => new SceneHandle($"ob:{o.Id}", o.X, o.Y, o.Z, o.Id, _objectIsLatest && ReferenceEquals(o, SelectedObject), true))];
        }
    }

    public void SelectHandle(string id)
    {
        if (WaypointOf(id) is { } w) { SelectedWaypoint = w; _objectIsLatest = false; InspectorIndex = 1; }
        else if (ObjectOf(id) is { } o) { SelectedObject = o; _objectIsLatest = true; InspectorIndex = 1; }
        RefreshCommands();
    }

    public void MoveHandle(string id, PlanarPoint to)
    {
        if (WaypointOf(id) is { } w) MoveWaypointTo(w.Number, to);
        else if (ObjectOf(id) is { } o) Replace(o.Id, x => x with { X = Math.Round(to.X, 2), Y = Math.Round(to.Y, 2) });
    }

    public void Place(PlanarPoint at) { if (Tool.Kind is { } kind) AddObject(kind, at); else if (Tool.PlacesWaypoint) AddWaypoint(at); }

    private WaypointRow? WaypointOf(string id) => Waypoints.FirstOrDefault(w => id == $"wp:{w.Number}");
    private WorldRow? ObjectOf(string id) => World.FirstOrDefault(o => id == $"ob:{o.Id}");

    // ---- Objects ---------------------------------------------------------------------------------------------
    public void AddObject(WorldObjectKind kind, PlanarPoint at) => Add(WorldObject.Create(kind, FreeObjectId(kind), Math.Round(at.X, 2), Math.Round(at.Y, 2)));

    private void Add(WorldObject added)
    {
        if (!CanEditMission) return;
        int same = World.Count(o => o.AffectsRuntime == added.AffectsRuntime);
        if (same >= (added.AffectsRuntime ? SilRouteV1.MaxObstacles : WorldObject.MaxScenery)) { Log(LogLevel.Warning, "object.limit", same); return; }
        Change(p => p with { World = [.. p.World, added] });
        SelectedObject = World[^1];
        _objectIsLatest = true;
        InspectorIndex = 1;
    }

    private string FreeObjectId(WorldObjectKind kind)
    {
        string stem = WorldObject.Kinds.IdStem(kind);
        int n = 1;
        while (World.Any(o => o.Id == $"{stem}-{n}")) n++;
        return $"{stem}-{n}";
    }

    private void Replace(string id, Func<WorldObject, WorldObject> edit) => Change(p => p with { World = p.World.Select(o => o.Id == id ? edit(o) : o).ToArray() });

    private void DuplicateObject()
    {
        var o = SelectedObject!.Value;
        Add(o with { Id = FreeObjectId(o.Kind), Y = o.Y + Math.Max(1, 2.5 * (o.Kind == WorldObjectKind.Gate ? o.WidthM / 2 : o.RadiusM)) });
    }

    private void RemoveObject()
    {
        string id = SelectedObject!.Id;
        SelectedObject = null;
        Change(p => p with { World = p.World.Where(o => o.Id != id).ToArray() });
    }

    /// <summary>Deletes what was selected last, a waypoint or an object.</summary>
    private void DeleteSelection() { if (_objectIsLatest) RemoveObject(); else RemoveWaypoint(); }

    private void LoadWorld(IReadOnlyList<WorldObject> objects)
    {
        if (World.Select(o => (o.Id, o.Kind)).SequenceEqual(objects.Select(o => (o.Id, o.Kind))))
        {
            foreach (var (row, value) in World.Zip(objects)) row.Load(value);
            return;
        }
        string? selected = SelectedObject?.Id;
        World.Clear();
        foreach (var o in objects) World.Add(new WorldRow(o, row => Replace(row.Id, _ => row.Value)));
        SelectedObject = World.FirstOrDefault(o => o.Id == selected);
    }
}

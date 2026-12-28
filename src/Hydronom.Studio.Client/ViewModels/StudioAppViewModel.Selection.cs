using System.Collections.ObjectModel;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>A layer of the world editor. Hiding is a matter of the editor only.</summary>
public sealed class WorldLayerRow(string name, bool visible, bool locked, int count, Action<string, bool, bool> changed) : ObservableObject
{
    public string Name => name;
    public string Title => name.Length == 0 ? Localizer.Instance["world.layerDefault"] : name;
    public string Count => $"{count}";
    public bool Visible { get => visible; set { if (value != visible) changed(name, value, locked); } }
    public bool Locked { get => locked; set { if (value != locked) changed(name, visible, value); } }
    public override string ToString() => Title;
}

/// <summary>World editor: selection of several things, groups, layers, snapping, clipboard, measuring and the scenario check.</summary>
public sealed partial class StudioAppViewModel
{
    // ---- Selection -------------------------------------------------------------------------------------------
    private readonly HashSet<string> _picked = [];

    private string PrimaryHandle => _objectIsLatest ? SelectedObject is { } o ? "ob:" + o.Id : "" : SelectedWaypoint is { } w ? $"wp:{w.Number}" : "";
    /// <summary>Handles of everything that is selected. The primary one is included.</summary>
    private HashSet<string> Picked
    {
        get
        {
            var picked = _picked.Where(h => WaypointOf(h) != null || ObjectOf(h) != null).ToHashSet();
            // A selection made in a list or in the tree replaces the one made in the viewport.
            if (PrimaryHandle is { Length: > 0 } primary && !picked.Contains(primary)) picked = [primary];
            return picked;
        }
    }
    public int SelectionCount => Picked.Count;
    public bool HasSelection => SelectionCount > 0;
    public string SelectionText => Text.Format("world.selected", SelectionCount);

    public void SelectHandle(string id, bool add)
    {
        if (WaypointOf(id) is null && ObjectOf(id) is null) return;
        // The members of a group are selected together.
        var together = ObjectOf(id)?.Value.Group is { Length: > 0 } group ? World.Where(o => o.Value.Group == group).Select(o => "ob:" + o.Id).ToArray() : [id];
        var picked = Picked;
        bool remove = add && picked.Contains(id);
        if (!add && picked.Count > 1 && picked.Contains(id)) together = [.. picked]; // Grabbing one of several keeps the others for a drag.
        if (!add) picked = [];
        if (remove) picked.ExceptWith(together); else picked.UnionWith(together);
        string primary = remove ? picked.FirstOrDefault() ?? "" : id;
        SetSelection(picked, primary);
        InspectorIndex = 1;
    }

    private void SetSelection(IEnumerable<string> handles, string primary)
    {
        var next = handles.ToArray();
        if (WaypointOf(primary) is { } w) { SelectedWaypoint = w; _objectIsLatest = false; }
        else if (ObjectOf(primary) is { } o) { SelectedObject = o; _objectIsLatest = true; }
        else { SelectedWaypoint = null; SelectedObject = null; _objectIsLatest = false; }
        _picked.Clear();
        _picked.UnionWith(next);
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        Raise(nameof(SelectionCount)); Raise(nameof(SelectionText)); Raise(nameof(HasSelection));
        RefreshCommands();
    }

    private void SelectAll()
    {
        string[] all = [.. Handles.Where(h => h.CanMove).Select(h => h.Id)];
        SetSelection(all, all.Contains(PrimaryHandle) ? PrimaryHandle : all.FirstOrDefault() ?? "");
    }

    // ---- Editing several things ------------------------------------------------------------------------------
    /// <summary>One change, and one undo step, for all selected things. Locked layers stay as they are.</summary>
    private void EditSelection(Func<string, PlanarPoint, PlanarPoint> move)
    {
        var picked = Picked;
        static PlanarPoint Round(PlanarPoint p) => new(Math.Round(p.X, 2), Math.Round(p.Y, 2));
        Change(p => p with
        {
            Waypoints = p.Waypoints.Select((w, i) => picked.Contains($"wp:{i + 1}") && w.Kind == SilLegKindV2.Waypoint && Round(move($"wp:{i + 1}", new(w.X, w.Y))) is var to ? w with { X = to.X, Y = to.Y } : w).ToArray(),
            World = p.World.Select(o => picked.Contains("ob:" + o.Id) && !p.LayerOf(o).Locked && Round(move("ob:" + o.Id, new(o.X, o.Y))) is var to ? o with { X = to.X, Y = to.Y } : o).ToArray()
        });
    }

    private PlanarPoint? PositionOf(string handle) => WaypointOf(handle) is { } w ? new(w.X, w.Y) : ObjectOf(handle) is { } o ? new(o.X, o.Y) : null;

    public void MoveHandle(string id, PlanarPoint to)
    {
        if (PositionOf(id) is not { } from) return;
        to = Snapped(to);
        if (!Picked.Contains(id)) SetSelection([id], id);
        EditSelection((handle, at) => handle == id ? to : new(at.X + to.X - from.X, at.Y + to.Y - from.Y));
    }

    private void Align(bool x)
    {
        if (PositionOf(PrimaryHandle) is { } line) EditSelection((_, at) => x ? at with { X = line.X } : at with { Y = line.Y });
    }

    /// <summary>Equal distances between the two outer things, along the longer side of the selection.</summary>
    private void Distribute()
    {
        var at = Picked.Select(h => (Handle: h, At: PositionOf(h)!)).ToArray();
        double Side(Func<PlanarPoint, double> c) => at.Max(a => c(a.At)) - at.Min(a => c(a.At));
        bool alongX = Side(p => p.X) >= Side(p => p.Y);
        double Of(PlanarPoint p) => alongX ? p.X : p.Y;
        var order = at.OrderBy(a => Of(a.At)).ToArray();
        double first = Of(order[0].At), step = (Of(order[^1].At) - first) / (order.Length - 1);
        var target = order.Select((a, i) => (a.Handle, Value: first + i * step)).ToDictionary(a => a.Handle, a => a.Value);
        EditSelection((handle, p) => alongX ? p with { X = target[handle] } : p with { Y = target[handle] });
    }

    private WorldObject[] PickedObjects { get { var picked = Picked; return World.Where(o => picked.Contains("ob:" + o.Id)).Select(o => o.Value).ToArray(); } }

    private string FreeGroup(IEnumerable<string> used) => Enumerable.Range(1, int.MaxValue).Select(n => Text.Format("world.groupName", n)).First(n => !used.Contains(n));

    private void Regroup(string? name)
    {
        var ids = PickedObjects.Select(o => o.Id).ToHashSet();
        Change(p => p with { World = p.World.Select(o => ids.Contains(o.Id) ? o with { Group = name ?? FreeGroup(p.World.Select(x => x.Group)) } : o).ToArray() });
    }

    private void DeleteSelection()
    {
        var picked = Picked;
        SetSelection([], "");
        Change(p => p with
        {
            Waypoints = p.Waypoints.Where((_, i) => !picked.Contains($"wp:{i + 1}")).ToArray(),
            World = p.World.Where(o => !picked.Contains("ob:" + o.Id) || p.LayerOf(o).Locked).ToArray()
        });
    }

    // ---- Clipboard -------------------------------------------------------------------------------------------
    private (MissionPoint[] Points, WorldObject[] Objects) _clipboard = ([], []);
    private int _pasted;

    private void Copy()
    {
        var picked = Picked;
        _clipboard = (Waypoints.Where(w => picked.Contains($"wp:{w.Number}")).Select(w => w.Value).ToArray(), PickedObjects);
        _pasted = 0;
        RefreshCommands();
    }

    private void Paste()
    {
        var (points, objects) = _clipboard;
        if (_project!.Waypoints.Count + points.Length > SilMissionV2.MaxLegs) { Log(LogLevel.Warning, "object.limit", _project.Waypoints.Count); return; }
        foreach (bool affects in new[] { true, false })
        {
            int same = World.Count(o => o.AffectsRuntime == affects);
            if (objects.Any(o => o.AffectsRuntime == affects) && same + objects.Count(o => o.AffectsRuntime == affects) > (affects ? SilRouteV1.MaxObstacles : WorldObject.MaxScenery))
            {
                Log(LogLevel.Warning, "object.limit", same);
                return;
            }
        }
        double shift = ++_pasted * Math.Max(1, GridStep.Value);
        var used = World.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        var groups = new Dictionary<string, string>();
        var added = objects.Select(o =>
        {
            string stem = WorldObject.Kinds.IdStem(o.Kind);
            string id = Enumerable.Range(1, int.MaxValue).Select(n => $"{stem}-{n}").First(used.Add);
            // Copies of a group form a group of their own.
            if (o.Group.Length > 0 && !groups.ContainsKey(o.Group)) groups[o.Group] = FreeGroup(World.Select(x => x.Value.Group).Concat(groups.Values));
            return o with { Id = id, X = Math.Round(o.X + shift, 2), Y = Math.Round(o.Y + shift, 2), Group = o.Group.Length > 0 ? groups[o.Group] : "" };
        }).ToArray();
        int first = _project.Waypoints.Count;
        Change(p => p with { Waypoints = [.. p.Waypoints, .. points.Select(w => w with { X = Math.Round(w.X + shift, 2), Y = Math.Round(w.Y + shift, 2) })], World = [.. p.World, .. added] });
        string[] handles = [.. points.Select((_, i) => $"wp:{first + i + 1}"), .. added.Select(o => "ob:" + o.Id)];
        SetSelection(handles, handles[^1]);
    }

    // ---- Grid and measuring ----------------------------------------------------------------------------------
    private SnapStep _gridStep = GridStepList[0];
    private readonly List<PlanarPoint> _measured = [];
    private static readonly SnapStep[] GridStepList = [new(0, "m"), new(0.1, "m"), new(0.5, "m"), new(1, "m"), new(5, "m")];
    public IReadOnlyList<SnapStep> GridSteps => GridStepList;
    public SnapStep GridStep { get => _gridStep; set { if (value != null) Set(ref _gridStep, value); } }
    private PlanarPoint Snapped(PlanarPoint p) => new(GizmoMath.Snap(p.X, GridStep.Value, 2), GizmoMath.Snap(p.Y, GridStep.Value, 2));

    public MeasureTarget Measuring => EditRoute && Tool.Measures ? MeasureTarget.Ground : MeasureTarget.None;
    public void Measure(Vector3SiV1 at)
    {
        if (_measured.Count == 2) _measured.Clear();
        _measured.Add(new(at.X, at.Y));
        Raise(nameof(MeasureText));
    }

    public string MeasureText
    {
        get
        {
            if (!Tool.Measures) return "";
            if (_measured is not [var a, var b]) return Text[_measured.Count == 0 ? "measure.first" : "measure.second"];
            double x = b.X - a.X, y = b.Y - a.Y;
            return Text.Format("measure.ground", Show.N(Math.Sqrt(x * x + y * y), "0.00"), Show.N(x, "0.00"), Show.N(y, "0.00"), Show.N(Math.Atan2(y, x) * 180 / Math.PI, "0.0"));
        }
    }

    public IReadOnlyList<SceneMark> Marks => Measuring == MeasureTarget.None || _measured.Count == 0 ? []
        : [new(new(_measured[0].X, _measured[0].Y, 0), new(_measured[^1].X, _measured[^1].Y, 0), _measured.Count == 2 ? $"{Show.N(Math.Sqrt(Math.Pow(_measured[1].X - _measured[0].X, 2) + Math.Pow(_measured[1].Y - _measured[0].Y, 2)), "0.00")} m" : "")];

    // ---- Layers ----------------------------------------------------------------------------------------------
    private string _newLayer = "";
    public ObservableCollection<WorldLayerRow> WorldLayers { get; } = [];
    public string NewLayer { get => _newLayer; set { if (Set(ref _newLayer, value ?? "")) RefreshCommands(); } }
    /// <summary>What the editor draws. The Runtime still receives hidden objects.</summary>
    private IReadOnlyList<WorldObject> VisibleWorld => _project is null ? [] : _project.World.Where(o => _project.LayerOf(o).Visible).ToArray();

    private void MoveToLayer(string name)
    {
        var ids = PickedObjects.Select(o => o.Id).ToHashSet();
        Change(p => p with { World = p.World.Select(o => ids.Contains(o.Id) ? o with { Layer = name } : o).ToArray() });
        NewLayer = "";
    }

    private void SetLayer(string name, bool visible, bool locked) =>
        Change(p => p with { Layers = [.. p.Layers.Where(l => l.Name != name), .. visible && !locked ? Array.Empty<WorldLayer>() : [new WorldLayer(name, visible, locked)]] });

    // ---- Scenario check --------------------------------------------------------------------------------------
    public ObservableCollection<ScenarioFinding> Scenario { get; } = [];
    public bool IsScenarioClean => HasProject && Scenario.Count == 0;
    public ScenarioFinding? SelectedFinding
    {
        get => null;
        set { if (value is { Target.Length: > 0 }) SelectHandle(value.Target, add: false); }
    }

    /// <summary>Brings layers, the scenario check and the selection in line with the project.</summary>
    private void RefreshWorldTools()
    {
        if (_project is not { } p) return;
        WorldLayers.Clear();
        foreach (var layer in p.World.Select(o => o.Layer).Append("").Distinct().Order(StringComparer.CurrentCulture))
        {
            var state = p.Layers.FirstOrDefault(l => l.Name == layer) ?? new(layer);
            WorldLayers.Add(new(layer, state.Visible, state.Locked, p.World.Count(o => o.Layer == layer), SetLayer));
        }
        var found = ScenarioCheck.Run(p, _vehicle);
        Scenario.Clear();
        foreach (var f in found) Scenario.Add(f);
        Raise(nameof(IsScenarioClean));
        SelectionChanged();
    }

    public RelayCommand SelectAllCommand { get; private set; } = null!;
    public RelayCommand CopySelectionCommand { get; private set; } = null!;
    public RelayCommand PasteCommand { get; private set; } = null!;
    public RelayCommand GroupCommand { get; private set; } = null!;
    public RelayCommand UngroupCommand { get; private set; } = null!;
    public RelayCommand AlignXCommand { get; private set; } = null!;
    public RelayCommand AlignYCommand { get; private set; } = null!;
    public RelayCommand DistributeCommand { get; private set; } = null!;
    public RelayCommand ToLayerCommand { get; private set; } = null!;

    private RelayCommand[] CreateSelectionCommands()
    {
        SelectAllCommand = new(SelectAll, () => EditRoute);
        CopySelectionCommand = new(Copy, () => CanEditMission && HasSelection);
        PasteCommand = new(Paste, () => CanEditMission && _clipboard.Points.Length + _clipboard.Objects.Length > 0);
        GroupCommand = new(() => Regroup(null), () => CanEditMission && PickedObjects.Length > 1);
        UngroupCommand = new(() => Regroup(""), () => CanEditMission && PickedObjects.Any(o => o.Group.Length > 0));
        AlignXCommand = new(() => Align(x: true), () => CanEditMission && SelectionCount > 1);
        AlignYCommand = new(() => Align(x: false), () => CanEditMission && SelectionCount > 1);
        DistributeCommand = new(Distribute, () => CanEditMission && SelectionCount > 2);
        ToLayerCommand = new(p => MoveToLayer(p as string ?? NewLayer.Trim()), _ => CanEditMission && PickedObjects.Length > 0);
        return [SelectAllCommand, CopySelectionCommand, PasteCommand, GroupCommand, UngroupCommand, AlignXCommand, AlignYCommand, DistributeCommand, ToLayerCommand];
    }
}

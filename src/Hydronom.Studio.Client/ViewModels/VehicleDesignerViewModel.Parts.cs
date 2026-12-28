using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>One line of the component tree.</summary>
public sealed record DesignPart(string Id, string Title, string Detail, IReadOnlyList<DesignPart> Children)
{
    public override string ToString() => Title; // Read by screen readers.
}

public sealed record SnapStep(double Value, string Unit)
{
    public override string ToString() => Value == 0 ? Localizer.Instance["snap.off"] : $"{Show.N(Value, "0.###")} {Unit}";
}

/// <summary>Component tree, transform handles, measuring and the checks that Studio itself makes on a vehicle.</summary>
public sealed partial class VehicleDesignerViewModel
{
    private const string Body = "body", Mass = "mass", Buoyancy = "buoyancy", Mesh = "mesh";
    private const double G = 9.80665;

    // ---- Component tree --------------------------------------------------------------------------------------
    private string _fixedPart = Body;
    private bool _syncingPart;

    public ObservableCollection<DesignPart> Parts { get; } = [];
    private string PartId => _mount?.HandleId ?? _fixedPart;
    public DesignPart? SelectedPart
    {
        get => Flatten(Parts).FirstOrDefault(p => p.Id == PartId);
        set { if (value != null && !_syncingPart) SelectPart(value.Id); }
    }

    private static IEnumerable<DesignPart> Flatten(IEnumerable<DesignPart> parts) => parts.SelectMany(p => Flatten(p.Children).Prepend(p));

    public void SelectPart(string id)
    {
        if (Actuators.Concat(SensorMounts).FirstOrDefault(r => r.HandleId == id) is { } row) Select(row);
        else
        {
            _fixedPart = id;
            Select(null);
            TabIndex = id switch { Thrusters => 1, Sensors => 2, Mesh => 3, _ => 0 };
        }
        RaisePart();
    }

    private void BuildParts()
    {
        if (_summary is not { } s) return;
        DesignPart Mount(MountRow r) => new(r.HandleId, r.Name, r.Enabled ? r.Kind : $"{r.Kind} · {L["design.partOff"]}", []);
        var inner = new List<DesignPart> { new(Mass, L["prop.centerOfMass"], $"{Show.N(s.MassKg)} kg", []) };
        if (PlaceOf(Buoyancy) != null) inner.Add(new(Buoyancy, L["prop.centerOfBuoyancy"], "", []));
        inner.Add(new(Mesh, L["design.tabGeometry"], L[HasMesh ? "design.partImported" : "design.partGenerated"], []));
        inner.Add(new(Thrusters, L["tree.actuators"], $"{Actuators.Count}", Actuators.Select(Mount).ToArray()));
        inner.Add(new(Sensors, L["tree.sensors"], $"{SensorMounts.Count}", SensorMounts.Select(Mount).ToArray()));
        DesignPart[] next = [new(Body, s.DisplayName, s.PlatformKind, inner)];
        if (!Flatten(next).Select(p => (p.Id, p.Title, p.Detail)).SequenceEqual(Flatten(Parts).Select(p => (p.Id, p.Title, p.Detail))))
        {
            _syncingPart = true;
            Parts.Clear();
            foreach (var p in next) Parts.Add(p);
            _syncingPart = false;
        }
        RaisePart();
    }

    private void RaisePart()
    {
        foreach (string name in new[] { nameof(SelectedPart), nameof(CanTurnPart), nameof(TurnsPart), nameof(MeasureText), nameof(HasMeasure) }) Raise(name);
    }

    /// <summary>File and path of the position that belongs to a part. Null when the package does not have it.</summary>
    private (string File, string Path)? PlaceOf(string part)
    {
        if (_package is null) return null;
        (string File, string Path)? at = null;
        if (part == Mass) at = ("physical.json", "mass.centerOfMassM");
        else if (part == Mesh) at = (VehiclePackageDocument.VisualFile, "mesh.offsetM");
        else if (part == Buoyancy)
        {
            var (file, path) = _package.Section("buoyancy");
            at = (file, path.Length == 0 ? "centerOfBuoyancyM" : path + ".centerOfBuoyancyM");
        }
        else if (part.Split(':') is [var array, var index]) at = (Place(array).File, $"{array}.{index}.positionM");
        return at is { } a && _package.Get(a.File, a.Path) is JsonObject ? a : null;
    }

    private Vector3SiV1 ReadVector(string file, string path)
    {
        double At(string member) => _package!.Get(file, $"{path}.{member}") is JsonValue v && v.TryGetValue<double>(out double d) ? d : 0;
        return new(At("x"), At("y"), At("z"));
    }

    private static JsonObject Json(Vector3SiV1 v, int decimals)
    {
        double R(double x) => Math.Round(x, decimals) + 0.0; // Adding zero turns -0 into 0.
        return new() { ["x"] = R(v.X), ["y"] = R(v.Y), ["z"] = R(v.Z) };
    }

    // ---- Transform handles -----------------------------------------------------------------------------------
    private bool _turns, _ownAxes;
    private SnapStep _moveSnap = MoveSnaps[2], _turnSnap = TurnSnaps[2];
    private (Vector3SiV1 Origin, Vector3SiV1[] Axes, SceneMark Mark)? _preview;

    public static IReadOnlyList<SnapStep> MoveSnaps { get; } = [new(0, "m"), new(0.005, "m"), new(0.01, "m"), new(0.05, "m"), new(0.1, "m")];
    public static IReadOnlyList<SnapStep> TurnSnaps { get; } = [new(0, "°"), new(1, "°"), new(5, "°"), new(15, "°"), new(45, "°")];
    public IReadOnlyList<SnapStep> MoveSnapSteps => MoveSnaps;
    public IReadOnlyList<SnapStep> TurnSnapSteps => TurnSnaps;
    public SnapStep MoveSnap { get => _moveSnap; set { if (value != null) Set(ref _moveSnap, value); } }
    public SnapStep TurnSnap { get => _turnSnap; set { if (value != null) Set(ref _turnSnap, value); } }

    /// <summary>A centre of mass has a place but no direction.</summary>
    public bool CanTurnPart => PlaceOf(PartId) != null && PartId is not (Mass or Buoyancy);
    public bool TurnsPart { get => _turns && CanTurnPart; set => Set(ref _turns, value); }
    /// <summary>Handles along the axes of the part instead of the vehicle's.</summary>
    public bool OwnAxes { get => _ownAxes; set => Set(ref _ownAxes, value); }

    private static readonly Vector3SiV1[] VehicleAxes = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];

    private Vector3SiV1[] AxesOf(string part, (string File, string Path) at)
    {
        if (part is Mass or Buoyancy) return VehicleAxes;
        string owner = at.Path[..at.Path.LastIndexOf('.')];
        if (_mount is not { Array: Thrusters }) return GizmoMath.Frame(ReadVector(at.File, owner + ".rotationDeg"));
        var forward = GizmoMath.Unit(ReadVector(at.File, owner + ".direction"));
        var (u, v) = GizmoMath.Across(forward);
        return [forward, u, v];
    }

    public SceneGizmo? Gizmo
    {
        get
        {
            if (!CanEdit || IsMeasuring || PlaceOf(PartId) is not { } at) return null;
            if (_preview is { } p) return new(p.Origin, p.Axes, Extent * 0.22, TurnsPart);
            return new(ReadVector(at.File, at.Path), OwnAxes ? AxesOf(PartId, at) : VehicleAxes, Extent * 0.22, TurnsPart);
        }
    }

    public void DragGizmo(int axis, double amount, bool done)
    {
        _preview = null;
        if (Gizmo is not { } gizmo || PlaceOf(PartId) is not { } at || !double.IsFinite(amount)) return;
        var axes = gizmo.Axes.ToArray();
        string name = "XYZ"[axis].ToString();
        if (gizmo.Turns)
        {
            double degrees = GizmoMath.Snap(amount, TurnSnap.Value, 2);
            if (done) { if (degrees != 0) Turn(at, axes[axis], degrees); return; }
            var facing = GizmoMath.Turn(AxesOf(PartId, at)[0], axes[axis], degrees);
            var turned = OwnAxes ? axes.Select(a => GizmoMath.Turn(a, axes[axis], degrees)).ToArray() : axes;
            _preview = (gizmo.Origin, turned, new(gizmo.Origin, GizmoMath.Add(gizmo.Origin, facing, gizmo.LengthM * 1.4), $"{name} {Signed(degrees, "0.##")}°"));
            return;
        }
        // Along a vehicle axis the coordinate itself lands on the grid. Along an own axis the distance does.
        double from = OwnAxes ? 0 : GizmoMath.Dot(gizmo.Origin, axes[axis]);
        double metres = GizmoMath.Snap(from + amount, MoveSnap.Value, 4) - from;
        if (amount == 0) metres = 0;
        var to = GizmoMath.Add(gizmo.Origin, axes[axis], metres);
        if (done) { if (metres != 0) _guard(() => Change(p => p.Set(at.File, at.Path, Json(to, 4)))); return; }
        _preview = (to, axes, new(gizmo.Origin, to, $"{name} {Signed(metres, "0.####")} m"));
    }

    private static string Signed(double value, string format) => (value > 0 ? "+" : "") + Show.N(value, format);

    private void Turn((string File, string Path) at, Vector3SiV1 axis, double degrees)
    {
        string owner = at.Path[..at.Path.LastIndexOf('.')];
        if (_mount is { Array: Thrusters })
        {
            var direction = GizmoMath.Turn(ReadVector(at.File, owner + ".direction"), axis, degrees);
            _guard(() => Change(p => p.Set(at.File, owner + ".direction", Json(direction, 6))));
        }
        else
        {
            var frame = GizmoMath.Frame(ReadVector(at.File, owner + ".rotationDeg")).Select(a => GizmoMath.Turn(a, axis, degrees)).ToArray();
            _guard(() => Change(p => p.Set(at.File, owner + ".rotationDeg", Json(GizmoMath.RollPitchYaw(frame), 3))));
        }
    }

    // ---- Measuring and scale ---------------------------------------------------------------------------------
    private readonly List<Vector3SiV1> _measured = [];
    private bool _measuring;
    private string _realLength = "";

    public bool IsMeasuring
    {
        get => _measuring;
        set { if (Set(ref _measuring, value)) { _measured.Clear(); RaisePart(); RefreshCommands(); } }
    }
    public MeasureTarget Measuring => IsMeasuring ? MeasureTarget.VehicleSurface : MeasureTarget.None;
    public string RealLength { get => _realLength; set => Set(ref _realLength, value); }
    public RelayCommand CalibrateCommand { get; private set; } = null!;
    public bool HasMeasure => _measured.Count == 2;
    public string MeasureText
    {
        get
        {
            if (!IsMeasuring) return "";
            if (_measured is not [var a, var b]) return L[_measured.Count == 0 ? "measure.first" : "measure.second"];
            var d = GizmoMath.Add(b, a, -1);
            return $"{Show.N(GizmoMath.Length(d), "0.000")} m  (X {Show.N(d.X, "0.000")} · Y {Show.N(d.Y, "0.000")} · Z {Show.N(d.Z, "0.000")})";
        }
    }

    public void Measure(Vector3SiV1 at)
    {
        if (!IsMeasuring) return;
        if (_measured.Count == 2) _measured.Clear();
        _measured.Add(at);
        RaisePart();
        RefreshCommands();
    }

    /// <summary>Scales the imported picture so that the measured line has its real length. The profile's dimensions stay as declared.</summary>
    private void Calibrate()
    {
        double real = (double)UnitText.Parse(RealLength, "m"), drawn = GizmoMath.Length(GizmoMath.Add(_measured[1], _measured[0], -1));
        double factor = real / drawn, scale = _package!.Get(VehiclePackageDocument.VisualFile, "mesh.scale")!.GetValue<double>() * factor;
        if (!(factor > 0) || !(scale is > 0 and <= 1e5)) throw new InvalidDataException(L["design.calibrateRange"]);
        var mesh = (JsonObject)_package.Get(VehiclePackageDocument.VisualFile, "mesh")!.DeepClone();
        // The offset grows with the model, so that the measured points stay on the same spots of the picture.
        var offset = ReadVector(VehiclePackageDocument.VisualFile, "mesh.offsetM");
        mesh["scale"] = Math.Round(scale, 8);
        mesh["offsetM"] = Json(new(offset.X * factor, offset.Y * factor, offset.Z * factor), 5);
        Change(p => p.Set(VehiclePackageDocument.VisualFile, "mesh", mesh));
        for (int i = 0; i < _measured.Count; i++) _measured[i] = new(_measured[i].X * factor, _measured[i].Y * factor, _measured[i].Z * factor);
        RealLength = "";
        RaisePart();
    }

    public IReadOnlyList<SceneMark> Marks
    {
        get
        {
            var marks = new List<SceneMark>();
            if (_preview is { } p) marks.Add(p.Mark);
            if (_measured is [var a, ..]) marks.Add(new(a, _measured[^1], HasMeasure ? $"{Show.N(GizmoMath.Length(GizmoMath.Add(_measured[1], a, -1)), "0.000")} m" : ""));
            return marks;
        }
    }

    // ---- Checks made by Studio -------------------------------------------------------------------------------
    /// <summary>Findings of Studio. The Runtime's verdict stays separate and decides alone.</summary>
    public ObservableCollection<string> StudioNotes { get; } = [];

    private void RefreshMassNotes(VehicleProfileSummary s, double displacedKg)
    {
        StudioNotes.Clear();
        var inertia = ReadVector("physical.json", "mass.inertiaKgM2");
        var center = ReadVector("physical.json", "mass.centerOfMassM");
        double Box(double a, double b) => s.MassKg * (a * a + b * b) / 12;
        Derived.Add(new ValueRow("prop.boxInertia", $"{Show.N(Box(s.WidthM, s.HeightM), "0.###")} · {Show.N(Box(s.LengthM, s.HeightM), "0.###")} · {Show.N(Box(s.LengthM, s.WidthM), "0.###")}", "kg·m²"));
        double[] sorted = [.. new[] { inertia.X, inertia.Y, inertia.Z }.Order()];
        if (sorted[2] > (sorted[0] + sorted[1]) * 1.0001) StudioNotes.Add(L.Format("design.note.inertia", Show.N(sorted[2], "0.####"), Show.N(sorted[0] + sorted[1], "0.####")));
        if (Outside(center, s) > 0) StudioNotes.Add(L["design.note.comOutside"]);
        if (PlaceOf(Buoyancy) is { } at && s.Domain is VizSceneDomainV1.Underwater or VizSceneDomainV1.SurfaceSea && displacedKg > 0)
        {
            double arm = ReadVector(at.File, at.Path).Z - center.Z;
            Derived.Add(new ValueRow("prop.buoyancyArm", Show.N(arm, "0.###"), "m"));
            if (s.Domain == VizSceneDomainV1.Underwater && arm <= 0) StudioNotes.Add(L["design.note.trim"]);
            if (s.Domain == VizSceneDomainV1.SurfaceSea && displacedKg < s.MassKg) StudioNotes.Add(L.Format("design.note.sinks", Show.N(displacedKg), Show.N(s.MassKg)));
        }
        foreach (var d in s.Actuators.Concat(s.Sensors).Where(d => Outside(d.PositionM, s) > 0.5 * Extent)) StudioNotes.Add(L.Format("design.note.mountOutside", d.Name, Show.N(Outside(d.PositionM, s))));
    }

    /// <summary>Distance from the declared box around the body origin.</summary>
    private static double Outside(Vector3SiV1 p, VehicleProfileSummary s) =>
        GizmoMath.Length(new(Math.Max(0, Math.Abs(p.X) - s.LengthM / 2), Math.Max(0, Math.Abs(p.Y) - s.WidthM / 2), Math.Max(0, Math.Abs(p.Z) - s.HeightM / 2)));
}

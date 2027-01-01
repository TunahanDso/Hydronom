using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

/// <summary>
/// Edits a user's copy of a vehicle package. Only members of the profile schema can be edited, and the Runtime's own
/// validator judges the draft. Shipped packages are shown but never changed.
/// </summary>
public sealed partial class VehicleDesignerViewModel : ObservableObject, ISceneSource, IDisposable
{
    private const string Thrusters = "thrusters", Sensors = "sensors", Actuation = "actuation.json", Sensing = "sensors.json";
    private readonly Action<Action> _post;
    private readonly Action<Action> _guard;
    private readonly Action<LogLevel, string, object?[]> _log;
    private readonly string _userRoot;
    private readonly Func<string, bool> _taken;
    private readonly RelayCommand[] _commands;
    private VehiclePackageDocument? _package;
    private VehicleProfileSummary? _summary;
    private MountRow? _mount;
    private SilProfileReportV2? _report;
    private CancellationTokenSource? _check;
    private string _status = "", _newName = "", _drawingProblem = "";
    private bool _checking;
    private long _sequence;
    private int _tab;
    private ViewportLayers _layers = ViewportLayers.Neutral | ViewportLayers.Forces | ViewportLayers.Sensors | ViewportLayers.Axes;

    /// <param name="userRoot">Folder for the packages of the user.</param>
    /// <param name="taken">Tells whether a profile ID already belongs to another package.</param>
    public VehicleDesignerViewModel(string userRoot, Func<string, bool> taken, Action<Action> post, Action<Action> guard, Action<LogLevel, string, object?[]> log)
    {
        (_userRoot, _taken, _post, _guard, _log) = (userRoot, taken, post, guard, log);
        CopyCommand = new(() => guard(() => Create(keepDevices: true)), () => _package != null);
        NewCommand = new(() => guard(() => Create(keepDevices: false)), () => _package != null);
        SaveCommand = new(() => guard(Save), () => CanEdit && _package!.IsDirty);
        DiscardCommand = new(() => guard(() => Load(VehiclePackageDocument.Open(_package!.Directory, readOnly: false))), () => CanEdit && _package!.IsDirty);
        UndoCommand = new(() => Step(p => p.Undo()), () => _package?.CanUndo == true);
        RedoCommand = new(() => Step(p => p.Redo()), () => _package?.CanRedo == true);
        AddActuatorCommand = new(() => guard(() => Add(Thrusters)), () => CanEdit);
        AddSensorCommand = new(() => guard(() => Add(Sensors)), () => CanEdit);
        DuplicateMountCommand = new(() => guard(Duplicate), () => CanEdit && _mount != null);
        RemoveMountCommand = new(() => guard(Remove), () => CanEdit && _mount != null);
        UseCommand = new(() => { if (_package is { IsDirty: false }) UseRequested?.Invoke(_package.ProfileId); }, () => _package is { IsDirty: false });
        RemoveMeshCommand = new(() => guard(() => Change(p => p.SetFile(VehiclePackageDocument.VisualFile, null))), () => CanEdit && HasMesh);
        CalibrateCommand = new(() => guard(Calibrate), () => CanEdit && HasMesh && HasMeasure);
        _commands = [CalibrateCommand, CopyCommand, NewCommand, SaveCommand, DiscardCommand, UndoCommand, RedoCommand, AddActuatorCommand, AddSensorCommand, DuplicateMountCommand, RemoveMountCommand, UseCommand, RemoveMeshCommand];
    }

    private static Localizer L => Localizer.Instance;

    // ---- Services --------------------------------------------------------------------------------------------
    /// <summary>Replaceable for tests. Null when no Runtime is present.</summary>
    public Func<string, string?, CancellationToken, Task<SilProfileReportV2>>? InspectProfile { get; set; }
    public MeshInspector? InspectMesh { get; set; }
    /// <summary>A package was written; the catalog must read it again.</summary>
    public event Action<string>? Saved;
    /// <summary>The operator wants to use this profile in the project.</summary>
    public event Action<string>? UseRequested;

    public RelayCommand CopyCommand { get; }
    public RelayCommand NewCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand DiscardCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand AddActuatorCommand { get; }
    public RelayCommand AddSensorCommand { get; }
    public RelayCommand DuplicateMountCommand { get; }
    public RelayCommand RemoveMountCommand { get; }
    public RelayCommand UseCommand { get; }
    public RelayCommand RemoveMeshCommand { get; }

    // ---- State for the views ---------------------------------------------------------------------------------
    public VehiclePackageDocument? Package => _package;
    public bool HasPackage => _package != null;
    public bool CanEdit => _package is { IsReadOnly: false };
    public bool IsReadOnly => _package is { IsReadOnly: true };
    public string Title => _package is null ? "—" : _package.DisplayName + (_package.IsDirty ? " *" : "");
    public string Subtitle => _package is null ? "" : $"{_package.ProfileId} · {_summary?.PlatformKind}";
    public string Location => _package?.Directory ?? "";
    public string NewName { get => _newName; set => Set(ref _newName, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsChecking { get => _checking; private set => Set(ref _checking, value); }
    public bool IsValid => _report is { Valid: true };
    public bool IsInvalid => _report is { Valid: false } || _drawingProblem.Length > 0;
    public int TabIndex { get => _tab; set => Set(ref _tab, value); }

    public ObservableCollection<DesignSection> BodySections { get; } = [];
    public ObservableCollection<DesignSection> MountSections { get; } = [];
    public ObservableCollection<MountRow> Actuators { get; } = [];
    public ObservableCollection<MountRow> SensorMounts { get; } = [];
    public ObservableCollection<string> Problems { get; } = [];
    public ObservableCollection<string> Warnings { get; } = [];
    public ObservableCollection<LegSupportRow> LegSupport { get; } = [];
    public ObservableCollection<ValueRow> Derived { get; } = [];

    public MountRow? SelectedActuator { get => _mount is { Array: Thrusters } ? _mount : null; set { if (value != null) Select(value); } }
    public MountRow? SelectedSensor { get => _mount is { Array: Sensors } ? _mount : null; set { if (value != null) Select(value); } }
    public bool HasMount => _mount != null;

    // ---- Open and store --------------------------------------------------------------------------------------
    public void Open(VehicleProfileSummary vehicle) => Load(VehiclePackageDocument.Open(vehicle.Directory, readOnly: !vehicle.IsUserPackage));

    /// <summary>Takes a package file into the user's folder under a free ID and opens it.</summary>
    public void Import(string file)
    {
        var source = VehiclePackageDocument.Import(file);
        var copy = source.CopyTo(_userRoot, source.DisplayName.Length > 0 ? source.DisplayName : source.ProfileId, _taken);
        Load(copy);
        _log(LogLevel.Info, "design.imported", [copy.Directory]);
        Saved?.Invoke(copy.ProfileId);
    }

    public void Export(string file)
    {
        if (_package is null) return;
        _package.Export(file);
        _log(LogLevel.Info, "log.exported", [file]);
    }

    private void Create(bool keepDevices)
    {
        string name = NewName.Trim().Length > 0 ? NewName : L.Format(keepDevices ? "design.copyName" : "design.newName", _package!.DisplayName);
        var copy = _package!.CopyTo(_userRoot, name, _taken, keepDevices);
        NewName = "";
        Load(copy);
        _log(LogLevel.Info, "design.created", [copy.Directory]);
        Saved?.Invoke(copy.ProfileId);
    }

    private void Save()
    {
        _package!.Save();
        _log(LogLevel.Info, "design.saved", [_package.Directory]);
        Refresh(reset: false);
        Saved?.Invoke(_package.ProfileId);
    }

    private void Load(VehiclePackageDocument package)
    {
        _package = package;
        _mount = null;
        _fixedPart = Body;
        _preview = null;
        IsMeasuring = false;
        Refresh(reset: true);
        Camera.Inspect(Extent * 2.6);
    }

    // ---- Edits -----------------------------------------------------------------------------------------------
    private void Change(Action<VehiclePackageDocument> edit)
    {
        if (!CanEdit) return;
        edit(_package!);
        Refresh(reset: false);
    }

    private void Step(Action<VehiclePackageDocument> move) { move(_package!); Refresh(reset: false); }

    private static (string File, string Name) Place(string array) => (array == Thrusters ? Actuation : Sensing, array);

    private void Add(string array)
    {
        var (file, name) = Place(array);
        string id = FreeId(array, array == Thrusters ? "thruster" : "sensor");
        static JsonObject V(double x, double y, double z) => new() { ["x"] = x, ["y"] = y, ["z"] = z };
        var item = array == Thrusters
            ? new JsonObject
            {
                ["id"] = id, ["name"] = id, ["kind"] = "Thruster", ["positionM"] = V(0, 0, 0), ["direction"] = V(1, 0, 0), ["maxForwardThrustN"] = 10.0,
                ["maxReverseThrustN"] = 0.0, ["canReverse"] = false, ["isEnabled"] = true, ["channel"] = "", ["tags"] = new JsonObject()
            }
            : new JsonObject
            {
                ["id"] = id, ["name"] = id, ["kind"] = "Imu", ["positionM"] = V(0, 0, 0), ["rotationDeg"] = V(0, 0, 0), ["fieldOfViewDeg"] = 0.0, ["rangeM"] = 0.0,
                ["updateRateHz"] = 10.0, ["isPrimary"] = false, ["isRequiredForAutonomy"] = false, ["isEnabled"] = true, ["sourceName"] = id, ["tags"] = new JsonObject()
            };
        Change(p => p.Insert(file, name, item));
        Select(Rows(array)[^1]);
    }

    private void Duplicate()
    {
        var row = _mount!;
        var (file, name) = Place(row.Array);
        if (_package!.Get(file, $"{name}.{row.Index}")?.DeepClone() is not JsonObject copy) return;
        string id = FreeId(row.Array, row.Device.Id);
        copy["id"] = id;
        copy["name"] = $"{row.Device.Name} 2";
        // The usual second mount is the mirror image on the other side.
        if (copy["positionM"] is JsonObject p && p["y"] is JsonValue y && y.TryGetValue<double>(out double side)) p["y"] = side == 0 ? 0 : -side;
        Change(d => d.Insert(file, name, copy, row.Index + 1));
        Select(Rows(row.Array)[row.Index + 1]);
    }

    private void Remove()
    {
        var row = _mount!;
        var (file, name) = Place(row.Array);
        _mount = null;
        Change(p => p.RemoveAt(file, name, row.Index));
    }

    private string FreeId(string array, string stem)
    {
        var used = Rows(array).Select(r => r.Device.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = 1;
        while (used.Contains($"{stem}_{n}")) n++;
        return $"{stem}_{n}";
    }

    private ObservableCollection<MountRow> Rows(string array) => array == Thrusters ? Actuators : SensorMounts;

    private void Select(MountRow? row)
    {
        if (ReferenceEquals(row, _mount)) return;
        _mount = row;
        if (row != null) TabIndex = row.Array == Thrusters ? 1 : 2;
        BuildMountFields();
        Raise(nameof(SelectedActuator)); Raise(nameof(SelectedSensor)); Raise(nameof(HasMount));
        RaisePart();
        RefreshCommands();
    }

    // ---- Geometry file ---------------------------------------------------------------------------------------
    public bool HasMesh => _package?.Get(VehiclePackageDocument.VisualFile, "mesh") is JsonObject;
    public ObservableCollection<DesignSection> MeshSections { get; } = [];
    public string MeshSummary { get; private set; } = "";
    public ObservableCollection<string> MeshNotes { get; } = [];

    /// <summary>Copies a glTF file into the package. Its placement is stored beside the profile and never enters the physics files.</summary>
    public void ImportMesh(string file)
    {
        if (!CanEdit || InspectMesh is null) throw new InvalidOperationException(L["design.meshUnavailable"]);
        string extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension is not (".glb" or ".gltf")) throw new InvalidDataException(L["design.meshType"]);
        var report = InspectMesh(file);
        if (report.Error is { } error) throw new InvalidDataException(error);
        string folder = Path.Combine(_package!.Directory, VehiclePackageDocument.ModelFolder), name = Path.GetFileName(file);
        // The name changes with the content, so undo still finds the geometry it refers to.
        string stored = $"{Path.GetFileNameWithoutExtension(name)}-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))[..8].ToLowerInvariant()}{extension}";
        Directory.CreateDirectory(folder);
        if (!File.Exists(Path.Combine(folder, stored))) File.Copy(file, Path.Combine(folder, stored));
        if (InspectMesh(Path.Combine(folder, stored)).Error is { } moved)
        {
            File.Delete(Path.Combine(folder, stored));
            throw new InvalidDataException(L.Format("design.meshNotSelfContained", moved));
        }
        static JsonObject V(double x, double y, double z) => new() { ["x"] = x, ["y"] = y, ["z"] = z };
        // The declared length fixes the first scale, and the first pivot is the centre of the box.
        double scale = report.Size.X > 0 && _summary is { } s ? Math.Round(s.LengthM / report.Size.X, 4) : 1;
        if (scale is <= 0 or > 1e4) scale = 1;
        var c = report.Center;
        Change(p => p.SetFile(VehiclePackageDocument.VisualFile, new JsonObject
        {
            ["schema"] = "hydronom.studio-visual.v1",
            ["mesh"] = new JsonObject
            {
                ["file"] = stored, ["scale"] = scale, ["rotationDeg"] = V(0, 0, 0),
                ["offsetM"] = V(Math.Round(-c.X * scale, 4), Math.Round(-c.Y * scale, 4), Math.Round(-c.Z * scale, 4))
            }
        }));
    }

    private void RefreshMesh()
    {
        MeshNotes.Clear();
        MeshSummary = "";
        if (_package?.Get(VehiclePackageDocument.VisualFile, "mesh") is JsonObject mesh && InspectMesh is { } inspect && _summary is { } v)
        {
            string stored = Path.Combine(_package.Directory, VehiclePackageDocument.ModelFolder, Path.GetFileName(mesh["file"]?.GetValue<string>() ?? ""));
            var report = inspect(stored);
            if (report.Error is { } error) MeshNotes.Add(error);
            else
            {
                foreach (string w in report.Warnings) MeshNotes.Add(w);
                double scale = mesh["scale"]?.GetValue<double>() ?? 1;
                double N(string o, string m) => mesh[o]?[m]?.GetValue<double>() ?? 0;
                var box = report.Placed(scale, new(N("rotationDeg", "x"), N("rotationDeg", "y"), N("rotationDeg", "z")), new(N("offsetM", "x"), N("offsetM", "y"), N("offsetM", "z")));
                MeshSummary = L.Format("design.meshSize", report.Triangles, Show.N(box.Size.X), Show.N(box.Size.Y), Show.N(box.Size.Z), Show.N(v.LengthM), Show.N(v.WidthM), Show.N(v.HeightM));
                bool Off(double drawn, double declared) => Math.Abs(drawn - declared) > 0.2 * declared;
                if (Off(box.Size.X, v.LengthM) || Off(box.Size.Y, v.WidthM) || Off(box.Size.Z, v.HeightM)) MeshNotes.Add(L["design.meshScaleNote"]);
                if (box.Size.Y > box.Size.X != v.WidthM > v.LengthM) MeshNotes.Add(L["design.meshAxisNote"]);
                if (Math.Abs(box.Center.X) > 0.25 * v.LengthM || Math.Abs(box.Center.Y) > 0.25 * v.WidthM) MeshNotes.Add(L["design.meshPivotNote"]);
            }
        }
        Raise(nameof(HasMesh)); Raise(nameof(MeshSummary));
    }

    // ---- Fields ----------------------------------------------------------------------------------------------
    private static readonly string[] SensorKinds =
    [
        "Imu", "Magnetometer", "Gyroscope", "Accelerometer", "Gps", "Gnss", "RtkGps", "DepthSensor", "PressureSensor", "Altimeter", "Camera", "StereoCamera",
        "ThermalCamera", "Lidar", "Sonar", "ImagingSonar", "Dvl", "LeakSensor", "BatteryMonitor", "CurrentSensor", "VoltageSensor", "TemperatureSensor", "Encoder",
        "LimitSwitch", "Microphone", "Hydrophone", "Custom"
    ];
    private static readonly string[] ActuatorKinds =
        ["Thruster", "Propeller", "Rudder", "Wheel", "Steering", "Servo", "LinearActuator", "RoboticJoint", "Pump", "Valve", "IndustrialMotor", "Custom"];

    private static DesignFieldSpec N(string key, string path, string unit = "", double step = 0.01) => new("prop." + key, DesignFieldKind.Number, path, unit, step);
    private static DesignFieldSpec V(string key, string path, string unit = "", double step = 0.01) => new("prop." + key, DesignFieldKind.Vector, path, unit, step);
    private static DesignFieldSpec F(string key, string path) => new("prop." + key, DesignFieldKind.Flag, path);
    private static DesignFieldSpec T(string key, string path) => new("prop." + key, DesignFieldKind.Text, path);

    private static readonly DesignFieldSpec[] ActuatorFields =
    [
        T("id", "id"), T("name", "name"), new("prop.kind", DesignFieldKind.Choice, "kind", Choices: ActuatorKinds), V("position", "positionM", "m"),
        V("direction", "direction", "", 0.1), N("maxForwardThrust", "maxForwardThrustN", "N", 1), N("maxReverseThrust", "maxReverseThrustN", "N", 1),
        F("canReverse", "canReverse"), F("enabled", "isEnabled"), T("channel", "channel")
    ];
    private static readonly DesignFieldSpec[] SensorFields =
    [
        T("id", "id"), T("name", "name"), new("prop.kind", DesignFieldKind.Choice, "kind", Choices: SensorKinds), V("position", "positionM", "m"),
        V("rotation", "rotationDeg", "°", 5), N("fov", "fieldOfViewDeg", "°", 5), N("range", "rangeM", "m", 1), N("rate", "updateRateHz", "Hz", 1),
        F("primary", "isPrimary"), F("requiredForAutonomy", "isRequiredForAutonomy"), F("enabled", "isEnabled"), T("source", "sourceName")
    ];
    private static readonly DesignFieldSpec[] MeshFields =
        [N("meshScale", "scale", "", 0.01), V("meshRotation", "rotationDeg", "°", 5), V("meshOffset", "offsetM", "m")];

    private DesignSection Section(string title, string file, string prefix, IEnumerable<DesignFieldSpec> specs, string? note = null) => new(title,
        specs.Select(s => new DesignField(s, file, prefix.Length == 0 ? s.Path : $"{prefix}.{s.Path}", () => _package, (f, p, v) => _guard(() => Change(d => d.Set(f, p, v))))).ToArray(), note);

    private void BuildBodyFields()
    {
        BodySections.Clear();
        if (_package is null) return;
        var (water, waterPath) = _package.Section("buoyancy");
        var (drag, dragPath) = _package.Section("hydrodynamics");
        bool air = _summary?.PlatformKind.Contains("Aerial", StringComparison.OrdinalIgnoreCase) == true;
        BodySections.Add(Section("group.identity", "identity.json", "", [T("displayName", "displayName"), T("manufacturer", "manufacturer"), T("model", "model"), T("revision", "revision"), T("description", "description")]));
        BodySections.Add(Section("group.body", "physical.json", "", [N("length", "lengthM", "m"), N("width", "widthM", "m"), N("height", "heightM", "m"), N("collisionRadius", "collisionRadiusM", "m")]));
        BodySections.Add(Section("group.mass", "physical.json", "mass", [N("mass", "massKg", "kg", 0.1), V("centerOfMass", "centerOfMassM", "m"), V("inertia", "inertiaKgM2", "kg·m²")], "design.inertiaNote"));
        if (_package.Get(water, waterPath) is JsonObject)
            BodySections.Add(Section("group.buoyancy", water, waterPath, [F("enabled", "enabled"), N("displacedVolume", "displacedVolumeM3", "m³", 0.0001), V("centerOfBuoyancy", "centerOfBuoyancyM", "m"), N("fluidDensity", "fluidDensityKgM3", "kg/m³", 1)]));
        if (_package.Get(drag, dragPath) is JsonObject)
            BodySections.Add(Section(air ? "group.airDrag" : "group.hydrodynamics", drag, dragPath,
            [
                F("enabled", "enabled"), V("linearDrag", "linearDrag", "N·s/m", 0.1), V("quadraticDrag", "quadraticDrag", "N·s²/m²", 0.1), V("angularLinearDrag", "angularLinearDrag", "N·m·s", 0.1),
                V("angularQuadraticDrag", "angularQuadraticDrag", "N·m·s²", 0.1), N("addedMassSurge", "addedMassSurgeKg", "kg", 0.1), N("addedMassSway", "addedMassSwayKg", "kg", 0.1), N("addedMassHeave", "addedMassHeaveKg", "kg", 0.1)
            ], air ? "design.aeroNote" : null));
        BodySections.Add(Section("group.limits", "safety.json", "operationalLimits",
        [
            N("maxSpeed", "maxForwardSpeedMps", "m/s", 0.1), N("maxReverseSpeed", "maxReverseSpeedMps", "m/s", 0.1), N("maxVerticalSpeed", "maxVerticalSpeedMps", "m/s", 0.1),
            N("maxYawRate", "maxYawRateDegps", "°/s", 1), N("maxDepth", "maxDepthM", "m", 1)
        ]));
        BodySections.Add(Section("group.energy", "safety.json", "", [F("batteryMonitor", "requiresBatteryMonitor"), N("minBattery", "operationalLimits.minBatteryPercent", "%", 1), N("maxOperatingTime", "operationalLimits.maxOperatingTimeSeconds", "s", 60)], "design.energyNote"));
    }

    private void BuildMountFields()
    {
        MountSections.Clear();
        if (_mount is not { } row) return;
        var (file, name) = Place(row.Array);
        MountSections.Add(Section(row.Array == Thrusters ? "group.actuator" : "group.sensor", file, $"{name}.{row.Index}", row.Array == Thrusters ? ActuatorFields : SensorFields,
            row.Array == Thrusters ? "design.flu" : "design.sensorRange"));
    }

    // ---- Refresh and Runtime check ---------------------------------------------------------------------------
    private double Extent => _summary is { } s ? Math.Max(s.LengthM, Math.Max(s.WidthM, s.HeightM)) : 1;

    private void Refresh(bool reset)
    {
        if (_package is null) return;
        try
        {
            _summary = VehicleProfileCatalog.Describe(_package, !_package.IsReadOnly);
            _summary = VehicleProfileCatalog.Describe(_package, !_package.IsReadOnly, Extent * 1.5);
            _drawingProblem = "";
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException) { _drawingProblem = e.Message; }

        void Sync(ObservableCollection<MountRow> rows, string array, IReadOnlyList<VehicleMountedDevice> devices)
        {
            while (rows.Count > devices.Count) rows.RemoveAt(rows.Count - 1);
            for (int i = 0; i < devices.Count; i++) if (i < rows.Count) rows[i].Load(devices[i]); else rows.Add(new MountRow(array, i, devices[i]));
        }
        if (reset) { Actuators.Clear(); SensorMounts.Clear(); }
        if (_drawingProblem.Length == 0 && _summary is { } s) { Sync(Actuators, Thrusters, s.Actuators); Sync(SensorMounts, Sensors, s.Sensors); }
        if (_mount is { } m && (m.Index >= Rows(m.Array).Count || !ReferenceEquals(Rows(m.Array)[m.Index], m))) _mount = null;

        if (reset || BodySections.Count == 0) BuildBodyFields();
        else foreach (var f in BodySections.SelectMany(x => x.Fields)) f.Refresh();
        if (MountSections.Count == 0 != (_mount is null) || reset) BuildMountFields();
        else foreach (var f in MountSections.SelectMany(x => x.Fields)) f.Refresh();
        bool mesh = HasMesh;
        if (mesh && MeshSections.Count == 0) MeshSections.Add(Section("group.geometry", VehiclePackageDocument.VisualFile, "mesh", MeshFields));
        else if (!mesh) MeshSections.Clear();
        else foreach (var f in MeshSections.SelectMany(x => x.Fields)) f.Refresh();
        RefreshMesh();
        RefreshDerived();
        BuildParts();

        foreach (string name in new[]
        {
            nameof(Package), nameof(HasPackage), nameof(CanEdit), nameof(IsReadOnly), nameof(Title), nameof(Subtitle), nameof(Location), nameof(HasMount),
            nameof(SelectedActuator), nameof(SelectedSensor)
        }) Raise(name);
        RefreshCommands();
        _ = CheckAsync();
    }

    private void RefreshDerived()
    {
        Derived.Clear();
        if (_package is null || _summary is not { } s) return;
        var (file, path) = _package.Section("buoyancy");
        double Read(string member) => _package.Get(file, path.Length == 0 ? member : $"{path}.{member}") is JsonValue v && v.TryGetValue<double>(out double d) ? d : 0;
        double displaced = Read("displacedVolumeM3") * Read("fluidDensityKgM3");
        if (displaced > 0) Derived.Add(new ValueRow("prop.netBuoyancy", Show.N(displaced - s.MassKg), "kg"));
        double forward = s.Actuators.Where(a => a.Enabled).Sum(a => a.MaxForwardThrustN * Unit(a.DirectionOrRotation).X);
        double up = s.Actuators.Where(a => a.Enabled).Sum(a => a.MaxForwardThrustN * Unit(a.DirectionOrRotation).Z);
        Derived.Add(new ValueRow("prop.totalForward", Show.N(forward, "0.#"), "N"));
        Derived.Add(new ValueRow("prop.totalUp", Show.N(up, "0.#"), "N"));
        Derived.Add(new ValueRow("prop.weight", Show.N(s.MassKg * G, "0.#"), "N"));
        RefreshMassNotes(s, displaced);
    }

    private static Vector3SiV1 Unit(Vector3SiV1 v) => SimulationRun.Length(v) is > 1e-9 and var n ? new(v.X / n, v.Y / n, v.Z / n) : v;

    /// <summary>Gives the current draft to the Runtime's loader and validator. A newer edit replaces a running check.</summary>
    private async Task CheckAsync()
    {
        _check?.Cancel();
        _report = null;
        ShowReport();
        if (InspectProfile is not { } inspect || _package is not { } package) { Status = _drawingProblem.Length > 0 ? _drawingProblem : L["design.noRuntime"]; return; }
        var current = _check = new CancellationTokenSource();
        string draft = Path.Combine(Path.GetTempPath(), $"hydronom-vehicle-check-{Guid.NewGuid():N}");
        string id = package.ProfileId;
        IsChecking = true;
        Status = L["design.checking"];
        try
        {
            await Task.Delay(500, current.Token).ConfigureAwait(false);
            package.WriteTo(Path.Combine(draft, id));
            var report = await inspect(id, draft, current.Token).ConfigureAwait(false);
            _post(() =>
            {
                if (current.IsCancellationRequested) return;
                _report = report;
                IsChecking = false;
                ShowReport();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        {
            _post(() => { if (!current.IsCancellationRequested) { IsChecking = false; Status = e.Message; } });
        }
        finally
        {
            try { if (Directory.Exists(draft)) Directory.Delete(draft, true); }
            catch (IOException) { } // A leftover draft in the temporary folder is harmless.
        }
    }

    private void ShowReport()
    {
        Problems.Clear();
        Warnings.Clear();
        LegSupport.Clear();
        if (_drawingProblem.Length > 0) Problems.Add(_drawingProblem);
        if (_report is { } r)
        {
            foreach (string e in r.Errors) Problems.Add(e);
            foreach (string w in r.Warnings) Warnings.Add(w);
            foreach (var leg in r.Legs) LegSupport.Add(new LegSupportRow(leg));
            Status = r.Valid ? L["design.valid"] : L.Format("design.invalid", r.Errors.Length);
        }
        Raise(nameof(IsValid)); Raise(nameof(IsInvalid));
    }

    private void RefreshCommands() { foreach (var c in _commands) c.Refresh(); }

    /// <summary>Rebuilds texts after a language change.</summary>
    public void Relabel()
    {
        _engineering?.Relabel();
        if (_package is null) return;
        BodySections.Clear();
        MountSections.Clear();
        MeshSections.Clear();
        Refresh(reset: false);
    }

    // ---- 3D view ---------------------------------------------------------------------------------------------
    public ViewportCamera Camera { get; } = new();
    public ViewportAtmosphere Atmosphere => new(0, 0, 135, 48, Math.Max(0.1, (_summary?.HeightM ?? 1) * 0.75));
    public ViewportLayers Layers => _layers;
    public byte[]? VehicleModel => _summary?.RenderModelUtf8;
    public string EmptyText => L["viewport.noVehicle"];

    private bool Layer(ViewportLayers l) => _layers.HasFlag(l);
    private void Layer(ViewportLayers l, bool on, string name) { _layers = on ? _layers | l : _layers & ~l; Raise(name); }
    public bool ShowForces { get => Layer(ViewportLayers.Forces); set => Layer(ViewportLayers.Forces, value, nameof(ShowForces)); }
    public bool ShowSensors { get => Layer(ViewportLayers.Sensors); set => Layer(ViewportLayers.Sensors, value, nameof(ShowSensors)); }
    public bool ShowAxes { get => Layer(ViewportLayers.Axes); set => Layer(ViewportLayers.Axes, value, nameof(ShowAxes)); }
    public bool ShowCenters { get => Layer(ViewportLayers.Centers); set => Layer(ViewportLayers.Centers, value, nameof(ShowCenters)); }
    public bool ShowCollision { get => Layer(ViewportLayers.Collision); set => Layer(ViewportLayers.Collision, value, nameof(ShowCollision)); }

    public StudioSceneFrame? NextFrame()
    {
        if (_summary is not { } s) return null;
        double strongest = s.Actuators.Select(a => a.MaxForwardThrustN).DefaultIfEmpty(0).Max();
        var scene = new VizSceneDeltaV1
        {
            Epoch = 1, BaseRevision = 0, Sequence = ++_sequence, IsFullSnapshot = true, SimTimeSeconds = 0, Domain = s.Domain,
            Vehicles = [new VizVehicleNodeV1(s.VehicleId, s.ProfileId, 0, 0, 0, 0, 0, 0, 0, true)],
            Overlay = new VizOverlayV1
            {
                // The arrows are declared limits, scaled so that the strongest one is about half the vehicle length.
                Thrusters = s.Actuators.Where(a => a.Enabled).Select(a => new VizThrustV1(a.Id, a.MaxForwardThrustN)).ToArray(),
                ForceScaleMPerN = strongest > 0 ? Extent * 0.55 / strongest : null
            }
        };
        return new(scene.ToCanonicalUtf8(), 0, 0, [], null);
    }

    public IReadOnlyList<SceneHandle> Handles
    {
        get
        {
            SceneHandle Of(string id, Vector3SiV1 p, string name) => new(id, p.X, p.Y, p.Z, PartId == id ? name : "", PartId == id, CanEdit);
            var mounts = Actuators.Concat(SensorMounts).Select(r => Of(r.HandleId, r.Device.PositionM, r.Name));
            // The centres are points of the physical model. They can be picked while they are drawn or chosen in the tree.
            var centers = new (string Id, string Name)[] { (Mass, "prop.centerOfMass"), (Buoyancy, "prop.centerOfBuoyancy") }.Where(c => ShowCenters || PartId == c.Id);
            return [.. mounts, .. from c in centers let at = PlaceOf(c.Id) where at != null select Of(c.Id, ReadVector(at.Value.File, at.Value.Path), L[c.Name])];
        }
    }

    public void SelectHandle(string id, bool add) => SelectPart(id);

    public void MoveHandle(string id, PlanarPoint to)
    {
        if (PlaceOf(id) is not { } at) return;
        var next = new Vector3SiV1(GizmoMath.Snap(to.X, MoveSnap.Value), GizmoMath.Snap(to.Y, MoveSnap.Value), ReadVector(at.File, at.Path).Z);
        _guard(() => Change(p => p.Set(at.File, at.Path, Json(next, 4))));
    }

    public void Dispose() => _check?.Cancel();
}

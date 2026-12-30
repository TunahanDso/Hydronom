using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Experiments;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.ViewModels;

public enum StudioDocument { Start, Simulation, Twin, Vehicle, Commissioning, Operations, Experiments, Fleet }

/// <summary>
/// Application state shared by all Studio views. Public members are used from one thread; simulation callbacks
/// are marshalled through the supplied dispatcher.
/// </summary>
public sealed partial class StudioAppViewModel : ObservableObject, ISceneSource, IAsyncDisposable
{
    private const int MaxLog = 500, MaxUndo = 100;
    private readonly Action<Action> _post;
    private readonly string _runtimeDll;
    /// <summary>The session in the picture, or an idle controller for the next one.</summary>
    private SimulationController _controller;
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _closing = new();
    private readonly LinkedList<StudioProject> _undo = new(), _redo = new();
    private StudioProject? _project, _savedProject;
    private string? _projectFile;
    private VehicleProfileSummary? _vehicle;
    private VehicleMountedDevice? _device;
    private SimulationRun? _run;
    private StudioDocument _document;
    private WaypointRow? _selectedWaypoint;
    private WorldRow? _selectedObject;
    private RecordingRow? _selectedRecording;
    private bool _editRoute, _viewingRecording, _loadingRows;
    private double[] _trail = [];
    private VizPointV1[]? _twinPath;
    private int _trailIndex = -1, _loggedIndex;
    private long _trailVersion, _sceneSequence;
    private string? _loggedMode, _loggedIntent;
    private int _loggedWaypoint;
    private IReadOnlyList<TelemetryChartModel> _charts = TelemetryChartModel.For(null);

    /// <summary>The joint operation of several vehicles, which has its own processes and records.</summary>
    public FleetViewModel Fleet { get; }

    public StudioAppViewModel(StudioPaths paths, string runtimeDll, Action<Action> post, Func<SilMissionV2, ISimulationSession>? openSession = null,
        string? profilesRoot = null)
    {
        Paths = paths;
        _post = post;
        _runtimeDll = runtimeDll;
        Preferences = StudioPreferences.Load(paths.PreferencesFile, out string? damaged);
        if (Preferences.Language.Length > 0) Text.Use(Preferences.Language);
        Twin = new TwinWorkspaceViewModel(this);
        Engineering = new EngineeringInspectorViewModel(this);
        Designer = CreateDesigner();
        Video = new VideoExportViewModel(this, post, AppContext.BaseDirectory);
        Fleet = new FleetViewModel(Text, Path.Combine(paths.Documents, "Operations", "Records"), post, FleetSimLink.Locate(AppContext.BaseDirectory), LogText);
        _sessions = new(openSession is null
            ? (request, folder) => request.Mode == Simulation.SimulationMode.StandaloneSil ? new SilRouteSession(runtimeDll, request.Mission)
                : new IntegratedSilSession(runtimeDll, HydRustHost ?? throw new FileNotFoundException(Text["log.hostMissing"]), request.Mission, request.VehicleId!, folder!, request.MaxSimulatedSeconds)
            : (request, _) => openSession(request.Mission));
        _controller = _sessions.Create();
        if (openSession is null && File.Exists(runtimeDll)) InspectProfile = new RuntimeProfileInspector(runtimeDll).InspectAsync;
        Text.PropertyChanged += OnLanguageChanged;

        StartCommand = new(StartOrResume, () => CanStart || SimulationState == SimulationState.Paused);
        PauseCommand = new(() => _controller.Pause(), () => SimulationState == SimulationState.Running && _controller.IsInteractive);
        StepCommand = new(StepSimulation, () => CanStart ? !IntegratedMode : _controller.IsInteractive && SimulationState is SimulationState.Running or SimulationState.Paused);
        StopCommand = new(() => _ = _controller.StopAsync(), () => _controller.IsActive);
        UndoCommand = new(() => { if (InDesigner) Designer.UndoCommand.Execute(); else Travel(_undo, _redo); }, () => InDesigner ? Designer.UndoCommand.CanExecute() : !IsMissionLocked && _undo.Count > 0);
        RedoCommand = new(() => { if (InDesigner) Designer.RedoCommand.Execute(); else Travel(_redo, _undo); }, () => InDesigner ? Designer.RedoCommand.CanExecute() : !IsMissionLocked && _redo.Count > 0);
        AddWaypointCommand = new(() => AddWaypoint(null), () => CanEditMission);
        RemoveWaypointCommand = new(RemoveWaypoint, () => CanEditMission && SelectedWaypoint != null);
        MoveWaypointUpCommand = new(() => MoveWaypoint(-1), () => CanEditMission && SelectedWaypoint is { Number: > 1 });
        MoveWaypointDownCommand = new(() => MoveWaypoint(1), () => CanEditMission && SelectedWaypoint is { } w && w.Number < Waypoints.Count);
        RemoveObjectCommand = new(RemoveObject, () => CanEditMission && SelectedObject != null);
        DuplicateObjectCommand = new(DuplicateObject, () => CanEditMission && SelectedObject != null);
        DeleteSelectionCommand = new(DeleteSelection, () => EditRoute && HasSelection);
        PlayCommand = new(TogglePlayback, () => _run is { Count: > 1 } && SimulationState != SimulationState.Running);
        BackCommand = new(() => Nudge(-1), () => _run is { Count: > 1 });
        ForwardCommand = new(() => Nudge(1), () => _run is { Count: > 1 });
        LiveCommand = new(GoLive, () => _controller.IsActive && !Head.Following);
        OpenRecordingCommand = new(() => Guard(OpenSelectedRecording), () => SelectedRecording?.CanOpen == true && !_controller.IsActive);
        RefreshRecordingsCommand = new(RefreshRecordings);
        ExportCsvCommand = new(() => Guard(ExportCsv), () => _run is { Count: > 0 } && !_controller.IsActive);
        ExportVideoCommand = new(() => BottomIndex = VideoPanel, () => CanExportVideo);
        ShowDesignCommand = new(ShowDesign, () => _run != null && !_controller.IsActive);
        BackToVehicleCommand = new(() => SelectedDevice = null);
        _commands =
        [
            StartCommand, PauseCommand, StepCommand, StopCommand, UndoCommand, RedoCommand, AddWaypointCommand, RemoveWaypointCommand, MoveWaypointUpCommand,
            MoveWaypointDownCommand, RemoveObjectCommand, DuplicateObjectCommand, DeleteSelectionCommand, PlayCommand, BackCommand, ForwardCommand, LiveCommand, OpenRecordingCommand,
            ExportCsvCommand, ExportVideoCommand, ShowDesignCommand, .. CreateSessionCommands(), .. CreateReplayCommands(), .. CreateSelectionCommands()
        ];

        if (damaged != null) Log(LogLevel.Warning, "log.preferences", damaged);
        LoadCatalog(profilesRoot ?? Path.Combine(Path.GetDirectoryName(runtimeDll)!, "Vehicles", "Profiles"));
        Guard(RecoverRecordings);
        RefreshRecordings();
        if (ExperimentCampaign.FindInCheckout(AppContext.BaseDirectory) is { } campaign) Guard(() => Experiments.Open(campaign));
    }

    // ---- Services and commands -------------------------------------------------------------------------------
    public Localizer Text => Localizer.Instance;
    public StudioPaths Paths { get; }
    public StudioPreferences Preferences { get; set; }
    /// <summary>No Gateway has answered at start, so only a synchronized status may report a link.</summary>
    public StudioShellViewModel Gateway { get; } = new() { Commissioning = { LinkConnected = false } };
    public ExperimentsViewModel Experiments { get; } = new();
    public ViewportCamera Camera { get; } = new();
    public PlaybackHead Head { get; } = new();
    public RelayCommand StartCommand { get; }
    public RelayCommand PauseCommand { get; }
    public RelayCommand StepCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand AddWaypointCommand { get; }
    public RelayCommand RemoveWaypointCommand { get; }
    public RelayCommand MoveWaypointUpCommand { get; }
    public RelayCommand MoveWaypointDownCommand { get; }
    public RelayCommand RemoveObjectCommand { get; }
    public RelayCommand DuplicateObjectCommand { get; }
    public RelayCommand DeleteSelectionCommand { get; }
    public RelayCommand PlayCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand ForwardCommand { get; }
    public RelayCommand LiveCommand { get; }
    public RelayCommand OpenRecordingCommand { get; }
    public RelayCommand RefreshRecordingsCommand { get; }
    public RelayCommand ExportCsvCommand { get; }
    public RelayCommand ExportVideoCommand { get; }
    public RelayCommand ShowDesignCommand { get; }
    public RelayCommand BackToVehicleCommand { get; }
    private readonly RelayCommand[] _commands;

    // ---- Documents and layout --------------------------------------------------------------------------------
    public int DocumentIndex { get => (int)_document; set { if (Enum.IsDefined((StudioDocument)value)) Document = (StudioDocument)value; } }
    public TwinWorkspaceViewModel Twin { get; }
    public StudioDocument Document { get => _document; set { if (Set(ref _document, value)) { Raise(nameof(DocumentIndex)); OnDocumentChanged(); } } }

    // ---- Project ---------------------------------------------------------------------------------------------
    public ObservableCollection<VehicleCatalogEntry> Catalog { get; } = [];
    public IEnumerable<VehicleProfileSummary> Vehicles => Catalog.Where(c => c.Profile != null).Select(c => c.Profile!);
    public StudioProject? Project => _project;
    public bool HasProject => _project != null;
    public string? ProjectFile => _projectFile;
    public bool IsDirty => _project != null && !ReferenceEquals(_project, _savedProject);
    public string Title => _project is null ? Text["app.title"] : $"{_project.Name}{(IsDirty ? " *" : "")} — {Text["app.title"]}";
    public ObservableCollection<StudioTreeNode> Tree { get; } = [];
    public ObservableCollection<WaypointRow> Waypoints { get; } = [];
    public ObservableCollection<WorldRow> World { get; } = [];

    public VehicleProfileSummary? SelectedVehicle
    {
        get => _vehicle;
        set
        {
            if (value is null || value.ProfileId == _vehicle?.ProfileId || _controller.IsActive) return;
            if (_project is null) OpenProject(StarterFor(value), null);
            else Change(p => p with { ProfileId = value.ProfileId });
        }
    }

    public VehicleMountedDevice? SelectedDevice
    {
        get => _device;
        set { if (Set(ref _device, value)) RebuildInspector(); }
    }

    public ObservableCollection<ValueGroup> Inspector { get; } = [];
    public string InspectorTitle => _device?.Name ?? _vehicle?.DisplayName ?? "—";
    public string InspectorSubtitle => _device is { } d ? $"{d.Kind} · {d.Id}" : _vehicle?.Description ?? "";
    public bool IsDeviceSelected => _device != null;

    public WaypointRow? SelectedWaypoint { get => _selectedWaypoint; set { if (Set(ref _selectedWaypoint, value)) { _objectIsLatest = value is null; SelectionChanged(); } } }
    public WorldRow? SelectedObject { get => _selectedObject; set { if (Set(ref _selectedObject, value)) { _objectIsLatest = value != null; SelectionChanged(); } } }
    public bool IsMissionLocked => _controller.IsActive;
    public bool CanEditMission => HasProject && !IsMissionLocked;
    public bool EditRoute { get => _editRoute && CanEditMission; set { if (!Set(ref _editRoute, value && CanEditMission)) return; if (value) ShowDesign(); RefreshCommands(); } }
    public string MissionSummary => _project is null ? "" : Text.Format("mission.length", MissionGeometry.Length(_project.Waypoints.Select(w => w.ToLeg())));
    public string MissionProblem => _project is null ? "" : RunProblem is { } p ? Text[p] : Text["problem.none"];
    public bool HasMissionProblem => RunProblem != null;
    /// <summary>First reason why the mission cannot run in the chosen mode.</summary>
    private string? RunProblem => _project is not { } project ? null
        : project.Problems() is { Count: > 0 } found ? found[0]
        : !IntegratedMode ? null
        : HydRustHost is null ? "log.hostMissing" : IntegratedSilRequest.Problems(project.ToMission()).FirstOrDefault();

    public double GeofenceRadiusM { get => _project?.GeofenceRadiusM ?? 0; set => Change(p => p with { GeofenceRadiusM = value }); }
    public double MinZ { get => _project?.MinZ ?? 0; set => Change(p => p with { MinZ = Math.Min(0, value) }); }
    public double MaxZ { get => _project?.MaxZ ?? 0; set => Change(p => p with { MaxZ = Math.Max(0, value) }); }
    public double TimeLimitSeconds { get => _project?.TimeLimitSeconds ?? 0; set => Change(p => p with { TimeLimitSeconds = Math.Clamp(value, 1, 1800) }); }
    public double CurrentEastMps { get => _project?.Environment.CurrentEastMps ?? 0; set => Change(p => p with { Environment = p.Environment with { CurrentEastMps = value } }); }
    public double CurrentNorthMps { get => _project?.Environment.CurrentNorthMps ?? 0; set => Change(p => p with { Environment = p.Environment with { CurrentNorthMps = value } }); }
    public double WindNorthMps { get => _project?.Environment.WindNorthMps ?? 0; set => Change(p => p with { Environment = p.Environment with { WindNorthMps = value } }); }
    public double Seed { get => _project?.Seed ?? 0; set => Change(p => p with { Seed = (int)Math.Clamp(value, 0, int.MaxValue) }); }
    public IReadOnlyList<string> TwinModes { get; } = ["Shadow", "PredictiveAdvisory", "Disabled"];
    public string TwinMode { get => _project?.TwinMode ?? "Shadow"; set { if (value != null) Change(p => p with { TwinMode = value }); } }
    public double WaveAmplitudeM { get => _project?.Atmosphere.WaveAmplitudeM ?? 0; set => Change(p => p with { Atmosphere = p.Atmosphere with { WaveAmplitudeM = Math.Clamp(value, 0, 1.5) } }, visual: true); }
    public double VisibilityM { get => _project?.Atmosphere.VisibilityM ?? 0; set => Change(p => p with { Atmosphere = p.Atmosphere with { VisibilityM = Math.Clamp(value, 0, 2000) } }, visual: true); }
    public double SunElevationDeg { get => _project?.Atmosphere.SunElevationDeg ?? 0; set => Change(p => p with { Atmosphere = p.Atmosphere with { SunElevationDeg = Math.Clamp(value, 2, 88) } }, visual: true); }
    public double SunAzimuthDeg { get => _project?.Atmosphere.SunAzimuthDeg ?? 0; set => Change(p => p with { Atmosphere = p.Atmosphere with { SunAzimuthDeg = Math.Clamp(value, 0, 360) } }, visual: true); }

    // ---- Simulation and playback -----------------------------------------------------------------------------
    public SimulationState SimulationState => _controller.State;
    public bool IsSimulationActive => _controller.IsActive;
    public SimulationRun? Run => _run;
    public bool ViewingRecording => _viewingRecording;
    public IReadOnlyList<double> Speeds { get; } = [0.25, 0.5, 1, 2, 4, 8, SimulationController.MaximumSpeed];
    public double Speed { get => _controller.Speed; set { _controller.Speed = value; Raise(); } }
    public double MeasuredSpeed => _controller.MeasuredSpeed;
    private bool CanStart => HasProject && !_controller.IsActive;
    public string StateKey => _controller.IsActive ? $"state.{SimulationState}" : _viewingRecording ? "state.Replay"
        : SimulationState == SimulationState.Failed ? "state.Failed" : _run is null ? _gatewayScene is null ? "state.Idle" : "state.Gateway" : "state.Finished";
    public string StateText => StateKey is "state.Starting" or "state.Running" or "state.Finished" or "state.Failed" && _controller.Record is { } r ? Text["session." + r.State] : Text[StateKey];
    public bool CanChooseSpeed => !IntegratedMode;
    public bool IsRunning => SimulationState is SimulationState.Running or SimulationState.Starting;
    public bool IsPaused => SimulationState == SimulationState.Paused;
    public bool IsFailed => SimulationState == SimulationState.Failed && !_viewingRecording;
    public string StartText => Text[SimulationState == SimulationState.Paused ? "sim.resume" : "sim.start"];
    public double TimelineEnd => Math.Max(_run?.EndSeconds ?? 0, SimulationRun.TickSeconds);
    public double TimelineSeconds
    {
        get => Head.Seconds;
        set
        {
            if (_run is null || Math.Abs(value - Head.Seconds) < 1e-9) return;
            Head.Seek(value, _run.EndSeconds);
            AfterHeadChange();
        }
    }
    public string TimelineText => $"{Show.N(Head.Seconds)} / {Show.N(_run?.EndSeconds ?? 0)} s";
    public string PlayText => Text[Head.Playing ? "timeline.pause" : "timeline.play"];
    public bool IsPlaying => Head.Playing;
    public bool IsLive => _controller.IsActive && Head.Following;

    /// <summary>Every chart that can be shown for the vehicle.</summary>
    public IReadOnlyList<TelemetryChartModel> Charts { get => _charts; private set { if (Set(ref _charts, value)) Raise(nameof(VisibleCharts)); } }
    public IEnumerable<TelemetryChartModel> VisibleCharts => _charts.Where(c => Preferences.Charts.Contains(c.TitleKey));
    public ChartWindow ChartWindow { get; } = new();
    public void ShowChart(string key, bool show)
    {
        Preferences = Preferences with { Charts = show ? [.. Preferences.Charts.Append(key).Distinct()] : [.. Preferences.Charts.Where(k => k != key)] };
        Raise(nameof(VisibleCharts));
    }
    public ObservableCollection<ValueRow> LiveValues { get; } = [.. new[] { "time", "mode", "intent", "phase", "waypoint", "distance", "speed", "position", "attitude", "yawRate", "force", "estimateError", "saturation", "compute" }.Select(k => new ValueRow("value." + k))];
    public ObservableCollection<ValueRow> TwinValues { get; } = [.. new[] { "mode", "time", "age", "position", "yaw", "positionError", "yawError", "positionStd", "velocityStd", "fresh", "model" }.Select(k => new ValueRow("twin." + k))];
    public ObservableCollection<ValueRow> ResultValues { get; } = [];
    public bool HasTwin { get; private set; }
    public bool HasResult => ResultValues.Count > 0;
    public ObservableCollection<RecordingRow> Recordings { get; } = [];
    public RecordingRow? SelectedRecording { get => _selectedRecording; set { if (Set(ref _selectedRecording, value)) RefreshCommands(); } }
    public ObservableCollection<LogEntry> Console { get; } = [];
    /// <summary>The first line of the newest entry. The status bar has one line; the console shows the rest.</summary>
    public string LastLog => Console.Count > 0 ? Console[^1].Text.Split('\n', 2)[0].TrimEnd() : "";
    public bool LastLogIsError => Console.Count > 0 && Console[^1].IsError;

    // ---- Project operations ----------------------------------------------------------------------------------
    public void OpenSample() => OpenProject(StudioProject.MaveraSample, null);
    /// <summary>Project files that ship with Studio.</summary>
    public IReadOnlyList<string> Samples { get; } = Directory.Exists(SamplesFolder) ? [.. Directory.GetFiles(SamplesFolder, "*" + StudioProject.FileExtension).Order(StringComparer.Ordinal)] : [];
    private static string SamplesFolder => Path.Combine(AppContext.BaseDirectory, "Samples");
    /// <summary>Opens a copy without a file, so that saving never changes the shipped one.</summary>
    public void OpenSampleFile(string file) => Guard(() => OpenProject(StudioProject.Load(file), null));
    public void OpenProjectFile(string file) => Guard(() =>
    {
        StudioProject project;
        try { project = StudioProject.Load(file); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException) { throw new InvalidDataException(Text.Format("log.projectUnreadable", file, e.Message), e); }
        OpenProject(project, Path.GetFullPath(file));
    });

    public void OpenProject(StudioProject project, string? file)
    {
        if (_controller.IsActive) { Log(LogLevel.Warning, "log.stopFirst"); return; }
        if (Vehicles.All(v => v.ProfileId != project.ProfileId))
        {
            Log(LogLevel.Error, "log.profileBroken", project.ProfileId);
            return;
        }
        _undo.Clear();
        _redo.Clear();
        _projectFile = file;
        _savedProject = file is null ? null : project;
        ShowRun(null, false);
        Apply(project);
        SelectCamera(ViewportCameraKind.Orbit);
        if (file != null) Remember(file);
        Document = StudioDocument.Simulation;
        Log(LogLevel.Info, "log.projectOpened", project.Name);
    }

    public void SaveProject(string file) => Guard(() =>
    {
        if (_project is null) return;
        string name = Path.GetFileName(file);
        if (name.EndsWith(StudioProject.FileExtension, StringComparison.OrdinalIgnoreCase)) name = name[..^StudioProject.FileExtension.Length];
        if (_projectFile is null) _project = _project with { Name = name };
        _project.Save(file);
        _savedProject = _project;
        _projectFile = Path.GetFullPath(file);
        Remember(_projectFile);
        BuildTree();
        Raise(nameof(Title)); Raise(nameof(IsDirty)); Raise(nameof(ProjectFile));
        Log(LogLevel.Info, "log.projectSaved", _projectFile);
    });

    public void AddWaypoint(PlanarPoint? at)
    {
        if (!CanEditMission || _project!.Waypoints.Count >= 256) return;
        var last = _project.Waypoints.Count > 0 ? _project.Waypoints[^1] : new MissionPoint(0, 0);
        // A vehicle that cannot go to a place still gets a leg that it can perform.
        var kind = at is null && last.Kind != SilLegKindV2.Waypoint ? SilLegKindV2.Vertical : SilLegKindV2.Waypoint;
        var point = at is null ? new MissionPoint(kind == SilLegKindV2.Waypoint ? last.X + 4 : last.X, last.Y, last.Z, kind)
            : new MissionPoint(Math.Round(at.X, 2), Math.Round(at.Y, 2), last.Z);
        Change(p => p with { Waypoints = [.. p.Waypoints, point] });
        SelectedWaypoint = Waypoints[^1];
    }

    /// <summary>Selects a camera. The top view frames the start, the route and the obstacles.</summary>
    public void SelectCamera(ViewportCameraKind kind, ViewportCamera? camera = null)
    {
        var points = (_project?.Waypoints ?? []).Select(w => new PlanarPoint(w.X, w.Y)).Concat((_project?.World ?? []).Select(o => new PlanarPoint(o.X, o.Y))).Append(new PlanarPoint(0, 0)).ToArray();
        double x = (points.Min(p => p.X) + points.Max(p => p.X)) / 2, y = (points.Min(p => p.Y) + points.Max(p => p.Y)) / 2;
        double radius = points.Max(p => Math.Sqrt(Math.Pow(p.X - x, 2) + Math.Pow(p.Y - y, 2)));
        (camera ?? Camera).Select(kind, _vehicle?.LengthM ?? 1, x, y, radius);
    }

    public void MoveWaypointTo(int number, PlanarPoint to) => Change(p => p with
    {
        Waypoints = p.Waypoints.Select((w, i) => i == number - 1 ? w with { X = Math.Round(to.X, 2), Y = Math.Round(to.Y, 2) } : w).ToArray()
    });

    private void RemoveWaypoint()
    {
        int index = SelectedWaypoint!.Number - 1;
        Change(p => p with { Waypoints = p.Waypoints.Where((_, i) => i != index).ToArray() });
        SelectedWaypoint = Waypoints.Count > 0 ? Waypoints[Math.Min(index, Waypoints.Count - 1)] : null;
    }

    private void MoveWaypoint(int by)
    {
        int index = SelectedWaypoint!.Number - 1;
        var points = _project!.Waypoints.ToArray();
        (points[index], points[index + by]) = (points[index + by], points[index]);
        Change(p => p with { Waypoints = points });
        SelectedWaypoint = Waypoints[index + by];
    }

    private void Change(Func<StudioProject, StudioProject> edit, bool visual = false)
    {
        if (_project is null || _loadingRows || (IsMissionLocked && !visual)) return;
        var next = edit(_project);
        if (next == _project) return;
        _undo.AddLast(_project);
        if (_undo.Count > MaxUndo) _undo.RemoveFirst();
        _redo.Clear();
        if (!visual) ShowDesign();
        Apply(next);
    }

    private void Travel(LinkedList<StudioProject> from, LinkedList<StudioProject> to)
    {
        if (_project is null || from.Last is null) return;
        var next = from.Last.Value;
        from.RemoveLast();
        to.AddLast(_project);
        ShowDesign();
        Apply(next);
    }

    /// <summary>An edited mission no longer matches the displayed run, so the design is shown instead.</summary>
    private void ShowDesign() { if (_run != null && !_controller.IsActive) ShowRun(null, false); }

    private void Apply(StudioProject project)
    {
        bool vehicleChanged = _vehicle?.ProfileId != project.ProfileId;
        _project = project;
        _loadingRows = true;
        try
        {
            while (Waypoints.Count > project.Waypoints.Count) Waypoints.RemoveAt(Waypoints.Count - 1);
            for (int i = 0; i < project.Waypoints.Count; i++)
            {
                var p = project.Waypoints[i];
                if (i < Waypoints.Count) Waypoints[i].Load(p);
                else Waypoints.Add(new WaypointRow(i + 1, p, row => Change(q => q with
                {
                    Waypoints = q.Waypoints.Select((w, n) => n == row.Number - 1 ? row.Value : w).ToArray()
                })));
            }
            LoadWorld(project.World);
        }
        finally { _loadingRows = false; }
        if (vehicleChanged)
        {
            _vehicle = Vehicles.First(v => v.ProfileId == project.ProfileId);
            _device = null;
            Charts = TelemetryChartModel.For(_vehicle);
            Raise(nameof(SelectedVehicle)); Raise(nameof(SelectedDevice));
            RebuildInspector();
            SelectCamera(Camera.Kind);
            _ = InspectVehicleAsync(_vehicle);
        }
        BuildTree();
        RefreshWorldTools();
        foreach (string name in new[]
        {
            nameof(Project), nameof(HasProject), nameof(Title), nameof(IsDirty), nameof(MissionSummary), nameof(MissionProblem), nameof(HasMissionProblem),
            nameof(MissionWarning), nameof(HasMissionWarning),
            nameof(GeofenceRadiusM), nameof(MinZ), nameof(MaxZ), nameof(TimeLimitSeconds), nameof(CurrentEastMps), nameof(CurrentNorthMps), nameof(WindNorthMps), nameof(Seed), nameof(TwinMode), nameof(SimulationMode), nameof(CanChooseSpeed),
            nameof(WaveAmplitudeM), nameof(VisibilityM), nameof(SunElevationDeg), nameof(SunAzimuthDeg), nameof(CanEditMission)
        }) Raise(name);
        RefreshCommands();
    }

    private void Remember(string file)
    {
        Preferences = Preferences.WithRecent(file);
        Raise(nameof(RecentProjects));
    }

    public IReadOnlyList<string> RecentProjects => Preferences.RecentProjects.Where(File.Exists).ToArray();

    // ---- Simulation operations -------------------------------------------------------------------------------
    private void StartOrResume()
    {
        if (SimulationState == SimulationState.Paused) { Head.Follow(); _controller.Resume(); }
        else Begin(paused: false);
    }

    private void StepSimulation()
    {
        if (!_controller.IsActive) { Begin(paused: true); return; }
        Head.Follow();
        _controller.Step();
    }

    private void Begin(bool paused) => Guard(() =>
    {
        if (_project is null || _vehicle is null) return;
        if (RunProblem is { } problem) { Log(LogLevel.Error, problem); return; }
        if (!File.Exists(_runtimeDll)) { Log(LogLevel.Error, "log.runtimeMissing", _runtimeDll); return; }
        EditRoute = false;
        if (_controller.Record != null) UseController(_sessions.Create());
        _sessions.Start(_controller, Request(paused));
        ShowRun(_controller.Run, false);
        Log(LogLevel.Info, "log.simStarted", _project.ProfileId, _project.Seed);
        Document = StudioDocument.Simulation;
    });

    private void OnSimulationState(SimulationController session, SimulationState state)
    {
        OnSessionChanged(session);
        if (session != _controller)
        {
            if (state is SimulationState.Finished or SimulationState.Failed && session.Record is { } other)
            {
                Log(state == SimulationState.Failed ? LogLevel.Error : LogLevel.Info, "log.backgroundEnded", other.SessionId, Text["session." + other.State], other.TerminalReason);
                RefreshRecordings();
                OnSeriesSessionEnded(session);
            }
            return;
        }
        if (state is SimulationState.Finished or SimulationState.Failed && session.Run is { } run && ReferenceEquals(run, _run))
        {
            Tick();
            var level = state == SimulationState.Failed ? LogLevel.Error : run.Outcome == SimulationOutcome.MissionCompleted ? LogLevel.Info : LogLevel.Warning;
            Log(level, "log.simEnded", Text["result." + run.Outcome] + (run.Error is null ? "" : $" — {run.Error}"));
            BuildResult();
            if (session.RecordingDirectory is { } saved)
            {
                Log(LogLevel.Info, "log.recorded", saved);
                OnRecorded(saved);
                RefreshRecordings();
                SelectedRecording = Recordings.FirstOrDefault(r => r.Entry.Directory == saved) ?? SelectedRecording;
            }
        }
        RaiseSimulation();
    }

    /// <summary>Ends the active simulation and returns after its recording has been written.</summary>
    public async Task StopSimulationAsync()
    {
        if (!_controller.IsActive) return;
        await _controller.StopAsync().ConfigureAwait(false);
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(written.SetResult); // Runs after the state change that StopAsync has already posted.
        await written.Task.ConfigureAwait(false);
    }

    private void ShowRun(SimulationRun? run, bool recording, string? directory = null)
    {
        _run = run;
        _viewingRecording = recording;
        ResetMarkers(directory);
        _trail = [];
        _twinPath = null;
        _trailIndex = -1;
        ChartWindow.Reset();
        Video.Reset();
        _trailVersion++;
        _loggedIndex = 0;
        _loggedMode = _loggedIntent = null;
        _loggedWaypoint = 0;
        Head.Reset(following: !recording);
        BuildResult();
        UpdateValues();
        Raise(nameof(Run)); Raise(nameof(ViewingRecording));
        RaiseSimulation();
    }

    private void TogglePlayback()
    {
        if (Head.Playing) Head.Hold();
        else if (_run != null) Head.Play(_run.EndSeconds);
        RaisePlayback();
    }

    private void Nudge(int by)
    {
        if (_run is not { Count: > 0 } run) return;
        if (SimulationState == SimulationState.Running) _controller.Pause();
        Head.Seek(run[Math.Clamp(run.IndexAt(Head.Seconds) + by, 0, run.Count - 1)].Seconds, run.EndSeconds);
        AfterHeadChange();
    }

    private void GoLive() { Head.Follow(); AfterHeadChange(); }

    private void AfterHeadChange()
    {
        UpdateValues();
        RaisePlayback();
    }

    /// <summary>Scene at the current display time. Called once per drawn frame.</summary>
    public StudioSceneFrame? NextFrame()
    {
        AdvanceHead();
        if (_run is null && _gatewayScene is { } live) return new(live.ToCanonicalUtf8(), live.SimTimeSeconds, _trailVersion, _trail, null);
        if (_project is null || _vehicle is null) return null;
        if (_run is not { Count: > 0 } run)
        {
            var pose = new SilObservationV1(1, _vehicle.ProfileId, _vehicle.VehicleId, 0, 0, new(0, 0, 0), 0, 0, 0, "PREVIEW");
            var preview = SimulationScene.Build(pose, (_project with { World = VisibleWorld }).ToMission(), _vehicle.Domain, ++_sceneSequence, 0, VisibleWorld);
            return new(preview.ToCanonicalUtf8(), 0, _trailVersion, _trail, null) { Subject = default(CameraSubject) };
        }
        int index = run.IndexAt(Head.Seconds);
        bool twin = Document == StudioDocument.Twin || Layers.HasFlag(ViewportLayers.Twin);
        if (index != _trailIndex || twin != _twinPath is not null)
        {
            _twinPath = twin ? run.TwinPath(index) : null;
            _trail = run.Trail(index, 3000);
            _trailIndex = index;
            _trailVersion++;
        }
        var sample = run.Sample(Head.Seconds)!;
        return new(SimulationScene.Build(sample, run.Mission, _vehicle.Domain, ++_sceneSequence, 0, run.World, _twinPath, run).ToCanonicalUtf8(), Head.Seconds, _trailVersion, _trail, sample);
    }

    /// <summary>Shows a validated Gateway SIL scene while no local run or recording is open. Null ends the live view.</summary>
    public void ShowGatewayScene(VizSceneDeltaV1? scene)
    {
        if (scene is null && _gatewayScene is null) return;
        _gatewayScene = scene;
        if (_run is null)
        {
            _trail = scene is null ? [] : Gateway.History.SelectMany(f => new[] { f.Vehicles[0].X, f.Vehicles[0].Y, f.Vehicles[0].Z }).ToArray();
            _trailVersion++;
        }
        Raise(nameof(StateKey)); Raise(nameof(StateText));
    }

    /// <summary>Opens a renderer scene recording. It has no telemetry details, so those read-outs stay empty.</summary>
    public void OpenSceneFile(string file) => Guard(() =>
    {
        if (_controller.IsActive) { Log(LogLevel.Warning, "log.stopFirst"); return; }
        Gateway.LoadReplay(file);
        var first = Gateway.Replay[0];
        var node = first.Vehicles[0];
        var vehicle = Vehicles.FirstOrDefault(v => v.ProfileId == node.ProfileId) ?? throw new InvalidDataException(Text.Format("log.profileBroken", node.ProfileId));
        var legs = first.Route?.Select(p => new SilLegV2(SilLegKindV2.Waypoint, p.X, p.Y, p.Z)).ToArray() ?? [];
        var mission = new SilMissionV2(2, node.ProfileId, first.Overlay?.GeofenceRadiusM ?? 0, 0, 0, legs,
            Obstacles: first.Obstacles?.Select(o => new SilObstacleV1(o.ObstacleId, o.X, o.Y, o.RadiusM)).ToArray());
        var run = new SimulationRun(mission, vehicle.CollisionRadiusM, new FileInfo(file).LastWriteTimeUtc);
        foreach (var f in Gateway.Replay)
        {
            var v = f.Vehicles[0];
            run.Append(new SilObservationV1(1, v.ProfileId, v.VehicleId, f.Sequence, f.SimTimeSeconds, new(v.X, v.Y, v.Z), v.RollDeg, v.PitchDeg, v.YawDeg, "—"));
        }
        if (_project?.ProfileId != vehicle.ProfileId) OpenProject(StarterFor(vehicle), null);
        ShowRun(run, true);
        Document = StudioDocument.Simulation;
        Log(LogLevel.Info, "log.recordingOpened", run.Count);
    });

    private VizSceneDeltaV1? _gatewayScene;

    private void AdvanceHead()
    {
        double elapsed = Math.Min(0.25, _frameClock.Elapsed.TotalSeconds);
        _frameClock.Restart();
        if (_run is null) return;
        bool wasPlaying = Head.Playing;
        double factor = Head.Playing && Speed <= 0 ? 8 : Speed;
        Head.Advance(elapsed, _run.EndSeconds, factor, SimulationState == SimulationState.Running);
        if (wasPlaying && !Head.Playing) RaisePlayback();
    }

    /// <summary>Refreshes read-outs. Called several times per second by the view, independently of drawing.</summary>
    public void Tick()
    {
        AdvanceHead();
        LogTransitions();
        UpdateValues();
        RefreshSessions();
        Raise(nameof(TimelineEnd)); Raise(nameof(TimelineSeconds)); Raise(nameof(TimelineText)); Raise(nameof(MeasuredSpeed)); Raise(nameof(IsLive));
        Ticked?.Invoke();
    }

    public event Action? Ticked;

    private void LogTransitions()
    {
        if (_run is not { } run || _viewingRecording) return;
        for (int n = run.Count; _loggedIndex < n; _loggedIndex++)
        {
            var s = run[_loggedIndex];
            if (s.ControlMode != _loggedMode) Log(LogLevel.Info, "log.mode", _loggedMode = s.ControlMode);
            if (s.Detail is not { } d) continue;
            string intent = d.IntentKind;
            if (intent != _loggedIntent) { _loggedIntent = intent; Log(LogLevel.Info, "log.intent", d.IntentKind, d.IntentReason); }
            int reached = d.Task.Completed ? run.Mission.Legs.Length : d.Task.WaypointIndex;
            while (_loggedWaypoint < reached) Log(LogLevel.Info, "log.waypoint", ++_loggedWaypoint, s.Seconds);
        }
    }

    private void UpdateValues()
    {
        Twin.Refresh();
        UpdateLegend();
        AdvanceMarkers();
        if (BottomIndex == InspectorPanel) Engineering.Refresh();
        void Put(ObservableCollection<ValueRow> rows, int i, string value, string unit = "") { rows[i].Value = value; rows[i].Unit = value == "—" ? "" : unit; }
        var run = _run;
        if (run is not { Count: > 0 })
        {
            foreach (var row in LiveValues.Concat(TwinValues)) { row.Value = "—"; row.Unit = ""; }
            SetTwin(false);
            return;
        }
        int index = run.IndexAt(Head.Seconds);
        var s = run[index];
        var d = s.Detail;
        Put(LiveValues, 0, Show.N(s.Seconds), "s");
        Put(LiveValues, 1, s.ControlMode);
        Put(LiveValues, 2, d is null ? "—" : $"{d.IntentKind} · {d.IntentReason}");
        Put(LiveValues, 3, d is null || Missing(d, "ActiveWaypoint") ? "—" : $"{d.Task.Phase} · {d.Task.Reason}");
        Put(LiveValues, 4, d is null ? "—" : d.Task.Completed ? $"{run.Mission.Legs.Length} / {run.Mission.Legs.Length}" : d.Task.WaypointIndex >= 0 ? $"{d.Task.WaypointIndex + 1} / {run.Mission.Legs.Length}" : "—");
        Put(LiveValues, 5, d is { Task.Completed: false } ? Show.N(d.Task.DistanceToWaypointM) : "—", "m");
        Put(LiveValues, 6, d is null ? "—" : Show.N(SimulationRun.Speed(d)), "m/s");
        Put(LiveValues, 7, Show.V(s.Position), "m");
        Put(LiveValues, 8, $"{(Missing(d, "Roll") ? "—" : Show.N(s.RollDeg, "0.0"))}, {(Missing(d, "Pitch") ? "—" : Show.N(s.PitchDeg, "0.0"))}, {Show.N(s.YawDeg, "0.0")}", "°");
        Put(LiveValues, 9, d is null ? "—" : Show.N(d.AngularVelocityDegSec?.Z, "0.0"), "°/s");
        Put(LiveValues, 10, d is null ? "—" : Show.V(d.ForceBodyN, "0.0"), "N");
        Put(LiveValues, 11, d?.Estimate is { } e ? Show.N(SimulationRun.Distance(e.Position, s.Position)) : "—", "m");
        Put(LiveValues, 12, d is null ? "—" : Show.N(d.SaturationRatio * 100, "0"), "%");
        Put(LiveValues, 13, d is null ? "—" : Show.N(d.StepComputeMs), "ms");

        SetTwin(d?.Twin != null);
        if (d?.Twin is not { } t) { foreach (var row in TwinValues) { row.Value = "—"; row.Unit = ""; } return; }
        var plant = t.Seconds <= s.Seconds + 1e-6 && t.Seconds >= run[0].Seconds ? run.Sample(t.Seconds) : null;
        Put(TwinValues, 0, t.Mode);
        Put(TwinValues, 1, Show.N(t.Seconds), "s");
        Put(TwinValues, 2, Show.N(s.Seconds - t.Seconds), "s");
        Put(TwinValues, 3, Show.V(t.Position), "m");
        Put(TwinValues, 4, Show.N(t.YawDeg, "0.0"), "°");
        Put(TwinValues, 5, plant is null ? "—" : Show.N(SimulationRun.Distance(t.Position, plant.Position)), "m");
        Put(TwinValues, 6, plant is null ? "—" : Show.N(Math.Abs(Math.IEEERemainder(t.YawDeg - plant.YawDeg, 360)), "0.0"), "°");
        Put(TwinValues, 7, Show.N(t.PositionStdM, "0.000"), "m");
        Put(TwinValues, 8, Show.N(t.VelocityStdMps, "0.000"), "m/s");
        Put(TwinValues, 9, Text[t.IsFresh ? "yes" : "no"]);
        Put(TwinValues, 10, t.ModelHash.Length > 16 ? t.ModelHash[..16] + "…" : t.ModelHash);
    }

    /// <summary>The producer said that it does not report the quantity.</summary>
    private static bool Missing(SilDetailV1? d, string quantity) => d?.Unreported?.Contains(quantity) == true;

    private void SetTwin(bool present) { if (HasTwin != present) { HasTwin = present; Raise(nameof(HasTwin)); } }

    private void BuildResult()
    {
        ResultValues.Clear();
        if (_run is { Count: > 0 } run && !(ReferenceEquals(run, _controller.Run) && _controller.IsActive))
        {
            var r = run.Summarize();
            void Add(string key, string value, string unit = "") => ResultValues.Add(new ValueRow("result." + key, value, unit));
            Add("outcome", Text["result." + r.Outcome]);
            Add("completedAt", Show.N(r.CompletedAtSeconds), "s");
            Add("duration", Show.N(r.SimulatedSeconds), "s");
            Add("waypoints", $"{r.WaypointsReached} / {r.WaypointCount}");
            Add("path", Show.N(r.PathLengthM), "m");
            Add("maxSpeed", Show.N(r.MaxSpeedMps), "m/s");
            Add("maxError", Show.N(r.MaxEstimateErrorM), "m");
            Add("clearance", Show.N(r.MinObstacleClearanceM), "m");
            Add("collision", r.MinObstacleClearanceM is null ? "—" : Text[r.CollisionEnvelopeEntered ? "yes" : "no"]);
            Add("geofence", Text[r.LeftGeofence ? "yes" : "no"]);
            Add("vertical", Text[r.LeftVerticalLimits ? "yes" : "no"]);
            Add("energy", Show.N(r.EnergyWh), "Wh");
            Add("reason", $"{r.LastPhase} · {r.LastReason}");
            var w = WorldEvaluation.Of(run);
            if (w.GateCount > 0) Add("gates", $"{w.GatesPassed} / {w.GateCount}");
            if (w.StartedInZone is { } started) Add("startZone", Text[started ? "yes" : "no"]);
            if (w.EndedInFinish is { } finished) Add("finishZone", Text[finished ? "yes" : "no"]);
            if (r.Error != null) Add("error", r.Error);
        }
        Raise(nameof(HasResult));
    }

    // ---- Recordings ------------------------------------------------------------------------------------------
    public void RefreshRecordings()
    {
        string? keep = SelectedRecording?.Entry.Directory;
        Recordings.Clear();
        foreach (var entry in SimulationRunArchive.List(Paths.Recordings).Take(200)) Recordings.Add(new RecordingRow(entry));
        SelectedRecording = Recordings.FirstOrDefault(r => r.Entry.Directory == keep) ?? Recordings.FirstOrDefault();
        Comparison.ShowRecordings(Recordings.Select(r => r.Entry).ToArray());
        BuildTree();
    }

    /// <summary>A recording of this size loads within a frame or two. A larger one loads in the background, so that the window stays usable.</summary>
    private const int DirectObservations = 1_000;
    private int _opening;
    private Task _loading = Task.CompletedTask;

    private void OpenSelectedRecording()
    {
        if (SelectedRecording is not { CanOpen: true, Entry: var entry }) return;
        int request = ++_opening;
        if (entry.Manifest!.ObservationCount <= DirectObservations) { OpenRecording(entry.Directory); return; }
        Log(LogLevel.Info, "log.recordingLoading", entry.Manifest.ObservationCount);
        _loading = Task.Run(() =>
        {
            SimulationRun? run = null;
            Exception? error = null;
            try { run = SimulationRunArchive.Load(entry.Directory, keepReadable: true); }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { error = e; }
            // Only the recording that was asked for last is shown.
            _post(() => { if (request == _opening) Guard(() => ShowRecording(run ?? throw new InvalidDataException(error!.Message, error), entry.Directory)); });
        });
    }

    public void OpenRecording(string directory)
    {
        if (_controller.IsActive) { Log(LogLevel.Warning, "log.stopFirst"); return; }
        _opening++;
        ShowRecording(SimulationRunArchive.Load(directory, keepReadable: true), directory);
    }

    private void ShowRecording(SimulationRun run, string directory)
    {
        if (_controller.IsActive) { Log(LogLevel.Warning, "log.stopFirst"); return; }
        AdoptMission(run);
        ShowRun(run, true, directory);
        Document = StudioDocument.Simulation;
        Log(LogLevel.Info, "log.recordingOpened", run.Count);
        if (run.Damage is { } damage) Log(LogLevel.Warning, "log.recordingDamaged", damage, run.Count);
        else if (run.Integrity == RunIntegrity.Changed) Log(LogLevel.Warning, "log.recordingChanged", directory);
    }

    /// <summary>Shows the vehicle and mission of a run when the open project has another vehicle.</summary>
    private void AdoptMission(SimulationRun run)
    {
        var vehicle = Vehicles.FirstOrDefault(v => v.ProfileId == run.Mission.ProfileId) ?? throw new InvalidDataException(Text.Format("log.profileBroken", run.Mission.ProfileId));
        if (_project is null || _project.ProfileId != vehicle.ProfileId)
        {
            _undo.Clear();
            _redo.Clear();
            _projectFile = null;
            _savedProject = null;
            Apply(FromMission(run.Mission, vehicle.DisplayName) with { World = run.World.Count > 0 ? run.World : (run.Mission.Obstacles ?? []).Select(WorldObject.From).ToArray(), Mode = run.Session?.Mode ?? 0 });
        }
    }

    private static StudioProject FromMission(SilMissionV2 r, string name) => new()
    {
        Name = name, ProfileId = r.ProfileId, GeofenceRadiusM = r.RadiusM, Waypoints = r.Legs.Select(l => new MissionPoint(l.X, l.Y, l.Z, l.Kind, l.HoldSeconds, l.ToleranceM)).ToArray(),
        MinZ = r.MinZ, MaxZ = r.MaxZ,
        Environment = r.Environment ?? new(0, 0), Seed = r.Seed ?? 1337, TwinMode = r.TwinMode ?? "Shadow"
    };

    private string RunFile(string folder, string extension) =>
        Path.Combine(folder, $"{_run!.StartedUtc:yyyyMMdd-HHmmss-fff}_{_run.Mission.ProfileId}{extension}");

    private void ExportCsv()
    {
        var run = _run!;
        // New columns stay at the end of the fixed part, so that older evaluation scripts keep working.
        var text = new StringBuilder("time_s,x_m,y_m,z_m,roll_deg,pitch_deg,yaw_deg,vx_mps,vy_mps,vz_mps,est_x_m,est_y_m,est_z_m,mode,intent,waypoint_index,completed");
        var extra = _charts.Where(c => c.TitleKey is "chart.rates" or "chart.force" or "chart.torque" or "chart.targetXy" or "chart.targetZ" or "chart.crossTrack" or "chart.effort" or "chart.rudder" or "chart.energy"
            or "chart.confidence" or "chart.estimateError" or "chart.twinError").SelectMany(c => c.Series.Where(l => !l.Name.StartsWith("series.estimate", StringComparison.Ordinal) || c.TitleKey == "chart.estimateError")
            .Select(l => (Name: CsvName(c.TitleKey, l.Name), l.Read))).ToArray();
        var thrusters = run[0].Detail?.Thrusters.Select(t => t.Id).ToArray() ?? [];
        foreach (string id in thrusters) text.Append(',').Append(id).Append("_n");
        foreach (var (name, _) in extra) text.Append(',').Append(name);
        text.Append('\n');
        static string F(double? v) => v?.ToString("R", CultureInfo.InvariantCulture) ?? "";
        for (int i = 0; i < run.Count; i++)
        {
            var s = run[i];
            var d = s.Detail;
            text.AppendJoin(',', F(s.Seconds), F(s.Position.X), F(s.Position.Y), F(s.Position.Z), F(Missing(d, "Roll") ? null : s.RollDeg), F(Missing(d, "Pitch") ? null : s.PitchDeg), F(s.YawDeg),
                F(d?.VelocityWorldMps.X), F(d?.VelocityWorldMps.Y), F(d?.VelocityWorldMps.Z), F(d?.Estimate?.Position.X), F(d?.Estimate?.Position.Y),
                F(d?.Estimate?.Position.Z), s.ControlMode, d?.IntentKind, Missing(d, "ActiveWaypoint") ? null : d?.Task.WaypointIndex, Missing(d, "ActiveWaypoint") ? null : d?.Task.Completed);
            foreach (string id in thrusters) text.Append(',').Append(F(d?.Thrusters.FirstOrDefault(t => t.Id == id)?.ThrustN));
            foreach (var (_, read) in extra) text.Append(',').Append(F(read(run, i)));
            text.Append('\n');
        }
        string file = AtomicFile.Unused(RunFile(Path.Combine(Paths.Documents, "Exports"), ".csv"));
        AtomicFile.WriteAllText(file, text.ToString());
        Log(LogLevel.Info, "log.exported", file);
    }

    /// <summary>Column name with its unit. It does not follow the language of the application.</summary>
    private static string CsvName(string chart, string series) => (chart, series) switch
    {
        ("chart.rates", _) => $"rate_{series.ToLowerInvariant()}_dps",
        ("chart.force", _) => $"force_{series.ToLowerInvariant()}_n",
        ("chart.torque", _) => $"torque_{series.ToLowerInvariant()}_nm",
        (_, "series.targetX") => "target_x_m", (_, "series.targetY") => "target_y_m", (_, "series.targetZ") => "target_z_m",
        (_, "series.crossTrack") => "cross_track_m", (_, "series.command") => "mean_command_pct", (_, "series.saturation") => "saturation_pct",
        (_, "series.rudder") => "rudder_deg", (_, "series.propulsion") => "propulsion_wh", (_, "series.servo") => "servo_wh", (_, "series.avionics") => "avionics_wh",
        (_, "series.confidence") => "observability_confidence_pct", (_, "series.estimate") => "estimate_error_m",
        (_, "series.twinError") => "twin_error_m", (_, "series.twinBound") => "twin_2sigma_m",
        _ => throw new InvalidOperationException($"No column name for {chart}/{series}")
    };

    // ---- Video ------------------------------------------------------------------------------------------------
    public VideoExportViewModel Video { get; }
    internal bool CanExportVideo => _run is { Count: > 1 } && _vehicle != null && !_controller.IsActive;
    /// <summary>File name without an extension, or null while there is nothing to export.</summary>
    internal string? VideoSource(VideoSize size, int fps) => CanExportVideo ? RunFile(Paths.Videos, $"_{size.Width}x{size.Height}_{fps}fps") : null;

    // ---- Tree and inspector ----------------------------------------------------------------------------------
    public void SelectNode(StudioTreeNode? node)
    {
        switch (node?.Payload)
        {
            case VehicleProfileSummary: SelectedDevice = null; InspectorIndex = 0; break;
            case VehicleMountedDevice device: SelectedDevice = device; InspectorIndex = 0; break;
            case WaypointRow w: SelectedWaypoint = w; InspectorIndex = 1; break;
            case WorldRow o: SelectedObject = o; InspectorIndex = 1; break;
            case RecordingRow r: SelectedRecording = r; BottomIndex = 4; break;
        }
        if (node?.Kind == StudioNodeKind.Environment) InspectorIndex = 2;
    }

    public const int VideoPanel = 5, SessionPanel = 6, InspectorPanel = 7;
    private int _inspectorIndex, _bottomIndex;
    public int InspectorIndex { get => _inspectorIndex; set => Set(ref _inspectorIndex, value); }
    public int BottomIndex { get => _bottomIndex; set { if (Set(ref _bottomIndex, value) && value == VideoPanel) Video.Refresh(); else if (value == InspectorPanel) Engineering.Refresh(); } }
    public EngineeringInspectorViewModel Engineering { get; }
    /// <summary>Asks the view to show one chart.</summary>
    public event Action<string>? ChartRequested;
    internal void FocusChart(string key)
    {
        if (_charts.All(c => c.TitleKey != key)) return;
        ShowChart(key, true);
        BottomIndex = 0;
        ChartRequested?.Invoke(key);
    }

    private void BuildTree()
    {
        if (_project is null || _vehicle is null) return;
        string shape = string.Join('|', Text.Language, _project.Name, _vehicle.ProfileId, Waypoints.Count, string.Join(',', World.Select(o => $"{o.Id}/{o.Place}")),
            string.Join(',', Recordings.Take(10).Select(r => r.Title)));
        if (shape == _treeShape) return;
        _treeShape = shape;
        var collapsed = Tree.SelectMany(Flatten).Where(n => !n.IsExpanded).Select(n => n.Title).ToHashSet();
        StudioTreeNode Folder(StudioNodeKind kind, string key, IEnumerable<StudioTreeNode> children, object? payload = null, string detail = "")
        {
            var node = new StudioTreeNode(kind, Text[key], payload) { Detail = detail };
            foreach (var c in children) node.Children.Add(c);
            node.IsExpanded = !collapsed.Contains(node.Title);
            return node;
        }
        StudioTreeNode WorldFolder(string key, bool affects)
        {
            var rows = World.Where(o => o.AffectsRuntime == affects).ToArray();
            return Folder(StudioNodeKind.Folder, key, rows.Select(o => new StudioTreeNode(StudioNodeKind.Obstacle, o.Id, o) { Detail = o.Place }), detail: $"{rows.Length}");
        }
        StudioTreeNode Device(VehicleMountedDevice d) => new(StudioNodeKind.Device, d.Name, d);
        var root = new StudioTreeNode(StudioNodeKind.Project, _project.Name);
        root.Children.Add(Folder(StudioNodeKind.Vehicle, "tree.vehicle",
        [
            Folder(StudioNodeKind.Folder, "tree.actuators", _vehicle.Actuators.Select(Device), detail: $"{_vehicle.Actuators.Count}"),
            Folder(StudioNodeKind.Folder, "tree.sensors", _vehicle.Sensors.Select(Device), detail: $"{_vehicle.Sensors.Count}")
        ], _vehicle, _vehicle.DisplayName));
        root.Children.Add(Folder(StudioNodeKind.Folder, "tree.mission",
        [
            Folder(StudioNodeKind.Folder, "tree.waypoints", Waypoints.Select(w => new StudioTreeNode(StudioNodeKind.Waypoint, $"WP {w.Number}", w)), detail: $"{Waypoints.Count}"),
            WorldFolder("tree.obstacles", affects: true), WorldFolder("tree.scenery", affects: false),
            new StudioTreeNode(StudioNodeKind.Environment, Text["tree.environment"])
        ]));
        root.Children.Add(Folder(StudioNodeKind.Folder, "tree.recordings",
            Recordings.Take(10).Select(r => new StudioTreeNode(StudioNodeKind.Recording, r.ShortTitle, r)), detail: $"{Recordings.Count}"));
        Tree.Clear();
        Tree.Add(root);
    }

    private string _treeShape = "";
    private static IEnumerable<StudioTreeNode> Flatten(StudioTreeNode n) => n.Children.SelectMany(Flatten).Prepend(n);

    private void RebuildInspector()
    {
        Inspector.Clear();
        static ValueRow Row(VehicleProperty p) => new(p.LabelKey, p.Value, p.Unit);
        if (_device is { } d) Inspector.Add(new ValueGroup("group.device", d.Properties.Select(Row).ToArray()));
        else if (_vehicle is { } v)
            foreach (var g in v.Groups.Where(g => g.Properties.Count > 0)) Inspector.Add(new ValueGroup(g.TitleKey, g.Properties.Select(Row).ToArray()));
        Raise(nameof(InspectorTitle)); Raise(nameof(InspectorSubtitle)); Raise(nameof(IsDeviceSelected));
    }

    // ---- Shared ----------------------------------------------------------------------------------------------
    public void Log(LogLevel level, string key, params object?[] args) => LogText(level, args.Length == 0 ? Text[key] : Text.Format(key, args));

    public void LogText(LogLevel level, string text)
    {
        if (Console.Count >= MaxLog) Console.RemoveAt(0);
        Console.Add(new LogEntry(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), level, text));
        Raise(nameof(LastLog)); Raise(nameof(LastLogIsError));
    }

    /// <summary>Runs an operator action. Expected failures are shown in the console instead of ending the application.</summary>
    public void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException
            or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        {
            LogText(LogLevel.Error, e.Message);
        }
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != "Item") return;
        Preferences = Preferences with { Language = Text.Language };
        foreach (var row in LiveValues.Concat(TwinValues)) row.Relabel();
        Video.Refresh();
        BuildResult();
        RebuildInspector();
        RebuildSupport();
        Designer.Relabel();
        Twin.Relabel();
        Engineering.Relabel();
        Comparison.Relabel();
        foreach (var s in Sessions) s.Refresh(force: true);
        BuildSessionDetails();
        Raise(nameof(SimulationMode));
        foreach (var w in Waypoints) w.RaiseAll();
        foreach (var o in World) o.RaiseAll();
        Raise(nameof(Tools)); Raise(nameof(Tool)); Raise(nameof(GridSteps)); Raise(nameof(GridStep)); Raise(nameof(MeasureText));
        RefreshWorldTools();
        UpdateValues();
        Experiments.Refresh();
        RefreshRecordings();
        Charts = [.. Charts];
        foreach (string name in new[] { nameof(Title), nameof(MissionSummary), nameof(MissionProblem), nameof(MissionWarning) }) Raise(name);
        RaiseSimulation();
    }

    private void RaiseSimulation()
    {
        foreach (string name in new[]
        {
            nameof(SimulationState), nameof(IsSimulationActive), nameof(StateText), nameof(StateKey), nameof(IsRunning), nameof(IsPaused), nameof(IsFailed),
            nameof(StartText), nameof(IsMissionLocked), nameof(CanEditMission), nameof(EditRoute), nameof(TimelineEnd)
        }) Raise(name);
        RaisePlayback();
    }

    private void RaisePlayback()
    {
        foreach (string name in new[] { nameof(TimelineSeconds), nameof(TimelineText), nameof(PlayText), nameof(IsPlaying), nameof(IsLive) }) Raise(name);
        RefreshCommands();
    }

    private void RefreshCommands() { foreach (var c in _commands) c.Refresh(); Video.Refresh(); }

    public async ValueTask DisposeAsync()
    {
        Text.PropertyChanged -= OnLanguageChanged;
        _closing.Cancel();
        Video.Close();
        _inspection?.Dispose();
        Designer.Dispose();
        _opening++;
        await _loading.ConfigureAwait(false); // It still reads its files.
        await _controller.DisposeAsync().ConfigureAwait(false);
        await _sessions.DisposeAsync().ConfigureAwait(false);
        _closing.Dispose();
    }
}

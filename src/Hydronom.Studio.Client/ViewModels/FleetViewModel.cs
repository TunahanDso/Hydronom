using System.Globalization;
using System.Text;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Fleet;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;

namespace Hydronom.Studio.Client.ViewModels;

public enum FleetState { Idle, Starting, Ready, Running, Paused, Finished, Failed, Loading, Replay }

public sealed record FleetChoice(string Value, string Label) { public override string ToString() => Label; }
public sealed record FleetTaskRow(string Name, string Owner, string State, string Progress, string Reason, string Color, bool Active);
public sealed record FleetEventRow(double T, string Time, string Subject, string Text, bool Alarm, string Color);
/// <summary>One criterion that the manifest of the run fixed before its start, with what the independent evaluation measured.</summary>
public sealed record FleetCriterionRow(string Name, string Required, string Measured, bool Passed)
{
    public string Sign => Passed ? "✓" : "✗";
    public string Color => Passed ? "#3FB37F" : "#E5605B";
}
public sealed record FleetRecordRow(string Folder, string Name, string Detail) { public override string ToString() => Name; }

/// <summary>What the operation screen shows of one vehicle. Unknown values are a dash.</summary>
public sealed class FleetVehicleCard(string id, string name, string color, IReadOnlyList<string> thrusters, IReadOnlyList<double> limits) : ObservableObject
{
    private FleetVehicleFrameV1? _frame;
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Color { get; } = color;
    public IReadOnlyList<string> Thrusters { get; } = thrusters;
    public IReadOnlyList<double> ThrusterLimitsN { get; } = limits;
    public FleetVehicleFrameV1? Frame { get => _frame; private set { _frame = value; Raise(); } }
    public string Activity { get; private set; } = "—";
    public string Task { get; private set; } = "—";
    public string Motion { get; private set; } = "—";
    public string Energy { get; private set; } = "—";
    public double EnergyPercent { get; private set; }
    public string Reserve { get; private set; } = "—";
    public string Navigation { get; private set; } = "—";
    public string Radio { get; private set; } = "—";
    public string Twin { get; private set; } = "—";
    public string Decision { get; private set; } = "—";
    public string Sensors { get; private set; } = "—";
    public bool Alarm { get; private set; }

    internal void Show(FleetVehicleFrameV1? v, FleetFrameV1? frame, FleetSceneV1 scene, Localizer text)
    {
        var d = v?.Detail;
        string F(string key, params object?[] args) => text.Format(key, args);
        Activity = v is null ? "—" : !v.Online ? text["fleet.offline"] : d is null ? "—" : text.Find("fleet.activity." + d.Activity) ?? d.Activity;
        Task = d?.TaskId is { } task ? FleetViewModel.TaskName(task, text, scene) : text["fleet.noTask"];
        if (v is not null)
        {
            double speed = Math.Sqrt(v.Velocity.X * v.Velocity.X + v.Velocity.Y * v.Velocity.Y + v.Velocity.Z * v.Velocity.Z), heading = ((90 - v.YawDeg) % 360 + 360) % 360;
            Motion = v.Position.Z < -0.6 ? F("fleet.motionDeep", speed, heading, -v.Position.Z, v.Position.Z - v.GroundZ) : v.Position.Z > 1.5 ? F("fleet.motionHigh", speed, heading, v.Position.Z) : F("fleet.motion", speed, heading);
        }
        else Motion = "—";
        if (d is not null)
        {
            EnergyPercent = d.Energy.InitialWh > 0 ? 100 * d.Energy.RemainingWh / d.Energy.InitialWh : 0;
            Energy = F("fleet.energy", EnergyPercent, d.Energy.RemainingWh, d.PowerW);
            Reserve = F("fleet.reserve", d.Energy.ReserveWh, d.Energy.ReturnForecastWh, d.Energy.AvailableSeconds / 60);
            Navigation = d.Estimate is null ? text["fleet.noEstimate"] : F("fleet.navigation", d.NavigationSource, d.PositionStdM, v!.EstimateErrorM is { } e ? e.ToString("0.00", CultureInfo.InvariantCulture) : "—");
            Radio = string.Join("   ", scene.Vehicles.Where(o => o.Id != Id).Select(o => $"{o.Name} {Seconds(FleetSceneBuilder.Age(v!, o.Id, frame!.T))}").Append($"{text["fleet.ground"]} {Seconds(d.GroundHeardS > 0 ? Math.Max(0, frame!.T - d.GroundHeardS) : null)}"));
            var twin = d.Twin;
            Twin = twin.Mode is "Disabled" or "Off" ? text["fleet.twinOff"] : F("fleet.twin", twin.HorizonS, twin.LastErrorM is { } miss ? miss.ToString("0.00", CultureInfo.InvariantCulture) : "—", twin.PredictedPowerW, twin.Interventions)
                + (twin.RiskWith is { } with ? "\n" + F("fleet.twinRisk", with.Replace("contact:ais-", "").Replace("contact:", ""), twin.RiskInS, twin.RiskDistanceM) : "");
            Decision = FleetViewModel.Reason(d.DecisionReason, text);
            Sensors = d.SensorHealth is { } h ? string.Join("   ", h.Select(s => s.Split(':')).Select(s => $"{FleetViewModel.SensorKind(scene, Id, s[0])} {(s[^1] is "Simulated" or "Healthy" ? "✓" : text.Find("fleet.health." + s[^1]) ?? s[^1])}")) : "—";
            Alarm = !v!.Online || d.ThrustersHealthy.Contains(false) || d.Energy.RemainingWh < d.Energy.ReserveWh || twin.RiskWith is not null || d.SensorHealth?.Any(s => s.EndsWith(":Failed", StringComparison.Ordinal)) == true;
        }
        else
        {
            (EnergyPercent, Alarm) = (0, v is { Online: false });
            Energy = Reserve = Navigation = Radio = Twin = Decision = Sensors = "—";
        }
        Frame = v;
        foreach (string p in Shown) Raise(p);
    }

    private static string Seconds(double? s) => s is { } v ? v.ToString("0", CultureInfo.InvariantCulture) + " s" : "—";

    private static readonly string[] Shown = [nameof(Activity), nameof(Task), nameof(Motion), nameof(Energy), nameof(EnergyPercent), nameof(Reserve), nameof(Navigation), nameof(Radio), nameof(Twin), nameof(Decision), nameof(Sensors), nameof(Alarm)];
}

/// <summary>
/// The operation screen: starts the shared world or replays a record of it. Members are used from the UI thread;
/// lines of the simulator arrive on its reader thread and only the newest frame waits for the screen.
/// </summary>
public sealed class FleetViewModel : ObservableObject, IAsyncDisposable
{
    private const string FirstScenario = "operation_blue_horizon_v1";
    private readonly Action<Action> _post;
    private readonly Localizer _text;
    private readonly string? _program;
    private readonly string _recordings;
    private readonly object _arriving = new();
    private readonly List<FleetFrameV1> _waiting = [];
    private readonly RelayCommand[] _commands;
    private bool _posted;
    private FleetSimLink? _link;
    private FleetRecording? _recording;
    private FleetFrameV1? _frame;
    private FleetState _state;
    private int _index = -1;
    private int _run;
    private string _message = "", _runFolder = "";
    private double _speed = 1, _head;
    private bool _playing;

    public FleetViewModel(Localizer text, string recordings, Action<Action> post, string? program, Action<LogLevel, string>? log = null)
    {
        (_text, _recordings, _post, _program) = (text, recordings, post, program);
        Log = log ?? ((_, _) => { });
        ProfilesRoot = program is null ? null : Path.Combine(Path.GetDirectoryName(program)!, "Profiles");
        StartCommand = new(Start, () => _program is not null && _state is not (FleetState.Starting or FleetState.Running or FleetState.Loading));
        PauseCommand = new(Pause, () => _state == FleetState.Running || _state == FleetState.Replay && _playing);
        StepCommand = new(Step, () => _state is FleetState.Ready or FleetState.Paused or FleetState.Running or FleetState.Replay);
        StopCommand = new(() => _ = StopAsync(), () => IsLive);
        _commands = [StartCommand, PauseCommand, StepCommand, StopCommand];
        text.PropertyChanged += (_, e) => { if (e.PropertyName == "Item[]") { Choices(); ReadResult(); if (IsReplay) Message = ReplayMessage(); ShowFrame(); Raise(nameof(StateText)); Raise(nameof(Brief)); Raise(nameof(Title)); } };
        Choices();
        RefreshRecordings();
    }

    public Action<LogLevel, string> Log { get; }
    /// <summary>Where pictures, films and tables of the operator go.</summary>
    /// <summary>Finished runs are looked for here first.</summary>
    public string ExperimentsFolder => _recordings;
    public string OutputsFolder => Path.GetDirectoryName(_recordings.TrimEnd('\\', '/'))!;
    /// <summary>Packages of the vehicles, for their pictures.</summary>
    public string? ProfilesRoot { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand PauseCommand { get; }
    public RelayCommand StepCommand { get; }
    public RelayCommand StopCommand { get; }

    // ---- Choices --------------------------------------------------------------------------------------------------
    public IReadOnlyList<double> Speeds { get; } = [1, 2, 4, 8, 16];
    public IReadOnlyList<FleetChoice> TwinModes { get; private set; } = [];
    public IReadOnlyList<FleetChoice> LearningModes { get; private set; } = [];
    public IReadOnlyList<FleetChoice> Conditions { get; private set; } = [];
    /// <summary>The maps with their mission that lie beside the simulator.</summary>
    public IReadOnlyList<FleetChoice> Scenarios { get; private set; } = [];
    private readonly Dictionary<string, string> _scenarioFiles = new(StringComparer.Ordinal);
    private FleetChoice? _scenarioChoice;
    private bool _choosing;
    public FleetChoice? Scenario
    {
        get => _scenarioChoice;
        set
        {
            string? before = _scenarioChoice?.Value;
            if (!Set(ref _scenarioChoice, value)) return;
            Raise(nameof(Title));
            Raise(nameof(Brief));
            Raise(nameof(IsBasinChosen));
            if (value is not null && value.Value != before && !_choosing) _ = PreviewAsync();
        }
    }

    /// <summary>The name of the shown map: the one of the record or run, or of the choice.</summary>
    public string Title => ScenarioTitle(Scene?.ScenarioId ?? _scenarioChoice?.Value ?? FirstScenario, Scene?.Name);
    private string ScenarioTitle(string id, string? name = null) => _text.Find("fleet.scenario." + id) ?? name ?? id;

    private CancellationTokenSource? _previewing;

    /// <summary>Shows the map of the chosen scenario. A run or a record that is open stays.</summary>
    public async Task PreviewAsync()
    {
        _previewing?.Cancel();
        if (_program is null || !CanConfigure || Scenario is not { } choice || !_scenarioFiles.TryGetValue(choice.Value, out string? file)) return;
        var stop = _previewing = new();
        int run = _run;
        try
        {
            var line = await Task.Run(() => FleetSimLink.PreviewAsync(_program, file, (int)(Seed ?? 1), stop.Token), stop.Token).ConfigureAwait(true);
            if (line?.Scene is not { } scene || run != _run || stop.IsCancellationRequested || !CanConfigure) return;
            CloseRecording();
            Show(scene, new FleetHistory(scene));
            _frame = line.Frame; // Everybody at the place where it starts. It is no part of a record.
            Raise(nameof(Frame));
            State = FleetState.Idle;
            Message = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception) { Log(LogLevel.Warning, e.Message); }
    }

    private bool _authorizeNext;
    /// <summary>A vehicle under water gets its next inspection ahead. Off unless the operator asks for it.</summary>
    private bool _advanced;
    public bool Advanced { get => _advanced; set { if (Set(ref _advanced, value) && value) AuthorizeNext = false; } }
    public bool AuthorizeNext { get => _authorizeNext; set { if (Set(ref _authorizeNext, value) && value) Advanced = false; } }
    private FleetChoice? _twinChoice;
    public FleetChoice? Twin { get => _twinChoice; set => Set(ref _twinChoice, value); }
    private FleetChoice? _learningChoice;
    public FleetChoice? Learning { get => _learningChoice; set => Set(ref _learningChoice, value); }
    private FleetChoice? _conditionChoice;
    public FleetChoice? Condition { get => _conditionChoice; set => Set(ref _conditionChoice, value); }
    private decimal? _seed = 1;
    public decimal? Seed { get => _seed; set { if (Set(ref _seed, value) && IsBasinChosen && !_choosing) _ = PreviewAsync(); } } // Another seed is another basin.
    private FleetChoice? _relief;
    /// <summary>How much the vehicles of a rescue work together.</summary>
    public FleetChoice? Relief { get => _relief; set => Set(ref _relief, value); }
    public IReadOnlyList<FleetChoice> ReliefModes { get; private set; } = [];
    public bool IsBasinChosen => _scenarioChoice is { } map && _scenarioFiles.GetValueOrDefault(map.Value)?.StartsWith(FleetSimLink.Made, StringComparison.Ordinal) == true;
    public bool IsBasin => Scene?.Basin is not null;
    public double RecordHz { get; set; } = 20;

    private void Choices()
    {
        FleetChoice[] Named(string prefix, params string[] values) => [.. values.Select(v => new FleetChoice(v, _text[prefix + v]))];
        string? twin = Twin?.Value, learning = Learning?.Value, condition = Condition?.Value;
        TwinModes = Named("fleet.twinMode.", "Disabled", "Shadow", "PredictiveAdvisory");
        LearningModes = Named("fleet.learningMode.", "Fixed", "Passive", "Active");
        string campaign = _program is null ? "" : Path.Combine(Path.GetDirectoryName(_program)!, "Scenarios", "campaign");
        Conditions = Named("fleet.condition.", [.. new[] { "nominal", "hard-environment", "comms-degraded", "sensor-faults", "energy-actuator" }.Where(c => c == "nominal" || File.Exists(Path.Combine(campaign, c + ".json")))]);
        string? scenario = Scenario?.Value, relief = Relief?.Value;
        ReliefModes = Named("fleet.relief.mode.", "Independent", "Sharing", "Support", "Energy");
        Raise(nameof(ReliefModes));
        Relief = ReliefModes.FirstOrDefault(m => m.Value == relief) ?? ReliefModes[^1];
        if (_scenarioFiles.Count == 0 && _program is not null && Directory.Exists(Path.Combine(Path.GetDirectoryName(_program)!, "Scenarios")))
            foreach (string f in Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(_program)!, "Scenarios"), "operation_*.json").Order(StringComparer.Ordinal)) _scenarioFiles[Path.GetFileNameWithoutExtension(f)] = f;
        if (_program is not null) foreach (string weather in new[] { "normal", "storm", "torrent" }) _scenarioFiles["operation_confluence_" + weather] = FleetSimLink.Made + weather;
        Scenarios = [.. _scenarioFiles.Keys.Select(id => new FleetChoice(id, ScenarioTitle(id)))];
        Raise(nameof(Scenarios));
        _choosing = true;
        Scenario = Scenarios.FirstOrDefault(c => c.Value == scenario) ?? Scenarios.FirstOrDefault(c => c.Value == FirstScenario);
        _choosing = false;
        Channels = [new("", _text["fleet.talk.anyLink"]), new("acoustic", _text["fleet.talk.link.acoustic"]), new("rf", _text["fleet.talk.link.rf"])];
        Raise(nameof(Channels));
        Raise(nameof(TalkTypes));
        Channel = Channels.FirstOrDefault(c => c.Value == _channel?.Value) ?? Channels[0];
        if (Scene is { } shown)
        {
            People = [new("", _text["fleet.talk.all"]), .. shown.Vehicles.Select(v => new FleetChoice(v.Id, v.Name)), new("GROUND", _text["fleet.source.operation"])];
            Raise(nameof(People));
            Person = People.FirstOrDefault(p => p.Value == _person?.Value) ?? People[0];
        }
        Raise(nameof(TwinModes));
        Raise(nameof(LearningModes));
        Raise(nameof(Conditions));
        Twin = TwinModes.FirstOrDefault(c => c.Value == twin) ?? TwinModes[1];
        Learning = LearningModes.FirstOrDefault(c => c.Value == learning) ?? LearningModes[0];
        Condition = Conditions.FirstOrDefault(c => c.Value == condition) ?? Conditions[0];
    }

    public double Speed
    {
        get => _speed;
        set { if (value > 0 && Set(ref _speed, value)) _link?.Send("speed " + value.ToString(CultureInfo.InvariantCulture)); }
    }

    // ---- State ----------------------------------------------------------------------------------------------------
    public FleetState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            Raise(nameof(StateText));
            Raise(nameof(IsLive));
            Raise(nameof(IsReplay));
            Raise(nameof(CanConfigure));
            Raise(nameof(ShowsBrief));
            _panelsAt = 0;
            foreach (var c in _commands) c.Refresh();
        }
    }

    public bool IsLive => _state is FleetState.Starting or FleetState.Ready or FleetState.Running or FleetState.Paused;
    public bool IsReplay => _state == FleetState.Replay;
    public bool CanConfigure => !IsLive && _state != FleetState.Loading;
    public bool IsAvailable => _program is not null;
    /// <summary>The mission in a few sentences, until the operation begins.</summary>
    public bool ShowsBrief => _state is FleetState.Ready or FleetState.Starting or FleetState.Idle;
    public string Brief => _text.Find("fleet.brief." + (_scenarioChoice?.Value ?? FirstScenario)) ?? _text["fleet.brief"];
    public string StateText => _text["fleet.state." + _state] + (_message.Length > 0 ? " · " + _message : "");
    public string Message { get => _message; private set { if (Set(ref _message, value)) Raise(nameof(StateText)); } }

    public FleetSceneV1? Scene { get; private set; }
    public FleetHistory? History { get; private set; }
    public FleetFrameV1? Frame => _frame;
    /// <summary>The map of a chosen scenario with everybody at the start, before anything ran.</summary>
    public bool IsPreview => _state == FleetState.Idle && Scene is not null && _index < 0;
    public FleetRecording? Recording => _recording;
    /// <summary>Index of the shown frame in the history.</summary>
    public int Index => _index;
    public string RunFolder => _runFolder;
    public double HeadSeconds => _head;
    /// <summary>Raised when another scene is shown.</summary>
    public event Action? SceneChanged;

    private IReadOnlyList<FleetVehicleCard> _cards = [];
    public IReadOnlyList<FleetVehicleCard> Cards { get => _cards; private set => Set(ref _cards, value); }
    private IReadOnlyList<FleetTaskRow> _tasks = [];
    public IReadOnlyList<FleetTaskRow> Tasks { get => _tasks; private set => Set(ref _tasks, value); }
    private IReadOnlyList<FleetEventRow> _events = [];
    public IReadOnlyList<FleetEventRow> Events { get => _events; private set => Set(ref _events, value); }
    private IReadOnlyList<FleetRecordRow> _records = [];
    public IReadOnlyList<FleetRecordRow> Records { get => _records; private set => Set(ref _records, value); }
    private string _clockText = "00:00";
    public string ClockText { get => _clockText; private set => Set(ref _clockText, value); }
    private string _phaseText = "";
    public string PhaseText { get => _phaseText; private set => Set(ref _phaseText, value); }
    private string _scoreText = "";
    public string ScoreText { get => _scoreText; private set => Set(ref _scoreText, value); }
    private string _seaText = "";
    public string SeaText { get => _seaText; private set => Set(ref _seaText, value); }
    private string _linkText = "";
    public string LinkText { get => _linkText; private set => Set(ref _linkText, value); }
    private string _paceText = "";
    public string PaceText { get => _paceText; private set => Set(ref _paceText, value); }
    private string _runText = "";
    public string RunText { get => _runText; private set => Set(ref _runText, value); }
    private string _activeText = "";
    public string ActiveText { get => _activeText; private set => Set(ref _activeText, value); }
    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    // ---- Live run -------------------------------------------------------------------------------------------------

    private void Start()
    {
        if (_state == FleetState.Replay) { SetPlaying(true); return; }
        if (_state is FleetState.Ready or FleetState.Paused) { _link?.Send(_state == FleetState.Ready ? "start" : "resume"); return; }
        _ = PrepareAsync(startAtOnce: true);
    }

    /// <summary>Starts the vehicle processes and shows the operation before its first step.</summary>
    public async Task PrepareAsync(bool startAtOnce)
    {
        if (_program is null || IsLive) return;
        Condition ??= Conditions[0];
        // A record of a map that is not here leaves the choice empty. A new run then begins with the first one.
        _choosing = true;
        Scenario ??= Scenarios.FirstOrDefault(c => c.Value == FirstScenario);
        _choosing = false;
        _previewing?.Cancel();
        CloseRecording();
        State = FleetState.Starting;
        Message = "";
        int run = ++_run;
        string id = $"{DateTime.Now:yyyyMMdd-HHmmss}-s{Seed ?? 1:0}-{(Twin?.Value ?? "Shadow").ToLowerInvariant()}";
        string folder = Path.Combine(_recordings, id);
        string? events = Condition is { Value: not "nominal" } c ? Path.Combine(Path.GetDirectoryName(_program)!, "Scenarios", "campaign", c.Value + ".json") : null;
        var request = new FleetRunRequest((int)(Seed ?? 1), Twin?.Value ?? "Shadow", Learning?.Value ?? "Fixed", _speed, folder, RecordHz, Scenario is { } map ? _scenarioFiles[map.Value] : null, events, id, AuthorizeNext) { Advanced = Advanced };
        if (IsBasinChosen) request = request with { Events = null, Advanced = false, AuthorizeNext = false, Relief = Relief?.Value ?? "Energy" };
        bool begin = startAtOnce;
        _lastState = null;
        try
        {
            var link = await Task.Run(() => FleetSimLink.Start(_program, request, line => Received(run, line, ref begin), code => _post(() => Ended(run, code)))).ConfigureAwait(true);
            if (run == _run) _link = link; else await link.DisposeAsync().ConfigureAwait(true);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { Fail(e.Message); }
    }

    private void Received(int run, FleetStreamLineV1 line, ref bool begin)
    {
        if (line.Type == "frame" && line.Frame is { } frame)
        {
            bool post;
            lock (_arriving)
            {
                _waiting.Add(frame);
                (post, _posted) = (!_posted, true);
            }
            if (post) _post(() => TakeFrames(run));
            // A frame also names the state; only a change is news.
            if (line.State is null || line.State == _lastState) return;
        }
        if (line.Type == "scene" && line.Scene is { } scene) _post(() =>
        {
            if (run != _run) return;
            _runFolder = line.Folder ?? "";
            Show(scene, new FleetHistory(scene));
        });
        else if (line.Type == "error") _post(() => { if (run == _run) Fail(line.Error ?? "?"); });
        if (line.State is not null && line.Type is "state" or "frame")
        {
            _lastState = line.State;
            bool go = begin && line.State == "ready";
            if (go) begin = false;
            _post(() =>
            {
                if (run != _run) return;
                if (line.Folder is { } f) _runFolder = f;
                switch (line.State)
                {
                    case "ready": State = FleetState.Ready; if (go) _link?.Send("start"); break;
                    case "running": State = FleetState.Running; break;
                    case "paused": State = FleetState.Paused; break;
                    case "finished": State = FleetState.Finished; Message = _frame is null ? "" : _text.Find("fleet.outcome." + _frame.Outcome) ?? _frame.Outcome; _ = StopAsync(); break; // The record is complete when its processes are gone; it is opened then.
                }
            });
        }
    }

    private string? _lastState; // Belongs to the reader thread of the present link.

    private void TakeFrames(int run)
    {
        FleetFrameV1[] frames;
        lock (_arriving) { frames = [.. _waiting]; _waiting.Clear(); _posted = false; }
        if (run != _run || History is null) return;
        foreach (var f in frames)
        {
            History.Add(f);
            if (f.Events is { } events) History.Events.AddRange(events);
        }
        if (frames.Length == 0) return;
        _frame = frames[^1].Tasks is null && _frame is { Tasks: not null } last ? frames[^1] with { Tasks = last.Tasks, Candidates = last.Candidates } : frames[^1];
        _index = History.T.Count - 1;
        _head = _frame.T;
        ShowFrame();
    }

    private void Ended(int run, int code)
    {
        if (run != _run) return;
        string problems = _link?.Problems ?? "";
        _ = _link?.DisposeAsync().AsTask();
        _link = null;
        if (_state == FleetState.Starting || code != 0 && _state is not (FleetState.Finished or FleetState.Failed)) Fail(problems.Length > 0 ? problems : _text.Format("fleet.ended", code));
        else if (_state != FleetState.Failed) State = FleetState.Finished;
        RefreshRecordings();
        if (_state == FleetState.Finished && _runFolder.Length > 0 && FleetRecording.IsRecording(_runFolder)) _ = OpenAsync(_runFolder, atEnd: true);
    }

    private void Fail(string message)
    {
        Message = message;
        State = FleetState.Failed;
        Log(LogLevel.Error, message);
    }

    private void Pause()
    {
        if (_state == FleetState.Replay) SetPlaying(false);
        else _link?.Send("pause");
    }

    private void Step()
    {
        if (_state == FleetState.Replay) { SetPlaying(false); SeekIndex(_index + 1); }
        else if (_state == FleetState.Running) _link?.Send("pause");
        else _link?.Send("step");
    }

    /// <summary>Ends the run and all of its processes.</summary>
    public async Task StopAsync()
    {
        if (_link is not { } link) return;
        await link.DisposeAsync().ConfigureAwait(true);
    }

    // ---- Record and replay ----------------------------------------------------------------------------------------

    public void RefreshRecordings()
    {
        try
        {
            Records = !Directory.Exists(_recordings) ? [] : [.. Directory.EnumerateDirectories(_recordings).Where(FleetRecording.IsRecording).OrderDescending(StringComparer.Ordinal).Take(200)
                .Select(d => new FleetRecordRow(d, Path.GetFileName(d), $"{new FileInfo(FleetRecording.FramesOf(d)!).Length / 1048576.0:0} MB"))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log(LogLevel.Warning, e.Message); }
    }

    /// <summary>The condition a record was flown in, told by its extra events. Nothing when the record does not say it or was flown with other events.</summary>
    private FleetChoice? ConditionOf(string folder)
    {
        try
        {
            using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            var flown = manifest.RootElement.GetProperty("Events").EnumerateArray().Select(e => e.GetProperty("Id").GetString()!).Where(id => id.StartsWith("x-", StringComparison.Ordinal)).ToHashSet();
            if (flown.Count == 0) return Conditions[0];
            foreach (var c in Conditions.Skip(1))
            {
                using var events = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(_program)!, "Scenarios", "campaign", c.Value + ".json")));
                if (flown.SetEquals(events.RootElement.EnumerateArray().Select(e => e.GetProperty("Id").GetString()!))) return c;
            }
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException) { }
        return null;
    }

    public async Task OpenAsync(string folder, bool atEnd = false)
    {
        if (IsLive || _state == FleetState.Loading) return;
        CloseRecording();
        State = FleetState.Loading;
        Message = Path.GetFileName(folder.TrimEnd('\\', '/'));
        int run = ++_run;
        try
        {
            var recording = await Task.Run(() => FleetRecording.Load(folder)).ConfigureAwait(true);
            if (run != _run) { recording.Dispose(); return; }
            _recording = recording;
            _runFolder = folder;
            Show(recording.Scene, recording.History);
            // The next run starts from the settings of this one.
            Seed = recording.Scene.Seed;
            Twin = TwinModes.FirstOrDefault(c => c.Value == recording.Scene.TwinMode) ?? Twin;
            Learning = LearningModes.FirstOrDefault(c => c.Value == recording.Scene.LearningMode) ?? Learning;
            Condition = ConditionOf(folder);
            _choosing = true;
            Scenario = Scenarios.FirstOrDefault(c => c.Value == recording.Scene.ScenarioId);
            _choosing = false;
            State = FleetState.Replay;
            ReadResult();
            Message = ReplayMessage();
            SeekIndex(atEnd ? recording.Count - 1 : 0);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { if (run == _run) Fail(e.Message); }
    }

    // ---- Independent evaluation -----------------------------------------------------------------------------------

    private IReadOnlyList<FleetCriterionRow> _criteria = [];
    /// <summary>Empty for a run without an evaluation, for example one that broke off.</summary>
    public IReadOnlyList<FleetCriterionRow> Criteria { get => _criteria; private set { if (Set(ref _criteria, value)) Raise(nameof(HasResult)); } }
    private string _declaredText = "", _resultText = "", _resultDetail = "";
    /// <summary>What the operation says about itself.</summary>
    public string DeclaredText { get => _declaredText; private set => Set(ref _declaredText, value); }
    /// <summary>What the evaluation found with the truth of the scenario. Studio only shows it; it judges nothing itself.</summary>
    public string ResultText { get => _resultText; private set => Set(ref _resultText, value); }
    public string ResultDetail { get => _resultDetail; private set => Set(ref _resultDetail, value); }
    public bool HasResult => _criteria.Count > 0;
    /// <summary>The whole result belongs beside the end of the run.</summary>
    public bool ShowsResult => HasResult && _recording is { } r && (_resultForced || _index >= r.Count - 1);
    private bool _resultForced;
    public void ForceResult(bool on) { _resultForced = on; Raise(nameof(ShowsResult)); }

    /// <summary>A bound of the evaluation in the usual signs. The record keeps the original words.</summary>
    private string Readable(string bound)
    {
        string[] w = bound.Split(' ');
        if (w is [">=", _, "of", _] && double.TryParse(w[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double share)) return _text.Format("fleet.share", share * 100, w[3]);
        if (w is [_, "within", ..]) return $"{_text.Find("fleet.arrival." + w[0]) ?? w[0]} ≤ {string.Join(' ', w[2..])}";
        return bound == "none" ? "—" : bound.Replace(">=", "≥").Replace("<=", "≤").Replace(" to ", "–");
    }

    private string ReplayMessage()
    {
        string result = _recording?.Summary?.RootElement.TryGetProperty("TerminalStatus", out var s) == true ? s.GetString() ?? "" : "";
        return result.Length > 0 ? _text.Find("fleet.outcome." + result) ?? result : _text["fleet.unfinished"];
    }

    private void ReadResult()
    {
        if (_recording?.Summary?.RootElement is { } whole && whole.TryGetProperty("Relieved", out var relieved) && relieved.ValueKind == System.Text.Json.JsonValueKind.Object) { ReadRelief(relieved); return; }
        if (_recording?.Summary?.RootElement is not { } summary || !summary.TryGetProperty("Evaluation", out var e) || e.ValueKind != System.Text.Json.JsonValueKind.Object) { Criteria = []; return; }
        string Word(string name) => e.GetProperty(name).GetString() ?? "?";
        string Outcome(string code) => _text.Find("fleet.outcome." + code) ?? code;
        var m = e.GetProperty("Metrics");
        int Number(string name) => m.GetProperty(name).GetInt32();
        DeclaredText = _text.Format("fleet.declared", Outcome(Word("Declared")));
        ResultText = _text.Format("fleet.evaluated", Outcome(Word("Result")));
        ResultDetail = _text.Format("fleet.evaluation", Number("CorrectObjectives"), Number("RequiredObjectives"), Number("MissedDetections"), Number("WrongClassifications"), Number("Unresolved"), Number("FalsePositives"), Number("Collisions"),
            Number("VehiclesRecovered"));
        Criteria = [.. e.GetProperty("Criteria").EnumerateArray().Select(c =>
        {
            string[] id = c.GetProperty("Id").GetString()!.Split(':');
            string name = _text.Find("fleet.criterion." + id[0]) ?? id[0];
            if (id.Length > 1) name += " · " + (Scene?.Vehicles.FirstOrDefault(v => v.Id == id[1])?.Name ?? id[1]);
            return new FleetCriterionRow(name, Readable(c.GetProperty("Required").GetString()!), Readable(c.GetProperty("Measured").GetString()!), c.GetProperty("Passed").GetBoolean());
        })];
    }

    private void ReadRelief(System.Text.Json.JsonElement r)
    {
        string Outcome(string name) => r.GetProperty(name).GetString() is { } code ? _text.Find("fleet.outcome." + code) ?? code : "?";
        DeclaredText = _text.Format("fleet.declared", Outcome("Declared"));
        ResultText = _text.Format("fleet.evaluated", Outcome("Result"));
        var people = r.GetProperty("People").EnumerateArray().ToArray();
        var criteria = r.GetProperty("Criteria").EnumerateArray().ToArray();
        string Measured(string id) => criteria.FirstOrDefault(c => c.GetProperty("Id").GetString() == id) is { ValueKind: System.Text.Json.JsonValueKind.Object } c ? c.GetProperty("Measured").GetString() ?? "?" : "?";
        int Number(string id) => int.TryParse(Measured(id), out int n) ? n : 0;
        ResultDetail = _text.Format("fleet.relief.result", people.Count(p => p.GetProperty("Served").GetBoolean()), people.Length, Number("A-06") + Number("A-07"), Number("A-08"), r.GetProperty("Vehicles").EnumerateArray().Count(v => v.GetProperty("Safe").GetBoolean()));
        Criteria = [.. criteria.Select(c => new FleetCriterionRow(_text.Find("fleet.criterion." + c.GetProperty("Id").GetString()) ?? c.GetProperty("Id").GetString()!, _text.Find("fleet.required." + c.GetProperty("Id").GetString()) ?? c.GetProperty("Required").GetString()!, Readable(Measured(c.GetProperty("Id").GetString()!)), c.GetProperty("Passed").GetBoolean()))];
    }

    public bool IsPlaying => _playing;

    private void SetPlaying(bool on)
    {
        if (on && _recording is { } r && _index >= r.Count - 1) SeekIndex(0);
        _playing = on;
        Raise(nameof(IsPlaying));
        foreach (var c in _commands) c.Refresh();
    }

    /// <summary>Moves a replay on by wall time. Called by the clock of the window.</summary>
    public void Tick(double wallSeconds)
    {
        if (_state != FleetState.Replay || !_playing || _recording is not { } r) return;
        _head += Math.Min(wallSeconds, 0.5) * _speed;
        int index = r.History.IndexAt(_head);
        if (index != _index) SeekIndex(index, keepHead: true);
        if (_head >= r.History.EndSeconds) SetPlaying(false);
    }

    public void Seek(double t)
    {
        if (_state == FleetState.Replay && _recording is { } r) SeekIndex(Math.Max(0, r.History.IndexAt(t)));
    }

    /// <param name="panels">False leaves the texts as they are, for the pictures of a film between two readable changes.</param>
    public void SeekIndex(int index, bool keepHead = false, bool panels = true)
    {
        if (_recording is not { } r) return;
        index = Math.Clamp(index, 0, r.Count - 1);
        try { _frame = r.Frame(index); }
        catch (Exception e) when (e is IOException or InvalidDataException) { Fail(e.Message); return; }
        _index = index;
        if (!keepHead) _head = r.History.T[index];
        if (panels) ShowFrame();
        else { Raise(nameof(HeadSeconds)); Raise(nameof(Frame)); }
        Raise(nameof(ShowsResult));
    }

    private void CloseRecording()
    {
        _playing = false;
        _recording?.Dispose();
        _recording = null;
        _resultForced = false;
        Criteria = [];
        Raise(nameof(ShowsResult));
    }

    // ---- What the panels show -------------------------------------------------------------------------------------

    private void Show(FleetSceneV1 scene, FleetHistory history)
    {
        (Scene, History, _frame, _index, _head) = (scene, history, null, -1, 0);
        Builder = new FleetSceneBuilder(scene, ProfilesRoot) { NameOf = kind => _text.Find("fleet.object." + kind) ?? kind };
        _ = LoadLandAsync(Builder);
        Cards = [.. scene.Vehicles.Select((v, i) => new FleetVehicleCard(v.Id, v.Name, FleetSceneBuilder.ColorOf(i),
            Builder.ProfileOf(i)?.Actuators.Select(a => a.Id).ToArray() ?? [], Builder.ProfileOf(i)?.Actuators.Select(a => a.MaxForwardThrustN).ToArray() ?? []))];
        RunText = RunLine(scene);
        Tasks = [];
        _eventsShown = -1;
        Events = [];
        People = [new("", _text["fleet.talk.all"]), .. scene.Vehicles.Select(v => new FleetChoice(v.Id, v.Name)), new("GROUND", _text["fleet.source.operation"])];
        Raise(nameof(People));
        Person = People.FirstOrDefault(p => p.Value == Person?.Value) ?? People[0];
        _thread = null;
        Raise(nameof(ThreadOnly));
        Traffic = [];
        Routes = [];
        Raise(nameof(Routes));
        Talks = [];
        Raise(nameof(Scene));
        Raise(nameof(IsBasin));
        Raise(nameof(Title));
        SceneChanged?.Invoke();
    }

    /// <summary>The picture begins with the grid of the record and gets the whole valley as soon as it is there.</summary>
    public Task Land { get; private set; } = Task.CompletedTask;
    private Task LoadLandAsync(FleetSceneBuilder builder)
    {
        return Land = _program is null || builder.Scene.Basin is null ? Task.CompletedTask : Load(_program);
        async Task Load(string program)
        {
            try { builder.Land = await Task.Run(() => FleetLandStore.LoadAsync(program, builder.Scene, Path.Combine(OutputsFolder, "Cache"), CancellationToken.None)).ConfigureAwait(true); }
            catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception) { Log(LogLevel.Warning, e.Message); }
        }
    }

    private string RunLine(FleetSceneV1 scene) => _text.Format("fleet.run", scene.RunId, scene.Seed, _text["fleet.twinMode." + scene.TwinMode], _text["fleet.learningMode." + scene.LearningMode], scene.Commit.Length > 8 ? scene.Commit[..8] : scene.Commit);

    public FleetSceneBuilder? Builder { get; private set; }

    private int _eventsShown = -1;
    private bool _conversation;
    public bool Conversation
    {
        get => _conversation;
        set
        {
            if (!Set(ref _conversation, value)) return;
            ShowTalks();
        }
    }

    // ---- What the vehicles say to each other -----------------------------------------------------------------------
    // The list of events beside it is never filtered by these choices, so an alarm cannot disappear with them.
    public IReadOnlyList<FleetChoice> People { get; private set; } = [];
    public IReadOnlyList<FleetChoice> Channels { get; private set; } = [];
    private FleetChoice? _person, _channel;
    public FleetChoice? Person { get => _person; set { if (Set(ref _person, value)) ShowTalks(); } }
    public FleetChoice? Channel { get => _channel; set { if (Set(ref _channel, value)) ShowTalks(); } }
    private IReadOnlyList<FleetTalkRow> _talks = [];
    public IReadOnlyList<FleetTalkRow> Talks { get => _talks; private set { if (Set(ref _talks, value)) Raise(nameof(NoTalks)); } }
    private FleetTalkRow? _talk;
    public FleetTalkRow? SelectedTalk { get => _talk; set => Set(ref _talk, value); }
    public bool NoTalks => _talks.Count == 0;

    /// <summary>The newest messages only. A film lays out a screen larger than its window, where a list draws just the rows inside the window.</summary>
    public int TalkLimit { get; set; } = int.MaxValue;

    private FleetChoice? _senderFilter, _receiverFilter, _typeFilter;
    private string? _thread;
    public FleetChoice? SenderFilter { get => _senderFilter; set { if (Set(ref _senderFilter, value)) ShowTalks(); } }
    public FleetChoice? ReceiverFilter { get => _receiverFilter; set { if (Set(ref _receiverFilter, value)) ShowTalks(); } }
    public FleetChoice? TypeFilter { get => _typeFilter; set { if (Set(ref _typeFilter, value)) ShowTalks(); } }
    public IReadOnlyList<FleetChoice> TalkTypes => [new("", _text["fleet.talk.all"]),
        .. (Scene?.Basin is null ? ["AidRequest", "AidAnswer", "TrackQuery", "TrackAnswer", "NavigationFix", "SharedObservation",
            "HazardNotice", "FleetCommand", "FleetCommandResult", "TaskReceipt", "FleetTaskReport"] : (string[])[.. ReliefText.Types, "NavigationFix", "HazardNotice"])
            .Select(id => new FleetChoice(id, _text.Find("fleet.talk.type." + id) ?? id))];
    public bool ThreadOnly
    {
        get => _thread is not null;
        set
        {
            _thread = value ? SelectedTalk?.Exchange : null;
            Raise(nameof(ThreadOnly));
            ShowTalks();
        }
    }
    public TrafficEdge[] Traffic { get; private set; } = [];
    private string? _query;
    private bool _aidOnly, _criticalOnly;
    public string? TalkQuery { get => _query; set { if (Set(ref _query, value)) ShowTalks(); } }
    public bool AidOnly { get => _aidOnly; set { if (Set(ref _aidOnly, value)) ShowTalks(); } }
    public bool CriticalOnly { get => _criticalOnly; set { if (Set(ref _criticalOnly, value)) ShowTalks(); } }
    public string[] Routes { get; private set; } = [];

    private void ShowTalks()
    {
        if (!_conversation || Scene is not { } scene || History is null) return;
        string? kept = _talk?.Key;
        var talks = FleetConversationLog.At(History.Events, _frame is { } f ? Until(f.T) : 0, Person?.Value ?? "", Channel?.Value ?? "", scene, _text,
            SenderFilter?.Value ?? "", ReceiverFilter?.Value ?? "", TypeFilter?.Value ?? "", _thread);
        RefreshRoutes();
        var query = TalkQuery?.Trim() ?? "";
        talks = talks.Where(t => (!AidOnly || t.IsAid) && (!CriticalOnly || t.Tone == FleetTalkTone.Bad || t.MessageType == "HazardNotice") &&
            (query.Length == 0 || $"{t.Kind} {t.Words} {t.Tip} {t.From} {t.To} {t.State}".Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        Talks = talks.Count > TalkLimit ? [.. talks.Take(TalkLimit)] : talks;
        SelectedTalk = kept is null ? null : Talks.FirstOrDefault(t => t.Key == kept);
    }

    private void RefreshRoutes()
    {
        if (!_conversation || History is null) return;
        Traffic = _frame is { } current ? FleetTraffic.Edges(History.Events, Until(current.T), current.T) : [];
        Routes = [.. Traffic.Select(edge => edge.Describe(_frame?.T ?? 0).Replace("—", _text["fleet.talk.unmeasured"]))];
        Raise(nameof(Routes));
    }

    private FleetTaskV1[]? _tasksShown;
    private string _language = "";

    private void ShowFrame()
    {
        if (Scene is not { } scene) return;
        bool other = _language != _text.Language;
        _language = _text.Language;
        Raise(nameof(HeadSeconds));
        Raise(nameof(Frame));
        // Numbers that change more often than this cannot be read, and each change lays out the panels again.
        if (!other && (_playing || _state == FleetState.Running) && Environment.TickCount64 - _panelsAt < 180) return;
        ShowPanels(scene, other);
    }

    private long _panelsAt;

    private void ShowPanels(FleetSceneV1 scene, bool other)
    {
        _panelsAt = Environment.TickCount64;
        foreach (var card in Cards) card.Show(_frame is null ? null : Array.Find(_frame.Vehicles, v => v.Id == card.Id), _frame, scene, _text);
        if (other) RunText = RunLine(scene);
        if (_frame is not { } f) return;
        ClockText = Clock(f.T);
        PhaseText = _text.Find("fleet.phase." + f.Phase) ?? f.Phase;
        Progress = 100 * f.Score.Progress;
        ScoreText = _text.Format("fleet.score", f.Score.Inspected, f.Score.Candidates, f.Score.FalsePositives, f.Score.Collisions, f.Score.NearMisses, Metres(f.Score.MinVehicleSeparationM), Metres(f.Score.MinObstacleSeparationM), f.Score.Reassignments);
        SeaText = _text.Format("fleet.sea", Math.Sqrt(f.Sea.WindEast * f.Sea.WindEast + f.Sea.WindNorth * f.Sea.WindNorth), Math.Sqrt(f.Sea.CurrentEast * f.Sea.CurrentEast + f.Sea.CurrentNorth * f.Sea.CurrentNorth), f.Sea.SignificantWaveM, f.Sea.VisibilityM / 1000);
        LinkText = _text.Format("fleet.links", Measured(f.Links.RfLatencyMs), Measured(f.Links.AcousticLatencyMs), f.Links.Sent > 0 ? 100.0 * f.Links.Lost / (f.Links.Lost + f.Links.Delivered + 1e-9) : 0) + (f.Links.RfOutage ? " · " + _text["fleet.rfOutage"] : "") + (f.Links.AcousticNoise ? " · " + _text["fleet.acousticNoise"] : "");
        ActiveText = f.ActiveEvents is { Length: > 0 } active ? string.Join(" · ", active.Select(a => _text.Find("fleet.world." + a) ?? a)) : "";
        if (f.Basin is { } b)
        {
            int supplied = b.People.Count(q => q.SuppliedS is not null);
            ScoreText = _text.Format("fleet.relief.score", supplied, b.People.Length, f.Candidates?.Count(c => c.Status is not ("Served" or "NothingThere" or "Unreached")) ?? 0, f.Score.Collisions, f.Score.NearMisses, Metres(f.Score.MinVehicleSeparationM), Metres(f.Score.MinObstacleSeparationM));
            SeaText = _text.Format("fleet.relief.air", Math.Sqrt(f.Sea.WindEast * f.Sea.WindEast + f.Sea.WindNorth * f.Sea.WindNorth), b.RainMmPerHour, b.RiseM, b.FlowFactor, b.VisibilityM / 1000);
            ActiveText = f.ActiveEvents is { Length: > 0 } now ? string.Join(" · ", now.Select(a => ReliefText.World(a, scene, _text))) : "";
        }
        if (f.Performance is { } p) PaceText = _text.Format("fleet.pace", p.RealTimeFactor, p.StepWallMs, p.StepWallP95Ms, Measured(p.CpuPercent));
        if (f.Tasks is not null && (other || !ReferenceEquals(_tasksShown, f.Tasks)))
        {
            _tasksShown = f.Tasks;
            Tasks = [.. f.Tasks.OrderBy(t => t.State is "Active" or "Accepted" or "Offered" ? 0 : t.State is "Completed" ? 2 : t.State is "Pending" or "Waiting" or "Blocked" or "Open" ? 1 : 3).ThenByDescending(t => t.EndedS ?? t.StartedS ?? t.CreatedS).Select(Row)];
        }
        int until = Until(f.T);
        if (other || until != _eventsShown)
        {
            _eventsShown = until;
            Events = [.. RecentEvents(until)];
            ShowTalks();
        }
        else if (_conversation) RefreshRoutes(); // Age and expiry also change during silence.
    }

    private int Until(double t)
    {
        var events = History!.Events;
        int low = 0, high = events.Count;
        while (low < high) { int mid = (low + high) / 2; if (events[mid].T <= t) low = mid + 1; else high = mid; }
        return low;
    }

    private FleetTaskRow Row(FleetTaskV1 t)
    {
        int owner = t.Owner is null ? -1 : Array.FindIndex(Scene!.Vehicles, v => v.Id == t.Owner);
        return new(TaskName(t.Id, _text, Scene), owner >= 0 ? Scene!.Vehicles[owner].Name : "—", _text.Find("fleet.task." + t.State) ?? t.State, t.State is "Active" or "Completed" ? (100 * t.Progress).ToString("0", CultureInfo.InvariantCulture) + " %" : "",
            Scene!.Basin is null ? t.Reason : ReliefText.Reason(t.Reason, Scene, _text), owner >= 0 ? FleetSceneBuilder.ColorOf(owner) : "#5B6B7C", t.State == "Active");
    }

    private IEnumerable<FleetEventRow> RecentEvents(int until)
    {
        var events = History!.Events;
        int remaining = 60;
        for (int i = until - 1; i >= 0 && remaining > 0; --i)
        {
            var e = events[i];
            if (FleetEventText.IsRoutine(e, Scene)) continue;
            yield return EventRow(e);
            remaining--;
        }
    }

    private FleetEventRow EventRow(FleetEventV1 e)
    {
        int vehicle = Array.FindIndex(Scene!.Vehicles, v => v.Id == e.Source);
        string subject = vehicle >= 0 ? Scene.Vehicles[vehicle].Name : _text.Find("fleet.source." + e.Source) ?? e.Source;
        string said = FleetEventText.Of(e.Text, Scene, _text), text = _text.Find("fleet.event." + e.Kind) is { } named && e.Kind != "vehicle" ? $"{named}: {said}" : said;
        text = ReliefText.Event(e, Scene, _text) ?? text;
        return new(e.T, Clock(e.T), subject, text, e.Kind is "Collision" or "HardLanding" or "NearMiss" or "lost" or "no-answer", vehicle >= 0 ? FleetSceneBuilder.ColorOf(vehicle) : "#93A1B1");
    }

    public static string TaskName(string id, Localizer text, FleetSceneV1? scene = null)
    {
        if (scene?.Basin is not null && ReliefText.Call(id, scene, text) is { } asked) return asked;
        if (text.Find("fleet.kind." + id.Replace(' ', ':')) is { } own) return own; // What a vehicle gives itself to do: local:return.
        string[] parts = id.Split(':');
        string kind = text.Find("fleet.kind." + parts[0]) ?? parts[0];
        return parts.Length < 2 ? kind : parts[0] == "return" ? kind : $"{kind} {parts[1]}";
    }

    /// <summary>A short name of the codes of the decision engine. The whole code stays in the records.</summary>
    public static string Reason(string code, Localizer text)
    {
        foreach (string part in new[] { "GEOMETRY_MOVING_OBSTACLE_ESCAPE", "GEOMETRY_HARD_COLLISION_GUARD", "GEOMETRY_COLLISION_CANDIDATE", "PLAN_TARGET_OCCUPIED", "SOFT_RISK_GUARD", "STOPPING_DISTANCE_BRAKE", "ACTIVE_BRAKE", "TURN_ALIGN", "CAPTURE_TURN_PASS", "HOLD_POSITION", "APPROACH", "NAVIGATE", "NONE" })
            if (code.Contains(part, StringComparison.Ordinal)) return text["fleet.reason." + part];
        return code.Length > 60 ? code[..60] + "…" : code;
    }

    /// <summary>The Runtime calls every range sensor "Lidar". A vehicle whose scene lists a sonar and no lidar has a sonar there.</summary>
    public static string SensorKind(FleetSceneV1 scene, string vehicle, string kind) =>
        kind == "Lidar" && Array.Find(scene.Vehicles, v => v.Id == vehicle)?.Sensors is { } own && own.Contains("sonar") && !own.Contains("lidar") ? "Sonar" : kind;

    /// <summary>A delay or a load of exactly zero was never measured: no message has arrived, or the first sample has nothing to compare with.</summary>
    private static object Measured(double value) => value > 0 ? value : "–";

    /// <summary>The square of the map that is shown: the zones and the piers with a margin, or the whole area for a trial without zones.</summary>
    public static (double X, double Y, double HalfM) WorkArea(FleetSceneV1 s)
    {
        double all = s.AreaHalfM + 60;
        if (s.Zones.Length == 0) return (0, 0, all);
        double west = s.Zones.Min(z => z.X - z.WidthM / 2), east = s.Zones.Max(z => z.X + z.WidthM / 2), north = s.Zones.Max(z => z.Y + z.HeightM / 2);
        double south = Math.Min(s.Zones.Min(z => z.Y - z.HeightM / 2), Math.Min(s.Pad.Y, s.Dock.Y));
        return ((east + west) / 2, (north + south) / 2, Math.Min(all, Math.Max(east - west, north - south) / 2 + 45));
    }

    public static string Clock(double t) => $"{(int)t / 60:00}:{(int)t % 60:00}";
    private static string Metres(double? m) => m is { } v and >= 0 ? v.ToString("0.0", CultureInfo.InvariantCulture) + " m" : "—";

    /// <summary>Writes the columns of the shown run, one row for each frame and vehicle.</summary>
    public string ExportTelemetry(string folder)
    {
        if (History is not { T.Count: > 0 } h || Scene is null) throw new InvalidOperationException(_text["fleet.nothing"]);
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"{Scene.RunId}-telemetry.csv");
        using var w = new StreamWriter(file, append: false, new UTF8Encoding(false));
        w.WriteLine("run_id,seed,vehicle_id,time_s,x_m,y_m,z_m,speed_mps,energy_percent,power_w,estimate_error_m,cross_track_m,twin_error_m,saturation_percent,compute_ms");
        string N(double v) => double.IsNaN(v) ? "" : v.ToString("0.####", CultureInfo.InvariantCulture);
        foreach (var t in h.Tracks)
            for (int i = 0; i < h.T.Count; i++)
                w.WriteLine(string.Join(',', Scene.RunId, Scene.Seed, t.Id, N(h.T[i]), N(t.X[i]), N(t.Y[i]), N(t.Z[i]), N(t.SpeedMps[i]), N(t.EnergyPercent[i]), N(t.PowerW[i]), N(t.EstimateErrorM[i]), N(t.CrossTrackM[i]), N(t.TwinErrorM[i]), N(t.Saturation[i]), N(t.ComputeMs[i])));
        return file;
    }

    public async ValueTask DisposeAsync()
    {
        _run++;
        if (_link is { } link) await link.DisposeAsync().ConfigureAwait(false);
        CloseRecording();
    }
}

using System.Collections.ObjectModel;
using Hydronom.Studio.Client.Localization;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;

namespace Hydronom.Studio.Client.ViewModels;

public sealed record SimulationModeOption(SimulationMode Mode)
{
    public string Label => Localizer.Instance["simMode." + Mode];
    public string Note => Localizer.Instance[$"simMode.{Mode}.note"];
    public override string ToString() => Label;
}

public sealed record EvidenceRow(string Key, string Value, EvidenceStatus Status)
{
    public string Label => Localizer.Instance["evidence." + Key];
    public string Verdict => Localizer.Instance["evidence.is." + Status];
    public bool IsProven => Status == EvidenceStatus.Proven;
    public bool IsViolated => Status == EvidenceStatus.Violated;
}

public sealed class SessionRow(SimulationController session) : ObservableObject
{
    private SessionRecord _record = session.Record!;
    public SimulationController Session { get; } = session;
    public SessionRecord Record => _record;
    public string Title => $"{_record.StartedUtc.ToLocalTime():HH:mm:ss} · {_record.ProfileId}";
    public string Mode => Localizer.Instance["simMode." + _record.Mode];
    public string State => Localizer.Instance["session." + _record.State];
    public string Time => $"{Show.N(_record.SimulatedSeconds, "0.0")} s / {Show.N(_record.WallSeconds, "0.0")} s";
    public string Reason => _record.TerminalReason ?? "";
    public bool IsActive => !_record.Ended;
    public bool IsGood => _record.State == SessionState.Completed;
    public bool IsBad => _record.State is SessionState.Failed or SessionState.Disconnected;

    public void Refresh(bool force = false)
    {
        if (Session.Record is not { } next || (next == _record && !force)) return;
        _record = next;
        foreach (string n in new[] { nameof(Record), nameof(Mode), nameof(State), nameof(Time), nameof(Reason), nameof(IsActive), nameof(IsGood), nameof(IsBad) }) Raise(n);
    }
}

public sealed partial class StudioAppViewModel
{
    private readonly SimulationSessionManager _sessions;
    private SessionRow? _selectedSession;
    private string? _runtimeVersion, _hostVersion;

    public IReadOnlyList<SimulationModeOption> SimulationModes { get; } = [.. Enum.GetValues<SimulationMode>().Select(m => new SimulationModeOption(m))];
    public SimulationModeOption SimulationMode { get => SimulationModes[(int)(_project?.Mode ?? 0)]; set { if (value != null) Change(p => p with { Mode = value.Mode }); } }
    private bool IntegratedMode => _project?.Mode == Simulation.SimulationMode.HydRustIntegratedSil;
    /// <summary>hydrust-host that an integrated session would use. Null when none was found.</summary>
    public string? HydRustHost => IntegratedSilRequest.LocateHost(_runtimeDll);

    public ObservableCollection<SessionRow> Sessions { get; } = [];
    public bool HasSessions => Sessions.Count > 0;
    public SessionRow? SelectedSession { get => _selectedSession; set { if (Set(ref _selectedSession, value)) { BuildSessionDetails(); RefreshCommands(); } } }
    public ObservableCollection<ValueRow> SessionValues { get; } = [];
    public ObservableCollection<EvidenceRow> Evidence { get; } = [];
    public bool HasEvidence => Evidence.Count > 0;
    public string EvidenceVerdict => _selectedSession?.Record.Evidence is { } e ? Text["evidence.verdict." + e.Verdict] : "";

    public RelayCommand ShowSessionCommand { get; private set; } = null!;
    public RelayCommand StopSessionCommand { get; private set; } = null!;
    public RelayCommand BackgroundCommand { get; private set; } = null!;

    private RelayCommand[] CreateSessionCommands()
    {
        _sessions.Changed += (session, state) => _post(() => OnSimulationState(session, state));
        ShowSessionCommand = new(() => Guard(ShowSelectedSession), () => SelectedSession is { } s && s.Session != _controller && (s.IsActive || s.Session.RecordingDirectory != null));
        StopSessionCommand = new(() => _ = SelectedSession!.Session.StopAsync(), () => SelectedSession?.IsActive == true);
        BackgroundCommand = new(LeaveInBackground, () => _controller.IsActive);
        return [ShowSessionCommand, StopSessionCommand, BackgroundCommand];
    }

    private SessionRequest Request(bool paused)
    {
        if (IntegratedMode)
        {
            var problems = IntegratedSilRequest.Problems(_project!.ToMission());
            if (problems.Count > 0) throw new InvalidOperationException(string.Join(" ", problems.Select(p => Text[p])));
            if (HydRustHost is not { } host) throw new FileNotFoundException(Text["log.hostMissing"]);
            _hostVersion ??= SessionRecord.VersionOf(host);
        }
        _runtimeVersion ??= SessionRecord.VersionOf(_runtimeDll);
        return new(_project!.ToMission(_vehicle!.ProfilesRoot), _vehicle.CollisionRadiusM)
        {
            Mode = _project.Mode, MaxSimulatedSeconds = _project.TimeLimitSeconds, StartPaused = paused, World = _project.World, VehicleId = _vehicle.VehicleId,
            ScenarioName = _project.Name, RuntimeVersion = _runtimeVersion, RustHostVersion = IntegratedMode ? _hostVersion : null, RecordingRoot = Paths.Recordings
        };
    }

    /// <summary>The session goes on and is recorded. The mission can be edited and another session started meanwhile.</summary>
    private void LeaveInBackground()
    {
        if (!_controller.IsActive) return;
        Log(LogLevel.Info, "log.background", _controller.Record!.SessionId);
        UseController(_sessions.Create());
        ShowRun(null, false);
    }

    private void UseController(SimulationController next)
    {
        double speed = _controller.Speed;
        _controller = next;
        if (!next.IsActive) next.Speed = speed;
        Raise(nameof(Speed));
    }

    private void ShowSelectedSession()
    {
        var session = SelectedSession!.Session;
        if (!session.IsActive) { if (_controller.IsActive) LeaveInBackground(); OpenRecording(session.RecordingDirectory!); return; }
        UseController(session);
        AdoptMission(session.Run!);
        ShowRun(session.Run, false);
        Document = StudioDocument.Simulation;
    }

    private void OnSessionChanged(SimulationController session)
    {
        var row = Sessions.FirstOrDefault(r => r.Session == session);
        if (row is null)
        {
            Sessions.Insert(0, row = new SessionRow(session));
            while (Sessions.Count > SimulationSessionManager.MaxEnded + SimulationSessionManager.MaxActive) Sessions.RemoveAt(Sessions.Count - 1);
            SelectedSession = row;
            Raise(nameof(HasSessions));
        }
        row.Refresh();
        if (row == SelectedSession) BuildSessionDetails();
        RefreshCommands();
    }

    private void RefreshSessions()
    {
        bool any = false;
        foreach (var row in Sessions) if (row.IsActive) { row.Refresh(); any |= row == SelectedSession; }
        if (any && BottomIndex == SessionPanel) BuildSessionDetails();
    }

    private void BuildSessionDetails()
    {
        SessionValues.Clear();
        Evidence.Clear();
        if (_selectedSession?.Record is { } r)
        {
            void Add(string key, string? value, string unit = "") => SessionValues.Add(new ValueRow("session.field." + key, string.IsNullOrEmpty(value) ? "—" : value, value is null ? "" : unit));
            Add("state", Text["session." + r.State]);
            Add("reason", r.TerminalReason);
            Add("mode", Text["simMode." + r.Mode]);
            Add("sessionId", r.SessionId);
            Add("runId", r.RunId);
            Add("vehicleId", r.VehicleId);
            Add("profile", r.ProfileId);
            Add("scenario", r.ScenarioName.Length > 0 ? $"{r.ScenarioName} · {r.ScenarioId}" : r.ScenarioId);
            Add("seed", r.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Add("twin", r.TwinMode);
            Add("runtime", r.RuntimeVersion);
            if (r.Mode == Simulation.SimulationMode.HydRustIntegratedSil) Add("host", r.RustHostVersion);
            Add("started", r.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
            Add("simulated", Show.N(r.SimulatedSeconds), "s");
            Add("wall", Show.N(r.WallSeconds), "s");
            foreach (var (key, value, status) in r.Evidence?.Checks ?? []) Evidence.Add(new(key, value, status));
        }
        Raise(nameof(HasEvidence)); Raise(nameof(EvidenceVerdict));
    }

    private void RecoverRecordings()
    {
        foreach (string folder in SimulationRunArchive.Recover(Paths.Recordings)) Log(LogLevel.Warning, "log.recovered", folder);
    }
}

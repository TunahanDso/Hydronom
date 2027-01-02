using System.Globalization;
using Hydronom.Core.Communication;
using Hydronom.Core.Domain;
using Hydronom.Core.Fleet;
using Hydronom.Core.Fleet.Operation;
using Hydronom.Core.Vehicles;
using Hydronom.GroundStation.Coordination;

namespace Hydronom.GroundStation.Operations;

public sealed record SurveyArea(string Id, double X, double Y, double WidthM, double HeightM);

/// <summary>What the station knows before the operation. The depths come from a chart, not from the world.</summary>
public sealed record OperationPlan(string OperationId, string[] ExpectedVehicles, double NominalSeconds, double RecallSeconds, SurveyArea[] Areas, double SurveyAltitudeM,
    Vec3 SurfaceStage, Vec3 UnderwaterStage, Vec3 RecoveryPoint, Func<double, double, double> ChartGroundZ, bool Revisit = true)
{
    public required IReadOnlyDictionary<string, Vec3> Homes { get; init; }
    /// <summary>When everybody must be home. Null: eight minutes after the general recall.</summary>
    public double? EndSeconds { get; init; }
    /// <summary>
    /// A vehicle under water gets the next inspection before the present one ends, so that a lost link does not leave it idle. Off by default.
    /// The authority comes from here alone, ends by itself and is never renewed by the vehicle.
    /// </summary>
    public bool Independent { get; init; }
    public bool Advanced { get; init; }
    public bool AuthorizeNext { get; init; }
    /// <summary>How long an authority holds. The vehicle must have begun by then.</summary>
    public double AuthoritySeconds { get; init; } = 900;
    /// <summary>With a less certain position the vehicle must not begin.</summary>
    public double AuthorityMaxStdM { get; init; } = 6;
    /// <summary>The order of the inspections follows the whole way of the vehicle. Off: always the nearest one, as before P09.</summary>
    public bool PlanWholeTour { get; init; } = true;
}

/// <summary>Authorized: reserved for one vehicle, which may begin it by itself when its present task is done.
/// Reporting: the owner has gone on to its next task, and the result of this one has not arrived yet.</summary>
public enum OperationTaskState { Waiting, Ready, Offered, Active, Completed, Failed, Cancelled, Authorized, Reporting }

public sealed class OperationTask
{
    public required string Id { get; init; }
    public required string Kind { get; init; }
    public required string Domain { get; init; }
    public string[] Needs { get; init; } = [];
    public string[] DependsOn { get; init; } = [];
    public int Priority { get; init; }
    public Vec3 Target { get; set; }
    public double WidthM { get; init; }
    public double HeightM { get; init; }
    public double WorkSeconds { get; init; } = 60;
    /// <summary>Set when only one vehicle can mean this task, such as its own return.</summary>
    public string? OnlyVehicle { get; init; }
    /// <summary>True for a place to wait at: any real work takes the vehicle away from it.</summary>
    public bool Yields { get; init; }
    public string? CandidateId { get; init; }
    /// <summary>Second of the operation before which nobody is sent.</summary>
    public double NotBeforeS { get; init; }
    public long Revision { get; internal set; } = 1;
    public OperationTaskState State { get; internal set; }
    public string? Owner { get; internal set; }
    public string Reason { get; internal set; } = "";
    public int Attempts { get; internal set; }
    public int Handovers { get; internal set; }
    public double Progress { get; internal set; }
    public double CreatedS { get; internal set; }
    public double? OfferedS { get; internal set; }
    public double? StartedS { get; internal set; }
    public double? EndedS { get; internal set; }
    public IReadOnlyDictionary<string, string> Result { get; internal set; } = new Dictionary<string, string>();
    internal HydronomEnvelope? Offer;
    internal int Resends;
    internal double NextResendS;
    internal bool AuthorityHeard;
    internal double LeftS;
    /// <summary>Since when the signs of life of the owner no longer name this task. Null while they do.</summary>
    internal double? UnnamedS;
    /// <summary>The revision of the last result that was taken. Vehicles repeat a result until it is confirmed, and each counts once.</summary>
    internal long TakenRevision = -1;
    /// <summary>Until when the vehicle may begin an authorized task. Null without an authority.</summary>
    public double? AuthorityUntilS { get; internal set; }
    internal readonly Dictionary<string, double> RefusedUntil = [];
    public bool IsOpen => State is OperationTaskState.Waiting or OperationTaskState.Ready or OperationTaskState.Offered or OperationTaskState.Active or OperationTaskState.Authorized or OperationTaskState.Reporting;
}

/// <summary>A mark on the sea that the operation follows from the first sight to the last word.</summary>
public sealed class OperationCandidate
{
    public required string Id { get; init; }
    public Vec3 Position { get; internal set; }
    public double StdM { get; internal set; }
    public required string FirstSeenBy { get; init; }
    public double FirstSeenS { get; init; }
    public double Confidence { get; internal set; }
    /// <summary>Candidate, Confirmed, FalsePositive, Inspected, NothingBelow, Unresolved.</summary>
    public string Status { get; internal set; } = "Candidate";
    public string? ObjectKind { get; internal set; }
    /// <summary>The track that it follows. Another track nearby, such as a flash of light, does not move it.</summary>
    internal string? TrackId;
}

public sealed record OperationEvent(double AtS, string Kind, string Subject, string Text);

/// <summary>
/// Leads a joint operation of unlike vehicles. It knows only what messages told it. Work arises from what the vehicles observed: a mark seen from the air
/// becomes a check at the surface, and only a confirmed mark becomes an inspection under water. Each task belongs to one live vehicle at a time.
/// </summary>
public sealed class CooperativeOperation : IFleetOperation
{
    private const int MaxGapFlights = 3;
    /// <summary>Time that haze gets to pass before the same place is flown again.</summary>
    private const double SightPauseS = 180;
    private const double RadioTimeoutS = 20, AcousticTimeoutS = 90, RefusalPauseS = 45;
    private readonly GroundStationEngine _ground;
    private readonly FleetCoordinationEngine _fleet = new();
    private readonly Dictionary<string, FleetHeartbeat> _status = new(StringComparer.Ordinal);
    private readonly ExecutionWindows _windows = new();
    private readonly Dictionary<string, double> _published = new(StringComparer.Ordinal);
    private readonly OperationPlan _plan;
    private readonly ObservationStore _knowledge;
    private readonly List<OperationTask> _tasks = [];
    private readonly List<OperationCandidate> _candidates = [];
    private readonly Dictionary<string, FleetHeartbeat> _abilities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _heard = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _sessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _lost = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _backS = new(StringComparer.Ordinal);
    private readonly HashSet<string> _homeward = new(StringComparer.Ordinal);
    private readonly List<HydronomEnvelope> _out = [];
    private readonly List<OperationEvent> _events = [];
    private readonly List<OperationEvent> _newEvents = [];
    private readonly DateTime _epoch;
    private double _now, _lastTick = double.NegativeInfinity;
    private long _commands;
    private int _places;
    private bool _planned, _recalled;

    public CooperativeOperation(OperationPlan plan, DateTime epochUtc, string groundId = "GROUND")
    {
        (_plan, _epoch) = (plan, epochUtc);
        _ground = new() { Identity = new NodeIdentity { NodeId = groundId, DisplayName = "Hydronom Ground Station", NodeType = "GroundStation", Role = "Coordinator", IsSimulation = true } };
        _knowledge = new(groundId);
    }

    public string Phase { get; private set; } = "Initialization";
    public bool Finished { get; private set; }
    public string Outcome { get; private set; } = "Running";
    public IReadOnlyList<OperationTask> Tasks => _tasks;
    public IReadOnlyList<OperationCandidate> Candidates => _candidates;
    public IReadOnlyList<OperationEvent> Events => _events;
    public IReadOnlyCollection<FleetTaskLease> Leases => _fleet.ActiveLeases;
    public ObservationStore Knowledge => _knowledge;
    public long StationDuplicates => _knowledge.DuplicateCount;
    public long StationExpired => _knowledge.ExpiredCount;
    public GroundStationEngine Ground => _ground;
    public int Reassignments { get; private set; }
    public int Refusals { get; private set; }
    // Legacy station sample count, not a measurement of concurrent Runtime execution.
    public int DuplicateOwnershipCount { get; private set; }

    private DateTimeOffset Utc => new(_epoch.AddSeconds(_now), TimeSpan.Zero);
    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private void Tell(string kind, string subject, string text)
    {
        var e = new OperationEvent(Math.Round(_now, 2), kind, subject, text);
        _events.Add(e);
        _newEvents.Add(e);
    }

    public (HydronomEnvelope[] Messages, OperationEvent[] Events) Drain()
    {
        var r = (_out.ToArray(), _newEvents.ToArray());
        _out.Clear();
        _newEvents.Clear();
        return r;
    }

    // ---- Messages from the fleet ----

    public void Receive(HydronomEnvelope envelope, double now)
    {
        _now = now;
        if (!_seen.Add(envelope.MessageId)) return;
        switch (envelope.Payload)
        {
            case FleetHeartbeat h: Hear(envelope with { Payload = h }, h); break;
            case FleetCommandResult r when !_plan.Advanced || envelope.SourceNodeId == r.SourceNodeId: _ground.HandleEnvelope(envelope); Answer(r); break;
            case FleetTaskReport t when !_plan.Advanced || envelope.SourceNodeId == t.VehicleId:
                Report(t);
                if (t.Outcome is not null) // The vehicle repeats the end of a task until it knows that it arrived.
                    _out.Add(FleetWire.Envelope(_ground.Identity.NodeId, t.VehicleId, new TaskReceipt(t.TaskId, t.Revision), Utc.UtcDateTime, MessagePriority.High, $"{_plan.OperationId}-receipt-{++_commands}"));
                break;
            case SharedObservation o when !_plan.Independent: _knowledge.Add(o, now); break;
        }
    }

    private void Hear(HydronomEnvelope envelope, FleetHeartbeat h)
    {
        string id = h.Identity.NodeId;
        if (_plan.Advanced)
        {
            if (envelope.SourceNodeId != id || !_plan.ExpectedVehicles.Contains(id) ||
                !double.TryParse(h.Metadata.GetValueOrDefault("t"), NumberStyles.Float, CultureInfo.InvariantCulture, out var at) ||
                !double.IsFinite(at) || at > _now + 0.01 || _now - at > AcousticTimeoutS ||
                at <= _published.GetValueOrDefault(id, double.NegativeInfinity)) return;
        }
        // A heartbeat over the slow link leaves out what does not change. The registration keeps it.
        if (h.Capabilities.Count > 0 && h.Metadata.ContainsKey("domains")) _abilities[id] = h;
        else if (_abilities.TryGetValue(id, out var full))
        {
            var meta = new Dictionary<string, string>(full.Metadata);
            foreach (var (k, v) in h.Metadata) meta[k] = v;
            h = h with { Capabilities = full.Capabilities, Metadata = meta };
        }
        else return; // Abilities are not known yet. Without them it cannot get a task.
        double sent = Value(h, "t");
        if (_ground.FleetRegistry.TryGet(id, out var before) && before is not null && Meta(before, "t") > sent) return; // Overtaken by a newer one.
        _published[id] = sent;
        _status[id] = h;
        if (_plan.Advanced)
        {
            if (h.Health is "Critical" or "Fault")
            {
                if (_faults.Add(id))
                    Tell("recovery-support", id, $"RecoverySupport {h.Health} {h.ActiveMissionId} physical recovery unavailable");
            }
            else if (h.Health == "OK") _faults.Remove(id);
        }
        _ground.HandleEnvelope(envelope with { Payload = h });
        bool fresh = !_heard.ContainsKey(id), back = false;
        _heard[id] = _now;
        if (fresh) { _sessions[id] = 1; Tell("registered", id, $"{h.Identity.DisplayName} joins with {string.Join(", ", h.Capabilities.Select(c => c.Name))}, {N(h.BatteryPercent ?? 0)} %"); }
        else if (_lost.Remove(id)) { _sessions[id]++; Tell("reconnected", id, $"{h.Identity.DisplayName} is heard again"); back = true; }
        var domains = (h.Metadata.GetValueOrDefault("domains") ?? "").Split(',');
        _fleet.RegisterOrUpdateVehicle(new(id, h.Identity.HardwareProfile, VehiclePlatformKind.Unknown, domains.Contains("underwater"), domains.Contains("surface_water"), domains.Contains("ground"),
            domains.Contains("air"), false, h.BatteryPercent ?? 0, 4000, new(Value(h, "x"), Value(h, "y"), Value(h, "z")), _sessions[id], _now, h.Health is "Critical" or "Fault"));
        if (h.Metadata.ContainsKey("backS")) _backS[id] = Value(h, "backS");
        if (h.MissionState == "ENERGY_RETURN") _homeward.Add(id); else _homeward.Remove(id);
        // The sign of life can come before the first report of a task that the vehicle began by itself.
        if (_tasks.Find(t => t.State == OperationTaskState.Authorized && t.Owner == id && t.Id == h.ActiveMissionId && t.Revision == (long)Value(h, "rev")) is { } begun) Begun(begun);
        // A task that the owner no longer names is over, only its result is missing.
        foreach (var t in _tasks.Where(t => t.State == OperationTaskState.Active && t.Owner == id))
        {
            t.UnnamedS = t.Id == h.ActiveMissionId ? null : t.UnnamedS ?? _now;
            if (!(_now - t.UnnamedS > UnnamedLimitS)) continue;
            (t.State, t.LeftS, t.UnnamedS) = (OperationTaskState.Reporting, _now, null);
            _fleet.Release(t.Id);
        }
        if (back) Reconcile(id, h); // Only a registered vehicle can keep its task.
    }

    private static double Value(FleetHeartbeat h, string key) => double.TryParse(h.Metadata.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
    private static double Meta(VehicleNodeStatus s, string key) => double.TryParse(s.Metadata.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    /// <summary>A vehicle that comes back may still work on something that belongs to another by now. The newer owner stays.</summary>
    private void Reconcile(string id, FleetHeartbeat h)
    {
        if (string.IsNullOrEmpty(h.ActiveMissionId) || h.ActiveMissionId.StartsWith("local:", StringComparison.Ordinal)) return;
        long revision = (long)Value(h, "rev");
        var task = _tasks.Find(t => t.Id == h.ActiveMissionId);
        if (task is { State: OperationTaskState.Offered or OperationTaskState.Active or OperationTaskState.Reporting } && task.Owner == id && task.Revision == revision) return;
        if (task is { State: OperationTaskState.Authorized } && task.Owner == id && task.Revision == revision) { Begun(task); return; }
        if (!_plan.Advanced && task is { State: OperationTaskState.Ready } && task.Revision == revision + 1 && Can(id, task) &&
            _fleet.AssignTaskByCapability(new(task.Id, task.Domain, task.Target, 0, task.Revision), _now, 60, v => v.VehicleId == id).Assigned)
        {
            // Nobody else has begun, and the vehicle went on with it. It keeps the task.
            (task.State, task.Owner, task.Revision) = (OperationTaskState.Active, id, revision);
            Tell("resumed", task.Id, $"{Name(id)} never stopped working on {task.Id} and keeps it");
            return;
        }
        Tell("stale-task", id, $"{h.ActiveMissionId} r{revision} is no longer valid");
        Cancel(id, h.ActiveMissionId, _plan.Advanced ? revision : Math.Max(revision, task?.Revision ?? revision));
    }

    private void Cancel(string vehicle, string task, long revision)
    {
        var command = new FleetCommand
        {
            CommandId = $"{_plan.OperationId}-{++_commands}", SourceNodeId = _ground.Identity.NodeId, TargetNodeId = vehicle, CommandType = "CancelMission", AuthorityLevel = "MissionCommand",
            Priority = MessagePriority.High, TimestampUtc = Utc, TimeToLive = TimeSpan.FromSeconds(120),
            Args = new Dictionary<string, string> { ["missionId"] = task, ["meta.revision"] = revision.ToString(CultureInfo.InvariantCulture) }
        };
        if (_ground.CreateTrackedCommandEnvelope(command, Utc) is { } e) _out.Add(e with { MessageId = command.CommandId, TimestampUtc = Utc });
    }

    private void Answer(FleetCommandResult r)
    {
        var task = _tasks.Find(t => t.Offer?.Payload is FleetCommand c && c.CommandId == r.CommandId);
        if (task is not { State: OperationTaskState.Offered or OperationTaskState.Authorized }) return;
        if (_plan.Advanced && task.Owner != r.SourceNodeId) return;
        if (r.Success && task.State == OperationTaskState.Authorized)
        {
            if (!task.AuthorityHeard) Tell("authorized", task.Id, $"{Name(r.SourceNodeId)} may begin {task.Id} by itself until {task.AuthorityUntilS:F0} s");
            task.AuthorityHeard = true;
            return;
        }
        if (r.Success)
        {
            (task.State, task.StartedS) = (OperationTaskState.Active, _now);
            Tell("accepted", task.Id, $"{Name(r.SourceNodeId)} takes {task.Id}");
            return;
        }
        if (_plan.Advanced) _windows.Closed(task.Id, task.Revision, _now);
        Refusals++;
        // It is only somewhere else in its work than the station thought. That is over when its next result is here.
        task.RefusedUntil[r.SourceNodeId] = _now + (r.FailureReason == "NOT_AT_THAT_TASK" ? 10 : RefusalPauseS * Math.Min(8, ++task.Attempts));
        Tell("refused", task.Id, $"{Name(r.SourceNodeId)} refuses {task.Id}: {r.FailureReason}");
        Free(task, r.FailureReason);
        // What the vehicle can never do is not asked again.
        if (r.FailureReason.StartsWith("TOO_DEEP", StringComparison.Ordinal) || r.FailureReason == "LOCAL_ENERGY_RETURN" || r.FailureReason.StartsWith("ENERGY", StringComparison.Ordinal) || r.FailureReason is "OPERATING_TIME" or "NOT_HOME_IN_TIME" || r.FailureReason.StartsWith("OUTSIDE", StringComparison.Ordinal))
            task.RefusedUntil[r.SourceNodeId] = double.PositiveInfinity;
    }

    /// <summary>
    /// Too little energy is said from one place, with what was uncertain there. After other work the vehicle is elsewhere and knows what that work took, so it may be asked
    /// once more for each finished task. It judges by its own reserve as before.
    /// </summary>
    private void AskAgain(string vehicle)
    {
        foreach (var t in _tasks.Where(t => t.State == OperationTaskState.Ready && t.Reason?.StartsWith("ENERGY_", StringComparison.Ordinal) == true && double.IsPositiveInfinity(t.RefusedUntil.GetValueOrDefault(vehicle))))
            t.RefusedUntil[vehicle] = _now;
    }

    private string Name(string id) => _abilities.TryGetValue(id, out var h) ? h.Identity.DisplayName : id;

    private readonly Dictionary<string, (string Vehicle, string Reason)> _supportNeeded = new();
    private readonly HashSet<string> _faults = [];

    private void Free(OperationTask t, string reason)
    {
        if (_plan.Advanced && t.Owner is { } owner && !t.Yields && t.Kind is not ("return" or "recover") &&
            (reason.StartsWith("ENERGY", StringComparison.Ordinal) || reason == "LOCAL_ENERGY_RETURN" || reason == "OWNER_LOST"))
        {
            string kind = reason == "OWNER_LOST" ? "TaskHandover" : "EnergyAwareRelief";
            _supportNeeded[t.Id] = (owner, kind);
            Tell("support-needed", t.Id, $"{kind} {owner} r{t.Revision} {reason}");
        }
        _fleet.Release(t.Id);
        (t.State, t.Owner, t.Offer, t.Reason, t.AuthorityUntilS, t.AuthorityHeard) = (OperationTaskState.Ready, null, null, reason, null, false);
        t.Revision++;
    }

    private void Report(FleetTaskReport r)
    {
        var task = _tasks.Find(t => t.Id == r.TaskId);
        if (task is null || (r.Outcome is not null && r.Revision <= task.TakenRevision)) return;
        if (task.Owner != r.VehicleId || task.Revision != r.Revision)
        {
            // The result of a task that went to another vehicle does not count twice, but a finished one is worth taking while nobody else has begun.
            if (!_plan.Advanced && r.Outcome == "Completed" && task.State == OperationTaskState.Ready && r.Revision == task.Revision - 1) (task.Owner, task.Revision) = (r.VehicleId, r.Revision);
            else return;
        }
        if (task.State == OperationTaskState.Offered) (task.State, task.StartedS) = (OperationTaskState.Active, _now); // The answer was lost, the work shows it.
        if (task.State == OperationTaskState.Authorized && (r.Outcome is null or "Completed")) Begun(task); // A refusal at the start is no begin.
        // It looks at a reserved task when the one before is over. How that ended is still on its way, also when it does not begin this one.
        if (task.State == OperationTaskState.Authorized && r.Outcome == "Failed") Leave(task);
        if (task.State == OperationTaskState.Reporting && r.Outcome is null) return; // Overtaken by what came after it.
        task.Progress = r.Progress01;
        if (r.Outcome is null || !task.IsOpen) return;
        if (_plan.Advanced && r.Outcome is "Completed" or "Cancelled" or "Failed") _windows.Closed(task.Id, r.Revision, _now);
        task.TakenRevision = r.Revision;
        (task.EndedS, task.Reason, task.Result) = (_now, r.Reason, r.Result ?? new Dictionary<string, string>());
        _fleet.Release(task.Id);
        if (r.Outcome == "Completed")
        {
            if (_supportNeeded.Remove(task.Id, out var need) && need.Vehicle != r.VehicleId)
                Tell("support-completed", task.Id, $"{need.Reason} {need.Vehicle} -> {r.VehicleId} r{r.Revision}");
            task.State = OperationTaskState.Completed;
            if (!_plan.Independent && task.Kind == "survey") Surveyed(task, r.VehicleId);
            else if (!_plan.Independent && task.Kind is "inspect" or "verify") AskAgain(r.VehicleId);
            Tell("completed", task.Id, $"{Name(r.VehicleId)} completed {task.Id}: {r.Reason}");
            if (_plan.Independent) RecordIndependent(task, r.VehicleId);
            else Conclude(task);
        }
        else if (r.Outcome == "Cancelled") { if (task.State != OperationTaskState.Cancelled) Free(task, r.Reason); }
        else
        {
            Tell("failed", task.Id, $"{Name(r.VehicleId)} could not finish {task.Id}: {r.Reason}");
            if (++task.Attempts >= 4 || task.Yields) task.State = OperationTaskState.Failed;
            else { Free(task, r.Reason); Reassignments++; task.EndedS = null; }
        }
    }

    // ---- What a result means for the rest of the operation ----

    /// <summary>Share of an area that must have been in view. The rest is the edge of the area, where a leg turns.</summary>
    public const double MinCoverage = 0.95;
    private readonly Dictionary<string, double?> _coverage = new(StringComparer.Ordinal);
    private readonly List<(string Vehicle, Vec3 Position, double StdM, double Odds, int Looks, int Hits)> _reported = [];

    private static string AreaOf(string survey) => survey["survey:".Length..].Split('#', '/')[0];

    /// <summary>All legs flown does not mean that the area was seen. What the aircraft missed is flown once more, and the marks it knows replace the sights that got lost on the way.</summary>
    private void Surveyed(OperationTask t, string vehicle)
    {
        static double[]? Numbers(string? text) => text?.Split(',').Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN).ToArray();
        string[] hits = (t.Result.GetValueOrDefault("hits") ?? "").Split(';'), marks = (t.Result.GetValueOrDefault("marks") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < marks.Length; i++)
            if (Numbers(marks[i]) is { Length: 5 } m && m.All(double.IsFinite))
                _reported.Add((vehicle, new(m[0], m[1], 0), Math.Max(0.1, m[2]), m[3], (int)m[4], hits.Length == marks.Length && int.TryParse(hits[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0));
        string area = AreaOf(t.Id);
        double? seen = double.TryParse(t.Result.GetValueOrDefault("coverage"), NumberStyles.Float, CultureInfo.InvariantCulture, out double c) ? c : null;
        bool whole = seen >= MinCoverage;
        // The part that was missing has been seen now, or a whole pass was: either way nothing of the area is open.
        _coverage[area] = whole ? 1 : t.Id.Contains('/') ? _coverage.GetValueOrDefault(area) : seen;
        if (whole || _recalled) return;
        Tell("coverage", t.Id, seen is { } share ? $"{area}: only {share * 100:F0} % was in view" : $"{area}: the report does not say what was in view");
        // Poor sight passes. The same part is flown again later, a few times at most.
        int flown = _tasks.Count(o => o.Id.StartsWith(t.Id.Split('/')[0] + "/gap", StringComparison.Ordinal));
        bool sight = t.Result.GetValueOrDefault("limitedBy") == "sight" && flown < MaxGapFlights;
        if ((t.Id.Contains('/') && !sight) || Numbers(t.Result.GetValueOrDefault("gap")) is not { Length: 4 } g || !g.All(double.IsFinite)) return;
        Add(new() { Id = $"{t.Id.Split('/')[0]}/gap{(flown == 0 ? "" : (flown + 1).ToString(CultureInfo.InvariantCulture))}", NotBeforeS = t.Id.Contains('/') ? _now + SightPauseS : 0, Kind = "survey", Domain = "air", Needs = ["aerial-survey"], Priority = 8, Target = new(g[0], g[1], _plan.SurveyAltitudeM), WidthM = Math.Max(30, g[2]), HeightM = Math.Max(30, g[3]), WorkSeconds = 60 });
    }

    /// <summary>What keeps the operation from calling itself complete, in its own knowledge. Empty: nothing that it knows of.</summary>
    private List<string> StillOpen()
    {
        var open = new List<string>();
        if (_candidates.Count == 0) open.Add("no mark was found");
        open.AddRange(_candidates.Where(c => c.Status is not ("FalsePositive" or "Inspected" or "NothingBelow")).Select(c => $"{c.Id} is {c.Status}"));
        foreach (var t in _tasks.Where(t => t.Kind == "survey" && t.State != OperationTaskState.Completed && !t.Id.Contains('/'))) open.Add($"{t.Id} was not flown");
        if (_plan.Revisit && !_tasks.Exists(t => t.Id.EndsWith("#2", StringComparison.Ordinal))) open.Add("no second look at the areas");
        foreach (var a in _plan.Areas)
            if (!_coverage.TryGetValue(a.Id, out var c)) { }
            else if (c is null) open.Add($"what was seen of area {a.Id} is unknown");
            else if (c < MinCoverage) open.Add($"{(1 - c) * 100:F0} % of area {a.Id} was never in view");
        return open;
    }

    private void Conclude(OperationTask t)
    {
        if (t.CandidateId is not { } cid || _candidates.Find(c => c.Id == cid) is not { } candidate) return;
        string verdict = t.Result.GetValueOrDefault("verdict") ?? "inconclusive";
        if (double.TryParse(t.Result.GetValueOrDefault("atPlaceS"), NumberStyles.Float, CultureInfo.InvariantCulture, out double took) && took > 0)
        {
            if (!_workSeen.TryGetValue(t.Kind, out var seen)) _workSeen[t.Kind] = seen = [];
            seen.Add(took);
        }
        if ((verdict == "confirmed" || (verdict == "refuted" && t.Kind == "verify")) && double.TryParse(t.Result.GetValueOrDefault("x"), NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
            double.TryParse(t.Result.GetValueOrDefault("y"), NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
        {
            // A vehicle under water knows its own place less well. Its answer about the object counts, its position only when it is the better one.
            if (double.TryParse(t.Result.GetValueOrDefault("std"), NumberStyles.Float, CultureInfo.InvariantCulture, out double std) && (t.Kind == "verify" || std < candidate.StdM))
                (candidate.Position, candidate.StdM) = (new(x, y, 0), std);
        }
        // An object without a kind is half an answer: something is there, but nobody can say what.
        if (t.Kind == "inspect" && verdict == "confirmed" && (t.Result.GetValueOrDefault("kind") ?? "") is "" or "unclear") verdict = "inconclusive";
        if (verdict == "inconclusive" && t.Attempts < 2)
        {
            t.Attempts++;
            Free(t, "INCONCLUSIVE");
            t.EndedS = null;
            Tell("repeat", t.Id, $"{t.Id} gave no clear answer and is repeated");
            return;
        }
        if (t.Kind == "verify")
        {
            candidate.Status = verdict switch { "confirmed" => "Confirmed", "refuted" => "FalsePositive", _ => "Unresolved" };
            Tell(candidate.Status == "FalsePositive" ? "false-positive" : "verdict", candidate.Id, $"{candidate.Id}: {candidate.Status}");
            if (verdict != "confirmed") return;
            double ground = _plan.ChartGroundZ(candidate.Position.X, candidate.Position.Y);
            Add(new()
            {
                Id = "inspect:" + candidate.Id, Kind = "inspect", Domain = "underwater", Needs = ["underwater-inspection"], DependsOn = [t.Id], Priority = 5, WorkSeconds = 240,
                Target = new(candidate.Position.X, candidate.Position.Y, Math.Round(ground + 2.4, 1)), CandidateId = candidate.Id
            });
        }
        else if (t.Kind == "inspect")
        {
            candidate.Status = verdict switch { "confirmed" => "Inspected", "refuted" => "NothingBelow", _ => "Unresolved" };
            candidate.ObjectKind = t.Result.GetValueOrDefault("kind");
            Tell("inspection", candidate.Id, $"{candidate.Id}: {candidate.Status}{(candidate.ObjectKind is { } k ? ", " + k : "")}");
        }
    }

    private OperationTask Add(OperationTask t)
    {
        t.CreatedS = _now;
        t.State = OperationTaskState.Waiting;
        _tasks.Add(t);
        Tell("task", t.Id, $"new task {t.Id} for {t.Domain}{(t.DependsOn.Length > 0 ? " after " + string.Join(", ", t.DependsOn) : "")}");
        return t;
    }

    // ---- Once a second ----

    public void Tick(double now)
    {
        _now = now;
        if (now - _lastTick < 1 - 1e-6 || Finished) return;
        _lastTick = now;
        if (!_planned)
        {
            // Everybody first. After a minute the operation begins with those who are there.
            if (_plan.ExpectedVehicles.Any(v => !_heard.ContainsKey(v)) && now < 60) return;
            _planned = true;
            if (_plan.Independent) PlanIndependent();
            else foreach (var a in _plan.Areas)
                Add(new() { Id = "survey:" + a.Id, Kind = "survey", Domain = "air", Needs = ["aerial-survey"], Priority = 8, Target = new(a.X, a.Y, _plan.SurveyAltitudeM), WidthM = a.WidthM, HeightM = a.HeightM, WorkSeconds = 180 });
        }
        WatchSessions();
        if (!_recalled && (now > _plan.RecallSeconds || !_plan.Independent && _abilities.Keys.Any(v => MustLeave(v) && !_tasks.Exists(t => t.OnlyVehicle == v && t.Kind is "return" or "recover" && t.OnlyVehicle == v)))) Recall("TIME_LIMIT");
        if (!_recalled && !_plan.Independent) { FollowMarks(); Revisit(); }
        foreach (var t in _tasks.Where(t => t.State == OperationTaskState.Waiting))
        {
            var before = t.DependsOn.Select(d => _tasks.Find(x => x.Id == d)).ToArray();
            if (now < t.NotBeforeS) continue;
            if (before.All(b => b is { State: OperationTaskState.Completed })) t.State = OperationTaskState.Ready;
            else if (before.Any(b => b is null or { State: OperationTaskState.Failed or OperationTaskState.Cancelled })) { t.State = OperationTaskState.Failed; t.Reason = "DEPENDENCY"; }
        }
        Resend();
        Assign();
        if (_plan.AuthorizeNext && !_recalled) AuthorizeNext();
        if (!_plan.Independent) Position();
        SendHome();
        UpdatePhase();
        // One task, one owner. This is counted, not assumed.
        if (_tasks.Where(t => t.State is OperationTaskState.Offered or OperationTaskState.Active).GroupBy(t => t.Owner).Any(g => g.Count() > 1)) DuplicateOwnershipCount++;
    }

    /// <summary>A vehicle repeats a result every 30 s until it is confirmed. After this time the way must be closed for good.</summary>
    private const double ResultTimeoutS = 300, UnnamedLimitS = 45;

    private bool Submerged(string id) => _ground.FleetRegistry.TryGet(id, out var s) && s is not null && Meta(s, "z") < -0.4;

    private void WatchSessions()
    {
        foreach (var (id, at) in _heard.ToArray())
        {
            if (_lost.Contains(id) || _now - at <= (Submerged(id) ? AcousticTimeoutS : RadioTimeoutS)) continue;
            _lost.Add(id);
            if (_ground.FleetRegistry.TryGet(id, out var s) && s is not null) _ground.FleetRegistry.Upsert(s with { IsOnline = false });
            Tell("lost", id, $"no sign of {Name(id)} for {_now - at:F0} s");
        }
        _fleet.ExpireDeadSessions(_now, v => Submerged(v.VehicleId) ? AcousticTimeoutS : RadioTimeoutS);
        var live = _fleet.ActiveLeases.Select(l => l.TaskId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A reservation outlives the silence of its owner, for that is its purpose. When its time is over nobody can begin it any more, and only then it is free.
        foreach (var t in _tasks.Where(t => t.State == OperationTaskState.Authorized && _now > t.AuthorityUntilS + AcousticTimeoutS).ToArray())
        {
            Tell("authority-ended", t.Id, $"the authority of {Name(t.Owner!)} for {t.Id} ran out without a sign that it began");
            Cancel(t.Owner!, t.Id, t.Revision);
            Free(t, "AUTHORITY_EXPIRED");
        }
        foreach (var t in _tasks.Where(t => t.State == OperationTaskState.Reporting && _now - t.LeftS > ResultTimeoutS).ToArray())
        {
            Tell("result-missing", t.Id, $"the result of {t.Id} did not arrive from {Name(t.Owner!)}");
            Free(t, "RESULT_MISSING"); // A late one is still taken as long as nobody else has begun.
        }
        foreach (var t in _tasks.Where(t => t.State is OperationTaskState.Offered or OperationTaskState.Active && !live.Contains(t.Id)).ToArray())
        {
            string owner = t.Owner!;
            // The vehicle finishes its own way home without us.
            if (t.Kind is "return" or "recover") { _heard[owner] = Math.Max(_heard[owner], _now - 1); }
            Free(t, "OWNER_LOST");
            t.Handovers++;
            Reassignments++;
            Tell("handover", t.Id, $"{t.Id} is free again: {Name(owner)} is lost");
        }
    }

    // Only the public survey grid and the initial capability announcements are inputs.
    // Fixed cyclic allocation. No cross-vehicle replanning, mark forwarding or target truth.
    // Results go to the evaluator only. They never generate orders in this mode.
    private void RecordIndependent(OperationTask task, string vehicle)
    {
        if (task.Kind is not ("verify" or "inspect")) return;
        var verdict = task.Result.GetValueOrDefault("verdict");
        if (verdict is not ("confirmed" or "refuted")) return;
        bool Number(string key, out double value) =>
            double.TryParse(task.Result.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
        if (!Number("x", out var x) || !Number("y", out var y) || !Number("std", out var sigma) || sigma < 0) return;
        string? kind = task.Result.GetValueOrDefault("kind");
        string status = task.Kind == "verify" ? (verdict == "confirmed" ? "Confirmed" : "FalsePositive")
            : verdict == "refuted" ? "NothingBelow" : string.IsNullOrWhiteSpace(kind) || kind == "unclear" ? "Unresolved" : "Inspected";
        _candidates.Add(new() { Id = "solo-" + task.Id, FirstSeenBy = vehicle, FirstSeenS = _now,
            Position = new(x, y, 0), StdM = sigma, Status = status, ObjectKind = kind });
    }

    private void PlanIndependent()
    {
        void Grid(string kind, string domain, string need, double seconds)
        {
            var ids = _abilities.Where(p => p.Value.Capabilities.Any(c => c.Name == need && c.IsEnabled))
                .Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
            if (ids.Length == 0) { Tell("unavailable", domain, need); return; }
            int index = 0;
            foreach (var area in _plan.Areas)
            {
                double z = kind == "survey" ? _plan.SurveyAltitudeM :
                    kind == "inspect" ? _plan.ChartGroundZ(area.X, area.Y) + 2.4 : 0;
                Add(new() { Id = $"{kind}:{area.Id}", Kind = kind, Domain = domain, Needs = [need],
                    OnlyVehicle = ids[index % ids.Length], Priority = 10 + _plan.Areas.Length - index,
                    Target = new(area.X, area.Y, z), WidthM = area.WidthM, HeightM = area.HeightM,
                    WorkSeconds = seconds });
                index++;
            }
        }
        Grid("survey", "air", "aerial-survey", 180);
        Grid("verify", "surface_water", "surface-verification", 90);
        Grid("inspect", "underwater", "underwater-inspection", 240);
    }

    private void FollowMarks()
    {
        foreach (var track in _knowledge.Tracks)
        {
            double aerial = track.LogOddsOf("aerial-camera"), surface = track.LogOddsOf("surface-camera");
            int looks = track.CountOf("aerial-camera");
            // Glint flashes once. What is there in one look after the other deserves a closer look, also when nobody can tell from up there what it is.
            // A mark that lasts but cannot be judged from the air is a question for the boat. Dropping it would call an area empty in which something was seen.
            bool seen = (looks >= 2 && aerial + 0.4 * (looks - 1) >= 0.6) || track.IsLasting("aerial-camera") || (surface >= 2 && track.CountOf("surface-camera") >= 2);
            if (_candidates.Find(c => Flat(c.Position - track.Position) < 16) is { } known)
            {
                known.Confidence = track.Confidence;
                if (known.Status == "Candidate" && known.TrackId == track.Id) (known.Position, known.StdM) = (track.Position with { Z = 0 }, track.PositionStdM);
                continue;
            }
            if (!seen) continue;
            Open(new() { Id = $"M{_candidates.Count + 1}", Position = track.Position with { Z = 0 }, StdM = track.PositionStdM, FirstSeenBy = string.Join('+', track.Sources), FirstSeenS = _now, Confidence = track.Confidence, TrackId = track.Id },
                $"{string.Join(", ", track.Sources.Select(Name))} found a mark");
        }
        // Marks that a vehicle holds although its messages about them were lost. The same rule decides whether they deserve a closer look.
        foreach (var m in _reported)
            if (m.Looks >= 2 && (m.Odds + 0.4 * (m.Looks - 1) >= 0.6 || m.Hits >= 4) && !_candidates.Exists(c => Flat(c.Position - m.Position) < 16))
                Open(new() { Id = $"M{_candidates.Count + 1}", Position = m.Position, StdM = m.StdM, FirstSeenBy = m.Vehicle, FirstSeenS = _now, Confidence = 1 / (1 + Math.Exp(-m.Odds)) }, $"the survey report of {Name(m.Vehicle)} names a mark");
        _reported.Clear();
        // A better position is worth more than the first one, until somebody is on the way.
        foreach (var t in _tasks.Where(t => t.Kind == "verify" && t.State is OperationTaskState.Waiting or OperationTaskState.Ready))
            if (_candidates.Find(c => c.Id == t.CandidateId) is { } c) t.Target = c.Position;

        void Open(OperationCandidate c, string how)
        {
            _candidates.Add(c);
            Tell("candidate", c.Id, $"{how} at ({c.Position.X:F0}, {c.Position.Y:F0})");
            // Nothing floats or lies under water where the chart shows dry land. No vessel is sent there.
            if (_plan.ChartGroundZ(c.Position.X, c.Position.Y) >= 0)
            {
                c.Status = "FalsePositive";
                Tell("false-positive", c.Id, $"{c.Id} lies ashore on the chart: no sea object");
                return;
            }
            Add(new() { Id = "verify:" + c.Id, Kind = "verify", Domain = "surface_water", Needs = ["surface-verification"], Priority = 6, Target = c.Position, WorkSeconds = 90, CandidateId = c.Id });
        }
    }

    /// <summary>A second look finds marks for a boat to check. When every boat is on its way home for good, nobody could, and the others need not wait for it.</summary>
    private bool RevisitDue => _plan.Revisit && !_tasks.Exists(t => t.Id.EndsWith("#2", StringComparison.Ordinal)) &&
        _abilities.Any(a => !_homeward.Contains(a.Key) && a.Value.Capabilities.Any(c => c.Name == "surface-verification"));

    /// <summary>The sea changes. When the first pass is worked off for the greater part, the areas are looked at once more.</summary>
    private void Revisit()
    {
        if (!RevisitDue) return;
        var surveys = _tasks.Where(t => t.Kind == "survey").ToArray();
        var checks = _tasks.Where(t => t.Kind == "verify").ToArray();
        if (surveys.Any(s => s.IsOpen) || checks.Length == 0 || checks.Count(t => t.State == OperationTaskState.Completed) * 3 < checks.Length * 2) return;
        foreach (var a in _plan.Areas)
            Add(new() { Id = $"survey:{a.Id}#2", Kind = "survey", Domain = "air", Needs = ["aerial-survey"], Priority = 7, Target = new(a.X, a.Y, _plan.SurveyAltitudeM), WidthM = a.WidthM, HeightM = a.HeightM, WorkSeconds = 180 });
    }

    private void Resend()
    {
        foreach (var t in _tasks.Where(t => (t.State == OperationTaskState.Offered || t is { State: OperationTaskState.Authorized, AuthorityHeard: false }) && _now >= t.NextResendS).ToArray())
        {
            // A reservation is not taken back for want of an answer: the vehicle may have it and begin. It ends with its time.
            if (++t.Resends > 5 && t.State == OperationTaskState.Offered)
            {
                Tell("no-answer", t.Id, $"{Name(t.Owner!)} does not answer the order {t.Id}");
                Cancel(t.Owner!, t.Id, t.Revision);
                t.RefusedUntil[t.Owner!] = _now + RefusalPauseS;
                Free(t, "NO_ANSWER");
                Reassignments++;
                continue;
            }
            t.NextResendS = _now + (t.Resends > 5 ? 60 : Submerged(t.Owner!) ? 25 : 6);
            // Same command, new frame: the vehicle knows the order by its id and only repeats the answer.
            _out.Add(t.Offer! with { MessageId = $"{((FleetCommand)t.Offer!.Payload!).CommandId}/{t.Resends}", TimestampUtc = Utc });
        }
    }

    private void Leave(OperationTask next)
    {
        foreach (var before in _tasks.Where(b => b != next && b.Owner == next.Owner && b.State is OperationTaskState.Active))
        {
            (before.State, before.LeftS) = (OperationTaskState.Reporting, _now);
            _fleet.Release(before.Id);
        }
    }

    /// <summary>The vehicle says that it has begun what it was authorized to do. From here on it is a task like any other.</summary>
    private void Begun(OperationTask t)
    {
        Leave(t);
        _fleet.AssignTaskByCapability(new(t.Id, t.Domain, t.Target, 0, t.Revision), _now, AcousticTimeoutS, v => v.VehicleId == t.Owner);
        (t.State, t.StartedS) = (OperationTaskState.Active, _now);
        Tell("began-by-itself", t.Id, $"{Name(t.Owner!)} began {t.Id} under its authority");
    }

    private void AuthorizeNext()
    {
        foreach (var current in _tasks.Where(t => t is { Kind: "inspect", State: OperationTaskState.Active, Owner: not null } && Submerged(t.Owner)).ToArray())
        {
            string vehicle = current.Owner!;
            if (_lost.Contains(vehicle) || _tasks.Exists(t => t.State == OperationTaskState.Authorized && t.Owner == vehicle)) continue;
            var next = _tasks.Where(t => t is { Kind: "inspect", State: OperationTaskState.Ready } && Can(vehicle, t) && t.RefusedUntil.GetValueOrDefault(vehicle) <= _now &&
                !_fleet.RegisteredVehicles.Any(v => v.VehicleId != vehicle && Can(v.VehicleId, t) && !Busy(v.VehicleId, t))).ToArray() is { Length: > 0 } free
                ? free.FirstOrDefault(t => t.Id == FirstOfTour(vehicle, free, current.Target, _now + current.WorkSeconds)) ?? free.MinBy(t => Flat(t.Target - current.Target)) : null;
            if (next is null) continue;
            var command = new FleetCommand
            {
                CommandId = $"{_plan.OperationId}-{++_commands}", SourceNodeId = _ground.Identity.NodeId, TargetNodeId = vehicle, CommandType = "AuthorizeNext", AuthorityLevel = "MissionCommand",
                Priority = MessagePriority.High, TimestampUtc = Utc, TimeToLive = TimeSpan.FromSeconds(240),
                Args = new Dictionary<string, string>
                {
                    ["missionId"] = next.Id, ["missionType"] = next.Kind, ["targetX"] = N(next.Target.X), ["targetY"] = N(next.Target.Y), ["meta.std"] = N(_candidates.Find(c => c.Id == next.CandidateId)?.StdM ?? 1.5), ["meta.z"] = N(next.Target.Z), ["meta.domain"] = next.Domain,
                    ["meta.needs"] = string.Join(',', next.Needs), ["meta.revision"] = next.Revision.ToString(CultureInfo.InvariantCulture), ["meta.workSeconds"] = N(WorkFor(next.Kind, next.WorkSeconds)), ["meta.homeByS"] = N(HomeByS),
                    ["after"] = current.Id, ["untilS"] = N(_now + _plan.AuthoritySeconds), ["maxStdM"] = N(_plan.AuthorityMaxStdM)
                }
            };
            if (_ground.CreateTrackedCommandEnvelope(command, Utc) is not { } envelope) continue;
            next.Offer = envelope with { MessageId = $"{command.CommandId}/0", TimestampUtc = Utc };
            (next.State, next.Owner, next.OfferedS, next.Resends, next.NextResendS, next.AuthorityUntilS, next.AuthorityHeard) = (OperationTaskState.Authorized, vehicle, _now, 0, _now + 25, _now + _plan.AuthoritySeconds, false);
            _out.Add(next.Offer);
            Tell("reserved", next.Id, $"{next.Id} r{next.Revision} is reserved for {Name(vehicle)} after {current.Id}");
        }
    }

    private bool Busy(string vehicle, OperationTask forTask) => _tasks.Any(t => t.Owner == vehicle && t.State == OperationTaskState.Authorized) || _tasks.Any(t => t.Owner == vehicle && t.State is OperationTaskState.Offered or OperationTaskState.Active && t.Owner == vehicle && !(t.Yields && !forTask.Yields));

    private double DistanceTo(OperationTask t)
    {
        double best = double.PositiveInfinity;
        foreach (var v in _fleet.RegisteredVehicles)
            if (Can(v.VehicleId, t) && !Busy(v.VehicleId, t)) best = Math.Min(best, Flat(v.PositionWorldM - t.Target));
        return best;
    }

    // A vehicle that turned back for its energy takes nothing but the way home, which it is on already.
    private bool Can(string vehicle, OperationTask t) =>
        (!_plan.Advanced || _published.TryGetValue(vehicle, out double stamp) && _now - stamp <= (Submerged(vehicle) ? AcousticTimeoutS : RadioTimeoutS) &&
            _abilities.TryGetValue(vehicle, out var full) && _now - Value(full, "t") <= 150) && (!_homeward.Contains(vehicle) || t.Kind is "return" or "recover") &&
        !(t.Yields && _tasks.Any(o => o.OnlyVehicle == vehicle && o.Kind is "return" or "recover")) && // Who has been sent home waits there and nowhere else.
        (t.OnlyVehicle is null || t.OnlyVehicle == vehicle) && _abilities.TryGetValue(vehicle, out var h) && t.Needs.All(n => h.Capabilities.Any(c => c.Name == n && c.IsEnabled));

    /// <summary>Chance that a mark which nobody has checked yet needs a look below. Two of three marks did in the missions of P08.</summary>
    private const double UncheckedWorth = 0.65, CheckS = 120;

    /// <summary>
    /// The inspection that begins the best way over all known places and home. Marks that the boat still has to check count as well, with the time at which their
    /// result can be there. Null when nothing is known about the vehicle, or when no order fits; the nearest one is offered then, and the vehicle itself says no.
    /// </summary>
    private string? FirstOfTour(string vehicle, IReadOnlyList<OperationTask> ready, Vec3 from, double freeS)
    {
        if (!_plan.PlanWholeTour || ready.Count == 0 || !_abilities.ContainsKey(vehicle) || !_ground.FleetRegistry.TryGet(vehicle, out var h) || h is null) return null;
        double speed = Meta(h, "cruise"), power = Meta(h, "planWatts"), left = Meta(h, "wh") - Meta(h, "reserveWh");
        if (!(speed > 0) || !(power > 0) || !double.IsFinite(left)) return null;
        var stops = ready.Select(t => new TourStop(t.Id, t.Target, UsualWork("inspect", Math.Max(150, t.WorkSeconds)), freeS, 1)).ToList();
        double readyS = _now, check = UsualCheckS();
        foreach (var t in _tasks.Where(t => t.Kind == "verify" && t.IsOpen && Possible(t)).OrderBy(t => t.State != OperationTaskState.Active).ThenBy(t => t.CreatedS))
        {
            readyS = t is { State: OperationTaskState.Active, StartedS: { } since } && readyS <= _now ? Math.Max(_now + 20, since + check) : readyS + check;
            stops.Add(new("?" + t.Id, t.Target, UsualWork("inspect", 150), Math.Max(freeS + 1, readyS), UncheckedWorth));
        }
        var home = IsUnder(vehicle) ? _plan.RecoveryPoint : _plan.Homes[vehicle];
        var state = new TourVehicle(from, freeS, speed, power, left, home, HomeByS - 90);
        var plan = TourPlanner.Plan(state, stops);
        // A mark close by whose check is nearly done may be worth a short wait. Leaving now can mean a second way out here, or none for lack of energy.
        double waited = Waits(vehicle) ? _now - _waits[vehicle] : 0;
        if (freeS <= _now && waited < MostWaitS && TourPlanner.Plan(state, stops, mustStartReady: false) is { } late && stops.Find(s => s.Id == late.Order[0]) is { } first && first.ReadyS > freeS &&
            first.ReadyS - _now < MostWaitS - waited && (plan is null || late.Worth > plan.Worth + WaitGainWorth || (late.Worth > plan.Worth - 1e-9 && late.HomeS < plan.HomeS - WaitGainS)))
        {
            if (!Waits(vehicle)) Tell("tour", vehicle, $"{Name(vehicle)} waits for {first.Id[1..]}: {string.Join(" ", late.Order)}, home at {late.HomeS:F0} s with {late.EnergyWh:F0} of {left:F0} Wh");
            if (!Waits(vehicle)) _waits[vehicle] = _now;
            _tourSaid = "";
            return null;
        }
        // One wait for each piece of work: the time that it took counts until the vehicle has worked again.
        if (Waits(vehicle)) _waits[vehicle] = -1;
        if (plan is null) return null;
        string said = string.Join(" ", plan.Order) + (plan.Skipped.Length > 0 ? $" without {string.Join(" ", plan.Skipped)}" : "");
        if (said != _tourSaid) Tell("tour", vehicle, $"{Name(vehicle)}: {said}, home at {plan.HomeS:F0} s with {plan.EnergyWh:F0} of {left:F0} Wh");
        _tourSaid = said;
        return plan.Order[0];
    }

    private string _tourSaid = "";

    /// <summary>Longest wait for the result of a check, and by how much a way with a wait has to be better: work that it adds, or time that it saves.</summary>
    private const double MostWaitS = 200, WaitGainWorth = 0.3, WaitGainS = 120;
    private readonly Dictionary<string, double> _waits = new(StringComparer.Ordinal);
    private bool Waits(string vehicle) => _waits.TryGetValue(vehicle, out double since) && since >= 0;

    /// <summary>Seconds that the work of this kind took at its place so far. The first plan has nothing but a careful guess; two results are worth more than that.</summary>
    private readonly Dictionary<string, List<double>> _workSeen = new(StringComparer.Ordinal);
    /// <summary>
    /// What a whole tour is planned with: the usual time and a tenth more. Over several places the long ones and the short ones even out. Whether a single task leaves the
    /// reserve alone is judged by the vehicle, with <see cref="WorkFor"/>.
    /// </summary>
    private double UsualWork(string kind, double guess) => _workSeen.GetValueOrDefault(kind) is { Count: >= 2 } seen ? Math.Min(guess, 1.1 * seen.Average()) : guess;
    private double WorkFor(string kind, double guess) => _workSeen.GetValueOrDefault(kind) is { Count: >= 2 } seen ? Math.Min(guess, 1.25 * seen.Max()) : guess;

    /// <summary>Seconds in which the boat answers a question, its way included.</summary>
    private double UsualCheckS()
    {
        var took = _tasks.Where(t => t is { Kind: "verify", State: OperationTaskState.Completed, StartedS: not null, EndedS: not null }).Select(t => t.EndedS!.Value - t.StartedS!.Value).Order().ToArray();
        return took.Length < 2 ? CheckS : took[took.Length / 2];
    }

    // Screen by energy, time and availability first. Rank survivors by predicted seconds.
    // This lower bound never authorizes motion: Judge still checks charted travel and return.
    private double Bid(FleetVehicleRegistration v, OperationTask t)
    {
        if (!_status.TryGetValue(v.VehicleId, out var h) || h.Health != "OK" || v.IsLocalEmergencyActive ||
            !Can(v.VehicleId, t) || Busy(v.VehicleId, t) || t.RefusedUntil.GetValueOrDefault(v.VehicleId) > _now ||
            !(h.Metadata.GetValueOrDefault("domains") ?? "").Split(',').Contains(t.Domain)) return double.PositiveInfinity;
        foreach (var key in new[] { "cruise", "watts", "wh", "backWh", "reserveWh", "std", "backS" })
            if (!double.TryParse(h.Metadata.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.IsFinite(x) || x < 0) return double.PositiveInfinity;
        double speed = Value(h, "cruise"), watts = Value(h, "watts");
        if (speed <= 0 || watts <= 0) return double.PositiveInfinity;
        double seconds = (Flat(v.PositionWorldM - t.Target) + 2 * Value(h, "std")) / speed + t.WorkSeconds;
        if (_now + seconds + Value(h, "backS") * 1.25 + 90 > HomeByS ||
            Value(h, "wh") < Value(h, "backWh") + Value(h, "reserveWh") + ReliefPolicy.BufferWh(Value(h, "backWh"), watts) + seconds * watts / 3600)
            return double.PositiveInfinity;
        return seconds;
    }

    private void Assign()
    {
        var first = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in _fleet.RegisteredVehicles.OrderBy(v => v.VehicleId, StringComparer.Ordinal))
        {
            var ready = _tasks.Where(t => t is { Kind: "inspect", State: OperationTaskState.Ready } && Can(v.VehicleId, t) && !Busy(v.VehicleId, t) && t.RefusedUntil.GetValueOrDefault(v.VehicleId) <= _now).ToArray();
            if (ready.Length > 0 && FirstOfTour(v.VehicleId, ready, v.PositionWorldM, _now) is { } id) first.Add(id);
            else if (ready.Length == 0 && Waits(v.VehicleId)) _waits[v.VehicleId] = -1;
        }
        foreach (var t in _tasks.Where(t => t.State == OperationTaskState.Ready).Select(t => (Task: t, D: DistanceTo(t))).Where(x => double.IsFinite(x.D))
            .OrderByDescending(x => x.Task.Priority).ThenBy(x => !first.Contains(x.Task.Id)).ThenBy(x => x.D).ThenBy(x => x.Task.Id, StringComparer.Ordinal).Select(x => x.Task).ToArray())
        {
            bool fenced = _plan.Advanced && t.Kind is not ("return" or "recover");
            if (fenced && (!_windows.Available(t.Id, _now) || _now >= HomeByS - 1)) continue;
            double timeout = _fleet.RegisteredVehicles.Any(v => Submerged(v.VehicleId) && Can(v.VehicleId, t)) ? AcousticTimeoutS : RadioTimeoutS;
            string? winner = null;
            if (fenced)
            {
                winner = _fleet.RegisteredVehicles.Select(v => (v.VehicleId, Cost: Bid(v, t)))
                    .Where(x => double.IsFinite(x.Cost)).OrderBy(x => x.Cost).ThenBy(x => x.VehicleId, StringComparer.Ordinal)
                    .Select(x => x.VehicleId).FirstOrDefault();
                if (winner is null) continue;
            }
            var lease = _fleet.AssignTaskByCapability(new(t.Id, t.Domain, t.Target, 0, t.Revision), _now, timeout,
                v => (!fenced || v.VehicleId == winner) && Can(v.VehicleId, t) && !Busy(v.VehicleId, t) && t.RefusedUntil.GetValueOrDefault(v.VehicleId) <= _now && !(t.Kind == "inspect" && Waits(v.VehicleId)));
            if (!lease.Assigned || lease.AssignedVehicleId is not { } vehicle) continue;
            Dictionary<string, string> metadata;
            var request = new MissionRequest
            {
                MissionId = t.Id, Name = t.Id, MissionType = t.Kind, RequiredCapabilities = t.Needs, Priority = t.Priority, TargetX = Math.Round(t.Target.X, 1), TargetY = Math.Round(t.Target.Y, 1),
                RelatedWorldObjectId = t.CandidateId ?? "",
                Metadata = metadata = new Dictionary<string, string>
                {
                    ["z"] = N(t.Target.Z), ["domain"] = t.Domain, ["needs"] = string.Join(',', t.Needs), ["revision"] = t.Revision.ToString(CultureInfo.InvariantCulture),
                    ["std"] = N(_candidates.Find(c => c.Id == t.CandidateId)?.StdM ?? 1.5), ["width"] = N(t.WidthM), ["height"] = N(t.HeightM), ["workSeconds"] = N(WorkFor(t.Kind, t.WorkSeconds)), ["homeByS"] = N(HomeByS)
                }
            };
            // Simulated seconds. Allow travel and retries, but never extend authority on a resend.
            double until = Math.Min(HomeByS, Math.Ceiling(_now + 480 + 2 * t.WorkSeconds));
            if (fenced) metadata["executeUntil"] = N(until);
            var order = _ground.CoordinateMission(request, Utc, vehicle, $"{_plan.OperationId}-{++_commands}", TimeSpan.FromSeconds(240), isOperatorIssued: false);
            if (!order.Success || order.Envelope is null)
            {
                _fleet.Release(t.Id);
                t.RefusedUntil[vehicle] = _now + 10;
                if (t.Reason != order.Reason) Tell("not-assigned", t.Id, $"{t.Id}: {order.Reason}");
                t.Reason = order.Reason;
                continue;
            }
            if (fenced)
            {
                if (_supportNeeded.TryGetValue(t.Id, out var need) && need.Vehicle != vehicle)
                    Tell("support-offered", t.Id, $"{need.Reason} {need.Vehicle} -> {vehicle} r{t.Revision} {((FleetCommand)order.Envelope.Payload!).CommandId}");
                _windows.Issue(t.Id, t.Revision, _now, until);
                Tell("execution-window", t.Id, $"{vehicle} r{t.Revision} until {N(until)} s, forecast {N(Bid(_fleet.RegisteredVehicles.Single(x => x.VehicleId == vehicle), t))} s");
            }
            // What the vehicle was waiting at ends with the new order.
            foreach (var idle in _tasks.Where(x => x.Yields && x.IsOpen && x.Owner == vehicle && x != t)) { idle.State = OperationTaskState.Cancelled; idle.EndedS = _now; _fleet.Release(idle.Id); }
            t.Offer = order.Envelope with { MessageId = $"{((FleetCommand)order.Envelope.Payload!).CommandId}/0", TimestampUtc = Utc };
            (t.State, t.Owner, t.OfferedS, t.Resends, t.NextResendS) = (OperationTaskState.Offered, vehicle, _now, 0, _now + (Submerged(vehicle) ? 25 : 6));
            _out.Add(t.Offer);
            Tell("offered", t.Id, $"{t.Id} r{t.Revision} goes to {Name(vehicle)}");
        }
    }

    /// <summary>Vehicles without work go where they will be needed: the one under water near the next check, the one with both links near it.</summary>
    private void Position()
    {
        if (_recalled) return;
        foreach (var v in _fleet.RegisteredVehicles.ToArray())
        {
            string id = v.VehicleId;
            if (_tasks.Any(t => t.Owner == id && t.State is OperationTaskState.Offered or OperationTaskState.Active or OperationTaskState.Authorized && t.Owner == id && !t.Yields)) continue;
            if (_tasks.Any(t => t.OnlyVehicle == id && t.Kind is "return" or "recover" && t.OnlyVehicle == id)) continue;
            Vec3? goal = null;
            string domain = v.SupportsUnderwaterDepth ? "underwater" : v.SupportsSurfaceWater ? "surface_water" : "air";
            if (domain == "underwater")
            {
                var next = _tasks.Where(t => t.Kind == "verify" && t.IsOpen && Possible(t)).OrderByDescending(t => t.State == OperationTaskState.Active).ThenBy(t => Flat(t.Target - v.PositionWorldM)).FirstOrDefault();
                if (next is not null) goal = Beside(next.Target, _plan.UnderwaterStage, 32) with { Z = -5 };
                else if (_now < 200) goal = _plan.UnderwaterStage;
            }
            else if (domain == "surface_water")
            {
                var below = _tasks.Find(t => t.Kind == "inspect" && t.State is OperationTaskState.Active or OperationTaskState.Offered && t.Kind == "inspect");
                if (below is not null) goal = Beside(below.Target, _plan.SurfaceStage, 45);
                else if (!_tasks.Any(t => t.Kind == "verify")) goal = _plan.SurfaceStage;
            }
            if (goal is not { } g || Flat(g - v.PositionWorldM) < 22) continue;
            var present = _tasks.Find(t => t.Yields && t.Owner == id && t.IsOpen) ?? _tasks.Find(t => t.Yields && t.OnlyVehicle == id && t.IsOpen);
            if (present is not null)
            {
                if (Flat(present.Target - g) < 30) continue;
                if (present.StartedS is { } since && _now - since < 25) continue;
                present.State = OperationTaskState.Cancelled;
                present.EndedS = _now;
                _fleet.Release(present.Id);
            }
            if (_tasks.LastOrDefault(t => t.Yields && t.OnlyVehicle == id) is { EndedS: { } ended } last && Flat(last.Target - g) < 15 && _now - ended < 60) continue;
            Add(new() { Id = $"station:{++_places}", Kind = "station", Domain = domain, Priority = 1, Target = g, OnlyVehicle = id, Yields = true, WorkSeconds = 20 });
        }
    }

    private static Vec3 Beside(Vec3 target, Vec3 from, double distance)
    {
        double dx = from.X - target.X, dy = from.Y - target.Y, d = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
        return new(target.X + dx / d * distance, target.Y + dy / d * distance, 0);
    }

    private void SendHome()
    {
        if (!_planned) return;
        bool Open(string kind) => _tasks.Any(t => t.Kind == kind && t.IsOpen && Possible(t));
        bool survey = Open("survey"), verify = Open("verify"), inspect = Open("inspect");
        bool revisitDue = !_plan.Independent && RevisitDue && !_recalled && _tasks.Any(t => t.Kind == "verify");
        foreach (var v in _abilities.Keys.Order(StringComparer.Ordinal).ToArray())
        {
            var h = _abilities[v];
            bool air = h.Capabilities.Any(c => c.Name == "aerial-survey"), under = h.Capabilities.Any(c => c.Name == "underwater-inspection");
            var homeward = _tasks.LastOrDefault(t => t.OnlyVehicle == v && t.Kind is "return" or "recover" && t.OnlyVehicle == v);
            if (homeward is { IsOpen: true }) continue;
            bool below = _tasks.Any(t => t.Kind == "recover" && t.IsOpen);
            bool done = _recalled || MustLeave(v) || (air ? !survey : under ? !survey && !verify && !inspect && !revisitDue : !survey && !verify && !inspect && !revisitDue && _abilities.Keys.All(o => !IsUnder(o) || _tasks.Any(t => t.OnlyVehicle == o && t.Kind == "recover" && !t.IsOpen)));
            if (_plan.Independent)
                done = _recalled || MustLeave(v) || !_tasks.Any(t => t.OnlyVehicle == v && t.IsOpen && Possible(t));
            if (!done || (homeward is { State: OperationTaskState.Completed } && _tasks.FindLastIndex(t => t.Owner == v && !t.Yields) <= _tasks.IndexOf(homeward))) continue;
            if (!_plan.Independent && !air && !under && below && _recalled && !MustLeave(v)) continue; // The relay stays until the submerged vehicle is up, as long as its own way home allows.
            if (homeward is { State: OperationTaskState.Failed } && homeward.EndedS > _now - 60) continue;
            int n = _tasks.Count(t => t.OnlyVehicle == v && t.Kind is "return" or "recover" && t.OnlyVehicle == v);
            Add(new()
            {
                Id = $"{(under ? "recover" : "return")}:{v}{(n > 0 ? $"#{n + 1}" : "")}", Kind = under ? "recover" : "return", Domain = air ? "air" : under ? "underwater" : "surface_water", Priority = 9,
                Target = under ? _plan.RecoveryPoint : _plan.Homes[v], OnlyVehicle = v, WorkSeconds = 60
            });
        }
        // Finished when nothing is open and everybody is home.
        if (!_abilities.Keys.All(v => _tasks.LastOrDefault(t => t.OnlyVehicle == v && !t.Yields && (!_plan.Independent || t.Kind is "return" or "recover")) is { State: OperationTaskState.Completed })) return;
        if (_tasks.Any(t => t.IsOpen && !t.Yields && Possible(t)) || revisitDue) return;
        Finished = true;
        foreach (var t in _tasks.Where(t => t.IsOpen)) { t.State = OperationTaskState.Cancelled; t.EndedS = _now; }
        var open = StillOpen();
        Outcome = open.Count == 0 ? "MissionCompleted" : _tasks.Any(t => t.Kind == "inspect" && t.State == OperationTaskState.Completed) || _candidates.Any(c => c.Status is "FalsePositive" or "Confirmed") ? "MissionPartiallyCompleted" : "SafeAbort";
        Tell("finished", _plan.OperationId, $"{Outcome}: {_candidates.Count(c => c.Status is "Inspected" or "NothingBelow")} inspected, {_candidates.Count(c => c.Status == "FalsePositive")} false, {_candidates.Count(c => c.Status is not ("Inspected" or "NothingBelow" or "FalsePositive"))} open{(open.Count > 0 ? ". Not complete: " + string.Join(", ", open) : "")}");
    }

    /// <summary>A vehicle leaves when the way home, as it forecasts it itself, needs the time that is left.</summary>
    private double HomeByS => _plan.EndSeconds ?? _plan.RecallSeconds + 480;
    private bool MustLeave(string v) => _backS.TryGetValue(v, out double back) && _now + back * 1.25 + 90 > HomeByS;

    private bool IsUnder(string v) => _abilities[v].Capabilities.Any(c => c.Name == "underwater-inspection");

    /// <summary>False when every vehicle that could do it has refused for good. Such a task does not hold the others back.</summary>
    private bool Possible(OperationTask t) => t.State is OperationTaskState.Reporting or OperationTaskState.Offered or OperationTaskState.Active or OperationTaskState.Authorized ||
        _abilities.Keys.Any(v => Can(v, t) && !double.IsPositiveInfinity(t.RefusedUntil.GetValueOrDefault(v)));

    public void Recall(string reason)
    {
        if (_recalled) return;
        _recalled = true;
        Tell("recall", _plan.OperationId, $"everybody returns: {reason}");
        foreach (var t in _tasks.Where(t => t.IsOpen && t.Kind is not ("return" or "recover")).ToArray())
        {
            if (t.Owner is not null && t.State is OperationTaskState.Offered or OperationTaskState.Active or OperationTaskState.Authorized) Cancel(t.Owner!, t.Id, t.Revision);
            (t.State, t.EndedS, t.Reason) = (OperationTaskState.Cancelled, _now, reason);
            _fleet.Release(t.Id);
        }
    }

    private void UpdatePhase()
    {
        string phase = _recalled || _tasks.Any(t => t.Kind == "recover") ? "Recovery"
            : _tasks.Any(t => t.Kind == "inspect" && t.StartedS is not null) ? "UnderwaterInspection"
            : _tasks.Any(t => t.Kind == "verify" && t.StartedS is not null) ? "SurfaceVerification"
            : _tasks.Any(t => t.Kind == "survey" && t.StartedS is not null) ? "AerialSurvey" : "Initialization";
        if (phase == Phase) return;
        Phase = phase;
        Tell("phase", phase, phase);
    }

    private static double Flat(Vec3 v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);
}

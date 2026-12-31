using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;

namespace Hydronom.Runtime.Tasks;

/// <summary>A detached task view; Revision is authority identity, not a scheduler counter.</summary>
public sealed record RuntimeTaskSnapshot(long Revision, TaskDefinition? Task, TaskPhase Phase, int WaypointIndex)
{
    public bool HasActiveTask => Task is not null && Phase is TaskPhase.Active or TaskPhase.Arrived;
}

/// <summary>Single runtime owner of mutable task orchestration. Lock order: command, scenario, task.</summary>
public sealed class RuntimeTaskAuthority : ITaskManager
{
    private readonly object _gate = new();
    private readonly AdvancedTaskManager _manager;
    private long _revision;
    private AdvancedTaskReport? _reportBeforeStandby;
    private Vec3? _home, _here;
    private bool _canStop = true;

    public RuntimeTaskAuthority(AdvancedTaskManager manager) =>
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));

    public long Revision { get { lock (_gate) return _revision; } }
    public TaskDefinition? CurrentTask => Snapshot().Task;
    public TaskPhase Phase { get { lock (_gate) return _manager.Phase; } }
    /// <summary>Report of the mission. A standby hold is no mission, so the last mission report stays.</summary>
    public AdvancedTaskReport LastReport { get { lock (_gate) return _reportBeforeStandby ?? _manager.LastReport; } }
    /// <summary>True while the Runtime itself holds the height of a flying vehicle that has no mission.</summary>
    public bool IsStandby { get { lock (_gate) return _reportBeforeStandby is not null; } }

    public ArrivalCheck? LastArrivalCheck { get { lock (_gate) return _manager.LastArrivalCheck; } }

    /// <summary>Tells the arrival rule whether the vehicle can stop and whether it controls its height.</summary>
    public void SetArrivalVehicle(ArrivalVehicle vehicle) { lock (_gate) { _canStop = vehicle.CanStop; _manager.SetArrivalVehicle(vehicle); } }

    /// <summary>Tells the progress guard which way is left. Ignored when the plan belongs to an older task.</summary>
    public void SetPlannedWay(long planRevision, double? remainingM, int routeRevision)
    {
        lock (_gate)
            if (planRevision == _revision) _manager.SetPlannedWay(remainingM, routeRevision);
    }

    /// <summary>Where the vehicle was when it first knew its position. Null until then: there is no home to return to.</summary>
    public Vec3? Home { get { lock (_gate) return _home; } }

    public bool CanReturnHome { get { lock (_gate) return _home is not null && _here is not null; } }

    /// <summary>Position from the accepted estimate. Null while there is none, so that no command uses an old or invented position.</summary>
    public void SetKnownPosition(Vec3? position)
    {
        lock (_gate)
        {
            _here = position is { } p && Finite(p) ? p : null;
            _home ??= _here;
        }
    }

    public const string OperatorHoldTaskName = "OperatorHold", ReturnHomeTaskName = "ReturnHome";

    public bool IsMissionHeld { get { lock (_gate) return _manager.SuspendedPrimaryTaskCount > 0; } }

    /// <summary>Interrupts the mission and holds this position until <see cref="TryResumeMission"/>. A vehicle that cannot stop keeps its mission.</summary>
    public bool TryHoldMission(out string reason)
    {
        lock (_gate)
        {
            reason = _reportBeforeStandby is not null || _manager.CurrentTask is null ||
                    _manager.Phase is not (TaskPhase.Active or TaskPhase.Arrived) ? "NO_MISSION"
                : _manager.SuspendedPrimaryTaskCount > 0 ? "ALREADY_HELD"
                : _manager.CurrentTask.CompletionAuthority == TaskCompletionAuthority.ExternalScenario ? "SCENARIO_OWNS_MISSION"
                : !_canStop ? "VEHICLE_CANNOT_HOLD_POSITION"
                : _here is null ? "POSITION_UNKNOWN" : "MISSION_HELD";
            if (reason != "MISSION_HELD" || _here is not { } position) return false;
            Advance();
            _manager.GenerateSubtask(new TaskDefinition(OperatorHoldTaskName, position)
            {
                Kind = TaskKind.HoldStation,
                HoldOnArrive = true,
                // Only the operator ends this hold. The usual hold task ends by itself after some seconds.
                Completion = TaskCompletionCriteria.ForKind(TaskKind.HoldStation) with { Mode = TaskCompletionMode.ExternalConfirmation, RequiredHoldSeconds = 0, RequiresExternalAck = true }
            }, startImmediately: true, reason: "MISSION_HELD");
            return true;
        }
    }

    /// <summary>Continues the interrupted mission at the waypoint it was going to.</summary>
    public bool TryResumeMission()
    {
        lock (_gate)
        {
            if (!_manager.ResumeSuspended()) return false;
            Advance();
            return true;
        }
    }

    /// <summary>Replaces the mission by the way home, at the present height. False when home or the present position is unknown.</summary>
    public bool TryReturnHome()
    {
        lock (_gate)
        {
            if (_home is not { } home || _here is not { } here) return false;
            SetTask(new TaskDefinition(ReturnHomeTaskName, home with { Z = here.Z }) { Kind = TaskKind.ReturnHome });
            return true;
        }
    }

    /// <summary>Ends the task of this revision as failed. A newer task is not touched.</summary>
    public bool TryAbort(long expectedRevision, string reason, VehicleState? state)
    {
        lock (_gate)
        {
            if (expectedRevision != _revision || _reportBeforeStandby is not null || _manager.CurrentTask is null) return false;
            _manager.AbortCurrent(reason, state);
            Advance();
            return true;
        }
    }

    public RuntimeTaskSnapshot Snapshot()
    {
        lock (_gate) return SnapshotUnsafe();
    }

    // Used only for the final synchronous host-model commit. The callback must not enter command/scenario locks.
    internal T WithAuthority<T>(Func<long, bool, T> action)
    {
        lock (_gate)
            return action(_revision, _manager.CurrentTask is not null &&
                _manager.Phase is TaskPhase.Active or TaskPhase.Arrived);
    }

    public void SetTask(TaskDefinition task)
    {
        ArgumentNullException.ThrowIfNull(task);
        var copy = WithLegacyKind(Copy(task));
        if (string.IsNullOrWhiteSpace(copy.Name) || !Enum.IsDefined(copy.Kind) ||
            !Enum.IsDefined(copy.CompletionAuthority) || !Enum.IsDefined(copy.Priority) ||
            (copy.Target is { } target && !Finite(target)) ||
            copy.Waypoints.Any(p => !Finite(p)) || copy.Spatial.AreaPolygon.Any(p => !Finite(p)) ||
            !double.IsFinite(copy.WaitSecondsPerPoint) || copy.WaitSecondsPerPoint < 0 ||
            (copy.CompletionAuthority == TaskCompletionAuthority.ExternalScenario &&
             (string.IsNullOrWhiteSpace(copy.ExternalOwnerId) || string.IsNullOrWhiteSpace(copy.ExternalObjectiveId))))
            throw new ArgumentException("Invalid runtime task.", nameof(task));

        lock (_gate)
        {
            Advance();
            _reportBeforeStandby = null;
            _manager.ClearMission();
            try { _manager.SetTask(copy); }
            catch { _manager.ClearMission(); throw; }
        }
    }

    public void ClearTask()
    {
        lock (_gate)
        {
            Advance();
            _reportBeforeStandby = null;
            _manager.ClearMission();
        }
    }

    /// <summary>Holds the height of a vehicle without a mission. It never ends by itself, and any new task replaces it.</summary>
    public bool TryEnterStandby(long expectedRevision, Vec3 position, out RuntimeTaskSnapshot snapshot)
    {
        lock (_gate)
        {
            bool allowed = expectedRevision == _revision && Finite(position) &&
                !(_manager.CurrentTask is not null && _manager.Phase is TaskPhase.Active or TaskPhase.Arrived);
            if (allowed)
            {
                var report = _manager.LastReport;
                Advance();
                _manager.ClearMission();
                _manager.SetTask(new TaskDefinition(StandbyTaskName, position)
                {
                    Kind = TaskKind.MaintainDepth,
                    HoldOnArrive = true
                });
                _reportBeforeStandby = report;
            }
            snapshot = SnapshotUnsafe();
            return allowed;
        }
    }

    public const string StandbyTaskName = "RuntimeStandbyHeightHold";

    // Old clients name these two commands and send no kind. Everything else must state its kind.
    private static TaskDefinition WithLegacyKind(TaskDefinition task)
    {
        if (task.Kind != TaskKind.GoToWaypoint || task.Waypoints.Count > 0 || task.Name is null) return task;
        var name = task.Name.Replace("_", "", StringComparison.Ordinal);
        return name.StartsWith("HeadingHold", StringComparison.OrdinalIgnoreCase) ? task with { Kind = TaskKind.HoldHeading }
            : name.StartsWith("DepthHold", StringComparison.OrdinalIgnoreCase) ? task with { Kind = TaskKind.MaintainDepth } : task;
    }

    public void Update(Insights insights, VehicleState? state = null)
    {
        lock (_gate) UpdateUnsafe(insights, state);
    }

    // Do not advance a replacement mission using observations captured for its predecessor.
    public bool TryUpdate(long expectedRevision, Insights insights, VehicleState? state, out RuntimeTaskSnapshot snapshot)
    {
        lock (_gate)
        {
            if (expectedRevision != _revision)
            {
                snapshot = SnapshotUnsafe();
                return false;
            }
            UpdateUnsafe(insights, state);
            snapshot = SnapshotUnsafe();
            return true;
        }
    }

    private void UpdateUnsafe(Insights insights, VehicleState? state)
    {
        var before = _manager.CurrentTask;
        var phase = _manager.Phase;
        var progress = _manager.LastOrchestration;
        try { _manager.Update(insights, state); }
        catch { Advance(); _manager.ClearMission(); throw; }
        var next = _manager.LastOrchestration;
        // Arrived is a state of the same task at the same target. It gives no new authority, so the running command stays valid.
        bool Running(TaskPhase p) => p is TaskPhase.Active or TaskPhase.Arrived;
        if (!ReferenceEquals(before, _manager.CurrentTask) || (phase != _manager.Phase && !(Running(phase) && Running(_manager.Phase))) ||
            progress.CurrentWaypointIndex != next.CurrentWaypointIndex ||
            progress.StartedTaskCount != next.StartedTaskCount ||
            progress.CompletedWaypointCount != next.CompletedWaypointCount)
            Advance();
    }

    private RuntimeTaskSnapshot SnapshotUnsafe()
    {
        int index = _manager.LastOrchestration.CurrentWaypointIndex;
        var task = _manager.CurrentTask is { } current ? Copy(current) : null;
        if (task is not null && index >= 0 && index < task.Waypoints.Count)
            task = task with { Target = task.Waypoints[index] };
        return new(_revision, task, _manager.Phase, index);
    }

    private void Advance() => _revision = checked(_revision + 1);
    private static bool Finite(Vec3 p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);

    private static TaskDefinition Copy(TaskDefinition source)
    {
        if (source.Waypoints is null || source.Tags is null || source.Spatial?.AreaPolygon is null ||
            source.Behavior is null || source.Completion is null || source.Timing is null ||
            source.SensorRequirement is null || source.FleetRequirement is null)
            throw new ArgumentException("Task collections and policies are required.", nameof(source));
        return source with
        {
            Waypoints = new List<Vec3>(source.Waypoints),
            Tags = new Dictionary<string, string>(source.Tags, source.Tags.Comparer),
            Spatial = source.Spatial with { AreaPolygon = new List<Vec3>(source.Spatial.AreaPolygon) }
        };
    }
}

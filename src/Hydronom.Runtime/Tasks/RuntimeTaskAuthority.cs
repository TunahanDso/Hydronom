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

    public RuntimeTaskAuthority(AdvancedTaskManager manager) =>
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));

    public long Revision { get { lock (_gate) return _revision; } }
    public TaskDefinition? CurrentTask => Snapshot().Task;
    public TaskPhase Phase { get { lock (_gate) return _manager.Phase; } }
    public AdvancedTaskReport LastReport { get { lock (_gate) return _manager.LastReport; } }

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
        var copy = Copy(task);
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
            _manager.ClearMission();
        }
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
        if (!ReferenceEquals(before, _manager.CurrentTask) || phase != _manager.Phase ||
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

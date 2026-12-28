using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.Core.Tasks;

public enum MissionStepStatus
{
    Pending = 0,
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4,
    TimedOut = 5,
    Skipped = 6
}

public enum MissionGraphStatus
{
    Active = 0,
    Succeeded = 1,
    Failed = 2,
    Cancelled = 3,
    HandedOffToOperator = 4
}

public sealed record MissionGraphContext(
    DateTime CurrentUtc,
    IReadOnlyDictionary<string, string> Facts);

public sealed record MissionGraphStepDefinition(
    string StepId,
    string Title,
    int Priority,
    IReadOnlyList<string> DependsOnStepIds,
    double TimeBudgetSeconds,
    bool IsRequiredForMissionSuccess = true,
    string? ConditionName = null,
    Func<MissionGraphContext, bool>? Precondition = null)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(StepId))
            throw new ArgumentException("StepId is required.", nameof(StepId));
        if (string.IsNullOrWhiteSpace(Title))
            throw new ArgumentException($"Step '{StepId}' Title is required.", nameof(Title));
        if (!double.IsFinite(TimeBudgetSeconds) || TimeBudgetSeconds <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(TimeBudgetSeconds), $"Step '{StepId}' TimeBudgetSeconds must be finite and positive.");
        if (DependsOnStepIds is null)
            throw new ArgumentNullException(nameof(DependsOnStepIds));
    }
}

public sealed record MissionStepRuntimeState(
    MissionGraphStepDefinition Definition,
    MissionStepStatus Status,
    DateTime? StartedUtc,
    DateTime? CompletedUtc,
    string? OutcomeReason);

public sealed record MissionGraphEventRecord(
    long Revision,
    DateTime TimestampUtc,
    string EventKind,
    string? StepId,
    string Actor,
    string ReasonCode);

/// <summary>
/// Single-revision DAG mission execution graph supporting conditional steps, priority scheduling,
/// time budgets, idempotent cancellation, revision-guarded replanning, operator handoff, and
/// strict child-failure propagation (HYD-P04).
/// </summary>
public sealed class MissionTaskGraph
{
    private readonly object _sync = new();
    private readonly Dictionary<string, MissionStepRuntimeState> _steps = new(StringComparer.Ordinal);
    private readonly List<MissionGraphEventRecord> _events = new();
    private readonly HashSet<string> _appliedCancellationIds = new(StringComparer.Ordinal);

    private long _revision;
    private MissionGraphStatus _status = MissionGraphStatus.Active;

    public MissionTaskGraph(
        string missionId,
        IEnumerable<MissionGraphStepDefinition> steps,
        DateTime createdUtc,
        string actor = "mission-planner")
    {
        if (string.IsNullOrWhiteSpace(missionId))
            throw new ArgumentException("missionId is required.", nameof(missionId));
        ArgumentNullException.ThrowIfNull(steps);
        if (createdUtc == default || createdUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("createdUtc must be valid UTC.", nameof(createdUtc));

        MissionId = missionId.Trim();
        var list = steps.ToList();
        ValidateAcyclicGraph(list);

        foreach (var step in list)
        {
            _steps[step.StepId.Trim()] = new MissionStepRuntimeState(
                step with { StepId = step.StepId.Trim() },
                MissionStepStatus.Pending,
                null,
                null,
                null);
        }

        _revision = 1;
        _events.Add(new MissionGraphEventRecord(_revision, createdUtc, "MISSION_CREATED", null, actor, $"steps={list.Count}"));
    }

    public string MissionId { get; }

    public long Revision
    {
        get { lock (_sync) return _revision; }
    }

    public MissionGraphStatus Status
    {
        get { lock (_sync) return _status; }
    }

    public IReadOnlyList<MissionGraphEventRecord> EventHistory
    {
        get { lock (_sync) return _events.ToArray(); }
    }

    public IReadOnlyDictionary<string, MissionStepRuntimeState> SnapshotSteps()
    {
        lock (_sync)
            return new Dictionary<string, MissionStepRuntimeState>(_steps, StringComparer.Ordinal);
    }

    /// <summary>
    /// Evaluates preconditions, timeouts, and dependencies, returning the highest-priority runnable step IDs.
    /// </summary>
    public IReadOnlyList<string> EvaluateAndSelectRunnableSteps(MissionGraphContext context, string actor = "scheduler")
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.CurrentUtc == default || context.CurrentUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("context.CurrentUtc must be valid UTC.", nameof(context));

        lock (_sync)
        {
            if (_status != MissionGraphStatus.Active)
                return Array.Empty<string>();

            // 1. Enforce time budgets on running steps
            foreach (var kv in _steps.ToArray())
            {
                var st = kv.Value;
                if (st.Status == MissionStepStatus.Running && st.StartedUtc is { } started)
                {
                    if ((context.CurrentUtc - started).TotalSeconds > st.Definition.TimeBudgetSeconds)
                    {
                        _revision++;
                        _steps[kv.Key] = st with
                        {
                            Status = MissionStepStatus.TimedOut,
                            CompletedUtc = context.CurrentUtc,
                            OutcomeReason = "TIME_BUDGET_EXCEEDED"
                        };
                        _events.Add(new MissionGraphEventRecord(_revision, context.CurrentUtc, "STEP_TIMED_OUT", kv.Key, actor, "TIME_BUDGET_EXCEEDED"));
                    }
                }
            }

            RecomputeTerminalMissionStatusLocked(context.CurrentUtc, actor);
            if (_status != MissionGraphStatus.Active)
                return Array.Empty<string>();

            // 2. Evaluate pending steps whose dependencies are satisfied
            var runnable = new List<MissionGraphStepDefinition>();
            bool progressed;
            do
            {
                progressed = false;
                foreach (var kv in _steps.OrderByDescending(k => k.Value.Definition.Priority).ThenBy(k => k.Key, StringComparer.Ordinal).ToArray())
                {
                    var st = kv.Value;
                    if (st.Status != MissionStepStatus.Pending)
                        continue;

                    if (!AreDependenciesSatisfiedLocked(st.Definition, out bool depFailed))
                    {
                        if (depFailed)
                        {
                            _revision++;
                            _steps[kv.Key] = st with
                            {
                                Status = MissionStepStatus.Failed,
                                CompletedUtc = context.CurrentUtc,
                                OutcomeReason = "DEPENDENCY_FAILED"
                            };
                            _events.Add(new MissionGraphEventRecord(_revision, context.CurrentUtc, "STEP_BLOCKED_BY_DEPENDENCY", kv.Key, actor, "DEPENDENCY_FAILED"));
                            progressed = true;
                        }
                        continue;
                    }

                    if (st.Definition.Precondition is not null && !st.Definition.Precondition(context))
                    {
                        _revision++;
                        var nextStatus = st.Definition.IsRequiredForMissionSuccess
                            ? MissionStepStatus.Failed
                            : MissionStepStatus.Skipped;
                        string reason = $"PRECONDITION_FALSE:{st.Definition.ConditionName ?? "unnamed"}";
                        _steps[kv.Key] = st with
                        {
                            Status = nextStatus,
                            CompletedUtc = context.CurrentUtc,
                            OutcomeReason = reason
                        };
                        _events.Add(new MissionGraphEventRecord(_revision, context.CurrentUtc,
                            nextStatus == MissionStepStatus.Skipped ? "STEP_SKIPPED" : "STEP_PRECONDITION_FAILED",
                            kv.Key, actor, reason));
                        progressed = true;
                        continue;
                    }

                    runnable.Add(st.Definition);
                }
            } while (progressed);

            RecomputeTerminalMissionStatusLocked(context.CurrentUtc, actor);
            if (_status != MissionGraphStatus.Active)
                return Array.Empty<string>();

            return runnable
                .DistinctBy(s => s.StepId, StringComparer.Ordinal)
                .OrderByDescending(s => s.Priority)
                .ThenBy(s => s.StepId, StringComparer.Ordinal)
                .Select(s => s.StepId)
                .ToArray();
        }
    }

    public long StartStep(string stepId, DateTime nowUtc, string actor = "executor")
    {
        if (nowUtc == default || nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("nowUtc must be valid UTC.", nameof(nowUtc));

        lock (_sync)
        {
            if (_status != MissionGraphStatus.Active)
                throw new InvalidOperationException($"Cannot start step '{stepId}': mission status is {_status}.");
            if (!_steps.TryGetValue(stepId, out var st))
                throw new KeyNotFoundException($"Unknown step '{stepId}'.");
            if (st.Status != MissionStepStatus.Pending)
                throw new InvalidOperationException($"Step '{stepId}' is not Pending (status={st.Status}).");
            if (!AreDependenciesSatisfiedLocked(st.Definition, out _))
                throw new InvalidOperationException($"Dependencies for step '{stepId}' are not satisfied.");

            _revision++;
            _steps[stepId] = st with { Status = MissionStepStatus.Running, StartedUtc = nowUtc };
            _events.Add(new MissionGraphEventRecord(_revision, nowUtc, "STEP_STARTED", stepId, actor, "STARTED"));
            return _revision;
        }
    }

    public long CompleteStep(string stepId, bool succeeded, DateTime nowUtc, string reasonCode, string actor = "executor")
    {
        if (nowUtc == default || nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("nowUtc must be valid UTC.", nameof(nowUtc));

        lock (_sync)
        {
            if (!_steps.TryGetValue(stepId, out var st))
                throw new KeyNotFoundException($"Unknown step '{stepId}'.");
            if (st.Status != MissionStepStatus.Running)
                throw new InvalidOperationException($"Step '{stepId}' is not Running (status={st.Status}).");

            bool timedOut = st.StartedUtc is { } started && (nowUtc - started).TotalSeconds > st.Definition.TimeBudgetSeconds;
            MissionStepStatus finalStepStatus = timedOut
                ? MissionStepStatus.TimedOut
                : (succeeded ? MissionStepStatus.Succeeded : MissionStepStatus.Failed);
            string finalReason = timedOut ? "TIME_BUDGET_EXCEEDED" : (string.IsNullOrWhiteSpace(reasonCode) ? "COMPLETED" : reasonCode);

            _revision++;
            _steps[stepId] = st with
            {
                Status = finalStepStatus,
                CompletedUtc = nowUtc,
                OutcomeReason = finalReason
            };
            _events.Add(new MissionGraphEventRecord(_revision, nowUtc,
                finalStepStatus == MissionStepStatus.Succeeded ? "STEP_SUCCEEDED" : "STEP_FAILED",
                stepId, actor, finalReason));

            RecomputeTerminalMissionStatusLocked(nowUtc, actor);
            return _revision;
        }
    }

    /// <summary>
    /// Idempotent cancellation: repeating the same <paramref name="cancellationId"/> or cancelling an already
    /// terminal mission has ZERO effect (revision and event log do not change).
    /// </summary>
    public bool Cancel(string cancellationId, DateTime nowUtc, string actor, string reasonCode)
    {
        if (string.IsNullOrWhiteSpace(cancellationId))
            throw new ArgumentException("cancellationId is required.", nameof(cancellationId));
        if (nowUtc == default || nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("nowUtc must be valid UTC.", nameof(nowUtc));

        lock (_sync)
        {
            string id = cancellationId.Trim();
            if (_appliedCancellationIds.Contains(id) || _status != MissionGraphStatus.Active)
                return false;

            _appliedCancellationIds.Add(id);
            _revision++;

            foreach (var kv in _steps.ToArray())
            {
                if (kv.Value.Status is MissionStepStatus.Pending or MissionStepStatus.Running)
                {
                    _steps[kv.Key] = kv.Value with
                    {
                        Status = MissionStepStatus.Cancelled,
                        CompletedUtc = nowUtc,
                        OutcomeReason = reasonCode
                    };
                }
            }

            _status = MissionGraphStatus.Cancelled;
            _events.Add(new MissionGraphEventRecord(_revision, nowUtc, "MISSION_CANCELLED", null, actor, $"{id}:{reasonCode}"));
            return true;
        }
    }

    public bool HandoffToOperator(DateTime nowUtc, string actor, string reasonCode)
    {
        if (nowUtc == default || nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("nowUtc must be valid UTC.", nameof(nowUtc));

        lock (_sync)
        {
            if (_status != MissionGraphStatus.Active)
                return false;

            _revision++;
            foreach (var kv in _steps.ToArray())
            {
                if (kv.Value.Status == MissionStepStatus.Running)
                {
                    _steps[kv.Key] = kv.Value with
                    {
                        Status = MissionStepStatus.Cancelled,
                        CompletedUtc = nowUtc,
                        OutcomeReason = "OPERATOR_HANDOFF"
                    };
                }
            }

            _status = MissionGraphStatus.HandedOffToOperator;
            _events.Add(new MissionGraphEventRecord(_revision, nowUtc, "OPERATOR_HANDOFF", null, actor, reasonCode));
            return true;
        }
    }

    /// <summary>
    /// Atomically replans pending steps under a single revision increment when <paramref name="expectedRevision"/>
    /// matches the current graph revision. Rejects cycles and stale revisions fail-closed.
    /// </summary>
    public bool TryReplanPendingSteps(
        long expectedRevision,
        IEnumerable<MissionGraphStepDefinition> replacementPendingSteps,
        DateTime nowUtc,
        string actor,
        string reasonCode)
    {
        ArgumentNullException.ThrowIfNull(replacementPendingSteps);
        if (nowUtc == default || nowUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("nowUtc must be valid UTC.", nameof(nowUtc));

        lock (_sync)
        {
            if (_status != MissionGraphStatus.Active || expectedRevision != _revision)
                return false;

            var retained = _steps.Values
                .Where(s => s.Status != MissionStepStatus.Pending)
                .Select(s => s.Definition)
                .ToList();
            var replacements = replacementPendingSteps.ToList();
            var combined = retained.Concat(replacements).ToList();

            // Fail closed on cycles, duplicates, or dangling dependencies before mutating state
            ValidateAcyclicGraph(combined);

            foreach (var key in _steps.Where(kv => kv.Value.Status == MissionStepStatus.Pending).Select(kv => kv.Key).ToArray())
                _steps.Remove(key);

            foreach (var s in replacements)
            {
                string id = s.StepId.Trim();
                _steps[id] = new MissionStepRuntimeState(s with { StepId = id }, MissionStepStatus.Pending, null, null, null);
            }

            _revision++;
            _events.Add(new MissionGraphEventRecord(_revision, nowUtc, "MISSION_REPLANNED", null, actor, reasonCode));
            return true;
        }
    }

    private bool AreDependenciesSatisfiedLocked(MissionGraphStepDefinition step, out bool anyRequiredDependencyFailed)
    {
        anyRequiredDependencyFailed = false;
        foreach (var depId in step.DependsOnStepIds)
        {
            var dep = _steps[depId];
            if (dep.Status is MissionStepStatus.Failed or MissionStepStatus.TimedOut or MissionStepStatus.Cancelled)
            {
                anyRequiredDependencyFailed = true;
                return false;
            }
            if (dep.Status is not (MissionStepStatus.Succeeded or MissionStepStatus.Skipped))
                return false;
        }
        return true;
    }

    private void RecomputeTerminalMissionStatusLocked(DateTime nowUtc, string actor)
    {
        if (_status != MissionGraphStatus.Active)
            return;

        // Hard invariant: ANY failed/timed-out/cancelled required child step immediately prevents mission success!
        var failedRequired = _steps.Values.FirstOrDefault(s =>
            s.Definition.IsRequiredForMissionSuccess &&
            s.Status is MissionStepStatus.Failed or MissionStepStatus.TimedOut or MissionStepStatus.Cancelled);

        if (failedRequired is not null)
        {
            _status = MissionGraphStatus.Failed;
            _events.Add(new MissionGraphEventRecord(_revision, nowUtc, "MISSION_FAILED", failedRequired.Definition.StepId, actor,
                $"REQUIRED_STEP_{failedRequired.Status.ToString().ToUpperInvariant()}"));
            return;
        }

        bool allTerminal = _steps.Values.All(s => s.Status is not (MissionStepStatus.Pending or MissionStepStatus.Running));
        if (allTerminal)
        {
            _status = MissionGraphStatus.Succeeded;
            _events.Add(new MissionGraphEventRecord(_revision, nowUtc, "MISSION_SUCCEEDED", null, actor, "ALL_REQUIRED_STEPS_SUCCEEDED"));
        }
    }

    public static void ValidateAcyclicGraph(IReadOnlyList<MissionGraphStepDefinition> steps)
    {
        if (steps.Count == 0)
            throw new ArgumentException("Mission graph must contain at least one step.", nameof(steps));

        var byId = new Dictionary<string, MissionGraphStepDefinition>(StringComparer.Ordinal);
        foreach (var s in steps)
        {
            ArgumentNullException.ThrowIfNull(s);
            s.Validate();
            string id = s.StepId.Trim();
            if (!byId.TryAdd(id, s))
                throw new InvalidOperationException($"DUPLICATE_STEP_ID: '{id}'.");
        }

        foreach (var kv in byId)
        {
            foreach (var dep in kv.Value.DependsOnStepIds)
            {
                if (string.IsNullOrWhiteSpace(dep) || !byId.ContainsKey(dep.Trim()))
                    throw new InvalidOperationException($"UNKNOWN_DEPENDENCY: Step '{kv.Key}' depends on unknown step '{dep}'.");
                if (string.Equals(dep.Trim(), kv.Key, StringComparison.Ordinal))
                    throw new InvalidOperationException($"CYCLE_DETECTED: Self-dependency on step '{kv.Key}'.");
            }
        }

        // 3-color DFS cycle check (0=unvisited, 1=visiting, 2=visited)
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        void Dfs(string id)
        {
            state[id] = 1;
            foreach (var dep in byId[id].DependsOnStepIds)
            {
                string d = dep.Trim();
                int st = state.GetValueOrDefault(d, 0);
                if (st == 1)
                    throw new InvalidOperationException($"CYCLE_DETECTED: Dependency cycle involving '{id}' -> '{d}'.");
                if (st == 0)
                    Dfs(d);
            }
            state[id] = 2;
        }

        foreach (var id in byId.Keys)
        {
            if (state.GetValueOrDefault(id, 0) == 0)
                Dfs(id);
        }
    }
}

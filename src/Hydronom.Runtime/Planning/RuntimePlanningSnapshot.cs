using System;
using Hydronom.Core.Planning.Models;
using Hydronom.Runtime.Control;
using Hydronom.Core.State.Authority;

namespace Hydronom.Runtime.Planning;

/// <summary>
/// Runtime planning hattının son çıktısını taşıyan immutable snapshot.
/// 
/// Bu snapshot:
/// - PlanningContext
/// - GlobalPath
/// - LocalPath
/// - TrajectoryPlan
/// - zaman/versiyon bilgisi
/// - hata/özet bilgisi
/// 
/// içerir. Decision katmanı daha sonra buradan trajectory lookahead okuyacak.
/// </summary>
public sealed record RuntimePlanningSnapshot
{
    public PlanningContext Context { get; init; } = PlanningContext.Idle;

    public PlannedPath GlobalPath { get; init; } = PlannedPath.Empty;

    public PlannedPath LocalPath { get; init; } = PlannedPath.Empty;

    public TrajectoryPlan Trajectory { get; init; } = TrajectoryPlan.Empty;

    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;

    public long Version { get; init; }

    public long? TaskRevision { get; init; }
    public long? WorldRevision { get; init; }
    public RuntimePlanEvidence? Evidence { get; init; }

    public bool CanSupport(PerceptionEvidence current, DateTime nowUtc, long nowTick) =>
        TaskRevision == current.TaskRevision && WorldRevision == current.WorldRevision &&
        Evidence is { } evidence && evidence.CanSupport(current, nowUtc, nowTick);

    public bool HasPlan { get; init; }

    public bool IsValid { get; init; }

    public bool RequiresReplan { get; init; }

    public bool RequiresSlowMode { get; init; }

    public string Summary { get; init; } = "NO_PLAN";

    public string? Error { get; init; }

    public static RuntimePlanningSnapshot Empty { get; } = new()
    {
        Context = PlanningContext.Idle,
        GlobalPath = PlannedPath.Empty,
        LocalPath = PlannedPath.Empty,
        Trajectory = TrajectoryPlan.Empty,
        TimestampUtc = DateTime.MinValue,
        Version = 0,
        HasPlan = false,
        IsValid = false,
        RequiresReplan = false,
        RequiresSlowMode = false,
        Summary = "EMPTY",
        Error = null
    };

    /// <summary>Age at the moment of reading, by the clock of the Runtime. The cache sets it. The wall clock says nothing about a simulated plan.</summary>
    public double AgeMs { get; init; } = double.PositiveInfinity;

    public RuntimePlanningSnapshot Sanitized()
    {
        var context = (Context ?? PlanningContext.Idle).Sanitized();
        var global = (GlobalPath ?? PlannedPath.Empty).Sanitized();
        var local = (LocalPath ?? PlannedPath.Empty).Sanitized();
        var trajectory = (Trajectory ?? TrajectoryPlan.Empty).Sanitized();

        var isValid = IsValid && trajectory.IsValid;

        return this with
        {
            Context = context,
            GlobalPath = global,
            LocalPath = local,
            Trajectory = trajectory,
            TimestampUtc = TimestampUtc == default ? DateTime.UtcNow : TimestampUtc,
            HasPlan = HasPlan && trajectory.IsValid,
            IsValid = isValid,
            RequiresReplan = RequiresReplan || trajectory.RequiresReplan,
            RequiresSlowMode = RequiresSlowMode || trajectory.RequiresSlowMode,
            Summary = string.IsNullOrWhiteSpace(Summary) ? "PLAN" : Summary.Trim(),
            Error = string.IsNullOrWhiteSpace(Error) ? null : Error.Trim()
        };
    }
}
/// <summary>Planning uses committed pose and simulation world, not the external obstacle stream.</summary>
public readonly record struct RuntimePlanEvidence(long StateRevision, VehicleStateSourceKind StateSource,
    DateTime StateSampleUtc, long CapturedTick)
{
    public bool CanSupport(PerceptionEvidence current, DateTime nowUtc, long nowTick) =>
        current.IsFresh(nowUtc, nowTick) && StateRevision > 0 && StateRevision <= current.StateRevision &&
        StateSource == current.StateSource && StateSampleUtc <= current.StateSampleUtc &&
        PerceptionEvidence.FreshUtc(StateSampleUtc, nowUtc, SimulationActuationGate.MaxControlAgeMs) &&
        SimulationActuationGate.Fresh(CapturedTick, nowTick, SimulationActuationGate.MaxControlAgeMs);
}

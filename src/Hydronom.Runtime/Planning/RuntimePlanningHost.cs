using System;
using System.Linq;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Modules;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Planning.Abstractions;
using Hydronom.Core.Planning.Models;
using Hydronom.Core.Planning.Planners;
using Hydronom.Runtime.World.Runtime;
using Microsoft.Extensions.Configuration;

namespace Hydronom.Runtime.Planning;

/// <summary>
/// Runtime tarafındaki planning orchestration host'u.
/// 
/// Bu sınıf runtime'a bağımlıdır; Core planner'lar ise bağımsız kalır.
/// Görevi:
/// - CurrentTask'i PlanningGoal'a çevirmek
/// - RuntimeWorldModel snapshot'ını PlanningContext'e taşımak
/// - GlobalPlanner + LocalPlanner + TrajectoryGenerator zincirini çalıştırmak
/// - RuntimePlanningSnapshot üretmek
/// </summary>
public sealed class RuntimePlanningHost
{
    private readonly IConfiguration _config;
    private readonly ITaskManager _taskManager;
    private readonly RuntimeWorldModel _worldModel;

    private readonly IGlobalPlanner _globalPlanner;
    private readonly ILocalPlanner _localPlanner;
    private readonly ITrajectoryGenerator _trajectoryGenerator;
    private readonly double? _hullRadiusM;
    private Vec3? _waitingAt;
    private (Vec3 Waypoint, int Obstacles, Vec3? Entry)? _approach;

    /// <summary>How the vehicle turns. Set only for one that needs forward thrust to turn; others turn in place at a waypoint.</summary>
    public Func<TurnModel?>? TurnsByPushing { get; init; }

    /// <summary>Water below the keel at a place, as the vehicle knows it. Null where depth is no limit.</summary>
    public Func<double, double, double>? WaterBelowM { get; set; }

    public RuntimePlanningHost(
        IConfiguration config,
        ITaskManager taskManager,
        RuntimeWorldModel worldModel,
        IGlobalPlanner? globalPlanner = null,
        ILocalPlanner? localPlanner = null,
        ITrajectoryGenerator? trajectoryGenerator = null,
        double? hullRadiusM = null)
    {
        _hullRadiusM = hullRadiusM is > 0 ? hullRadiusM : null;
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _taskManager = taskManager ?? throw new ArgumentNullException(nameof(taskManager));
        _worldModel = worldModel ?? throw new ArgumentNullException(nameof(worldModel));

        _globalPlanner = globalPlanner ?? new ObstacleAwareGlobalPlanner();
        _localPlanner = localPlanner ?? new CorridorLocalPlanner();
        _trajectoryGenerator = trajectoryGenerator ?? new SimpleTrajectoryGenerator();
    }

    public RuntimePlanningSnapshot Tick(
        VehicleState state,
        DateTime timestampUtc) => Tick(state, timestampUtc, _taskManager.CurrentTask);

    public RuntimePlanningSnapshot Tick(VehicleState state, DateTime timestampUtc, TaskDefinition? task) =>
        Tick(state, timestampUtc, task, _worldModel.Capture());

    public RuntimePlanningSnapshot Tick(VehicleState state, DateTime timestampUtc, TaskDefinition? task,
        RuntimeWorldSnapshot world)
    {
        ArgumentNullException.ThrowIfNull(world);

        if (task is null || !task.HasTarget)
        {
            return RuntimePlanningSnapshot.Empty with
            {
                TimestampUtc = timestampUtc == default ? DateTime.UtcNow : timestampUtc,
                WorldRevision = world.Revision,
                Summary = "NO_ACTIVE_TASK"
            };
        }

        var context = BuildContext(
            task,
            state,
            timestampUtc, world);

        if (context.Goal.PreferredMode == PlanningMode.Idle)
        {
            return RuntimePlanningSnapshot.Empty with
            {
                Context = context,
                WorldRevision = world.Revision,
                TimestampUtc = timestampUtc == default ? DateTime.UtcNow : timestampUtc,
                Summary = "IDLE_GOAL"
            };
        }

        if (EntryPoint(task, context) is { } entry)
            context = context with
            {
                Goal = context.Goal with { TargetPosition = entry, AcceptanceRadiusMeters = WaypointApproach.EntryToleranceM, PassThrough = true, Reason = "WAYPOINT_APPROACH" }
            };

        var globalPath = _globalPlanner.PlanGlobal(context).Sanitized();
        if (globalPath.Route is { Found: false } missing)
            return StayWithoutRoute(context, globalPath, missing, world.Revision);
        _waitingAt = null;
        var localPath = _localPlanner.RefineLocal(context, globalPath).Sanitized();
        var trajectory = _trajectoryGenerator.GenerateTrajectory(context, localPath).Sanitized();

        return new RuntimePlanningSnapshot
        {
            Context = context,
            WorldRevision = world.Revision,
            GlobalPath = globalPath,
            LocalPath = localPath,
            Trajectory = trajectory,
            TimestampUtc = timestampUtc == default ? DateTime.UtcNow : timestampUtc,
            HasPlan = trajectory.IsValid,
            IsValid = trajectory.IsValid,
            RequiresReplan = trajectory.RequiresReplan,
            RequiresSlowMode = trajectory.RequiresSlowMode,
            Summary =
                $"PLANNING_OK mode={trajectory.Mode} " +
                $"globalPts={globalPath.Points.Count} " +
                $"localPts={localPath.Points.Count} " +
                $"trajPts={trajectory.Points.Count} " +
                $"risk={trajectory.Risk.RiskScore:F2} " +
                $"lookahead={trajectory.LookAheadPoint?.Id ?? "none"}"
        }.Sanitized();
    }

    // Point to come from when the direct way leaves no room to turn at the waypoint. It stays until it is reached or an obstacle changes.
    private Vec3? EntryPoint(TaskDefinition task, PlanningContext context)
    {
        var (waypoint, at) = (context.Goal.TargetPosition, context.VehicleState.Position);
        if (TurnsByPushing?.Invoke() is not { } turn || ArrivalRule.NextPoint(task, task.Waypoints.FindIndex(p => p == waypoint)) is not { } next) return null;
        double Flat(Vec3 p) => Math.Sqrt((p.X - at.X) * (p.X - at.X) + (p.Y - at.Y) * (p.Y - at.Y));
        // The revision of the world also counts refreshed observations of the same obstacle.
        var set = new HashCode();
        foreach (var o in context.WorldObjects.Where(o => o.BlocksWay)) set.Add((o.Id, Math.Round(o.X, 1), Math.Round(o.Y, 1), Math.Round(o.FootprintRadiusM, 1)));
        int obstacles = set.ToHashCode();
        bool same = _approach is { } known && known.Waypoint == waypoint;
        // Close to the waypoint the vehicle is already in the manoeuvre.
        if (!same || (_approach!.Value.Obstacles != obstacles && Flat(waypoint) > 5.0))
            _approach = (waypoint, obstacles, WaypointApproach.EntryPoint(context.VehicleState, waypoint, next, context.Goal.AcceptanceRadiusMeters,
                turn, ArrivalRule.SpeedLimitMps(context.Goal.AcceptanceRadiusMeters), context.VehicleRadiusMeters, context.SafetyMarginMeters, context.WorldObjects, context.TimestampUtc));
        if (_approach!.Value.Entry is { } entry && Flat(entry) <= WaypointApproach.EntryToleranceM)
            _approach = _approach.Value with { Entry = null };
        return _approach.Value.Entry;
    }

    // No way leads to the target now. The plan is then to stay where this began, and it names the reason. The task authority decides how long.
    private RuntimePlanningSnapshot StayWithoutRoute(PlanningContext context, PlannedPath globalPath, ObstacleRoute missing, long worldRevision)
    {
        var at = _waitingAt ??= context.VehicleState.Position;
        var stay = context with
        {
            Goal = context.Goal with { TargetPosition = at, PreferredMode = PlanningMode.Hold, PassThrough = false, DesiredCruiseSpeedMps = 0, DesiredArrivalSpeedMps = 0 }
        };
        var path = new DirectGlobalPlanner().PlanGlobal(stay);
        var trajectory = _trajectoryGenerator.GenerateTrajectory(stay, path).Sanitized();
        return new RuntimePlanningSnapshot
        {
            Context = context,
            WorldRevision = worldRevision,
            GlobalPath = globalPath,
            LocalPath = path,
            Trajectory = trajectory,
            TimestampUtc = context.TimestampUtc,
            HasPlan = trajectory.IsValid,
            IsValid = trajectory.IsValid,
            Summary = ObstacleAwareGlobalPlanner.Reason(missing)
        }.Sanitized();
    }

    private PlanningContext BuildContext(
        TaskDefinition task,
        VehicleState state,
        DateTime timestampUtc, RuntimeWorldSnapshot world)
    {
        var worldObjects = world.ActiveObjects;
        var diagnostics = world.Diagnostics;

        return new PlanningContext
        {
            TimestampUtc = timestampUtc == default ? DateTime.UtcNow : timestampUtc,
            VehicleId = ReadString("Runtime:TelemetrySummary:VehicleId", "hydronom-main"),
            VehicleState = state.Sanitized(),
            Goal = BuildGoal(task, state),
            WorldObjects = worldObjects,
            Diagnostics = diagnostics,
            WaterBelowM = WaterBelowM,
            LookAheadMeters = ReadDouble("Planning:LookAheadMeters", 8.0),
            SafetyMarginMeters = ReadDouble("Planning:SafetyMarginMeters", 1.25),
            VehicleRadiusMeters = _hullRadiusM ?? ReadDouble("Planning:VehicleRadiusMeters", 0.75),
            MaxPlanSpeedMps = ReadDouble("Planning:MaxPlanSpeedMps", 1.6),
            MaxTurnRateDegPerSec = ReadDouble("Planning:MaxTurnRateDegPerSec", 90.0),
            Source = "runtime"
        }.Sanitized();
    }

    private PlanningGoal BuildGoal(TaskDefinition task, VehicleState state)
    {
        var target = ResolveTaskTarget(task);

        if (target is null)
            return PlanningGoal.Idle;

        var preferredMode = ResolvePreferredMode(task);

        return new PlanningGoal
        {
            GoalId = ResolveGoalId(task),
            DisplayName = string.IsNullOrWhiteSpace(task.Name) ? "Runtime Task" : task.Name.Trim(),
            PreferredMode = preferredMode,
            TargetPosition = target.Value,
            AcceptanceRadiusMeters = task.Completion.AcceptanceRadiusM > 0 ? task.Completion.AcceptanceRadiusM : ReadDouble("Planning:DefaultAcceptanceRadiusMeters", 1.0),
            // The snapshot of a route already carries its active point as Target.
            PassThrough = ArrivalRule.ProfileAt(task, Math.Max(0, task.Waypoints.FindIndex(p => p == target.Value)), state) == ArrivalProfileKind.FlyThrough,
            DesiredCruiseSpeedMps = ReadDouble("Planning:DesiredCruiseSpeedMps", 1.2),
            DesiredArrivalSpeedMps = ReadDouble("Planning:DesiredArrivalSpeedMps", 0.35),
            PreferredHeadingDeg = double.NaN,
            RequiresHeadingAlignment = true,
            AllowReverse = preferredMode is PlanningMode.Arrival or PlanningMode.Hold,
            Required = true,
            Priority = 0,
            Source = task.IsExternallyCompleted ? "scenario" : "task",
            Reason = task.IsExternallyCompleted
                ? $"SCENARIO_OBJECTIVE:{task.ExternalObjectiveId ?? "unknown"}"
                : "TASK_TARGET"
        }.Sanitized();
    }

    private static Vec3? ResolveTaskTarget(TaskDefinition task)
    {
        if (task.Target is Vec3 directTarget)
            return directTarget;

        if (task.Waypoints.Count > 0)
            return task.Waypoints[0];

        return null;
    }

    private static string ResolveGoalId(TaskDefinition task)
    {
        if (!string.IsNullOrWhiteSpace(task.ExternalObjectiveId))
            return task.ExternalObjectiveId.Trim();

        if (!string.IsNullOrWhiteSpace(task.Name))
            return task.Name.Trim();

        return "runtime-goal";
    }

    // The task says what it wants. Its name and the name of its objective are only labels.
    private static PlanningMode ResolvePreferredMode(TaskDefinition task) =>
        task.IsStationKeeping ? PlanningMode.Hold : task.Kind == TaskKind.FlyThroughGate ? PlanningMode.Corridor : PlanningMode.Navigate;

    private string ReadString(string key, string fallback)
    {
        var raw = _config[key];

        return string.IsNullOrWhiteSpace(raw)
            ? fallback
            : raw.Trim();
    }

    private double ReadDouble(string key, double fallback)
    {
        var raw = _config[key];

        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        return double.TryParse(
            raw,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var value)
            ? value
            : fallback;
    }
}
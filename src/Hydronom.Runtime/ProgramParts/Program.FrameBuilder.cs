using System;
using System.Collections.Generic;
using System.Diagnostics;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.Tasks;
using Hydronom.Runtime.StateRuntime;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;
using Hydronom.Runtime.World.Runtime;

partial class Program
{
    private const double RuntimeWorldObstacleMaxDistanceMeters = 60.0;
    private const double RuntimeWorldObstacleSafetyMarginMeters = 0.35;
    private const double RuntimeWorldObstacleMinRadiusMeters = 0.25;
    private const double RuntimeWorldObstacleMergeDistanceMeters = 0.35;

    /// <summary>Build the simulation observation without treating an expired external feed as clear space.</summary>
    private static RuntimePerceptionSnapshot BuildRuntimeFrame(
        IFrameSource frameSource,
        SimulationControlSnapshot committed,
        RuntimeTaskSnapshot taskSnapshot,
        RuntimeWorldSnapshot worldSnapshot,
        bool devMode,
        bool logVerbose,
        bool externalApplied)
        => BuildRuntimeFrameAt(
            frameSource,
            committed,
            committed.State,
            taskSnapshot,
            worldSnapshot,
            devMode,
            logVerbose,
            externalApplied,
            DateTime.UtcNow,
            Stopwatch.GetTimestamp());

    /// <summary>Build the simulation observation at an explicit deterministic or wall-clock instant.</summary>
    private static RuntimePerceptionSnapshot BuildRuntimeFrameAt(
        IFrameSource frameSource,
        SimulationControlSnapshot committed,
        VehicleState? autonomyState,
        RuntimeTaskSnapshot taskSnapshot,
        RuntimeWorldSnapshot worldSnapshot,
        bool devMode,
        bool logVerbose,
        bool externalApplied,
        DateTime nowUtc,
        long nowTick)
    {
        var taskForFrame = taskSnapshot.Task;
        bool hasFreshFrame = frameSource.TryGetLatestFrame(out var latestFrame) && latestFrame is not null;
        var tcp = frameSource as TcpJsonFrameSource;
        bool externalRequired = tcp?.HasEverReceivedFrame == true;
        double externalMaxAgeMs = tcp?.FreshnessWindow.TotalMilliseconds ?? SimulationActuationGate.MaxControlAgeMs;

        if (!PerceptionValidation.TryEvidence(committed, hasFreshFrame ? latestFrame : null, externalRequired,
                externalMaxAgeMs, nowUtc, nowTick, out var evidence, taskSnapshot.Revision, worldSnapshot.Revision))
            return RuntimePerceptionSnapshot.Unavailable("PERCEPTION_SOURCE_UNAVAILABLE");

        // The autonomy sees obstacles from where it believes to be. The commit only proves that the simulation step is fresh.
        if (autonomyState is not { } state)
            return RuntimePerceptionSnapshot.Unavailable("ESTIMATED_STATE_UNAVAILABLE");
        Vec2? target2D = null;
        if (taskForFrame?.Target is Vec3 tg3Target)
        {
            if (!double.IsFinite(tg3Target.X) || !double.IsFinite(tg3Target.Y) || !double.IsFinite(tg3Target.Z))
                return RuntimePerceptionSnapshot.Unavailable("INVALID_TASK_TARGET");
            target2D = new Vec2(tg3Target.X, tg3Target.Y);
        }

        var obstacles = new List<Obstacle>();

        if (hasFreshFrame && latestFrame is not null && latestFrame.Obstacles is not null)
        {
            obstacles.AddRange(latestFrame.Obstacles);
        }

        var runtimeWorldObstacleCount = AddRuntimeWorldObstacles(
            worldSnapshot,
            state,
            obstacles);

        if (runtimeWorldObstacleCount < 0)
            return RuntimePerceptionSnapshot.Unavailable("INVALID_WORLD_OBSERVATION");

        obstacles = DeduplicateRuntimeFrameObstacles(
            obstacles,
            RuntimeWorldObstacleMergeDistanceMeters);

        var timestampUtc = evidence.ExternalSampleUtc is { } external && external < evidence.StateSampleUtc
            ? external : evidence.StateSampleUtc;

        var frameToUse = new FusedFrame(
            TimestampUtc: timestampUtc,
            Position: new Vec2(state.Position.X, state.Position.Y),
            HeadingDeg: state.Orientation.YawDeg,
            Obstacles: obstacles.AsReadOnly(),
            Target: target2D
        );

        if (devMode && logVerbose)
        {
            string targetText = taskForFrame?.Target is Vec3 tg3Log
                ? $"({tg3Log.X:F1},{tg3Log.Y:F1},{tg3Log.Z:F1})"
                : "none";

            Console.WriteLine(
                $"[SRC] frame: fresh={hasFreshFrame}, obs={obstacles.Count}, " +
                $"worldObs={runtimeWorldObstacleCount}, target={targetText}, extApplied={externalApplied}"
            );
        }

        return PerceptionValidation.ValidFrame(frameToUse)
            ? new RuntimePerceptionSnapshot(frameToUse, evidence, "PERCEPTION_READY")
            : RuntimePerceptionSnapshot.Unavailable("INVALID_ANALYSIS_FRAME");
    }

    /// <summary>
    /// The vehicle sees an obstacle that no object of the world covers, so the planned route does not know it. Comparing only the numbers of
    /// obstacles hid a new one behind an old one that was out of sight.
    /// </summary>
    internal static bool HasUnmappedObstacle(FusedFrame? frame, IReadOnlyList<Hydronom.Core.World.Models.HydronomWorldObject> known) =>
        frame?.Obstacles.Any(seen => !known.Any(o => (o.IsBlocking || o.IsObstacleLike) &&
            Vec2.Distance(seen.Position, new Vec2(o.X, o.Y)) + seen.RadiusM <=
            ResolveRuntimeWorldObstacleRadius(o.Radius, o.Width, o.Height) + RuntimeWorldObstacleMergeDistanceMeters)) ?? false;

    /// <summary>
    /// RuntimeWorldModel içindeki aktif engelleri analiz frame'ine aktarır.
    /// Bu metot fiziksel collision çözmez; sadece analiz/karar modülünün engeli görmesini sağlar.
    /// </summary>
    private static int AddRuntimeWorldObstacles(
        RuntimeWorldSnapshot worldSnapshot,
        VehicleState state,
        List<Obstacle> output)
    {
        var activeObjects = worldSnapshot.ActiveObjects;

        if (activeObjects.Count == 0)
            return 0;

        var added = 0;
        var vehicleX = state.Position.X;
        var vehicleY = state.Position.Y;

        foreach (var obj in activeObjects)
        {
            if (!obj.IsBlocking && !obj.IsObstacleLike)
                continue;

            var dx = obj.X - vehicleX;
            var dy = obj.Y - vehicleY;
            var distance = Math.Sqrt(dx * dx + dy * dy);

            if (!double.IsFinite(distance) || !double.IsFinite(obj.Radius) || !double.IsFinite(obj.Width) ||
                !double.IsFinite(obj.Height) || obj.Radius < 0 || obj.Width < 0 || obj.Height < 0)
                return -1;
            if (distance > RuntimeWorldObstacleMaxDistanceMeters)
                continue;
            if (output.Count >= PerceptionValidation.MaxObstacleCount)
                return -1;

            var radius = ResolveRuntimeWorldObstacleRadius(obj.Radius, obj.Width, obj.Height);

            output.Add(new Obstacle(
                Position: new Vec2(obj.X, obj.Y),
                RadiusM: radius));

            added++;
        }

        return added;
    }

    /// <summary>
    /// World object boyutlarından analiz için güvenli obstacle yarıçapı üretir.
    /// Duba gibi küçük nesnelerde safety margin eklenir ki araç dubanın içinden geçmesin.
    /// </summary>
    private static double ResolveRuntimeWorldObstacleRadius(
        double radius,
        double width,
        double height)
    {
        var sizeBasedRadius = Math.Max(
            Math.Max(radius, width > 0.0 ? width * 0.5 : 0.0),
            height > 0.0 ? height * 0.5 : 0.0);

        if (!double.IsFinite(sizeBasedRadius) || sizeBasedRadius <= 0.0)
            sizeBasedRadius = RuntimeWorldObstacleMinRadiusMeters;

        sizeBasedRadius = Math.Max(sizeBasedRadius, RuntimeWorldObstacleMinRadiusMeters);

        return sizeBasedRadius + RuntimeWorldObstacleSafetyMarginMeters;
    }

    /// <summary>
    /// Aynı engelin hem external TCP frame'den hem de RuntimeWorldModel'dan gelmesi durumunda çift sayımı azaltır.
    /// </summary>
    private static List<Obstacle> DeduplicateRuntimeFrameObstacles(
        List<Obstacle> src,
        double mergeDistance)
    {
        if (src.Count <= 1)
            return src;

        var result = new List<Obstacle>();

        foreach (var obstacle in src)
        {
            var merged = false;

            for (var i = 0; i < result.Count; i++)
            {
                var existing = result[i];

                var dx = obstacle.Position.X - existing.Position.X;
                var dy = obstacle.Position.Y - existing.Position.Y;
                var distance = Math.Sqrt(dx * dx + dy * dy);

                if (distance > mergeDistance)
                    continue;

                var mergedX = (obstacle.Position.X + existing.Position.X) * 0.5;
                var mergedY = (obstacle.Position.Y + existing.Position.Y) * 0.5;
                var mergedRadius = Math.Max(obstacle.RadiusM, existing.RadiusM) + distance * 0.5;

                result[i] = new Obstacle(
                    Position: new Vec2(mergedX, mergedY),
                    RadiusM: mergedRadius);

                merged = true;
                break;
            }

            if (!merged)
                result.Add(obstacle);
        }

        return result;
    }

    /// <summary>
    /// Aktif task'a göre hedef telemetri bilgisini üretir.
    /// Log ve heartbeat tarafında kullanılır.
    /// </summary>
    private static TargetTelemetrySnapshot BuildTargetTelemetrySnapshot(
        ITaskManager tasks,
        VehicleState? autonomyState)
    {
        double distToTarget = double.NaN;
        double deltaHeadDeg = double.NaN;

        if (tasks.CurrentTask?.Target is Vec3 tg3Telemetry && autonomyState is { } state)
        {
            var dxT = tg3Telemetry.X - state.Position.X;
            var dyT = tg3Telemetry.Y - state.Position.Y;
            var dzT = tg3Telemetry.Z - state.Position.Z;

            distToTarget = Math.Sqrt(dxT * dxT + dyT * dyT + dzT * dzT);

            var targetHeadingDeg = Math.Atan2(dyT, dxT) * 180.0 / Math.PI;
            deltaHeadDeg = NormalizeAngleDeg(targetHeadingDeg - state.Orientation.YawDeg);
        }

        var taskInfoInline = DescribeTaskInline(tasks.CurrentTask);

        AdvancedTaskReport taskReport = AdvancedTaskReport.Empty;
        if (tasks is RuntimeTaskAuthority authority)
            taskReport = authority.LastReport;
        else if (tasks is AdvancedTaskManager advancedTaskManager)
            taskReport = advancedTaskManager.LastReport;

        return new TargetTelemetrySnapshot(
            DistanceToTargetM: distToTarget,
            DeltaHeadingDeg: deltaHeadDeg,
            TaskInfoInline: taskInfoInline,
            TaskReport: taskReport
        );
    }

    /// <summary>
    /// Task değişimini algılar ve sadece değiştiğinde detaylı task logu basar.
    /// </summary>
    private static void LogTaskChangeIfNeeded(
        ITaskManager tasks,
        ref LoopRuntimeState loopState)
    {
        var taskSignature = BuildTaskSignature(tasks.CurrentTask);

        if (!string.Equals(loopState.LastTaskSignature, taskSignature, StringComparison.Ordinal))
        {
            LogTaskState(tasks.CurrentTask);
            loopState.LastTaskSignature = taskSignature;
        }
    }
}
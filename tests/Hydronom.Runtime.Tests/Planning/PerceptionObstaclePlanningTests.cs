using System;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Dynamic;
using Hydronom.Core.Planning.Planners;
using Hydronom.Core.Time;
using Hydronom.Runtime.World.Runtime;
using Xunit;

namespace Hydronom.Runtime.Tests.Planning;

public sealed class PerceptionObstaclePlanningTests
{
    private static readonly DateTime EpochUtc = new(2026, 9, 5, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>Something that moved when it was last seen stays an obstacle where it was. Nobody predicts for ever where it goes.</summary>
    [Fact]
    public void ExpiredObservation_KeepsItsPlaceButNotItsMotion()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var world = new RuntimeWorldModel(clock);
        world.UpsertDynamicSensorObstacle(new DynamicObstacleEntry("echo", new Vec3(0, 60, 0), 3.5, 0.4, ObstacleObservationSource.ExternalTrack, EpochUtc, EpochUtc.AddSeconds(6), 0.9, new Vec3(0, -9, 0)));
        Assert.Equal(-9, world.Capture().ActiveObjects.Single(o => o.Id == "echo").VelocityY);
        clock.AdvanceTo(EpochUtc.AddSeconds(8));
        var old = world.Capture().ActiveObjects.Single(o => o.Id == "echo");
        Assert.True(old.BlocksWay);
        Assert.Equal((0.0, 0.0, 60.0), (old.VelocityX, old.VelocityY, old.PositionAt(EpochUtc.AddSeconds(300)).Y));
    }

    [Fact]
    public void HydF05_03_DynamicObstacleDetour_ExpiredRemainsUnknownUntilFreshClear_AndWorldRevisionUpdates()
    {
        var clock = new DeterministicSimulationClock(EpochUtc, TimeSpan.FromMilliseconds(100));
        var world = new RuntimeWorldModel(clock);
        long rev0 = world.Capture().Revision;

        // 1. Place an unknown LiDAR-observed dynamic obstacle squarely on the direct path (0,0,0) -> (10,0,0)
        world.UpsertDynamicSensorObstacle(new DynamicObstacleEntry(
            ObstacleId: "dyn_buoy_01",
            PositionWorldM: new Vec3(5.0, 0.0, 0.0),
            RadiusM: 0.8,
            UncertaintyRadiusM: 0.2,
            ObservationSource: ObstacleObservationSource.Lidar,
            ObservedUtc: EpochUtc,
            ExpiresUtc: EpochUtc.AddSeconds(3.0),
            Confidence: 0.92));

        Assert.True(world.Capture().Revision > rev0, "Dynamic obstacle upsert must advance RuntimeWorldModel revision.");

        const double vehRadius = 0.5;
        const double safetyMargin = 0.4;

        // Active dynamic obstacle -> safe detour with clearance > safetyMargin and explicit reason codes
        var activePlan = PerceptionAware3DPlanner.Plan(
            world.DynamicObstacleMap,
            new PerceptionPlanRequest(Vec3.Zero, new Vec3(10.0, 0.0, 0.0), vehRadius, safetyMargin, EpochUtc.AddSeconds(1.0)));

        Assert.True(activePlan.Feasible);
        Assert.True(activePlan.DetourApplied);
        Assert.True(activePlan.MinClearanceM > safetyMargin, $"Expected clearance > {safetyMargin}m, got {activePlan.MinClearanceM:F3}m.");
        Assert.Contains("DYNAMIC_OBSTACLE_DETOUR", activePlan.ReasonCodes);

        // 2. CRITICAL V2.1 INVARIANT: After ExpiresUtc passes with NO new observation,
        //    the obstacle is treated as UnknownExpired — NEVER silently assumed free space!
        var expiredTime = EpochUtc.AddSeconds(5.0);
        Assert.Equal(DynamicObstacleLifecycleState.UnknownExpired, world.DynamicObstacleMap.GetDynamicState("dyn_buoy_01", expiredTime));

        var expiredPlan = PerceptionAware3DPlanner.Plan(
            world.DynamicObstacleMap,
            new PerceptionPlanRequest(Vec3.Zero, new Vec3(10.0, 0.0, 0.0), vehRadius, safetyMargin, expiredTime));

        Assert.True(expiredPlan.Feasible);
        Assert.True(expiredPlan.DetourApplied, "Expired obstacle MUST NOT be assumed free without a new observation!");
        Assert.True(expiredPlan.AvoidedUnknownExpiredHazard);
        Assert.True(expiredPlan.MinClearanceM > safetyMargin);
        Assert.Contains("UNKNOWN_EXPIRED_OBSTACLE_AVOIDED", expiredPlan.ReasonCodes);

        // 3. Fresh confirming sensor sweep observes the corridor empty -> safe replan back to direct path!
        var clearTime = EpochUtc.AddSeconds(6.0);
        long revBeforeClear = world.Capture().Revision;
        int cleared = world.ConfirmSensorClearedRegion(new Vec3(5.0, 0.0, 0.0), 2.5, ObstacleObservationSource.Lidar, clearTime);
        Assert.Equal(1, cleared);
        Assert.True(world.Capture().Revision > revBeforeClear);
        Assert.Equal(DynamicObstacleLifecycleState.ClearedByFreshObservation, world.DynamicObstacleMap.GetDynamicState("dyn_buoy_01", clearTime));

        var directAfterClear = PerceptionAware3DPlanner.Plan(
            world.DynamicObstacleMap,
            new PerceptionPlanRequest(Vec3.Zero, new Vec3(10.0, 0.0, 0.0), vehRadius, safetyMargin, clearTime));

        Assert.True(directAfterClear.Feasible);
        Assert.False(directAfterClear.DetourApplied);
        Assert.Contains("DIRECT_CORRIDOR_CLEAR", directAfterClear.ReasonCodes);
    }

    [Fact]
    public void HydF05_03_Underwater3DDepthTracking_AvoidsMidWaterObstacleIn3D_AndNeverClearsStaticChartObstacles()
    {
        var map = new PerceptionObstacleMap();
        // Wide static horizontal barrier at depth Z = -2.0 m that forces a 3D vertical dive/climb detour!
        map.UpsertStaticObstacle(new StaticObstacleEntry("net_left", new Vec3(5.0, -2.0, -2.0), 1.6));
        map.UpsertStaticObstacle(new StaticObstacleEntry("net_center", new Vec3(5.0, 0.0, -2.0), 1.6));
        map.UpsertStaticObstacle(new StaticObstacleEntry("net_right", new Vec3(5.0, 2.0, -2.0), 1.6));

        // Fresh sensor sweep MUST NOT erase static charted obstacles!
        Assert.Equal(0, map.RecordClearingObservation(new Vec3(5.0, 0.0, -2.0), 5.0, ObstacleObservationSource.Sonar, EpochUtc));

        var plan3D = PerceptionAware3DPlanner.Plan(
            map,
            new PerceptionPlanRequest(
                StartWorldM: new Vec3(0.0, 0.0, -1.5),
                GoalWorldM: new Vec3(10.0, 0.0, -2.5),
                VehicleRadiusM: 0.35,
                SafetyMarginM: 0.35,
                EvaluationUtc: EpochUtc,
                Allow3DVerticalDetour: true,
                MinAltitudeOrDepthZM: -15.0,
                MaxAltitudeOrDepthZM: -0.2));

        Assert.True(plan3D.Feasible, plan3D.Summary);
        Assert.True(plan3D.DetourApplied);
        Assert.True(plan3D.MinClearanceM > 0.35, $"3D clearance violated: {plan3D.MinClearanceM:F3}m");
        Assert.Contains("DEPTH_3D_PROFILE_TRACKING", plan3D.ReasonCodes);
        Assert.Equal(-2.5, plan3D.WaypointsWorldM[^1].Z, 6);
    }
}

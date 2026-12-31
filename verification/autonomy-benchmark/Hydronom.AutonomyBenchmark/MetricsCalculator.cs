namespace Hydronom.AutonomyBenchmark;

public static class MetricsCalculator
{
    public const double StallSpeedMps = 0.05;
    public const double HoldIntentSpeedMps = 0.12;

    public static MetricSet Compute(
        ScenarioDefinition scenario,
        VehicleCapability vehicle,
        IReadOnlyList<TickSample> ticks,
        ProductionSummary? production,
        IReadOnlyList<ObstacleSpec> obstacles)
    {
        var metrics = new MetricSet();
        if (ticks.Count == 0)
            return metrics;

        var last = ticks[^1];
        var goal = ResolveGoal(scenario, vehicle);
        metrics.FinalPositionErrorM = DistanceToGoal(last, goal, vehicle);
        metrics.FinalVelocityMps = Speed(last);

        if (obstacles.Count > 0)
        {
            double? minClear = null;
            int collisions = 0;
            bool inCollision = false;
            foreach (var tick in ticks)
            {
                if (tick.PosX is null || tick.PosY is null)
                    continue;
                double nearest = double.PositiveInfinity;
                foreach (var obs in ObstaclePose(obs: null, obstacles, tick.SimTimeSec))
                {
                    double d = Math.Sqrt(Sq(tick.PosX.Value - obs.X) + Sq(tick.PosY.Value - obs.Y));
                    double clear = d - vehicle.CollisionRadiusM - obs.RadiusM;
                    if (clear < nearest) nearest = clear;
                }
                if (double.IsFinite(nearest))
                    minClear = minClear is null ? nearest : Math.Min(minClear.Value, nearest);
                bool hit = nearest < 0;
                if (hit && !inCollision) collisions++;
                inCollision = hit;
            }
            metrics.MinimumClearanceM = minClear;
            metrics.CollisionCount = collisions;
        }
        else
        {
            metrics.MinimumClearanceM = null;
            metrics.CollisionCount = 0;
        }

        metrics.GroundingCount = MeasureGrounding(vehicle, ticks);

        double path = 0;
        TickSample? prev = null;
        foreach (var tick in ticks)
        {
            if (prev is not null && tick.PosX is not null && prev.PosX is not null && tick.PosY is not null && prev.PosY is not null)
            {
                double dz = (tick.PosZ ?? 0) - (prev.PosZ ?? 0);
                path += Math.Sqrt(Sq(tick.PosX.Value - prev.PosX.Value) + Sq(tick.PosY.Value - prev.PosY.Value) + Sq(dz));
            }
            prev = tick;
        }
        double straight = StraightLineMission(scenario, vehicle);
        metrics.PathEfficiency = path > 1e-6 && straight > 1e-6 ? straight / path : null;

        metrics.CrossTrackErrorM = MeanCrossTrack(ticks, goal);

        double energy = 0;
        bool anyEnergy = false;
        foreach (var tick in ticks)
        {
            if (tick.EnergyStepWh is { } e)
            {
                energy += e;
                anyEnergy = true;
            }
        }
        metrics.EnergyConsumptionWh = anyEnergy ? energy : production?.EnergyConsumedWh;

        metrics.ReplanningCount = CountReplans(ticks);
        metrics.UnnecessaryHoldSec = MeasureUnnecessaryHold(ticks, goal, vehicle);
        metrics.StalledDurationSec = MeasureStall(ticks, goal, vehicle);
        metrics.RecoveryTimeSec = MeasureRecovery(scenario, ticks);
        return metrics;
    }

    public static WaypointSpec ResolveGoal(ScenarioDefinition scenario, VehicleCapability vehicle)
    {
        if (vehicle.IsAerial && scenario.AerialWaypoints is { Count: > 0 })
            return scenario.AerialWaypoints[^1];
        return scenario.Mission.Waypoints[^1];
    }

    public static IReadOnlyList<WaypointSpec> ResolveWaypoints(ScenarioDefinition scenario, VehicleCapability vehicle)
    {
        if (vehicle.IsAerial && scenario.AerialWaypoints is { Count: > 0 })
            return scenario.AerialWaypoints;
        return scenario.Mission.Waypoints;
    }

    private static double? DistanceToGoal(TickSample tick, WaypointSpec goal, VehicleCapability vehicle)
    {
        if (tick.PosX is null || tick.PosY is null || tick.PosZ is null)
            return null;
        if (vehicle.HasVertical && Math.Abs(goal.X) < 1e-9 && Math.Abs(goal.Y) < 1e-9)
            return Math.Abs(tick.PosZ.Value - goal.Z);
        double dz = vehicle.HasVertical ? tick.PosZ.Value - goal.Z : 0;
        return Math.Sqrt(Sq(tick.PosX.Value - goal.X) + Sq(tick.PosY.Value - goal.Y) + Sq(dz));
    }

    public static double? Speed(TickSample tick)
    {
        if (tick.VelX is null || tick.VelY is null || tick.VelZ is null)
            return null;
        return Math.Sqrt(Sq(tick.VelX.Value) + Sq(tick.VelY.Value) + Sq(tick.VelZ.Value));
    }

    private static int? MeasureGrounding(VehicleCapability vehicle, IReadOnlyList<TickSample> ticks)
    {
        if (vehicle.IsGround || (vehicle.IsWater && !vehicle.HasVertical && !vehicle.IsAerial))
        {
            // Surface and ground SIL plants clamp Z; grounding is not an independent observable here.
            return null;
        }

        int count = 0;
        bool inside = false;
        foreach (var tick in ticks)
        {
            if (tick.PosZ is null) continue;
            bool grounded;
            if (vehicle.IsAerial)
                grounded = tick.SimTimeSec > 2.0 && tick.PosZ.Value <= 0.20;
            else
                grounded = tick.PosZ.Value <= -2.0 + vehicle.CollisionRadiusM;
            if (grounded && !inside) count++;
            inside = grounded;
        }
        return count;
    }

    private static double StraightLineMission(ScenarioDefinition scenario, VehicleCapability vehicle)
    {
        var wps = ResolveWaypoints(scenario, vehicle);
        double x = 0, y = 0, z = 0, len = 0;
        foreach (var wp in wps)
        {
            len += Math.Sqrt(Sq(wp.X - x) + Sq(wp.Y - y) + Sq(wp.Z - z));
            x = wp.X; y = wp.Y; z = wp.Z;
        }
        return len;
    }

    private static double? MeanCrossTrack(IReadOnlyList<TickSample> ticks, WaypointSpec goal)
    {
        double glen = Math.Sqrt(Sq(goal.X) + Sq(goal.Y));
        if (glen < 0.25)
            return null;
        double sum = 0;
        int n = 0;
        foreach (var tick in ticks)
        {
            if (tick.PosX is null || tick.PosY is null) continue;
            double xte = Math.Abs(tick.PosX.Value * goal.Y - tick.PosY.Value * goal.X) / glen;
            sum += xte;
            n++;
        }
        return n == 0 ? null : sum / n;
    }

    private static int CountReplans(IReadOnlyList<TickSample> ticks)
    {
        int count = 0;
        bool active = false;
        foreach (var tick in ticks)
        {
            bool now = tick.ConsumedIntentKind.Contains("Avoid", StringComparison.OrdinalIgnoreCase)
                || tick.ConsumedIntentReason.Contains("detour", StringComparison.OrdinalIgnoreCase)
                || tick.ConsumedIntentReason.Contains("bypass", StringComparison.OrdinalIgnoreCase)
                || tick.ConsumedIntentReason.Contains("ESCAPE", StringComparison.OrdinalIgnoreCase)
                || tick.ConsumedIntentReason.Contains("REPLAN", StringComparison.OrdinalIgnoreCase);
            if (now && !active) count++;
            active = now;
        }
        return count;
    }

    private static double MeasureUnnecessaryHold(IReadOnlyList<TickSample> ticks, WaypointSpec goal, VehicleCapability vehicle)
    {
        double sec = 0;
        for (int i = 1; i < ticks.Count; i++)
        {
            var tick = ticks[i];
            double dt = Math.Max(0, tick.SimTimeSec - ticks[i - 1].SimTimeSec);
            bool hold = tick.ConsumedIntentKind.Contains("Hold", StringComparison.OrdinalIgnoreCase);
            double? err = DistanceToGoal(tick, goal, vehicle);
            if (hold && err is > 1.5)
                sec += dt;
        }
        return sec;
    }

    private static double MeasureStall(IReadOnlyList<TickSample> ticks, WaypointSpec goal, VehicleCapability vehicle)
    {
        double sec = 0;
        for (int i = 1; i < ticks.Count; i++)
        {
            var tick = ticks[i];
            double dt = Math.Max(0, tick.SimTimeSec - ticks[i - 1].SimTimeSec);
            double? spd = Speed(tick);
            double? err = DistanceToGoal(tick, goal, vehicle);
            if (spd is <= StallSpeedMps && err is > 1.5 && tick.SimTimeSec > 2.0)
                sec += dt;
        }
        return sec;
    }

    private static double? MeasureRecovery(ScenarioDefinition scenario, IReadOnlyList<TickSample> ticks)
    {
        bool disturbed = scenario.Family is 6 or 7 or 9 or 12 or 14
            || scenario.Environment.CurrentOscillationAmpMps > 0
            || scenario.Faults?.GpsStaticLoss == true
            || scenario.Mission.AbortAtTick >= 0;
        if (!disturbed)
            return null;

        double onset = scenario.Mission.AbortAtTick >= 0
            ? scenario.Mission.AbortAtTick * 0.05
            : 0.0;
        TickSample? first = ticks.FirstOrDefault(t => t.SimTimeSec + 1e-9 >= onset);
        if (first is null)
            return null;

        if (scenario.Mission.AbortAtTick >= 0)
        {
            foreach (var tick in ticks.Where(t => t.SimTimeSec >= onset))
            {
                if (Speed(tick) is <= 0.35)
                    return tick.SimTimeSec - onset;
            }
            return null;
        }

        foreach (var tick in ticks)
        {
            if (tick.SimTimeSec < 1.0) continue;
            if (tick.PosY is { } y && Math.Abs(y) <= 1.0 && Speed(tick) is > 0.1)
                return tick.SimTimeSec;
        }
        return null;
    }

    private static IEnumerable<ObstacleSpec> ObstaclePose(ObstacleSpec? obs, IReadOnlyList<ObstacleSpec> obstacles, double t)
    {
        foreach (var o in obstacles)
        {
            yield return new ObstacleSpec
            {
                Id = o.Id,
                X = o.X + (o.VelocityXMps ?? 0) * t,
                Y = o.Y + (o.VelocityYMps ?? 0) * t,
                Z = o.Z,
                RadiusM = o.RadiusM,
                VelocityXMps = o.VelocityXMps,
                VelocityYMps = o.VelocityYMps
            };
        }
    }

    private static double Sq(double v) => v * v;
}

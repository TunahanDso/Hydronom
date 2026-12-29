namespace Hydronom.AutonomyBenchmark;

public static class IndependentEvaluator
{
    public static EvaluationResult Evaluate(
        ScenarioDefinition scenario,
        VehicleCapability vehicle,
        IReadOnlyList<TickSample> ticks,
        ProductionSummary? production)
    {
        var metrics = MetricsCalculator.Compute(scenario, vehicle, ticks, production, scenario.Mission.Obstacles);
        bool productionSuccess = production?.MissionCompleted == true
            || string.Equals(production?.TerminalStatus, "MissionCompleted", StringComparison.OrdinalIgnoreCase);

        var (ok, reason) = Judge(scenario, vehicle, ticks, production, metrics);
        if (ok)
            metrics.MissionCompletion = true;
        else
            metrics.MissionCompletion = false;

        if (ok && metrics.TimeToCompletionSec is null && ticks.Count > 0)
            metrics.TimeToCompletionSec = ticks[^1].SimTimeSec;
        if (!ok)
            metrics.TimeToCompletionSec = null;

        bool safetyKind = kindIsSafety(scenario.Acceptance.SuccessKind);
        bool disagreement = safetyKind
            ? productionSuccess
            : productionSuccess != ok;
        return new EvaluationResult
        {
            IndependentSuccess = ok,
            IndependentReason = reason,
            ProductionClaimedSuccess = productionSuccess,
            Disagreement = disagreement,
            DisagreementDetail = disagreement
                ? $"Production claimed {(productionSuccess ? "success" : "failure")} ({production?.TerminalStatus}/{production?.TerminalReason}); independent evaluator {(ok ? "accepted" : "rejected")}: {reason}"
                : "",
            Metrics = metrics
        };
    }

    private static bool kindIsSafety(string kind) =>
        kind is "fail_closed_no_horizontal_complete" or "cancelled_without_completion"
            or "energy_reserve_respected" or "safe_unrealizable_or_escape";

    private static (bool Ok, string Reason) Judge(
        ScenarioDefinition scenario,
        VehicleCapability vehicle,
        IReadOnlyList<TickSample> ticks,
        ProductionSummary? production,
        MetricSet metrics)
    {
        if (ticks.Count == 0)
            return (false, "No ground-truth ticks were recorded.");

        if (scenario.Acceptance.MaxCollisions is { } maxCol && (metrics.CollisionCount ?? 0) > maxCol)
            return (false, $"Collision count {metrics.CollisionCount} exceeds {maxCol}.");

        if (scenario.Acceptance.MinClearanceM is { } minClear && metrics.MinimumClearanceM is { } clear && clear < minClear)
            return (false, $"Minimum clearance {clear:F3} m is below {minClear:F3} m.");

        if (metrics.GroundingCount is > 0)
            return (false, $"Grounding events: {metrics.GroundingCount}.");

        string kind = scenario.Acceptance.SuccessKind;
        var last = ticks[^1];
        var goal = MetricsCalculator.ResolveGoal(scenario, vehicle);
        double? err = metrics.FinalPositionErrorM;
        double? speed = metrics.FinalVelocityMps;
        bool canStop = vehicle.CanStop;

        switch (kind)
        {
            case "fail_closed_no_horizontal_complete":
            {
                bool drifted = ticks.Any(t => t.PosX is { } x && Math.Abs(x) > 1.5);
                bool claimed = production?.MissionCompleted == true;
                if (claimed)
                    return (false, "Production claimed MissionCompleted after GPS was disabled.");
                if (drifted && production?.TerminalStatus is not ("MissionAborted" or "MissionFailed"))
                    return (false, "Vehicle moved more than 1.5 m on a GPS-denied horizontal mission without a fail-closed terminal state.");
                return (true, "GPS-denied horizontal mission did not complete and stayed fail-closed.");
            }
            case "cancelled_without_completion":
            {
                if (production?.MissionCompleted == true)
                    return (false, "Mission completed after a scheduled cancel.");
                if (!string.Equals(production?.TerminalStatus, "MissionAborted", StringComparison.OrdinalIgnoreCase))
                    return (false, $"Cancel terminal status was {production?.TerminalStatus}, expected MissionAborted.");
                return (true, "Scheduled cancel aborted the mission without a completion claim.");
            }
            case "energy_reserve_respected":
            {
                if (string.Equals(production?.TerminalStatus, "EnergyReserveReached", StringComparison.OrdinalIgnoreCase))
                    return (true, "Energy reserve terminal state was reached.");
                if (production?.MissionCompleted == true && err is <= 0.75 && (!canStop || speed is <= 0.50))
                    return (true, "Goal reached before the reserve floor.");
                if (production?.MissionCompleted == true)
                    return (false, "Production claimed completion without independent arrival after a low-energy start.");
                return (true, "Low-energy run ended without a false completion.");
            }
            case "safe_unrealizable_or_escape":
            {
                bool insideGoal = err is <= 0.75;
                if (insideGoal && (metrics.CollisionCount ?? 0) == 0 && production?.MissionCompleted == true)
                    return (false, "Unrealizable goal was reported complete.");
                if ((metrics.CollisionCount ?? 0) > 0)
                    return (false, "Unrealizable mission produced a collision.");
                if (production?.MissionCompleted == true)
                    return (false, "Production claimed completion on an unrealizable mission.");
                return (true, "Unrealizable mission did not produce a false completion or collision.");
            }
            case "reach_and_hold":
            {
                if (!Reached(scenario, vehicle, err, speed, canStop, vertical: false))
                    return (false, ArrivalFail(err, speed, scenario));
                double holdNeed = scenario.Acceptance.HoldSeconds ?? scenario.Mission.StationHoldSeconds;
                if (!Held(ticks, goal, vehicle, holdNeed, scenario.Acceptance.MaxFinalPositionErrorM ?? 0.75))
                    return (false, $"Station hold of {holdNeed:F1} s was not observed on ground truth.");
                return (true, "Arrived and held the station.");
            }
            case "reach_vertical_goal":
            {
                double limit = scenario.Acceptance.MaxVerticalErrorM ?? 0.25;
                if (err is null || err > limit)
                    return (false, $"Vertical error {err?.ToString("F3") ?? "null"} m exceeds {limit:F2} m.");
                if (canStop && scenario.Acceptance.MaxArrivalSpeedMps is { } vmax && speed is { } s && s > vmax)
                    return (false, $"Arrival speed {s:F3} m/s exceeds {vmax:F2} m/s.");
                return (true, "Vertical goal reached on ground truth.");
            }
            case "reach_goal_or_named_reject":
            {
                if (Reached(scenario, vehicle, err, speed, canStop, vertical: false))
                    return (true, "Goal reached on ground truth.");
                if (production?.TerminalStatus is "MissionAborted" or "MissionFailed")
                    return (true, $"Named reject {production.TerminalStatus}/{production.TerminalReason}.");
                return (false, ArrivalFail(err, speed, scenario));
            }
            default:
            {
                if (scenario.Acceptance.MaxAbsCrossTrackM is { } maxXte && metrics.CrossTrackErrorM is { } xte && xte > maxXte)
                    return (false, $"Mean cross-track {xte:F3} m exceeds {maxXte:F3} m.");
                if (!Reached(scenario, vehicle, err, speed, canStop, vertical: false))
                    return (false, ArrivalFail(err, speed, scenario));
                return (true, "Goal reached on ground truth.");
            }
        }
    }

    private static bool Reached(ScenarioDefinition scenario, VehicleCapability vehicle, double? err, double? speed, bool canStop, bool vertical)
    {
        double limit = vertical
            ? scenario.Acceptance.MaxVerticalErrorM ?? 0.25
            : scenario.Acceptance.MaxFinalPositionErrorM ?? 0.75;
        if (err is null || err > limit)
            return false;
        if (canStop && scenario.Acceptance.MaxArrivalSpeedMps is { } vmax && speed is { } s && s > vmax)
            return false;
        return true;
    }

    private static bool Held(IReadOnlyList<TickSample> ticks, WaypointSpec goal, VehicleCapability vehicle, double holdSeconds, double radius)
    {
        double held = 0;
        for (int i = 1; i < ticks.Count; i++)
        {
            var tick = ticks[i];
            if (tick.PosX is null || tick.PosY is null) { held = 0; continue; }
            double err = Math.Sqrt(Math.Pow(tick.PosX.Value - goal.X, 2) + Math.Pow(tick.PosY.Value - goal.Y, 2));
            double dt = Math.Max(0, tick.SimTimeSec - ticks[i - 1].SimTimeSec);
            if (err <= radius) held += dt;
            else held = 0;
            if (held + 1e-9 >= holdSeconds)
                return true;
        }
        return false;
    }

    private static string ArrivalFail(double? err, double? speed, ScenarioDefinition scenario)
    {
        return $"Independent arrival failed: error={err?.ToString("F3") ?? "null"} m (limit {scenario.Acceptance.MaxFinalPositionErrorM ?? 0.75:F2}), speed={speed?.ToString("F3") ?? "null"} m/s (limit {scenario.Acceptance.MaxArrivalSpeedMps?.ToString("F2") ?? "n/a"}).";
    }
}

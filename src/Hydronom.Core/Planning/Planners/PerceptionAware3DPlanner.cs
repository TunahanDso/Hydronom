using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Dynamic;

namespace Hydronom.Core.Planning.Planners;

public sealed record PerceptionPlanRequest(
    Vec3 StartWorldM,
    Vec3 GoalWorldM,
    double VehicleRadiusM,
    double SafetyMarginM,
    DateTime EvaluationUtc,
    bool Allow3DVerticalDetour = false,
    double MinAltitudeOrDepthZM = -50.0,
    double MaxAltitudeOrDepthZM = 0.0)
{
    public void Validate()
    {
        if (!IsFinite(StartWorldM) || !IsFinite(GoalWorldM))
            throw new ArgumentException("Start and Goal must be finite.");
        if (!double.IsFinite(VehicleRadiusM) || VehicleRadiusM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(VehicleRadiusM));
        if (!double.IsFinite(SafetyMarginM) || SafetyMarginM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(SafetyMarginM));
        if (EvaluationUtc == default || EvaluationUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("EvaluationUtc must be valid UTC.", nameof(EvaluationUtc));
        if (!double.IsFinite(MinAltitudeOrDepthZM) || !double.IsFinite(MaxAltitudeOrDepthZM) || MinAltitudeOrDepthZM > MaxAltitudeOrDepthZM)
            throw new ArgumentOutOfRangeException(nameof(MinAltitudeOrDepthZM));
    }

    private static bool IsFinite(Vec3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}

public sealed record PerceptionPlanResult(
    bool Feasible,
    IReadOnlyList<Vec3> WaypointsWorldM,
    double MinClearanceM,
    double PathLengthM,
    bool DetourApplied,
    bool AvoidedUnknownExpiredHazard,
    IReadOnlyList<string> ReasonCodes,
    string Summary);

/// <summary>
/// Deterministic 2D/3D perception-fed obstacle-avoidance planner consuming <see cref="PerceptionObstacleMap"/>.
/// Guarantees clearance > safetyMargin across static, active dynamic, and unknown-expired hazards,
/// supports 3D depth/altitude corridors, and emits auditable reason codes (HYD-F05-03).
/// </summary>
public static class PerceptionAware3DPlanner
{
    public static PerceptionPlanResult Plan(PerceptionObstacleMap map, PerceptionPlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        var hazards = map.GetBlockingHazards(request.EvaluationUtc);
        double requiredBuffer = request.VehicleRadiusM + request.SafetyMarginM;
        var reasonCodes = new List<string>();

        // 1. Evaluate direct path Start -> Goal
        var direct = new[] { request.StartWorldM, request.GoalWorldM };
        double directClearance = ComputePathClearanceM(direct, hazards, request.VehicleRadiusM, out var directBlocking);

        if (directClearance > request.SafetyMarginM)
        {
            reasonCodes.Add("DIRECT_CORRIDOR_CLEAR");
            if (Math.Abs(request.GoalWorldM.Z - request.StartWorldM.Z) > 0.05)
                reasonCodes.Add("DEPTH_3D_PROFILE_TRACKING");

            return new PerceptionPlanResult(
                Feasible: true,
                WaypointsWorldM: direct,
                MinClearanceM: directClearance,
                PathLengthM: ComputePathLengthM(direct),
                DetourApplied: false,
                AvoidedUnknownExpiredHazard: false,
                ReasonCodes: reasonCodes,
                Summary: $"DIRECT_CLEAR clearance={directClearance:F2}m");
        }

        // Direct path is obstructed! Generate deterministic lateral (+/-Y) and (if 3D enabled) vertical (+/-Z) detour candidates.
        bool blockedByUnknownExpired = directBlocking.Any(h => h.LifecycleState == DynamicObstacleLifecycleState.UnknownExpired);
        bool blockedByDynamic = directBlocking.Any(h => !h.IsStatic);

        var seg = request.GoalWorldM - request.StartWorldM;
        double segLen = seg.Length;
        if (segLen < 1e-6)
        {
            return new PerceptionPlanResult(
                Feasible: false,
                WaypointsWorldM: Array.Empty<Vec3>(),
                MinClearanceM: directClearance,
                PathLengthM: 0.0,
                DetourApplied: false,
                AvoidedUnknownExpiredHazard: blockedByUnknownExpired,
                ReasonCodes: new[] { "START_OR_GOAL_INSIDE_OBSTACLE" },
                Summary: "BLOCKED_AT_START_OR_GOAL");
        }

        var dir = seg / segLen;
        var horizDir = new Vec3(dir.X, dir.Y, 0.0);
        var lateralUnit = horizDir.Length > 1e-6
            ? new Vec3(-horizDir.Y / horizDir.Length, horizDir.X / horizDir.Length, 0.0)
            : new Vec3(0.0, 1.0, 0.0);
        var verticalUnit = new Vec3(0.0, 0.0, 1.0);

        // Anchor detour apex near the worst blocking obstacle projection along the path
        var primaryBlocker = directBlocking.OrderBy(h => PointToSegmentDistance(h.PositionWorldM, request.StartWorldM, request.GoalWorldM) - h.EffectiveRadiusM).First();
        double projT = Math.Clamp(Vec3.Dot(primaryBlocker.PositionWorldM - request.StartWorldM, seg) / (segLen * segLen), 0.15, 0.85);
        var anchor = request.StartWorldM + seg * projT;

        double baseOffset = primaryBlocker.EffectiveRadiusM + requiredBuffer + 0.35;
        double[] offsetMultipliers = { 1.0, 1.35, 1.8, 2.5, 3.5 };
        double[] signs = { 1.0, -1.0 };

        PerceptionPlanResult? bestCandidate = null;

        void EvaluateCandidate(Vec3[] waypoints, string detourTag)
        {
            // Enforce Z envelope bounds
            foreach (var wp in waypoints)
            {
                if (wp.Z < request.MinAltitudeOrDepthZM - 1e-6 || wp.Z > request.MaxAltitudeOrDepthZM + 1e-6)
                    return;
            }

            double clearance = ComputePathClearanceM(waypoints, hazards, request.VehicleRadiusM, out _);
            if (clearance <= request.SafetyMarginM)
                return;

            double len = ComputePathLengthM(waypoints);
            if (bestCandidate is null || len < bestCandidate.PathLengthM - 1e-6)
            {
                var codes = new List<string> { detourTag };
                if (blockedByDynamic) codes.Add("DYNAMIC_OBSTACLE_DETOUR");
                if (blockedByUnknownExpired) codes.Add("UNKNOWN_EXPIRED_OBSTACLE_AVOIDED");
                if (Math.Abs(request.GoalWorldM.Z - request.StartWorldM.Z) > 0.05 || detourTag.Contains("3D"))
                    codes.Add("DEPTH_3D_PROFILE_TRACKING");

                bestCandidate = new PerceptionPlanResult(
                    Feasible: true,
                    WaypointsWorldM: waypoints,
                    MinClearanceM: clearance,
                    PathLengthM: len,
                    DetourApplied: true,
                    AvoidedUnknownExpiredHazard: blockedByUnknownExpired,
                    ReasonCodes: codes,
                    Summary: $"{detourTag} clearance={clearance:F2}m len={len:F2}m");
            }
        }

        // Lateral detours (2D + 3D)
        foreach (double mult in offsetMultipliers)
        {
            foreach (double sign in signs)
            {
                double off = baseOffset * mult * sign;
                var mid = anchor + lateralUnit * off;
                var lead = request.StartWorldM + seg * Math.Max(0.05, projT - 0.18) + lateralUnit * (off * 0.85);
                var trail = request.StartWorldM + seg * Math.Min(0.95, projT + 0.18) + lateralUnit * (off * 0.85);
                EvaluateCandidate(new[] { request.StartWorldM, lead, mid, trail, request.GoalWorldM }, "LATERAL_DETOUR_SELECTED");
            }
        }

        // 3D vertical over/under detours when platform supports 3D vertical motion (e.g. UUV/UAV)
        if (request.Allow3DVerticalDetour)
        {
            foreach (double mult in offsetMultipliers)
            {
                foreach (double sign in signs)
                {
                    double off = baseOffset * mult * sign;
                    var mid = anchor + verticalUnit * off;
                    var lead = request.StartWorldM + seg * Math.Max(0.05, projT - 0.18) + verticalUnit * (off * 0.85);
                    var trail = request.StartWorldM + seg * Math.Min(0.95, projT + 0.18) + verticalUnit * (off * 0.85);
                    EvaluateCandidate(new[] { request.StartWorldM, lead, mid, trail, request.GoalWorldM }, "VERTICAL_3D_DETOUR_SELECTED");
                }
            }
        }

        if (bestCandidate is not null)
            return bestCandidate;

        return new PerceptionPlanResult(
            Feasible: false,
            WaypointsWorldM: Array.Empty<Vec3>(),
            MinClearanceM: directClearance,
            PathLengthM: 0.0,
            DetourApplied: false,
            AvoidedUnknownExpiredHazard: blockedByUnknownExpired,
            ReasonCodes: new[] { "CORRIDOR_BLOCKED_NO_SAFE_PATH" },
            Summary: $"NO_SAFE_PATH minClearance={directClearance:F2}m");
    }

    public static double ComputePathClearanceM(
        IReadOnlyList<Vec3> waypoints,
        IReadOnlyList<ResolvedObstacleHazard> hazards,
        double vehicleRadiusM,
        out List<ResolvedObstacleHazard> blockingHazards)
    {
        blockingHazards = new List<ResolvedObstacleHazard>();
        if (hazards.Count == 0 || waypoints.Count < 2)
            return double.PositiveInfinity;

        double minClearance = double.PositiveInfinity;
        var seenBlocked = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < waypoints.Count - 1; i++)
        {
            var a = waypoints[i];
            var b = waypoints[i + 1];
            foreach (var h in hazards)
            {
                double dist = PointToSegmentDistance(h.PositionWorldM, a, b);
                double clearance = dist - (h.EffectiveRadiusM + vehicleRadiusM);
                if (clearance < minClearance)
                    minClearance = clearance;
                if (clearance <= 0.0 || seenBlocked.Contains(h.ObstacleId))
                {
                    if (seenBlocked.Add(h.ObstacleId))
                        blockingHazards.Add(h);
                }
            }
        }

        // Also capture hazards within safety margin even if clearance > 0
        if (blockingHazards.Count == 0)
        {
            foreach (var h in hazards)
            {
                double best = double.PositiveInfinity;
                for (int i = 0; i < waypoints.Count - 1; i++)
                {
                    double c = PointToSegmentDistance(h.PositionWorldM, waypoints[i], waypoints[i + 1]) - (h.EffectiveRadiusM + vehicleRadiusM);
                    if (c < best) best = c;
                }
                if (best <= minClearance + 1e-6)
                    blockingHazards.Add(h);
            }
        }

        return minClearance;
    }

    private static double ComputePathLengthM(IReadOnlyList<Vec3> waypoints)
    {
        double total = 0.0;
        for (int i = 0; i < waypoints.Count - 1; i++)
            total += (waypoints[i + 1] - waypoints[i]).Length;
        return total;
    }

    private static double PointToSegmentDistance(Vec3 p, Vec3 a, Vec3 b)
    {
        var ab = b - a;
        double lenSq = Vec3.Dot(ab, ab);
        if (lenSq <= 1e-18)
            return (p - a).Length;
        double t = Math.Clamp(Vec3.Dot(p - a, ab) / lenSq, 0.0, 1.0);
        return (p - (a + ab * t)).Length;
    }
}

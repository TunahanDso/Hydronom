using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Planning.Evaluation;

public sealed record NoGoZoneCylinder(
    string ZoneId,
    Vec3 CenterWorldM,
    double RadiusM,
    double MinZM = double.NegativeInfinity,
    double MaxZM = double.PositiveInfinity);

public sealed record RouteCandidate(
    string CandidateId,
    IReadOnlyList<Vec3> WaypointsWorldM,
    double PlannedSpeedMps,
    double ObservationAgeSeconds,
    double EnvironmentalHeadwindOrCurrentMps = 0.0);

public sealed record RouteEnergyAndMotionConstraints(
    double? AvailableEnergyWh,
    double MinimumReserveEnergyWh,
    double NominalEnergyRateWhPerMeter,
    double HeadwindEnergyFactorWhPerMeterPerMps,
    double MaxAllowedObservationAgeSeconds,
    double MinTurningRadiusM,
    double MaxSpeedMps,
    double MaxClimbSlopeRatio = 0.50)
{
    public void Validate()
    {
        if (AvailableEnergyWh is { } e && (!double.IsFinite(e) || e < 0.0))
            throw new ArgumentOutOfRangeException(nameof(AvailableEnergyWh));
        if (!double.IsFinite(MinimumReserveEnergyWh) || MinimumReserveEnergyWh < 0.0)
            throw new ArgumentOutOfRangeException(nameof(MinimumReserveEnergyWh));
        if (!double.IsFinite(NominalEnergyRateWhPerMeter) || NominalEnergyRateWhPerMeter <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(NominalEnergyRateWhPerMeter));
        if (!double.IsFinite(HeadwindEnergyFactorWhPerMeterPerMps) || HeadwindEnergyFactorWhPerMeterPerMps < 0.0)
            throw new ArgumentOutOfRangeException(nameof(HeadwindEnergyFactorWhPerMeterPerMps));
        if (!double.IsFinite(MaxAllowedObservationAgeSeconds) || MaxAllowedObservationAgeSeconds <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxAllowedObservationAgeSeconds));
        if (!double.IsFinite(MinTurningRadiusM) || MinTurningRadiusM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(MinTurningRadiusM));
        if (!double.IsFinite(MaxSpeedMps) || MaxSpeedMps <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxSpeedMps));
        if (!double.IsFinite(MaxClimbSlopeRatio) || MaxClimbSlopeRatio < 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxClimbSlopeRatio));
    }
}

public sealed record RouteCandidateCostBreakdown(
    string CandidateId,
    bool IsFeasible,
    double PathLengthM,
    double EstimatedEnergyWh,
    double RemainingReserveAfterRouteWh,
    double MinCurvatureRadiusM,
    double MaxSlopeRatio,
    double ObservationAgeSeconds,
    double TotalScore,
    IReadOnlyList<string> RejectionReasons);

public sealed record RouteSelectionDecision(
    bool HasFeasibleRoute,
    bool Aborted,
    RouteCandidateCostBreakdown? SelectedCandidate,
    IReadOnlyList<RouteCandidateCostBreakdown> AllEvaluations,
    string ReasonCode);

/// <summary>
/// Unified constrained route and energy candidate evaluator (HYD-P05).
/// Combines traversal length, energy reserve, no-go zones, observation age, and platform motion limits
/// into a single auditable score. Unknown energy is NEVER assumed unlimited (fails closed).
/// </summary>
public static class ConstrainedRouteEnergyEvaluator
{
    public static RouteSelectionDecision EvaluateCandidates(
        IReadOnlyList<RouteCandidate> candidates,
        RouteEnergyAndMotionConstraints constraints,
        IReadOnlyList<NoGoZoneCylinder>? noGoZones = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(constraints);
        constraints.Validate();

        if (candidates.Count == 0)
        {
            return new RouteSelectionDecision(
                HasFeasibleRoute: false,
                Aborted: true,
                SelectedCandidate: null,
                AllEvaluations: Array.Empty<RouteCandidateCostBreakdown>(),
                ReasonCode: "ABORT_NO_CANDIDATES");
        }

        var zones = noGoZones ?? Array.Empty<NoGoZoneCylinder>();
        var evaluations = new List<RouteCandidateCostBreakdown>(candidates.Count);

        foreach (var cand in candidates)
        {
            evaluations.Add(EvaluateSingle(cand, constraints, zones));
        }

        var best = evaluations
            .Where(e => e.IsFeasible)
            .OrderBy(e => e.TotalScore)
            .ThenBy(e => e.CandidateId, StringComparer.Ordinal)
            .FirstOrDefault();

        if (best is not null)
        {
            return new RouteSelectionDecision(
                HasFeasibleRoute: true,
                Aborted: false,
                SelectedCandidate: best,
                AllEvaluations: evaluations,
                ReasonCode: $"SELECTED:{best.CandidateId}");
        }

        string reasons = string.Join("; ", evaluations.Select(e => $"{e.CandidateId}=[{string.Join(",", e.RejectionReasons)}]"));
        return new RouteSelectionDecision(
            HasFeasibleRoute: false,
            Aborted: true,
            SelectedCandidate: null,
            AllEvaluations: evaluations,
            ReasonCode: $"ABORT_ALL_CANDIDATES_INFEASIBLE: {reasons}");
    }

    private static RouteCandidateCostBreakdown EvaluateSingle(
        RouteCandidate candidate,
        RouteEnergyAndMotionConstraints constraints,
        IReadOnlyList<NoGoZoneCylinder> noGoZones)
    {
        var rejections = new List<string>();
        if (candidate.WaypointsWorldM is null || candidate.WaypointsWorldM.Count < 2)
        {
            rejections.Add("INSUFFICIENT_WAYPOINTS");
            return new RouteCandidateCostBreakdown(candidate.CandidateId, false, 0, 0, 0, 0, 0, candidate.ObservationAgeSeconds, double.PositiveInfinity, rejections);
        }

        double pathLength = 0.0;
        double maxSlope = 0.0;
        for (int i = 0; i < candidate.WaypointsWorldM.Count - 1; i++)
        {
            var a = candidate.WaypointsWorldM[i];
            var b = candidate.WaypointsWorldM[i + 1];
            var seg = b - a;
            double segLen = seg.Length;
            pathLength += segLen;

            double horiz = Math.Sqrt(seg.X * seg.X + seg.Y * seg.Y);
            double slope = horiz > 1e-6 ? Math.Abs(seg.Z) / horiz : (Math.Abs(seg.Z) > 1e-6 ? double.PositiveInfinity : 0.0);
            if (slope > maxSlope) maxSlope = slope;

            foreach (var z in noGoZones)
            {
                if (SegmentIntersectsNoGoCylinder(a, b, z))
                    AddUnique(rejections, $"NO_GO_ZONE_VIOLATION:{z.ZoneId}");
            }
        }

        // Minimum turning radius across consecutive waypoint triplets (circumradius R = |a||b||c| / (4*Area))
        double minTurnRadius = double.PositiveInfinity;
        for (int i = 1; i < candidate.WaypointsWorldM.Count - 1; i++)
        {
            double r = ComputeHorizontalTurningRadiusM(
                candidate.WaypointsWorldM[i - 1],
                candidate.WaypointsWorldM[i],
                candidate.WaypointsWorldM[i + 1]);
            if (r < minTurnRadius) minTurnRadius = r;
        }

        if (constraints.MinTurningRadiusM > 0.0 && minTurnRadius < constraints.MinTurningRadiusM)
            rejections.Add($"TURNING_RADIUS_VIOLATION({minTurnRadius:F2}m<{constraints.MinTurningRadiusM:F2}m)");

        if (!double.IsFinite(candidate.PlannedSpeedMps) || candidate.PlannedSpeedMps <= 0.0 || candidate.PlannedSpeedMps > constraints.MaxSpeedMps)
            rejections.Add($"SPEED_LIMIT_VIOLATION({candidate.PlannedSpeedMps:F2}>{constraints.MaxSpeedMps:F2})");

        if (maxSlope > constraints.MaxClimbSlopeRatio)
            rejections.Add($"CLIMB_SLOPE_VIOLATION({maxSlope:F2}>{constraints.MaxClimbSlopeRatio:F2})");

        if (!double.IsFinite(candidate.ObservationAgeSeconds) || candidate.ObservationAgeSeconds < 0.0 ||
            candidate.ObservationAgeSeconds > constraints.MaxAllowedObservationAgeSeconds)
        {
            rejections.Add($"STALE_OBSERVATION({candidate.ObservationAgeSeconds:F2}s>{constraints.MaxAllowedObservationAgeSeconds:F2}s)");
        }

        double headwindPenalty = Math.Max(0.0, candidate.EnvironmentalHeadwindOrCurrentMps) * constraints.HeadwindEnergyFactorWhPerMeterPerMps;
        double estEnergyWh = pathLength * (constraints.NominalEnergyRateWhPerMeter + headwindPenalty);
        double remainingReserveWh;

        if (!constraints.AvailableEnergyWh.HasValue)
        {
            // CRITICAL V2.1 INVARIANT: Unknown energy is NEVER assumed unlimited!
            remainingReserveWh = double.NaN;
            rejections.Add("ENERGY_UNKNOWN_NOT_ASSUMED_UNLIMITED");
        }
        else
        {
            remainingReserveWh = constraints.AvailableEnergyWh.Value - estEnergyWh;
            if (remainingReserveWh < constraints.MinimumReserveEnergyWh)
                rejections.Add($"ENERGY_RESERVE_INSUFFICIENT(rem={remainingReserveWh:F2}Wh<min={constraints.MinimumReserveEnergyWh:F2}Wh)");
        }

        bool feasible = rejections.Count == 0;
        double score = feasible
            ? pathLength + 4.0 * estEnergyWh + 0.5 * candidate.ObservationAgeSeconds
            : double.PositiveInfinity;

        return new RouteCandidateCostBreakdown(
            CandidateId: candidate.CandidateId,
            IsFeasible: feasible,
            PathLengthM: pathLength,
            EstimatedEnergyWh: estEnergyWh,
            RemainingReserveAfterRouteWh: remainingReserveWh,
            MinCurvatureRadiusM: minTurnRadius,
            MaxSlopeRatio: maxSlope,
            ObservationAgeSeconds: candidate.ObservationAgeSeconds,
            TotalScore: score,
            RejectionReasons: rejections);
    }

    private static bool SegmentIntersectsNoGoCylinder(Vec3 a, Vec3 b, NoGoZoneCylinder zone)
    {
        double segMinZ = Math.Min(a.Z, b.Z);
        double segMaxZ = Math.Max(a.Z, b.Z);
        if (segMaxZ < zone.MinZM || segMinZ > zone.MaxZM)
            return false;

        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        double t = lenSq > 1e-18
            ? Math.Clamp(((zone.CenterWorldM.X - a.X) * dx + (zone.CenterWorldM.Y - a.Y) * dy) / lenSq, 0.0, 1.0)
            : 0.0;
        double cx = a.X + t * dx;
        double cy = a.Y + t * dy;
        double distSq = Math.Pow(cx - zone.CenterWorldM.X, 2) + Math.Pow(cy - zone.CenterWorldM.Y, 2);
        return distSq <= zone.RadiusM * zone.RadiusM;
    }

    private static double ComputeHorizontalTurningRadiusM(Vec3 p0, Vec3 p1, Vec3 p2)
    {
        double a = double.Hypot(p1.X - p0.X, p1.Y - p0.Y);
        double b = double.Hypot(p2.X - p1.X, p2.Y - p1.Y);
        double c = double.Hypot(p2.X - p0.X, p2.Y - p0.Y);
        if (a < 1e-6 || b < 1e-6) return double.PositiveInfinity;

        double cross = Math.Abs((p1.X - p0.X) * (p2.Y - p1.Y) - (p1.Y - p0.Y) * (p2.X - p1.X));
        double area2 = cross;
        if (area2 < 1e-9) return double.PositiveInfinity; // Collinear -> infinite radius
        return (a * b * c) / (2.0 * area2);
    }

    private static void AddUnique(List<string> list, string item)
    {
        if (!list.Contains(item, StringComparer.Ordinal))
            list.Add(item);
    }
}

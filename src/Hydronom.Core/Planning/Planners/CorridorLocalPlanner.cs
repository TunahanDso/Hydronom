using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Abstractions;
using Hydronom.Core.Planning.Models;
using Hydronom.Core.World.Models;

namespace Hydronom.Core.Planning.Planners
{
    /// <summary>
    /// Follows marked corridors (gates and buoy pairs) when the way is free.
    /// The way around obstacles comes only from <see cref="ObstacleAwareGlobalPlanner"/>.
    /// </summary>
    public sealed partial class CorridorLocalPlanner : ILocalPlanner
    {
        private const double GatePairMaxXDeltaMeters = 2.75;
        private const double GatePairMinWidthMeters = 1.5;
        private const double GatePairMaxWidthMeters = 24.0;
        private const double DuplicatePointDistanceMeters = 0.35;

        private const double HardCollisionRisk = 1.0;
        private const double BlockedRiskFloor = 0.20;

        private const double CandidateRejectCollisionPenalty = 1_000.0;
        private const double CandidateUnsafePenalty = 80.0;
        private const double CandidateStaleCorridorPenalty = 25.0;

        public PlannedPath RefineLocal(
            PlanningContext context,
            PlannedPath globalPath)
        {
            var safe = (context ?? PlanningContext.Idle).Sanitized();
            var global = (globalPath ?? PlannedPath.Empty).Sanitized();

            if (!global.IsValid || global.Points.Count < 2)
            {
                return global with
                {
                    Risk = PlanningRiskReport.Clear,
                    Summary = "LOCAL_SKIPPED_INVALID_GLOBAL"
                };
            }

            // The route search has already found the way around the obstacles. There is nothing left to decide here.
            if (global.Route is { Status: RouteStatus.Around })
                return global with { Summary = $"NAVCORE_SELECTED kind=route {global.Summary}" };

            var start = safe.VehicleState.Position.Sanitized();
            var target = global.LastPoint?.Position ?? safe.Goal.TargetPosition.Sanitized();
            var blocking = safe.BlockingObjects();

            // Either there is nothing in the way, or there is no way at all. The route search has decided that.
            var direct = BuildDirectCandidate(safe, global, start, target, blocking);
            var candidates = new List<LocalPathCandidate> { direct };
            var corridor = BuildWorldCorridor(safe, start, target);
            if (corridor.Count > 0)
                candidates.Add(BuildWorldCorridorCandidate(safe, start, target, corridor, blocking));

            var best = SelectBestCandidate(candidates) ?? direct;

            return best.Path with
            {
                Source = nameof(CorridorLocalPlanner),
                Summary =
                    $"NAVCORE_SELECTED kind={best.Kind} " +
                    $"score={best.Score:F2} " +
                    $"feasible={best.IsFeasible} safe={best.IsSafe} " +
                    $"progress={best.Progress:F2} " +
                    $"length={best.PathLengthMeters:F2}m " +
                    $"risk={best.Path.Risk.RiskScore:F2} " +
                    best.Diagnostics
            };
        }

        private static LocalPathCandidate BuildDirectCandidate(
            PlanningContext context,
            PlannedPath global,
            Vec3 start,
            Vec3 target,
            IReadOnlyList<HydronomWorldObject> blocking)
        {
            var risk = global.Route is not null ? global.Risk : EvaluateLineRisk(
                context,
                start,
                target,
                blocking);

            var path = global with
            {
                Risk = risk,
                RequiresReplan = risk.RequiresReplan,
                Source = nameof(CorridorLocalPlanner),
                Summary = $"DIRECT {risk.Summary}"
            };

            return ScorePathCandidate(
                kind: "direct",
                context: context,
                start: start,
                target: target,
                path: path.Sanitized(),
                diagnostics: risk.Summary);
        }

        private static LocalPathCandidate BuildWorldCorridorCandidate(
            PlanningContext context,
            Vec3 start,
            Vec3 target,
            IReadOnlyList<CorridorGate> corridor,
            IReadOnlyList<HydronomWorldObject> blocking)
        {
            var directRisk = EvaluateLineRisk(
                context,
                start,
                target,
                blocking);

            var path = BuildCorridorPath(
                context,
                start,
                target,
                corridor,
                directRisk,
                blocking);

            return ScorePathCandidate(
                kind: "world-corridor",
                context: context,
                start: start,
                target: target,
                path: path.Sanitized(),
                diagnostics: path.Summary);
        }

        private sealed record LocalPathCandidate(
            string Kind,
            PlannedPath Path,
            double Score,
            bool IsFeasible,
            bool IsSafe,
            bool HasCollision,
            double Progress,
            double PathLengthMeters,
            double MinimumPhysicalClearanceMeters,
            double MinimumSafetyClearanceMeters,
            string Diagnostics);
    }
}
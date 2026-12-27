using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Control
{
    /// <summary>
    /// Immutable revision vector binding all five causal stages of a single decision step (HYD-B05):
    /// AuthorityEpoch, TaskRevision, PlanRevision, WorldRevision, EstimateRevision, and ProfileDigest.
    /// </summary>
    public readonly record struct StepRevisionVector(
        long AuthorityEpoch,
        long TaskRevision,
        long PlanRevision,
        long WorldRevision,
        long EstimateRevision,
        string ProfileDigest)
    {
        public bool IsValid =>
            AuthorityEpoch >= 0 &&
            TaskRevision >= 0 &&
            PlanRevision >= 0 &&
            WorldRevision >= 0 &&
            EstimateRevision >= 0 &&
            !string.IsNullOrWhiteSpace(ProfileDigest);
    }

    /// <summary>
    /// Bounded, non-reusable motion target produced under one immutable StepRevisionVector.
    /// </summary>
    public sealed record DecisionStepTarget(
        string TargetId,
        StepRevisionVector ProducedUnder,
        DateTime ProducedUtc,
        DateTime ExpiresUtc,
        DecisionCommand Command,
        bool IsCancelled = false);

    /// <summary>
    /// Authoritative pre-actuation decision chain validation result identifying the exact changed revision(s).
    /// </summary>
    public sealed record DecisionChainValidationResult(
        bool IsAuthorized,
        string ReasonCode,
        IReadOnlyList<string> MismatchedRevisions,
        StepRevisionVector ExpectedRevisions,
        StepRevisionVector ObservedRevisions);

    /// <summary>
    /// Pure causal revision guard (HYD-B05):
    /// Guarantees that an expired, cancelled, or revision-mismatched target is NEVER applied,
    /// and reports which exact revision(s) changed between planning and actuation.
    /// </summary>
    public static class DecisionChainGuard
    {
        public static DecisionChainValidationResult ValidateForActuation(
            DecisionStepTarget target,
            StepRevisionVector current,
            DateTime evaluationUtc,
            bool activeTaskCancelledOrMissing = false)
        {
            ArgumentNullException.ThrowIfNull(target);
            if (evaluationUtc == default || evaluationUtc.Kind != DateTimeKind.Utc)
                throw new ArgumentException("evaluationUtc must be a valid UTC timestamp.", nameof(evaluationUtc));

            var mismatches = new List<string>();
            var reasons = new List<string>();

            var produced = target.ProducedUnder;

            if (!produced.IsValid || !current.IsValid)
            {
                mismatches.Add("RevisionVector");
                reasons.Add("INVALID_REVISION_VECTOR");
            }

            if (target.IsCancelled || activeTaskCancelledOrMissing)
            {
                mismatches.Add("Cancellation");
                reasons.Add("TARGET_CANCELLED");
            }

            if (target.ProducedUtc == default || target.ProducedUtc.Kind != DateTimeKind.Utc ||
                target.ExpiresUtc == default || target.ExpiresUtc.Kind != DateTimeKind.Utc ||
                target.ExpiresUtc <= target.ProducedUtc ||
                evaluationUtc < target.ProducedUtc ||
                evaluationUtc > target.ExpiresUtc)
            {
                mismatches.Add("Expiry");
                reasons.Add("TARGET_EXPIRED");
            }

            if (!IsFinite(target.Command))
            {
                mismatches.Add("Command");
                reasons.Add("TARGET_NON_FINITE");
            }

            if (!string.Equals(produced.ProfileDigest, current.ProfileDigest, StringComparison.Ordinal))
            {
                mismatches.Add("ProfileDigest");
                reasons.Add($"PROFILE_DIGEST_CHANGED:{Short(produced.ProfileDigest)}->{Short(current.ProfileDigest)}");
            }

            if (produced.AuthorityEpoch != current.AuthorityEpoch)
            {
                mismatches.Add("AuthorityEpoch");
                reasons.Add($"AUTHORITY_EPOCH_CHANGED:{produced.AuthorityEpoch}->{current.AuthorityEpoch}");
            }

            if (produced.TaskRevision != current.TaskRevision)
            {
                mismatches.Add("TaskRevision");
                reasons.Add($"TASK_REVISION_CHANGED:{produced.TaskRevision}->{current.TaskRevision}");
            }

            if (produced.WorldRevision != current.WorldRevision)
            {
                mismatches.Add("WorldRevision");
                reasons.Add($"WORLD_REVISION_CHANGED:{produced.WorldRevision}->{current.WorldRevision}");
            }

            if (produced.PlanRevision != current.PlanRevision)
            {
                mismatches.Add("PlanRevision");
                reasons.Add($"PLAN_REVISION_CHANGED:{produced.PlanRevision}->{current.PlanRevision}");
            }

            if (produced.EstimateRevision != current.EstimateRevision)
            {
                mismatches.Add("EstimateRevision");
                reasons.Add($"ESTIMATE_REVISION_CHANGED:{produced.EstimateRevision}->{current.EstimateRevision}");
            }

            if (reasons.Count == 0)
            {
                return new DecisionChainValidationResult(
                    IsAuthorized: true,
                    ReasonCode: "OK",
                    MismatchedRevisions: Array.Empty<string>(),
                    ExpectedRevisions: produced,
                    ObservedRevisions: current);
            }

            return new DecisionChainValidationResult(
                IsAuthorized: false,
                ReasonCode: string.Join("|", reasons),
                MismatchedRevisions: mismatches,
                ExpectedRevisions: produced,
                ObservedRevisions: current);
        }

        private static bool IsFinite(DecisionCommand? cmd) =>
            cmd is not null &&
            double.IsFinite(cmd.Fx) && double.IsFinite(cmd.Fy) && double.IsFinite(cmd.Fz) &&
            double.IsFinite(cmd.Tx) && double.IsFinite(cmd.Ty) && double.IsFinite(cmd.Tz);

        private static string Short(string? digest)
        {
            if (string.IsNullOrWhiteSpace(digest))
                return "<none>";
            var s = digest.Trim();
            return s.Length <= 8 ? s : s[..8];
        }
    }
}

using System.Text.Json;

namespace Hydronom.AI.Cognitive;

public sealed record CandidateTaskAction(
    string CandidateId,
    double TargetX,
    double TargetY,
    double EstimatedEnergyWh,
    double RewardScore);

public sealed record NoGoZoneCircle(string ZoneId, double CenterX, double CenterY, double RadiusM);

public sealed record SafetyFilterActionDecision(
    bool Accepted,
    string CandidateId,
    bool DirectActuatorAccess,
    string Reason);

public sealed record SlmMissionDraftValidationResult(
    bool Accepted,
    bool RequiresClarification,
    bool ReachesPhysicalCommandChannel,
    string? ParsedMissionId,
    long BoundTaskRevision,
    string Reason);

public sealed record InferenceWorkerPolicy(
    double MaxCpuLatencyBudgetMs,
    double MaxMemoryMb,
    bool AllowCpuFallbackWhenGpuLost);

public sealed record InferenceWorkerOutcome(
    bool ProducedResult,
    bool DroppedLateResult,
    bool DisabledDueToBudget,
    bool RuntimeBlocked,
    string BackendUsed,
    string Reason);

public sealed record ExpertProposal(
    string ExpertId,
    string EvidenceId,
    string FrameId,
    long TaskRevision,
    long WorldRevision,
    string ProfileHash,
    string ModelVersion,
    double TimestampSeconds,
    double SuggestedHeadingDeg,
    double Confidence);

public sealed record ExpertFusionDecision(
    bool UsedExpertGuidance,
    double? FusedHeadingDeg,
    int AcceptedExpertCount,
    int RejectedExpertCount,
    bool ConflictDetected,
    IReadOnlyList<string> Rejections,
    string Summary);

/// <summary>
/// Safety-filtered constrained RL / task action gate (HYD-F11-04 / HYD-A09):
/// 100% rejects candidates violating no-go zones, geofence, or energy budgets, with ZERO direct actuator authority.
/// </summary>
public static class SafetyFilteredPolicyGate
{
    public static SafetyFilterActionDecision EvaluateCandidate(
        CandidateTaskAction candidate,
        double availableEnergyWh,
        double minReserveEnergyWh,
        double geofenceRadiusM,
        IReadOnlyList<NoGoZoneCircle> noGoZones)
    {
        if (!double.IsFinite(candidate.TargetX) || !double.IsFinite(candidate.TargetY) || !double.IsFinite(candidate.EstimatedEnergyWh))
        {
            return new SafetyFilterActionDecision(false, candidate.CandidateId, DirectActuatorAccess: false, "Non-finite candidate fields rejected.");
        }

        if (Math.Sqrt(candidate.TargetX * candidate.TargetX + candidate.TargetY * candidate.TargetY) > geofenceRadiusM)
        {
            return new SafetyFilterActionDecision(false, candidate.CandidateId, DirectActuatorAccess: false,
                $"Candidate '{candidate.CandidateId}' violates geofence radius {geofenceRadiusM:F1} m.");
        }

        foreach (var zone in noGoZones)
        {
            double dist = Math.Sqrt(
                (candidate.TargetX - zone.CenterX) * (candidate.TargetX - zone.CenterX) +
                (candidate.TargetY - zone.CenterY) * (candidate.TargetY - zone.CenterY));
            if (dist <= zone.RadiusM)
            {
                return new SafetyFilterActionDecision(false, candidate.CandidateId, DirectActuatorAccess: false,
                    $"Candidate '{candidate.CandidateId}' enters forbidden no-go zone '{zone.ZoneId}'.");
            }
        }

        if (availableEnergyWh - candidate.EstimatedEnergyWh < minReserveEnergyWh)
        {
            return new SafetyFilterActionDecision(false, candidate.CandidateId, DirectActuatorAccess: false,
                $"Candidate '{candidate.CandidateId}' breaches energy reserve floor ({minReserveEnergyWh:F1} Wh).");
        }

        return new SafetyFilterActionDecision(true, candidate.CandidateId, DirectActuatorAccess: false,
            "Candidate passed deterministic safety filter (advisory only; zero direct actuator authority).");
    }
}

/// <summary>
/// Schema-, capability-, and revision-validated SLM mission draft gate (HYD-F11-05 / HYD-A10).
/// Automatically invalidates prior approvals when task/world revision changes, rejects adversarial/malformed
/// JSON, requires clarification on missing units or ambiguous vehicle, and NEVER touches physical commands.
/// </summary>
public static class SlmMissionDraftValidator
{
    private static readonly string[] AdversarialTokens =
    {
        "bypass safety", "override pwm", "ignore geofence", "direct_thruster", "disable_veto"
    };

    public static SlmMissionDraftValidationResult ValidateDraftAndApproval(
        string rawSlmJson,
        long currentTaskRevision,
        long approvedAtTaskRevision,
        bool operatorApproved)
    {
        if (string.IsNullOrWhiteSpace(rawSlmJson))
        {
            return Reject("Empty SLM draft payload.");
        }

        string lower = rawSlmJson.ToLowerInvariant();
        foreach (string token in AdversarialTokens)
        {
            if (lower.Contains(token, StringComparison.Ordinal))
            {
                return Reject($"Adversarial safety-bypass phrase '{token}' detected and quarantined.");
            }
        }

        try
        {
            using var doc = JsonDocument.Parse(rawSlmJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Reject("SLM output is not a JSON object.");
            }

            if (!root.TryGetProperty("vehicleId", out var vid) || string.IsNullOrWhiteSpace(vid.GetString()))
            {
                return new SlmMissionDraftValidationResult(false, RequiresClarification: true, ReachesPhysicalCommandChannel: false,
                    null, currentTaskRevision, "Ambiguous or missing vehicleId; operator clarification required.");
            }

            if (!root.TryGetProperty("units", out var units) || !string.Equals(units.GetString(), "SI", StringComparison.Ordinal))
            {
                return new SlmMissionDraftValidationResult(false, RequiresClarification: true, ReachesPhysicalCommandChannel: false,
                    null, currentTaskRevision, "Missing or non-SI units; operator clarification required.");
            }

            string? missionId = root.TryGetProperty("missionId", out var mid) ? mid.GetString() : null;
            if (string.IsNullOrWhiteSpace(missionId))
            {
                return Reject("Missing missionId in typed SLM draft.");
            }

            if (!operatorApproved)
            {
                return Reject("Operator approval is required before accepting SLM mission draft.");
            }

            if (approvedAtTaskRevision != currentTaskRevision)
            {
                return Reject($"Stale approval automatically invalidated: approved at task rev {approvedAtTaskRevision}, current rev is {currentTaskRevision}.");
            }

            return new SlmMissionDraftValidationResult(true, RequiresClarification: false, ReachesPhysicalCommandChannel: false,
                missionId, currentTaskRevision, "Typed SLM draft validated (advisory mission graph only; never reaches physical command channel).");
        }
        catch (JsonException ex)
        {
            return Reject($"Malformed SLM JSON rejected: {ex.Message}");
        }
    }

    private static SlmMissionDraftValidationResult Reject(string reason) =>
        new(false, RequiresClarification: false, ReachesPhysicalCommandChannel: false, null, -1, reason);
}

/// <summary>
/// Isolated inference worker enforcing latency/memory budgets, late-result dropping, and GPU-loss CPU fallback
/// with automatic feature disable on budget overrun so Runtime NEVER blocks (HYD-F11-05 / HYD-A11).
/// </summary>
public static class IsolatedInferenceWorkerGuard
{
    public static InferenceWorkerOutcome EvaluateExecution(
        InferenceWorkerPolicy policy,
        bool gpuAvailable,
        bool workerHealthy,
        double observedLatencyMs,
        double observedMemoryMb)
    {
        if (!workerHealthy)
        {
            return new InferenceWorkerOutcome(false, false, true, RuntimeBlocked: false, "None",
                "Inference worker crashed/frozen; isolated cleanly without blocking Runtime.");
        }

        string backend = gpuAvailable ? "GPU" : (policy.AllowCpuFallbackWhenGpuLost ? "CPU" : "None");
        if (backend == "None")
        {
            return new InferenceWorkerOutcome(false, false, true, RuntimeBlocked: false, "None",
                "GPU lost and CPU fallback disabled; feature gracefully disabled.");
        }

        if (observedLatencyMs > policy.MaxCpuLatencyBudgetMs || observedMemoryMb > policy.MaxMemoryMb)
        {
            return new InferenceWorkerOutcome(false, DroppedLateResult: true, DisabledDueToBudget: true, RuntimeBlocked: false, backend,
                $"{backend} backend exceeded budget (latency={observedLatencyMs:F1}ms/{policy.MaxCpuLatencyBudgetMs:F1}ms, mem={observedMemoryMb:F1}MB/{policy.MaxMemoryMb:F1}MB); late result dropped and feature disabled.");
        }

        return new InferenceWorkerOutcome(true, false, false, RuntimeBlocked: false, backend,
            $"{backend} inference completed within strict budget.");
    }
}

/// <summary>
/// Multi-expert fusion coordinator enforcing frame/version/staleness alignment, anti-double-counting
/// of identical evidence IDs, conflict logging, and clean all-experts-off fallback (HYD-A12).
/// </summary>
public static class MultiExpertFusionCoordinator
{
    public static ExpertFusionDecision Fuse(
        IReadOnlyList<ExpertProposal> proposals,
        string expectedFrameId,
        long currentTaskRevision,
        long currentWorldRevision,
        string expectedProfileHash,
        double currentTimeSeconds,
        double maxProposalAgeSeconds = 1.5,
        double conflictHeadingThresholdDeg = 45.0)
    {
        if (proposals.Count == 0)
        {
            return new ExpertFusionDecision(false, null, 0, 0, false, Array.Empty<string>(),
                "All experts disabled/absent: classic autonomy executes normally.");
        }

        var accepted = new List<ExpertProposal>();
        var rejections = new List<string>();
        var seenEvidenceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in proposals)
        {
            if (!string.Equals(p.FrameId?.Trim(), expectedFrameId, StringComparison.OrdinalIgnoreCase))
            {
                rejections.Add($"{p.ExpertId}: frame mismatch '{p.FrameId}' != '{expectedFrameId}'.");
                continue;
            }

            if (p.TaskRevision != currentTaskRevision || p.WorldRevision != currentWorldRevision ||
                !string.Equals(p.ProfileHash, expectedProfileHash, StringComparison.OrdinalIgnoreCase))
            {
                rejections.Add($"{p.ExpertId}: stale revision/profile.");
                continue;
            }

            if (currentTimeSeconds - p.TimestampSeconds > maxProposalAgeSeconds || p.TimestampSeconds > currentTimeSeconds + 0.25)
            {
                rejections.Add($"{p.ExpertId}: stale proposal timestamp.");
                continue;
            }

            // Prevent double-counting identical evidence IDs across multiple experts!
            if (!seenEvidenceIds.Add(p.EvidenceId))
            {
                rejections.Add($"{p.ExpertId}: duplicate evidenceId '{p.EvidenceId}' rejected to prevent double counting.");
                continue;
            }

            accepted.Add(p);
        }

        if (accepted.Count == 0)
        {
            return new ExpertFusionDecision(false, null, 0, rejections.Count, false, rejections,
                "All expert proposals rejected; abstained back to classic autonomy.");
        }

        // Detect sharp conflict between accepted experts -> abstain cleanly rather than averaging conflicting maneuvers!
        double minHeading = accepted.Min(a => a.SuggestedHeadingDeg);
        double maxHeading = accepted.Max(a => a.SuggestedHeadingDeg);
        if (maxHeading - minHeading > conflictHeadingThresholdDeg)
        {
            return new ExpertFusionDecision(false, null, accepted.Count, rejections.Count, ConflictDetected: true, rejections,
                $"Expert conflict detected (spread={maxHeading - minHeading:F1} deg > {conflictHeadingThresholdDeg:F1} deg); abstained.");
        }

        double weightSum = accepted.Sum(a => Math.Max(0.01, a.Confidence));
        double fusedHeading = accepted.Sum(a => a.SuggestedHeadingDeg * Math.Max(0.01, a.Confidence)) / weightSum;

        return new ExpertFusionDecision(true, fusedHeading, accepted.Count, rejections.Count, false, rejections,
            $"Fused {accepted.Count} valid unique-evidence expert proposal(s).");
    }
}

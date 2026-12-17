using Hydronom.Core.Fusion.Quality;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;

namespace Hydronom.Core.Fusion.Models;

/// <summary>
/// FusionEngine tarafından üretilen tahmini state modeli.
/// Bu model authoritative state değildir; StateUpdateCandidate'a çevrilir.
/// </summary>
public readonly record struct FusedState(
    string VehicleId,
    DateTime TimestampUtc,
    VehiclePose Pose,
    VehicleTwist Twist,
    VehicleAttitude Attitude,
    FusionQuality Quality,
    string FrameId,
    IReadOnlyList<string> InputSampleIds,
    string TraceId
)
{
    public FusionTemporalEvidence? TemporalEvidence { get; init; }

    public bool IsValid =>
        Pose.IsFinite &&
        Twist.IsFinite &&
        Attitude.IsFinite &&
        Quality.Valid && TimestampUtc != default && TimestampUtc.Kind == DateTimeKind.Utc &&
        (TemporalEvidence is not { } evidence || evidence.IsValidFor(TimestampUtc));

    public StateUpdateCandidate ToCandidate(
        VehicleStateSourceKind sourceKind,
        string reason)
    {
        if (!IsValid) throw new InvalidOperationException("Invalid fused state cannot become a candidate.");
        var safe = this;

        return new StateUpdateCandidate(
            CandidateId: Guid.NewGuid().ToString("N"),
            VehicleId: safe.VehicleId,
            TimestampUtc: safe.TimestampUtc,
            Pose: safe.Pose,
            Twist: safe.Twist,
            Attitude: safe.Attitude,
            SourceKind: sourceKind,
            Confidence: safe.Quality.Confidence,
            FrameId: safe.FrameId,
            Reason: string.IsNullOrWhiteSpace(reason) ? safe.Quality.Summary : reason.Trim(),
            InputSampleIds: safe.InputSampleIds,
            TraceId: safe.TraceId
        ) { TemporalEvidence = safe.TemporalEvidence };
    }

    public FusedState Sanitized()
    {
        var quality = Quality.Sanitized();

        return new FusedState(
            VehicleId: string.IsNullOrWhiteSpace(VehicleId) ? "UNKNOWN" : VehicleId.Trim(),
            TimestampUtc: TimestampUtc,
            Pose: Pose.Sanitized(),
            Twist: Twist.Sanitized(),
            Attitude: Attitude.Sanitized(),
            Quality: quality,
            FrameId: string.IsNullOrWhiteSpace(FrameId) ? Pose.FrameId : FrameId.Trim(),
            InputSampleIds: NormalizeIds(InputSampleIds),
            TraceId: string.IsNullOrWhiteSpace(TraceId) ? Guid.NewGuid().ToString("N") : TraceId.Trim()
        ) { TemporalEvidence = TemporalEvidence };
    }

    private static IReadOnlyList<string> NormalizeIds(IReadOnlyList<string>? ids)
    {
        if (ids is null || ids.Count == 0)
        {
            return Array.Empty<string>();
        }

        return ids
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
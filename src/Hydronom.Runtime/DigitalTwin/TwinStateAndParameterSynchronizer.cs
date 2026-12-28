using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Provenance;

namespace Hydronom.Runtime.DigitalTwin;

[Flags]
public enum ObservedAxesFlags
{
    None = 0,
    X = 1 << 0,
    Y = 1 << 1,
    Z = 1 << 2,
    Vx = 1 << 3,
    Vy = 1 << 4,
    Vz = 1 << 5,
    Yaw = 1 << 6,
    Planar2D = X | Y | Vx | Vy | Yaw,
    Full3D = X | Y | Z | Vx | Vy | Vz | Yaw
}

public enum TwinMeasurementOrigin
{
    AcceptedOperationalEstimate = 1,
    HydRustMeasuredFeedback = 2,
    EnvironmentSensorObservation = 3,
    TwinPrediction = 99 // Explicitly forbidden as measurement feedback!
}

public enum TwinSyncValidityStatus
{
    Valid = 0,
    DegradedHighJitter = 1,
    AbstainedClockJump = 2,
    AbstainedUnobservableAxes = 3,
    RejectedDuplicatePacket = 4,
    RejectedWrongFrame = 5,
    RejectedModelChanged = 6,
    RejectedPredictionSelfFeedback = 7,
    ResetExecuted = 8
}

/// <summary>
/// Strictly separated commanded, measured, and predicted signals for online twin synchronization (HYD-ADT-02).
/// Unobservable axes are represented as nullable so unmeasured axes are NEVER fabricated.
/// </summary>
public sealed record TwinSyncObservationPacket(
    long Sequence,
    double SourceTimestampSeconds,
    double LocalReceiveTimeSeconds,
    double HydroLinkClockOffsetSeconds,
    string FrameId,
    string ProfileHashSha256,
    string ModelHashSha256,
    TwinMeasurementOrigin Origin,
    ObservedAxesFlags ObservedAxes,
    double? EstX,
    double? EstY,
    double? EstZ,
    double? EstVx,
    double? EstVy,
    double? EstVz,
    double? EstYawDeg,
    double PositionCovarianceDiagM2,
    Vec3 CommandedForceBodyN,
    Vec3? MeasuredForceBodyN,
    Vec3? PredictedForceBodyN,
    Vec3? InstantEnvironmentDisturbanceWorldMps = null);

public sealed record SynchronizedTwinState(
    long Sequence,
    double AlignedTimeSeconds,
    string FrameId,
    ObservedAxesFlags ObservedAxes,
    double? PosX,
    double? PosY,
    double? PosZ,
    double? VelX,
    double? VelY,
    double? VelZ,
    double? YawDeg,
    double PositionCovarianceDiagM2,
    Vec3 CommandedForceBodyN,
    Vec3? MeasuredForceBodyN,
    Vec3? PredictedForceBodyN,
    Vec3 InstantEnvironmentEstimateWorldMps,
    TwinSyncValidityStatus Validity,
    double MeasuredJitterSeconds,
    string Reason);

public sealed record TwinSyncLifecycleEvent(
    double TimeSeconds,
    long Sequence,
    TwinSyncValidityStatus Status,
    string Reason);

/// <summary>
/// Persistent physical parameter update candidate separated from instant state/environment estimates.
/// Cannot mutate the active profile without identifiability, physical bounds, held-out improvement,
/// and explicit authorized promotion.
/// </summary>
public sealed record PersistentParameterCandidate(
    string CandidateId,
    string ParameterPath,
    double ProposedValue,
    double IdentifiabilityScore,
    string CalibrationDatasetId,
    string HeldOutDatasetId,
    double BaselineHeldOutResidual,
    double CandidateHeldOutResidual,
    string ProposedBy);

public sealed record ParameterPromotionAuthorization(
    string ApprovedBy,
    string ApprovalTicketId,
    DateTime ApprovedUtc);

public sealed record ParameterCandidateDecision(
    bool Promoted,
    string ActiveRevision,
    string ActiveLedgerDigestSha256,
    string Reason);

/// <summary>
/// Online State &amp; Parameter Synchronization engine for Active Digital Twin (HYD-ADT-02).
/// - Aligns estimate/covariance, HydroLink clock offset, frame identity, and measured feedback.
/// - Strictly separates Commanded vs Measured vs Predicted signals.
/// - NEVER fills unobservable axes; NEVER accepts twin prediction as its own measurement.
/// - Separates transient state/environment estimation from governed persistent parameter promotion &amp; rollback.
/// </summary>
public sealed class TwinStateAndParameterSynchronizer
{
    private readonly string _expectedFrameId;
    private readonly string _expectedProfileHash;
    private readonly string _expectedModelHash;
    private readonly double _maxAllowedDelaySeconds;
    private readonly double _jitterDegradeThresholdSeconds;
    private readonly double _clockJumpThresholdSeconds;
    private readonly double _minIdentifiabilityScore;

    private readonly HashSet<long> _seenSequences = new();
    private readonly List<TwinSyncLifecycleEvent> _events = new();
    private readonly Stack<ParameterProvenanceLedger> _ledgerHistory = new();

    private double? _lastAlignedTimeSeconds;
    private double? _lastInterArrivalDelta;

    public ParameterProvenanceLedger ActiveParameterLedger { get; private set; }
    public SynchronizedTwinState? LatestSynchronizedState { get; private set; }
    public Vec3 InstantEnvironmentEstimateWorldMps { get; private set; } = Vec3.Zero;
    public IReadOnlyList<TwinSyncLifecycleEvent> LifecycleEvents => _events;

    public TwinStateAndParameterSynchronizer(
        string expectedFrameId,
        string expectedProfileHash,
        string expectedModelHash,
        ParameterProvenanceLedger initialLedger,
        double maxAllowedDelaySeconds = 1.0,
        double jitterDegradeThresholdSeconds = 0.15,
        double clockJumpThresholdSeconds = 0.75,
        double minIdentifiabilityScore = 0.70)
    {
        if (string.IsNullOrWhiteSpace(expectedFrameId)) throw new ArgumentException("expectedFrameId required.", nameof(expectedFrameId));
        if (string.IsNullOrWhiteSpace(expectedProfileHash)) throw new ArgumentException("expectedProfileHash required.", nameof(expectedProfileHash));
        if (string.IsNullOrWhiteSpace(expectedModelHash)) throw new ArgumentException("expectedModelHash required.", nameof(expectedModelHash));
        ArgumentNullException.ThrowIfNull(initialLedger);

        _expectedFrameId = expectedFrameId.Trim();
        _expectedProfileHash = expectedProfileHash.Trim();
        _expectedModelHash = expectedModelHash.Trim();
        ActiveParameterLedger = initialLedger;
        _maxAllowedDelaySeconds = maxAllowedDelaySeconds;
        _jitterDegradeThresholdSeconds = jitterDegradeThresholdSeconds;
        _clockJumpThresholdSeconds = clockJumpThresholdSeconds;
        _minIdentifiabilityScore = minIdentifiabilityScore;
    }

    public SynchronizedTwinState Synchronize(TwinSyncObservationPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);

        // 1. Prediction NEVER feeds back as its own measurement!
        if (packet.Origin == TwinMeasurementOrigin.TwinPrediction)
        {
            return RecordFailure(packet, TwinSyncValidityStatus.RejectedPredictionSelfFeedback,
                "Twin prediction output is strictly prohibited from re-entering as measurement feedback.");
        }

        // 2. Duplicate packet detection.
        if (!_seenSequences.Add(packet.Sequence))
        {
            return RecordFailure(packet, TwinSyncValidityStatus.RejectedDuplicatePacket,
                $"Duplicate sequence {packet.Sequence} rejected.");
        }

        // 3. Frame alignment check.
        if (!string.Equals(packet.FrameId?.Trim(), _expectedFrameId, StringComparison.OrdinalIgnoreCase))
        {
            return RecordFailure(packet, TwinSyncValidityStatus.RejectedWrongFrame,
                $"Frame mismatch: expected '{_expectedFrameId}', got '{packet.FrameId}'.");
        }

        // 4. Model / profile hash change detection.
        if (!string.Equals(packet.ProfileHashSha256?.Trim(), _expectedProfileHash, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(packet.ModelHashSha256?.Trim(), _expectedModelHash, StringComparison.OrdinalIgnoreCase))
        {
            return RecordFailure(packet, TwinSyncValidityStatus.RejectedModelChanged,
                "Profile or physics model hash changed without explicit twin session reset.");
        }

        // 5. HydroLink clock alignment & clock jump / delay / jitter checks.
        double alignedTime = packet.SourceTimestampSeconds + packet.HydroLinkClockOffsetSeconds;
        double transportDelay = packet.LocalReceiveTimeSeconds - alignedTime;

        if (!double.IsFinite(alignedTime) || !double.IsFinite(transportDelay) || Math.Abs(transportDelay) > _maxAllowedDelaySeconds)
        {
            return RecordFailure(packet, TwinSyncValidityStatus.AbstainedClockJump,
                $"Aligned transport delay {transportDelay:F3}s exceeded bound +/-{_maxAllowedDelaySeconds:F3}s (clock jump/delay).");
        }

        double jitter = 0.0;
        if (_lastAlignedTimeSeconds.HasValue)
        {
            double dt = alignedTime - _lastAlignedTimeSeconds.Value;
            if (dt < 0.0 || dt > _clockJumpThresholdSeconds)
            {
                return RecordFailure(packet, TwinSyncValidityStatus.AbstainedClockJump,
                    $"Clock discontinuity detected: aligned dt={dt:F3}s outside [0, {_clockJumpThresholdSeconds:F3}]s.");
            }

            if (_lastInterArrivalDelta.HasValue)
            {
                jitter = Math.Abs(dt - _lastInterArrivalDelta.Value);
            }

            _lastInterArrivalDelta = dt;
        }

        _lastAlignedTimeSeconds = alignedTime;

        // 6. Never fabricate unobservable axes: only populate axes explicitly flagged in ObservedAxes!
        double? x = packet.ObservedAxes.HasFlag(ObservedAxesFlags.X) ? packet.EstX : null;
        double? y = packet.ObservedAxes.HasFlag(ObservedAxesFlags.Y) ? packet.EstY : null;
        double? z = packet.ObservedAxes.HasFlag(ObservedAxesFlags.Z) ? packet.EstZ : null;
        double? vx = packet.ObservedAxes.HasFlag(ObservedAxesFlags.Vx) ? packet.EstVx : null;
        double? vy = packet.ObservedAxes.HasFlag(ObservedAxesFlags.Vy) ? packet.EstVy : null;
        double? vz = packet.ObservedAxes.HasFlag(ObservedAxesFlags.Vz) ? packet.EstVz : null;
        double? yaw = packet.ObservedAxes.HasFlag(ObservedAxesFlags.Yaw) ? packet.EstYawDeg : null;

        if (packet.ObservedAxes == ObservedAxesFlags.None)
        {
            return RecordFailure(packet, TwinSyncValidityStatus.AbstainedUnobservableAxes,
                "No observable state axes present; abstaining without fabricating missing axes.");
        }

        // Update transient instant environment disturbance estimate (strictly separated from persistent parameters).
        if (packet.InstantEnvironmentDisturbanceWorldMps is { } env &&
            double.IsFinite(env.X) && double.IsFinite(env.Y) && double.IsFinite(env.Z))
        {
            InstantEnvironmentEstimateWorldMps = env;
        }

        TwinSyncValidityStatus validity = jitter > _jitterDegradeThresholdSeconds
            ? TwinSyncValidityStatus.DegradedHighJitter
            : TwinSyncValidityStatus.Valid;

        string reason = validity == TwinSyncValidityStatus.DegradedHighJitter
            ? $"Synchronized in degraded mode due to jitter {jitter:F3}s > {_jitterDegradeThresholdSeconds:F3}s."
            : "Synchronized cleanly with clock/frame alignment and separated commanded/measured/predicted channels.";

        var synced = new SynchronizedTwinState(
            Sequence: packet.Sequence,
            AlignedTimeSeconds: alignedTime,
            FrameId: _expectedFrameId,
            ObservedAxes: packet.ObservedAxes,
            PosX: x,
            PosY: y,
            PosZ: z,
            VelX: vx,
            VelY: vy,
            VelZ: vz,
            YawDeg: yaw,
            PositionCovarianceDiagM2: Math.Max(0.0, packet.PositionCovarianceDiagM2),
            CommandedForceBodyN: packet.CommandedForceBodyN,
            MeasuredForceBodyN: packet.MeasuredForceBodyN,
            PredictedForceBodyN: packet.PredictedForceBodyN,
            InstantEnvironmentEstimateWorldMps: InstantEnvironmentEstimateWorldMps,
            Validity: validity,
            MeasuredJitterSeconds: jitter,
            Reason: reason);

        LatestSynchronizedState = synced;
        _events.Add(new TwinSyncLifecycleEvent(alignedTime, packet.Sequence, validity, reason));
        return synced;
    }

    public void ResetSynchronizer(string reason, double timeSeconds = 0.0)
    {
        _seenSequences.Clear();
        _lastAlignedTimeSeconds = null;
        _lastInterArrivalDelta = null;
        LatestSynchronizedState = null;
        InstantEnvironmentEstimateWorldMps = Vec3.Zero;
        _events.Add(new TwinSyncLifecycleEvent(timeSeconds, -1, TwinSyncValidityStatus.ResetExecuted, reason));
    }

    /// <summary>
    /// Governed promotion of a persistent physical parameter candidate (mass/drag/thrust).
    /// NEVER mutates the active parameter ledger unless identifiability, physical bounds,
    /// strict held-out dataset separation + residual improvement, AND explicit authorization all pass.
    /// </summary>
    public ParameterCandidateDecision EvaluateAndPromoteCandidate(
        PersistentParameterCandidate candidate,
        ParameterPromotionAuthorization? authorization)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        var existing = ActiveParameterLedger.Entries.FirstOrDefault(e =>
            string.Equals(e.ParameterPath, candidate.ParameterPath, StringComparison.OrdinalIgnoreCase));

        if (existing is null)
        {
            return RejectCandidate($"Unknown parameter path '{candidate.ParameterPath}'.");
        }

        if (!double.IsFinite(candidate.ProposedValue) ||
            candidate.ProposedValue < existing.MinValidValue ||
            candidate.ProposedValue > existing.MaxValidValue)
        {
            return RejectCandidate(
                $"Proposed value {candidate.ProposedValue} for '{candidate.ParameterPath}' violates physical bounds [{existing.MinValidValue}, {existing.MaxValidValue}].");
        }

        if (!double.IsFinite(candidate.IdentifiabilityScore) || candidate.IdentifiabilityScore < _minIdentifiabilityScore)
        {
            return RejectCandidate(
                $"Identifiability score {candidate.IdentifiabilityScore:F2} below required threshold {_minIdentifiabilityScore:F2}.");
        }

        if (string.IsNullOrWhiteSpace(candidate.HeldOutDatasetId) ||
            string.Equals(candidate.HeldOutDatasetId.Trim(), candidate.CalibrationDatasetId?.Trim(), StringComparison.OrdinalIgnoreCase) ||
            ActiveParameterLedger.CalibrationRunIds.Contains(candidate.HeldOutDatasetId.Trim()))
        {
            return RejectCandidate("Held-out validation dataset is missing or contaminated with calibration data.");
        }

        if (!double.IsFinite(candidate.BaselineHeldOutResidual) ||
            !double.IsFinite(candidate.CandidateHeldOutResidual) ||
            candidate.CandidateHeldOutResidual >= candidate.BaselineHeldOutResidual)
        {
            return RejectCandidate(
                $"Held-out residual did not improve (baseline={candidate.BaselineHeldOutResidual:F4}, candidate={candidate.CandidateHeldOutResidual:F4}).");
        }

        if (authorization is null ||
            string.IsNullOrWhiteSpace(authorization.ApprovedBy) ||
            string.IsNullOrWhiteSpace(authorization.ApprovalTicketId))
        {
            return RejectCandidate("Explicit authorized promotion approval is required before mutating active parameter ledger.");
        }

        // All 5 governance gates passed: create versioned successor ledger and retain prior revision for rollback.
        _ledgerHistory.Push(ActiveParameterLedger);

        string nextRevision = $"{ActiveParameterLedger.ProfileRevision}+cand.{candidate.CandidateId}";
        var updatedEntries = ActiveParameterLedger.Entries
            .Select(e => string.Equals(e.ParameterPath, candidate.ParameterPath, StringComparison.OrdinalIgnoreCase)
                ? e with
                {
                    NominalValue = candidate.ProposedValue,
                    SourceKind = ParameterSourceKind.Experiment,
                    MeasurementCondition = $"Held-out validated ({candidate.HeldOutDatasetId}); approved via {authorization.ApprovalTicketId}",
                    Revision = nextRevision,
                    Owner = authorization.ApprovedBy,
                    RecordedUtc = authorization.ApprovedUtc.Kind == DateTimeKind.Utc
                        ? authorization.ApprovedUtc
                        : authorization.ApprovedUtc.ToUniversalTime(),
                    CalibrationDatasetId = candidate.CalibrationDatasetId
                }
                : e)
            .ToArray();

        var calibrationIds = string.IsNullOrWhiteSpace(candidate.CalibrationDatasetId)
            ? ActiveParameterLedger.CalibrationRunIds
            : ActiveParameterLedger.CalibrationRunIds.Concat(new[] { candidate.CalibrationDatasetId.Trim() });
        ActiveParameterLedger = ParameterProvenanceLedger.Create(
            ActiveParameterLedger.ProfileId,
            ActiveParameterLedger.VehicleId,
            nextRevision,
            updatedEntries,
            calibrationIds);

        return new ParameterCandidateDecision(
            Promoted: true,
            ActiveRevision: ActiveParameterLedger.ProfileRevision,
            ActiveLedgerDigestSha256: ActiveParameterLedger.LedgerDigestSha256,
            Reason: $"Promoted '{candidate.ParameterPath}' to {candidate.ProposedValue} under ticket {authorization.ApprovalTicketId}.");
    }

    public ParameterCandidateDecision RollbackLastParameterPromotion()
    {
        if (_ledgerHistory.Count == 0)
        {
            return RejectCandidate("No previous parameter ledger revision available for rollback.");
        }

        ActiveParameterLedger = _ledgerHistory.Pop();
        return new ParameterCandidateDecision(
            Promoted: true,
            ActiveRevision: ActiveParameterLedger.ProfileRevision,
            ActiveLedgerDigestSha256: ActiveParameterLedger.LedgerDigestSha256,
            Reason: $"Rolled back cleanly to revision '{ActiveParameterLedger.ProfileRevision}'.");
    }

    private ParameterCandidateDecision RejectCandidate(string reason) =>
        new(false, ActiveParameterLedger.ProfileRevision, ActiveParameterLedger.LedgerDigestSha256, reason);

    private SynchronizedTwinState RecordFailure(
        TwinSyncObservationPacket packet,
        TwinSyncValidityStatus status,
        string reason)
    {
        double aligned = packet.SourceTimestampSeconds + packet.HydroLinkClockOffsetSeconds;
        _events.Add(new TwinSyncLifecycleEvent(double.IsFinite(aligned) ? aligned : 0.0, packet.Sequence, status, reason));

        return new SynchronizedTwinState(
            Sequence: packet.Sequence,
            AlignedTimeSeconds: double.IsFinite(aligned) ? aligned : 0.0,
            FrameId: packet.FrameId ?? string.Empty,
            ObservedAxes: ObservedAxesFlags.None,
            PosX: null,
            PosY: null,
            PosZ: null,
            VelX: null,
            VelY: null,
            VelZ: null,
            YawDeg: null,
            PositionCovarianceDiagM2: double.NaN,
            CommandedForceBodyN: packet.CommandedForceBodyN,
            MeasuredForceBodyN: packet.MeasuredForceBodyN,
            PredictedForceBodyN: packet.PredictedForceBodyN,
            InstantEnvironmentEstimateWorldMps: InstantEnvironmentEstimateWorldMps,
            Validity: status,
            MeasuredJitterSeconds: 0.0,
            Reason: reason);
    }
}

using System;
using System.Threading;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.State.Authority;
using Hydronom.Core.State.Models;

namespace Hydronom.Core.State;

public enum DecisionStateSourcePolicy
{
    ReferenceSilTruthAllowed = 0,
    EstimatedOnly = 1
}

public sealed record SimulationTruthRecord(
    long TruthRevision,
    DateTime TimestampUtc,
    VehicleState State,
    string ProfileDigest);

public sealed record AcceptedEstimateRecord(
    long EstimationRevision,
    DateTime TimestampUtc,
    VehicleState EstimatedState,
    double Confidence,
    string EstimatorId)
{
    /// <summary>Which measurement each part of the estimate comes from, and when it was taken. Null when the estimator does not say.</summary>
    public FusionTemporalEvidence? Evidence { get; init; }
}

public sealed record DecisionStateProvenanceRecord(
    long StepIndex,
    DateTime EvaluatedUtc,
    bool Accepted,
    long? EstimationRevision,
    string? EstimatorId,
    string SourceKind,
    string ReasonCode,
    long DecisionTruthReadCount)
{
    /// <summary>Time of the state that was read or refused. Null when there was none.</summary>
    public DateTime? StateTimestampUtc { get; init; }
    /// <summary>Largest age that the reader allowed. Null when it set none.</summary>
    public double? MaxStateAgeMs { get; init; }
    /// <summary>Why an existing estimate was refused: STALE, FROM_THE_FUTURE or NOT_FINITE. <see cref="ReasonCode"/> joins the three.</summary>
    public string? Rejection { get; init; }
    public FusionTemporalEvidence? Evidence { get; init; }

    public double? StateAgeMs => StateTimestampUtc is { } at ? (EvaluatedUtc - at).TotalMilliseconds : null;
}

/// <summary>
/// Exception thrown immediately if an autonomy decision path attempts to read simulation truth
/// when truth access is forbidden (Estimated SIL enforcement — HYD-S01).
/// </summary>
public sealed class UnauthorizedTruthAccessException : InvalidOperationException
{
    public UnauthorizedTruthAccessException(string message) : base(message) { }
}

/// <summary>
/// Read-only referee/oracle view of simulation truth. Cannot mutate truth or decision state.
/// </summary>
public interface ISimulationTruthReferee
{
    SimulationTruthRecord? CurrentTruth { get; }
    long RefereeReadCount { get; }
    SimulationTruthRecord? ReadTruthSnapshot();
}

/// <summary>
/// Decision-facing read-only state view. In <see cref="DecisionStateSourcePolicy.EstimatedOnly"/> mode
/// this interface exposes ONLY accepted estimates and never touches simulation truth.
/// </summary>
public interface IEstimatedDecisionStateReader
{
    DecisionStateSourcePolicy Policy { get; }
    long DecisionTruthReadCount { get; }
    long DecisionEstimateReadCount { get; }
    bool TryReadForDecision(
        long stepIndex,
        DateTime nowUtc,
        TimeSpan maxEstimateAge,
        out VehicleState state,
        out DecisionStateProvenanceRecord provenance);
}

/// <summary>
/// Truth reader wrapper given to decision-isolation tests that unconditionally throws
/// <see cref="UnauthorizedTruthAccessException"/> if invoked.
/// </summary>
public sealed class TruthAccessForbiddingReader : ISimulationTruthReferee
{
    private long _forbiddenAttempts;

    public long ForbiddenAttemptCount => Volatile.Read(ref _forbiddenAttempts);
    public long RefereeReadCount => 0;

    public SimulationTruthRecord? CurrentTruth => throw RecordAndThrow();

    public SimulationTruthRecord? ReadTruthSnapshot() => throw RecordAndThrow();

    private UnauthorizedTruthAccessException RecordAndThrow()
    {
        Interlocked.Increment(ref _forbiddenAttempts);
        return new UnauthorizedTruthAccessException(
            "TRUTH_ACCESS_FORBIDDEN: Autonomy decision modules cannot read SimulationTruth in EstimatedOnly mode.");
    }
}

/// <summary>
/// Authoritative HYD-S01 separation between Simulation Truth and Autonomy Decision State.
///
/// Guarantees:
/// - Truth store and accepted estimate store are independently owned and versioned.
/// - Referee access is strictly read-only and tracked separately from decision reads.
/// - In <see cref="DecisionStateSourcePolicy.EstimatedOnly"/> mode, decision reads NEVER touch
///   simulation truth (<c>DecisionTruthReadCount == 0</c>) and emit an explicit rejection
///   (<c>ESTIMATED_STATE_UNAVAILABLE_OR_STALE</c>) if no fresh finite estimate exists.
/// </summary>
public sealed class DualStateSourceRegistry : ISimulationTruthReferee, IEstimatedDecisionStateReader
{
    private readonly object _gate = new();
    private readonly DecisionStateSourcePolicy _policy;
    private readonly bool _throwOnDecisionTruthRead;

    private SimulationTruthRecord? _truth;
    private AcceptedEstimateRecord? _estimate;
    private long _truthRevision;
    private long _decisionTruthReadCount;
    private long _decisionEstimateReadCount;
    private long _refereeReadCount;

    public DualStateSourceRegistry(
        DecisionStateSourcePolicy policy = DecisionStateSourcePolicy.ReferenceSilTruthAllowed,
        bool throwOnDecisionTruthRead = false)
    {
        _policy = policy;
        _throwOnDecisionTruthRead = throwOnDecisionTruthRead;
    }

    public DecisionStateSourcePolicy Policy => _policy;
    public long DecisionTruthReadCount => Volatile.Read(ref _decisionTruthReadCount);
    public long DecisionEstimateReadCount => Volatile.Read(ref _decisionEstimateReadCount);
    public long RefereeReadCount => Volatile.Read(ref _refereeReadCount);

    public SimulationTruthRecord? CurrentTruth => ReadTruthSnapshot();

    /// <summary>Last accepted estimate, whatever its age. Null before the first one.</summary>
    public AcceptedEstimateRecord? CurrentEstimate { get { lock (_gate) return _estimate; } }

    public SimulationTruthRecord PublishTruth(VehicleState truthState, DateTime timestampUtc, string profileDigest)
    {
        if (!truthState.IsFinite)
            throw new ArgumentException("Simulation truth state must be finite.", nameof(truthState));
        if (timestampUtc == default || timestampUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Truth timestamp must be UTC.", nameof(timestampUtc));

        lock (_gate)
        {
            _truthRevision++;
            _truth = new SimulationTruthRecord(_truthRevision, timestampUtc, truthState, profileDigest ?? string.Empty);
            return _truth;
        }
    }

    public AcceptedEstimateRecord PublishAcceptedEstimate(
        long estimationRevision,
        VehicleState estimatedState,
        DateTime timestampUtc,
        double confidence,
        string estimatorId,
        FusionTemporalEvidence? evidence = null)
    {
        if (estimationRevision <= 0)
            throw new ArgumentOutOfRangeException(nameof(estimationRevision), "Estimation revision must be strictly positive.");
        if (!estimatedState.IsFinite)
            throw new ArgumentException("Accepted estimated state must be finite.", nameof(estimatedState));
        if (timestampUtc == default || timestampUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Estimate timestamp must be UTC.", nameof(timestampUtc));
        if (!double.IsFinite(confidence) || confidence < 0.0 || confidence > 1.0)
            throw new ArgumentOutOfRangeException(nameof(confidence), "Confidence must be in [0, 1].");

        lock (_gate)
        {
            _estimate = new AcceptedEstimateRecord(
                estimationRevision,
                timestampUtc,
                estimatedState,
                confidence,
                string.IsNullOrWhiteSpace(estimatorId) ? "state-authority" : estimatorId.Trim()) { Evidence = evidence };
            return _estimate;
        }
    }

    public AcceptedEstimateRecord? PublishAcceptedOperationalEstimate(
        long estimationRevision,
        VehicleOperationalState operationalState,
        string estimatorId = "VehicleStateStore")
    {
        if (estimationRevision <= 0 ||
            !operationalState.IsFinite ||
            operationalState.TimestampUtc == default || // Without its time the age is unknown. Never put the present time in its place.
            operationalState.SourceKind == VehicleStateSourceKind.Unknown)
        {
            return null;
        }

        var pose = operationalState.Pose;
        var att = operationalState.Attitude;
        var twist = operationalState.Twist;

        var estimated = new VehicleState(
            Position: new Vec3(pose.X, pose.Y, pose.Z),
            Orientation: new Orientation(att.RollDeg, att.PitchDeg, pose.YawDeg),
            LinearVelocity: new Vec3(twist.Vx, twist.Vy, twist.Vz),
            AngularVelocity: new Vec3(att.RollRateDegSec, att.PitchRateDegSec, twist.YawRateDegSec),
            LinearForce: Vec3.Zero,
            AngularTorque: Vec3.Zero);

        if (!estimated.IsFinite)
            return null;

        return PublishAcceptedEstimate(
            estimationRevision: estimationRevision,
            estimatedState: estimated,
            timestampUtc: DateTime.SpecifyKind(operationalState.TimestampUtc, DateTimeKind.Utc),
            confidence: Math.Clamp(operationalState.Confidence, 0.0, 1.0),
            estimatorId: estimatorId,
            evidence: operationalState.TemporalEvidence);
    }

    public void ClearAcceptedEstimate()
    {
        lock (_gate)
        {
            _estimate = null;
        }
    }

    public SimulationTruthRecord? ReadTruthSnapshot()
    {
        Interlocked.Increment(ref _refereeReadCount);
        lock (_gate)
        {
            return _truth;
        }
    }

    public bool TryReadForDecision(
        long stepIndex,
        DateTime nowUtc,
        TimeSpan maxEstimateAge,
        out VehicleState state,
        out DecisionStateProvenanceRecord provenance)
    {
        if (maxEstimateAge <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxEstimateAge), "Max estimate age must be positive.");

        if (_policy == DecisionStateSourcePolicy.EstimatedOnly)
        {
            AcceptedEstimateRecord? est;
            lock (_gate)
            {
                est = _estimate;
            }

            if (est is null)
            {
                state = VehicleState.Zero;
                provenance = new DecisionStateProvenanceRecord(
                    StepIndex: stepIndex,
                    EvaluatedUtc: nowUtc,
                    Accepted: false,
                    EstimationRevision: null,
                    EstimatorId: null,
                    SourceKind: "EstimatedOnly",
                    ReasonCode: "ESTIMATED_STATE_UNAVAILABLE",
                    DecisionTruthReadCount: DecisionTruthReadCount) { MaxStateAgeMs = maxEstimateAge.TotalMilliseconds };
                return false;
            }

            string? rejection = nowUtc < est.TimestampUtc ? "FROM_THE_FUTURE" : nowUtc - est.TimestampUtc > maxEstimateAge ? "STALE"
                : !est.EstimatedState.IsFinite ? "NOT_FINITE" : null;
            if (rejection is not null)
            {
                state = VehicleState.Zero;
                provenance = new DecisionStateProvenanceRecord(
                    StepIndex: stepIndex,
                    EvaluatedUtc: nowUtc,
                    Accepted: false,
                    EstimationRevision: est.EstimationRevision,
                    EstimatorId: est.EstimatorId,
                    SourceKind: "EstimatedOnly",
                    ReasonCode: "ESTIMATED_STATE_STALE_OR_INVALID",
                    DecisionTruthReadCount: DecisionTruthReadCount)
                { StateTimestampUtc = est.TimestampUtc, MaxStateAgeMs = maxEstimateAge.TotalMilliseconds, Rejection = rejection, Evidence = est.Evidence };
                return false;
            }

            Interlocked.Increment(ref _decisionEstimateReadCount);
            state = est.EstimatedState;
            provenance = new DecisionStateProvenanceRecord(
                StepIndex: stepIndex,
                EvaluatedUtc: nowUtc,
                Accepted: true,
                EstimationRevision: est.EstimationRevision,
                EstimatorId: est.EstimatorId,
                SourceKind: "EstimatedOnly",
                ReasonCode: "ACCEPTED_ESTIMATE",
                DecisionTruthReadCount: DecisionTruthReadCount)
            { StateTimestampUtc = est.TimestampUtc, MaxStateAgeMs = maxEstimateAge.TotalMilliseconds, Evidence = est.Evidence };
            return true;
        }

        // ReferenceSilTruthAllowed mode (explicitly forbidden if throwOnDecisionTruthRead is set)
        if (_throwOnDecisionTruthRead)
        {
            throw new UnauthorizedTruthAccessException(
                "TRUTH_ACCESS_FORBIDDEN: Decision path attempted to read SimulationTruth while truth access guard is active.");
        }

        SimulationTruthRecord? truth;
        lock (_gate)
        {
            truth = _truth;
        }

        if (truth is null || !truth.State.IsFinite)
        {
            state = VehicleState.Zero;
            provenance = new DecisionStateProvenanceRecord(
                StepIndex: stepIndex,
                EvaluatedUtc: nowUtc,
                Accepted: false,
                EstimationRevision: null,
                EstimatorId: null,
                SourceKind: "ReferenceSilTruth",
                ReasonCode: "TRUTH_STATE_UNAVAILABLE",
                DecisionTruthReadCount: DecisionTruthReadCount);
            return false;
        }

        long reads = Interlocked.Increment(ref _decisionTruthReadCount);
        state = truth.State;
        provenance = new DecisionStateProvenanceRecord(
            StepIndex: stepIndex,
            EvaluatedUtc: nowUtc,
            Accepted: true,
            EstimationRevision: truth.TruthRevision,
            EstimatorId: "SimulationControlState",
            SourceKind: "ReferenceSilTruth",
            ReasonCode: "REFERENCE_SIL_TRUTH",
            DecisionTruthReadCount: reads) { StateTimestampUtc = truth.TimestampUtc };
        return true;
    }
}

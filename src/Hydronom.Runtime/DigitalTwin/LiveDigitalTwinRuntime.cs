using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;

namespace Hydronom.Runtime.DigitalTwin;

/// <summary>
/// Resource, freshness, and isolation limits for a Live Digital Twin session (HYD-ADT-01).
/// </summary>
public sealed record TwinSessionBudget(
    int MaxQueueDepth = 16,
    double MaxSnapshotAgeSeconds = 2.0,
    double MaxStepCpuBudgetMs = 15.0,
    string ExpectedFrameId = "odom",
    string ExpectedAxisConvention = "ENU")
{
    public void Validate()
    {
        if (MaxQueueDepth <= 0 || MaxQueueDepth > 1024)
            throw new ArgumentOutOfRangeException(nameof(MaxQueueDepth), "MaxQueueDepth must be in [1, 1024].");
        if (!double.IsFinite(MaxSnapshotAgeSeconds) || MaxSnapshotAgeSeconds <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxSnapshotAgeSeconds));
        if (!double.IsFinite(MaxStepCpuBudgetMs) || MaxStepCpuBudgetMs <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(MaxStepCpuBudgetMs));
    }
}

/// <summary>
/// Input observation envelope submitted to a vehicle's Live Digital Twin session.
/// Carries accepted state estimate, environment observation, and optional measured actuation feedback
/// (e.g., HydRust acknowledgment/feedback) — NEVER simulation truth.
/// </summary>
public sealed record TwinObservationInput(
    string VehicleId,
    long Epoch,
    long Sequence,
    DateTime SampleTimestampUtc,
    double SimulationTimeSeconds,
    string FrameId,
    string AxisConvention,
    string ProfileId,
    string ProfileHashSha256,
    string ModelHashSha256,
    DataSourceDomainV1 SourceDomain,
    Vec3 EstimatedPositionWorldM,
    Vec3 EstimatedVelocityWorldMps,
    Orientation EstimatedOrientation,
    double PositionUncertaintyStdM,
    double VelocityUncertaintyStdMps,
    Vec3 CommandedForceBodyN,
    Vec3? MeasuredForceBodyN = null,
    Vec3? EnvironmentFlowOrWindWorldMps = null);

public sealed record TwinIngestionResult(
    TwinIngestionStatusV1 Status,
    TwinSnapshotV1? Snapshot,
    string Reason);

/// <summary>
/// Per-vehicle isolated, bounded, deterministic Live Digital Twin session (HYD-ADT-01).
/// - Default mode is <see cref="TwinModeV1.Shadow"/> (strictly zero decision impact).
/// - UI/GPU independent; operates purely on accepted estimates, environment observations, and measured feedback.
/// - Fail-closed on truth injection, stale epoch, wrong profile/model hash, invalid frame, or stale sample.
/// - Isolates bounded-queue overflow and worker exceptions so the classic autonomy loop is never disrupted.
/// </summary>
public sealed class LiveDigitalTwinSession
{
    private readonly object _gate = new();
    private readonly Queue<TwinObservationInput> _boundedQueue = new();
    private readonly List<TwinAuditEntryV1> _auditTrail = new();
    private readonly ITimeSource _timeSource;
    private readonly Action<TwinObservationInput>? _workerHook;

    public string SessionId { get; }
    public string VehicleId { get; }
    public string ExpectedProfileId { get; }
    public string ExpectedProfileHashSha256 { get; }
    public string ExpectedModelHashSha256 { get; }
    public TwinModeV1 Mode { get; }
    public TwinSessionBudget Budget { get; }

    public long ActiveEpoch { get; private set; }
    public long LastAcceptedSequence { get; private set; } = -1;
    public long AcceptedCount { get; private set; }
    public long RejectedCount { get; private set; }
    public long QueueDropCount { get; private set; }
    public long WorkerFaultCount { get; private set; }
    public bool IsDegraded { get; private set; }
    public TwinSnapshotV1? LatestSnapshot { get; private set; }

    /// <summary>
    /// Architectural invariant: LiveDigitalTwinSession NEVER holds live actuator/HydroLink write authority.
    /// Shadow and ReplayReadOnly modes have strictly zero decision impact.
    /// </summary>
    public bool CanEmitLiveCommand => false;
    public bool HasDecisionAuthority => false;
    public bool IsShadowZeroImpact => Mode is TwinModeV1.Shadow or TwinModeV1.Disabled or TwinModeV1.ReplayReadOnly;

    public LiveDigitalTwinSession(
        string vehicleId,
        string expectedProfileId,
        string expectedProfileHashSha256,
        string expectedModelHashSha256,
        ITimeSource timeSource,
        TwinModeV1 mode = TwinModeV1.Shadow,
        TwinSessionBudget? budget = null,
        long initialEpoch = 1,
        Action<TwinObservationInput>? workerHook = null)
    {
        if (string.IsNullOrWhiteSpace(vehicleId)) throw new ArgumentException("VehicleId is required.", nameof(vehicleId));
        if (string.IsNullOrWhiteSpace(expectedProfileId)) throw new ArgumentException("ProfileId is required.", nameof(expectedProfileId));
        if (string.IsNullOrWhiteSpace(expectedProfileHashSha256)) throw new ArgumentException("ProfileHashSha256 is required.", nameof(expectedProfileHashSha256));
        if (string.IsNullOrWhiteSpace(expectedModelHashSha256)) throw new ArgumentException("ModelHashSha256 is required.", nameof(expectedModelHashSha256));
        ArgumentNullException.ThrowIfNull(timeSource);

        Budget = budget ?? new TwinSessionBudget();
        Budget.Validate();

        VehicleId = vehicleId.Trim();
        ExpectedProfileId = expectedProfileId.Trim();
        ExpectedProfileHashSha256 = expectedProfileHashSha256.Trim();
        ExpectedModelHashSha256 = expectedModelHashSha256.Trim();
        _timeSource = timeSource;
        Mode = mode;
        ActiveEpoch = Math.Max(0, initialEpoch);
        _workerHook = workerHook;
        SessionId = $"twin:{VehicleId}:{ExpectedProfileId}:e{ActiveEpoch}";
    }

    public int PendingQueueCount
    {
        get { lock (_gate) return _boundedQueue.Count; }
    }

    public IReadOnlyList<TwinAuditEntryV1> GetAuditTrailSnapshot()
    {
        lock (_gate)
        {
            return _auditTrail.ToArray();
        }
    }

    public void AdvanceEpoch(long newEpoch)
    {
        lock (_gate)
        {
            if (newEpoch <= ActiveEpoch)
            {
                throw new ArgumentOutOfRangeException(nameof(newEpoch), $"New epoch {newEpoch} must exceed active epoch {ActiveEpoch}.");
            }

            ActiveEpoch = newEpoch;
            LastAcceptedSequence = -1;
            _boundedQueue.Clear();
        }
    }

    /// <summary>
    /// Enqueues an observation into the vehicle's bounded twin queue without blocking the autonomy loop.
    /// If the queue is at capacity, drops the incoming item deterministically and records an audit entry.
    /// </summary>
    public TwinIngestionStatusV1 TryEnqueue(TwinObservationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (Mode == TwinModeV1.Disabled)
        {
            return TwinIngestionStatusV1.Disabled;
        }

        lock (_gate)
        {
            if (_boundedQueue.Count >= Budget.MaxQueueDepth)
            {
                QueueDropCount++;
                RecordAuditLocked(input.Epoch, input.Sequence, TwinIngestionStatusV1.DroppedQueueFull,
                    $"Bounded twin queue full (capacity={Budget.MaxQueueDepth}); dropped without blocking classic autonomy.");
                return TwinIngestionStatusV1.DroppedQueueFull;
            }

            _boundedQueue.Enqueue(input);
            return TwinIngestionStatusV1.Accepted;
        }
    }

    /// <summary>
    /// Drains up to <paramref name="maxItems"/> queued observations through the isolated twin worker.
    /// Any worker exception is caught and isolated so the caller's critical loop is never disrupted.
    /// </summary>
    public IReadOnlyList<TwinIngestionResult> DrainBounded(int maxItems = 4, CancellationToken ct = default)
    {
        var results = new List<TwinIngestionResult>();
        int processed = 0;

        while (processed < maxItems && !ct.IsCancellationRequested)
        {
            TwinObservationInput? next;
            lock (_gate)
            {
                if (_boundedQueue.Count == 0)
                {
                    break;
                }

                next = _boundedQueue.Dequeue();
            }

            results.Add(IngestDirect(next));
            processed++;
        }

        return results;
    }

    /// <summary>
    /// Synchronously validates and ingests one observation into this vehicle's isolated twin session.
    /// </summary>
    public TwinIngestionResult IngestDirect(TwinObservationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (Mode == TwinModeV1.Disabled)
        {
            return new TwinIngestionResult(TwinIngestionStatusV1.Disabled, null, "Twin session is disabled.");
        }

        lock (_gate)
        {
            // 1. Strict NO-TRUTH boundary: SimulationTruth is NEVER accepted as twin input!
            if (input.SourceDomain is DataSourceDomainV1.Unknown or DataSourceDomainV1.SimulationTruth)
            {
                return RejectLocked(input, TwinIngestionStatusV1.RejectedTruthSource,
                    $"SourceDomain '{input.SourceDomain}' is forbidden in Active Digital Twin (no-truth invariant).");
            }

            // 2. Strict vehicle, profile, and model hash validation.
            if (!string.Equals(input.VehicleId?.Trim(), VehicleId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(input.ProfileId?.Trim(), ExpectedProfileId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(input.ProfileHashSha256?.Trim(), ExpectedProfileHashSha256, StringComparison.OrdinalIgnoreCase))
            {
                return RejectLocked(input, TwinIngestionStatusV1.RejectedProfileMismatch,
                    $"Profile/vehicle mismatch: expected ({VehicleId}, {ExpectedProfileId}, {ExpectedProfileHashSha256}), got ({input.VehicleId}, {input.ProfileId}, {input.ProfileHashSha256}).");
            }

            if (!string.Equals(input.ModelHashSha256?.Trim(), ExpectedModelHashSha256, StringComparison.OrdinalIgnoreCase))
            {
                return RejectLocked(input, TwinIngestionStatusV1.RejectedModelHashMismatch,
                    $"Model hash mismatch: expected '{ExpectedModelHashSha256}', got '{input.ModelHashSha256}'.");
            }

            // 3. Coordinate frame / axis convention check.
            if (!string.Equals(input.FrameId?.Trim(), Budget.ExpectedFrameId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(input.AxisConvention?.Trim(), Budget.ExpectedAxisConvention, StringComparison.OrdinalIgnoreCase))
            {
                return RejectLocked(input, TwinIngestionStatusV1.RejectedFrameMismatch,
                    $"Frame/axis mismatch: expected ({Budget.ExpectedFrameId}/{Budget.ExpectedAxisConvention}), got ({input.FrameId}/{input.AxisConvention}).");
            }

            // 4. Epoch and monotonic sequence check.
            if (input.Epoch < ActiveEpoch || (input.Epoch == ActiveEpoch && input.Sequence <= LastAcceptedSequence))
            {
                return RejectLocked(input, TwinIngestionStatusV1.RejectedStaleEpoch,
                    $"Stale epoch/sequence rejected: active=(e{ActiveEpoch}, seq>{LastAcceptedSequence}), got=(e{input.Epoch}, seq={input.Sequence}).");
            }

            // 5. Finite numeric validation.
            if (!IsFiniteVec(input.EstimatedPositionWorldM) ||
                !IsFiniteVec(input.EstimatedVelocityWorldMps) ||
                !IsFiniteVec(input.CommandedForceBodyN) ||
                !double.IsFinite(input.SimulationTimeSeconds) ||
                !double.IsFinite(input.PositionUncertaintyStdM) || input.PositionUncertaintyStdM < 0.0 ||
                !double.IsFinite(input.VelocityUncertaintyStdMps) || input.VelocityUncertaintyStdMps < 0.0)
            {
                return RejectLocked(input, TwinIngestionStatusV1.RejectedInvalidValues,
                    "Observation contains non-finite numeric or negative uncertainty values.");
            }

            // 6. Freshness check using injected ITimeSource (never raw DateTime.UtcNow!).
            DateTime nowUtc = _timeSource.UtcNow;
            double ageSeconds = (nowUtc - input.SampleTimestampUtc).TotalSeconds;
            if (ageSeconds < -0.5 || ageSeconds > Budget.MaxSnapshotAgeSeconds)
            {
                return RejectLocked(input, TwinIngestionStatusV1.RejectedStaleTimestamp,
                    $"Sample freshness age {ageSeconds:F3}s outside allowed [0, {Budget.MaxSnapshotAgeSeconds:F3}]s window.");
            }

            // 7. Isolated worker hook execution (faults are contained and never propagate into autonomy).
            try
            {
                _workerHook?.Invoke(input);
            }
            catch (Exception ex)
            {
                WorkerFaultCount++;
                IsDegraded = true;
                RecordAuditLocked(input.Epoch, input.Sequence, TwinIngestionStatusV1.WorkerFaultIsolated,
                    $"Twin worker fault isolated ({ex.GetType().Name}): {ex.Message}");
                return new TwinIngestionResult(TwinIngestionStatusV1.WorkerFaultIsolated, null, ex.Message);
            }

            if (input.Epoch > ActiveEpoch)
            {
                ActiveEpoch = input.Epoch;
            }

            LastAcceptedSequence = input.Sequence;
            AcceptedCount++;

            Vec3 measured = input.MeasuredForceBodyN ?? Vec3.Zero;
            double clampedAge = Math.Max(0.0, ageSeconds);
            string digest = ComputeDeterministicDigest(input, measured, Mode);

            var snapshot = new TwinSnapshotV1
            {
                SchemaVersion = TwinSnapshotV1.Version,
                SchemaId = TwinSnapshotV1.SchemaIdValue,
                SessionId = SessionId,
                VehicleId = VehicleId,
                Epoch = input.Epoch,
                Sequence = input.Sequence,
                TimestampUtc = input.SampleTimestampUtc,
                SimulationTimeSeconds = input.SimulationTimeSeconds,
                FrameId = Budget.ExpectedFrameId,
                AxisConvention = Budget.ExpectedAxisConvention,
                UnitSystem = "SI",
                ProfileId = ExpectedProfileId,
                ProfileHashSha256 = ExpectedProfileHashSha256,
                ModelHashSha256 = ExpectedModelHashSha256,
                SourceDomain = input.SourceDomain,
                Mode = Mode,
                FreshnessAgeSeconds = clampedAge,
                IsFresh = clampedAge <= Budget.MaxSnapshotAgeSeconds,
                PositionUncertaintyStdM = input.PositionUncertaintyStdM,
                VelocityUncertaintyStdMps = input.VelocityUncertaintyStdMps,
                PosX = input.EstimatedPositionWorldM.X,
                PosY = input.EstimatedPositionWorldM.Y,
                PosZ = input.EstimatedPositionWorldM.Z,
                VelX = input.EstimatedVelocityWorldMps.X,
                VelY = input.EstimatedVelocityWorldMps.Y,
                VelZ = input.EstimatedVelocityWorldMps.Z,
                RollDeg = input.EstimatedOrientation.RollDeg,
                PitchDeg = input.EstimatedOrientation.PitchDeg,
                YawDeg = input.EstimatedOrientation.YawDeg,
                CommandedForceX = input.CommandedForceBodyN.X,
                CommandedForceY = input.CommandedForceBodyN.Y,
                CommandedForceZ = input.CommandedForceBodyN.Z,
                MeasuredForceX = measured.X,
                MeasuredForceY = measured.Y,
                MeasuredForceZ = measured.Z,
                HasMeasuredFeedback = input.MeasuredForceBodyN.HasValue,
                CanEmitLiveCommand = false,
                SnapshotDigestSha256 = digest
            };

            LatestSnapshot = snapshot;
            RecordAuditLocked(input.Epoch, input.Sequence, TwinIngestionStatusV1.Accepted, "Twin snapshot committed.");
            return new TwinIngestionResult(TwinIngestionStatusV1.Accepted, snapshot, "Accepted.");
        }
    }

    private TwinIngestionResult RejectLocked(TwinObservationInput input, TwinIngestionStatusV1 status, string reason)
    {
        RejectedCount++;
        RecordAuditLocked(input.Epoch, input.Sequence, status, reason);
        return new TwinIngestionResult(status, null, reason);
    }

    private void RecordAuditLocked(long epoch, long seq, TwinIngestionStatusV1 status, string reason)
    {
        if (_auditTrail.Count >= 512)
        {
            _auditTrail.RemoveAt(0);
        }

        _auditTrail.Add(new TwinAuditEntryV1(_timeSource.UtcNow, VehicleId, epoch, seq, status, reason));
    }

    private static bool IsFiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static string ComputeDeterministicDigest(TwinObservationInput input, Vec3 measured, TwinModeV1 mode)
    {
        string payload = string.Format(
            CultureInfo.InvariantCulture,
            "{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7:F6}|{8:F6},{9:F6},{10:F6}|{11:F6},{12:F6},{13:F6}|{14:F6},{15:F6},{16:F6}|{17:F6},{18:F6},{19:F6}",
            input.VehicleId,
            input.Epoch,
            input.Sequence,
            input.ProfileId,
            input.ProfileHashSha256,
            input.ModelHashSha256,
            (int)mode,
            input.SimulationTimeSeconds,
            input.EstimatedPositionWorldM.X,
            input.EstimatedPositionWorldM.Y,
            input.EstimatedPositionWorldM.Z,
            input.EstimatedVelocityWorldMps.X,
            input.EstimatedVelocityWorldMps.Y,
            input.EstimatedVelocityWorldMps.Z,
            input.CommandedForceBodyN.X,
            input.CommandedForceBodyN.Y,
            input.CommandedForceBodyN.Z,
            measured.X,
            measured.Y,
            measured.Z);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}

/// <summary>
/// Multi-vehicle Live Digital Twin runtime coordinator managing isolated per-vehicle sessions (HYD-ADT-01).
/// </summary>
public sealed class LiveDigitalTwinRuntime
{
    private readonly ConcurrentDictionary<string, LiveDigitalTwinSession> _sessions =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> RegisteredVehicleIds => _sessions.Keys.ToArray();

    public LiveDigitalTwinSession RegisterVehicleSession(
        string vehicleId,
        string expectedProfileId,
        string expectedProfileHashSha256,
        string expectedModelHashSha256,
        ITimeSource timeSource,
        TwinModeV1 mode = TwinModeV1.Shadow,
        TwinSessionBudget? budget = null,
        long initialEpoch = 1,
        Action<TwinObservationInput>? workerHook = null)
    {
        var session = new LiveDigitalTwinSession(
            vehicleId,
            expectedProfileId,
            expectedProfileHashSha256,
            expectedModelHashSha256,
            timeSource,
            mode,
            budget,
            initialEpoch,
            workerHook);

        if (!_sessions.TryAdd(session.VehicleId, session))
        {
            throw new InvalidOperationException($"Digital Twin session already registered for vehicle '{session.VehicleId}'.");
        }

        return session;
    }

    public bool TryGetSession(string vehicleId, out LiveDigitalTwinSession? session) =>
        _sessions.TryGetValue(vehicleId, out session);

    public TwinIngestionResult IngestForVehicle(TwinObservationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!_sessions.TryGetValue(input.VehicleId, out var session))
        {
            return new TwinIngestionResult(
                TwinIngestionStatusV1.RejectedProfileMismatch,
                null,
                $"No isolated Digital Twin session registered for vehicle '{input.VehicleId}'.");
        }

        return session.IngestDirect(input);
    }
}

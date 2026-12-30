using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Fusion.Estimation;

namespace Hydronom.Core.Perception.Localization;

public enum CooperativeRejectionReason
{
    None = 0,
    DuplicateObservation = 1,
    CircularDependency = 2,
    StaleObservation = 3,
    CoordinateFrameMismatch = 4,
    ClockSkewOrFutureTimestamp = 5,
    TargetVehicleMismatch = 6,
    InvalidNumericalData = 7,
    MahalanobisOutlierRejected = 8,
    EstimatorNotInitialized = 9
}

public sealed record CooperativeAidMessage(
    string ObservationId,
    string ObservingVehicleId,
    string TargetVehicleId,
    string SensorId,
    string Modality,
    DateTime CaptureTimestampUtc,
    DateTime SentTimestampUtc,
    string CoordinateFrame,
    Vec3 EstimatedTargetWorldPosition,
    Vec3 TargetPositionStdM,
    double Confidence01,
    IReadOnlyList<string> DependencyVehicleChain,
    string? SharedLandmarkId = null)
{
    public string CanonicalOriginKey =>
        $"{ObservingVehicleId.Trim().ToLowerInvariant()}|{TargetVehicleId.Trim().ToLowerInvariant()}|{SensorId.Trim().ToLowerInvariant()}|{CaptureTimestampUtc.ToUniversalTime().Ticks}";
}

public sealed record CooperativeCorrectionAuditRecord(
    string EventId,
    string TargetVehicleId,
    string AssistingVehicleId,
    string ObservationId,
    DateTime AppliedUtc,
    bool Accepted,
    CooperativeRejectionReason RejectionReason,
    string Detail,
    double? CovarianceIntersectionOmega,
    double PositionStdBeforeM,
    double PositionStdAfterM,
    double CorrectionMagnitudeM);

public sealed record CooperativeLocalizationOptions
{
    public string ExpectedCoordinateFrame { get; init; } = "map";
    public double MaxObservationAgeSeconds { get; init; } = 3.0;
    public double MaxFutureClockSkewSeconds { get; init; } = 0.5;
    public double OutlierSigmaGate { get; init; } = 4.5;
    public double MinConfidenceThreshold { get; init; } = 0.25;
}

/// <summary>
/// P13.3 Section 5: Inter-vehicle Cooperative Localization Engine with provably conservative
/// Covariance Intersection (CI), full provenance lineage tracking, and 8-layer defense against:
///   1. Duplicate / double-fused observations
///   2. Unknown cross-correlation (solved via Covariance Intersection)
///   3. Circular rumour / information-loop sharing (via DependencyVehicleChain)
///   4. Stale observations
///   5. Coordinate frame mismatches
///   6. Clock skew / future timestamps
///   7. Target vehicle ID mismatches
///   8. Artificial covariance collapse
/// </summary>
public sealed class CooperativeLocalizationEngine
{
    private readonly string _localVehicleId;
    private readonly GnssDeniedErrorStateKalmanEstimator _estimator;
    private readonly CooperativeLocalizationOptions _opt;
    private readonly HashSet<string> _seenObservationIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenOriginKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activeDependencyVehicles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CooperativeCorrectionAuditRecord> _auditLog = new();
    private long _eventSeq;

    public CooperativeLocalizationEngine(
        string localVehicleId,
        GnssDeniedErrorStateKalmanEstimator estimator,
        CooperativeLocalizationOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(localVehicleId))
            throw new ArgumentException("localVehicleId is required.", nameof(localVehicleId));
        _localVehicleId = localVehicleId.Trim();
        _estimator = estimator ?? throw new ArgumentNullException(nameof(estimator));
        _opt = options ?? new CooperativeLocalizationOptions();
        _activeDependencyVehicles.Add(_localVehicleId);
    }

    public string LocalVehicleId => _localVehicleId;
    public IReadOnlyList<CooperativeCorrectionAuditRecord> AuditLog => _auditLog;

    /// <summary>
    /// Current provenance lineage to stamp on any outgoing cooperative observations sent BY this vehicle.
    /// Includes this vehicle plus every peer whose cooperative aid contributed to its current pose.
    /// </summary>
    public IReadOnlyList<string> GetOutgoingDependencyChain() =>
        _activeDependencyVehicles.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>
    /// Call when this vehicle regains independent GNSS anchor (clears prior peer dependency lineage).
    /// </summary>
    public void ResetDependencyLineageOnIndependentAnchor()
    {
        _activeDependencyVehicles.Clear();
        _activeDependencyVehicles.Add(_localVehicleId);
    }

    public CooperativeCorrectionAuditRecord EvaluateAndApply(CooperativeAidMessage msg, DateTime localNowUtc)
    {
        _eventSeq++;
        string eventId = $"coop-evt-{_eventSeq:D5}";
        double stdBefore = _estimator.LastHealthSnapshot?.Covariance.HorizontalPositionStdM ?? 0.0;

        CooperativeCorrectionAuditRecord Reject(CooperativeRejectionReason reason, string detail)
        {
            var rec = new CooperativeCorrectionAuditRecord(
                eventId, _localVehicleId, msg?.ObservingVehicleId ?? "UNKNOWN",
                msg?.ObservationId ?? "UNKNOWN", localNowUtc,
                Accepted: false, reason, detail, null, stdBefore, stdBefore, 0.0);
            _auditLog.Add(rec);
            return rec;
        }

        if (msg is null || string.IsNullOrWhiteSpace(msg.ObservationId) || string.IsNullOrWhiteSpace(msg.ObservingVehicleId))
            return Reject(CooperativeRejectionReason.InvalidNumericalData, "Missing observation or observer ID.");

        if (!_estimator.IsInitialized)
            return Reject(CooperativeRejectionReason.EstimatorNotInitialized, "Local ESKF is not initialized.");

        // 1. Target Vehicle ID check
        if (!string.Equals(msg.TargetVehicleId, _localVehicleId, StringComparison.OrdinalIgnoreCase))
            return Reject(CooperativeRejectionReason.TargetVehicleMismatch, $"Target '{msg.TargetVehicleId}' != local '{_localVehicleId}'.");

        // 2. Self-observation & Circular Dependency Loop check!
        if (string.Equals(msg.ObservingVehicleId, _localVehicleId, StringComparison.OrdinalIgnoreCase) ||
            (msg.DependencyVehicleChain is not null &&
             msg.DependencyVehicleChain.Any(v => string.Equals(v, _localVehicleId, StringComparison.OrdinalIgnoreCase))))
        {
            return Reject(CooperativeRejectionReason.CircularDependency,
                $"Circular dependency detected: '{_localVehicleId}' already in sender chain [{string.Join(",", msg.DependencyVehicleChain ?? Array.Empty<string>())}].");
        }

        // 3. Coordinate Frame check
        if (!string.Equals(msg.CoordinateFrame, _opt.ExpectedCoordinateFrame, StringComparison.OrdinalIgnoreCase))
            return Reject(CooperativeRejectionReason.CoordinateFrameMismatch, $"Frame '{msg.CoordinateFrame}' != expected '{_opt.ExpectedCoordinateFrame}'.");

        // 4. Numerical & uncertainty validity check
        if (!double.IsFinite(msg.EstimatedTargetWorldPosition.X) || !double.IsFinite(msg.EstimatedTargetWorldPosition.Y) || !double.IsFinite(msg.EstimatedTargetWorldPosition.Z) ||
            !double.IsFinite(msg.TargetPositionStdM.X) || msg.TargetPositionStdM.X <= 0 ||
            !double.IsFinite(msg.TargetPositionStdM.Y) || msg.TargetPositionStdM.Y <= 0 ||
            !double.IsFinite(msg.TargetPositionStdM.Z) || msg.TargetPositionStdM.Z <= 0 ||
            !double.IsFinite(msg.Confidence01) || msg.Confidence01 < _opt.MinConfidenceThreshold || msg.Confidence01 > 1.0)
        {
            return Reject(CooperativeRejectionReason.InvalidNumericalData, "Non-finite pose, invalid std, or low confidence.");
        }

        // 5. Clock skew / future timestamp check
        double leadS = (msg.CaptureTimestampUtc - localNowUtc).TotalSeconds;
        if (leadS > _opt.MaxFutureClockSkewSeconds)
            return Reject(CooperativeRejectionReason.ClockSkewOrFutureTimestamp, $"Future timestamp lead={leadS:F2}s > {_opt.MaxFutureClockSkewSeconds:F2}s.");

        // 6. Stale observation check
        double ageS = (localNowUtc - msg.CaptureTimestampUtc).TotalSeconds;
        if (ageS > _opt.MaxObservationAgeSeconds)
            return Reject(CooperativeRejectionReason.StaleObservation, $"Stale observation age={ageS:F2}s > {_opt.MaxObservationAgeSeconds:F2}s.");

        // 7. Duplicate / double-fusion guard
        string originKey = msg.CanonicalOriginKey;
        if (_seenObservationIds.Contains(msg.ObservationId) || _seenOriginKeys.Contains(originKey))
            return Reject(CooperativeRejectionReason.DuplicateObservation, $"Duplicate observation '{msg.ObservationId}' or origin '{originKey}'.");

        // 8. Spatial Mahalanobis outlier check against combined local + external uncertainty
        var localPos = _estimator.EstimatedPositionWorld;
        double dx = msg.EstimatedTargetWorldPosition.X - localPos.X;
        double dy = msg.EstimatedTargetWorldPosition.Y - localPos.Y;
        double dist2D = Math.Sqrt(dx * dx + dy * dy);
        double extHorizStd = Math.Sqrt(msg.TargetPositionStdM.X * msg.TargetPositionStdM.X + msg.TargetPositionStdM.Y * msg.TargetPositionStdM.Y);
        double combinedStd = Math.Sqrt(Math.Max(0.25, stdBefore * stdBefore) + extHorizStd * extHorizStd);
        if (dist2D > _opt.OutlierSigmaGate * combinedStd && dist2D > 12.0)
        {
            return Reject(CooperativeRejectionReason.MahalanobisOutlierRejected,
                $"Outlier distance {dist2D:F2}m > {_opt.OutlierSigmaGate:F1} * combinedStd ({combinedStd:F2}m).");
        }

        // Fuse via provably conservative Covariance Intersection (CI)!
        bool applied = _estimator.ApplyCovarianceIntersectionPositionUpdate(
            msg.EstimatedTargetWorldPosition,
            msg.TargetPositionStdM,
            out double omega,
            out double actualStdBefore,
            out double actualStdAfter,
            out double corrMag);

        if (!applied)
            return Reject(CooperativeRejectionReason.InvalidNumericalData, "CI update failed numerical checks.");

        _seenObservationIds.Add(msg.ObservationId);
        _seenOriginKeys.Add(originKey);
        _activeDependencyVehicles.Add(msg.ObservingVehicleId);
        if (msg.DependencyVehicleChain is not null)
        {
            foreach (var dep in msg.DependencyVehicleChain)
                if (!string.IsNullOrWhiteSpace(dep)) _activeDependencyVehicles.Add(dep.Trim());
        }

        var accepted = new CooperativeCorrectionAuditRecord(
            eventId, _localVehicleId, msg.ObservingVehicleId, msg.ObservationId, localNowUtc,
            Accepted: true, CooperativeRejectionReason.None,
            $"CI fused ({msg.Modality}) omega={omega:F2}, corr={corrMag:F2}m, std {actualStdBefore:F2}->{actualStdAfter:F2}m.",
            omega, actualStdBefore, actualStdAfter, corrMag);
        _auditLog.Add(accepted);
        return accepted;
    }
}

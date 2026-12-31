using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Planning.Dynamic;

public enum ObstacleObservationSource
{
    StaticChart = 0,
    Lidar = 1,
    Sonar = 2,
    Camera = 3,
    Radar = 4,
    ExternalTrack = 5
}

public enum DynamicObstacleLifecycleState
{
    ActiveObserved = 0,
    /// <summary>
    /// Observation TTL expired without a confirming clearing observation.
    /// NEVER assumed free space; remains a conservative blocking hazard until cleared.
    /// </summary>
    UnknownExpired = 1,
    /// <summary>
    /// Explicitly confirmed empty by a fresh sensor observation covering this location.
    /// </summary>
    ClearedByFreshObservation = 2
}

public sealed record StaticObstacleEntry(
    string ObstacleId,
    Vec3 PositionWorldM,
    double RadiusM)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ObstacleId))
            throw new ArgumentException("ObstacleId is required.", nameof(ObstacleId));
        if (!double.IsFinite(PositionWorldM.X) || !double.IsFinite(PositionWorldM.Y) || !double.IsFinite(PositionWorldM.Z))
            throw new ArgumentException($"Static obstacle '{ObstacleId}' position must be finite.");
        if (!double.IsFinite(RadiusM) || RadiusM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(RadiusM), $"Static obstacle '{ObstacleId}' radius must be finite and positive.");
    }
}

public sealed record DynamicObstacleEntry(
    string ObstacleId,
    Vec3 PositionWorldM,
    double RadiusM,
    double UncertaintyRadiusM,
    ObstacleObservationSource ObservationSource,
    DateTime ObservedUtc,
    DateTime ExpiresUtc,
    double Confidence,
    Vec3 VelocityWorldMps = default)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ObstacleId))
            throw new ArgumentException("ObstacleId is required.", nameof(ObstacleId));
        if (ObservationSource == ObstacleObservationSource.StaticChart)
            throw new ArgumentException("Dynamic obstacle cannot use StaticChart source.", nameof(ObservationSource));
        if (!double.IsFinite(PositionWorldM.X) || !double.IsFinite(PositionWorldM.Y) || !double.IsFinite(PositionWorldM.Z))
            throw new ArgumentException($"Dynamic obstacle '{ObstacleId}' position must be finite.");
        if (!double.IsFinite(VelocityWorldMps.X) || !double.IsFinite(VelocityWorldMps.Y) || !double.IsFinite(VelocityWorldMps.Z))
            throw new ArgumentException($"Dynamic obstacle '{ObstacleId}' velocity must be finite.");
        if (!double.IsFinite(RadiusM) || RadiusM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(RadiusM), "RadiusM must be finite and positive.");
        if (!double.IsFinite(UncertaintyRadiusM) || UncertaintyRadiusM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(UncertaintyRadiusM), "UncertaintyRadiusM must be finite and non-negative.");
        if (ObservedUtc == default || ObservedUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("ObservedUtc must be valid UTC.", nameof(ObservedUtc));
        if (ExpiresUtc == default || ExpiresUtc.Kind != DateTimeKind.Utc || ExpiresUtc <= ObservedUtc)
            throw new ArgumentException("ExpiresUtc must be valid UTC strictly after ObservedUtc.", nameof(ExpiresUtc));
        if (!double.IsFinite(Confidence) || Confidence <= 0.0 || Confidence > 1.0)
            throw new ArgumentOutOfRangeException(nameof(Confidence), "Confidence must be within (0, 1].");
    }
}

public sealed record ResolvedObstacleHazard(
    string ObstacleId,
    Vec3 PositionWorldM,
    double EffectiveRadiusM,
    bool IsStatic,
    ObstacleObservationSource Source,
    DynamicObstacleLifecycleState LifecycleState,
    DateTime? ObservedUtc,
    DateTime? ExpiresUtc,
    Vec3 VelocityWorldMps = default);

/// <summary>
/// Separates static charted world obstacles from perception-fed dynamic obstacles with explicit
/// <see cref="ObstacleObservationSource"/> and <c>ExpiresUtc</c> TTL tracking (HYD-F05-03).
///
/// Safety invariant: An expired dynamic obstacle transitions to <see cref="DynamicObstacleLifecycleState.UnknownExpired"/>
/// (NOT free space) and continues to block planning until a fresh confirming sensor observation clears that region.
/// </summary>
public sealed class PerceptionObstacleMap
{
    private sealed class DynamicRecord
    {
        public required DynamicObstacleEntry Entry { get; set; }
        public DateTime? ClearedByFreshObservationUtc { get; set; }
        public ObstacleObservationSource? ClearedBySource { get; set; }
    }

    private readonly object _sync = new();
    private readonly Dictionary<string, StaticObstacleEntry> _staticObstacles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DynamicRecord> _dynamicObstacles = new(StringComparer.Ordinal);
    private long _revision;

    public long Revision
    {
        get { lock (_sync) return _revision; }
    }

    public void UpsertStaticObstacle(StaticObstacleEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        entry.Validate();
        lock (_sync)
        {
            _staticObstacles[entry.ObstacleId.Trim()] = entry with { ObstacleId = entry.ObstacleId.Trim() };
            _revision++;
        }
    }

    public void UpsertDynamicObstacle(DynamicObstacleEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        entry.Validate();
        lock (_sync)
        {
            string id = entry.ObstacleId.Trim();
            _dynamicObstacles[id] = new DynamicRecord
            {
                Entry = entry with { ObstacleId = id },
                ClearedByFreshObservationUtc = null,
                ClearedBySource = null
            };
            _revision++;
        }
    }

    /// <summary>
    /// Records a fresh sensor observation confirming that a spherical region is obstacle-free.
    /// Only dynamic obstacles inside this region whose <c>ObservedUtc &lt;= observationUtc</c>
    /// are transitioned to <see cref="DynamicObstacleLifecycleState.ClearedByFreshObservation"/>.
    /// Static charted obstacles are NEVER erased by a dynamic sensor sweep.
    /// </summary>
    public int RecordClearingObservation(
        Vec3 regionCenterWorldM,
        double clearRadiusM,
        ObstacleObservationSource source,
        DateTime observationUtc)
    {
        if (!double.IsFinite(regionCenterWorldM.X) || !double.IsFinite(regionCenterWorldM.Y) || !double.IsFinite(regionCenterWorldM.Z))
            throw new ArgumentException("Region center must be finite.", nameof(regionCenterWorldM));
        if (!double.IsFinite(clearRadiusM) || clearRadiusM <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(clearRadiusM));
        if (source == ObstacleObservationSource.StaticChart)
            throw new ArgumentException("Clearing observation must come from a perception sensor.", nameof(source));
        if (observationUtc == default || observationUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("observationUtc must be valid UTC.", nameof(observationUtc));

        int cleared = 0;
        lock (_sync)
        {
            foreach (var rec in _dynamicObstacles.Values)
            {
                if (rec.ClearedByFreshObservationUtc.HasValue)
                    continue;
                if (observationUtc < rec.Entry.ObservedUtc)
                    continue;

                double dist = (rec.Entry.PositionWorldM - regionCenterWorldM).Length;
                if (dist <= clearRadiusM)
                {
                    rec.ClearedByFreshObservationUtc = observationUtc;
                    rec.ClearedBySource = source;
                    cleared++;
                }
            }

            if (cleared > 0)
                _revision++;
        }
        return cleared;
    }

    public DynamicObstacleLifecycleState GetDynamicState(string obstacleId, DateTime evaluationUtc)
    {
        if (evaluationUtc == default || evaluationUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("evaluationUtc must be valid UTC.", nameof(evaluationUtc));

        lock (_sync)
        {
            if (!_dynamicObstacles.TryGetValue(obstacleId, out var rec))
                throw new KeyNotFoundException($"Unknown dynamic obstacle '{obstacleId}'.");

            if (rec.ClearedByFreshObservationUtc.HasValue && evaluationUtc >= rec.ClearedByFreshObservationUtc.Value)
                return DynamicObstacleLifecycleState.ClearedByFreshObservation;

            return evaluationUtc <= rec.Entry.ExpiresUtc
                ? DynamicObstacleLifecycleState.ActiveObserved
                : DynamicObstacleLifecycleState.UnknownExpired;
        }
    }

    /// <summary>
    /// Returns all obstacles that MUST be avoided at <paramref name="evaluationUtc"/>:
    /// static obstacles, active dynamic obstacles, AND <see cref="DynamicObstacleLifecycleState.UnknownExpired"/>
    /// obstacles (with conservative uncertainty inflation). Cleared obstacles are excluded.
    /// </summary>
    public IReadOnlyList<ResolvedObstacleHazard> GetBlockingHazards(DateTime evaluationUtc)
    {
        if (evaluationUtc == default || evaluationUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("evaluationUtc must be valid UTC.", nameof(evaluationUtc));

        var list = new List<ResolvedObstacleHazard>();
        lock (_sync)
        {
            foreach (var s in _staticObstacles.Values.OrderBy(o => o.ObstacleId, StringComparer.Ordinal))
            {
                list.Add(new ResolvedObstacleHazard(
                    ObstacleId: s.ObstacleId,
                    PositionWorldM: s.PositionWorldM,
                    EffectiveRadiusM: s.RadiusM,
                    IsStatic: true,
                    Source: ObstacleObservationSource.StaticChart,
                    LifecycleState: DynamicObstacleLifecycleState.ActiveObserved,
                    ObservedUtc: null,
                    ExpiresUtc: null));
            }

            foreach (var rec in _dynamicObstacles.Values.OrderBy(o => o.Entry.ObstacleId, StringComparer.Ordinal))
            {
                if (rec.ClearedByFreshObservationUtc.HasValue && evaluationUtc >= rec.ClearedByFreshObservationUtc.Value)
                    continue;

                bool expired = evaluationUtc > rec.Entry.ExpiresUtc;
                var state = expired
                    ? DynamicObstacleLifecycleState.UnknownExpired
                    : DynamicObstacleLifecycleState.ActiveObserved;

                // Expired unknown region gets conservative uncertainty inflation (never shrunk to free!)
                double extraUnknownPadding = expired ? Math.Max(0.25, rec.Entry.UncertaintyRadiusM * 0.5) : 0.0;
                double effectiveRadius = rec.Entry.RadiusM + rec.Entry.UncertaintyRadiusM + extraUnknownPadding;

                list.Add(new ResolvedObstacleHazard(
                    ObstacleId: rec.Entry.ObstacleId,
                    PositionWorldM: rec.Entry.PositionWorldM,
                    EffectiveRadiusM: effectiveRadius,
                    IsStatic: false,
                    Source: rec.Entry.ObservationSource,
                    LifecycleState: state,
                    ObservedUtc: rec.Entry.ObservedUtc,
                    ExpiresUtc: rec.Entry.ExpiresUtc,
                    VelocityWorldMps: rec.Entry.VelocityWorldMps));
            }
        }

        return list;
    }
}

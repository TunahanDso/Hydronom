using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Coordinates;

/// <summary>
/// Bounded, thread-safe SE(3) dynamic transform history implementing <see cref="IDynamicFrameTransformSource"/>
/// with exact capture-timestamp LERP+SLERP interpolation, strict vehicle-frame ownership validation, and
/// fail-closed out-of-range / gap rejection (never substitutes arbitrary nearest transforms) (HYD-P02).
/// </summary>
public sealed class DynamicFrameTransformHistory : IDynamicFrameTransformSource
{
    private readonly record struct TimestampedTransform(DateTime TimestampUtc, RigidTransform3D Transform);

    private readonly object _sync = new();
    private readonly string _vehicleId;
    private readonly string? _requiredVehicleFramePrefix;
    private readonly TimeSpan _maxHistoryRetention;
    private readonly TimeSpan _maxInterpolationGap;
    private readonly Dictionary<(FrameId Parent, FrameId Child), List<TimestampedTransform>> _edges = new();

    public DynamicFrameTransformHistory(
        string vehicleId,
        TimeSpan? maxHistoryRetention = null,
        TimeSpan? maxInterpolationGap = null,
        string? requiredVehicleFramePrefix = null)
    {
        if (string.IsNullOrWhiteSpace(vehicleId))
            throw new ArgumentException("vehicleId is required.", nameof(vehicleId));

        var retention = maxHistoryRetention ?? TimeSpan.FromSeconds(10.0);
        var gap = maxInterpolationGap ?? TimeSpan.FromMilliseconds(250.0);
        if (retention <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxHistoryRetention), "maxHistoryRetention must be positive.");
        if (gap <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxInterpolationGap), "maxInterpolationGap must be positive.");

        _vehicleId = vehicleId.Trim();
        _requiredVehicleFramePrefix = string.IsNullOrWhiteSpace(requiredVehicleFramePrefix) ? null : requiredVehicleFramePrefix.Trim();
        _maxHistoryRetention = retention;
        _maxInterpolationGap = gap;
    }

    public string VehicleId => _vehicleId;
    public TimeSpan MaxHistoryRetention => _maxHistoryRetention;
    public TimeSpan MaxInterpolationGap => _maxInterpolationGap;

    /// <summary>
    /// Records a timestamped dynamic transform edge <c>T_parent_child(timestampUtc)</c>.
    /// Rejects non-UTC timestamps, invalid transforms, out-of-order regressions, and frames owned by another vehicle.
    /// </summary>
    public void RecordTransform(
        FrameId parentFrame,
        FrameId childFrame,
        RigidTransform3D parentFromChild,
        DateTime timestampUtc,
        string? sourceVehicleId = null)
    {
        if (!parentFrame.IsValid)
            throw new ArgumentException("parentFrame must be valid.", nameof(parentFrame));
        if (!childFrame.IsValid)
            throw new ArgumentException("childFrame must be valid.", nameof(childFrame));
        if (parentFrame == childFrame)
            throw new ArgumentException("Dynamic edge cannot be a self-loop.", nameof(childFrame));
        if (!parentFromChild.IsValid)
            throw new ArgumentException("parentFromChild must be a valid finite rigid transform.", nameof(parentFromChild));
        if (timestampUtc == default || timestampUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("timestampUtc must be valid UTC.", nameof(timestampUtc));

        if (!string.IsNullOrWhiteSpace(sourceVehicleId) &&
            !string.Equals(sourceVehicleId.Trim(), _vehicleId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"VEHICLE_FRAME_MISMATCH: History belongs to '{_vehicleId}', rejected transform from '{sourceVehicleId}'.");
        }

        if (_requiredVehicleFramePrefix is not null &&
            childFrame != FrameId.Map && childFrame != FrameId.Odom &&
            !childFrame.Value.StartsWith(_requiredVehicleFramePrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"WRONG_VEHICLE_FRAME: Frame '{childFrame}' does not match required prefix '{_requiredVehicleFramePrefix}' for vehicle '{_vehicleId}'.");
        }

        var key = (parentFrame, childFrame);
        lock (_sync)
        {
            if (!_edges.TryGetValue(key, out var list))
            {
                list = new List<TimestampedTransform>(64);
                _edges[key] = list;
            }

            if (list.Count > 0 && timestampUtc < list[^1].TimestampUtc)
                throw new InvalidOperationException($"NON_MONOTONIC_TRANSFORM_TIMESTAMP: {timestampUtc:O} < {list[^1].TimestampUtc:O}.");

            if (list.Count > 0 && timestampUtc == list[^1].TimestampUtc)
                list[^1] = new TimestampedTransform(timestampUtc, parentFromChild);
            else
                list.Add(new TimestampedTransform(timestampUtc, parentFromChild));

            DateTime cutoff = timestampUtc - _maxHistoryRetention;
            while (list.Count > 2 && list[1].TimestampUtc < cutoff)
                list.RemoveAt(0);
        }
    }

    /// <summary>
    /// Attempts exact SE(3) interpolation for <paramref name="parentFrame"/> -&gt; <paramref name="childFrame"/>
    /// at <paramref name="atUtc"/>. Fails closed when <paramref name="atUtc"/> is outside the recorded span
    /// or inside a gap exceeding <see cref="MaxInterpolationGap"/> (never returns an arbitrary nearest sample).
    /// </summary>
    public bool TryInterpolateEdge(
        FrameId parentFrame,
        FrameId childFrame,
        DateTime atUtc,
        out RigidTransform3D transform,
        out string reason)
    {
        if (atUtc == default || atUtc.Kind != DateTimeKind.Utc)
        {
            transform = default;
            reason = "INVALID_TIMESTAMP_UTC";
            return false;
        }

        lock (_sync)
        {
            if (!_edges.TryGetValue((parentFrame, childFrame), out var list) || list.Count == 0)
            {
                transform = default;
                reason = "EDGE_NOT_FOUND";
                return false;
            }

            if (atUtc < list[0].TimestampUtc)
            {
                transform = default;
                reason = "TIMESTAMP_BEFORE_HISTORY_WINDOW";
                return false;
            }

            if (atUtc > list[^1].TimestampUtc)
            {
                transform = default;
                reason = "TIMESTAMP_AFTER_HISTORY_WINDOW";
                return false;
            }

            // Binary search for bracketing interval [lo, hi] where list[lo].TimestampUtc <= atUtc <= list[hi].TimestampUtc
            int lo = 0;
            int hi = list.Count - 1;
            while (lo + 1 < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (list[mid].TimestampUtc <= atUtc)
                    lo = mid;
                else
                    hi = mid;
            }

            var a = list[lo];
            var b = list[hi];

            if (atUtc == a.TimestampUtc)
            {
                transform = a.Transform;
                reason = "EXACT_SAMPLE";
                return true;
            }

            if (atUtc == b.TimestampUtc)
            {
                transform = b.Transform;
                reason = "EXACT_SAMPLE";
                return true;
            }

            TimeSpan span = b.TimestampUtc - a.TimestampUtc;
            if (span > _maxInterpolationGap)
            {
                transform = default;
                reason = $"INTERPOLATION_GAP_EXCEEDED({span.TotalMilliseconds:F1}ms>{_maxInterpolationGap.TotalMilliseconds:F1}ms)";
                return false;
            }

            double alpha = (atUtc - a.TimestampUtc).TotalSeconds / span.TotalSeconds;
            transform = InterpolateSe3(a.Transform, b.Transform, alpha);
            reason = "INTERPOLATED_SLERP";
            return true;
        }
    }

    public IReadOnlyList<FrameTransformEdge> GetDynamicEdges(DateTime? atUtc = null)
    {
        var result = new List<FrameTransformEdge>();
        lock (_sync)
        {
            foreach (var kv in _edges)
            {
                var (parent, child) = kv.Key;
                var list = kv.Value;
                if (list.Count == 0)
                    continue;

                if (atUtc is null)
                {
                    var latest = list[^1];
                    result.Add(new FrameTransformEdge(parent, child, latest.Transform, IsStatic: false, TimestampUtc: latest.TimestampUtc));
                }
                else if (TryInterpolateEdge(parent, child, atUtc.Value, out var interp, out _))
                {
                    result.Add(new FrameTransformEdge(parent, child, interp, IsStatic: false, TimestampUtc: atUtc.Value));
                }
                // Out-of-range or gapped timestamps intentionally omit the edge -> fail-closed resolution!
            }
        }
        return result;
    }

    /// <summary>
    /// Exact SE(3) geodesic interpolation: linear translation + shortest-arc unit quaternion SLERP.
    /// </summary>
    public static RigidTransform3D InterpolateSe3(RigidTransform3D a, RigidTransform3D b, double alpha)
    {
        double t = Math.Clamp(alpha, 0.0, 1.0);
        var trans = a.TranslationM * (1.0 - t) + b.TranslationM * t;

        double qw1 = a.Qw, qx1 = a.Qx, qy1 = a.Qy, qz1 = a.Qz;
        double qw2 = b.Qw, qx2 = b.Qx, qy2 = b.Qy, qz2 = b.Qz;

        double dot = qw1 * qw2 + qx1 * qx2 + qy1 * qy2 + qz1 * qz2;
        if (dot < 0.0)
        {
            // Take shortest arc on S^3
            dot = -dot;
            qw2 = -qw2; qx2 = -qx2; qy2 = -qy2; qz2 = -qz2;
        }

        double s0, s1;
        if (dot > 0.999995)
        {
            s0 = 1.0 - t;
            s1 = t;
        }
        else
        {
            double theta = Math.Acos(Math.Clamp(dot, -1.0, 1.0));
            double invSin = 1.0 / Math.Sin(theta);
            s0 = Math.Sin((1.0 - t) * theta) * invSin;
            s1 = Math.Sin(t * theta) * invSin;
        }

        return RigidTransform3D.FromTranslationAndQuaternion(
            trans,
            s0 * qw1 + s1 * qw2,
            s0 * qx1 + s1 * qx2,
            s0 * qy1 + s1 * qy2,
            s0 * qz1 + s1 * qz2);
    }
}

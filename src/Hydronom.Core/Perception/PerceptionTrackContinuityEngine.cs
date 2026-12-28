using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Perception;

public enum SpaceVisibilityState
{
    OutOfFovUnknown = 0,
    OccludedUnknown = 1,
    ObservedFree = 2,
    ObservedOccupied = 3
}

public enum TrackLifecycleState
{
    Tentative = 0,
    Confirmed = 1,
    OccludedCoasting = 2,
    Lost = 3
}

public sealed record SensorFovScan(
    Vec3 SensorOriginWorldM,
    double SensorYawRad,
    double HorizontalHalfFovRad,
    double MaxRangeM,
    DateTime CaptureUtc);

public sealed record OccluderSphere(string Id, Vec3 CenterWorldM, double RadiusM);

public sealed record RawTargetDetection(
    string DetectionId,
    Vec3 PositionWorldM,
    double Confidence,
    DateTime CaptureUtc);

public sealed record TrackedObjectState(
    string TrackId,
    TrackLifecycleState State,
    Vec3 PositionWorldM,
    Vec3 VelocityWorldMps,
    DateTime LastReliableObservationUtc,
    double ObservationAgeSeconds,
    int ConsecutiveHits,
    int ConsecutiveMisses,
    double Confidence);

public sealed record TrackContinuityMetrics(
    int IdSwitchCount,
    int MissedTruthCount,
    int ConfirmedFalseAlarmCount,
    int MatchedTruthSteps);

/// <summary>
/// Multi-target perception track continuity and space-visibility engine (HYD-P03).
/// Separates scan geometry, field-of-view, occlusion shadows, and unknown space (never treats unknown as free),
/// maintains velocity-predicted track identity across crossings and temporary occlusions, and filters single-frame ghosts.
/// </summary>
public sealed class PerceptionTrackContinuityEngine
{
    private sealed class MutableTrack
    {
        public required string TrackId { get; init; }
        public TrackLifecycleState State { get; set; }
        public Vec3 PositionWorldM { get; set; }
        public Vec3 VelocityWorldMps { get; set; }
        public DateTime LastUpdatedUtc { get; set; }
        public DateTime LastReliableObservationUtc { get; set; }
        public int ConsecutiveHits { get; set; }
        public int ConsecutiveMisses { get; set; }
        public double Confidence { get; set; }
    }

    private readonly double _associationGateM;
    private readonly int _minHitsToConfirm;
    private readonly double _maxOcclusionCoastSec;
    private readonly int _maxVisibleMissesBeforeLost;
    private readonly List<MutableTrack> _tracks = new();
    private int _nextTrackNumber = 1;

    public PerceptionTrackContinuityEngine(
        double associationGateM = 2.5,
        int minHitsToConfirm = 2,
        double maxOcclusionCoastSec = 3.0,
        int maxVisibleMissesBeforeLost = 2)
    {
        if (!double.IsFinite(associationGateM) || associationGateM <= 0.0) throw new ArgumentOutOfRangeException(nameof(associationGateM));
        if (minHitsToConfirm <= 0) throw new ArgumentOutOfRangeException(nameof(minHitsToConfirm));
        if (!double.IsFinite(maxOcclusionCoastSec) || maxOcclusionCoastSec <= 0.0) throw new ArgumentOutOfRangeException(nameof(maxOcclusionCoastSec));
        if (maxVisibleMissesBeforeLost <= 0) throw new ArgumentOutOfRangeException(nameof(maxVisibleMissesBeforeLost));

        _associationGateM = associationGateM;
        _minHitsToConfirm = minHitsToConfirm;
        _maxOcclusionCoastSec = maxOcclusionCoastSec;
        _maxVisibleMissesBeforeLost = maxVisibleMissesBeforeLost;
    }

    /// <summary>
    /// Classifies a 3D world point relative to a sensor scan and known occluders.
    /// Out-of-FOV and shadowed points are strictly classified as Unknown (NEVER ObservedFree).
    /// </summary>
    public static SpaceVisibilityState ClassifySpacePoint(
        Vec3 pointWorldM,
        SensorFovScan scan,
        IReadOnlyList<OccluderSphere> occluders,
        IReadOnlyList<RawTargetDetection>? occupiedDetections = null,
        double occupiedRadiusM = 0.5)
    {
        var rel = pointWorldM - scan.SensorOriginWorldM;
        double range = rel.Length;
        if (range > scan.MaxRangeM)
            return SpaceVisibilityState.OutOfFovUnknown;

        if (range > 1e-9)
        {
            double bearing = Math.Atan2(rel.Y, rel.X);
            double dAngle = Math.Abs(WrapAngleRad(bearing - scan.SensorYawRad));
            if (dAngle > scan.HorizontalHalfFovRad)
                return SpaceVisibilityState.OutOfFovUnknown;
        }

        // Check if ray from sensor to point is occluded by any closer sphere occluder
        if (occluders is not null && range > 1e-6)
        {
            var dir = rel / range;
            foreach (var occ in occluders)
            {
                var toOcc = occ.CenterWorldM - scan.SensorOriginWorldM;
                double proj = Vec3.Dot(toOcc, dir);
                if (proj <= 0.0 || proj >= range - occ.RadiusM)
                    continue;
                double perpSq = Math.Max(0.0, Vec3.Dot(toOcc, toOcc) - proj * proj);
                if (perpSq <= occ.RadiusM * occ.RadiusM)
                    return SpaceVisibilityState.OccludedUnknown;
            }
        }

        if (occupiedDetections is not null)
        {
            foreach (var d in occupiedDetections)
            {
                if ((d.PositionWorldM - pointWorldM).Length <= occupiedRadiusM)
                    return SpaceVisibilityState.ObservedOccupied;
            }
        }

        return SpaceVisibilityState.ObservedFree;
    }

    public IReadOnlyList<TrackedObjectState> UpdateScan(
        SensorFovScan scan,
        IReadOnlyList<RawTargetDetection> detections,
        IReadOnlyList<OccluderSphere>? occluders = null)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(detections);
        var occList = occluders ?? Array.Empty<OccluderSphere>();
        DateTime nowUtc = scan.CaptureUtc;

        // 1. Constant-velocity prediction for active tracks
        foreach (var tr in _tracks)
        {
            if (tr.State == TrackLifecycleState.Lost) continue;
            double dt = Math.Max(0.0, (nowUtc - tr.LastUpdatedUtc).TotalSeconds);
            tr.PositionWorldM += tr.VelocityWorldMps * dt;
            tr.LastUpdatedUtc = nowUtc;
        }

        // 2. Global minimum-distance gated assignment across predicted active tracks & detections
        var activeTracks = _tracks.Where(t => t.State != TrackLifecycleState.Lost).ToList();
        var candidatePairs = new List<(MutableTrack Track, int DetIndex, double Dist)>();
        for (int ti = 0; ti < activeTracks.Count; ti++)
        {
            for (int di = 0; di < detections.Count; di++)
            {
                double dist = (detections[di].PositionWorldM - activeTracks[ti].PositionWorldM).Length;
                if (dist <= _associationGateM)
                    candidatePairs.Add((activeTracks[ti], di, dist));
            }
        }

        var matchedTracks = new HashSet<MutableTrack>();
        var matchedDetections = new HashSet<int>();
        foreach (var pair in candidatePairs.OrderBy(p => p.Dist))
        {
            if (matchedTracks.Contains(pair.Track) || matchedDetections.Contains(pair.DetIndex))
                continue;

            matchedTracks.Add(pair.Track);
            matchedDetections.Add(pair.DetIndex);

            var det = detections[pair.DetIndex];
            double dtObs = (nowUtc - pair.Track.LastReliableObservationUtc).TotalSeconds;
            if (dtObs > 1e-4)
            {
                // Smooth alpha-beta velocity update
                var measuredVel = (det.PositionWorldM - (pair.Track.PositionWorldM - pair.Track.VelocityWorldMps * dtObs)) / dtObs;
                // Reconstruct previous reliable position cleanly using predicted - v*dt
                double beta = pair.Track.ConsecutiveHits <= 1 ? 0.85 : 0.45;
                pair.Track.VelocityWorldMps = pair.Track.VelocityWorldMps * (1.0 - beta) + measuredVel * beta;
            }

            pair.Track.PositionWorldM = det.PositionWorldM;
            pair.Track.LastReliableObservationUtc = nowUtc;
            pair.Track.ConsecutiveHits++;
            pair.Track.ConsecutiveMisses = 0;
            pair.Track.Confidence = Math.Clamp(0.5 * pair.Track.Confidence + 0.5 * det.Confidence, 0.0, 1.0);

            if (pair.Track.ConsecutiveHits >= _minHitsToConfirm)
                pair.Track.State = TrackLifecycleState.Confirmed;
        }

        // 3. Age unmatched tracks: distinguish Occluded/OutOfFov (coast) vs ObservedFree (missed!)
        foreach (var tr in activeTracks)
        {
            if (matchedTracks.Contains(tr)) continue;
            tr.ConsecutiveMisses++;
            double ageSec = (nowUtc - tr.LastReliableObservationUtc).TotalSeconds;
            var vis = ClassifySpacePoint(tr.PositionWorldM, scan, occList);

            if (tr.State == TrackLifecycleState.Tentative)
            {
                // Single-scan ghost did not repeat -> drop immediately!
                tr.State = TrackLifecycleState.Lost;
                continue;
            }

            if (vis is SpaceVisibilityState.OccludedUnknown or SpaceVisibilityState.OutOfFovUnknown)
            {
                if (ageSec <= _maxOcclusionCoastSec)
                {
                    tr.State = TrackLifecycleState.OccludedCoasting;
                    tr.Confidence = Math.Max(0.15, tr.Confidence * 0.90);
                }
                else
                {
                    tr.State = TrackLifecycleState.Lost;
                }
            }
            else if (tr.ConsecutiveMisses >= _maxVisibleMissesBeforeLost)
            {
                tr.State = TrackLifecycleState.Lost;
            }
        }

        // 4. Spawn new Tentative tracks for unmatched detections (requires _minHitsToConfirm before Confirmed!)
        for (int di = 0; di < detections.Count; di++)
        {
            if (matchedDetections.Contains(di)) continue;
            var det = detections[di];
            _tracks.Add(new MutableTrack
            {
                TrackId = $"trk-{_nextTrackNumber++:D4}",
                State = _minHitsToConfirm <= 1 ? TrackLifecycleState.Confirmed : TrackLifecycleState.Tentative,
                PositionWorldM = det.PositionWorldM,
                VelocityWorldMps = Vec3.Zero,
                LastUpdatedUtc = nowUtc,
                LastReliableObservationUtc = nowUtc,
                ConsecutiveHits = 1,
                ConsecutiveMisses = 0,
                Confidence = det.Confidence
            });
        }

        return _tracks
            .Where(t => t.State != TrackLifecycleState.Lost)
            .Select(t => new TrackedObjectState(
                t.TrackId,
                t.State,
                t.PositionWorldM,
                t.VelocityWorldMps,
                t.LastReliableObservationUtc,
                Math.Max(0.0, (nowUtc - t.LastReliableObservationUtc).TotalSeconds),
                t.ConsecutiveHits,
                t.ConsecutiveMisses,
                t.Confidence))
            .ToArray();
    }

    /// <summary>
    /// Scores confirmed/coasting tracks against labeled ground-truth objects per step, counting
    /// ID switches, misses, and confirmed false alarms.
    /// </summary>
    public static TrackContinuityMetrics EvaluateAgainstLabeledWorld(
        IReadOnlyList<IReadOnlyDictionary<string, Vec3>> labeledTruthPerStep,
        IReadOnlyList<IReadOnlyList<TrackedObjectState>> trackerOutputsPerStep,
        double matchThresholdM = 1.5)
    {
        int idSwitches = 0;
        int misses = 0;
        int falseAlarms = 0;
        int matchedSteps = 0;
        var lastTrackByTruthId = new Dictionary<string, string>(StringComparer.Ordinal);

        for (int s = 0; s < labeledTruthPerStep.Count; s++)
        {
            var truths = labeledTruthPerStep[s];
            var confirmed = trackerOutputsPerStep[s]
                .Where(t => t.State is TrackLifecycleState.Confirmed or TrackLifecycleState.OccludedCoasting)
                .ToList();

            var usedTracks = new HashSet<string>(StringComparer.Ordinal);

            foreach (var kv in truths)
            {
                var best = confirmed
                    .Where(t => !usedTracks.Contains(t.TrackId))
                    .Select(t => (Track: t, Dist: (t.PositionWorldM - kv.Value).Length))
                    .Where(x => x.Dist <= matchThresholdM)
                    .OrderBy(x => x.Dist)
                    .FirstOrDefault();

                if (best.Track is null)
                {
                    misses++;
                    continue;
                }

                usedTracks.Add(best.Track.TrackId);
                matchedSteps++;
                if (lastTrackByTruthId.TryGetValue(kv.Key, out var prevId) &&
                    !string.Equals(prevId, best.Track.TrackId, StringComparison.Ordinal))
                {
                    idSwitches++;
                }
                lastTrackByTruthId[kv.Key] = best.Track.TrackId;
            }

            falseAlarms += confirmed.Count(t => !usedTracks.Contains(t.TrackId));
        }

        return new TrackContinuityMetrics(idSwitches, misses, falseAlarms, matchedSteps);
    }

    private static double WrapAngleRad(double a)
    {
        double w = (a + Math.PI) % (2.0 * Math.PI);
        if (w < 0.0) w += 2.0 * Math.PI;
        return w - Math.PI;
    }
}

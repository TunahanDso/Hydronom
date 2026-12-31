using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Observations;
using Hydronom.Core.Perception.World;

namespace Hydronom.Core.Perception.Tracking;

public enum TrackLifecycleState
{
    Tentative = 0,
    Confirmed = 1,
    Coasting = 2,
    Lost = 3,
    Reacquired = 4
}

public enum TrackMotionState
{
    Unknown = 0,
    Static = 1,
    Moving = 2
}

public sealed record MultiVehicleTrackerOptions
{
    public double AssociationGateMeters { get; init; } = 12.0;
    public double ReacquisitionGateMeters { get; init; } = 22.0;
    public double ProcessNoiseMps { get; init; } = 0.6;
    public double CoastingAfterSeconds { get; init; } = 6.0;
    public double LostAfterSeconds { get; init; } = 18.0;
    public double ConfirmMinConfidence { get; init; } = 0.85;
    public int ConfirmMinIndependentObservations { get; init; } = 2;
    public double ConfidenceDecayPerSecond { get; init; } = 0.015;
    public double MismatchSigmaThreshold { get; init; } = 3.2;
}

public sealed record ObservationIngestionResult(
    bool Accepted,
    string? TrackId,
    bool CreatedNewTrack,
    bool ReacquiredTrack,
    bool DuplicateOrEchoSuppressed,
    bool ClassificationConflictDetected,
    bool SpatialMismatchDetected,
    string Reason);

public sealed record TrackedObjectSnapshot(
    string TrackId,
    string CoordinateFrame,
    WorldSarObjectCategory Classification,
    Vec3 PositionWorld,
    Vec3 VelocityWorld,
    double PositionUncertaintyM,
    double Confidence01,
    TrackLifecycleState TrackState,
    int DistinctSourceVehicleCount,
    int DistinctSourceSensorCount,
    int TotalAcceptedObservations,
    int SuppressedEchoCount,
    int ConflictCount,
    int MismatchCount,
    DateTime FirstObservedUtc,
    DateTime LastObservedUtc,
    IReadOnlyList<string> ContributingVehicles,
    IReadOnlyList<WorldSarObjectCategory> ConflictingClassifications,
    int CorrelatedEvidenceCount = 0,
    IReadOnlyList<string>? ObservedSharedErrorTags = null,
    TrackMotionState MotionState = TrackMotionState.Unknown,
    string? PrimaryOriginVehicleId = null);

/// <summary>
/// P13 Section 11: Multi-sensor and multi-vehicle object tracker &amp; fusion engine.
///
/// Key guarantees:
/// - Associates observations of the same physical object across distinct sensors &amp; vehicles.
/// - Strictly prevents confidence echo/inflation: re-transmitting or duplicating an observation from
///   the same original (SourceVehicleId, SensorId, CaptureTimestampUtc) or ObservationId is suppressed
///   and NEVER increases track confidence or decreases uncertainty.
/// - Tracks conflicting classifications, spatial mismatches, velocity prediction, age-based uncertainty growth,
///   and Tentative -> Confirmed -> Coasting -> Lost -> Reacquired lifecycle transitions.
/// </summary>
public sealed class MultiVehicleObjectTracker
{
    private readonly MultiVehicleTrackerOptions _opt;
    private readonly Dictionary<string, MutableTrack> _tracks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _globalSeenObservationIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _globalSeenOriginKeys = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private long _nextTrackSeq;

    public MultiVehicleObjectTracker(MultiVehicleTrackerOptions? options = null)
    {
        _opt = options ?? new MultiVehicleTrackerOptions();
    }

    public ObservationIngestionResult Ingest(PerceptionObservation observation, DateTime currentUtc)
    {
        if (observation is null)
            return new(false, null, false, false, false, false, false, "NULL_OBSERVATION");

        if (!observation.HasValidContract(out var failReason))
            return new(false, null, false, false, false, false, false, $"INVALID_CONTRACT:{failReason}");

        if (observation.IsExpiredAt(currentUtc))
            return new(false, null, false, false, false, false, false, "EXPIRED_OBSERVATION");

        lock (_sync)
        {
            AdvanceLifecycleLocked(currentUtc);

            // ANTI-ECHO & DUPLICATE GUARD:
            // Suppress exact duplicate ObservationId OR relayed copy of the exact same original capture!
            string originKey = observation.CanonicalOriginKey;
            if (_globalSeenObservationIds.Contains(observation.ObservationId) ||
                _globalSeenOriginKeys.Contains(originKey))
            {
                // Attribute suppression to existing matching track if any
                foreach (var t in _tracks.Values)
                {
                    if (t.SeenObservationIds.Contains(observation.ObservationId) || t.SeenOriginKeys.Contains(originKey))
                    {
                        t.SuppressedEchoCount++;
                        return new(false, t.TrackId, false, false, true, false, false, "DUPLICATE_OR_ECHO_SUPPRESSED");
                    }
                }
                return new(false, null, false, false, true, false, false, "DUPLICATE_OR_ECHO_SUPPRESSED");
            }

            // Find closest track in same CoordinateFrame within association / re-acquisition gate
            MutableTrack? bestTrack = null;
            double bestDist = double.PositiveInfinity;

            foreach (var track in _tracks.Values)
            {
                if (!string.Equals(track.CoordinateFrame, observation.CoordinateFrame, StringComparison.OrdinalIgnoreCase))
                    continue;

                var predictedPos = PredictPosition(track, observation.CaptureTimestampUtc);
                double dist = Distance3D(predictedPos, observation.PositionEstimate);
                double gate = track.State == TrackLifecycleState.Lost
                    ? _opt.ReacquisitionGateMeters
                    : Math.Max(_opt.AssociationGateMeters, 2.5 * (track.UncertaintyM + observation.MeasurementUncertaintyM));

                if (dist <= gate && dist < bestDist)
                {
                    bestDist = dist;
                    bestTrack = track;
                }
            }

            _globalSeenObservationIds.Add(observation.ObservationId);
            _globalSeenOriginKeys.Add(originKey);

            if (bestTrack is null)
            {
                _nextTrackSeq++;
                string trackId = $"trk-{_nextTrackSeq:D5}";
                var created = new MutableTrack(trackId, observation);
                created.SeenObservationIds.Add(observation.ObservationId);
                created.SeenOriginKeys.Add(originKey);
                if (observation.Confidence01 >= _opt.ConfirmMinConfidence)
                    created.State = TrackLifecycleState.Confirmed;
                _tracks[trackId] = created;

                return new(true, trackId, CreatedNewTrack: true, ReacquiredTrack: false,
                    DuplicateOrEchoSuppressed: false, ClassificationConflictDetected: false,
                    SpatialMismatchDetected: false, Reason: "TRACK_CREATED");
            }

            // Associate with existing track
            bool wasLost = bestTrack.State == TrackLifecycleState.Lost;
            var predPos = PredictPosition(bestTrack, observation.CaptureTimestampUtc);
            double residual = Distance3D(predPos, observation.PositionEstimate);
            double combinedSigma = Math.Max(0.25, Math.Sqrt(
                bestTrack.UncertaintyM * bestTrack.UncertaintyM +
                observation.MeasurementUncertaintyM * observation.MeasurementUncertaintyM));
            bool spatialMismatch = residual > _opt.MismatchSigmaThreshold * combinedSigma;
            if (spatialMismatch) bestTrack.MismatchCount++;

            bool classConflict = bestTrack.Classification != observation.Classification &&
                                 observation.Classification != WorldSarObjectCategory.Unknown;
            if (classConflict)
            {
                bestTrack.ConflictCount++;
                bestTrack.ConflictingClasses.Add(observation.Classification);
            }

            // Inverse-variance weighted position fusion
            double dt = (observation.CaptureTimestampUtc - bestTrack.LastObservedUtc).TotalSeconds;
            double varOld = Math.Max(0.04, bestTrack.UncertaintyM * bestTrack.UncertaintyM +
                                           Math.Pow(_opt.ProcessNoiseMps * Math.Max(0.0, dt), 2));
            double varNew = Math.Max(0.04, observation.MeasurementUncertaintyM * observation.MeasurementUncertaintyM);
            double wNew = varOld / (varOld + varNew);
            double wOld = 1.0 - wNew;

            var prevPos = bestTrack.PositionWorld;
            var fusedPos = new Vec3(
                wOld * predPos.X + wNew * observation.PositionEstimate.X,
                wOld * predPos.Y + wNew * observation.PositionEstimate.Y,
                wOld * predPos.Z + wNew * observation.PositionEstimate.Z);

            // Velocity estimate update (direct velocity measurement or finite-difference smoothing)
            if (observation.VelocityEstimate is { } measVel)
            {
                bestTrack.VelocityWorld = new Vec3(
                    0.5 * bestTrack.VelocityWorld.X + 0.5 * measVel.X,
                    0.5 * bestTrack.VelocityWorld.Y + 0.5 * measVel.Y,
                    0.5 * bestTrack.VelocityWorld.Z + 0.5 * measVel.Z);
            }
            else if (dt > 0.15 && dt < 15.0)
            {
                var impliedVel = new Vec3(
                    (fusedPos.X - prevPos.X) / dt,
                    (fusedPos.Y - prevPos.Y) / dt,
                    (fusedPos.Z - prevPos.Z) / dt);
                bestTrack.VelocityWorld = new Vec3(
                    0.65 * bestTrack.VelocityWorld.X + 0.35 * impliedVel.X,
                    0.65 * bestTrack.VelocityWorld.Y + 0.35 * impliedVel.Y,
                    0.65 * bestTrack.VelocityWorld.Z + 0.35 * impliedVel.Z);
            }

            bestTrack.PositionWorld = fusedPos;
            bestTrack.UncertaintyM = Math.Sqrt(1.0 / (1.0 / varOld + 1.0 / varNew));
            if (spatialMismatch)
                bestTrack.UncertaintyM *= 1.25;

            // Independent vs correlated-error confidence fusion
            bool sharedErrorCorrelated = !string.IsNullOrWhiteSpace(observation.SharedErrorSourceTag) &&
                                         bestTrack.SharedErrorTags.Contains(observation.SharedErrorSourceTag.Trim());
            if (sharedErrorCorrelated)
                bestTrack.CorrelatedEvidenceCount++;
            if (!string.IsNullOrWhiteSpace(observation.SharedErrorSourceTag))
                bestTrack.SharedErrorTags.Add(observation.SharedErrorSourceTag.Trim());

            if (classConflict)
            {
                bestTrack.Confidence01 = Clamp(bestTrack.Confidence01 * 0.90, 0.1, 0.98);
                // Only switch dominant class if incoming observation has strictly higher confidence and no prior majority
                if (observation.Confidence01 > bestTrack.Confidence01 + 0.15 && bestTrack.TotalAcceptedObservations <= 2)
                    bestTrack.Classification = observation.Classification;
            }
            else if (spatialMismatch)
            {
                bestTrack.Confidence01 = Clamp(bestTrack.Confidence01 * 0.92, 0.1, 0.98);
            }
            else
            {
                // Shared error source (e.g. common GNSS datum bias or common fog layer) discounts confidence gain!
                double independenceGain = sharedErrorCorrelated ? 0.25 : 0.65;
                double combined = 1.0 - (1.0 - bestTrack.Confidence01) * (1.0 - observation.Confidence01 * independenceGain);
                bestTrack.Confidence01 = Clamp(combined, 0.05, 0.99);
                if (sharedErrorCorrelated)
                    bestTrack.UncertaintyM = Math.Max(bestTrack.UncertaintyM, Math.Min(bestTrack.UncertaintyM, observation.MeasurementUncertaintyM) * 0.92);
            }

            bestTrack.TotalAcceptedObservations++;
            bestTrack.ContributingVehicles.Add(observation.SourceVehicleId);
            bestTrack.ContributingSensors.Add($"{observation.SourceVehicleId}:{observation.SensorId}");
            bestTrack.SeenObservationIds.Add(observation.ObservationId);
            bestTrack.SeenOriginKeys.Add(originKey);
            if (observation.CaptureTimestampUtc > bestTrack.LastObservedUtc)
                bestTrack.LastObservedUtc = observation.CaptureTimestampUtc;

            if (wasLost)
            {
                bestTrack.State = TrackLifecycleState.Reacquired;
            }
            else if (bestTrack.TotalAcceptedObservations >= _opt.ConfirmMinIndependentObservations ||
                     bestTrack.Confidence01 >= _opt.ConfirmMinConfidence)
            {
                bestTrack.State = TrackLifecycleState.Confirmed;
            }

            return new(true, bestTrack.TrackId, CreatedNewTrack: false, ReacquiredTrack: wasLost,
                DuplicateOrEchoSuppressed: false, ClassificationConflictDetected: classConflict,
                SpatialMismatchDetected: spatialMismatch, Reason: wasLost ? "TRACK_REACQUIRED" : "TRACK_UPDATED");
        }
    }

    public void AdvanceTime(DateTime currentUtc)
    {
        lock (_sync)
            AdvanceLifecycleLocked(currentUtc);
    }

    /// <summary>
    /// P13.3 Section 6: Merges active tracks in the same coordinate frame whose predicted positions
    /// have converged within <paramref name="mergeGateMeters"/> with compatible classifications,
    /// preserving all contributing vehicles, sensors, and anti-echo origin keys.
    /// </summary>
    public int MergeConvergentTracks(DateTime currentUtc, double mergeGateMeters = 6.0)
    {
        lock (_sync)
        {
            AdvanceLifecycleLocked(currentUtc);
            int mergedCount = 0;
            var ids = _tracks.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            var removed = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < ids.Count; i++)
            {
                if (removed.Contains(ids[i])) continue;
                var primary = _tracks[ids[i]];
                if (primary.State == TrackLifecycleState.Lost) continue;
                var pPos = PredictPosition(primary, currentUtc);

                for (int j = i + 1; j < ids.Count; j++)
                {
                    if (removed.Contains(ids[j])) continue;
                    var secondary = _tracks[ids[j]];
                    if (secondary.State == TrackLifecycleState.Lost) continue;
                    if (!string.Equals(primary.CoordinateFrame, secondary.CoordinateFrame, StringComparison.OrdinalIgnoreCase))
                        continue;

                    bool classCompatible = primary.Classification == secondary.Classification ||
                                           primary.Classification == WorldSarObjectCategory.Unknown ||
                                           secondary.Classification == WorldSarObjectCategory.Unknown;
                    if (!classCompatible) continue;

                    var sPos = PredictPosition(secondary, currentUtc);
                    if (Distance3D(pPos, sPos) > mergeGateMeters) continue;

                    // Fuse secondary into primary via inverse-variance weighting
                    double v1 = Math.Max(0.04, primary.UncertaintyM * primary.UncertaintyM);
                    double v2 = Math.Max(0.04, secondary.UncertaintyM * secondary.UncertaintyM);
                    double w2 = v1 / (v1 + v2);
                    double w1 = 1.0 - w2;
                    primary.PositionWorld = new Vec3(
                        w1 * pPos.X + w2 * sPos.X,
                        w1 * pPos.Y + w2 * sPos.Y,
                        w1 * pPos.Z + w2 * sPos.Z);
                    primary.VelocityWorld = new Vec3(
                        w1 * primary.VelocityWorld.X + w2 * secondary.VelocityWorld.X,
                        w1 * primary.VelocityWorld.Y + w2 * secondary.VelocityWorld.Y,
                        w1 * primary.VelocityWorld.Z + w2 * secondary.VelocityWorld.Z);
                    primary.UncertaintyM = Math.Sqrt(1.0 / (1.0 / v1 + 1.0 / v2));

                    if (primary.Classification == WorldSarObjectCategory.Unknown)
                        primary.Classification = secondary.Classification;
                    primary.Confidence01 = Clamp(1.0 - (1.0 - primary.Confidence01) * (1.0 - secondary.Confidence01 * 0.5), 0.05, 0.99);
                    primary.TotalAcceptedObservations += secondary.TotalAcceptedObservations;
                    primary.SuppressedEchoCount += secondary.SuppressedEchoCount;
                    primary.ConflictCount += secondary.ConflictCount;
                    primary.MismatchCount += secondary.MismatchCount;
                    if (secondary.LastObservedUtc > primary.LastObservedUtc) primary.LastObservedUtc = secondary.LastObservedUtc;
                    foreach (var v in secondary.ContributingVehicles) primary.ContributingVehicles.Add(v);
                    foreach (var s in secondary.ContributingSensors) primary.ContributingSensors.Add(s);
                    foreach (var oid in secondary.SeenObservationIds) primary.SeenObservationIds.Add(oid);
                    foreach (var ok in secondary.SeenOriginKeys) primary.SeenOriginKeys.Add(ok);
                    foreach (var tag in secondary.SharedErrorTags) primary.SharedErrorTags.Add(tag);
                    if (primary.TotalAcceptedObservations >= _opt.ConfirmMinIndependentObservations)
                        primary.State = TrackLifecycleState.Confirmed;

                    _tracks.Remove(secondary.TrackId);
                    removed.Add(secondary.TrackId);
                    mergedCount++;
                }
            }
            return mergedCount;
        }
    }

    /// <summary>
    /// P13.3 Section 6: Explicitly splits a track when a verified divergent observation separates
    /// beyond <paramref name="splitThresholdMeters"/> (e.g., two nearby boats or debris separating).
    /// </summary>
    public string? TrySplitTrack(string sourceTrackId, PerceptionObservation divergentObservation, DateTime currentUtc, double splitThresholdMeters = 6.5)
    {
        if (divergentObservation is null || !divergentObservation.HasValidContract(out _))
            return null;

        lock (_sync)
        {
            if (!_tracks.TryGetValue(sourceTrackId, out var existing))
                return null;

            var predPos = PredictPosition(existing, divergentObservation.CaptureTimestampUtc);
            if (Distance3D(predPos, divergentObservation.PositionEstimate) < splitThresholdMeters)
                return null;

            _nextTrackSeq++;
            string newTrackId = $"trk-{_nextTrackSeq:D5}";
            var splitTrack = new MutableTrack(newTrackId, divergentObservation);
            splitTrack.SeenObservationIds.Add(divergentObservation.ObservationId);
            splitTrack.SeenOriginKeys.Add(divergentObservation.CanonicalOriginKey);
            _globalSeenObservationIds.Add(divergentObservation.ObservationId);
            _globalSeenOriginKeys.Add(divergentObservation.CanonicalOriginKey);
            _tracks[newTrackId] = splitTrack;
            return newTrackId;
        }
    }

    public IReadOnlyList<TrackedObjectSnapshot> GetSnapshots(DateTime currentUtc)
    {
        lock (_sync)
        {
            AdvanceLifecycleLocked(currentUtc);
            return _tracks.Values
                .OrderBy(t => t.TrackId, StringComparer.Ordinal)
                .Select(t => ToSnapshot(t, currentUtc))
                .ToArray();
        }
    }

    private void AdvanceLifecycleLocked(DateTime currentUtc)
    {
        foreach (var t in _tracks.Values)
        {
            double ageS = Math.Max(0.0, (currentUtc - t.LastObservedUtc).TotalSeconds);
            if (ageS >= _opt.LostAfterSeconds)
            {
                t.State = TrackLifecycleState.Lost;
            }
            else if (ageS >= _opt.CoastingAfterSeconds && t.State != TrackLifecycleState.Lost)
            {
                t.State = TrackLifecycleState.Coasting;
            }
        }
    }

    private TrackedObjectSnapshot ToSnapshot(MutableTrack t, DateTime currentUtc)
    {
        double ageS = Math.Max(0.0, (currentUtc - t.LastObservedUtc).TotalSeconds);
        var predPos = PredictPosition(t, currentUtc);
        double decayedConf = Clamp(t.Confidence01 * Math.Exp(-_opt.ConfidenceDecayPerSecond * ageS), 0.01, 0.99);
        double grownUnc = Math.Sqrt(t.UncertaintyM * t.UncertaintyM + Math.Pow(_opt.ProcessNoiseMps * ageS, 2));

        double speed = Math.Sqrt(
            t.VelocityWorld.X * t.VelocityWorld.X +
            t.VelocityWorld.Y * t.VelocityWorld.Y +
            t.VelocityWorld.Z * t.VelocityWorld.Z);
        double netDisp = Distance3D(t.InitialPositionWorld, t.PositionWorld);
        double spanS = Math.Max(0.0, (t.LastObservedUtc - t.FirstObservedUtc).TotalSeconds);
        var motionState = (speed >= 0.30 || netDisp >= 1.8)
            ? TrackMotionState.Moving
            : (t.TotalAcceptedObservations >= 2 && spanS >= 1.2 && speed < 0.18 && netDisp < 1.0)
                ? TrackMotionState.Static
                : TrackMotionState.Unknown;

        return new TrackedObjectSnapshot(
            t.TrackId,
            t.CoordinateFrame,
            t.Classification,
            predPos,
            t.VelocityWorld,
            grownUnc,
            decayedConf,
            t.State,
            t.ContributingVehicles.Count,
            t.ContributingSensors.Count,
            t.TotalAcceptedObservations,
            t.SuppressedEchoCount,
            t.ConflictCount,
            t.MismatchCount,
            t.FirstObservedUtc,
            t.LastObservedUtc,
            t.ContributingVehicles.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToArray(),
            t.ConflictingClasses.ToArray(),
            t.CorrelatedEvidenceCount,
            t.SharedErrorTags.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray(),
            motionState,
            t.PrimaryOriginVehicleId);
    }

    private static Vec3 PredictPosition(MutableTrack t, DateTime atUtc)
    {
        double dt = Math.Max(0.0, (atUtc - t.LastObservedUtc).TotalSeconds);
        return new Vec3(
            t.PositionWorld.X + t.VelocityWorld.X * dt,
            t.PositionWorld.Y + t.VelocityWorld.Y * dt,
            t.PositionWorld.Z + t.VelocityWorld.Z * dt);
    }

    private static double Distance3D(Vec3 a, Vec3 b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static double Clamp(double v, double min, double max) =>
        v < min ? min : (v > max ? max : v);

    private sealed class MutableTrack
    {
        public string TrackId { get; }
        public string CoordinateFrame { get; }
        public string PrimaryOriginVehicleId { get; }
        public Vec3 InitialPositionWorld { get; }
        public WorldSarObjectCategory Classification { get; set; }
        public Vec3 PositionWorld { get; set; }
        public Vec3 VelocityWorld { get; set; }
        public double UncertaintyM { get; set; }
        public double Confidence01 { get; set; }
        public TrackLifecycleState State { get; set; }
        public int TotalAcceptedObservations { get; set; }
        public int SuppressedEchoCount { get; set; }
        public int ConflictCount { get; set; }
        public int MismatchCount { get; set; }
        public int CorrelatedEvidenceCount { get; set; }
        public DateTime FirstObservedUtc { get; }
        public DateTime LastObservedUtc { get; set; }
        public HashSet<string> ContributingVehicles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ContributingSensors { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> SeenObservationIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> SeenOriginKeys { get; } = new(StringComparer.Ordinal);
        public HashSet<WorldSarObjectCategory> ConflictingClasses { get; } = new();
        public HashSet<string> SharedErrorTags { get; } = new(StringComparer.OrdinalIgnoreCase);

        public MutableTrack(string trackId, PerceptionObservation first)
        {
            TrackId = trackId;
            CoordinateFrame = first.CoordinateFrame;
            PrimaryOriginVehicleId = first.SourceVehicleId;
            InitialPositionWorld = first.PositionEstimate;
            Classification = first.Classification;
            PositionWorld = first.PositionEstimate;
            VelocityWorld = first.VelocityEstimate ?? Vec3.Zero;
            UncertaintyM = first.MeasurementUncertaintyM;
            Confidence01 = first.Confidence01;
            State = TrackLifecycleState.Tentative;
            TotalAcceptedObservations = 1;
            FirstObservedUtc = first.CaptureTimestampUtc;
            LastObservedUtc = first.CaptureTimestampUtc;
            ContributingVehicles.Add(first.SourceVehicleId);
            ContributingSensors.Add($"{first.SourceVehicleId}:{first.SensorId}");
            if (!string.IsNullOrWhiteSpace(first.SharedErrorSourceTag))
                SharedErrorTags.Add(first.SharedErrorSourceTag.Trim());
        }
    }
}

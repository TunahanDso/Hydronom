using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Observations;
using Hydronom.Core.Perception.Tracking;
using Hydronom.Core.Perception.World;

namespace Hydronom.Simulation.Perception;

/// <summary>
/// P13.2 Section 2: Strict confusion matrix counters with exact zero-denominator N/A handling.
/// Paydası sıfır olan metrikler kesinlikle null (N/A) döner; asla 1.0 veya 0.0 uydurulmaz.
/// </summary>
public sealed record ConfusionMatrixSnapshot(
    string ScopeName,
    int TruePositives,
    int TrueNegatives,
    int FalsePositives,
    int FalseNegatives)
{
    public double? Precision => (TruePositives + FalsePositives) > 0
        ? (double)TruePositives / (TruePositives + FalsePositives)
        : null;

    public double? Recall => (TruePositives + FalseNegatives) > 0
        ? (double)TruePositives / (TruePositives + FalseNegatives)
        : null;

    public double? Specificity => (TrueNegatives + FalsePositives) > 0
        ? (double)TrueNegatives / (TrueNegatives + FalsePositives)
        : null;

    public double? F1Score => (Precision.HasValue && Recall.HasValue && (Precision.Value + Recall.Value) > 0.0)
        ? (2.0 * Precision.Value * Recall.Value) / (Precision.Value + Recall.Value)
        : null;

    public double? FalsePositiveRate => (FalsePositives + TrueNegatives) > 0
        ? (double)FalsePositives / (FalsePositives + TrueNegatives)
        : null;

    public double? FalseDiscoveryRate => (TruePositives + FalsePositives) > 0
        ? (double)FalsePositives / (TruePositives + FalsePositives)
        : null;

    public double? MissedTargetRate => Recall.HasValue ? 1.0 - Recall.Value : null;

    public static string FormatMetric(double? value) =>
        value.HasValue ? value.Value.ToString("F4", CultureInfo.InvariantCulture) : "N/A";
}

public sealed record MacroAverageSnapshot(
    string GroupName,
    int TotalScopes,
    int ValidPrecisionScopes,
    double? MacroPrecision,
    int ValidRecallScopes,
    double? MacroRecall,
    int ValidSpecificityScopes,
    double? MacroSpecificity,
    int ValidF1Scopes,
    double? MacroF1,
    int ValidFprScopes,
    double? MacroFpr,
    int ValidFdrScopes,
    double? MacroFdr);

public sealed record TrackContinuityMetrics(
    int UniqueTruthObjectsObserved,
    int UniqueTruthObjectsTracked,
    int IdentitySwitches,
    int FalseMerges,
    int TrackLossEvents,
    double? MeanTimeToFirstDetectionSeconds);

/// <summary>
/// Raw ray/ping telemetry metrics kept strictly separate from object detection &amp; tracking metrics.
/// </summary>
public sealed record SensorRayReturnMetrics(
    string SensorFamily,
    long TotalBeamsOrPings,
    long ValidReturns,
    long SpuriousOrMultipathReturns)
{
    public double? ReturnRate01 => TotalBeamsOrPings > 0
        ? (double)ValidReturns / TotalBeamsOrPings
        : null;

    public double? SpuriousReturnRate01 => ValidReturns > 0
        ? (double)SpuriousOrMultipathReturns / ValidReturns
        : null;
}

/// <summary>
/// P13.2 Section 2: Independent ground-truth-to-prediction perception evaluator.
///
/// Architectural guarantee:
/// - Runtime perception &amp; tracking NEVER receive SimulationTruthId.
/// - Matching between ground-truth WorldDetectableObjects and predicted PerceptionObservations /
///   TrackedObjectSnapshots is performed exclusively inside this independent test evaluator via
///   1-to-1 spatial gating + classification comparison.
/// - Separates raw sensor rays, per-sensor object detections, per-SAR-class detections, and tracked objects.
/// </summary>
public sealed class IndependentPerceptionEvaluator
{
    private sealed class MutableCounts
    {
        public int Tp, Tn, Fp, Fn;
        public ConfusionMatrixSnapshot ToSnapshot(string name) => new(name, Tp, Tn, Fp, Fn);
    }

    private sealed class MutableRays
    {
        public long TotalBeams, ValidReturns, SpuriousReturns;
    }

    private readonly double _matchGateMeters;
    private readonly Dictionary<string, MutableCounts> _bySensor = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<WorldSarObjectCategory, MutableCounts> _byClass = new();
    private readonly Dictionary<(string Sensor, WorldSarObjectCategory Class), MutableCounts> _bySensorClass = new();
    private readonly Dictionary<(WorldSarObjectCategory TrueClass, WorldSarObjectCategory PredictedClass), int> _confusionPairs = new();
    private readonly Dictionary<string, MutableRays> _rayMetrics = new(StringComparer.OrdinalIgnoreCase);
    private readonly MutableCounts _trackCounts = new();

    // Unique-instance track continuity & identity-switch/false-merge state (strictly inside evaluator!)
    private readonly Dictionary<string, string> _truthIdToLastTrackId = new(StringComparer.Ordinal);
    private readonly HashSet<string> _truthIdsCurrentlyTracked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _uniqueTruthIdsSeen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _uniqueTruthIdsEverTracked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _truthFirstSeenTimeS = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _truthFirstDetectedTimeS = new(StringComparer.Ordinal);
    private int _identitySwitches;
    private int _falseMerges;
    private int _trackLossEvents;

    public IndependentPerceptionEvaluator(double matchGateMeters = 14.0)
    {
        _matchGateMeters = Math.Max(1.0, matchGateMeters);
    }

    public void RecordRawRays(string sensorFamily, long beamsOrPings, long validReturns, long spuriousOrMultipath)
    {
        if (!_rayMetrics.TryGetValue(sensorFamily, out var acc))
            _rayMetrics[sensorFamily] = acc = new MutableRays();
        acc.TotalBeams += Math.Max(0, beamsOrPings);
        acc.ValidReturns += Math.Max(0, validReturns);
        acc.SpuriousReturns += Math.Max(0, spuriousOrMultipath);
    }

    /// <summary>
    /// Evaluates object-level detections for a single sensor family against ground-truth objects
    /// that physically exist within that sensor's sensing envelope at capture time.
    /// Explicitly tracks per-class True Negatives (TN) across all observed SAR classes so
    /// Specificity and FPR remain well-defined even on target-rich scenes.
    /// </summary>
    public void EvaluateSensorFrame(
        string sensorFamily,
        IReadOnlyList<WorldDetectableObject> truthObjectsInEnvelope,
        IReadOnlyList<PerceptionObservation> predictions,
        double? simTimeSeconds = null)
    {
        var sensorAcc = GetOrCreate(_bySensor, sensorFamily);

        var truthClassSet = new HashSet<WorldSarObjectCategory>();
        var predClassSet = new HashSet<WorldSarObjectCategory>();
        foreach (var t in truthObjectsInEnvelope)
        {
            truthClassSet.Add(t.Category);
            _uniqueTruthIdsSeen.Add(t.SimulationTruthId);
            if (simTimeSeconds.HasValue && !_truthFirstSeenTimeS.ContainsKey(t.SimulationTruthId))
                _truthFirstSeenTimeS[t.SimulationTruthId] = simTimeSeconds.Value;
        }
        foreach (var p in predictions) predClassSet.Add(p.Classification);

        // Per-class True Negative accounting: for every SAR class absent in BOTH truth and predictions in this frame
        foreach (var cls in SarTargetDetectionModel.AllConfluenceSarClasses)
        {
            if (!truthClassSet.Contains(cls) && !predClassSet.Contains(cls))
            {
                GetOrCreate(_byClass, cls).Tn++;
                GetOrCreate(_bySensorClass, (sensorFamily, cls)).Tn++;
            }
        }

        // Empty negative frame handling (TN vs FP)
        if (truthObjectsInEnvelope.Count == 0)
        {
            if (predictions.Count == 0)
            {
                sensorAcc.Tn++;
            }
            else
            {
                foreach (var pred in predictions)
                {
                    sensorAcc.Fp++;
                    GetOrCreate(_byClass, pred.Classification).Fp++;
                    GetOrCreate(_bySensorClass, (sensorFamily, pred.Classification)).Fp++;
                }
            }
            return;
        }

        var matchedTruth = new HashSet<int>();
        var matchedPred = new HashSet<int>();

        // 1-to-1 greedy nearest-neighbor spatial matching within _matchGateMeters
        var pairs = new List<(int TruthIdx, int PredIdx, double Dist)>();
        for (int ti = 0; ti < truthObjectsInEnvelope.Count; ti++)
        {
            for (int pi = 0; pi < predictions.Count; pi++)
            {
                double d = Distance3D(truthObjectsInEnvelope[ti].CenterWorld, predictions[pi].PositionEstimate);
                if (d <= _matchGateMeters)
                    pairs.Add((ti, pi, d));
            }
        }

        foreach (var (ti, pi, _) in pairs.OrderBy(p => p.Dist))
        {
            if (matchedTruth.Contains(ti) || matchedPred.Contains(pi))
                continue;

            matchedTruth.Add(ti);
            matchedPred.Add(pi);

            var truthObj = truthObjectsInEnvelope[ti];
            var truthCls = truthObj.Category;
            var predCls = predictions[pi].Classification;

            if (truthCls == predCls)
            {
                // Exact spatial + semantic True Positive
                sensorAcc.Tp++;
                GetOrCreate(_byClass, truthCls).Tp++;
                GetOrCreate(_bySensorClass, (sensorFamily, truthCls)).Tp++;
                if (simTimeSeconds.HasValue && !_truthFirstDetectedTimeS.ContainsKey(truthObj.SimulationTruthId))
                    _truthFirstDetectedTimeS[truthObj.SimulationTruthId] = simTimeSeconds.Value;
            }
            else
            {
                // Misclassified object: FP for predicted class, FN for true class!
                sensorAcc.Fp++;
                sensorAcc.Fn++;
                GetOrCreate(_byClass, predCls).Fp++;
                GetOrCreate(_byClass, truthCls).Fn++;
                GetOrCreate(_bySensorClass, (sensorFamily, predCls)).Fp++;
                GetOrCreate(_bySensorClass, (sensorFamily, truthCls)).Fn++;

                var pairKey = (truthCls, predCls);
                _confusionPairs[pairKey] = _confusionPairs.GetValueOrDefault(pairKey) + 1;
            }
        }

        // Unmatched predictions -> False Positives
        for (int pi = 0; pi < predictions.Count; pi++)
        {
            if (matchedPred.Contains(pi)) continue;
            var predCls = predictions[pi].Classification;
            sensorAcc.Fp++;
            GetOrCreate(_byClass, predCls).Fp++;
            GetOrCreate(_bySensorClass, (sensorFamily, predCls)).Fp++;
        }

        // Unmatched ground-truth targets -> False Negatives
        for (int ti = 0; ti < truthObjectsInEnvelope.Count; ti++)
        {
            if (matchedTruth.Contains(ti)) continue;
            var truthCls = truthObjectsInEnvelope[ti].Category;
            sensorAcc.Fn++;
            GetOrCreate(_byClass, truthCls).Fn++;
            GetOrCreate(_bySensorClass, (sensorFamily, truthCls)).Fn++;
        }
    }

    /// <summary>
    /// Evaluates fused multi-vehicle tracker state separately from raw rays and single-frame detections,
    /// including identity switches (IDSW), false merges (2+ distinct truth objects collapsing onto 1 track),
    /// and track loss events.
    /// </summary>
    public void EvaluateTrackedObjects(
        IReadOnlyList<WorldDetectableObject> truthObjectsInArea,
        IReadOnlyList<TrackedObjectSnapshot> activeTracks,
        double? simTimeSeconds = null)
    {
        if (truthObjectsInArea.Count == 0)
        {
            if (activeTracks.Count == 0) _trackCounts.Tn++;
            else _trackCounts.Fp += activeTracks.Count;
            return;
        }

        var matchedTruth = new HashSet<int>();
        var matchedTrack = new HashSet<int>();
        var currentStepTrackedTruthIds = new HashSet<string>(StringComparer.Ordinal);

        // False-merge detection: count how many distinct truth objects fall inside the same active track's proximity gate
        for (int ki = 0; ki < activeTracks.Count; ki++)
        {
            int truthsNearThisTrack = 0;
            for (int ti = 0; ti < truthObjectsInArea.Count; ti++)
            {
                if (Distance3D(truthObjectsInArea[ti].CenterWorld, activeTracks[ki].PositionWorld) <= _matchGateMeters * 0.75)
                    truthsNearThisTrack++;
            }
            if (truthsNearThisTrack >= 2 && activeTracks.Count < truthObjectsInArea.Count)
                _falseMerges++;
        }

        var pairs = new List<(int Ti, int Ki, double Dist)>();
        for (int ti = 0; ti < truthObjectsInArea.Count; ti++)
        {
            _uniqueTruthIdsSeen.Add(truthObjectsInArea[ti].SimulationTruthId);
            if (simTimeSeconds.HasValue && !_truthFirstSeenTimeS.ContainsKey(truthObjectsInArea[ti].SimulationTruthId))
                _truthFirstSeenTimeS[truthObjectsInArea[ti].SimulationTruthId] = simTimeSeconds.Value;

            for (int ki = 0; ki < activeTracks.Count; ki++)
            {
                double d = Distance3D(truthObjectsInArea[ti].CenterWorld, activeTracks[ki].PositionWorld);
                if (d <= _matchGateMeters * 1.4)
                    pairs.Add((ti, ki, d));
            }
        }

        foreach (var (ti, ki, _) in pairs.OrderBy(p => p.Dist))
        {
            if (matchedTruth.Contains(ti) || matchedTrack.Contains(ki)) continue;
            matchedTruth.Add(ti);
            matchedTrack.Add(ki);

            var truth = truthObjectsInArea[ti];
            var track = activeTracks[ki];
            currentStepTrackedTruthIds.Add(truth.SimulationTruthId);
            _uniqueTruthIdsEverTracked.Add(truth.SimulationTruthId);

            if (simTimeSeconds.HasValue && !_truthFirstDetectedTimeS.ContainsKey(truth.SimulationTruthId))
                _truthFirstDetectedTimeS[truth.SimulationTruthId] = simTimeSeconds.Value;

            if (_truthIdToLastTrackId.TryGetValue(truth.SimulationTruthId, out var prevTrackId) &&
                !string.Equals(prevTrackId, track.TrackId, StringComparison.Ordinal))
            {
                _identitySwitches++;
            }
            _truthIdToLastTrackId[truth.SimulationTruthId] = track.TrackId;

            if (truth.Category == track.Classification)
                _trackCounts.Tp++;
            else
            {
                _trackCounts.Fp++;
                _trackCounts.Fn++;
            }
        }

        // Track loss events: previously tracked truth objects still in area but missing a matched track now
        foreach (var truth in truthObjectsInArea)
        {
            if (_truthIdsCurrentlyTracked.Contains(truth.SimulationTruthId) &&
                !currentStepTrackedTruthIds.Contains(truth.SimulationTruthId))
            {
                _trackLossEvents++;
            }
        }
        _truthIdsCurrentlyTracked.Clear();
        foreach (var id in currentStepTrackedTruthIds) _truthIdsCurrentlyTracked.Add(id);

        _trackCounts.Fp += activeTracks.Count - matchedTrack.Count;
        _trackCounts.Fn += truthObjectsInArea.Count - matchedTruth.Count;
    }

    public MacroAverageSnapshot ComputeMacroAverages(string groupName, IReadOnlyList<ConfusionMatrixSnapshot> scopes)
    {
        static (int Count, double? Mean) AvgValid(IEnumerable<double?> vals)
        {
            var valid = vals.Where(v => v.HasValue).Select(v => v!.Value).ToArray();
            return (valid.Length, valid.Length > 0 ? valid.Average() : null);
        }

        var p = AvgValid(scopes.Select(s => s.Precision));
        var r = AvgValid(scopes.Select(s => s.Recall));
        var sp = AvgValid(scopes.Select(s => s.Specificity));
        var f1 = AvgValid(scopes.Select(s => s.F1Score));
        var fpr = AvgValid(scopes.Select(s => s.FalsePositiveRate));
        var fdr = AvgValid(scopes.Select(s => s.FalseDiscoveryRate));

        return new MacroAverageSnapshot(
            groupName, scopes.Count,
            p.Count, p.Mean,
            r.Count, r.Mean,
            sp.Count, sp.Mean,
            f1.Count, f1.Mean,
            fpr.Count, fpr.Mean,
            fdr.Count, fdr.Mean);
    }

    public TrackContinuityMetrics GetTrackContinuityMetrics()
    {
        var ttfdList = new List<double>();
        foreach (var (id, firstDet) in _truthFirstDetectedTimeS)
        {
            if (_truthFirstSeenTimeS.TryGetValue(id, out var firstSeen))
                ttfdList.Add(Math.Max(0.0, firstDet - firstSeen));
        }

        return new TrackContinuityMetrics(
            UniqueTruthObjectsObserved: _uniqueTruthIdsSeen.Count,
            UniqueTruthObjectsTracked: _uniqueTruthIdsEverTracked.Count,
            IdentitySwitches: _identitySwitches,
            FalseMerges: _falseMerges,
            TrackLossEvents: _trackLossEvents,
            MeanTimeToFirstDetectionSeconds: ttfdList.Count > 0 ? ttfdList.Average() : null);
    }

    public IReadOnlyList<ConfusionMatrixSnapshot> GetSensorMatrices() =>
        _bySensor.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => kv.Value.ToSnapshot(kv.Key)).ToArray();

    public IReadOnlyList<ConfusionMatrixSnapshot> GetClassMatrices() =>
        _byClass.OrderBy(kv => kv.Key)
            .Select(kv => kv.Value.ToSnapshot(kv.Key.ToString())).ToArray();

    public IReadOnlyList<ConfusionMatrixSnapshot> GetSensorClassMatrices() =>
        _bySensorClass.OrderBy(kv => kv.Key.Sensor, StringComparer.OrdinalIgnoreCase).ThenBy(kv => kv.Key.Class)
            .Select(kv => kv.Value.ToSnapshot($"{kv.Key.Sensor}:{kv.Key.Class}")).ToArray();

    public ConfusionMatrixSnapshot GetTrackMatrix() => _trackCounts.ToSnapshot("MultiVehicleTracks");

    public IReadOnlyList<SensorRayReturnMetrics> GetRayMetrics() =>
        _rayMetrics.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new SensorRayReturnMetrics(kv.Key, kv.Value.TotalBeams, kv.Value.ValidReturns, kv.Value.SpuriousReturns))
            .ToArray();

    public IReadOnlyDictionary<string, int> GetClassConfusionPairs() =>
        _confusionPairs.OrderByDescending(kv => kv.Value)
            .ToDictionary(kv => $"{kv.Key.TrueClass}->{kv.Key.PredictedClass}", kv => kv.Value);

    public ConfusionMatrixSnapshot GetOverallObjectDetectionMatrix()
    {
        int tp = 0, tn = 0, fp = 0, fn = 0;
        foreach (var c in _bySensor.Values)
        {
            tp += c.Tp; tn += c.Tn; fp += c.Fp; fn += c.Fn;
        }
        return new ConfusionMatrixSnapshot("OverallObjectDetections", tp, tn, fp, fn);
    }

    public string ExportConfusionCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("layer,scope,tp,tn,fp,fn,precision,recall,specificity,f1,fpr,fdr");

        void AppendRow(string layer, ConfusionMatrixSnapshot s)
        {
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11}",
                layer, s.ScopeName, s.TruePositives, s.TrueNegatives, s.FalsePositives, s.FalseNegatives,
                ConfusionMatrixSnapshot.FormatMetric(s.Precision),
                ConfusionMatrixSnapshot.FormatMetric(s.Recall),
                ConfusionMatrixSnapshot.FormatMetric(s.Specificity),
                ConfusionMatrixSnapshot.FormatMetric(s.F1Score),
                ConfusionMatrixSnapshot.FormatMetric(s.FalsePositiveRate),
                ConfusionMatrixSnapshot.FormatMetric(s.FalseDiscoveryRate)));
        }

        AppendRow("overall_detections", GetOverallObjectDetectionMatrix());
        foreach (var s in GetSensorMatrices()) AppendRow("sensor", s);
        foreach (var c in GetClassMatrices()) AppendRow("class", c);
        foreach (var sc in GetSensorClassMatrices()) AppendRow("sensor_class", sc);
        AppendRow("tracks", GetTrackMatrix());
        return sb.ToString();
    }

    private static MutableCounts GetOrCreate<TKey>(Dictionary<TKey, MutableCounts> dict, TKey key) where TKey : notnull
    {
        if (!dict.TryGetValue(key, out var acc))
            dict[key] = acc = new MutableCounts();
        return acc;
    }

    private static double Distance3D(Vec3 a, Vec3 b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

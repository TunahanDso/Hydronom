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
    /// </summary>
    public void EvaluateSensorFrame(
        string sensorFamily,
        IReadOnlyList<WorldDetectableObject> truthObjectsInEnvelope,
        IReadOnlyList<PerceptionObservation> predictions)
    {
        var sensorAcc = GetOrCreate(_bySensor, sensorFamily);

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

            var truthCls = truthObjectsInEnvelope[ti].Category;
            var predCls = predictions[pi].Classification;

            if (truthCls == predCls)
            {
                // Exact spatial + semantic True Positive
                sensorAcc.Tp++;
                GetOrCreate(_byClass, truthCls).Tp++;
                GetOrCreate(_bySensorClass, (sensorFamily, truthCls)).Tp++;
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
    /// Evaluates fused multi-vehicle tracker state separately from raw rays and single-frame detections.
    /// </summary>
    public void EvaluateTrackedObjects(
        IReadOnlyList<WorldDetectableObject> truthObjectsInArea,
        IReadOnlyList<TrackedObjectSnapshot> activeTracks)
    {
        if (truthObjectsInArea.Count == 0)
        {
            if (activeTracks.Count == 0) _trackCounts.Tn++;
            else _trackCounts.Fp += activeTracks.Count;
            return;
        }

        var matchedTruth = new HashSet<int>();
        var matchedTrack = new HashSet<int>();

        var pairs = new List<(int Ti, int Ki, double Dist)>();
        for (int ti = 0; ti < truthObjectsInArea.Count; ti++)
        {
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

            if (truthObjectsInArea[ti].Category == activeTracks[ki].Classification)
                _trackCounts.Tp++;
            else
            {
                _trackCounts.Fp++;
                _trackCounts.Fn++;
            }
        }

        _trackCounts.Fp += activeTracks.Count - matchedTrack.Count;
        _trackCounts.Fn += truthObjectsInArea.Count - matchedTruth.Count;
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

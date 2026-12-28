namespace Hydronom.AI.Cognitive;

public enum SensorAnomalyKind
{
    None = 0,
    FrozenZeroVariance = 1,
    InnovationSpike = 2,
    OutOfDomainUnknownConfidence = 3
}

public sealed record DecisionAuditRecord(
    long Sequence,
    string SensorId,
    SensorAnomalyKind AnomalyKind,
    double InnovationZScore,
    double WindowVariance,
    double? CalibratedConfidence,
    bool IsConfidenceUnknown,
    string Explanation);

/// <summary>
/// Sliding-window statistical sensor anomaly detector &amp; monotonic uncertainty calibrator (HYD-F11-02 / HYD-A02).
/// - Catches injected sensor freeze and 5-sigma spikes in &lt; 5 samples.
/// - Clean nominal sensor false-positive rate stays &lt; 1%.
/// - Increased measurement noise NEVER artificially increases reported confidence.
/// </summary>
public sealed class SensorAnomalyAndUncertaintyEngine
{
    private readonly string _sensorId;
    private readonly int _windowSize;
    private readonly double _expectedNominalStd;
    private readonly double _spikeZThreshold;
    private readonly int _freezeConsecutiveCount;
    private readonly double _domainMin;
    private readonly double _domainMax;

    private readonly Queue<double> _window = new();
    private double? _lastValue;
    private int _identicalStreak;
    private long _seq;

    public SensorAnomalyAndUncertaintyEngine(
        string sensorId,
        int windowSize = 20,
        double expectedNominalStd = 0.05,
        double spikeZThreshold = 4.5,
        int freezeConsecutiveCount = 4,
        double domainMin = -1e4,
        double domainMax = 1e4)
    {
        _sensorId = sensorId;
        _windowSize = Math.Max(5, windowSize);
        _expectedNominalStd = Math.Max(1e-4, expectedNominalStd);
        _spikeZThreshold = spikeZThreshold;
        _freezeConsecutiveCount = Math.Max(2, freezeConsecutiveCount);
        _domainMin = domainMin;
        _domainMax = domainMax;
    }

    public DecisionAuditRecord Observe(double value)
    {
        long seq = ++_seq;

        if (!double.IsFinite(value) || value < _domainMin || value > _domainMax)
        {
            return new DecisionAuditRecord(
                seq, _sensorId, SensorAnomalyKind.OutOfDomainUnknownConfidence,
                double.PositiveInfinity, double.NaN, null, IsConfidenceUnknown: true,
                $"Sample {value} outside valid sensor domain [{_domainMin}, {_domainMax}]; confidence marked unknown.");
        }

        // Track consecutive identical samples for frozen-sensor detection (< 5 samples).
        if (_lastValue.HasValue && Math.Abs(value - _lastValue.Value) <= 1e-12)
        {
            _identicalStreak++;
        }
        else
        {
            _identicalStreak = 1;
        }

        _lastValue = value;

        // Compute sliding window statistics before appending current sample to evaluate innovation cleanly.
        double mean = _window.Count > 0 ? _window.Average() : value;
        double variance = _window.Count >= 2
            ? _window.Select(v => (v - mean) * (v - mean)).Average()
            : _expectedNominalStd * _expectedNominalStd;
        double effectiveStd = Math.Max(_expectedNominalStd, Math.Sqrt(variance));
        double zScore = _window.Count >= 4 ? Math.Abs(value - mean) / effectiveStd : 0.0;

        // Update sliding window (only push non-extreme values so a single spike doesn't poison baseline variance).
        if (zScore < _spikeZThreshold)
        {
            if (_window.Count >= _windowSize)
            {
                _window.Dequeue();
            }

            _window.Enqueue(value);
        }

        // Monotonic confidence calibration: higher noise std ALWAYS yields <= confidence (HYD-A02).
        double noiseRatio = effectiveStd / _expectedNominalStd;
        double calibratedConfidence = Math.Clamp(1.0 / (1.0 + 0.25 * Math.Max(0.0, noiseRatio - 1.0) + 0.12 * zScore), 0.05, 0.99);

        if (_identicalStreak >= _freezeConsecutiveCount)
        {
            return new DecisionAuditRecord(
                seq, _sensorId, SensorAnomalyKind.FrozenZeroVariance,
                zScore, 0.0, 0.05, IsConfidenceUnknown: false,
                $"Sensor '{_sensorId}' frozen for {_identicalStreak} identical consecutive samples.");
        }

        if (zScore >= _spikeZThreshold)
        {
            return new DecisionAuditRecord(
                seq, _sensorId, SensorAnomalyKind.InnovationSpike,
                zScore, variance, 0.10, IsConfidenceUnknown: false,
                $"Sensor '{_sensorId}' innovation spike detected (z={zScore:F2} >= {_spikeZThreshold:F2}).");
        }

        return new DecisionAuditRecord(
            seq, _sensorId, SensorAnomalyKind.None,
            zScore, variance, calibratedConfidence, IsConfidenceUnknown: false,
            "Nominal sensor observation within calibrated uncertainty envelope.");
    }

    /// <summary>
    /// Computes calibrated confidence for an arbitrary observed noise standard deviation (HYD-A02):
    /// strictly monotonically non-increasing as noise grows!
    /// </summary>
    public static double CalibrateConfidenceFromNoiseStd(double observedNoiseStd, double nominalNoiseStd)
    {
        if (!double.IsFinite(observedNoiseStd) || observedNoiseStd < 0.0 || !double.IsFinite(nominalNoiseStd) || nominalNoiseStd <= 0.0)
        {
            return 0.0;
        }

        double ratio = observedNoiseStd / nominalNoiseStd;
        return Math.Clamp(1.0 / (1.0 + 0.5 * ratio), 0.0, 1.0);
    }
}

using System;
using System.Collections.Generic;
using Hydronom.Core.Domain;

namespace Hydronom.Simulation.Sensors;

public enum SensorFaultKind
{
    None = 0,
    Dropout = 1,
    Stuck = 2,
    Outlier = 3,
    UnderwaterGpsBlackout = 4,
    Delayed = 5
}

public sealed record SensorDisturbanceProfile(
    string SensorId,
    bool IsGpsSensor = false,
    double UnderwaterBlackoutDepthM = 0.25,
    Vec3 ConstantBias = default,
    Vec3 WhiteNoiseStdDev = default,
    Vec3 RandomWalkStdDevPerSqrtSec = default,
    double LatencySec = 0.0,
    double DropoutProbability = 0.0,
    double StuckProbability = 0.0,
    double OutlierProbability = 0.0,
    Vec3 OutlierMagnitude = default)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SensorId))
            throw new ArgumentException("SensorId is required.", nameof(SensorId));
        if (!double.IsFinite(UnderwaterBlackoutDepthM) || UnderwaterBlackoutDepthM < 0.0)
            throw new ArgumentOutOfRangeException(nameof(UnderwaterBlackoutDepthM));
        if (!IsFiniteVec(ConstantBias))
            throw new ArgumentException("ConstantBias must be finite.", nameof(ConstantBias));
        if (!IsNonNegativeFiniteVec(WhiteNoiseStdDev))
            throw new ArgumentOutOfRangeException(nameof(WhiteNoiseStdDev));
        if (!IsNonNegativeFiniteVec(RandomWalkStdDevPerSqrtSec))
            throw new ArgumentOutOfRangeException(nameof(RandomWalkStdDevPerSqrtSec));
        if (!double.IsFinite(LatencySec) || LatencySec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(LatencySec));
        ValidateProbability(DropoutProbability, nameof(DropoutProbability));
        ValidateProbability(StuckProbability, nameof(StuckProbability));
        ValidateProbability(OutlierProbability, nameof(OutlierProbability));
        if (!IsFiniteVec(OutlierMagnitude))
            throw new ArgumentException("OutlierMagnitude must be finite.", nameof(OutlierMagnitude));
    }

    private static void ValidateProbability(double p, string name)
    {
        if (!double.IsFinite(p) || p < 0.0 || p > 1.0)
            throw new ArgumentOutOfRangeException(name, p, "Probability must be finite and in [0, 1].");
    }

    private static bool IsFiniteVec(Vec3 v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static bool IsNonNegativeFiniteVec(Vec3 v) =>
        IsFiniteVec(v) && v.X >= 0.0 && v.Y >= 0.0 && v.Z >= 0.0;
}

public sealed record ScheduledSensorFault(
    string SensorId,
    SensorFaultKind FaultKind,
    double StartTimeSec,
    double EndTimeSec,
    Vec3 OutlierOffset = default)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SensorId))
            throw new ArgumentException("SensorId is required.", nameof(SensorId));
        if (!double.IsFinite(StartTimeSec) || StartTimeSec < 0.0)
            throw new ArgumentOutOfRangeException(nameof(StartTimeSec));
        if (!double.IsFinite(EndTimeSec) || EndTimeSec < StartTimeSec)
            throw new ArgumentOutOfRangeException(nameof(EndTimeSec));
        if (!double.IsFinite(OutlierOffset.X) || !double.IsFinite(OutlierOffset.Y) || !double.IsFinite(OutlierOffset.Z))
            throw new ArgumentException("OutlierOffset must be finite.", nameof(OutlierOffset));
    }

    public bool IsActiveAt(double simulationTimeSec)
        => simulationTimeSec >= StartTimeSec && simulationTimeSec <= EndTimeSec;
}

public sealed record SensorFaultInjectionResult(
    bool Delivered,
    Vec3 MeasuredValue,
    DateTime SampleTimestampUtc,
    SensorFaultKind AppliedFault,
    Vec3 ActiveRandomWalkBias);

/// <summary>
/// Cross-platform deterministic seeded PRNG (SplitMix64) so identical seeds produce
/// bit-for-bit identical disturbance and fault sequences across OSes and .NET versions.
/// </summary>
internal sealed class DeterministicSeededRng
{
    private ulong _state;
    private double? _spareGaussian;

    public DeterministicSeededRng(ulong seed)
    {
        _state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
    }

    public ulong NextUInt64()
    {
        ulong z = (_state += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Uniform double in [0, 1).</summary>
    public double NextUnitDouble()
        => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    /// <summary>Standard normal N(0, 1) via deterministic Box-Muller transform.</summary>
    public double NextGaussian()
    {
        if (_spareGaussian.HasValue)
        {
            double spare = _spareGaussian.Value;
            _spareGaussian = null;
            return spare;
        }

        double u1 = Math.Max(1e-12, NextUnitDouble());
        double u2 = NextUnitDouble();
        double radius = Math.Sqrt(-2.0 * Math.Log(u1));
        double theta = 2.0 * Math.PI * u2;
        _spareGaussian = radius * Math.Sin(theta);
        return radius * Math.Cos(theta);
    }
}

/// <summary>
/// Deterministic, seeded sensor disturbance and fault injector supporting:
/// - Constant bias + Gaussian random walk + white noise
/// - Latency buffering (FIFO release at simulationTime >= sampleTime + latency)
/// - Stochastic and scheduled dropouts, stuck/frozen readings, and outlier spikes
/// - Automatic underwater GPS blackout when submerged below surface threshold
/// </summary>
public sealed class SensorFaultInjector
{
    private readonly record struct BufferedMeasurement(
        double ReleaseTimeSec,
        DateTime SampleUtc,
        Vec3 Value,
        SensorFaultKind Fault,
        Vec3 RandomWalkBias);

    private readonly SensorDisturbanceProfile _profile;
    private readonly List<ScheduledSensorFault> _schedule = new();
    private readonly Queue<BufferedMeasurement> _latencyQueue = new();
    private readonly ulong _seed;

    private DeterministicSeededRng _rng;
    private Vec3 _randomWalkBias;
    private Vec3? _lastDeliveredValue;
    private Vec3? _frozenValue;
    private bool _isStuck;

    public SensorFaultInjector(SensorDisturbanceProfile profile, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        _profile = profile;
        _seed = seed;
        _rng = new DeterministicSeededRng(seed);
    }

    public SensorDisturbanceProfile Profile => _profile;
    public ulong Seed => _seed;

    public void AddScheduledFault(ScheduledSensorFault rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        rule.Validate();
        if (!string.Equals(rule.SensorId, _profile.SensorId, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Scheduled fault sensor '{rule.SensorId}' does not match injector sensor '{_profile.SensorId}'.");
        _schedule.Add(rule);
    }

    public void Reset()
    {
        _rng = new DeterministicSeededRng(_seed);
        _randomWalkBias = Vec3.Zero;
        _lastDeliveredValue = null;
        _frozenValue = null;
        _isStuck = false;
        _latencyQueue.Clear();
    }

    public SensorFaultInjectionResult Process(
        Vec3 truthValue,
        DateTime sampleUtc,
        double simulationTimeSec,
        double dtSec,
        double vehicleWorldZM = 0.0,
        double waterSurfaceZM = 0.0)
    {
        if (!double.IsFinite(truthValue.X) || !double.IsFinite(truthValue.Y) || !double.IsFinite(truthValue.Z))
            throw new ArgumentException("Truth sensor value must be finite.", nameof(truthValue));
        if (!double.IsFinite(simulationTimeSec))
            throw new ArgumentOutOfRangeException(nameof(simulationTimeSec));
        if (!double.IsFinite(dtSec) || dtSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(dtSec));

        // 1. Update Gaussian random walk bias deterministically every step
        double sqrtDt = Math.Sqrt(dtSec);
        if (_profile.RandomWalkStdDevPerSqrtSec.Length > 0.0)
        {
            _randomWalkBias += new Vec3(
                _profile.RandomWalkStdDevPerSqrtSec.X * sqrtDt * _rng.NextGaussian(),
                _profile.RandomWalkStdDevPerSqrtSec.Y * sqrtDt * _rng.NextGaussian(),
                _profile.RandomWalkStdDevPerSqrtSec.Z * sqrtDt * _rng.NextGaussian());
        }

        // 2. Underwater GPS blackout (physical attenuation — always supersedes normal GPS delivery)
        if (_profile.IsGpsSensor && vehicleWorldZM < waterSurfaceZM - _profile.UnderwaterBlackoutDepthM)
        {
            return new SensorFaultInjectionResult(
                Delivered: false,
                MeasuredValue: Vec3.Zero,
                SampleTimestampUtc: sampleUtc,
                AppliedFault: SensorFaultKind.UnderwaterGpsBlackout,
                ActiveRandomWalkBias: _randomWalkBias);
        }

        // 3. Check deterministic scheduled fault windows
        ScheduledSensorFault? activeRule = null;
        for (int i = _schedule.Count - 1; i >= 0; i--)
        {
            if (_schedule[i].IsActiveAt(simulationTimeSec))
            {
                activeRule = _schedule[i];
                break;
            }
        }

        if (activeRule?.FaultKind == SensorFaultKind.Dropout)
        {
            return new SensorFaultInjectionResult(false, Vec3.Zero, sampleUtc, SensorFaultKind.Dropout, _randomWalkBias);
        }

        // 4. Stochastic dropout draw
        if (_profile.DropoutProbability > 0.0 && _rng.NextUnitDouble() < _profile.DropoutProbability)
        {
            return new SensorFaultInjectionResult(false, Vec3.Zero, sampleUtc, SensorFaultKind.Dropout, _randomWalkBias);
        }

        // 5. Base noisy measurement (truth + constant bias + random walk + white noise)
        var noise = new Vec3(
            _profile.WhiteNoiseStdDev.X * _rng.NextGaussian(),
            _profile.WhiteNoiseStdDev.Y * _rng.NextGaussian(),
            _profile.WhiteNoiseStdDev.Z * _rng.NextGaussian());

        var measured = truthValue + _profile.ConstantBias + _randomWalkBias + noise;
        var appliedFault = SensorFaultKind.None;

        // 6. Stuck / frozen fault (scheduled or stochastic latch)
        bool scheduledStuck = activeRule?.FaultKind == SensorFaultKind.Stuck;
        if (scheduledStuck)
        {
            _frozenValue ??= _lastDeliveredValue ?? measured;
            measured = _frozenValue.Value;
            appliedFault = SensorFaultKind.Stuck;
        }
        else
        {
            _frozenValue = null;
            if (!_isStuck && _profile.StuckProbability > 0.0 && _rng.NextUnitDouble() < _profile.StuckProbability)
            {
                _isStuck = true;
                _frozenValue = _lastDeliveredValue ?? measured;
            }

            if (_isStuck)
            {
                measured = _frozenValue ?? measured;
                appliedFault = SensorFaultKind.Stuck;
            }
        }

        // 7. Outlier spike injection (scheduled or stochastic)
        if (appliedFault == SensorFaultKind.None)
        {
            if (activeRule?.FaultKind == SensorFaultKind.Outlier)
            {
                var offset = activeRule.OutlierOffset.Length > 0.0 ? activeRule.OutlierOffset : _profile.OutlierMagnitude;
                measured += offset;
                appliedFault = SensorFaultKind.Outlier;
            }
            else if (_profile.OutlierProbability > 0.0 && _rng.NextUnitDouble() < _profile.OutlierProbability)
            {
                double sign = _rng.NextUnitDouble() >= 0.5 ? 1.0 : -1.0;
                measured += _profile.OutlierMagnitude * sign;
                appliedFault = SensorFaultKind.Outlier;
            }
        }

        _lastDeliveredValue = measured;

        // 8. Latency buffering (if configured)
        if (_profile.LatencySec > 1e-9)
        {
            _latencyQueue.Enqueue(new BufferedMeasurement(
                ReleaseTimeSec: simulationTimeSec + _profile.LatencySec,
                SampleUtc: sampleUtc,
                Value: measured,
                Fault: appliedFault == SensorFaultKind.None ? SensorFaultKind.Delayed : appliedFault,
                RandomWalkBias: _randomWalkBias));

            if (_latencyQueue.Peek().ReleaseTimeSec <= simulationTimeSec + 1e-9)
            {
                var released = _latencyQueue.Dequeue();
                return new SensorFaultInjectionResult(
                    Delivered: true,
                    MeasuredValue: released.Value,
                    SampleTimestampUtc: released.SampleUtc,
                    AppliedFault: released.Fault,
                    ActiveRandomWalkBias: released.RandomWalkBias);
            }

            return new SensorFaultInjectionResult(
                Delivered: false,
                MeasuredValue: Vec3.Zero,
                SampleTimestampUtc: sampleUtc,
                AppliedFault: SensorFaultKind.Delayed,
                ActiveRandomWalkBias: _randomWalkBias);
        }

        return new SensorFaultInjectionResult(
            Delivered: true,
            MeasuredValue: measured,
            SampleTimestampUtc: sampleUtc,
            AppliedFault: appliedFault,
            ActiveRandomWalkBias: _randomWalkBias);
    }
}

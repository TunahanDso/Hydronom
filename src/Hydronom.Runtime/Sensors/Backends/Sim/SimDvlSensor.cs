using Hydronom.Core.Domain;
using Hydronom.Core.Sensors.Common.Abstractions;
using Hydronom.Core.Sensors.Common.Capabilities;
using Hydronom.Core.Sensors.Common.Diagnostics;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Dvl.Models;
using Hydronom.Core.Simulation.Truth;
using Hydronom.Runtime.Sensors.Sim;

namespace Hydronom.Runtime.Sensors.Backends.Sim;

/// <summary>What the simulated world puts around the sensors of one vehicle. Only simulated sensors read it, never a decision.</summary>
public sealed class SimSurroundings(double seabedZ)
{
    /// <summary>Height of the bottom under the vehicle.</summary>
    public double SeabedZ { get; set; } = double.IsFinite(seabedZ) ? seabedZ : throw new ArgumentOutOfRangeException(nameof(seabedZ));
    /// <summary>True while no satellite signal reaches the antenna.</summary>
    public bool GnssBlocked { get; set; }
    /// <summary>Noise that a disturbed satellite signal adds to each position.</summary>
    public double GnssExtraNoiseM { get; set; }
    /// <summary>What the receiver says about its own position. After a disturbance its error fades over tens of seconds, and so does this. Null before the first position.</summary>
    public double? GnssReportedStdM { get; set; }
    /// <summary>Constant error of each position that the receiver does not know about, as a wrong datum or a reflected signal gives it.</summary>
    public Vec3 GnssOffsetM { get; set; }
    /// <summary>Constant error of the heading that the vehicle does not know about, and the noise of each reading.</summary>
    public double HeadingBiasDeg { get; set; }
    public double HeadingNoiseDeg { get; set; }

    public static double Gauss(Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
}

/// <param name="RangeM">Greatest height over the bottom with bottom lock.</param>
/// <param name="ScaleErrorStd">Constant scale error of this run, drawn once from the seed.</param>
public sealed record SimDvlSensorOptions(string Source, string CalibrationId, double RateHz, double RangeM, int? RandomSeed = null,
    double NoiseStdMps = 0.006, double ScaleErrorStd = 0.006, double BlankingM = 0.15);

/// <summary>
/// Simulated Doppler velocity log. It measures the velocity over the ground in the body frame with noise, a scale error and its own ping rate.
/// Without the bottom in range it delivers no bottom track. Between two pings it delivers nothing.
/// </summary>
public sealed class SimDvlSensor(SimDvlSensorOptions options, SimSensorClock clock, IPhysicsTruthProvider truthProvider, SimSurroundings surroundings) : ISensorBackend
{
    private readonly Random _random = options.RandomSeed is { } seed ? new(seed) : new();
    private double? _scale;
    private long _sequence;
    private DateTime _last, _lastGood;
    private int _errors, _failures;
    private string _error = "";

    public SensorIdentity Identity { get; } = SensorIdentity.Create("dvl0", options.Source, SensorDataKind.Dvl, "base_link", "Sim DVL");
    public SensorSourceInfo Source { get; } = SensorSourceInfo.Sim("sim_dvl") with { Endpoint = "physics_truth" };
    public SensorCapabilitySet Capabilities { get; } = SensorCapabilitySet.Empty.AddOrUpdate(
        SensorCapability.Create("bottom_track_velocity", 0.9, "sim_dvl", "base_link", options.RateHz));
    public bool IsOpen { get; private set; }

    public ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        clock.Start();
        IsOpen = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask CloseAsync(CancellationToken cancellationToken = default)
    {
        clock.Stop();
        IsOpen = false;
        return ValueTask.CompletedTask;
    }

    public ValueTask<SensorSample?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsOpen) throw new InvalidOperationException("Sim DVL is not open.");
        var now = clock.CurrentTimestampUtc;
        // A ping is due by the simulation clock. Half a millisecond absorbs rounding of the period.
        if (_last != default && (now - _last).TotalSeconds < 1 / options.RateHz - 0.0005) return ValueTask.FromResult<SensorSample?>(null);
        try
        {
            var truth = SimTruthObservation.Require(truthProvider, now);
            _last = truth.TimestampUtc;
            double height = truth.Position.Z - surroundings.SeabedZ;
            if (height < options.BlankingM || height > options.RangeM)
            {
                (_failures, _error) = (_failures + 1, "NO_BOTTOM_LOCK");
                return ValueTask.FromResult<SensorSample?>(null);
            }
            _scale ??= 1 + Gauss() * options.ScaleErrorStd;
            var body = truth.Orientation.WorldToBody(truth.Velocity);
            double Axis(double v) => v * _scale.Value + Gauss() * options.NoiseStdMps;
            var data = new DvlSampleData(Axis(body.X), Axis(body.Y), Axis(body.Z), height * (1 + Gauss() * 0.005), true);
            var timing = SensorTiming.FromCapture(truth.TimestampUtc, clock.CurrentTimestampUtc, clock.CurrentTimestampUtc, options.RateHz, options.RateHz);
            var quality = SensorQuality.Good(SensorBackendKind.Sim, "sim_dvl_truth_fed", simulated: true, confidence: 0.9)
                .WithTiming(timing.CaptureAgeMs, timing.ReceiveToPublishMs, options.RateHz, options.RateHz);
            (_lastGood, _failures, _error) = (truth.TimestampUtc, 0, "");
            return ValueTask.FromResult<SensorSample?>(SensorSample.Create(Identity, Source, ++_sequence, SensorDataKind.Dvl, data, quality, timing,
                options.CalibrationId, $"sim-dvl-{_sequence}") with { SimulationProvenance = SimTruthObservation.From(truth) });
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (_errors, _failures, _error, _last) = (_errors + 1, _failures + 1, e.Message, now);
            return ValueTask.FromResult<SensorSample?>(null);
        }
    }

    private double Gauss() => Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());

    public SensorHealthSnapshot GetHealthSnapshot()
    {
        var now = clock.CurrentTimestampUtc;
        double age = _lastGood == default ? double.PositiveInfinity : Math.Max(0, (now - _lastGood).TotalMilliseconds);
        var state = !IsOpen ? SensorHealthState.Offline : age > 1000 ? SensorHealthState.Stale : SensorHealthState.Healthy;
        return new SensorHealthSnapshot(Identity.SensorId, Identity.SourceId, SensorDataKind.Dvl, state, now, _last, _lastGood, age,
            options.RateHz, options.RateHz, _errors, _failures, _error, SensorBackendKind.Sim, "sim_dvl", true, false, $"Sim DVL {state}").Sanitized();
    }

    public ValueTask<SensorHealthSnapshot> CheckHealthAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(GetHealthSnapshot());
}

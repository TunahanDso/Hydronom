using Hydronom.Core.Cognition.Models;
using Hydronom.Core.Cognition.Motion;
using Hydronom.Core.Domain;

namespace Hydronom.AI.Cognition.Motion;

/// <summary>Two real, resource-bounded point predictors; no trained neural artifact or control authority.</summary>
public static class MotionForecastModels
{
    public const int MaxWindowSamples = 16;
    public static readonly TimeSpan MaxWindowAge = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MinimumFitSpan = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan MaximumWindowGap = TimeSpan.FromMilliseconds(250);

    public static CognitiveModelIdentity Baseline { get; } =
        new("hydronom.motion.constant_velocity", "1.0.0", CognitiveExpertRole.MotionPrediction,
            CognitiveModelKind.DeterministicBaseline, MotionForecast.SchemaVersion, MotionForecast.SchemaVersion);

    public static CognitiveModelIdentity Adaptive { get; } =
        new("hydronom.motion.velocity_window_regression", "1.0.0", CognitiveExpertRole.MotionPrediction,
            CognitiveModelKind.DataFittedAlgorithm, MotionForecast.SchemaVersion, MotionForecast.SchemaVersion);

    public static bool TryBaseline(MotionObservation observation, TimeSpan horizon, DateTime producedUtc,
        out MotionForecast forecast)
    {
        forecast = default;
        if (!TryTarget(observation, horizon, producedUtc, out var target)) return false;
        var position = observation.PositionMeters + observation.VelocityMps * horizon.TotalSeconds;
        var candidate = new MotionForecast(Baseline, observation.Context, producedUtc, target, position, null, 0, null);
        if (!candidate.IsValid) return false;
        forecast = candidate;
        return true;
    }

    /// <summary>
    /// Fit dv/dt by ordinary least squares over observed world-frame velocities and real capture times.
    /// It is an empirical local forecast, not a force estimate or neural network. Fit error is not
    /// calibrated predictive uncertainty. The forecast never mutates the nominal physics model.
    /// </summary>
    public static bool TryAdaptive(IReadOnlyList<MotionObservation> window, TimeSpan horizon, DateTime producedUtc,
        out MotionForecast forecast)
    {
        forecast = default;
        ArgumentNullException.ThrowIfNull(window);
        if (window.Count is < 3 or > MaxWindowSamples) return false;
        var origin = window[window.Count - 1];
        if (!TryTarget(origin, horizon, producedUtc, out var target)) return false;
        var span = origin.Context.StateSampleUtc - window[0].Context.StateSampleUtc;
        if (span < MinimumFitSpan || span > MaxWindowAge) return false;

        double meanT = 0;
        Vec3 meanV = Vec3.Zero;
        for (int i = 0; i < window.Count; i++)
        {
            var sample = window[i];
            if (!sample.IsValid || !origin.Context.SameEpoch(sample.Context) ||
                (i > 0 && (!sample.Context.IsAfter(window[i - 1].Context) ||
                    sample.Context.StateSampleUtc - window[i - 1].Context.StateSampleUtc > MaximumWindowGap)))
                return false;

            meanT += (sample.Context.StateSampleUtc - origin.Context.StateSampleUtc).TotalSeconds;
            meanV += sample.VelocityMps;
        }

        meanT /= window.Count;
        meanV /= window.Count;
        double timeVariance = 0;
        Vec3 cross = Vec3.Zero;
        for (int i = 0; i < window.Count; i++)
        {
            var sample = window[i];
            double centeredT = (sample.Context.StateSampleUtc - origin.Context.StateSampleUtc).TotalSeconds - meanT;
            timeVariance += centeredT * centeredT;
            cross += (sample.VelocityMps - meanV) * centeredT;
        }

        if (!double.IsFinite(timeVariance) || timeVariance < 1e-9 || !MotionObservation.IsFinite(cross)) return false;
        var acceleration = cross / timeVariance;
        double squaredError = 0;
        foreach (var sample in window)
        {
            double t = (sample.Context.StateSampleUtc - origin.Context.StateSampleUtc).TotalSeconds - meanT;
            var residual = sample.VelocityMps - (meanV + acceleration * t);
            squaredError += Vec3.Dot(residual, residual);
        }

        var seconds = horizon.TotalSeconds;
        var position = origin.PositionMeters + origin.VelocityMps * seconds + acceleration * (0.5 * seconds * seconds);
        var candidate = new MotionForecast(Adaptive, origin.Context, producedUtc, target, position,
            window[0].Context.StateSampleUtc, window.Count, Math.Sqrt(squaredError / window.Count),
            Array.AsReadOnly(window.Select(x => x.Context.StateRevision).ToArray()));
        if (!MotionObservation.IsFinite(acceleration) || !candidate.IsValid) return false;
        forecast = candidate;
        return true;
    }

    private static bool TryTarget(MotionObservation observation, TimeSpan horizon, DateTime producedUtc, out DateTime target)
    {
        target = default;
        if (!observation.IsValid || observation.Context.Domain != CognitiveObservationDomain.SimulationTruth ||
            horizon <= TimeSpan.Zero || horizon > TimeSpan.FromSeconds(2) ||
            producedUtc.Kind != DateTimeKind.Utc || producedUtc < observation.Context.ContextCapturedUtc ||
            DateTime.MaxValue - observation.Context.StateSampleUtc < horizon)
            return false;
        target = observation.Context.StateSampleUtc + horizon;
        return producedUtc < target;
    }
}

using Hydronom.Core.Cognition.Models;
using Hydronom.Core.Cognition.Motion;

namespace Hydronom.AI.Cognition.Motion;

/// <summary>Baseline and fitted predictor always use the identical origin and target.</summary>
public readonly record struct MotionForecastPair(MotionForecast Baseline, MotionForecast? Adaptive);
public readonly record struct MotionEvaluationPair(MotionForecastEvaluation Baseline, MotionForecastEvaluation? Adaptive);
public readonly record struct MotionComparisonStep(
    bool Accepted, bool EpochChanged, bool ReferenceUnavailable,
    int WindowCount, MotionForecastPair? NewForecast, MotionEvaluationPair? Evaluation);

/// <summary>
/// Single-consumer shadow experiment. Keeps at most sixteen observations, one pending forecast and
/// one comparison per target. Never trains on a future observation of its own prediction.
/// </summary>
public sealed class MotionComparisonEngine
{
    private readonly Queue<MotionObservation> _window = new();
    private MotionObservation? _previous;
    private MotionForecastPair? _pending;
    private readonly TimeSpan _horizon;

    public MotionComparisonEngine(TimeSpan horizon)
    {
        if (horizon < TimeSpan.FromMilliseconds(100) || horizon > TimeSpan.FromSeconds(2))
            throw new ArgumentOutOfRangeException(nameof(horizon));
        _horizon = horizon;
    }

    public MotionComparisonStep Advance(MotionObservation observation, DateTime processedUtc)
    {
        if (!observation.IsValid || observation.Context.Domain != CognitiveObservationDomain.SimulationTruth ||
            !observation.Context.IsFreshAt(processedUtc, _horizon) ||
            (_previous is { } prior && !observation.Context.IsAfter(prior.Context)))
            return new(false, false, false, _window.Count, null, null);

        bool epochChanged = _previous is { } previous && !observation.Context.SameEpoch(previous.Context);
        if (epochChanged)
        {
            _window.Clear();
            _pending = null;
        }

        MotionEvaluationPair? evaluation = null;
        bool referenceUnavailable = false;
        if (_pending is { } pending && observation.Context.StateSampleUtc >= pending.Baseline.TargetUtc)
        {
            if (_previous is { } before && MotionForecastEvaluator.TryEvaluate(pending.Baseline, before, observation,
                MotionForecastModels.MaximumWindowGap, out var baselineResult))
            {
                MotionForecastEvaluation? adaptiveResult = null;
                if (pending.Adaptive is { } adaptive && MotionForecastEvaluator.TryEvaluate(adaptive, before, observation,
                    MotionForecastModels.MaximumWindowGap, out var fittedResult))
                    adaptiveResult = fittedResult;
                evaluation = new(baselineResult, adaptiveResult);
            }
            else referenceUnavailable = true;
            _pending = null;
        }

        if (_previous is { } last &&
            observation.Context.StateSampleUtc - last.Context.StateSampleUtc > MotionForecastModels.MaximumWindowGap)
            _window.Clear();

        _window.Enqueue(observation);
        while (_window.Count > MotionForecastModels.MaxWindowSamples ||
            observation.Context.StateSampleUtc - _window.Peek().Context.StateSampleUtc > MotionForecastModels.MaxWindowAge)
            _window.Dequeue();

        MotionForecastPair? forecast = null;
        if (_pending is null && MotionForecastModels.TryBaseline(observation, _horizon, processedUtc, out var baseline))
        {
            MotionForecast? adaptive = MotionForecastModels.TryAdaptive(_window.ToArray(), _horizon, processedUtc, out var fitted)
                ? fitted : null;
            forecast = new(baseline, adaptive);
            _pending = forecast;
        }
        _previous = observation;
        return new(true, epochChanged, referenceUnavailable, _window.Count, forecast, evaluation);
    }
}

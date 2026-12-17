using Hydronom.Core.Domain;

namespace Hydronom.Core.Cognition.Motion;

public static class MotionForecastEvaluator
{
    public static bool TryEvaluate(MotionForecast forecast, MotionObservation before, MotionObservation after,
        TimeSpan maximumReferenceGap, out MotionForecastEvaluation result)
    {
        result = default;
        var target = forecast.TargetUtc;
        if (!forecast.IsValid || !before.IsValid || !after.IsValid ||
            !forecast.Origin.SameEpoch(before.Context) || !forecast.Origin.SameEpoch(after.Context) ||
            before.Context.StateRevision < forecast.Origin.StateRevision ||
            before.Context.StateSampleUtc < forecast.Origin.StateSampleUtc ||
            before.Context.StateSampleUtc > target || after.Context.StateSampleUtc < target ||
            !after.Context.IsAfter(before.Context) || maximumReferenceGap <= TimeSpan.Zero)
            return false;

        Vec3 reference;
        MotionReferenceKind kind;
        if (after.Context.StateSampleUtc == target)
        {
            reference = after.PositionMeters;
            kind = MotionReferenceKind.ExactCapture;
        }
        else if (before.Context.StateSampleUtc == target)
        {
            reference = before.PositionMeters;
            kind = MotionReferenceKind.ExactCapture;
        }
        else
        {
            var gap = after.Context.StateSampleUtc - before.Context.StateSampleUtc;
            if (gap > maximumReferenceGap) return false;
            var fraction = (target - before.Context.StateSampleUtc).TotalSeconds / gap.TotalSeconds;
            reference = before.PositionMeters + (after.PositionMeters - before.PositionMeters) * fraction;
            kind = MotionReferenceKind.InterpolatedBetweenCaptures;
        }

        var error = (forecast.PositionMeters - reference).Length;
        if (!MotionObservation.IsFinite(reference) || !double.IsFinite(error)) return false;
        result = new(forecast.Model, forecast.Origin, target, kind, before.Context, after.Context, reference, error);
        return true;
    }
}

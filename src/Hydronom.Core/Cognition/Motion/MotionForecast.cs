using Hydronom.Core.Cognition.Models;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Cognition.Motion;

/// <summary>Point forecast, not covariance, safe path, or command. Uncalibrated uncertainty stays unknown.</summary>
public readonly record struct MotionForecast(
    CognitiveModelIdentity Model, CognitiveContextStamp Origin, DateTime ProducedUtc,
    DateTime TargetUtc, Vec3 PositionMeters, DateTime? FitFromUtc, int FitSampleCount,
    double? VelocityFitRmseMps, IReadOnlyList<long>? FitStateRevisions = null)
{
    public const int SchemaVersion = 1;

    public bool IsValid =>
        Model.IsValid && Model.Role == CognitiveExpertRole.MotionPrediction &&
        Model.InputSchemaVersion == SchemaVersion && Model.OutputSchemaVersion == SchemaVersion &&
        Origin.IsValid && ProducedUtc.Kind == DateTimeKind.Utc && ProducedUtc >= Origin.ContextCapturedUtc &&
        TargetUtc.Kind == DateTimeKind.Utc && TargetUtc > ProducedUtc &&
        TargetUtc - Origin.StateSampleUtc <= TimeSpan.FromSeconds(2) &&
        MotionObservation.IsFinite(PositionMeters) &&
        (Model.Kind == CognitiveModelKind.DeterministicBaseline
            ? FitFromUtc is null && FitSampleCount == 0 && VelocityFitRmseMps is null && FitStateRevisions is null
            : Model.Kind == CognitiveModelKind.DataFittedAlgorithm && FitFromUtc is { } start && start.Kind == DateTimeKind.Utc && start <= Origin.StateSampleUtc &&
              FitSampleCount >= 3 && VelocityFitRmseMps is { } rmse && double.IsFinite(rmse) && rmse >= 0 && HasOrderedFitRevisions());

    private bool HasOrderedFitRevisions()
    {
        if (FitStateRevisions is not { } revisions || revisions.Count != FitSampleCount ||
            revisions.Count is < 3 or > 16 || revisions[0] <= 0 ||
            revisions[revisions.Count - 1] != Origin.StateRevision)
            return false;
        for (int i = 1; i < revisions.Count; i++)
            if (revisions[i] <= revisions[i - 1]) return false;
        return true;
    }

    // A forecast cannot refresh its source, or be reused in another task/world epoch.
    public bool IsCurrentFor(CognitiveContextStamp current, DateTime nowUtc) =>
        IsValid && current.IsValid && Origin.SameEpoch(current) && current.StateRevision >= Origin.StateRevision &&
        current.StateSampleUtc >= Origin.StateSampleUtc && nowUtc.Kind == DateTimeKind.Utc &&
        current.ContextCapturedUtc <= nowUtc && ProducedUtc <= nowUtc && nowUtc < TargetUtc;
}

public enum MotionReferenceKind { ExactCapture, InterpolatedBetweenCaptures }

/// <summary>Evaluation only; an interpolated reference is explicitly not an exact observation.</summary>
public readonly record struct MotionForecastEvaluation(
    CognitiveModelIdentity Model, CognitiveContextStamp Origin, DateTime TargetUtc,
    MotionReferenceKind ReferenceKind, CognitiveContextStamp Before, CognitiveContextStamp After,
    Vec3 ReferencePositionMeters, double PositionErrorMeters);

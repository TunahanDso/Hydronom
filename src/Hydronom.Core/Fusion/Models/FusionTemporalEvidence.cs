using Hydronom.Core.Sensors.Common.Models;

namespace Hydronom.Core.Fusion.Models;

public enum FusionInputDomain { Unknown, SimulationTruth, ProceduralSimulation, Physical, Replay, External }
public enum FusionComponentMode { Unavailable, Measured, Derived, Held }

/// <summary>Identity and capture time of an original measurement, never the fusion tick time.</summary>
public readonly record struct FusionObservation(
    string SampleId, string SensorId, string SourceId, SensorDataKind DataKind,
    DateTime CaptureUtc, string? TruthTraceId)
{
    public static FusionObservation From(SensorSample sample) => new(
        sample.SampleId, sample.Sensor.SensorId, sample.Sensor.SourceId, sample.DataKind,
        sample.TimestampUtc, sample.SimulationProvenance?.TruthTraceId);

    public bool IsValidAt(DateTime endUtc) =>
        !string.IsNullOrWhiteSpace(SampleId) && !string.IsNullOrWhiteSpace(SensorId) &&
        !string.IsNullOrWhiteSpace(SourceId) && CaptureUtc != default &&
        CaptureUtc.Kind == DateTimeKind.Utc && CaptureUtc <= endUtc;

    public bool SameSensor(FusionObservation other) =>
        SensorId == other.SensorId && SourceId == other.SourceId && DataKind == other.DataKind;
}

/// <summary>Unavailable means numerical placeholder only, not a measurement.</summary>
public readonly record struct FusionComponentEvidence(
    FusionComponentMode Mode, FusionObservation? Observation, FusionObservation? PreviousObservation = null)
{
    public static FusionComponentEvidence Measured(SensorSample sample) =>
        new(FusionComponentMode.Measured, FusionObservation.From(sample));
    public static FusionComponentEvidence Derived(SensorSample sample) =>
        new(FusionComponentMode.Derived, FusionObservation.From(sample));

    public FusionComponentEvidence Hold(FusionContext context, DateTime cohortEndUtc)
    {
        // Hold only original measured/derived single-sample values, never manufacture a new time.
        if (Observation is not { } observed || PreviousObservation.HasValue ||
            !observed.IsValidAt(cohortEndUtc) ||
            (context.TimestampUtc - observed.CaptureUtc).TotalMilliseconds > context.MaxSampleAgeMs)
            return default;
        return new(FusionComponentMode.Held, observed);
    }

    public bool IsValidAt(DateTime endUtc) => Mode switch
    {
        FusionComponentMode.Unavailable => Observation is null && PreviousObservation is null,
        FusionComponentMode.Measured or FusionComponentMode.Held =>
            Observation is { } a && a.IsValidAt(endUtc) && PreviousObservation is null,
        FusionComponentMode.Derived => Observation is { } a && a.IsValidAt(endUtc) &&
            (PreviousObservation is null ||
             (PreviousObservation is { } b && b.IsValidAt(endUtc) && b.CaptureUtc < a.CaptureUtc &&
              a.SameSensor(b))),
        _ => false
    };
}

/// <summary>Component-level temporal evidence. The cohort end is not the freshness of every field.</summary>
public readonly record struct FusionTemporalEvidence(
    FusionInputDomain Domain, DateTime EvaluatedUtc, DateTime CohortStartUtc, DateTime CohortEndUtc,
    FusionComponentEvidence HorizontalPosition, FusionComponentEvidence VerticalPosition,
    FusionComponentEvidence Yaw, FusionComponentEvidence Roll, FusionComponentEvidence Pitch,
    FusionComponentEvidence HorizontalVelocity, FusionComponentEvidence VerticalVelocity,
    FusionComponentEvidence AngularVelocity)
{
    public IEnumerable<FusionComponentEvidence> Components =>
        new[] { HorizontalPosition, VerticalPosition, Yaw, Roll, Pitch, HorizontalVelocity, VerticalVelocity, AngularVelocity };

    public DateTime OldestObservationUtc => Components
        .SelectMany(x => new[] { x.Observation, x.PreviousObservation })
        .Where(x => x.HasValue).Select(x => x!.Value.CaptureUtc).Append(CohortStartUtc).Min();

    public double AgeMsAt(DateTime utcNow) => (utcNow - OldestObservationUtc).TotalMilliseconds;

    public bool IsValidFor(DateTime candidateUtc)
    {
        var start = CohortStartUtc;
        var domain = Domain;
        return
        Enum.IsDefined(Domain) && Domain != FusionInputDomain.Unknown &&
        EvaluatedUtc.Kind == DateTimeKind.Utc && CohortStartUtc.Kind == DateTimeKind.Utc &&
        CohortEndUtc.Kind == DateTimeKind.Utc && CohortStartUtc != default &&
        CohortStartUtc <= CohortEndUtc && CohortEndUtc == candidateUtc && CohortEndUtc <= EvaluatedUtc &&
        Components.All(x => x.IsValidAt(candidateUtc)) &&
        Components.Any(x => x.Mode is FusionComponentMode.Measured or FusionComponentMode.Derived) &&
        Components.All(x => (x.Mode is FusionComponentMode.Unavailable or FusionComponentMode.Held ||
            x.Observation is { } a && a.CaptureUtc >= start) &&
            (x.Observation is not { } observed ||
             (domain == FusionInputDomain.SimulationTruth) == !string.IsNullOrWhiteSpace(observed.TruthTraceId)));
    }
}

namespace Hydronom.Contracts;

/// <summary>
/// Original single-sensor measurement identity and capture time carried losslessly in fusion evidence.
/// </summary>
public sealed record FusionObservationV1(
    string SampleId,
    string SensorId,
    string SourceId,
    string DataKind,
    string FrameId,
    DateTimeOffset CaptureUtc,
    string? TruthTraceId = null)
{
    public bool IsValidAt(DateTimeOffset cohortEndUtc) =>
        ContractValidation.IsNonEmptyId(SampleId) &&
        ContractValidation.IsNonEmptyId(SensorId) &&
        ContractValidation.IsNonEmptyId(SourceId) &&
        ContractValidation.IsNonEmptyId(DataKind) &&
        ContractValidation.IsValidFrameId(FrameId) &&
        ContractValidation.IsValidUtc(CaptureUtc) &&
        CaptureUtc <= cohortEndUtc;
}

/// <summary>
/// Component-level fusion evidence mode and source observation(s).
/// </summary>
public sealed record FusionComponentEvidenceV1(
    string Mode,
    FusionObservationV1? Observation = null,
    FusionObservationV1? PreviousObservation = null)
{
    public bool IsValidAt(DateTimeOffset cohortEndUtc) => Mode switch
    {
        "Unavailable" => Observation is null && PreviousObservation is null,
        "Measured" or "Held" =>
            Observation is not null &&
            Observation.IsValidAt(cohortEndUtc) &&
            PreviousObservation is null,
        "Derived" =>
            Observation is not null &&
            Observation.IsValidAt(cohortEndUtc) &&
            (PreviousObservation is null ||
             (PreviousObservation.IsValidAt(cohortEndUtc) &&
              PreviousObservation.CaptureUtc < Observation.CaptureUtc &&
              string.Equals(PreviousObservation.SensorId, Observation.SensorId, StringComparison.Ordinal) &&
              string.Equals(PreviousObservation.SourceId, Observation.SourceId, StringComparison.Ordinal) &&
              string.Equals(PreviousObservation.DataKind, Observation.DataKind, StringComparison.Ordinal))),
        _ => false
    };
}

/// <summary>
/// Lossless 8-component sensor and fusion health/evidence summary shared by Studio Ops and Web Ops.
/// </summary>
public sealed record SensorFusionSummaryV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.sensor_fusion_summary.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string VehicleId { get; init; }
    public required DomainProvenanceV1 Provenance { get; init; }
    public required string FrameId { get; init; }
    public required string Convention { get; init; }
    public required string EstimatorName { get; init; }
    public required DateTimeOffset EvaluatedUtc { get; init; }
    public DateTimeOffset? RealWallClockUtc { get; init; }
    public required DateTimeOffset CohortStartUtc { get; init; }
    public required DateTimeOffset CohortEndUtc { get; init; }
    public required DateTimeOffset OldestObservationUtc { get; init; }
    public required int SensorCount { get; init; }
    public required int HealthySensorCount { get; init; }
    public required double Confidence { get; init; }
    public required bool HasAcceptedState { get; init; }
    public required FusionComponentEvidenceV1 HorizontalPosition { get; init; }
    public required FusionComponentEvidenceV1 VerticalPosition { get; init; }
    public required FusionComponentEvidenceV1 Yaw { get; init; }
    public required FusionComponentEvidenceV1 Roll { get; init; }
    public required FusionComponentEvidenceV1 Pitch { get; init; }
    public required FusionComponentEvidenceV1 HorizontalVelocity { get; init; }
    public required FusionComponentEvidenceV1 VerticalVelocity { get; init; }
    public required FusionComponentEvidenceV1 AngularVelocity { get; init; }

    public bool IsValid()
    {
        if (SchemaVersion != Version ||
            !string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) ||
            !ContractValidation.IsValidVehicleId(VehicleId) ||
            Provenance is null || !Provenance.IsValid() ||
            !ContractValidation.IsValidFrameId(FrameId) ||
            !ContractValidation.IsValidWorldConvention(Convention) ||
            !ContractValidation.IsNonEmptyId(EstimatorName) ||
            !ContractValidation.IsValidClockSeparation(Provenance.ClockDomain, EvaluatedUtc, RealWallClockUtc) ||
            !ContractValidation.IsValidUtc(CohortStartUtc) ||
            !ContractValidation.IsValidUtc(CohortEndUtc) ||
            !ContractValidation.IsValidUtc(OldestObservationUtc) ||
            OldestObservationUtc > CohortStartUtc ||
            CohortStartUtc > CohortEndUtc ||
            CohortEndUtc > EvaluatedUtc ||
            SensorCount < 0 ||
            HealthySensorCount < 0 ||
            HealthySensorCount > SensorCount ||
            !ContractValidation.IsValidUnit01(Confidence))
        {
            return false;
        }

        var components = new[]
        {
            HorizontalPosition, VerticalPosition, Yaw, Roll,
            Pitch, HorizontalVelocity, VerticalVelocity, AngularVelocity
        };

        if (components.Any(c => c is null || !c.IsValidAt(CohortEndUtc)))
        {
            return false;
        }

        if (HasAcceptedState &&
            !components.Any(c => c.Mode is "Measured" or "Derived"))
        {
            return false;
        }

        foreach (var comp in components)
        {
            if (comp.Observation is { } obs)
            {
                if (Provenance.SourceDomain == DataSourceDomainV1.Physical &&
                    obs.TruthTraceId is not null)
                {
                    return false;
                }

                if (Provenance.SourceDomain == DataSourceDomainV1.SimulationTruth &&
                    !ContractValidation.IsNonEmptyId(obs.TruthTraceId))
                {
                    return false;
                }
            }
        }

        return true;
    }
}

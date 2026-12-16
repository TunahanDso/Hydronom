using Hydronom.Core.Sensors.Common.Timing;

namespace Hydronom.Core.Sensors.Common.Models;

/// <summary>Original truth input and optional world capture. World capture time is not pose sample time.</summary>
public readonly record struct SimObservationProvenance(
    string VehicleId, string TruthFrameId, string TruthTraceId, DateTime TruthSampleUtc,
    long? WorldRevision = null, DateTime? WorldUpdatedUtc = null, DateTime? WorldCapturedUtc = null)
{
    public bool IsValidFor(SensorTiming timing) =>
        !string.IsNullOrWhiteSpace(VehicleId) && !string.IsNullOrWhiteSpace(TruthFrameId) &&
        !string.IsNullOrWhiteSpace(TruthTraceId) && TruthSampleUtc != default &&
        TruthSampleUtc.Kind == DateTimeKind.Utc && TruthSampleUtc == timing.CaptureUtc &&
        (WorldRevision is null && WorldUpdatedUtc is null && WorldCapturedUtc is null ||
         WorldRevision is >= 0 && WorldUpdatedUtc is { } updated && WorldCapturedUtc is { } captured &&
         updated != default && updated.Kind == DateTimeKind.Utc && captured.Kind == DateTimeKind.Utc &&
         updated <= captured && TruthSampleUtc <= captured && captured <= timing.ReceiveUtc);
}

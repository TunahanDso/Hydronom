using Hydronom.Core.Time;

namespace Hydronom.Core.Fusion.Models;

/// <summary>
/// Fusion sürecinde kullanılan zaman, frame, sensor source ve runtime bağlamı.
/// </summary>
public readonly record struct FusionContext(
    string VehicleId,
    DateTime TimestampUtc,
    string FrameId,
    double MaxSampleAgeMs,
    string TraceId
)
{
    public double MaxInterSampleSkewMs { get; init; } = 250.0;

    public bool IsValid => !string.IsNullOrWhiteSpace(VehicleId) && !string.IsNullOrWhiteSpace(FrameId) &&
        TimestampUtc != default && TimestampUtc.Kind == DateTimeKind.Utc &&
        double.IsFinite(MaxSampleAgeMs) && MaxSampleAgeMs > 0 &&
        double.IsFinite(MaxInterSampleSkewMs) && MaxInterSampleSkewMs >= 0;

    public static FusionContext Create(
        string vehicleId,
        string frameId = "map",
        double maxSampleAgeMs = 1000.0,
        string traceId = "",
        double maxInterSampleSkewMs = 250.0)
    {
        return Create(
            vehicleId: vehicleId,
            timeSource: SystemTimeSource.Shared,
            frameId: frameId,
            maxSampleAgeMs: maxSampleAgeMs,
            traceId: traceId,
            maxInterSampleSkewMs: maxInterSampleSkewMs);
    }

    public static FusionContext Create(
        string vehicleId,
        ITimeSource timeSource,
        string frameId = "map",
        double maxSampleAgeMs = 1000.0,
        string traceId = "",
        double maxInterSampleSkewMs = 250.0)
    {
        ArgumentNullException.ThrowIfNull(timeSource);

        return new FusionContext(
            VehicleId: vehicleId?.Trim() ?? "",
            TimestampUtc: timeSource.UtcNow,
            FrameId: frameId?.Trim() ?? "",
            MaxSampleAgeMs: maxSampleAgeMs,
            TraceId: string.IsNullOrWhiteSpace(traceId) ? Guid.NewGuid().ToString("N") : traceId.Trim()
        ) { MaxInterSampleSkewMs = maxInterSampleSkewMs };
    }

    public FusionContext Sanitized()
    {
        return new FusionContext(
            VehicleId: VehicleId?.Trim() ?? "",
            TimestampUtc: TimestampUtc,
            FrameId: FrameId?.Trim() ?? "",
            MaxSampleAgeMs: MaxSampleAgeMs,
            TraceId: string.IsNullOrWhiteSpace(TraceId) ? Guid.NewGuid().ToString("N") : TraceId.Trim()
        ) { MaxInterSampleSkewMs = MaxInterSampleSkewMs };
    }
}
using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HydronomOps.Gateway.Infrastructure.TcpIngress;

public enum TelemetryIntegrityRejectionReason
{
    None = 0,
    EmptyOrOversizedFrame = 1,
    MalformedJson = 2,
    MissingMessageType = 3,
    VehicleIdMismatch = 4,
    RuntimeIdMismatch = 5,
    StaleTimestamp = 6,
    FutureTimestampSkew = 7,
    NonMonotonicTimestampOrSequence = 8,
    InvalidIntegritySignature = 9
}

public sealed record TelemetryIntegrityValidationResult(
    bool Accepted,
    TelemetryIntegrityRejectionReason RejectionReason,
    string? VehicleId,
    string? RuntimeId,
    string? MessageType,
    DateTime? TimestampUtc,
    long? Sequence,
    string DiagnosticMessage);

public sealed record TelemetryIngressEndpointBinding(
    string? ExpectedVehicleId,
    string? ExpectedRuntimeId,
    int MaxFrameBytes = 1024 * 1024,
    int MaxTelemetryAgeMs = 10_000,
    int MaxFutureSkewMs = 5_000,
    bool EnforceMonotonic = true,
    byte[]? OptionalHmacKey = null);

public sealed record TelemetryIntegrityCounters(
    long AcceptedCount,
    long RejectedVehicleMismatchCount,
    long RejectedRuntimeMismatchCount,
    long RejectedStaleCount,
    long RejectedOutOfOrderCount,
    long RejectedMalformedCount,
    long RejectedIntegrityCount);

/// <summary>
/// P07-03: Validates inbound Runtime telemetry NDJSON frames on port 5055+ before state mutation:
/// - Enforces bounded frame size and valid JSON structure.
/// - Enforces per-connection VehicleId and RuntimeId binding (prevents cross-vehicle state spoofing
///   in multi-Runtime fleet setups such as Operation Blue Horizon).
/// - Rejects stale timestamps (> MaxTelemetryAgeMs) and excessive future clock skew.
/// - Enforces monotonic timestamp / sequence per (VehicleId, MessageType) to block replays and out-of-order frames.
/// - Supports optional HMAC-SHA256 frame integrity validation when a shared key is configured.
/// </summary>
public sealed class TelemetryIngressIntegrityValidator
{
    private readonly TelemetryIngressEndpointBinding _binding;
    private readonly ConcurrentDictionary<string, (DateTime LastTs, long? LastSeq)> _watermarks = new(StringComparer.OrdinalIgnoreCase);

    private long _accepted;
    private long _rejectedVehicle;
    private long _rejectedRuntime;
    private long _rejectedStale;
    private long _rejectedOutOfOrder;
    private long _rejectedMalformed;
    private long _rejectedIntegrity;

    public TelemetryIngressIntegrityValidator(TelemetryIngressEndpointBinding? binding = null)
    {
        _binding = binding ?? new TelemetryIngressEndpointBinding(null, null);
    }

    public TelemetryIntegrityCounters GetCounters() => new(
        AcceptedCount: Interlocked.Read(ref _accepted),
        RejectedVehicleMismatchCount: Interlocked.Read(ref _rejectedVehicle),
        RejectedRuntimeMismatchCount: Interlocked.Read(ref _rejectedRuntime),
        RejectedStaleCount: Interlocked.Read(ref _rejectedStale),
        RejectedOutOfOrderCount: Interlocked.Read(ref _rejectedOutOfOrder),
        RejectedMalformedCount: Interlocked.Read(ref _rejectedMalformed),
        RejectedIntegrityCount: Interlocked.Read(ref _rejectedIntegrity));

    public TelemetryIntegrityValidationResult ValidateLine(string? line, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            Interlocked.Increment(ref _rejectedMalformed);
            return Reject(TelemetryIntegrityRejectionReason.EmptyOrOversizedFrame, "Empty telemetry line.");
        }

        int byteCount = Encoding.UTF8.GetByteCount(line);
        if (byteCount > Math.Max(1024, _binding.MaxFrameBytes))
        {
            Interlocked.Increment(ref _rejectedMalformed);
            return Reject(TelemetryIntegrityRejectionReason.EmptyOrOversizedFrame,
                $"Telemetry frame size {byteCount} exceeds MaxFrameBytes ({_binding.MaxFrameBytes}).");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            Interlocked.Increment(ref _rejectedMalformed);
            return Reject(TelemetryIntegrityRejectionReason.MalformedJson, $"Invalid telemetry JSON: {ex.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                Interlocked.Increment(ref _rejectedMalformed);
                return Reject(TelemetryIntegrityRejectionReason.MalformedJson, "Telemetry root element must be a JSON object.");
            }

            string? msgType = TryReadString(root, "type") ?? TryReadString(root, "schemaId");
            if (string.IsNullOrWhiteSpace(msgType))
            {
                Interlocked.Increment(ref _rejectedMalformed);
                return Reject(TelemetryIntegrityRejectionReason.MissingMessageType, "Telemetry message missing required 'type' or 'schemaId'.");
            }

            // StreamSubscribe control echoes do not mutate vehicle state
            if (string.Equals(msgType, "StreamSubscribe", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _accepted);
                return new TelemetryIntegrityValidationResult(true, TelemetryIntegrityRejectionReason.None, null, null, msgType, null, null, "Control frame accepted.");
            }

            string? vehicleId = TryReadString(root, "vehicleId");
            string? runtimeId = TryReadString(root, "runtimeId");

            if (!string.IsNullOrWhiteSpace(_binding.ExpectedVehicleId))
            {
                if (string.IsNullOrWhiteSpace(vehicleId) ||
                    !string.Equals(vehicleId.Trim(), _binding.ExpectedVehicleId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref _rejectedVehicle);
                    return Reject(
                        TelemetryIntegrityRejectionReason.VehicleIdMismatch,
                        $"Cross-vehicle telemetry rejected: expected VehicleId='{_binding.ExpectedVehicleId}', received '{vehicleId ?? "<missing>"}'.",
                        vehicleId, runtimeId, msgType);
                }
            }

            if (!string.IsNullOrWhiteSpace(_binding.ExpectedRuntimeId))
            {
                if (string.IsNullOrWhiteSpace(runtimeId) ||
                    !string.Equals(runtimeId.Trim(), _binding.ExpectedRuntimeId.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref _rejectedRuntime);
                    return Reject(
                        TelemetryIntegrityRejectionReason.RuntimeIdMismatch,
                        $"Runtime identity mismatch: expected RuntimeId='{_binding.ExpectedRuntimeId}', received '{runtimeId ?? "<missing>"}'.",
                        vehicleId, runtimeId, msgType);
                }
            }

            if (_binding.OptionalHmacKey is { Length: >= 16 } hmacKey)
            {
                string? sigHex = TryReadString(root, "integrityHmacHex");
                string? canonicalPayload = TryReadString(root, "integrityPayload");
                if (string.IsNullOrWhiteSpace(sigHex) || string.IsNullOrWhiteSpace(canonicalPayload) ||
                    !VerifyHmac(canonicalPayload, sigHex, hmacKey))
                {
                    Interlocked.Increment(ref _rejectedIntegrity);
                    return Reject(
                        TelemetryIntegrityRejectionReason.InvalidIntegritySignature,
                        "Telemetry HMAC integrity signature missing or invalid.",
                        vehicleId, runtimeId, msgType);
                }
            }

            DateTime? sampleTs = TryReadUtcTimestamp(root, "timestampUtc")
                ?? TryReadUtcTimestamp(root, "publishedUtc")
                ?? TryReadUtcTimestamp(root, "domainTimestampUtc");

            if (sampleTs.HasValue)
            {
                var age = nowUtc - sampleTs.Value;
                if (age.TotalMilliseconds > _binding.MaxTelemetryAgeMs)
                {
                    Interlocked.Increment(ref _rejectedStale);
                    return Reject(
                        TelemetryIntegrityRejectionReason.StaleTimestamp,
                        $"Stale telemetry frame rejected (age={age.TotalMilliseconds:F0}ms > max={_binding.MaxTelemetryAgeMs}ms).",
                        vehicleId, runtimeId, msgType);
                }

                if (age.TotalMilliseconds < -_binding.MaxFutureSkewMs)
                {
                    Interlocked.Increment(ref _rejectedStale);
                    return Reject(
                        TelemetryIntegrityRejectionReason.FutureTimestampSkew,
                        $"Future-skewed telemetry frame rejected (skew={-age.TotalMilliseconds:F0}ms > max={_binding.MaxFutureSkewMs}ms).",
                        vehicleId, runtimeId, msgType);
                }
            }

            long? seq = TryReadInt64(root, "sequence") ?? TryReadInt64(root, "stateRevision");

            if (_binding.EnforceMonotonic && (sampleTs.HasValue || seq.HasValue))
            {
                string streamKey = $"{(vehicleId ?? _binding.ExpectedVehicleId ?? "default").Trim()}|{msgType.Trim()}";
                bool monotonicOk = true;
                _watermarks.AddOrUpdate(
                    streamKey,
                    _ => (sampleTs ?? DateTime.MinValue, seq),
                    (_, prev) =>
                    {
                        if (seq.HasValue && prev.LastSeq.HasValue && seq.Value <= prev.LastSeq.Value)
                        {
                            monotonicOk = false;
                            return prev;
                        }
                        if (!seq.HasValue && sampleTs.HasValue && prev.LastTs != DateTime.MinValue && sampleTs.Value < prev.LastTs)
                        {
                            monotonicOk = false;
                            return prev;
                        }
                        return (
                            sampleTs.HasValue && sampleTs.Value > prev.LastTs ? sampleTs.Value : prev.LastTs,
                            seq ?? prev.LastSeq);
                    });

                if (!monotonicOk)
                {
                    Interlocked.Increment(ref _rejectedOutOfOrder);
                    return Reject(
                        TelemetryIntegrityRejectionReason.NonMonotonicTimestampOrSequence,
                        $"Out-of-order or replayed telemetry rejected for stream '{streamKey}'.",
                        vehicleId, runtimeId, msgType);
                }
            }

            Interlocked.Increment(ref _accepted);
            return new TelemetryIntegrityValidationResult(
                Accepted: true,
                RejectionReason: TelemetryIntegrityRejectionReason.None,
                VehicleId: vehicleId,
                RuntimeId: runtimeId,
                MessageType: msgType,
                TimestampUtc: sampleTs,
                Sequence: seq,
                DiagnosticMessage: "Telemetry frame accepted.");
        }
    }

    public static string ComputeHmacHex(string canonicalPayload, ReadOnlySpan<byte> hmacKey)
    {
        byte[] mac = HMACSHA256.HashData(hmacKey, Encoding.UTF8.GetBytes(canonicalPayload));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    private static bool VerifyHmac(string canonicalPayload, string providedHex, ReadOnlySpan<byte> hmacKey)
    {
        if (providedHex.Length != 64) return false;
        byte[] provided;
        try { provided = Convert.FromHexString(providedHex); }
        catch (FormatException) { return false; }
        byte[] expected = HMACSHA256.HashData(hmacKey, Encoding.UTF8.GetBytes(canonicalPayload));
        return provided.Length == expected.Length && CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    private static string? TryReadString(JsonElement root, string name)
    {
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.String)
            {
                return prop.Value.GetString();
            }
        }
        return null;
    }

    private static DateTime? TryReadUtcTimestamp(JsonElement root, string name)
    {
        var raw = TryReadString(root, name);
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        if (DateTimeOffset.TryParse(raw, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dto))
            return dto.UtcDateTime;
        return null;
    }

    private static long? TryReadInt64(JsonElement root, string name)
    {
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.Number &&
                prop.Value.TryGetInt64(out var val))
            {
                return val;
            }
        }
        return null;
    }

    private static TelemetryIntegrityValidationResult Reject(
        TelemetryIntegrityRejectionReason reason,
        string msg,
        string? vehicleId = null,
        string? runtimeId = null,
        string? msgType = null) =>
        new(false, reason, vehicleId, runtimeId, msgType, null, null, msg);
}

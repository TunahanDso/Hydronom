using System;
using System.Text.Json;
using Hydronom.Contracts;

namespace HydronomOps.Gateway.Infrastructure.TcpIngress;

public enum TelemetryLinkFreshness
{
    Disconnected = 0,
    Fresh = 1,
    Stale = 2
}

public enum FrameValidationOutcome
{
    Accepted = 0,
    DroppedCorruptJson = 1,
    DroppedIncompatibleVersion = 2,
    DroppedInvalidContract = 3
}

public sealed record CommsQualitySnapshot(
    bool Connected,
    TelemetryLinkFreshness Freshness,
    long ValidFrames,
    long DroppedCorruptFrames,
    long DroppedIncompatibleVersionFrames,
    long DroppedInvalidContractFrames,
    long ReconnectCount,
    long DisconnectCount,
    DateTime? LastValidFrameUtc,
    double? LastInterArrivalMs);

/// <summary>
/// HYD-F07-04: Versioned telemetry ingress guard and link quality / freshness observability tracker.
/// Drops corrupt or version-incompatible frames deterministically without crashing the stream,
/// and tracks Disconnected / Fresh / Stale transitions across TCP drops and reconnects.
/// </summary>
public sealed class VersionedTelemetryIngressGuard
{
    private readonly TimeSpan _staleThreshold;
    private readonly object _sync = new();

    private bool _connected;
    private long _validFrames;
    private long _droppedCorrupt;
    private long _droppedIncompatibleVersion;
    private long _droppedInvalidContract;
    private long _reconnectCount;
    private long _disconnectCount;
    private bool _hasEverConnected;
    private DateTime? _lastValidFrameUtc;
    private double? _lastInterArrivalMs;

    public VersionedTelemetryIngressGuard(TimeSpan staleThreshold)
    {
        if (staleThreshold <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(staleThreshold));

        _staleThreshold = staleThreshold;
    }

    public void OnConnected()
    {
        lock (_sync)
        {
            if (_hasEverConnected && !_connected)
                _reconnectCount++;
            _hasEverConnected = true;
            _connected = true;
        }
    }

    public void OnDisconnected()
    {
        lock (_sync)
        {
            if (_connected)
                _disconnectCount++;
            _connected = false;
        }
    }

    public FrameValidationOutcome TryIngestEnvelopeLine(
        string rawLine,
        DateTime receivedUtc,
        out TelemetryEnvelopeV1? envelope)
    {
        envelope = null;
        if (string.IsNullOrWhiteSpace(rawLine))
        {
            lock (_sync) _droppedCorrupt++;
            return FrameValidationOutcome.DroppedCorruptJson;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawLine);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                lock (_sync) _droppedCorrupt++;
                return FrameValidationOutcome.DroppedCorruptJson;
            }

            if (doc.RootElement.TryGetProperty("schemaVersion", out var svProp) &&
                svProp.ValueKind == JsonValueKind.Number &&
                svProp.TryGetInt32(out int ver) &&
                ver != TelemetryEnvelopeV1.Version)
            {
                lock (_sync) _droppedIncompatibleVersion++;
                return FrameValidationOutcome.DroppedIncompatibleVersion;
            }

            var parsed = JsonSerializer.Deserialize<TelemetryEnvelopeV1>(rawLine, HydronomContractJson.DefaultOptions);
            if (parsed is null || !parsed.IsValid())
            {
                lock (_sync) _droppedInvalidContract++;
                return FrameValidationOutcome.DroppedInvalidContract;
            }

            lock (_sync)
            {
                if (_lastValidFrameUtc.HasValue)
                    _lastInterArrivalMs = Math.Max(0.0, (receivedUtc - _lastValidFrameUtc.Value).TotalMilliseconds);
                _lastValidFrameUtc = receivedUtc;
                _validFrames++;
            }

            envelope = parsed;
            return FrameValidationOutcome.Accepted;
        }
        catch (JsonException)
        {
            lock (_sync) _droppedCorrupt++;
            return FrameValidationOutcome.DroppedCorruptJson;
        }
    }

    public CommsQualitySnapshot GetSnapshot(DateTime nowUtc)
    {
        lock (_sync)
        {
            TelemetryLinkFreshness freshness;
            if (!_connected)
            {
                freshness = TelemetryLinkFreshness.Disconnected;
            }
            else if (!_lastValidFrameUtc.HasValue || (nowUtc - _lastValidFrameUtc.Value) >= _staleThreshold)
            {
                freshness = TelemetryLinkFreshness.Stale;
            }
            else
            {
                freshness = TelemetryLinkFreshness.Fresh;
            }

            return new CommsQualitySnapshot(
                Connected: _connected,
                Freshness: freshness,
                ValidFrames: _validFrames,
                DroppedCorruptFrames: _droppedCorrupt,
                DroppedIncompatibleVersionFrames: _droppedIncompatibleVersion,
                DroppedInvalidContractFrames: _droppedInvalidContract,
                ReconnectCount: _reconnectCount,
                DisconnectCount: _disconnectCount,
                LastValidFrameUtc: _lastValidFrameUtc,
                LastInterArrivalMs: _lastInterArrivalMs);
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hydronom.Core.Communication;
using Hydronom.Core.Fleet.Operation;

namespace Hydronom.Core.Fleet.Security;

/// <summary>
/// Strictly separates simulation credentials from physical operational credentials.
/// SimulationOnly credentials are ALWAYS rejected in PhysicalOperational mode (P10 Section 6).
/// </summary>
public enum FleetCredentialDomain
{
    SimulationOnly = 0,
    PhysicalOperational = 1
}

public sealed record FleetDeviceCredentialIdentity(
    string DeviceId,
    string VehicleId,
    string HardwareFingerprintSha256,
    string KeyId,
    FleetCredentialDomain CredentialDomain)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(DeviceId)) throw new ArgumentException("DeviceId is required.");
        if (string.IsNullOrWhiteSpace(VehicleId)) throw new ArgumentException("VehicleId is required.");
        if (string.IsNullOrWhiteSpace(KeyId)) throw new ArgumentException("KeyId is required.");
        if (!Enum.IsDefined(CredentialDomain)) throw new ArgumentException("Invalid CredentialDomain.");
    }
}

public sealed record FleetKeyMaterial(
    string KeyId,
    byte[] KeyBytes,
    FleetCredentialDomain Domain,
    DateTimeOffset NotBeforeUtc,
    DateTimeOffset? ExpiresUtc,
    bool IsRevoked = false)
{
    public bool IsUsableAt(DateTimeOffset utc) =>
        !IsRevoked &&
        KeyBytes is { Length: >= 16 } &&
        utc >= NotBeforeUtc &&
        (!ExpiresUtc.HasValue || utc < ExpiresUtc.Value);
}

public interface IFleetKeyProvider
{
    bool TryGetKey(string keyId, out FleetKeyMaterial? key);
    bool IsDeviceRevoked(string deviceId);
    void RevokeKey(string keyId, string reason);
    void RevokeDevice(string deviceId, string reason);
}

/// <summary>
/// Provisioning &amp; key-rotation provider for fleet HMAC-SHA256 keys (zero hardcoded production keys).
/// Supports active + previous keys simultaneously for seamless rotation and immediate revocation.
/// </summary>
public sealed class FleetKeyRegistry : IFleetKeyProvider
{
    private static readonly HashSet<string> ForbiddenPlaceholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "hydronom-development-secret-key",
        "hydronom-race-secret-key-please-change",
        "hydronom-low-bandwidth-secret-key",
        "default-fleet-key",
        "changeme",
        "secret"
    };

    private readonly ConcurrentDictionary<string, FleetKeyMaterial> _keys = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _revokedDevices = new(StringComparer.OrdinalIgnoreCase);

    public void ProvisionKey(FleetKeyMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);
        if (string.IsNullOrWhiteSpace(material.KeyId))
            throw new ArgumentException("KeyId is required.");
        if (material.KeyBytes is null || material.KeyBytes.Length < 16)
            throw new ArgumentException("Fleet HMAC key must be at least 16 bytes.");

        string asText = Encoding.UTF8.GetString(material.KeyBytes).Trim();
        if (material.Domain == FleetCredentialDomain.PhysicalOperational && ForbiddenPlaceholders.Contains(asText))
            throw new InvalidOperationException("FLEET_KEY_FORBIDDEN_PLACEHOLDER: Hardcoded placeholder keys are rejected in PhysicalOperational mode.");

        _keys[material.KeyId.Trim()] = material with { KeyId = material.KeyId.Trim(), KeyBytes = material.KeyBytes.ToArray() };
    }

    public bool ProvisionFromEnvironment(string keyId, string envVarName, FleetCredentialDomain domain, DateTimeOffset? expiresUtc = null)
    {
        string? raw = Environment.GetEnvironmentVariable(envVarName);
        if (string.IsNullOrWhiteSpace(raw) || raw.Trim().Length < 16)
            return false;

        ProvisionKey(new FleetKeyMaterial(
            KeyId: keyId,
            KeyBytes: Encoding.UTF8.GetBytes(raw.Trim()),
            Domain: domain,
            NotBeforeUtc: DateTimeOffset.MinValue,
            ExpiresUtc: expiresUtc));
        return true;
    }

    public bool TryGetKey(string keyId, out FleetKeyMaterial? key) =>
        _keys.TryGetValue(keyId?.Trim() ?? string.Empty, out key);

    public bool IsDeviceRevoked(string deviceId) =>
        !string.IsNullOrWhiteSpace(deviceId) && _revokedDevices.ContainsKey(deviceId.Trim());

    public void RevokeKey(string keyId, string reason)
    {
        if (string.IsNullOrWhiteSpace(keyId)) return;
        _keys.AddOrUpdate(
            keyId.Trim(),
            id => new FleetKeyMaterial(id, Array.Empty<byte>(), FleetCredentialDomain.SimulationOnly, DateTimeOffset.MinValue, DateTimeOffset.MinValue, IsRevoked: true),
            (_, existing) => existing with { IsRevoked = true });
    }

    public void RevokeDevice(string deviceId, string reason)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return;
        _revokedDevices[deviceId.Trim()] = string.IsNullOrWhiteSpace(reason) ? "REVOKED" : reason.Trim();
    }
}

/// <summary>
/// Versioned signed wire envelope wrapping a <see cref="FleetWire"/>-encoded <see cref="HydronomEnvelope"/>.
/// </summary>
public sealed record SignedFleetMessageEnvelopeV1(
    int SchemaVersion,
    string SchemaId,
    string SessionId,
    string SenderDeviceId,
    string SenderVehicleId,
    string TargetNodeId,
    string KeyId,
    FleetCredentialDomain CredentialDomain,
    long Sequence,
    string MessageId,
    string MessageType,
    DateTimeOffset IssuedUtc,
    DateTimeOffset ExpiresUtc,
    string PayloadJson,
    string SignatureHex)
{
    public const int CurrentVersion = 1;
    public const string CurrentSchemaId = "hydronom.signed_fleet_message.v1";

    public bool HasValidStructure() =>
        SchemaVersion == CurrentVersion &&
        string.Equals(SchemaId, CurrentSchemaId, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(SessionId) &&
        !string.IsNullOrWhiteSpace(SenderDeviceId) &&
        !string.IsNullOrWhiteSpace(SenderVehicleId) &&
        !string.IsNullOrWhiteSpace(TargetNodeId) &&
        !string.IsNullOrWhiteSpace(KeyId) &&
        Enum.IsDefined(CredentialDomain) &&
        Sequence > 0 &&
        !string.IsNullOrWhiteSpace(MessageId) &&
        !string.IsNullOrWhiteSpace(MessageType) &&
        ExpiresUtc > IssuedUtc &&
        !string.IsNullOrWhiteSpace(PayloadJson) &&
        !string.IsNullOrWhiteSpace(SignatureHex) &&
        SignatureHex.Length == 64;
}

public sealed record FleetSecurityAuditEntry(
    DateTimeOffset TimestampUtc,
    string Action,
    bool Allowed,
    string ReasonCode,
    string SessionId,
    string SenderDeviceId,
    string SenderVehicleId,
    string TargetNodeId,
    string KeyId,
    FleetCredentialDomain CredentialDomain,
    long Sequence,
    string MessageId,
    string MessageType);

public sealed record FleetMessageVerificationResult(
    bool Authenticated,
    string ReasonCode,
    HydronomEnvelope? DecodedEnvelope,
    SignedFleetMessageEnvelopeV1? SignedFrame,
    bool GrantsCommandAuthority,
    bool RequiresLocalSafetyEvaluation);

/// <summary>
/// P10 Section 6: Authenticated fleet messaging service using standard HMAC-SHA256.
///
/// SECURITY &amp; AUTONOMY BOUNDARIES:
/// - Authenticates device identity, session, key, credential domain, expiry, sequence, and anti-replay.
/// - Hard-blocks SimulationOnly credentials in PhysicalOperational mode.
/// - Supports zero-downtime key rotation and instant device/key revocation.
/// - Emits structured audit records with zero secret leakage.
/// - NEVER grants command or actuation authority: GrantsCommandAuthority is ALWAYS false;
///   each vehicle retains independent local safety and mission arbitration!
/// </summary>
public sealed class FleetMessageSecurityService
{
    private const string DomainPrefix = "HYDRONOM-FLEET-MSG-V1\0";
    private const int MaxAuditEntries = 10_000;
    private const int MaxReplayEntries = 50_000;

    private static readonly JsonSerializerOptions WireJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly IFleetKeyProvider _keyProvider;
    private readonly string _expectedSessionId;
    private readonly FleetCredentialDomain _runtimeDomain;
    private readonly TimeSpan _maxClockSkew;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenMessageIds = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _highestSequenceBySender = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _auditGate = new();
    private readonly List<FleetSecurityAuditEntry> _auditTrail = new();

    public FleetMessageSecurityService(
        IFleetKeyProvider keyProvider,
        string expectedSessionId,
        FleetCredentialDomain runtimeDomain,
        TimeSpan? maxClockSkew = null)
    {
        _keyProvider = keyProvider ?? throw new ArgumentNullException(nameof(keyProvider));
        if (string.IsNullOrWhiteSpace(expectedSessionId))
            throw new ArgumentException("SessionId is required.", nameof(expectedSessionId));
        _expectedSessionId = expectedSessionId.Trim();
        _runtimeDomain = runtimeDomain;
        _maxClockSkew = maxClockSkew ?? TimeSpan.FromSeconds(5);
    }

    public FleetCredentialDomain RuntimeDomain => _runtimeDomain;

    public IReadOnlyList<FleetSecurityAuditEntry> GetAuditTrail()
    {
        lock (_auditGate)
            return _auditTrail.ToArray();
    }

    public SignedFleetMessageEnvelopeV1 Sign(
        HydronomEnvelope envelope,
        FleetDeviceCredentialIdentity sender,
        long sequence,
        DateTimeOffset nowUtc,
        TimeSpan? timeToLive = null)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(sender);
        sender.Validate();
        if (sequence <= 0)
            throw new ArgumentOutOfRangeException(nameof(sequence), "Fleet message sequence must be positive.");

        if (_runtimeDomain == FleetCredentialDomain.PhysicalOperational &&
            sender.CredentialDomain == FleetCredentialDomain.SimulationOnly)
        {
            throw new InvalidOperationException("SIMULATION_CREDENTIAL_FORBIDDEN_IN_PHYSICAL_MODE: Cannot sign with SimulationOnly credentials in PhysicalOperational mode.");
        }

        if (_keyProvider.IsDeviceRevoked(sender.DeviceId))
            throw new InvalidOperationException($"DEVICE_REVOKED: Sender device '{sender.DeviceId}' is revoked.");

        if (!_keyProvider.TryGetKey(sender.KeyId, out var key) || key is null || !key.IsUsableAt(nowUtc))
            throw new InvalidOperationException($"SIGNING_KEY_UNAVAILABLE: Key '{sender.KeyId}' is missing, expired, or revoked.");

        if (key.Domain != sender.CredentialDomain)
            throw new InvalidOperationException($"KEY_DOMAIN_MISMATCH: Key '{sender.KeyId}' belongs to '{key.Domain}', not '{sender.CredentialDomain}'.");

        var ttl = timeToLive ?? TimeSpan.FromSeconds(30);
        if (ttl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeToLive), "TTL must be positive.");

        string payloadJson = FleetWire.Encode(envelope);
        var expiresUtc = nowUtc.Add(ttl);

        string canonical = BuildCanonicalInput(
            SignedFleetMessageEnvelopeV1.CurrentVersion,
            SignedFleetMessageEnvelopeV1.CurrentSchemaId,
            _expectedSessionId,
            sender.DeviceId,
            sender.VehicleId,
            envelope.TargetNodeId,
            sender.KeyId,
            sender.CredentialDomain,
            sequence,
            envelope.MessageId,
            envelope.MessageType,
            nowUtc,
            expiresUtc,
            payloadJson);

        byte[] mac = HMACSHA256.HashData(key.KeyBytes, Encoding.UTF8.GetBytes(canonical));
        string sigHex = Convert.ToHexString(mac).ToLowerInvariant();

        var signed = new SignedFleetMessageEnvelopeV1(
            SchemaVersion: SignedFleetMessageEnvelopeV1.CurrentVersion,
            SchemaId: SignedFleetMessageEnvelopeV1.CurrentSchemaId,
            SessionId: _expectedSessionId,
            SenderDeviceId: sender.DeviceId.Trim(),
            SenderVehicleId: sender.VehicleId.Trim(),
            TargetNodeId: envelope.TargetNodeId,
            KeyId: sender.KeyId.Trim(),
            CredentialDomain: sender.CredentialDomain,
            Sequence: sequence,
            MessageId: envelope.MessageId,
            MessageType: envelope.MessageType,
            IssuedUtc: nowUtc,
            ExpiresUtc: expiresUtc,
            PayloadJson: payloadJson,
            SignatureHex: sigHex);

        AppendAudit(nowUtc, "SIGN", true, "SIGNED_OK", signed);
        return signed;
    }

    public string EncodeWire(SignedFleetMessageEnvelopeV1 signed) =>
        JsonSerializer.Serialize(signed, WireJson);

    public FleetMessageVerificationResult VerifyWire(string wireJson, DateTimeOffset nowUtc)
    {
        SignedFleetMessageEnvelopeV1? frame;
        try
        {
            frame = JsonSerializer.Deserialize<SignedFleetMessageEnvelopeV1>(wireJson, WireJson);
        }
        catch (JsonException)
        {
            return Reject(nowUtc, null, "MALFORMED_SIGNED_FLEET_JSON");
        }

        return Verify(frame, nowUtc);
    }

    public FleetMessageVerificationResult Verify(SignedFleetMessageEnvelopeV1? frame, DateTimeOffset nowUtc)
    {
        if (frame is null || !frame.HasValidStructure())
            return Reject(nowUtc, frame, "INVALID_SIGNED_ENVELOPE_SCHEMA");

        // 1. Strict simulation-vs-physical credential isolation
        if (_runtimeDomain == FleetCredentialDomain.PhysicalOperational &&
            frame.CredentialDomain == FleetCredentialDomain.SimulationOnly)
        {
            return Reject(nowUtc, frame, "SIMULATION_CREDENTIAL_FORBIDDEN_IN_PHYSICAL_MODE");
        }

        // 2. Session identity binding
        if (!string.Equals(frame.SessionId, _expectedSessionId, StringComparison.Ordinal))
            return Reject(nowUtc, frame, "SESSION_ID_MISMATCH");

        // 3. Device revocation check
        if (_keyProvider.IsDeviceRevoked(frame.SenderDeviceId))
            return Reject(nowUtc, frame, "SENDER_DEVICE_REVOKED");

        // 4. Key lookup, revocation, domain match & key validity window
        if (!_keyProvider.TryGetKey(frame.KeyId, out var key) || key is null)
            return Reject(nowUtc, frame, "UNKNOWN_KEY_ID");

        if (key.IsRevoked)
            return Reject(nowUtc, frame, "KEY_REVOKED");

        if (!key.IsUsableAt(nowUtc))
            return Reject(nowUtc, frame, "KEY_EXPIRED_OR_NOT_YET_VALID");

        if (key.Domain != frame.CredentialDomain)
            return Reject(nowUtc, frame, "CREDENTIAL_DOMAIN_MISMATCH");

        if (_runtimeDomain == FleetCredentialDomain.PhysicalOperational &&
            key.Domain == FleetCredentialDomain.SimulationOnly)
        {
            return Reject(nowUtc, frame, "SIMULATION_KEY_FORBIDDEN_IN_PHYSICAL_MODE");
        }

        // 5. Constant-time HMAC-SHA256 integrity & authenticity check
        byte[] providedSig;
        try { providedSig = Convert.FromHexString(frame.SignatureHex); }
        catch (FormatException) { return Reject(nowUtc, frame, "INVALID_SIGNATURE_HEX"); }

        if (providedSig.Length != 32)
            return Reject(nowUtc, frame, "INVALID_SIGNATURE_LENGTH");

        string canonical = BuildCanonicalInput(
            frame.SchemaVersion,
            frame.SchemaId,
            frame.SessionId,
            frame.SenderDeviceId,
            frame.SenderVehicleId,
            frame.TargetNodeId,
            frame.KeyId,
            frame.CredentialDomain,
            frame.Sequence,
            frame.MessageId,
            frame.MessageType,
            frame.IssuedUtc,
            frame.ExpiresUtc,
            frame.PayloadJson);

        byte[] expectedSig = HMACSHA256.HashData(key.KeyBytes, Encoding.UTF8.GetBytes(canonical));
        if (!CryptographicOperations.FixedTimeEquals(expectedSig, providedSig))
            return Reject(nowUtc, frame, "INVALID_HMAC_SIGNATURE");

        // 6. Expiration and clock skew validation
        if (nowUtc > frame.ExpiresUtc + _maxClockSkew)
            return Reject(nowUtc, frame, "MESSAGE_EXPIRED");
        if (nowUtc < frame.IssuedUtc - _maxClockSkew)
            return Reject(nowUtc, frame, "MESSAGE_ISSUED_IN_FUTURE");

        // 7. Replay rejection (MessageId + strictly monotonic Sequence per SenderDeviceId)
        PruneReplayCacheIfNeeded(nowUtc);
        if (!_seenMessageIds.TryAdd(frame.MessageId, frame.ExpiresUtc))
            return Reject(nowUtc, frame, "REPLAY_DUPLICATE_MESSAGE_ID");

        bool seqOk = false;
        _highestSequenceBySender.AddOrUpdate(
            frame.SenderDeviceId,
            _ => { seqOk = true; return frame.Sequence; },
            (_, prev) =>
            {
                if (frame.Sequence > prev)
                {
                    seqOk = true;
                    return frame.Sequence;
                }
                seqOk = false;
                return prev;
            });

        if (!seqOk)
            return Reject(nowUtc, frame, "REPLAY_NON_MONOTONIC_SEQUENCE");

        // 8. Decode inner FleetWire HydronomEnvelope and verify sender consistency
        HydronomEnvelope? inner;
        try
        {
            inner = FleetWire.Decode(frame.PayloadJson);
        }
        catch (Exception)
        {
            return Reject(nowUtc, frame, "INNER_PAYLOAD_DECODE_FAILED");
        }

        if (inner is null)
            return Reject(nowUtc, frame, "UNKNOWN_INNER_MESSAGE_TYPE");

        if (!string.Equals(inner.SourceNodeId, frame.SenderVehicleId, StringComparison.OrdinalIgnoreCase))
            return Reject(nowUtc, frame, "INNER_SOURCE_VEHICLE_MISMATCH");

        AppendAudit(nowUtc, "VERIFY", true, "AUTHENTICATED_LOCAL_SAFETY_REQUIRED", frame);

        // Authentication NEVER grants command authority! Each vehicle preserves its own local safety veto.
        return new FleetMessageVerificationResult(
            Authenticated: true,
            ReasonCode: "AUTHENTICATED_LOCAL_SAFETY_REQUIRED",
            DecodedEnvelope: inner,
            SignedFrame: frame,
            GrantsCommandAuthority: false,
            RequiresLocalSafetyEvaluation: true);
    }

    private FleetMessageVerificationResult Reject(DateTimeOffset nowUtc, SignedFleetMessageEnvelopeV1? frame, string reason)
    {
        if (frame is not null)
            AppendAudit(nowUtc, "VERIFY", false, reason, frame);
        else
            AppendAudit(nowUtc, "VERIFY", false, reason, new SignedFleetMessageEnvelopeV1(
                0, "invalid", _expectedSessionId, "unknown", "unknown", "unknown", "unknown",
                _runtimeDomain, 0, "unknown", "unknown", nowUtc, nowUtc, "", ""));

        return new FleetMessageVerificationResult(
            Authenticated: false,
            ReasonCode: reason,
            DecodedEnvelope: null,
            SignedFrame: frame,
            GrantsCommandAuthority: false,
            RequiresLocalSafetyEvaluation: true);
    }

    private void AppendAudit(DateTimeOffset nowUtc, string action, bool allowed, string reason, SignedFleetMessageEnvelopeV1 f)
    {
        lock (_auditGate)
        {
            if (_auditTrail.Count >= MaxAuditEntries)
                _auditTrail.RemoveAt(0);
            _auditTrail.Add(new FleetSecurityAuditEntry(
                TimestampUtc: nowUtc,
                Action: action,
                Allowed: allowed,
                ReasonCode: reason,
                SessionId: f.SessionId,
                SenderDeviceId: f.SenderDeviceId,
                SenderVehicleId: f.SenderVehicleId,
                TargetNodeId: f.TargetNodeId,
                KeyId: f.KeyId,
                CredentialDomain: f.CredentialDomain,
                Sequence: f.Sequence,
                MessageId: f.MessageId,
                MessageType: f.MessageType));
        }
    }

    private void PruneReplayCacheIfNeeded(DateTimeOffset nowUtc)
    {
        if (_seenMessageIds.Count < MaxReplayEntries)
            return;
        foreach (var kv in _seenMessageIds)
        {
            if (kv.Value <= nowUtc)
                _seenMessageIds.TryRemove(kv.Key, out _);
        }
    }

    private static string BuildCanonicalInput(
        int schemaVersion,
        string schemaId,
        string sessionId,
        string senderDeviceId,
        string senderVehicleId,
        string targetNodeId,
        string keyId,
        FleetCredentialDomain domain,
        long sequence,
        string messageId,
        string messageType,
        DateTimeOffset issuedUtc,
        DateTimeOffset expiresUtc,
        string payloadJson) =>
        string.Concat(
            DomainPrefix,
            schemaVersion.ToString(CultureInfo.InvariantCulture), "|",
            schemaId, "|",
            sessionId, "|",
            senderDeviceId, "|",
            senderVehicleId, "|",
            targetNodeId, "|",
            keyId, "|",
            ((int)domain).ToString(CultureInfo.InvariantCulture), "|",
            sequence.ToString(CultureInfo.InvariantCulture), "|",
            messageId, "|",
            messageType, "|",
            issuedUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), "|",
            expiresUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), "|",
            payloadJson);
}

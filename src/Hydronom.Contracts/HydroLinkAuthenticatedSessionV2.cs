using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Hydronom.Contracts;

[Flags]
public enum HydroLinkPeerScope : byte
{
    None = 0,
    ObserveTelemetry = 1 << 0,
    SendMotionTargets = 1 << 1,
    ManageSession = 1 << 2
}

public enum HydroLinkAuthRejectReason : byte
{
    None = 0,
    PlaintextDowngrade = 1,
    MalformedEnvelope = 2,
    SessionRevoked = 3,
    SessionMismatch = 4,
    SessionExpired = 5,
    WrongPeer = 6,
    InsufficientScope = 7,
    KeyRevoked = 8,
    UnknownKey = 9,
    BadMac = 10,
    ReplayOrOldSequence = 11
}

public sealed record HydroLinkVerifiedEnvelopeV2(
    ulong SessionId,
    uint KeyId,
    string PeerId,
    ulong AuthSequence,
    ulong ExpiresAtMs,
    HydroLinkV2Kind InnerKind,
    HydroLinkPeerScope Scope,
    byte[] InnerPayload);

public sealed record HydroLinkAuthVerifyResult(
    bool Accepted,
    HydroLinkAuthRejectReason RejectReason,
    HydroLinkVerifiedEnvelopeV2? Envelope)
{
    public static HydroLinkAuthVerifyResult Ok(HydroLinkVerifiedEnvelopeV2 envelope) =>
        new(true, HydroLinkAuthRejectReason.None, envelope);

    public static HydroLinkAuthVerifyResult Reject(HydroLinkAuthRejectReason reason) =>
        new(false, reason, null);
}

/// <summary>
/// Wraps a 32-byte symmetric authentication key while redacting all secret bytes from logs and ToString().
/// </summary>
public sealed class HydroLinkKeyMaterial : IDisposable
{
    private readonly byte[] _secret;
    private bool _disposed;

    public uint KeyId { get; }

    public HydroLinkKeyMaterial(uint keyId, ReadOnlySpan<byte> secret)
    {
        if (secret.Length != HydroLinkAuthenticatedSessionV2.KeyLengthBytes)
            throw new ArgumentException($"Key must be exactly {HydroLinkAuthenticatedSessionV2.KeyLengthBytes} bytes.", nameof(secret));

        KeyId = keyId;
        _secret = secret.ToArray();
    }

    internal byte[] ComputeEnvelopeMac(ReadOnlySpan<byte> headerAndInnerPayload)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(HydroLinkKeyMaterial));

        using var hmac = new HMACSHA256(_secret);
        byte[] input = new byte[HydroLinkAuthenticatedSessionV2.MacDomainPrefix.Length + headerAndInnerPayload.Length];
        HydroLinkAuthenticatedSessionV2.MacDomainPrefix.CopyTo(input, 0);
        headerAndInnerPayload.CopyTo(input.AsSpan(HydroLinkAuthenticatedSessionV2.MacDomainPrefix.Length));
        return hmac.ComputeHash(input);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            CryptographicOperations.ZeroMemory(_secret);
            _disposed = true;
        }
    }

    public override string ToString() => $"HydroLinkKeyMaterial(KeyId={KeyId}, Secret=[REDACTED])";
}

/// <summary>
/// HYD-L07 trusted peer &amp; authenticated HR/2 session mirroring <c>hydrust_core::auth_session::TrustedPeerSession</c>.
/// Uses standard HMAC-SHA256 for authentication while preserving outer CRC-16 strictly for transport error detection.
/// </summary>
public sealed class HydroLinkAuthenticatedSessionV2 : IDisposable
{
    public const int EnvelopeHeaderLength = 48;
    public const int FixedIdBytes = 16;
    public const int MacLengthBytes = 32;
    public const int KeyLengthBytes = 32;
    public const int MaxInnerPayloadBytes =
        HydroLinkHandshakeV2.MaxPayloadBytes - EnvelopeHeaderLength - MacLengthBytes;

    internal static readonly byte[] MacDomainPrefix = Encoding.ASCII.GetBytes("HYDROLINK-HR2-AUTH-V1\0");

    private readonly ulong _sessionId;
    private readonly byte[] _expectedPeerFixed;
    private readonly string _expectedPeerId;
    private readonly HydroLinkPeerScope _allowedScope;
    private readonly ulong _sessionExpiresAtMs;
    private readonly Dictionary<uint, HydroLinkKeyMaterial> _activeKeys = new();
    private readonly HashSet<uint> _revokedKeyIds = new();
    private bool _revoked;
    private ulong _lastAcceptedSequence;

    public HydroLinkAuthenticatedSessionV2(
        ulong sessionId,
        string expectedPeerId,
        HydroLinkPeerScope allowedScope,
        ulong sessionExpiresAtMs,
        uint initialKeyId,
        ReadOnlySpan<byte> initialKey)
    {
        if (string.IsNullOrWhiteSpace(expectedPeerId))
            throw new ArgumentException("PeerId is required.", nameof(expectedPeerId));

        _sessionId = sessionId;
        _expectedPeerId = expectedPeerId;
        _expectedPeerFixed = EncodeFixedPeerId(expectedPeerId);
        _allowedScope = allowedScope;
        _sessionExpiresAtMs = sessionExpiresAtMs;
        _activeKeys[initialKeyId] = new HydroLinkKeyMaterial(initialKeyId, initialKey);
    }

    public ulong SessionId => _sessionId;
    public string ExpectedPeerId => _expectedPeerId;
    public bool IsRevoked => _revoked;
    public ulong LastAcceptedSequence => _lastAcceptedSequence;

    public void RevokeSession() => _revoked = true;

    public bool InstallRotatedKey(uint keyId, ReadOnlySpan<byte> secret)
    {
        if (_revokedKeyIds.Contains(keyId))
            return false;

        if (_activeKeys.TryGetValue(keyId, out var existing))
            existing.Dispose();

        _activeKeys[keyId] = new HydroLinkKeyMaterial(keyId, secret);
        return true;
    }

    public void RevokeKey(uint keyId)
    {
        _revokedKeyIds.Add(keyId);
        if (_activeKeys.Remove(keyId, out var key))
            key.Dispose();
    }

    public static byte[] SealEnvelope(
        ulong sessionId,
        uint keyId,
        ReadOnlySpan<byte> key,
        string peerId,
        ulong authSequence,
        ulong expiresAtMs,
        HydroLinkV2Kind innerKind,
        HydroLinkPeerScope scope,
        ReadOnlySpan<byte> innerPayload)
    {
        if (innerKind == HydroLinkV2Kind.AuthenticatedEnvelope)
            throw new ArgumentException("Nested AuthenticatedEnvelope is forbidden.", nameof(innerKind));
        if (authSequence == 0)
            throw new ArgumentOutOfRangeException(nameof(authSequence), "Auth sequence must be >= 1.");
        if (innerPayload.Length > MaxInnerPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(innerPayload));

        byte[] peerBytes = EncodeFixedPeerId(peerId);
        int bodyLen = EnvelopeHeaderLength + innerPayload.Length;
        byte[] output = new byte[bodyLen + MacLengthBytes];

        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(0, 8), sessionId);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(8, 4), keyId);
        peerBytes.CopyTo(output, 12);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(28, 8), authSequence);
        BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(36, 8), expiresAtMs);
        output[44] = (byte)innerKind;
        output[45] = (byte)scope;
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(46, 2), (ushort)innerPayload.Length);
        innerPayload.CopyTo(output.AsSpan(48));

        using var mat = new HydroLinkKeyMaterial(keyId, key);
        byte[] mac = mat.ComputeEnvelopeMac(output.AsSpan(0, bodyLen));
        mac.CopyTo(output, bodyLen);
        return output;
    }

    public HydroLinkAuthVerifyResult VerifyFrame(HydroLinkDecodedFrameV2 frame, ulong nowMs)
        => VerifyFrame(frame.Kind, frame.Payload, nowMs);

    public HydroLinkAuthVerifyResult VerifyFrame(HydroLinkV2Kind frameKind, ReadOnlySpan<byte> payload, ulong nowMs)
    {
        if (frameKind != HydroLinkV2Kind.AuthenticatedEnvelope)
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.PlaintextDowngrade);

        if (payload.Length < EnvelopeHeaderLength + MacLengthBytes)
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.MalformedEnvelope);

        ulong sessionId = BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(0, 8));
        uint keyId = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(8, 4));
        ReadOnlySpan<byte> peerBytes = payload.Slice(12, FixedIdBytes);
        ulong authSequence = BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(28, 8));
        ulong expiresAtMs = BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(36, 8));
        byte rawInnerKind = payload[44];
        if (!Enum.IsDefined(typeof(HydroLinkV2Kind), rawInnerKind))
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.MalformedEnvelope);

        var innerKind = (HydroLinkV2Kind)rawInnerKind;
        if (innerKind == HydroLinkV2Kind.AuthenticatedEnvelope)
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.MalformedEnvelope);

        var scope = (HydroLinkPeerScope)payload[45];
        int innerLen = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(46, 2));
        int bodyLen = EnvelopeHeaderLength + innerLen;
        if (innerLen > MaxInnerPayloadBytes || payload.Length != bodyLen + MacLengthBytes)
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.MalformedEnvelope);

        if (_revoked)
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.SessionRevoked);

        if (sessionId != _sessionId)
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.SessionMismatch);

        if (nowMs > _sessionExpiresAtMs || nowMs > expiresAtMs)
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.SessionExpired);

        if (!peerBytes.SequenceEqual(_expectedPeerFixed))
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.WrongPeer);

        var requiredScope = RequiredScopeFor(innerKind);
        if ((scope & _allowedScope) != scope || (scope & requiredScope) != requiredScope)
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.InsufficientScope);

        if (_revokedKeyIds.Contains(keyId))
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.KeyRevoked);

        if (!_activeKeys.TryGetValue(keyId, out var keyMat))
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.UnknownKey);

        byte[] expectedMac = keyMat.ComputeEnvelopeMac(payload.Slice(0, bodyLen));
        ReadOnlySpan<byte> receivedMac = payload.Slice(bodyLen, MacLengthBytes);
        if (!CryptographicOperations.FixedTimeEquals(expectedMac, receivedMac))
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.BadMac);

        if (authSequence == 0 || authSequence <= _lastAcceptedSequence)
            return HydroLinkAuthVerifyResult.Reject(HydroLinkAuthRejectReason.ReplayOrOldSequence);

        _lastAcceptedSequence = authSequence;
        var verified = new HydroLinkVerifiedEnvelopeV2(
            sessionId,
            keyId,
            DecodeFixedPeerId(peerBytes),
            authSequence,
            expiresAtMs,
            innerKind,
            scope,
            payload.Slice(EnvelopeHeaderLength, innerLen).ToArray());

        return HydroLinkAuthVerifyResult.Ok(verified);
    }

    public string FormatDiagnosticSummary() =>
        $"HydroLinkAuthSession(SessionId={_sessionId}, Peer={_expectedPeerId}, Scope={_allowedScope}, ActiveKeyIds=[{string.Join(",", _activeKeys.Keys)}], Revoked={_revoked}, LastSeq={_lastAcceptedSequence}, Secrets=[REDACTED])";

    public override string ToString() => FormatDiagnosticSummary();

    public void Dispose()
    {
        foreach (var kv in _activeKeys.Values)
            kv.Dispose();
        _activeKeys.Clear();
    }

    private static HydroLinkPeerScope RequiredScopeFor(HydroLinkV2Kind kind) => kind switch
    {
        HydroLinkV2Kind.MotionTarget => HydroLinkPeerScope.SendMotionTargets,
        HydroLinkV2Kind.SessionHello or HydroLinkV2Kind.SessionAck => HydroLinkPeerScope.ManageSession,
        HydroLinkV2Kind.Measurement or HydroLinkV2Kind.SensorHealth or HydroLinkV2Kind.ActuatorHealth or HydroLinkV2Kind.MotionTargetAck =>
            HydroLinkPeerScope.ObserveTelemetry,
        _ => (HydroLinkPeerScope)0xFF
    };

    private static byte[] EncodeFixedPeerId(string peerId)
    {
        byte[] raw = Encoding.ASCII.GetBytes(peerId);
        if (raw.Length == 0 || raw.Length > FixedIdBytes)
            throw new ArgumentException($"PeerId must be 1..{FixedIdBytes} ASCII bytes.", nameof(peerId));

        byte[] padded = new byte[FixedIdBytes];
        raw.CopyTo(padded, 0);
        return padded;
    }

    private static string DecodeFixedPeerId(ReadOnlySpan<byte> fixedBytes)
    {
        int len = fixedBytes.IndexOf((byte)0);
        if (len < 0) len = fixedBytes.Length;
        return Encoding.ASCII.GetString(fixedBytes.Slice(0, len));
    }
}

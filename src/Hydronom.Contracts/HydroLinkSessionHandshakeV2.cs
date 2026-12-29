using System;
using System.Buffers.Binary;
using System.Text;

namespace Hydronom.Contracts;

/// <summary>
/// HR/2 wire message kinds (strictly separated from frozen HR/1 kinds 1..3).
/// </summary>
public enum HydroLinkV2Kind : byte
{
    SessionHello = 0x10,
    SessionAck = 0x11,
    Measurement = 0x20,
    SensorHealth = 0x21,
    /// <summary>Feedback of the actuator electronics: channel count and a mask of the channels that work.</summary>
    ActuatorHealth = 0x22,
    MotionTarget = 0x30,
    MotionTargetAck = 0x31,
    AuthenticatedEnvelope = 0x40
}

[Flags]
public enum HydroLinkModeMask : uint
{
    None = 0,
    DiagnosticOnly = 1u << 0,
    ReferenceSil = 1u << 1,
    IntegratedSil = 1u << 2,
    Hil = 1u << 3,
    Field = 1u << 4
}

[Flags]
public enum HydroLinkFrameMask : uint
{
    None = 0,
    Map = 1u << 0,
    Odom = 1u << 1,
    BaseLink = 1u << 2,
    SensorLink = 1u << 3
}

[Flags]
public enum HydroLinkFeatureMask : uint
{
    None = 0,
    MotionTargetsV2 = 1u << 0,
    ProfileDigestBinding = 1u << 1,
    MeasurementHealthV2 = 1u << 2,
    AuthenticatedSession = 1u << 3,
    KnownMask = MotionTargetsV2 | ProfileDigestBinding | MeasurementHealthV2 | AuthenticatedSession
}

public enum HydroLinkHandshakeStatus : byte
{
    Accepted = 0,
    RejectedVehicleMismatch = 1,
    RejectedStaleSession = 2,
    RejectedProfileDigestMismatch = 3,
    RejectedUnknownMandatoryFeature = 4,
    RejectedUnsupportedMandatoryFeature = 5,
    RejectedBoundaryVersionMismatch = 6,
    RejectedNoCommonMode = 7,
    RejectedNoCommonFrame = 8,
    RejectedInvalidIdentity = 9
}

/// <summary>
/// Fixed-layout HR/2 SessionHello payload (100 bytes little-endian) mirroring <c>hydrust_core::handshake::SessionHello</c>.
/// </summary>
public sealed record HydroLinkSessionHelloV2(
    string VehicleId,
    string ExecutorId,
    byte[] ProfileDigestSha256,
    ulong SessionId,
    ulong SessionEpoch,
    HydroLinkModeMask SupportedModes,
    HydroLinkFrameMask SupportedFrames,
    HydroLinkFeatureMask SupportedFeatures,
    HydroLinkFeatureMask RequiredFeatures,
    ushort BoundaryVersion,
    ushort Flags = 0)
{
    public const int WirePayloadLength = 100;
    public const int FixedIdBytes = 16;
    public const int ProfileDigestLength = 32;
    public const ushort CurrentBoundaryVersion = 2;

    public static HydroLinkSessionHelloV2 FromHexDigest(
        string vehicleId,
        string executorId,
        string profileDigestHex,
        ulong sessionId,
        ulong sessionEpoch,
        HydroLinkModeMask supportedModes,
        HydroLinkFrameMask supportedFrames,
        HydroLinkFeatureMask supportedFeatures,
        HydroLinkFeatureMask requiredFeatures,
        ushort boundaryVersion = CurrentBoundaryVersion,
        ushort flags = 0)
    {
        if (string.IsNullOrWhiteSpace(profileDigestHex) || profileDigestHex.Trim().Length != 64)
            throw new ArgumentException("Profile digest hex must be 64 hex characters (32 bytes SHA-256).", nameof(profileDigestHex));

        return new HydroLinkSessionHelloV2(
            VehicleId: vehicleId,
            ExecutorId: executorId,
            ProfileDigestSha256: Convert.FromHexString(profileDigestHex.Trim()),
            SessionId: sessionId,
            SessionEpoch: sessionEpoch,
            SupportedModes: supportedModes,
            SupportedFrames: supportedFrames,
            SupportedFeatures: supportedFeatures,
            RequiredFeatures: requiredFeatures,
            BoundaryVersion: boundaryVersion,
            Flags: flags);
    }

    public int EncodePayload(Span<byte> destination)
    {
        if (destination.Length < WirePayloadLength)
            throw new ArgumentException($"Destination buffer must be at least {WirePayloadLength} bytes.", nameof(destination));
        if (ProfileDigestSha256 is null || ProfileDigestSha256.Length != ProfileDigestLength)
            throw new ArgumentException($"ProfileDigestSha256 must be exactly {ProfileDigestLength} bytes.");

        destination[..WirePayloadLength].Clear();
        WriteFixedAscii(VehicleId, destination[0..16], nameof(VehicleId));
        WriteFixedAscii(ExecutorId, destination[16..32], nameof(ExecutorId));
        ProfileDigestSha256.AsSpan().CopyTo(destination[32..64]);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[64..72], SessionId);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[72..80], SessionEpoch);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[80..84], (uint)SupportedModes);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[84..88], (uint)SupportedFrames);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[88..92], (uint)SupportedFeatures);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[92..96], (uint)RequiredFeatures);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[96..98], BoundaryVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[98..100], Flags);
        return WirePayloadLength;
    }

    public static bool TryDecodePayload(ReadOnlySpan<byte> payload, out HydroLinkSessionHelloV2? hello)
    {
        hello = null;
        if (payload.Length != WirePayloadLength)
            return false;

        if (!TryReadFixedAscii(payload[0..16], out var vehicleId) ||
            !TryReadFixedAscii(payload[16..32], out var executorId))
        {
            return false;
        }

        var digest = payload[32..64].ToArray();
        ulong sessionId = BinaryPrimitives.ReadUInt64LittleEndian(payload[64..72]);
        ulong sessionEpoch = BinaryPrimitives.ReadUInt64LittleEndian(payload[72..80]);
        var modes = (HydroLinkModeMask)BinaryPrimitives.ReadUInt32LittleEndian(payload[80..84]);
        var frames = (HydroLinkFrameMask)BinaryPrimitives.ReadUInt32LittleEndian(payload[84..88]);
        var supportedFeatures = (HydroLinkFeatureMask)BinaryPrimitives.ReadUInt32LittleEndian(payload[88..92]);
        var requiredFeatures = (HydroLinkFeatureMask)BinaryPrimitives.ReadUInt32LittleEndian(payload[92..96]);
        ushort boundaryVersion = BinaryPrimitives.ReadUInt16LittleEndian(payload[96..98]);
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(payload[98..100]);

        hello = new HydroLinkSessionHelloV2(
            VehicleId: vehicleId,
            ExecutorId: executorId,
            ProfileDigestSha256: digest,
            SessionId: sessionId,
            SessionEpoch: sessionEpoch,
            SupportedModes: modes,
            SupportedFrames: frames,
            SupportedFeatures: supportedFeatures,
            RequiredFeatures: requiredFeatures,
            BoundaryVersion: boundaryVersion,
            Flags: flags);
        return true;
    }

    private static void WriteFixedAscii(string value, Span<byte> slot, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{paramName} cannot be empty.", paramName);

        byte[] utf8 = Encoding.UTF8.GetBytes(value.Trim());
        if (utf8.Length == 0 || utf8.Length > FixedIdBytes)
            throw new ArgumentException($"{paramName} must be 1..{FixedIdBytes} UTF-8 bytes.", paramName);

        foreach (byte b in utf8)
        {
            if (b == 0)
                throw new ArgumentException($"{paramName} cannot contain NUL bytes.", paramName);
        }

        utf8.CopyTo(slot);
    }

    private static bool TryReadFixedAscii(ReadOnlySpan<byte> slot, out string value)
    {
        value = string.Empty;
        int len = slot.IndexOf((byte)0);
        if (len < 0) len = slot.Length;
        if (len == 0) return false;

        // Trailing padding after first NUL must be strictly zero
        for (int i = len; i < slot.Length; i++)
        {
            if (slot[i] != 0)
                return false;
        }

        value = Encoding.UTF8.GetString(slot[..len]);
        return !string.IsNullOrWhiteSpace(value);
    }
}

public sealed record HydroLinkHandshakeDecisionV2(
    HydroLinkHandshakeStatus Status,
    bool Accepted,
    bool AllowsMotionTargets,
    bool AllowsActuation,
    HydroLinkModeMask CommonModes,
    HydroLinkFrameMask CommonFrames,
    HydroLinkFeatureMask CommonFeatures,
    ulong AcceptedSessionId,
    ulong AcceptedSessionEpoch,
    string DiagnosticReason);

/// <summary>
/// HR/2 wire framing and deterministic capability/session handshake evaluator (HYD-L02).
/// Mirrors <c>hydrust_core::handshake</c> byte-for-byte.
///
/// INVARIANT: A successful handshake computes common capability and permits motion-target
/// exchange ONLY; it NEVER grants physical actuation authority (<c>AllowsActuation == false</c>).
/// </summary>
public static class HydroLinkHandshakeV2
{
    public const int HeaderLength = 10;
    public const int MaxPayloadBytes = 1024;
    public const int MaxFrameBytes = HeaderLength + MaxPayloadBytes + 2;

    public static int EncodeFrame(HydroLinkV2Kind kind, uint sequence, ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        if (payload.Length > MaxPayloadBytes)
            throw new ArgumentOutOfRangeException(nameof(payload), $"HR/2 payload exceeds {MaxPayloadBytes} bytes.");

        int total = HeaderLength + payload.Length + 2;
        if (destination.Length < total)
            throw new ArgumentException($"Destination buffer must be at least {total} bytes.", nameof(destination));

        destination[0] = (byte)'H';
        destination[1] = (byte)'R';
        destination[2] = (byte)HydroLinkProtocolVersion.Hr2HydroLink;
        destination[3] = (byte)kind;
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..8], sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[8..10], (ushort)payload.Length);
        payload.CopyTo(destination[10..(10 + payload.Length)]);
        ushort crc = HydroLinkCompatibility.Crc16CcittFalse(destination[..(10 + payload.Length)]);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[(10 + payload.Length)..total], crc);
        return total;
    }

    public static bool TryDecodeFrame(
        ReadOnlySpan<byte> frame,
        out HydroLinkV2Kind kind,
        out uint sequence,
        out ReadOnlySpan<byte> payload,
        out HydroLinkFrameStatus status)
    {
        kind = default;
        sequence = 0;
        payload = default;

        if (frame.Length == 0)
        {
            status = HydroLinkFrameStatus.TruncatedOrFragmented;
            return false;
        }
        if (frame[0] != (byte)'H' || (frame.Length >= 2 && frame[1] != (byte)'R'))
        {
            status = HydroLinkFrameStatus.InvalidMagic;
            return false;
        }
        if (frame.Length < HeaderLength)
        {
            status = HydroLinkFrameStatus.TruncatedOrFragmented;
            return false;
        }
        if (frame[2] != (byte)HydroLinkProtocolVersion.Hr2HydroLink)
        {
            status = HydroLinkFrameStatus.UnsupportedVersion;
            return false;
        }

        byte rawKind = frame[3];
        if (!Enum.IsDefined(typeof(HydroLinkV2Kind), rawKind))
        {
            status = HydroLinkFrameStatus.UnknownKind;
            return false;
        }

        int declaredLen = BinaryPrimitives.ReadUInt16LittleEndian(frame[8..10]);
        if (declaredLen > MaxPayloadBytes)
        {
            status = HydroLinkFrameStatus.InvalidPayload;
            return false;
        }

        int expectedTotal = HeaderLength + declaredLen + 2;
        if (frame.Length < expectedTotal)
        {
            status = HydroLinkFrameStatus.TruncatedOrFragmented;
            return false;
        }
        if (frame.Length > expectedTotal)
        {
            status = HydroLinkFrameStatus.TrailingBytes;
            return false;
        }

        int crcOffset = HeaderLength + declaredLen;
        ushort expectedCrc = HydroLinkCompatibility.Crc16CcittFalse(frame[..crcOffset]);
        ushort actualCrc = BinaryPrimitives.ReadUInt16LittleEndian(frame[crcOffset..]);
        if (expectedCrc != actualCrc)
        {
            status = HydroLinkFrameStatus.BadCrc;
            return false;
        }

        kind = (HydroLinkV2Kind)rawKind;
        sequence = BinaryPrimitives.ReadUInt32LittleEndian(frame[4..8]);
        payload = frame[HeaderLength..crcOffset];
        status = HydroLinkFrameStatus.Complete;
        return true;
    }

    public static HydroLinkHandshakeDecisionV2 Evaluate(
        HydroLinkSessionHelloV2 local,
        HydroLinkSessionHelloV2 peer,
        ulong minimumAcceptedSessionEpoch = 0)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(peer);

        if (string.IsNullOrWhiteSpace(local.VehicleId) || string.IsNullOrWhiteSpace(peer.VehicleId) ||
            string.IsNullOrWhiteSpace(local.ExecutorId) || string.IsNullOrWhiteSpace(peer.ExecutorId) ||
            local.ProfileDigestSha256 is null || local.ProfileDigestSha256.Length != HydroLinkSessionHelloV2.ProfileDigestLength ||
            peer.ProfileDigestSha256 is null || peer.ProfileDigestSha256.Length != HydroLinkSessionHelloV2.ProfileDigestLength ||
            local.SessionId == 0 || peer.SessionId == 0)
        {
            return Reject(HydroLinkHandshakeStatus.RejectedInvalidIdentity, "HANDSHAKE_INVALID_IDENTITY");
        }

        if (!string.Equals(local.VehicleId.Trim(), peer.VehicleId.Trim(), StringComparison.Ordinal))
            return Reject(HydroLinkHandshakeStatus.RejectedVehicleMismatch, "HANDSHAKE_VEHICLE_MISMATCH");

        if (local.BoundaryVersion != peer.BoundaryVersion)
            return Reject(HydroLinkHandshakeStatus.RejectedBoundaryVersionMismatch, "HANDSHAKE_BOUNDARY_VERSION_MISMATCH");

        // Stale session check: same vehicle with old epoch or mismatched session ID is rejected fail-closed
        if (peer.SessionEpoch < minimumAcceptedSessionEpoch ||
            peer.SessionEpoch < local.SessionEpoch ||
            peer.SessionId != local.SessionId)
        {
            return Reject(HydroLinkHandshakeStatus.RejectedStaleSession, "HANDSHAKE_STALE_OR_MISMATCHED_SESSION");
        }

        if (!local.ProfileDigestSha256.AsSpan().SequenceEqual(peer.ProfileDigestSha256))
            return Reject(HydroLinkHandshakeStatus.RejectedProfileDigestMismatch, "HANDSHAKE_PROFILE_DIGEST_MISMATCH");

        // Any unknown mandatory feature bit MUST be rejected fail-closed
        uint known = (uint)HydroLinkFeatureMask.KnownMask;
        if ((((uint)peer.RequiredFeatures) & ~known) != 0 ||
            (((uint)local.RequiredFeatures) & ~known) != 0)
        {
            return Reject(HydroLinkHandshakeStatus.RejectedUnknownMandatoryFeature, "HANDSHAKE_UNKNOWN_MANDATORY_FEATURE");
        }

        // Every mandatory feature requested by either side must be supported by the other side
        if ((peer.RequiredFeatures & ~local.SupportedFeatures) != 0 ||
            (local.RequiredFeatures & ~peer.SupportedFeatures) != 0)
        {
            return Reject(HydroLinkHandshakeStatus.RejectedUnsupportedMandatoryFeature, "HANDSHAKE_UNSUPPORTED_MANDATORY_FEATURE");
        }

        var commonModes = local.SupportedModes & peer.SupportedModes;
        if (commonModes == HydroLinkModeMask.None)
            return Reject(HydroLinkHandshakeStatus.RejectedNoCommonMode, "HANDSHAKE_NO_COMMON_MODE");

        var commonFrames = local.SupportedFrames & peer.SupportedFrames;
        if (commonFrames == HydroLinkFrameMask.None)
            return Reject(HydroLinkHandshakeStatus.RejectedNoCommonFrame, "HANDSHAKE_NO_COMMON_FRAME");

        var commonFeatures = (local.SupportedFeatures & peer.SupportedFeatures) & HydroLinkFeatureMask.KnownMask;
        bool allowsMotionTargets =
            (commonFeatures & HydroLinkFeatureMask.MotionTargetsV2) != 0 &&
            (commonModes & ~HydroLinkModeMask.DiagnosticOnly) != 0;

        // INVARIANT: Connection/handshake NEVER grants physical actuation authority by itself.
        return new HydroLinkHandshakeDecisionV2(
            Status: HydroLinkHandshakeStatus.Accepted,
            Accepted: true,
            AllowsMotionTargets: allowsMotionTargets,
            AllowsActuation: false,
            CommonModes: commonModes,
            CommonFrames: commonFrames,
            CommonFeatures: commonFeatures,
            AcceptedSessionId: peer.SessionId,
            AcceptedSessionEpoch: peer.SessionEpoch,
            DiagnosticReason: "HANDSHAKE_ACCEPTED_LOCAL_VETO_REQUIRED");
    }

    private static HydroLinkHandshakeDecisionV2 Reject(HydroLinkHandshakeStatus status, string reason) => new(
        Status: status,
        Accepted: false,
        AllowsMotionTargets: false,
        AllowsActuation: false,
        CommonModes: HydroLinkModeMask.None,
        CommonFrames: HydroLinkFrameMask.None,
        CommonFeatures: HydroLinkFeatureMask.None,
        AcceptedSessionId: 0,
        AcceptedSessionEpoch: 0,
        DiagnosticReason: reason);
}

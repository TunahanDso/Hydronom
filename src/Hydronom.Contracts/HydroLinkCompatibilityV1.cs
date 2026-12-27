using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.Contracts;

/// <summary>
/// Canonical HydroLink major wire protocol versions (HYD-L01 / ADR-002).
/// HR/1 (version 1) is frozen for legacy Heartbeat/Status/SensorSample only.
/// Motion targets, profile-digest handshakes, and authenticated control require HR/2 (version 2).
/// </summary>
public enum HydroLinkProtocolVersion : byte
{
    Unknown = 0,
    Hr1Legacy = 1,
    Hr2HydroLink = 2
}

/// <summary>
/// Explicit framing &amp; fragmentation classification so partial or oversized buffers are never undefined.
/// </summary>
public enum HydroLinkFrameStatus
{
    Complete = 0,
    TruncatedOrFragmented = 1,
    TrailingBytes = 2,
    InvalidMagic = 3,
    UnsupportedVersion = 4,
    UnknownKind = 5,
    InvalidPayload = 6,
    BadCrc = 7
}

public enum HydroLinkNegotiationState
{
    Negotiated = 0,
    DiagnosticOnly = 1
}

public sealed record HydroLinkNegotiationResult(
    HydroLinkNegotiationState State,
    HydroLinkProtocolVersion NegotiatedVersion,
    bool AllowsMotionTargets,
    bool AllowsActuation,
    string DiagnosticReason);

public sealed record HydroLinkHr1Inspection(
    HydroLinkFrameStatus Status,
    byte Version,
    byte Kind,
    uint Sequence,
    int DeclaredPayloadLength,
    int ActualBufferLength,
    string DiagnosticMessage);

/// <summary>
/// Shared, dependency-free HydroLink HR/1 compatibility, fragmentation classification, and version negotiation
/// contract (HYD-L01). Mirrors <c>hydrust-core::wire</c> byte-for-byte.
/// </summary>
public static class HydroLinkCompatibility
{
    public const int Hr1HeaderLength = 10;
    public const int Hr1MaxPayloadBytes = 256;
    public const int Hr1MaxFrameBytes = Hr1HeaderLength + Hr1MaxPayloadBytes + 2;
    public const int Hr2MaxPayloadBytes = 1024;
    public const string SharedHr1HeartbeatVectorHex = "48520101785634120000e8b7";

    /// <summary>
    /// Negotiates the highest mutually supported HydroLink major version.
    /// Any incompatibility or HR/1-only peer when motion targets are required enters <see cref="HydroLinkNegotiationState.DiagnosticOnly"/>.
    /// </summary>
    public static HydroLinkNegotiationResult Negotiate(
        IReadOnlyCollection<byte>? localSupportedVersions,
        IReadOnlyCollection<byte>? peerSupportedVersions,
        bool requiresMotionTargets)
    {
        if (localSupportedVersions is null || localSupportedVersions.Count == 0 ||
            peerSupportedVersions is null || peerSupportedVersions.Count == 0)
        {
            return new HydroLinkNegotiationResult(
                State: HydroLinkNegotiationState.DiagnosticOnly,
                NegotiatedVersion: HydroLinkProtocolVersion.Unknown,
                AllowsMotionTargets: false,
                AllowsActuation: false,
                DiagnosticReason: "NEGOTIATION_EMPTY_VERSION_SET");
        }

        var knownLocal = localSupportedVersions.Where(v => v is 1 or 2).Distinct().ToHashSet();
        var common = peerSupportedVersions
            .Where(v => knownLocal.Contains(v))
            .OrderByDescending(v => v)
            .ToArray();

        if (common.Length == 0)
        {
            return new HydroLinkNegotiationResult(
                State: HydroLinkNegotiationState.DiagnosticOnly,
                NegotiatedVersion: HydroLinkProtocolVersion.Unknown,
                AllowsMotionTargets: false,
                AllowsActuation: false,
                DiagnosticReason: "NEGOTIATION_NO_COMMON_VERSION");
        }

        var selected = (HydroLinkProtocolVersion)common[0];
        if (selected == HydroLinkProtocolVersion.Hr1Legacy)
        {
            if (requiresMotionTargets)
            {
                return new HydroLinkNegotiationResult(
                    State: HydroLinkNegotiationState.DiagnosticOnly,
                    NegotiatedVersion: HydroLinkProtocolVersion.Hr1Legacy,
                    AllowsMotionTargets: false,
                    AllowsActuation: false,
                    DiagnosticReason: "HR1_DOES_NOT_SUPPORT_MOTION_TARGETS");
            }

            return new HydroLinkNegotiationResult(
                State: HydroLinkNegotiationState.Negotiated,
                NegotiatedVersion: HydroLinkProtocolVersion.Hr1Legacy,
                AllowsMotionTargets: false,
                AllowsActuation: false,
                DiagnosticReason: "HR1_DIAGNOSTIC_AND_TELEMETRY_ONLY");
        }

        // HR/2 supports motion target transport, but physical actuation authority remains gated by local HydRust policy.
        return new HydroLinkNegotiationResult(
            State: HydroLinkNegotiationState.Negotiated,
            NegotiatedVersion: HydroLinkProtocolVersion.Hr2HydroLink,
            AllowsMotionTargets: true,
            AllowsActuation: false,
            DiagnosticReason: "HR2_NEGOTIATED_LOCAL_VETO_REQUIRED");
    }

    /// <summary>
    /// Classifies an incoming HR/1 byte buffer with explicit fragmentation/truncation/version/kind/CRC diagnostics.
    /// Guarantees message fragmentation is never undefined.
    /// </summary>
    public static HydroLinkHr1Inspection InspectHr1Frame(ReadOnlySpan<byte> input)
    {
        if (input.Length == 0)
            return new(HydroLinkFrameStatus.TruncatedOrFragmented, 0, 0, 0, 0, 0, "Empty buffer (fragmented/truncated).");

        if (input.Length >= 1 && input[0] != (byte)'H')
            return new(HydroLinkFrameStatus.InvalidMagic, 0, 0, 0, 0, input.Length, "Invalid HR magic byte 0.");
        if (input.Length >= 2 && input[1] != (byte)'R')
            return new(HydroLinkFrameStatus.InvalidMagic, 0, 0, 0, 0, input.Length, "Invalid HR magic byte 1.");

        if (input.Length < Hr1HeaderLength)
            return new(HydroLinkFrameStatus.TruncatedOrFragmented, input.Length > 2 ? input[2] : (byte)0, input.Length > 3 ? input[3] : (byte)0, 0, 0, input.Length, "Header truncated/fragmented.");

        var version = input[2];
        var kind = input[3];
        var seq = BinaryPrimitives.ReadUInt32LittleEndian(input[4..8]);
        int declaredLen = BinaryPrimitives.ReadUInt16LittleEndian(input[8..10]);

        if (version != (byte)HydroLinkProtocolVersion.Hr1Legacy)
            return new(HydroLinkFrameStatus.UnsupportedVersion, version, kind, seq, declaredLen, input.Length, $"Unsupported HR/1 version {version}.");

        if (kind is not (1 or 2 or 3))
            return new(HydroLinkFrameStatus.UnknownKind, version, kind, seq, declaredLen, input.Length, $"Unknown HR/1 kind {kind}; overloading legacy IDs is forbidden.");

        if (declaredLen > Hr1MaxPayloadBytes || (kind == 1 && declaredLen != 0))
            return new(HydroLinkFrameStatus.InvalidPayload, version, kind, seq, declaredLen, input.Length, $"Invalid HR/1 payload length {declaredLen} for kind {kind}.");

        int expectedTotal = Hr1HeaderLength + declaredLen + 2;
        if (input.Length < expectedTotal)
            return new(HydroLinkFrameStatus.TruncatedOrFragmented, version, kind, seq, declaredLen, input.Length, $"Frame fragmented/truncated: received {input.Length} of {expectedTotal} bytes.");

        if (input.Length > expectedTotal)
            return new(HydroLinkFrameStatus.TrailingBytes, version, kind, seq, declaredLen, input.Length, $"Frame has trailing bytes: received {input.Length}, expected {expectedTotal}.");

        int crcOffset = Hr1HeaderLength + declaredLen;
        ushort expectedCrc = Crc16CcittFalse(input[..crcOffset]);
        ushort actualCrc = BinaryPrimitives.ReadUInt16LittleEndian(input[crcOffset..]);
        if (expectedCrc != actualCrc)
            return new(HydroLinkFrameStatus.BadCrc, version, kind, seq, declaredLen, input.Length, $"CRC mismatch: expected 0x{expectedCrc:X4}, got 0x{actualCrc:X4}.");

        return new(HydroLinkFrameStatus.Complete, version, kind, seq, declaredLen, input.Length, "Valid HR/1 frame.");
    }

    public static ushort Crc16CcittFalse(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xffff;
        foreach (byte b in bytes)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++)
                crc = unchecked((ushort)((crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021 : 0)));
        }
        return crc;
    }
}

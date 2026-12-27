using Hydronom.Contracts;
using Hydronom.Core.Communication.HydRust;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

/// <summary>
/// HYD-L01 cross-language HR/1 compatibility, fragmentation classification, and version negotiation tests.
/// Mirrors <c>hydrust/crates/hydrust-core/tests/contracts.rs</c> identically.
/// </summary>
public sealed class HydroLinkCompatibilityTests
{
    [Fact]
    public void LegacyHr1Vectors_PassUnchangedInCSharpAndMatchRustReference()
    {
        var sharedHeartbeat = Convert.FromHexString(HydroLinkCompatibility.SharedHr1HeartbeatVectorHex);
        var inspection = HydroLinkCompatibility.InspectHr1Frame(sharedHeartbeat);

        Assert.Equal(HydroLinkFrameStatus.Complete, inspection.Status);
        Assert.Equal((byte)1, inspection.Version);
        Assert.Equal((byte)1, inspection.Kind);
        Assert.Equal(0x12345678u, inspection.Sequence);
        Assert.Equal(0, inspection.DeclaredPayloadLength);

        // Verify exact byte compatibility with HydRustWire codec for all 3 frozen HR/1 kinds.
        var buffer = new byte[HydRustWire.MaxFrame];
        var statusLen = HydRustWire.Encode(HydRustMessageKind.Status, 99u, "abc"u8, buffer);
        Assert.Equal(HydroLinkFrameStatus.Complete, HydroLinkCompatibility.InspectHr1Frame(buffer.AsSpan(0, statusLen)).Status);

        var maxPayload = Enumerable.Repeat((byte)42, HydRustWire.MaxPayload).ToArray();
        var sensorLen = HydRustWire.Encode(HydRustMessageKind.SensorSample, uint.MaxValue, maxPayload, buffer);
        Assert.Equal(HydroLinkCompatibility.Hr1MaxFrameBytes, sensorLen);
        Assert.Equal(HydroLinkFrameStatus.Complete, HydroLinkCompatibility.InspectHr1Frame(buffer.AsSpan(0, sensorLen)).Status);
    }

    [Fact]
    public void VersionNegotiation_FailsClosedToDiagnosticOnly_WhenIncompatibleOrMotionRequiredOnHr1()
    {
        var incompatible = HydroLinkCompatibility.Negotiate(new byte[] { 1, 2 }, new byte[] { 99 }, requiresMotionTargets: true);
        Assert.Equal(HydroLinkNegotiationState.DiagnosticOnly, incompatible.State);
        Assert.Equal(HydroLinkProtocolVersion.Unknown, incompatible.NegotiatedVersion);
        Assert.False(incompatible.AllowsMotionTargets);
        Assert.False(incompatible.AllowsActuation);
        Assert.Equal("NEGOTIATION_NO_COMMON_VERSION", incompatible.DiagnosticReason);

        var emptyPeer = HydroLinkCompatibility.Negotiate(new byte[] { 1, 2 }, Array.Empty<byte>(), requiresMotionTargets: false);
        Assert.Equal(HydroLinkNegotiationState.DiagnosticOnly, emptyPeer.State);
        Assert.Equal("NEGOTIATION_EMPTY_VERSION_SET", emptyPeer.DiagnosticReason);

        // HR/1 peer asked for motion targets -> DiagnosticOnly (legacy HR/1 never carries motion commands).
        var hr1Motion = HydroLinkCompatibility.Negotiate(new byte[] { 1, 2 }, new byte[] { 1 }, requiresMotionTargets: true);
        Assert.Equal(HydroLinkNegotiationState.DiagnosticOnly, hr1Motion.State);
        Assert.Equal(HydroLinkProtocolVersion.Hr1Legacy, hr1Motion.NegotiatedVersion);
        Assert.False(hr1Motion.AllowsMotionTargets);
        Assert.False(hr1Motion.AllowsActuation);

        // HR/1 peer for diagnostic/telemetry only -> Negotiated (still zero motion/actuation).
        var hr1Diag = HydroLinkCompatibility.Negotiate(new byte[] { 1, 2 }, new byte[] { 1 }, requiresMotionTargets: false);
        Assert.Equal(HydroLinkNegotiationState.Negotiated, hr1Diag.State);
        Assert.Equal(HydroLinkProtocolVersion.Hr1Legacy, hr1Diag.NegotiatedVersion);
        Assert.False(hr1Diag.AllowsMotionTargets);

        // HR/2 peer -> Negotiated for motion targets (physical actuation still requires local HydRust veto).
        var hr2 = HydroLinkCompatibility.Negotiate(new byte[] { 1, 2 }, new byte[] { 1, 2 }, requiresMotionTargets: true);
        Assert.Equal(HydroLinkNegotiationState.Negotiated, hr2.State);
        Assert.Equal(HydroLinkProtocolVersion.Hr2HydroLink, hr2.NegotiatedVersion);
        Assert.True(hr2.AllowsMotionTargets);
        Assert.False(hr2.AllowsActuation);
    }

    [Fact]
    public void FragmentationTruncationOverloadedKindsAndCorruption_AreExplicitlyClassified()
    {
        var expected = Convert.FromHexString(HydroLinkCompatibility.SharedHr1HeartbeatVectorHex);

        // Every truncated/fragmented prefix 0..len-1 is explicitly classified as TruncatedOrFragmented.
        for (var len = 0; len < expected.Length; len++)
        {
            var status = HydroLinkCompatibility.InspectHr1Frame(expected.AsSpan(0, len)).Status;
            Assert.Equal(HydroLinkFrameStatus.TruncatedOrFragmented, status);
        }

        // Trailing byte explicitly classified as TrailingBytes.
        var trailing = expected.Concat(new byte[] { 0x00 }).ToArray();
        Assert.Equal(HydroLinkFrameStatus.TrailingBytes, HydroLinkCompatibility.InspectHr1Frame(trailing).Status);

        // Overloading legacy HR/1 with a new kind ID (e.g. 4) is explicitly rejected as UnknownKind.
        var overloadedKind = (byte[])expected.Clone();
        overloadedKind[3] = 4;
        Assert.Equal(HydroLinkFrameStatus.UnknownKind, HydroLinkCompatibility.InspectHr1Frame(overloadedKind).Status);

        // Version 2 sent to HR/1 inspector -> UnsupportedVersion.
        var wrongVersion = (byte[])expected.Clone();
        wrongVersion[2] = 2;
        Assert.Equal(HydroLinkFrameStatus.UnsupportedVersion, HydroLinkCompatibility.InspectHr1Frame(wrongVersion).Status);

        // Heartbeat with non-zero payload length -> InvalidPayload.
        var nonEmptyHeartbeat = (byte[])expected.Clone();
        nonEmptyHeartbeat[8] = 1;
        Assert.Equal(HydroLinkFrameStatus.InvalidPayload, HydroLinkCompatibility.InspectHr1Frame(nonEmptyHeartbeat).Status);

        // Corrupted CRC -> BadCrc.
        var badCrc = (byte[])expected.Clone();
        badCrc[^1] ^= 0x01;
        Assert.Equal(HydroLinkFrameStatus.BadCrc, HydroLinkCompatibility.InspectHr1Frame(badCrc).Status);
    }
}

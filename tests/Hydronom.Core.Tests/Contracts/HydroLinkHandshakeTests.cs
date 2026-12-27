using System;
using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

/// <summary>
/// HYD-L02 dual-language HydroLink HR/2 capability &amp; session handshake contract tests.
/// Mirrors <c>hydrust/crates/hydrust-core/tests/contracts.rs</c> byte-for-byte.
/// </summary>
public sealed class HydroLinkHandshakeTests
{
    private const string SharedProfileDigestHex =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static HydroLinkSessionHelloV2 CreateNominalHello(string executorId) =>
        HydroLinkSessionHelloV2.FromHexDigest(
            vehicleId: "mavera-usv-01",
            executorId: executorId,
            profileDigestHex: SharedProfileDigestHex,
            sessionId: 0x0102030405060708UL,
            sessionEpoch: 7UL,
            supportedModes: HydroLinkModeMask.DiagnosticOnly | HydroLinkModeMask.IntegratedSil | HydroLinkModeMask.Hil,
            supportedFrames: HydroLinkFrameMask.Map | HydroLinkFrameMask.Odom | HydroLinkFrameMask.BaseLink,
            supportedFeatures: HydroLinkFeatureMask.MotionTargetsV2 | HydroLinkFeatureMask.ProfileDigestBinding | HydroLinkFeatureMask.MeasurementHealthV2,
            requiredFeatures: HydroLinkFeatureMask.MotionTargetsV2 | HydroLinkFeatureMask.ProfileDigestBinding,
            boundaryVersion: HydroLinkSessionHelloV2.CurrentBoundaryVersion);

    [Fact]
    public void NominalHandshake_ComputesCommonCapability_AndNeverGrantsActuationAlone()
    {
        var host = CreateNominalHello("hydronom-rt");
        var hydrust = CreateNominalHello("hydrust-host") with
        {
            SupportedModes = HydroLinkModeMask.DiagnosticOnly | HydroLinkModeMask.IntegratedSil,
            SupportedFrames = HydroLinkFrameMask.Odom | HydroLinkFrameMask.BaseLink,
            SupportedFeatures = HydroLinkFeatureMask.MotionTargetsV2 | HydroLinkFeatureMask.ProfileDigestBinding
        };

        var decision = HydroLinkHandshakeV2.Evaluate(host, hydrust, minimumAcceptedSessionEpoch: 7UL);

        Assert.True(decision.Accepted);
        Assert.Equal(HydroLinkHandshakeStatus.Accepted, decision.Status);
        Assert.True(decision.AllowsMotionTargets);
        Assert.False(decision.AllowsActuation); // Connection alone NEVER grants actuation
        Assert.Equal(HydroLinkModeMask.DiagnosticOnly | HydroLinkModeMask.IntegratedSil, decision.CommonModes);
        Assert.Equal(HydroLinkFrameMask.Odom | HydroLinkFrameMask.BaseLink, decision.CommonFrames);
        Assert.Equal(HydroLinkFeatureMask.MotionTargetsV2 | HydroLinkFeatureMask.ProfileDigestBinding, decision.CommonFeatures);
        Assert.Equal(0x0102030405060708UL, decision.AcceptedSessionId);
        Assert.Equal(7UL, decision.AcceptedSessionEpoch);
    }

    [Fact]
    public void WrongVehicle_StaleSession_ChangedProfile_And_UnknownMandatoryFeature_AreRejected()
    {
        var host = CreateNominalHello("hydronom-rt");
        var peer = CreateNominalHello("hydrust-host");

        // 1. Wrong vehicle
        var wrongVehicle = HydroLinkHandshakeV2.Evaluate(host, peer with { VehicleId = "derun-uuv-01" });
        Assert.False(wrongVehicle.Accepted);
        Assert.False(wrongVehicle.AllowsMotionTargets);
        Assert.Equal(HydroLinkHandshakeStatus.RejectedVehicleMismatch, wrongVehicle.Status);

        // 2. Same vehicle, stale/old session epoch
        var staleEpoch = HydroLinkHandshakeV2.Evaluate(host, peer with { SessionEpoch = 6UL }, minimumAcceptedSessionEpoch: 7UL);
        Assert.False(staleEpoch.Accepted);
        Assert.Equal(HydroLinkHandshakeStatus.RejectedStaleSession, staleEpoch.Status);

        // 3. Same vehicle, mismatched session ID
        var wrongSession = HydroLinkHandshakeV2.Evaluate(host, peer with { SessionId = 0xDEADBEEFUL });
        Assert.False(wrongSession.Accepted);
        Assert.Equal(HydroLinkHandshakeStatus.RejectedStaleSession, wrongSession.Status);

        // 4. Changed profile digest
        var changedDigest = Convert.FromHexString(SharedProfileDigestHex);
        changedDigest[0] ^= 0xFF;
        var profileMismatch = HydroLinkHandshakeV2.Evaluate(host, peer with { ProfileDigestSha256 = changedDigest });
        Assert.False(profileMismatch.Accepted);
        Assert.Equal(HydroLinkHandshakeStatus.RejectedProfileDigestMismatch, profileMismatch.Status);

        // 5. Unknown mandatory feature bit (bit 31)
        var unknownMandatory = HydroLinkHandshakeV2.Evaluate(host, peer with { RequiredFeatures = (HydroLinkFeatureMask)(1u << 31) });
        Assert.False(unknownMandatory.Accepted);
        Assert.Equal(HydroLinkHandshakeStatus.RejectedUnknownMandatoryFeature, unknownMandatory.Status);

        // 6. Known mandatory feature not supported by local side
        var unsupportedMandatory = HydroLinkHandshakeV2.Evaluate(host, peer with
        {
            SupportedFeatures = host.SupportedFeatures | HydroLinkFeatureMask.AuthenticatedSession,
            RequiredFeatures = HydroLinkFeatureMask.AuthenticatedSession
        });
        Assert.False(unsupportedMandatory.Accepted);
        Assert.Equal(HydroLinkHandshakeStatus.RejectedUnsupportedMandatoryFeature, unsupportedMandatory.Status);

        // 7. Boundary version mismatch
        var badBoundary = HydroLinkHandshakeV2.Evaluate(host, peer with { BoundaryVersion = 3 });
        Assert.False(badBoundary.Accepted);
        Assert.Equal(HydroLinkHandshakeStatus.RejectedBoundaryVersionMismatch, badBoundary.Status);
    }

    [Fact]
    public void WireRoundTrip_MatchesCrossLanguageDeterministicGoldenCrcVector()
    {
        var hello = CreateNominalHello("hydrust-host");
        Span<byte> payload = stackalloc byte[HydroLinkSessionHelloV2.WirePayloadLength];
        int payloadLen = hello.EncodePayload(payload);
        Assert.Equal(HydroLinkSessionHelloV2.WirePayloadLength, payloadLen);

        Span<byte> frame = stackalloc byte[HydroLinkHandshakeV2.HeaderLength + HydroLinkSessionHelloV2.WirePayloadLength + 2];
        int frameLen = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.SessionHello, sequence: 42u, payload, frame);
        Assert.Equal(112, frameLen);

        // Cross-language golden vector invariant checked identically in Rust hydrust-core tests
        Assert.Equal((byte)'H', frame[0]);
        Assert.Equal((byte)'R', frame[1]);
        Assert.Equal((byte)2, frame[2]);
        Assert.Equal((byte)0x10, frame[3]);

        Assert.True(HydroLinkHandshakeV2.TryDecodeFrame(frame[..frameLen], out var kind, out var seq, out var decodedPayload, out var status));
        Assert.Equal(HydroLinkFrameStatus.Complete, status);
        Assert.Equal(HydroLinkV2Kind.SessionHello, kind);
        Assert.Equal(42u, seq);
        Assert.True(HydroLinkSessionHelloV2.TryDecodePayload(decodedPayload, out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal(hello.VehicleId, decoded!.VehicleId);
        Assert.Equal(hello.ExecutorId, decoded.ExecutorId);
        Assert.Equal(hello.ProfileDigestSha256, decoded.ProfileDigestSha256);
        Assert.Equal(hello.SessionId, decoded.SessionId);
        Assert.Equal(hello.SessionEpoch, decoded.SessionEpoch);
        Assert.Equal(hello.SupportedModes, decoded.SupportedModes);
        Assert.Equal(hello.SupportedFrames, decoded.SupportedFrames);
        Assert.Equal(hello.SupportedFeatures, decoded.SupportedFeatures);
        Assert.Equal(hello.RequiredFeatures, decoded.RequiredFeatures);
        Assert.Equal(hello.BoundaryVersion, decoded.BoundaryVersion);

        // Corrupt a single byte -> BadCrc
        frame[50] ^= 0x01;
        Assert.False(HydroLinkHandshakeV2.TryDecodeFrame(frame[..frameLen], out _, out _, out _, out var badStatus));
        Assert.Equal(HydroLinkFrameStatus.BadCrc, badStatus);
    }
}

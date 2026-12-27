using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Core.Communication.HydRust;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

/// <summary>
/// HYD-L08: Cross-language &amp; version compatibility golden vector suite (C# side).
/// Loads the exact same static fixture <c>tests/fixtures/hydrolink-golden-vectors-v2.json</c>
/// verified by Rust <c>hydrust-core/tests/golden_compat.rs</c>. Expected bytes are NEVER
/// produced by the code under test.
/// </summary>
public sealed class HydroLinkGoldenCompatTests
{
    private static JsonDocument LoadFixture()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            string candidate = Path.Combine(dir, "tests", "fixtures", "hydrolink-golden-vectors-v2.json");
            if (File.Exists(candidate))
                return JsonDocument.Parse(File.ReadAllText(candidate, Encoding.UTF8));

            dir = Directory.GetParent(dir)?.FullName
                ?? throw new FileNotFoundException("Reached filesystem root without finding golden fixture.");
        }
        throw new FileNotFoundException("Could not locate tests/fixtures/hydrolink-golden-vectors-v2.json");
    }

    [Fact]
    public void CSharpMatchesAllValidGoldenVectorsBidirectionally()
    {
        using var doc = LoadFixture();
        var valid = doc.RootElement.GetProperty("validVectors");

        byte[] buf = new byte[HydroLinkHandshakeV2.MaxFrameBytes];
        byte[] payloadBuf = new byte[HydroLinkHandshakeV2.MaxPayloadBytes];

        // 1. HR/1 Heartbeat seq=42
        byte[] expectedHb = Convert.FromHexString(valid.GetProperty("hr1_heartbeat_seq42").GetString()!);
        int hbLen = HydRustWire.Encode(HydRustMessageKind.Heartbeat, 42u, ReadOnlySpan<byte>.Empty, buf);
        Assert.Equal(expectedHb, buf.AsSpan(0, hbLen).ToArray());
        var hbInspect = HydroLinkCompatibility.InspectHr1Frame(expectedHb);
        Assert.Equal(HydroLinkFrameStatus.Complete, hbInspect.Status);
        Assert.Equal(42u, hbInspect.Sequence);

        // 2. HR/1 Status seq=7 "OKAY"
        byte[] expectedStatus = Convert.FromHexString(valid.GetProperty("hr1_status_seq7_okay").GetString()!);
        int stLen = HydRustWire.Encode(HydRustMessageKind.Status, 7u, "OKAY"u8, buf);
        Assert.Equal(expectedStatus, buf.AsSpan(0, stLen).ToArray());
        var stInspect = HydroLinkCompatibility.InspectHr1Frame(expectedStatus);
        Assert.Equal(HydroLinkFrameStatus.Complete, stInspect.Status);
        Assert.Equal(7u, stInspect.Sequence);
        Assert.Equal(4, stInspect.DeclaredPayloadLength);

        // 3. HR/2 SessionHello
        byte[] expectedHello = Convert.FromHexString(valid.GetProperty("hr2_session_hello_nominal").GetString()!);
        byte[] digest = new byte[32];
        for (int i = 0; i < 32; i++) digest[i] = (byte)(0x11 + i);

        var hello = new HydroLinkSessionHelloV2(
            VehicleId: "mavera-usv",
            ExecutorId: "hydrust-sim-01",
            ProfileDigestSha256: digest,
            SessionId: 7001,
            SessionEpoch: 3,
            SupportedModes: HydroLinkModeMask.ReferenceSil | HydroLinkModeMask.IntegratedSil,
            SupportedFrames: HydroLinkFrameMask.Map | HydroLinkFrameMask.Odom | HydroLinkFrameMask.BaseLink | HydroLinkFrameMask.SensorLink,
            SupportedFeatures: HydroLinkFeatureMask.KnownMask,
            RequiredFeatures: HydroLinkFeatureMask.MotionTargetsV2 | HydroLinkFeatureMask.ProfileDigestBinding,
            BoundaryVersion: 2,
            Flags: 0);

        int pLen = hello.EncodePayload(payloadBuf);
        int fLen = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.SessionHello, 10u, payloadBuf.AsSpan(0, pLen), buf);
        Assert.Equal(expectedHello, buf.AsSpan(0, fLen).ToArray());

        Assert.True(HydroLinkHandshakeV2.TryDecodeFrame(expectedHello, out var decKind, out var decSeq, out var decPayload, out var status));
        Assert.Equal(HydroLinkFrameStatus.Complete, status);
        Assert.Equal(HydroLinkV2Kind.SessionHello, decKind);
        Assert.Equal(10u, decSeq);
        Assert.True(HydroLinkSessionHelloV2.TryDecodePayload(decPayload, out var decHello));
        Assert.Equal("mavera-usv", decHello!.VehicleId);
        Assert.Equal("hydrust-sim-01", decHello.ExecutorId);
        Assert.Equal(7001UL, decHello.SessionId);
        Assert.Equal(3UL, decHello.SessionEpoch);
        Assert.Equal(digest, decHello.ProfileDigestSha256);

        // 4. HR/2 MeasurementSample
        byte[] expectedMeas = Convert.FromHexString(valid.GetProperty("hr2_measurement_nominal").GetString()!);
        var sample = new HydroLinkMeasurementV2(
            SensorId: "imu-main",
            MeasurementId: 101,
            Kind: HydroLinkMeasurementKind.Imu,
            Unit: HydroLinkMeasurementUnit.MetersPerSecondSquared,
            SourceDomain: (DataSourceDomainV1)2,
            MountRevision: 4,
            LocalCaptureCounterUs: 123_456,
            ConvertedUtcTicks: 638_900_000_000_000_000,
            Value0: 1.5, Value1: -2.25, Value2: 9.81,
            Uncertainty0: 0.01, Uncertainty1: 0.02, Uncertainty2: 0.03,
            Quality0To100: 95);

        pLen = sample.EncodePayload(payloadBuf);
        fLen = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.Measurement, 11u, payloadBuf.AsSpan(0, pLen), buf);
        Assert.Equal(expectedMeas, buf.AsSpan(0, fLen).ToArray());
        Assert.True(HydroLinkHandshakeV2.TryDecodeFrame(expectedMeas, out decKind, out decSeq, out decPayload, out status));
        Assert.Equal(HydroLinkFrameStatus.Complete, status);
        Assert.Equal(HydroLinkV2Kind.Measurement, decKind);
        Assert.True(HydroLinkMeasurementV2.TryDecodePayload(decPayload, out var decMeas));
        Assert.Equal(sample, decMeas);

        // 5. HR/2 MotionTarget
        byte[] expectedMt = Convert.FromHexString(valid.GetProperty("hr2_motion_target_nominal").GetString()!);
        var mt = new HydroLinkMotionTargetV2(
            CommandId: 501,
            ReplacesCommandId: 500,
            SessionId: 7001,
            SessionEpoch: 3,
            Semantic: MotionTargetSemantic.BodyVelocity,
            ReferenceFrame: HydroLinkFrameMask.BaseLink,
            AxesMask: MotionAxisMask.Surge | MotionAxisMask.Yaw,
            LeaseMs: 1500,
            Surge: 1.25, Sway: 0.0, Heave: 0.0, Roll: 0.0, Pitch: 0.0, Yaw: -0.5);

        pLen = mt.EncodePayload(payloadBuf);
        fLen = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.MotionTarget, 12u, payloadBuf.AsSpan(0, pLen), buf);
        Assert.Equal(expectedMt, buf.AsSpan(0, fLen).ToArray());
        Assert.True(HydroLinkHandshakeV2.TryDecodeFrame(expectedMt, out decKind, out decSeq, out decPayload, out status));
        Assert.Equal(HydroLinkFrameStatus.Complete, status);
        Assert.Equal(HydroLinkV2Kind.MotionTarget, decKind);
        Assert.True(HydroLinkMotionTargetV2.TryDecodePayload(decPayload, out var decMt));
        Assert.Equal(mt, decMt);

        // 6. HR/2 AuthenticatedEnvelope (HMAC-SHA256)
        byte[] expectedAuth = Convert.FromHexString(valid.GetProperty("hr2_authenticated_envelope_nominal").GetString()!);
        byte[] key = Encoding.ASCII.GetBytes("HYDRONOM_GOLDEN_VECTOR_KEY_00001");
        byte[] sealedPayload = HydroLinkAuthenticatedSessionV2.SealEnvelope(
            7001, 7, key, "hydronom-rt-01", authSequence: 9, expiresAtMs: 25_000,
            HydroLinkV2Kind.MotionTarget, HydroLinkPeerScope.SendMotionTargets,
            "cmd-payload"u8);
        fLen = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.AuthenticatedEnvelope, 13u, sealedPayload, buf);
        Assert.Equal(expectedAuth, buf.AsSpan(0, fLen).ToArray());

        Assert.True(HydroLinkHandshakeV2.TryDecodeFrame(expectedAuth, out decKind, out decSeq, out decPayload, out status));
        Assert.Equal(HydroLinkFrameStatus.Complete, status);
        using var sess = new HydroLinkAuthenticatedSessionV2(
            7001, "hydronom-rt-01",
            HydroLinkPeerScope.ObserveTelemetry | HydroLinkPeerScope.SendMotionTargets,
            50_000, 7, key);
        var ver = sess.VerifyFrame(decKind, decPayload, nowMs: 1_000);
        Assert.True(ver.Accepted);
        Assert.Equal(9UL, ver.Envelope!.AuthSequence);
        Assert.Equal(HydroLinkV2Kind.MotionTarget, ver.Envelope.InnerKind);
        Assert.Equal("cmd-payload", Encoding.ASCII.GetString(ver.Envelope.InnerPayload));
    }

    [Fact]
    public void CSharpMapsInvalidCorpusAndLegacyClientMatrixIdenticallyToRust()
    {
        using var doc = LoadFixture();

        foreach (var entry in doc.RootElement.GetProperty("invalidHr1Corpus").EnumerateObject())
        {
            byte[] bytes = Convert.FromHexString(entry.Value.GetProperty("hex").GetString()!);
            var expected = Enum.Parse<HydroLinkFrameStatus>(entry.Value.GetProperty("expectedError").GetString()!);
            var actual = HydroLinkCompatibility.InspectHr1Frame(bytes).Status;
            Assert.True(actual == expected, $"HR/1 corpus '{entry.Name}': expected {expected}, got {actual}");
        }

        foreach (var entry in doc.RootElement.GetProperty("invalidHr2Corpus").EnumerateObject())
        {
            byte[] bytes = Convert.FromHexString(entry.Value.GetProperty("hex").GetString()!);
            var expected = Enum.Parse<HydroLinkFrameStatus>(entry.Value.GetProperty("expectedError").GetString()!);
            Assert.False(HydroLinkHandshakeV2.TryDecodeFrame(bytes, out _, out _, out _, out var actual));
            Assert.True(actual == expected, $"HR/2 corpus '{entry.Name}': expected {expected}, got {actual}");
        }

        // Legacy client compatibility matrix
        var r1 = HydroLinkCompatibility.Negotiate(new byte[] { 1 }, new byte[] { 1 }, requiresMotionTargets: false);
        Assert.Equal(HydroLinkNegotiationState.Negotiated, r1.State);
        Assert.Equal(HydroLinkProtocolVersion.Hr1Legacy, r1.NegotiatedVersion);
        Assert.False(r1.AllowsMotionTargets);
        Assert.False(r1.AllowsActuation);

        var r2 = HydroLinkCompatibility.Negotiate(new byte[] { 1, 2 }, new byte[] { 1 }, requiresMotionTargets: true);
        Assert.Equal(HydroLinkNegotiationState.DiagnosticOnly, r2.State);
        Assert.Equal(HydroLinkProtocolVersion.Hr1Legacy, r2.NegotiatedVersion);
        Assert.False(r2.AllowsMotionTargets);

        var r3 = HydroLinkCompatibility.Negotiate(new byte[] { 1, 2 }, new byte[] { 1, 2 }, requiresMotionTargets: true);
        Assert.Equal(HydroLinkNegotiationState.Negotiated, r3.State);
        Assert.Equal(HydroLinkProtocolVersion.Hr2HydroLink, r3.NegotiatedVersion);
        Assert.True(r3.AllowsMotionTargets);
        Assert.False(r3.AllowsActuation);

        var r4 = HydroLinkCompatibility.Negotiate(new byte[] { 2 }, new byte[] { 1 }, requiresMotionTargets: false);
        Assert.Equal(HydroLinkNegotiationState.DiagnosticOnly, r4.State);
        Assert.Equal(HydroLinkProtocolVersion.Unknown, r4.NegotiatedVersion);
    }
}

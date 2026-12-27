using System;
using System.Collections.Generic;
using System.Text;
using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

public sealed class HydroLinkAuthenticatedSessionTests
{
    private static readonly byte[] Key1 = Encoding.ASCII.GetBytes("SUPER_SECRET_KEY_MATERIAL_K1_001");
    private static readonly byte[] Key2 = Encoding.ASCII.GetBytes("SUPER_SECRET_KEY_MATERIAL_K2_002");

    [Fact]
    public void PlaintextDowngrade_Replay_WrongPeer_Expiry_Revocation_AllRejected_AndSecretsNeverLogged()
    {
        using var session = new HydroLinkAuthenticatedSessionV2(
            sessionId: 9001,
            expectedPeerId: "hydronom-rt-01",
            allowedScope: HydroLinkPeerScope.ObserveTelemetry | HydroLinkPeerScope.SendMotionTargets,
            sessionExpiresAtMs: 50_000,
            initialKeyId: 1,
            initialKey: Key1);

        // Zero secret material in logs/ToString/diagnostics
        using var keyMat = new HydroLinkKeyMaterial(1, Key1);
        string diag = session.FormatDiagnosticSummary() + " " + session.ToString() + " " + keyMat.ToString();
        Assert.DoesNotContain("SUPER_SECRET_KEY_MATERIAL", diag, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToHexString(Key1), diag, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Convert.ToBase64String(Key1), diag, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", diag, StringComparison.Ordinal);

        // 1. Plaintext downgrade rejected
        var plainResult = session.VerifyFrame(HydroLinkV2Kind.MotionTarget, Encoding.ASCII.GetBytes("raw"), nowMs: 1_000);
        Assert.False(plainResult.Accepted);
        Assert.Equal(HydroLinkAuthRejectReason.PlaintextDowngrade, plainResult.RejectReason);

        // 2. Valid authenticated envelope inside HR/2 CRC-16 frame succeeds
        byte[] sealedPayload = HydroLinkAuthenticatedSessionV2.SealEnvelope(
            9001, 1, Key1, "hydronom-rt-01", authSequence: 1, expiresAtMs: 20_000,
            HydroLinkV2Kind.MotionTarget, HydroLinkPeerScope.SendMotionTargets,
            Encoding.ASCII.GetBytes("target-1"));

        // Wrap in outer HR/2 frame (CRC-16 stays transport error check)
        byte[] wireBuf = new byte[HydroLinkHandshakeV2.MaxFrameBytes];
        int wireLen = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.AuthenticatedEnvelope, 1u, sealedPayload, wireBuf);
        var framer = new HydroLinkBoundedStreamFramerV2();
        var decoded = new List<HydroLinkDecodedFrameV2>();
        framer.Feed(wireBuf.AsSpan(0, wireLen), decoded);
        Assert.Single(decoded);

        var ok = session.VerifyFrame(decoded[0], nowMs: 1_000);
        Assert.True(ok.Accepted);
        Assert.Equal(HydroLinkV2Kind.MotionTarget, ok.Envelope!.InnerKind);
        Assert.Equal("target-1", Encoding.ASCII.GetString(ok.Envelope.InnerPayload));

        // 3. Replay / old sequence rejected
        var replay = session.VerifyFrame(decoded[0], nowMs: 1_100);
        Assert.False(replay.Accepted);
        Assert.Equal(HydroLinkAuthRejectReason.ReplayOrOldSequence, replay.RejectReason);

        // 4. Tampered inner payload rejected by HMAC-SHA256
        byte[] tampered = (byte[])sealedPayload.Clone();
        tampered[48] ^= 0x01;
        var badMac = session.VerifyFrame(HydroLinkV2Kind.AuthenticatedEnvelope, tampered, nowMs: 1_200);
        Assert.False(badMac.Accepted);
        Assert.Equal(HydroLinkAuthRejectReason.BadMac, badMac.RejectReason);

        // 5. Wrong peer rejected
        byte[] wrongPeer = HydroLinkAuthenticatedSessionV2.SealEnvelope(
            9001, 1, Key1, "rogue-peer-99", authSequence: 2, expiresAtMs: 20_000,
            HydroLinkV2Kind.MotionTarget, HydroLinkPeerScope.SendMotionTargets,
            Encoding.ASCII.GetBytes("target-2"));
        var wpRes = session.VerifyFrame(HydroLinkV2Kind.AuthenticatedEnvelope, wrongPeer, nowMs: 1_300);
        Assert.False(wpRes.Accepted);
        Assert.Equal(HydroLinkAuthRejectReason.WrongPeer, wpRes.RejectReason);

        // 6. Insufficient scope rejected (peer requests ManageSession when not allowed)
        byte[] overScope = HydroLinkAuthenticatedSessionV2.SealEnvelope(
            9001, 1, Key1, "hydronom-rt-01", authSequence: 2, expiresAtMs: 20_000,
            HydroLinkV2Kind.SessionHello, HydroLinkPeerScope.ManageSession,
            Encoding.ASCII.GetBytes("hello"));
        var scopeRes = session.VerifyFrame(HydroLinkV2Kind.AuthenticatedEnvelope, overScope, nowMs: 1_350);
        Assert.False(scopeRes.Accepted);
        Assert.Equal(HydroLinkAuthRejectReason.InsufficientScope, scopeRes.RejectReason);

        // 7. Key rotation succeeds, then old key revocation rejects old key
        Assert.True(session.InstallRotatedKey(2, Key2));
        byte[] k2Env = HydroLinkAuthenticatedSessionV2.SealEnvelope(
            9001, 2, Key2, "hydronom-rt-01", authSequence: 2, expiresAtMs: 20_000,
            HydroLinkV2Kind.MotionTarget, HydroLinkPeerScope.SendMotionTargets,
            Encoding.ASCII.GetBytes("target-k2"));
        Assert.True(session.VerifyFrame(HydroLinkV2Kind.AuthenticatedEnvelope, k2Env, nowMs: 1_400).Accepted);

        session.RevokeKey(1);
        Assert.False(session.InstallRotatedKey(1, Key1)); // revoked key cannot be re-installed
        byte[] revokedKeyEnv = HydroLinkAuthenticatedSessionV2.SealEnvelope(
            9001, 1, Key1, "hydronom-rt-01", authSequence: 3, expiresAtMs: 20_000,
            HydroLinkV2Kind.MotionTarget, HydroLinkPeerScope.SendMotionTargets,
            Encoding.ASCII.GetBytes("old-key"));
        var rkRes = session.VerifyFrame(HydroLinkV2Kind.AuthenticatedEnvelope, revokedKeyEnv, nowMs: 1_500);
        Assert.False(rkRes.Accepted);
        Assert.Equal(HydroLinkAuthRejectReason.KeyRevoked, rkRes.RejectReason);

        // 8. Expired session rejected
        byte[] lateEnv = HydroLinkAuthenticatedSessionV2.SealEnvelope(
            9001, 2, Key2, "hydronom-rt-01", authSequence: 4, expiresAtMs: 60_000,
            HydroLinkV2Kind.MotionTarget, HydroLinkPeerScope.SendMotionTargets,
            Encoding.ASCII.GetBytes("late"));
        var expRes = session.VerifyFrame(HydroLinkV2Kind.AuthenticatedEnvelope, lateEnv, nowMs: 50_001);
        Assert.False(expRes.Accepted);
        Assert.Equal(HydroLinkAuthRejectReason.SessionExpired, expRes.RejectReason);

        // 9. Revoked session rejected even before expiry
        session.RevokeSession();
        var revRes = session.VerifyFrame(HydroLinkV2Kind.AuthenticatedEnvelope, lateEnv, nowMs: 2_000);
        Assert.False(revRes.Accepted);
        Assert.Equal(HydroLinkAuthRejectReason.SessionRevoked, revRes.RejectReason);
    }
}

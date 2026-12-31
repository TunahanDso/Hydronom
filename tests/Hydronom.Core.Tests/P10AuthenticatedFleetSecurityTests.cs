using System;
using System.Linq;
using System.Security.Cryptography;
using Hydronom.Core.Communication;
using Hydronom.Core.Fleet.Operation;
using Hydronom.Core.Fleet.Security;
using Xunit;

namespace Hydronom.Core.Tests;

public sealed class P10AuthenticatedFleetSecurityTests
{
    private static byte[] RandomKey(int seed)
    {
        var bytes = new byte[32];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static HydronomEnvelope SampleEnvelope(string id, string from, string to) =>
        new()
        {
            MessageId = id,
            SourceNodeId = from,
            TargetNodeId = to,
            MessageType = nameof(HazardNotice),
            Priority = MessagePriority.High,
            TimestampUtc = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero),
            Payload = new HazardNotice("haz-01", from, 10.0, 12.5, -3.2, 4.0, 0.5)
        };

    [Fact]
    public void FleetSecurity_SignVerify_RejectsReplayExpiredTamperedAndNeverGrantsCommandAuthority()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var registry = new FleetKeyRegistry();
        registry.ProvisionKey(new FleetKeyMaterial(
            "key-phys-v1", RandomKey(101), FleetCredentialDomain.PhysicalOperational,
            now.AddHours(-1), now.AddHours(24)));

        var service = new FleetMessageSecurityService(registry, "fleet-sess-01", FleetCredentialDomain.PhysicalOperational);
        var sender = new FleetDeviceCredentialIdentity("dev-mavera-01", "mavera", "fp-mavera-01", "key-phys-v1", FleetCredentialDomain.PhysicalOperational);

        var env = SampleEnvelope("msg-001", "mavera", "demirag");
        var signed = service.Sign(env, sender, sequence: 1, nowUtc: now, timeToLive: TimeSpan.FromSeconds(20));
        string wire = service.EncodeWire(signed);

        // 1. Valid wire frame verifies cleanly, preserves FleetWire payload, NEVER grants command authority
        var ok = service.VerifyWire(wire, now.AddSeconds(1));
        Assert.True(ok.Authenticated, ok.ReasonCode);
        Assert.NotNull(ok.DecodedEnvelope);
        Assert.Equal("mavera", ok.DecodedEnvelope!.SourceNodeId);
        Assert.False(ok.GrantsCommandAuthority);
        Assert.True(ok.RequiresLocalSafetyEvaluation);

        // 2. Exact replay rejected
        var replay = service.VerifyWire(wire, now.AddSeconds(2));
        Assert.False(replay.Authenticated);
        Assert.Contains("REPLAY", replay.ReasonCode, StringComparison.OrdinalIgnoreCase);
        Assert.False(replay.GrantsCommandAuthority);

        // 3. Stale/out-of-order sequence rejected
        var envSeq1Again = SampleEnvelope("msg-002", "mavera", "demirag");
        var signedSeq1 = service.Sign(envSeq1Again, sender, sequence: 1, nowUtc: now.AddSeconds(3));
        var seqRej = service.Verify(signedSeq1, now.AddSeconds(3));
        Assert.False(seqRej.Authenticated);
        Assert.Contains("SEQUENCE", seqRej.ReasonCode, StringComparison.OrdinalIgnoreCase);

        // 4. Payload tampering rejected
        var env2 = SampleEnvelope("msg-003", "mavera", "demirag");
        var signed2 = service.Sign(env2, sender, sequence: 2, nowUtc: now.AddSeconds(4));
        var tampered = signed2 with { PayloadJson = signed2.PayloadJson.Replace("12.5", "999.9") };
        var tamperRes = service.Verify(tampered, now.AddSeconds(4));
        Assert.False(tamperRes.Authenticated);
        Assert.Contains("SIGNATURE", tamperRes.ReasonCode, StringComparison.OrdinalIgnoreCase);

        // 5. Expired message rejected
        var env3 = SampleEnvelope("msg-004", "mavera", "demirag");
        var signed3 = service.Sign(env3, sender, sequence: 3, nowUtc: now.AddSeconds(5), timeToLive: TimeSpan.FromSeconds(5));
        var expiredRes = service.Verify(signed3, now.AddSeconds(30));
        Assert.False(expiredRes.Authenticated);
        Assert.Contains("EXPIRED", expiredRes.ReasonCode, StringComparison.OrdinalIgnoreCase);

        // 6. Audit trail contains both accepted and rejected decisions
        var audit = service.GetAuditTrail();
        Assert.True(audit.Count >= 5);
        Assert.Contains(audit, a => a.Allowed);
        Assert.Contains(audit, a => !a.Allowed);
    }

    [Fact]
    public void FleetSecurity_BlocksSimulationCredentialsInPhysicalMode_SupportsKeyRotationAndRevocation()
    {
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var registry = new FleetKeyRegistry();

        // Hardcoded placeholder keys MUST be rejected in PhysicalOperational mode
        Assert.Throws<InvalidOperationException>(() =>
            registry.ProvisionKey(new FleetKeyMaterial(
                "bad-placeholder",
                System.Text.Encoding.UTF8.GetBytes("hydronom-development-secret-key"),
                FleetCredentialDomain.PhysicalOperational,
                now.AddHours(-1),
                null)));

        // Provision simulation key and physical v1 + v2 keys
        registry.ProvisionKey(new FleetKeyMaterial("key-sim-01", RandomKey(201), FleetCredentialDomain.SimulationOnly, now.AddHours(-1), now.AddHours(12)));
        registry.ProvisionKey(new FleetKeyMaterial("key-phys-v1", RandomKey(202), FleetCredentialDomain.PhysicalOperational, now.AddHours(-1), now.AddHours(12)));
        registry.ProvisionKey(new FleetKeyMaterial("key-phys-v2", RandomKey(203), FleetCredentialDomain.PhysicalOperational, now.AddHours(-1), now.AddHours(24)));

        var simService = new FleetMessageSecurityService(registry, "sess-cross", FleetCredentialDomain.SimulationOnly);
        var physService = new FleetMessageSecurityService(registry, "sess-cross", FleetCredentialDomain.PhysicalOperational);

        var simSender = new FleetDeviceCredentialIdentity("sim-dev-1", "mavera", "fp-sim", "key-sim-01", FleetCredentialDomain.SimulationOnly);
        var physSenderV1 = new FleetDeviceCredentialIdentity("phys-dev-1", "mavera", "fp-phys", "key-phys-v1", FleetCredentialDomain.PhysicalOperational);
        var physSenderV2 = physSenderV1 with { KeyId = "key-phys-v2" };

        // Simulation credential CANNOT sign in PhysicalOperational mode
        Assert.Throws<InvalidOperationException>(() =>
            physService.Sign(SampleEnvelope("sim-try", "mavera", "derun"), simSender, 1, now));

        // Simulation-signed envelope MUST be rejected by PhysicalOperational verifier
        var simSigned = simService.Sign(SampleEnvelope("sim-wire-1", "mavera", "derun"), simSender, 1, now);
        var crossRes = physService.Verify(simSigned, now);
        Assert.False(crossRes.Authenticated);
        Assert.Contains("SIMULATION", crossRes.ReasonCode, StringComparison.OrdinalIgnoreCase);

        // Seamless key rotation: v1 works, then v2 works, then revoking v1 rejects v1 while v2 continues working
        var msgV1 = physService.Sign(SampleEnvelope("rot-1", "mavera", "derun"), physSenderV1, 1, now);
        Assert.True(physService.Verify(msgV1, now).Authenticated);

        var msgV2 = physService.Sign(SampleEnvelope("rot-2", "mavera", "derun"), physSenderV2, 2, now.AddSeconds(1));
        Assert.True(physService.Verify(msgV2, now.AddSeconds(1)).Authenticated);

        registry.RevokeKey("key-phys-v1", "Scheduled rotation");
        var msgOldKeyAfterRevoke = msgV1 with { MessageId = "rot-3", Sequence = 3 };
        Assert.False(physService.Verify(msgOldKeyAfterRevoke, now.AddSeconds(2)).Authenticated);

        // Device revocation immediately blocks even valid v2 key
        var msgBeforeDeviceRevoke = physService.Sign(SampleEnvelope("rot-4", "mavera", "derun"), physSenderV2, 4, now.AddSeconds(3));
        registry.RevokeDevice("phys-dev-1", "Compromised unit");
        var revokedRes = physService.Verify(msgBeforeDeviceRevoke, now.AddSeconds(3));
        Assert.False(revokedRes.Authenticated);
        Assert.Contains("REVOKED", revokedRes.ReasonCode, StringComparison.OrdinalIgnoreCase);
    }
}

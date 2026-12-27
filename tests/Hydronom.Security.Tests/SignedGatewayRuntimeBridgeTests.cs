using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Runtime.Networking;
using HydronomOps.Gateway.Infrastructure.CommandBridge;
using Xunit;

namespace Hydronom.Security.Tests;

/// <summary>
/// HYD-F07-03: Signed Gateway &lt;-&gt; Runtime command/ACK bridge tests.
/// Verifies:
///   1. Authorized, valid, in-lease simulation command produces authentic Runtime CommandAckV1
///      with ActuationAuthorityGranted = false (Gateway ACK is never physical motion proof).
///   2. Forged signature, wrong session, expired lease/command, bad schema, and replay are rejected
///      with ZERO runtime side effects.
///   3. Disconnecting the bridge triggers timely lease revocation on Runtime.
/// </summary>
public sealed class SignedGatewayRuntimeBridgeTests
{
    private static readonly byte[] BridgeKey = Encoding.ASCII.GetBytes("HYDRONOM_BRIDGE_TEST_KEY_32BYTES");
    private static readonly DateTimeOffset FixedNow = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);

    private static OperatorCommandV1 BuildCommand(string id, DateTimeOffset expiresUtc, DateTimeOffset? issuedUtc = null) => new()
    {
        SchemaVersion = OperatorCommandV1.Version,
        SchemaId = OperatorCommandV1.SchemaIdValue,
        CommandId = id,
        CorrelationId = $"corr-{id}",
        VehicleId = "mavera-usv",
        IssuerId = "operator-alpha",
        IssuerRole = "Operator",
        Kind = OperatorCommandKindV1.StartMission,
        MissionId = "survey_01",
        ClockDomain = ClockDomainV1.Simulation,
        IssuedUtc = issuedUtc ?? FixedNow.AddSeconds(-1),
        ExpiresUtc = expiresUtc
    };

    [Fact]
    public async Task SignedBridge_AcceptsValidCommand_RejectsTamperedOrReplayedWithZeroSideEffects_AndRevokesLeaseOnDisconnect()
    {
        var dispatched = new List<string>();
        var leaseRevokedSignal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var server = new SignedCommandBridgeServer(
            IPAddress.Loopback,
            port: 0,
            expectedSessionId: "sess-sil-01",
            hmacKey: BridgeKey,
            commandHandler: cmd =>
            {
                dispatched.Add(cmd.CommandId);
                return new RuntimeCommandDispatchOutcome(true, CommandAckStatusV1.Accepted, "RUNTIME_ACCEPTED_SIM_TASK");
            },
            utcNowProvider: () => FixedNow,
            onLeaseRevoked: reason => leaseRevokedSignal.TrySetResult(reason));
        server.Start();

        var client = new TcpRuntimeCommandBridgeClient(new RuntimeCommandBridgeOptions(
            Host: "127.0.0.1",
            Port: server.BoundPort,
            SessionId: "sess-sil-01",
            KeyId: "k1",
            HmacKey: BridgeKey,
            CommandLeaseDuration: TimeSpan.FromSeconds(10)));

        // 1. Valid signed command succeeds over real TCP and NEVER grants physical actuation authority
        var cmd1 = BuildCommand("cmd-001", FixedNow.AddSeconds(30));
        var ack1 = await client.ForwardCommandAsync(cmd1, FixedNow);
        Assert.True(ack1.Accepted);
        Assert.Equal(CommandAckStatusV1.Accepted, ack1.Status);
        Assert.Equal("RUNTIME_ACCEPTED_SIM_TASK", ack1.ReasonCode);
        Assert.False(ack1.ActuationAuthorityGranted);
        Assert.Single(dispatched);
        Assert.Equal("cmd-001", dispatched[0]);

        // Disconnection after one-shot TCP client closes triggers lease revocation on Runtime!
        string revokedReason = await leaseRevokedSignal.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("GATEWAY_BRIDGE_DISCONNECTED", revokedReason);
        Assert.True(server.LeaseRevocationCount >= 1);

        // 2. Replay of identical CommandId is rejected with ZERO additional side effects
        var ackReplay = await client.ForwardCommandAsync(cmd1, FixedNow);
        Assert.False(ackReplay.Accepted);
        Assert.Equal("DUPLICATE_COMMAND_REPLAY", ackReplay.ReasonCode);
        Assert.Single(dispatched);

        // 3. Forged signature / wrong key rejected with ZERO side effects
        var rogueClient = new TcpRuntimeCommandBridgeClient(new RuntimeCommandBridgeOptions(
            Host: "127.0.0.1",
            Port: server.BoundPort,
            SessionId: "sess-sil-01",
            KeyId: "k1",
            HmacKey: Encoding.ASCII.GetBytes("WRONG_KEY_MATERIAL_32_BYTES_XXXX"),
            CommandLeaseDuration: TimeSpan.FromSeconds(10)));
        var ackBadSig = await rogueClient.ForwardCommandAsync(BuildCommand("cmd-forged", FixedNow.AddSeconds(30)), FixedNow);
        Assert.False(ackBadSig.Accepted);
        Assert.Equal(CommandAckStatusV1.RejectedUnauthorized, ackBadSig.Status);
        Assert.Equal("INVALID_SIGNATURE", ackBadSig.ReasonCode);
        Assert.Single(dispatched);

        // 4. Wrong session rejected with ZERO side effects
        var wrongSessClient = new TcpRuntimeCommandBridgeClient(new RuntimeCommandBridgeOptions(
            Host: "127.0.0.1",
            Port: server.BoundPort,
            SessionId: "sess-wrong-99",
            KeyId: "k1",
            HmacKey: BridgeKey,
            CommandLeaseDuration: TimeSpan.FromSeconds(10)));
        var ackWrongSess = await wrongSessClient.ForwardCommandAsync(BuildCommand("cmd-sess", FixedNow.AddSeconds(30)), FixedNow);
        Assert.False(ackWrongSess.Accepted);
        Assert.Equal("SESSION_MISMATCH", ackWrongSess.ReasonCode);
        Assert.Single(dispatched);

        // 5. Expired command rejected with ZERO side effects
        var ackExpired = await client.ForwardCommandAsync(
            BuildCommand("cmd-expired", FixedNow.AddSeconds(-5), issuedUtc: FixedNow.AddSeconds(-20)),
            FixedNow);
        Assert.False(ackExpired.Accepted);
        Assert.Equal(CommandAckStatusV1.RejectedExpired, ackExpired.Status);
        Assert.Single(dispatched);

        // 6. Malformed JSON rejected with ZERO side effects
        var ackBadJson = server.ProcessEnvelopeLine("{not-valid-json");
        Assert.False(ackBadJson.Accepted);
        Assert.Equal(CommandAckStatusV1.RejectedInvalidContract, ackBadJson.Status);
        Assert.Single(dispatched);
    }
}

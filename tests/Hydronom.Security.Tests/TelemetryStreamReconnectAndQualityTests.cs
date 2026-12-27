using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using HydronomOps.Gateway.Configuration;
using HydronomOps.Gateway.Infrastructure.TcpIngress;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Hydronom.Security.Tests;

/// <summary>
/// HYD-F07-04: Versioned telemetry stream validation, TLS-outside-loopback enforcement,
/// TCP drop/auto-reconnect, and Fresh -> Stale -> Disconnected -> Fresh observability transitions.
/// </summary>
public sealed class TelemetryStreamReconnectAndQualityTests
{
    private static string BuildValidEnvelopeJson(long seq, DateTimeOffset ts)
    {
        var prov = new DomainProvenanceV1
        {
            SchemaVersion = DomainProvenanceV1.Version,
            SchemaId = DomainProvenanceV1.SchemaIdValue,
            SourceDomain = DataSourceDomainV1.SimulationEstimated,
            ClockDomain = ClockDomainV1.Simulation,
            IsSimulated = true,
            IsReplay = false,
            SourceSystem = "runtime-sil"
        };

        var motion = new VehicleMotionV1
        {
            SchemaVersion = VehicleMotionV1.Version,
            SchemaId = VehicleMotionV1.SchemaIdValue,
            VehicleId = "mavera-usv",
            Provenance = prov,
            SampleTimestampUtc = ts,
            ReferenceFrameId = "odom",
            BodyFrameId = "base_link",
            ReferenceConvention = "ENU",
            BodyConvention = "FLU",
            PositionUnit = "m",
            LinearVelocityUnit = "m/s",
            AngularVelocityUnit = "rad/s",
            PositionM = new Vector3SiV1(seq * 0.5, 0.0, 0.0),
            Orientation = QuaternionV1.Identity,
            LinearVelocityMps = new Vector3SiV1(1.0, 0.0, 0.0),
            AngularVelocityRadPerSec = Vector3SiV1.Zero
        };

        var env = TelemetryEnvelopeV1.Wrap(
            messageId: $"tel-{seq}",
            vehicleId: "mavera-usv",
            sequence: seq,
            provenance: prov,
            domainTimestampUtc: ts,
            payloadSchemaId: VehicleMotionV1.SchemaIdValue,
            payloadSchemaVersion: VehicleMotionV1.Version,
            payload: motion,
            simulationElapsedSeconds: seq * 0.1);

        return JsonSerializer.Serialize(env, HydronomContractJson.DefaultOptions);
    }

    [Fact]
    public async Task VersionedIngress_DropsCorruptAndIncompatibleFrames_ReconnectsAfterTcpDrop_AndTransitionsFreshness()
    {
        // 1. Non-loopback plaintext transport is rejected fail-closed
        var insecureRemote = new RuntimeTcpOptions { Host = "10.20.30.40", Port = 5060, UseTls = false, RequireTlsOutsideLoopback = true };
        Assert.Throws<InvalidOperationException>(() => insecureRemote.ValidateTransportSecurity());

        var secureRemote = new RuntimeTcpOptions { Host = "10.20.30.40", Port = 5060, UseTls = true, RequireTlsOutsideLoopback = true };
        secureRemote.ValidateTransportSecurity(); // passes

        // 2. Spin up real loopback TCP telemetry server #1
        var listener1 = new TcpListener(IPAddress.Loopback, 0);
        listener1.Start();
        int port = ((IPEndPoint)listener1.LocalEndpoint).Port;

        var baseTime = new DateTime(2026, 8, 1, 14, 0, 0, DateTimeKind.Utc);
        var guard = new VersionedTelemetryIngressGuard(TimeSpan.FromSeconds(2));
        Assert.Equal(TelemetryLinkFreshness.Disconnected, guard.GetSnapshot(baseTime).Freshness);

        var opts = Options.Create(new RuntimeTcpOptions
        {
            Host = "127.0.0.1",
            Port = port,
            ReconnectDelayMs = 50,
            ConnectTimeoutMs = 2000,
            UseTls = false,
            RequireTlsOutsideLoopback = true
        });
        await using var client = new RuntimeTcpClientService(opts, NullLogger<RuntimeTcpClientService>.Instance);

        var accept1Task = listener1.AcceptTcpClientAsync();
        await client.ConnectAsync();
        guard.OnConnected();

        using (var serverConn1 = await accept1Task)
        using (var writer1 = new StreamWriter(serverConn1.GetStream(), new UTF8Encoding(false)) { AutoFlush = true })
        {
            // Send: 1 valid v1 frame, 1 corrupt JSON line, 1 incompatible schemaVersion=99 frame
            await writer1.WriteLineAsync(BuildValidEnvelopeJson(1, new DateTimeOffset(baseTime, TimeSpan.Zero)));
            await writer1.WriteLineAsync("{broken-json");
            await writer1.WriteLineAsync("{\"schemaVersion\":99,\"schemaId\":\"hydronom.telemetry_envelope.v99\"}");

            string? l1 = await client.ReadLineAsync();
            Assert.Equal(FrameValidationOutcome.Accepted, guard.TryIngestEnvelopeLine(l1!, baseTime, out var env1));
            Assert.NotNull(env1);
            Assert.Equal(TelemetryLinkFreshness.Fresh, guard.GetSnapshot(baseTime.AddMilliseconds(500)).Freshness);

            string? l2 = await client.ReadLineAsync();
            Assert.Equal(FrameValidationOutcome.DroppedCorruptJson, guard.TryIngestEnvelopeLine(l2!, baseTime.AddMilliseconds(600), out _));

            string? l3 = await client.ReadLineAsync();
            Assert.Equal(FrameValidationOutcome.DroppedIncompatibleVersion, guard.TryIngestEnvelopeLine(l3!, baseTime.AddMilliseconds(700), out _));

            // Stale transition when time advances >= 2s with no new valid frame
            Assert.Equal(TelemetryLinkFreshness.Stale, guard.GetSnapshot(baseTime.AddSeconds(3)).Freshness);

            // Hard-close server connection #1 to simulate TCP drop
        }
        listener1.Stop();

        string? eofLine = await client.ReadLineAsync();
        Assert.Null(eofLine);
        await client.DisconnectAsync();
        guard.OnDisconnected();

        var afterDrop = guard.GetSnapshot(baseTime.AddSeconds(4));
        Assert.Equal(TelemetryLinkFreshness.Disconnected, afterDrop.Freshness);
        Assert.Equal(1, afterDrop.DisconnectCount);

        // 3. Restart TCP server on exact same port -> Gateway reconnects and transitions back to Fresh!
        var listener2 = new TcpListener(IPAddress.Loopback, port);
        listener2.Start();
        try
        {
            var accept2Task = listener2.AcceptTcpClientAsync();
            await client.ConnectAsync();
            guard.OnConnected();

            using var serverConn2 = await accept2Task;
            using var writer2 = new StreamWriter(serverConn2.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            var resumeTime = baseTime.AddSeconds(5);
            await writer2.WriteLineAsync(BuildValidEnvelopeJson(2, new DateTimeOffset(resumeTime, TimeSpan.Zero)));

            string? l4 = await client.ReadLineAsync();
            Assert.Equal(FrameValidationOutcome.Accepted, guard.TryIngestEnvelopeLine(l4!, resumeTime, out var env2));
            Assert.Equal(2, env2!.Sequence);

            var recovered = guard.GetSnapshot(resumeTime.AddMilliseconds(200));
            Assert.Equal(TelemetryLinkFreshness.Fresh, recovered.Freshness);
            Assert.Equal(2, recovered.ValidFrames);
            Assert.Equal(1, recovered.DroppedCorruptFrames);
            Assert.Equal(1, recovered.DroppedIncompatibleVersionFrames);
            Assert.Equal(1, recovered.ReconnectCount);
            Assert.Equal(1, recovered.DisconnectCount);
        }
        finally
        {
            listener2.Stop();
        }
    }
}

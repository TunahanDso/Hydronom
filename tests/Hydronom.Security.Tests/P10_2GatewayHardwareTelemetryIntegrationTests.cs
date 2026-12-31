using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Simulation.Fleet;
using Hydronom.Studio.Client.Hardware;
using HydronomOps.Gateway.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hydronom.Security.Tests;

public sealed class P10_2GatewayHardwareTelemetryIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task GatewayHardwareTelemetry_EndToEnd_WithFleetLinkBridgeAndStudioAdapter_AnswersAllOperatorQuestions()
    {
        // 1. Bridge FleetLinkSpec -> RealisticFleetLinkChannel -> HardwareCommLinkTelemetryV1
        var fleetSpecs = new Dictionary<string, FleetLinkSpec>
        {
            ["rf_air"] = new("air", 3000, 57_600, 299_792_458, 0.015, 0.004, 0.01, 0.01, 0.0002, "p10.2-test"),
            ["acoustic_water"] = new("water", 1200, 1_200, 1500, 0.05, 0.01, 0.02, 0.01, 0.01, "p10.2-test")
        };
        var bridge = new FleetChannelBridgeAdapter(fleetSpecs, seed: 2026);
        bridge.Place("mavera", new Vec3(0, 0, 0), new[] { "rf_air", "acoustic_water" });
        bridge.Place("derun", new Vec3(150, 0, -10), new[] { "acoustic_water" });
        bridge.Place("demirag", new Vec3(100, 20, 30), new[] { "rf_air" });

        Assert.True(bridge.SendFleetFrame(new FleetFrame("derun", "mavera", "acoustic_water", 3, 40, "DEPTH_OK", 0.0, "m1", "FleetStatus"), requiresAck: true));
        Assert.True(bridge.SendFleetFrame(new FleetFrame("mavera", "demirag", "rf_air", 2, 50, "RELAY_OK", 0.1, "m2", "FleetStatus"), requiresAck: true));
        var nowUtc = new DateTimeOffset(2026, 6, 15, 14, 0, 0, TimeSpan.Zero);
        for (double t = 0.0; t <= 4.0; t += 0.05)
            _ = bridge.AdvanceAsFleetDeliveries(t, nowUtc);

        var linkTelemetry = System.Linq.Enumerable.ToArray(
            System.Linq.Enumerable.Select(bridge.ProjectLinkTelemetry(), l => new HardwareCommLinkTelemetryV1(
                l.LinkName, l.Medium, l.SupportStatus, l.IsActive, l.IsDegraded,
                l.LatencyMs, l.PacketLossRate, l.BandwidthBps, l.EffectiveGoodputBps,
                l.JitterMs, l.QueueDepth, l.ReconnectCount, l.HealthState,
                l.EnergyConsumedWh, l.LastSuccessUtc, l.LastError)));
        Assert.Equal(2, linkTelemetry.Length);
        Assert.All(linkTelemetry, l => Assert.True(l.IsValid()));
        Assert.Equal(10, FleetChannelBridgeAdapter.GetCommunicationMediumMatrix().Count);

        // 2. Start real local Gateway server
        const string signingKey = "p10-2-gw-test-ephemeral-signing-key-32bytes-2026!";
        int port = GetFreeTcpPort();
        var builder = WebApplication.CreateBuilder(Array.Empty<string>());
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        GatewayHostSetup.ConfigureServices(builder.Services, builder.Configuration, enableBackgroundIngress: false);
        builder.Services.PostConfigure<GatewayAuthOptions>(opts =>
        {
            opts.AllowAnonymousLoopbackReadOnly = true;
            opts.SigningKeyOverride = signingKey;
            opts.PersistAuditLogToDisk = false;
        });
        var app = builder.Build();
        GatewayHostSetup.ConfigurePipeline(app);
        await app.StartAsync();

        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            var snapshot = new HardwareSensorSuiteSnapshotV1(
                SchemaVersion: HardwareSensorSuiteSnapshotV1.CurrentSchemaVersion,
                VehicleId: "mavera-01",
                GeneratedUtc: nowUtc,
                MotorActuationEnabled: false,
                Sensors: new[]
                {
                    new HardwareSensorTelemetryV1(
                        HardwareSensorTelemetryV1.CurrentSchemaVersion,
                        "gnss_main", "Gps", "mavera:gnss_main", "UsbSerial",
                        5.0, 40.0, 14.0, HardwareCalibrationStateV1.CalibratedValid, 0.96, 0.0, null,
                        HardwareTelemetryProvenanceV1.Replay, HardwareVerificationLevelV1.L3_VirtualSerialLoopback,
                        "Hydronom.UbloxUbxGnss", "1.0.0", "Healthy", nowUtc, HardwareEvidenceSourceV1.VirtualTransport),
                    new HardwareSensorTelemetryV1(
                        HardwareSensorTelemetryV1.CurrentSchemaVersion,
                        "imu_main", "Imu", "mavera:imu_main", "Uart",
                        50.0, 20.0, 5.0, HardwareCalibrationStateV1.Uncalibrated, 0.80, 0.01, null,
                        HardwareTelemetryProvenanceV1.Replay, HardwareVerificationLevelV1.L3_VirtualSerialLoopback,
                        "Hydronom.WitMotionWT901", "1.0.0", "Degraded", nowUtc, HardwareEvidenceSourceV1.VirtualTransport)
                },
                CommunicationLinks: linkTelemetry);

            // Unauthenticated POST rejected (401)
            var unauthResp = await http.PostAsJsonAsync("/api/v1/hardware/telemetry", snapshot, JsonOpts);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);

            // Authenticated POST with spoofed physical verification rejected (400)
            var tokenNow = DateTime.UtcNow;
            string opToken = GatewayTokenCodec.IssueToken(
                "op-tunahan",
                GatewayOperatorRole.Operator,
                tokenNow.AddMinutes(-1),
                tokenNow.AddMinutes(10),
                Encoding.UTF8.GetBytes(signingKey));
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opToken);
            var spoofed = snapshot with
            {
                Sensors = new[] { snapshot.Sensors[0] with { VerificationLevel = HardwareVerificationLevelV1.L4_PhysicalBenchReadOnly } }
            };
            var badResp = await http.PostAsJsonAsync("/api/v1/hardware/telemetry", spoofed, JsonOpts);
            Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);

            // Valid authenticated POST succeeds
            var okResp = await http.PostAsJsonAsync("/api/v1/hardware/telemetry", snapshot, JsonOpts);
            Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);

            // Read-only Studio GET fetches snapshot & projects all 9 operator answers cleanly!
            string fetchedJson = await http.GetStringAsync("/api/v1/hardware/telemetry/mavera-01");
            var studioAdapter = new HardwareTelemetryClientAdapter();
            Assert.True(studioAdapter.TryParseSnapshot(fetchedJson, out var parsed, out var parseErr), parseErr);
            var summary = studioAdapter.Project(parsed!);

            Assert.Equal("mavera-01", summary.VehicleId);
            Assert.Equal(2, summary.TotalSensors);
            Assert.Equal(2, summary.ProducingDataCount);
            Assert.Equal(1, summary.AwaitingCalibrationCount);
            Assert.Equal(0, summary.PhysicalSensorCount);
            Assert.Equal(2, summary.SimulatedOrReplaySensorCount);
            Assert.NotNull(summary.LinkRows);
            Assert.Equal(2, summary.LinkRows!.Count);
            Assert.True(summary.ActiveLinkCount >= 1);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }
}

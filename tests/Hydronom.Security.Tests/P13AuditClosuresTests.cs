using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Sensors.Hardware.Gnss;
using Hydronom.Core.Sensors.Hardware.Imu;
using Hydronom.Core.Sensors.Hardware.Registry;
using Hydronom.Studio.Client.Hardware;
using HydronomOps.Gateway.Infrastructure.Time;
using HydronomOps.Gateway.Security;
using HydronomOps.Gateway.Services.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hydronom.Security.Tests;

public sealed class P13AuditClosuresTests
{
    private sealed class FixedClock : ISystemClock
    {
        public DateTime UtcNow { get; set; }
        public FixedClock(DateTime utc) => UtcNow = utc;
    }

    private static HardwareSensorSuiteSnapshotV1 MakeSnapshot(
        string vehicleId,
        DateTimeOffset generatedUtc,
        string? sessionId = "sess-1",
        long? seq = 1,
        double? simTimeS = null,
        DateTimeOffset? realWallUtc = null,
        string? sensorDeviceId = null,
        HardwareTelemetryProvenanceV1 provenance = HardwareTelemetryProvenanceV1.Replay) =>
        new(
            SchemaVersion: HardwareSensorSuiteSnapshotV1.CurrentSchemaVersion,
            VehicleId: vehicleId,
            GeneratedUtc: generatedUtc,
            MotorActuationEnabled: false,
            Sensors: new[]
            {
                new HardwareSensorTelemetryV1(
                    HardwareSensorTelemetryV1.CurrentSchemaVersion,
                    "gnss0", "Gps", sensorDeviceId ?? $"{vehicleId}:gnss0", "UsbSerial",
                    5.0, 20.0, 10.0, HardwareCalibrationStateV1.CalibratedValid, 0.95, 0.0, null,
                    provenance, HardwareVerificationLevelV1.L3_VirtualSerialLoopback,
                    "Hydronom.UbloxUbxGnss", "1.0.0", "Healthy", generatedUtc,
                    HardwareEvidenceSourceV1.VirtualTransport)
            },
            SessionId: sessionId,
            Sequence: seq,
            SimTimeSeconds: simTimeS,
            RealWallClockUtc: realWallUtc);

    [Fact]
    public async Task P13_02_GatewayHardwareTelemetryStore_EnforcesFreshness_SessionIsolation_CrossVehicle_AndConcurrency()
    {
        var now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var clock = new FixedClock(now);
        var store = new GatewayHardwareTelemetryStore(clock, maxFutureSkew: TimeSpan.FromSeconds(5));
        var t0 = new DateTimeOffset(now, TimeSpan.Zero);

        // 1. Invalid vehicle ID rejected
        Assert.False(store.TryUpdate(MakeSnapshot("bad vehicle/id!!", t0), out var err));
        Assert.Equal("INVALID_VEHICLE_ID", err);

        // 2. Missing provenance rejected
        Assert.False(store.TryUpdate(MakeSnapshot("mavera-01", t0, provenance: HardwareTelemetryProvenanceV1.Unknown), out err));
        Assert.NotNull(err);

        // 3. Cross-vehicle sensor contamination rejected
        Assert.False(store.TryUpdate(MakeSnapshot("mavera-01", t0, sensorDeviceId: "derun-02:gnss0"), out err));
        Assert.Contains("CROSS_VEHICLE", err!, StringComparison.OrdinalIgnoreCase);

        // 4. Future wall-clock timestamp rejected
        Assert.False(store.TryUpdate(MakeSnapshot("mavera-01", t0.AddSeconds(30), realWallUtc: t0.AddSeconds(30)), out err));
        Assert.Contains("FUTURE", err!, StringComparison.OrdinalIgnoreCase);

        // 5. Initial valid snapshot accepted (with separate SimTimeSeconds=10.0 and RealWallClockUtc=t0)
        Assert.True(store.TryUpdate(MakeSnapshot("mavera-01", t0, sessionId: "sess-A", seq: 10, simTimeS: 10.0, realWallUtc: t0), out err), err);

        // 6. Exact duplicate rejected
        Assert.False(store.TryUpdate(MakeSnapshot("mavera-01", t0, sessionId: "sess-A", seq: 10, simTimeS: 10.0, realWallUtc: t0), out err));
        Assert.Equal("DUPLICATE_TELEMETRY_RECORD", err);

        // 7. Older timestamp NEVER overwrites newer record
        Assert.False(store.TryUpdate(MakeSnapshot("mavera-01", t0.AddSeconds(-2), sessionId: "sess-A", seq: 11, simTimeS: 11.0, realWallUtc: t0), out err));
        Assert.Contains("STALE_OLDER_TIMESTAMP", err!, StringComparison.OrdinalIgnoreCase);

        // 8. Older simulation time rejected even if wall clock moved forward
        Assert.False(store.TryUpdate(MakeSnapshot("mavera-01", t0.AddSeconds(1), sessionId: "sess-A", seq: 11, simTimeS: 9.5, realWallUtc: t0.AddSeconds(1)), out err));
        Assert.Contains("STALE_SIM_TIME", err!, StringComparison.OrdinalIgnoreCase);

        // 9. New session supersedes old session; late record from retired old session MUST be rejected!
        clock.UtcNow = now.AddSeconds(5);
        var t5 = new DateTimeOffset(clock.UtcNow, TimeSpan.Zero);
        Assert.True(store.TryUpdate(MakeSnapshot("mavera-01", t5, sessionId: "sess-B", seq: 1, simTimeS: 0.1, realWallUtc: t5), out err), err);
        Assert.False(store.TryUpdate(MakeSnapshot("mavera-01", t5.AddSeconds(1), sessionId: "sess-A", seq: 99, simTimeS: 99.0, realWallUtc: t5.AddSeconds(1)), out err));
        Assert.Contains("RETIRED_SESSION", err!, StringComparison.OrdinalIgnoreCase);

        // 10. Concurrent multi-threaded updates preserve monotonic latest without race corruption
        clock.UtcNow = now.AddSeconds(200);
        var tasks = Enumerable.Range(1, 32).Select(i => Task.Run(() =>
        {
            var ts = t5.AddSeconds(i);
            store.TryUpdate(MakeSnapshot("arazi-01", ts, sessionId: "sess-conc", seq: i, simTimeS: i * 0.5, realWallUtc: ts), out _);
        })).ToArray();
        await Task.WhenAll(tasks);

        var latestArazi = store.GetVehicleSnapshot("arazi-01");
        Assert.NotNull(latestArazi);
        Assert.Equal(32, latestArazi!.Sequence);
    }

    [Fact]
    public void P13_03_SingleSourceOfTruthSensorInventory_ReconcilesCodeJsonCsvAndMarkdownExactly()
    {
        var registry = new UniversalSensorRegistry();
        var snap = SensorInventoryExporter.BuildSnapshot(registry);
        var c = snap.Counts;

        Assert.Equal(27, c.TotalSensorFamilies);
        Assert.Equal(c.TotalSensorFamilies, c.NavigationCount + c.EnvironmentalPerceptionCount + c.MarineAndUnderwaterCount + c.PowerAndSystemHealthCount);
        Assert.Equal(c.TotalSensorFamilies, c.DriverImplementedCount + c.SimulationWithoutDriverCount + c.ContractOnlyCount);
        Assert.Equal(0, c.PhysicalBenchVerifiedCount);
        Assert.Equal(0, c.FieldVerifiedCount);
        Assert.True(c.ContractDefinedCount > c.DriverImplementedCount, "ContractDefined must remain distinct from DriverImplemented.");

        string json = SensorInventoryExporter.ExportJson(registry);
        string csv = SensorInventoryExporter.ExportCsv(registry);
        string md = SensorInventoryExporter.ExportMarkdown(registry);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(c.TotalSensorFamilies, doc.RootElement.GetProperty("counts").GetProperty("totalSensorFamilies").GetInt32());
        Assert.Equal(c.DriverImplementedCount, doc.RootElement.GetProperty("counts").GetProperty("driverImplementedCount").GetInt32());

        int csvDataRows = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1;
        Assert.Equal(c.TotalSensorFamilies, csvDataRows);
        Assert.Contains($"Driver Implemented = **{c.DriverImplementedCount}**", md);
        Assert.Contains($"Simulation Only (No Physical Driver) = **{c.SimulationWithoutDriverCount}**", md);
        Assert.Contains($"Contract Only = **{c.ContractOnlyCount}**", md);
    }

    [Theory]
    [InlineData("FileReplay")]
    [InlineData("VirtualSerial")]
    public async Task P13_01_RealRuntimeProcess_ToGateway_ToStudioClient_EndToEnd(string transportMode)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"hydronom_p13_01_{transportMode}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        const string signingKey = "p13-01-real-process-test-signing-key-32bytes-2026!";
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
            var startUtc = DateTime.UtcNow.AddSeconds(-2);
            string gnssPath = Path.Combine(tempDir, "gnss.ubx");
            string imuPath = Path.Combine(tempDir, "imu.wt901");

            using (var ms = new MemoryStream())
            {
                ms.Write(UbxProtocolCodec.EncodeMonVerFrame("EXT CORE 4.04", "00190000"));
                for (int i = 0; i < 4; i++)
                {
                    ms.Write(UbxProtocolCodec.EncodeNavPvtFrame(new UbxNavPvtData(
                        (uint)(1000 + i * 100), startUtc.AddMilliseconds(i * 100), true, true, 3, true, 2, 13,
                        29.001 + i * 0.00005, 41.001 + i * 0.00005, 45.0, 10.0, 0.02, 0.03,
                        1.0, 0.5, 0.0, 1.118, 26.5, 0.85)));
                }
                await File.WriteAllBytesAsync(gnssPath, ms.ToArray());
            }

            using (var ms = new MemoryStream())
            {
                for (int i = 0; i < 4; i++)
                {
                    ms.Write(WitMotionProtocolCodec.EncodeAcceleration(0.1, -0.05, 9.81, 25.0));
                    ms.Write(WitMotionProtocolCodec.EncodeAngularVelocity(0.01, -0.01, 0.05, 25.0));
                    ms.Write(WitMotionProtocolCodec.EncodeAngle(1.0, -0.5, 26.5));
                }
                await File.WriteAllBytesAsync(imuPath, ms.ToArray());
            }

            string vehicleId = $"mavera-p13-{transportMode.ToLowerInvariant()}";
            string summaryPath = Path.Combine(tempDir, "runtime_summary.json");
            string cfgPath = Path.Combine(tempDir, "hw_pipeline.json");
            var cfg = new
            {
                vehicleId,
                gatewayBaseUrl = $"http://127.0.0.1:{port}",
                gatewayBearerTokenEnvVar = "HYDRONOM_P13_TEST_TOKEN",
                outputSummaryPath = summaryPath,
                startUtc,
                ticks = 3,
                stepMs = 100,
                channels = new object[]
                {
                    new { sensorId = "gnss_main", mode = transportMode, busKind = "Usb", capturePath = gnssPath, baudRate = 38400, usbVid = "1546", usbPid = "01A9", serialNumber = "UBX-1", referenceLatDeg = 41.0, referenceLonDeg = 29.0, expectedRateHz = 10.0 },
                    new { sensorId = "imu_main", mode = transportMode, busKind = "Uart", capturePath = imuPath, baudRate = 115200, usbVid = "1A86", usbPid = "7523", serialNumber = "WT-1", expectedRateHz = 10.0 }
                }
            };
            await File.WriteAllTextAsync(cfgPath, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }));

            string runtimeDll = typeof(Hydronom.Runtime.Sensors.Hardware.HardwareRuntimePipeline).Assembly.Location;
            string token = GatewayTokenCodec.IssueToken(
                "rt-publisher",
                GatewayOperatorRole.Operator,
                DateTime.UtcNow.AddMinutes(-1),
                DateTime.UtcNow.AddMinutes(10),
                Encoding.UTF8.GetBytes(signingKey));

            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(runtimeDll);
            psi.ArgumentList.Add("--hardware-pipeline");
            psi.ArgumentList.Add(cfgPath);
            psi.Environment["HYDRONOM_P13_TEST_TOKEN"] = token;

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch Hydronom.Runtime.dll.");
            string stdout = await proc.StandardOutput.ReadToEndAsync();
            string stderr = await proc.StandardError.ReadToEndAsync();
            Assert.True(proc.WaitForExit(30_000), $"Runtime process timed out.\nOUT:{stdout}\nERR:{stderr}");
            Assert.Equal(0, proc.ExitCode);

            // Verify Runtime produced real fused state & published snapshots to Gateway
            Assert.True(File.Exists(summaryPath));
            using var summaryDoc = JsonDocument.Parse(await File.ReadAllTextAsync(summaryPath));
            Assert.True(summaryDoc.RootElement.GetProperty("fusedTicks").GetInt32() >= 1);
            Assert.True(summaryDoc.RootElement.GetProperty("acceptedAuthorityTicks").GetInt32() >= 1);
            Assert.Equal(3, summaryDoc.RootElement.GetProperty("gatewayPublishedTicks").GetInt32());

            // Verify real Gateway holds the Runtime-published snapshot and Studio Client projects it cleanly!
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            string gwJson = await http.GetStringAsync($"/api/v1/hardware/telemetry/{vehicleId}");
            var studioAdapter = new HardwareTelemetryClientAdapter();
            Assert.True(studioAdapter.TryParseSnapshot(gwJson, out var parsed, out var parseErr), parseErr);
            Assert.NotNull(parsed);
            Assert.Equal(vehicleId, parsed!.VehicleId);
            Assert.Equal(3, parsed.Sequence);
            Assert.NotNull(parsed.SessionId);
            Assert.True(parsed.SimTimeSeconds >= 0.0);
            Assert.NotNull(parsed.RealWallClockUtc);

            var studioSummary = studioAdapter.Project(parsed);
            Assert.Equal(2, studioSummary.TotalSensors);
            Assert.Equal(0, studioSummary.PhysicalSensorCount);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

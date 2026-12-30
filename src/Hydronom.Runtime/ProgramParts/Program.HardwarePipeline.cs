using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Hardware;
using Hydronom.Core.Sensors.Hardware.Discovery;
using Hydronom.Core.Time;
using Hydronom.Runtime.Sensors.Hardware;

partial class Program
{
    public sealed record HardwarePipelineChannelConfig(
        string SensorId,
        string Mode,            // "FileReplay" or "VirtualSerial"
        string BusKind,         // "Usb" or "Uart"
        string? CapturePath,    // File path for FileReplay or VirtualSerial payload fixture
        int BaudRate = 115200,
        string? UsbVid = null,
        string? UsbPid = null,
        string? SerialNumber = null,
        double? ReferenceLatDeg = null,
        double? ReferenceLonDeg = null,
        double ExpectedRateHz = 10.0);

    public sealed record HardwarePipelineRunConfig(
        string VehicleId,
        string? GatewayBaseUrl,
        string? GatewayBearerTokenEnvVar,
        string? OutputSummaryPath,
        DateTime? StartUtc,
        int Ticks = 5,
        int StepMs = 100,
        IReadOnlyList<HardwarePipelineChannelConfig>? Channels = null);

    private static async Task<int> RunHardwarePipelineModeAsync(string configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            Console.Error.WriteLine($"[HW-PIPELINE] Config file not found: '{configPath}'");
            return 2;
        }

        var jsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        var cfg = JsonSerializer.Deserialize<HardwarePipelineRunConfig>(
            await File.ReadAllTextAsync(configPath, Encoding.UTF8), jsonOpts);
        if (cfg is null || string.IsNullOrWhiteSpace(cfg.VehicleId) || cfg.Channels is null || cfg.Channels.Count == 0)
        {
            Console.Error.WriteLine("[HW-PIPELINE] Invalid config: VehicleId and at least one channel are required.");
            return 2;
        }

        var startUtc = cfg.StartUtc.HasValue
            ? DateTime.SpecifyKind(cfg.StartUtc.Value, DateTimeKind.Utc)
            : DateTime.UtcNow;
        var clock = new DeterministicSimulationClock(startUtc, TimeSpan.FromMilliseconds(Math.Max(10, cfg.StepMs)));

        await using var pipeline = new HardwareRuntimePipeline(cfg.VehicleId, clock);
        var ownedTransports = new List<IByteStreamTransport>();

        try
        {
            foreach (var ch in cfg.Channels)
            {
                if (string.IsNullOrWhiteSpace(ch.CapturePath) || !File.Exists(ch.CapturePath))
                    throw new FileNotFoundException($"Capture/fixture file not found for sensor '{ch.SensorId}'.", ch.CapturePath);

                byte[] rawBytes = await File.ReadAllBytesAsync(ch.CapturePath);
                byte[] probeBytes = rawBytes.Length > 1024 ? rawBytes[..1024] : rawBytes;
                var busKind = Enum.TryParse<HardwareDiscoveryBusKind>(ch.BusKind, true, out var bk)
                    ? bk
                    : HardwareDiscoveryBusKind.Usb;

                IByteStreamTransport transport;
                HardwareEvidenceSource evidenceSource;

                if (string.Equals(ch.Mode, "VirtualSerial", StringComparison.OrdinalIgnoreCase))
                {
                    var vtx = new InMemoryVirtualSerialTransport(
                        endpoint: $"virtual://{ch.SensorId}",
                        baudRate: ch.BaudRate,
                        connectionType: SensorConnectionType.UsbSerial,
                        provenance: HardwareDataProvenance.Replay);
                    vtx.EnqueueIncoming(rawBytes, maxChunkSize: 64);
                    vtx.SignalEndOfStream();
                    transport = vtx;
                    evidenceSource = HardwareEvidenceSource.VirtualTransport;
                }
                else
                {
                    transport = new RecordedFileByteStreamTransport(ch.CapturePath, chunkSize: 128, nominalBaudRate: ch.BaudRate);
                    evidenceSource = HardwareEvidenceSource.SyntheticFileReplay;
                }

                ownedTransports.Add(transport);
                pipeline.DiscoverAndAttachByteStreamSensor(
                    busKind: busKind,
                    sensorId: ch.SensorId,
                    transport: transport,
                    passiveDiscoveryBytes: probeBytes,
                    evidenceSource: evidenceSource,
                    usbVid: ch.UsbVid,
                    usbPid: ch.UsbPid,
                    serialNumber: ch.SerialNumber,
                    referenceLatDeg: ch.ReferenceLatDeg,
                    referenceLonDeg: ch.ReferenceLonDeg,
                    expectedRateHz: ch.ExpectedRateHz);
            }

            await pipeline.StartAsync();

            using var http = new HttpClient();
            if (!string.IsNullOrWhiteSpace(cfg.GatewayBearerTokenEnvVar))
            {
                string? tok = Environment.GetEnvironmentVariable(cfg.GatewayBearerTokenEnvVar);
                if (!string.IsNullOrWhiteSpace(tok))
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tok.Trim());
            }

            int ticks = Math.Clamp(cfg.Ticks, 1, 5000);
            int fusedTicks = 0;
            int acceptedAuthorityTicks = 0;
            int gatewayPublishedTicks = 0;
            HardwareSensorSuiteSnapshotV1? lastSnapshot = null;

            for (int i = 0; i < ticks; i++)
            {
                clock.Step();
                var res = await pipeline.StepOnceAsync();
                lastSnapshot = res.TelemetrySnapshot;
                if (res.FusedState is { IsValid: true }) fusedTicks++;
                if (res.StateAuthorityResult is { Accepted: true }) acceptedAuthorityTicks++;

                if (!string.IsNullOrWhiteSpace(cfg.GatewayBaseUrl))
                {
                    string url = cfg.GatewayBaseUrl.TrimEnd('/') + "/api/v1/hardware/telemetry";
                    using var resp = await http.PostAsJsonAsync(url, res.TelemetrySnapshot, jsonOpts);
                    if (resp.IsSuccessStatusCode)
                        gatewayPublishedTicks++;
                }
            }

            if (!string.IsNullOrWhiteSpace(cfg.OutputSummaryPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cfg.OutputSummaryPath))!);
                var summary = new
                {
                    vehicleId = cfg.VehicleId,
                    ticksExecuted = ticks,
                    fusedTicks,
                    acceptedAuthorityTicks,
                    gatewayPublishedTicks,
                    authoritativePoseX = pipeline.AuthoritativeState.Pose.X,
                    authoritativePoseY = pipeline.AuthoritativeState.Pose.Y,
                    lastSnapshot
                };
                await File.WriteAllTextAsync(cfg.OutputSummaryPath, JsonSerializer.Serialize(summary, jsonOpts), new UTF8Encoding(false));
            }

            Console.WriteLine($"[HW-PIPELINE] DONE vehicle={cfg.VehicleId} ticks={ticks} fused={fusedTicks} auth={acceptedAuthorityTicks} gwPub={gatewayPublishedTicks}");
            return 0;
        }
        finally
        {
            await pipeline.StopAsync();
            foreach (var t in ownedTransports)
                await t.DisposeAsync();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Data.Archive;
using Hydronom.Data.Export;
using Xunit;

namespace Hydronom.Data.Tests;

public sealed class HydronomRunArchiveTests
{
    private static RunArchiveMetadata CreateMetadata(DateTime createdUtc) => new(
        RunId: "run-2026-001",
        VehicleId: "hydronom_uuv_main_2026",
        ProfileId: "hydronom_uuv_main_2026",
        ProfileDigest: "a1b2c3d4e5f60718293a4b5c6d7e8f90a1b2c3d4e5f60718293a4b5c6d7e8f90",
        ScenarioId: "scenario_open_water_transit",
        ScenarioDigest: "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
        GitCommitSha: "54cb74b3899497b4263ddd654425e2dd43df0412",
        SoftwareVersion: "2.0.0-r2",
        RandomSeed: 20260701UL,
        ClockDomain: ClockDomainV1.Simulation,
        CreatedUtc: createdUtc,
        Tags: new Dictionary<string, string> { ["suite"] = "acceptance", ["mode"] = "sil" });

    private static TelemetryEnvelopeV1 CreateFrame(DateTime epochUtc, int index)
    {
        double elapsedSec = index * 0.01;
        var ts = epochUtc.AddTicks((long)(elapsedSec * TimeSpan.TicksPerSecond));
        var provenance = new DomainProvenanceV1
        {
            SchemaVersion = DomainProvenanceV1.Version,
            SchemaId = DomainProvenanceV1.SchemaIdValue,
            SourceDomain = DataSourceDomainV1.SimulationTruth,
            ClockDomain = ClockDomainV1.Simulation,
            IsSimulated = true,
            IsReplay = false,
            SourceSystem = "hydronom-simulation",
            TruthTraceId = "truth-trace-001"
        };

        var payload = new
        {
            x = index * 0.1,
            y = Math.Sin(elapsedSec),
            z = -2.0,
            yawDeg = (index % 360) * 1.0
        };

        return TelemetryEnvelopeV1.Wrap(
            messageId: $"msg-{index:D6}",
            vehicleId: "hydronom_uuv_main_2026",
            sequence: index,
            provenance: provenance,
            domainTimestampUtc: new DateTimeOffset(ts, TimeSpan.Zero),
            payloadSchemaId: "hydronom.test_motion.v1",
            payloadSchemaVersion: 1,
            payload: payload,
            realWallClockUtc: null,
            simulationElapsedSeconds: elapsedSec);
    }

    [Fact]
    public void WriteTenThousandFrames_LosslessReadBack_Sub10MsRandomSeek_AndExports()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"hydronom-archive-test-{Guid.NewGuid():N}");
        try
        {
            var epoch = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc);
            var metadata = CreateMetadata(epoch);
            const int totalFrames = 10_000;

            RunArchiveManifestV1 manifest;
            using (var writer = new HydronomRunArchiveWriter(tempDir, metadata))
            {
                for (int i = 0; i < totalFrames; i++)
                {
                    writer.AppendTelemetry(CreateFrame(epoch, i));
                }

                writer.AppendEvent(new RunArchiveEventRecord(1, epoch.AddSeconds(1), "Lifecycle", "Info", "ARMED", "Vehicle armed"));
                writer.AppendEvent(new RunArchiveEventRecord(2, epoch.AddSeconds(50), "Safety", "Warn", "LOW_BATTERY", "SoC below 20%"));

                writer.AppendDecision(new RunArchiveDecisionRecord(1, epoch.AddSeconds(2), 1, 1, "DecisionChain", "Hold heading", true, "OK"));
                manifest = writer.Seal(epoch.AddSeconds(100));

                // Writing after Seal must be strictly rejected
                Assert.Throws<InvalidOperationException>(() => writer.AppendTelemetry(CreateFrame(epoch, totalFrames)));
            }

            Assert.Equal(totalFrames, manifest.FrameCount);
            Assert.Equal(2, manifest.EventCount);
            Assert.Equal(1, manifest.DecisionCount);
            Assert.True(manifest.IsDigestValid());

            using var reader = HydronomRunArchiveReader.Open(tempDir);
            Assert.Equal(totalFrames, reader.FrameCount);
            Assert.Equal(metadata.ProfileDigest, reader.Manifest.ProfileDigest);
            Assert.Equal(metadata.RandomSeed, reader.Manifest.RandomSeed);

            // Lossless verification of full stream count and spot checks across beginning/middle/end
            var allFrames = reader.ReadAllTelemetry().ToList();
            Assert.Equal(totalFrames, allFrames.Count);
            Assert.Equal(0, allFrames[0].Sequence);
            Assert.Equal(5000, allFrames[5000].Sequence);
            Assert.Equal(totalFrames - 1, allFrames[^1].Sequence);

            // Random Seek(DateTime utc) performance gate: < 10 ms (warm + multiple probes)
            _ = reader.Seek(epoch.AddSeconds(10)); // warm-up JIT
            var sw = Stopwatch.StartNew();
            var seekHit = reader.Seek(epoch.AddSeconds(73.45));
            sw.Stop();

            Assert.NotNull(seekHit);
            Assert.Equal(7345, seekHit!.FrameIndex);
            Assert.Equal(7345, seekHit.Envelope.Sequence);
            Assert.True(sw.Elapsed.TotalMilliseconds < 10.0, $"Random Seek(utc) took {sw.Elapsed.TotalMilliseconds:F3} ms (must be < 10 ms).");

            // Range query verification
            var slice = reader.ReadTelemetryRange(epoch.AddSeconds(10.00), epoch.AddSeconds(10.05));
            Assert.Equal(6, slice.Count);
            Assert.Equal(1000, slice[0].Sequence);
            Assert.Equal(1005, slice[^1].Sequence);

            // Events and decisions round-trip
            Assert.Equal(2, reader.ReadAllEvents().Count);
            Assert.Single(reader.ReadAllDecisions());

            // Exports: NDJSON, JSON, CSV
            var exportDir = Path.Combine(tempDir, "exports");
            var ndjsonPath = Path.Combine(exportDir, "telemetry.ndjson");
            var jsonPath = Path.Combine(exportDir, "telemetry.json");
            var csvPath = Path.Combine(exportDir, "telemetry.csv");

            RunArchiveExporter.ExportTelemetryToNdjson(reader, ndjsonPath);
            RunArchiveExporter.ExportTelemetryToJson(reader, jsonPath);
            RunArchiveExporter.ExportTelemetryToCsv(reader, csvPath);

            Assert.Equal(totalFrames, File.ReadLines(ndjsonPath).Count());
            Assert.Equal(totalFrames + 1, File.ReadLines(csvPath).Count()); // header + 10,000 rows
            using var exportedDoc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            Assert.Equal(totalFrames, exportedDoc.RootElement.GetProperty("telemetry").GetArrayLength());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TamperedStreamOrTamperedManifest_IsStrictlyRejectedOnOpen()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"hydronom-archive-tamper-{Guid.NewGuid():N}");
        try
        {
            var epoch = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc);
            using (var writer = new HydronomRunArchiveWriter(tempDir, CreateMetadata(epoch)))
            {
                for (int i = 0; i < 20; i++)
                    writer.AppendTelemetry(CreateFrame(epoch, i));
                writer.Seal();
            }

            // 1. Modify a single byte in telemetry.ndjson -> must fail SHA-256 verification
            var telemetryPath = Path.Combine(tempDir, RunArchiveManifestV1.TelemetryStreamFileName);
            byte[] originalBytes = File.ReadAllBytes(telemetryPath);
            byte[] tamperedBytes = (byte[])originalBytes.Clone();
            tamperedBytes[tamperedBytes.Length / 2] ^= 0x01;
            File.WriteAllBytes(telemetryPath, tamperedBytes);

            var exStream = Assert.Throws<InvalidDataException>(() => HydronomRunArchiveReader.Open(tempDir));
            Assert.Contains("ARCHIVE_CORRUPTION_DETECTED", exStream.Message, StringComparison.Ordinal);

            // Restore telemetry.ndjson so manifest tamper test is isolated
            File.WriteAllBytes(telemetryPath, originalBytes);

            // 2. Modify a field in manifest.json (e.g. RandomSeed) without recomputing ManifestDigestSha256
            var manifestPath = Path.Combine(tempDir, RunArchiveManifestV1.ManifestFileName);
            var manifestText = File.ReadAllText(manifestPath);
            var tamperedManifest = manifestText.Replace("20260701", "99999999", StringComparison.Ordinal);
            File.WriteAllText(manifestPath, tamperedManifest);

            var exManifest = Assert.Throws<InvalidDataException>(() => HydronomRunArchiveReader.Open(tempDir));
            Assert.Contains("ARCHIVE_MANIFEST_TAMPERED", exManifest.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BackwardTelemetryTimestamps_AreRejectedByWriter()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"hydronom-archive-order-{Guid.NewGuid():N}");
        try
        {
            var epoch = new DateTime(2026, 7, 1, 10, 0, 0, DateTimeKind.Utc);
            using var writer = new HydronomRunArchiveWriter(tempDir, CreateMetadata(epoch));
            writer.AppendTelemetry(CreateFrame(epoch, 10));
            Assert.Throws<InvalidOperationException>(() => writer.AppendTelemetry(CreateFrame(epoch, 5)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}

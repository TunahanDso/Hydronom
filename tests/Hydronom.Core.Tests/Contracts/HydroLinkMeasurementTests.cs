using System;
using Hydronom.Contracts;
using Xunit;

namespace Hydronom.Core.Tests.Contracts;

/// <summary>
/// HYD-L03 measurement &amp; sensor health payload contracts, deduplication, online-but-stale
/// distinction, and fail-closed chunked scan stream reassembly.
/// </summary>
public sealed class HydroLinkMeasurementTests
{
    [Fact]
    public void ImuGnssDepthSamples_EncodeDecodeRoundTrip_AndRejectInvalidPayloads()
    {
        var imu = new HydroLinkMeasurementV2(
            SensorId: "imu_main",
            MeasurementId: 101,
            Kind: HydroLinkMeasurementKind.Imu,
            Unit: HydroLinkMeasurementUnit.RadiansPerSecond,
            SourceDomain: DataSourceDomainV1.Physical,
            MountRevision: 3,
            LocalCaptureCounterUs: 1_500_000,
            ConvertedUtcTicks: new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc).Ticks,
            Value0: 0.01,
            Value1: -0.02,
            Value2: 0.15,
            Uncertainty0: 0.001,
            Uncertainty1: 0.001,
            Uncertainty2: 0.002,
            Quality0To100: 98);

        Span<byte> payload = stackalloc byte[HydroLinkMeasurementV2.WirePayloadLength];
        Assert.Equal(104, imu.EncodePayload(payload));

        Span<byte> frame = stackalloc byte[HydroLinkHandshakeV2.HeaderLength + 104 + 2];
        int frameLen = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.Measurement, 7, payload, frame);

        Assert.True(HydroLinkHandshakeV2.TryDecodeFrame(frame[..frameLen], out var kind, out var seq, out var decodedPayload, out var status));
        Assert.Equal(HydroLinkFrameStatus.Complete, status);
        Assert.Equal(HydroLinkV2Kind.Measurement, kind);
        Assert.Equal(7u, seq);

        Assert.True(HydroLinkMeasurementV2.TryDecodePayload(decodedPayload, out var decoded));
        Assert.Equal(imu, decoded);

        // Negative checks: NaN value, negative uncertainty, quality > 100
        Assert.False((imu with { Value0 = double.NaN }).IsValid());
        Assert.False((imu with { Uncertainty1 = -0.1 }).IsValid());
        Assert.False((imu with { Quality0To100 = 101 }).IsValid());
        Assert.False((imu with { MeasurementId = 0 }).IsValid());
    }

    [Fact]
    public void Deduplicator_PreventsSameMeasurementFromEnteringFusionTwice()
    {
        var dedup = new HydroLinkMeasurementDeduplicator();
        var gnss1 = new HydroLinkMeasurementV2(
            "gnss_main", 50, HydroLinkMeasurementKind.Gnss, HydroLinkMeasurementUnit.Meters,
            DataSourceDomainV1.SimulationEstimated, 1, 2_000_000, 0, 10.0, 20.0, 0.0, 0.5, 0.5, 1.0, 90);

        Assert.Equal(MeasurementIngestionStatus.Accepted, dedup.TryAdmit(gnss1));

        // Exact duplicate measurement ID rejected
        Assert.Equal(MeasurementIngestionStatus.RejectedDuplicateOrStaleId, dedup.TryAdmit(gnss1));

        // Older measurement ID rejected
        Assert.Equal(MeasurementIngestionStatus.RejectedDuplicateOrStaleId, dedup.TryAdmit(gnss1 with { MeasurementId = 49, LocalCaptureCounterUs = 2_100_000 }));

        // Regressing local capture counter rejected even with newer ID
        Assert.Equal(MeasurementIngestionStatus.RejectedCaptureCounterRegressed, dedup.TryAdmit(gnss1 with { MeasurementId = 51, LocalCaptureCounterUs = 1_900_000 }));

        // Fresh newer measurement accepted
        Assert.Equal(MeasurementIngestionStatus.Accepted, dedup.TryAdmit(gnss1 with { MeasurementId = 51, LocalCaptureCounterUs = 2_100_000 }));
    }

    [Fact]
    public void SensorHealth_ExplicitlyRepresentsOnlineButStaleState()
    {
        // Sensor link is online, last valid capture was 500 ms ago, freshness budget is 200 ms -> OnlineStale
        var stale = HydroLinkSensorHealthV2.Evaluate(
            sensorId: "depth_bar30",
            isOnline: true,
            nowCaptureCounterUs: 1_500_000,
            lastValidCaptureCounterUs: 1_000_000,
            maxFreshAgeUs: 200_000,
            mountRevision: 2);

        Assert.True(stale.IsOnline);
        Assert.False(stale.IsMeasurementFresh);
        Assert.Equal(HydroLinkSensorOperationalHealth.OnlineStale, stale.OperationalHealth);
        Assert.Equal(500_000UL, stale.MeasurementAgeUs);

        // Within freshness budget -> OnlineFresh
        var fresh = HydroLinkSensorHealthV2.Evaluate(
            sensorId: "depth_bar30",
            isOnline: true,
            nowCaptureCounterUs: 1_150_000,
            lastValidCaptureCounterUs: 1_000_000,
            maxFreshAgeUs: 200_000,
            mountRevision: 2);

        Assert.True(fresh.IsOnline);
        Assert.True(fresh.IsMeasurementFresh);
        Assert.Equal(HydroLinkSensorOperationalHealth.OnlineFresh, fresh.OperationalHealth);
    }

    [Fact]
    public void PartialScanIsNeverValid_OnlyCompleteCrcVerifiedScanEmitsPayload()
    {
        var assembler = new HydroLinkScanStreamAssembler();
        byte[] fullScan = new byte[] { 10, 20, 30, 40, 50, 60, 70, 80, 90 };
        ushort crc = HydroLinkCompatibility.Crc16CcittFalse(fullScan);

        // Chunk 0 of 3 -> Incomplete (NEVER valid!)
        var r0 = assembler.IngestChunk(new HydroLinkScanChunkV2("lidar_2d", 10, 0, 3, 1, 1000, crc, fullScan[0..3]));
        Assert.Equal(ScanAssemblyStatus.Incomplete, r0.Status);
        Assert.Null(r0.CompleteScanBytes);

        // Duplicate chunk 0 -> RejectedDuplicateChunk
        var dup = assembler.IngestChunk(new HydroLinkScanChunkV2("lidar_2d", 10, 0, 3, 1, 1000, crc, fullScan[0..3]));
        Assert.Equal(ScanAssemblyStatus.RejectedDuplicateChunk, dup.Status);
        Assert.Null(dup.CompleteScanBytes);

        // Chunk 2 of 3 (out of order arrival allowed, still Incomplete!)
        var r2 = assembler.IngestChunk(new HydroLinkScanChunkV2("lidar_2d", 10, 2, 3, 1, 1000, crc, fullScan[6..9]));
        Assert.Equal(ScanAssemblyStatus.Incomplete, r2.Status);
        Assert.Null(r2.CompleteScanBytes);

        // Chunk 1 of 3 completes scan -> Complete with exact bytes
        var r1 = assembler.IngestChunk(new HydroLinkScanChunkV2("lidar_2d", 10, 1, 3, 1, 1000, crc, fullScan[3..6]));
        Assert.Equal(ScanAssemblyStatus.Complete, r1.Status);
        Assert.Equal(fullScan, r1.CompleteScanBytes);

        // Corrupted scan CRC must be rejected even when all chunks arrive
        var badChunk0 = assembler.IngestChunk(new HydroLinkScanChunkV2("lidar_2d", 11, 0, 2, 1, 2000, (ushort)(crc ^ 0xFFFF), fullScan[0..4]));
        Assert.Equal(ScanAssemblyStatus.Incomplete, badChunk0.Status);
        var badChunk1 = assembler.IngestChunk(new HydroLinkScanChunkV2("lidar_2d", 11, 1, 2, 1, 2000, (ushort)(crc ^ 0xFFFF), fullScan[4..9]));
        Assert.Equal(ScanAssemblyStatus.RejectedCrcMismatch, badChunk1.Status);
        Assert.Null(badChunk1.CompleteScanBytes);
    }
}

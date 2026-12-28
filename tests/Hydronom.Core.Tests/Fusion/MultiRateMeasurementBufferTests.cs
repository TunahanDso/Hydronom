using System;
using System.Linq;
using Hydronom.Core.Fusion.Estimation;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Xunit;

namespace Hydronom.Core.Tests.Fusion;

public sealed class MultiRateMeasurementBufferTests
{
    private static readonly DateTime EpochUtc = new(2026, 9, 6, 9, 0, 0, DateTimeKind.Utc);

    private static SensorSample MakeSample(
        string sensorId,
        SensorDataKind kind,
        long seq,
        DateTime captureUtc,
        DateTime arrivalUtc,
        string calId = "cal-v1")
    {
        var id = SensorIdentity.Create(sensorId, $"sim_{sensorId}", kind, "base_link", sensorId);
        var src = SensorSourceInfo.Sim($"sim_{sensorId}");
        var timing = SensorTiming.FromCapture(captureUtc, arrivalUtc, arrivalUtc, 50.0, 50.0);
        var q = SensorQuality.Good(SensorBackendKind.Sim, "sim", simulated: true, confidence: 0.9);
        object data = kind switch
        {
            SensorDataKind.Imu => new ImuSampleData(0, 0, 9.81, 0, 0, 0.01, null, null, null, null, 0, 0, 10),
            SensorDataKind.Gps => new GpsSampleData(41, 29, 0, 1.0, 2.0, 0.0, 0.5, 10, 0.8, 3, 12),
            SensorDataKind.Depth => new DepthSampleData(1.5, 115_000, 18, null, true),
            _ => throw new NotSupportedException()
        };
        return SensorSample.Create(id, src, seq, kind, data, q, timing, calId, $"{sensorId}-{seq}");
    }

    [Fact]
    public void HydP01_DeduplicatesAndOrdersMultiRateOutOfOrderSamples_ConsumesEachOnce_AndExpiresHeldValues()
    {
        var buffer = new MultiRateMeasurementBuffer(lateAcceptanceWindowMs: 200.0, maxHoldAgeMs: 500.0);

        // Ingest IMU (t=100ms), GPS (t=50ms, arrived out-of-order at t=110ms), Depth (t=80ms, arrived at t=115ms)
        var imu1 = MakeSample("imu0", SensorDataKind.Imu, 1, EpochUtc.AddMilliseconds(100), EpochUtc.AddMilliseconds(102));
        var gps1 = MakeSample("gps0", SensorDataKind.Gps, 1, EpochUtc.AddMilliseconds(50), EpochUtc.AddMilliseconds(110));
        var depth1 = MakeSample("depth0", SensorDataKind.Depth, 1, EpochUtc.AddMilliseconds(80), EpochUtc.AddMilliseconds(115));

        Assert.Equal(MultiRateIngestDisposition.Accepted, buffer.Ingest(imu1, EpochUtc.AddMilliseconds(102)).Disposition);
        Assert.Equal(MultiRateIngestDisposition.Accepted, buffer.Ingest(gps1, EpochUtc.AddMilliseconds(110)).Disposition);
        Assert.Equal(MultiRateIngestDisposition.Accepted, buffer.Ingest(depth1, EpochUtc.AddMilliseconds(115)).Disposition);

        // Duplicate delivery of GPS & IMU -> MUST be rejected!
        Assert.Equal(MultiRateIngestDisposition.RejectedDuplicate, buffer.Ingest(gps1, EpochUtc.AddMilliseconds(116)).Disposition);
        Assert.Equal(MultiRateIngestDisposition.RejectedDuplicate, buffer.Ingest(imu1, EpochUtc.AddMilliseconds(117)).Disposition);

        // Very late sample outside 200ms late-acceptance window (watermark is 100ms, sample is at -250ms) -> rejected!
        var tooLate = MakeSample("gps0", SensorDataKind.Gps, 99, EpochUtc.AddMilliseconds(-250), EpochUtc.AddMilliseconds(118));
        Assert.Equal(MultiRateIngestDisposition.RejectedLateOutsideWindow, buffer.Ingest(tooLate, EpochUtc.AddMilliseconds(118)).Disposition);

        // Consume cohort -> strictly ordered by CaptureUtc: gps(50ms), depth(80ms), imu(100ms), each consumed once!
        var cohort1 = buffer.ConsumeCohort(EpochUtc.AddMilliseconds(120));
        Assert.Equal(3, cohort1.NewlyConsumedOrdered.Count);
        Assert.Equal(new[] { SensorDataKind.Gps, SensorDataKind.Depth, SensorDataKind.Imu },
            cohort1.NewlyConsumedOrdered.Select(s => s.DataKind).ToArray());
        Assert.Equal(2, cohort1.DuplicateRejectedCount);
        Assert.Equal(1, cohort1.LateRejectedCount);

        // Next tick with only fresh IMU -> GPS & Depth are HeldWithinTtl (still < 500ms old)
        var imu2 = MakeSample("imu0", SensorDataKind.Imu, 2, EpochUtc.AddMilliseconds(300), EpochUtc.AddMilliseconds(302));
        Assert.Equal(MultiRateIngestDisposition.Accepted, buffer.Ingest(imu2, EpochUtc.AddMilliseconds(302)).Disposition);
        var cohort2 = buffer.ConsumeCohort(EpochUtc.AddMilliseconds(310));
        Assert.Single(cohort2.NewlyConsumedOrdered); // Previous 3 samples NEVER re-consumed!
        Assert.Equal(HeldModalityStatus.FreshMeasured, cohort2.Modalities[SensorDataKind.Imu].Status);
        Assert.Equal(HeldModalityStatus.HeldWithinTtl, cohort2.Modalities[SensorDataKind.Gps].Status);
        Assert.NotNull(cohort2.Modalities[SensorDataKind.Gps].Sample);

        // Advance past 500ms hold TTL without new GPS/Depth -> held values MUST appear ExpiredMissing with null Sample!
        var cohort3 = buffer.ConsumeCohort(EpochUtc.AddMilliseconds(700));
        Assert.Equal(HeldModalityStatus.ExpiredMissing, cohort3.Modalities[SensorDataKind.Gps].Status);
        Assert.Null(cohort3.Modalities[SensorDataKind.Gps].Sample);
        Assert.Equal(HeldModalityStatus.ExpiredMissing, cohort3.Modalities[SensorDataKind.Depth].Status);
        Assert.Null(cohort3.Modalities[SensorDataKind.Depth].Sample);
    }

    [Fact]
    public void HydP01_CalibrationChange_ImmediatelyInvalidatesPriorBufferedAndHeldHistory()
    {
        var buffer = new MultiRateMeasurementBuffer(lateAcceptanceWindowMs: 250.0, maxHoldAgeMs: 1000.0);

        var gpsOld = MakeSample("gps0", SensorDataKind.Gps, 1, EpochUtc.AddMilliseconds(100), EpochUtc.AddMilliseconds(105), calId: "cal-v1");
        Assert.Equal(MultiRateIngestDisposition.Accepted, buffer.Ingest(gpsOld, EpochUtc.AddMilliseconds(105)).Disposition);
        buffer.ConsumeCohort(EpochUtc.AddMilliseconds(110));

        // Buffer another cal-v1 sample (pending) then receive a cal-v2 sample -> pending old sample & held history invalidated!
        var gpsOldPending = MakeSample("gps0", SensorDataKind.Gps, 2, EpochUtc.AddMilliseconds(150), EpochUtc.AddMilliseconds(155), calId: "cal-v1");
        buffer.Ingest(gpsOldPending, EpochUtc.AddMilliseconds(155));

        var gpsNewCal = MakeSample("gps0", SensorDataKind.Gps, 3, EpochUtc.AddMilliseconds(200), EpochUtc.AddMilliseconds(205), calId: "cal-v2");
        var res = buffer.Ingest(gpsNewCal, EpochUtc.AddMilliseconds(205));
        Assert.Equal(MultiRateIngestDisposition.AcceptedWithCalibrationReset, res.Disposition);

        var cohort = buffer.ConsumeCohort(EpochUtc.AddMilliseconds(210));
        Assert.Single(cohort.NewlyConsumedOrdered); // gpsOldPending was purged on calibration reset!
        Assert.Equal("cal-v2", cohort.NewlyConsumedOrdered[0].CalibrationId);
        Assert.Equal(1, cohort.CalibrationResetCount);
    }
}

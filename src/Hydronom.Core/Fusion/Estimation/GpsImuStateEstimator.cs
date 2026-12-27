using Hydronom.Core.Fusion.Diagnostics;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Fusion.Quality;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.State.Models;

namespace Hydronom.Core.Fusion.Estimation;

/// <summary>
/// Başlangıç seviyesi GPS + IMU tabanlı state estimator.
/// GPS lokal X/Y/Z ve hız/course bilgisini, IMU attitude/yaw-rate bilgisiyle birleştirir.
/// </summary>
public sealed class GpsImuStateEstimator : StateEstimator
{
    public GpsImuStateEstimator()
        : base("gps_imu_state_estimator")
    {
    }

    public override FusedState? Fuse(
        IReadOnlyList<SensorSample> samples,
        FusionContext context)
    {
        var safeContext = context.Sanitized();
        var input = samples ?? Array.Empty<SensorSample>();
        var used = FusionSampleCohort.Select(input, safeContext, includeDepth: false);
        var gpsSample = used.FirstOrDefault(x => x.DataKind == SensorDataKind.Gps);
        if (gpsSample.Data is not GpsSampleData gps)
        {
            LastDiagnostics = BuildDiagnostics(input, Array.Empty<SensorSample>(),
                FusionSampleCohort.Rejected(input, Array.Empty<SensorSample>()), 0, false,
                "GPS required in the latest coherent cohort.", safeContext.TimestampUtc);
            return null;
        }

        var hasImu = used.Any(x => x.DataKind == SensorDataKind.Imu);
        var rejected = FusionSampleCohort.Rejected(input, used);
        var confidence = ComputeConfidence(gps, hasImu);
        var fused = FusionEstimateBuilder.Build(used, safeContext, null, confidence, rejected.Length,
            hasImu ? "GPS local position + IMU attitude fusion." : "GPS local position fusion without IMU.");
        if (!fused.IsValid)
        {
            LastDiagnostics = BuildDiagnostics(input, Array.Empty<SensorSample>(),
                FusionSampleCohort.Rejected(input, Array.Empty<SensorSample>()), 0, false, "Invalid fusion result.", safeContext.TimestampUtc);
            return null;
        }

        LastDiagnostics = BuildDiagnostics(input, used, rejected, confidence, true, fused.Quality.Summary, safeContext.TimestampUtc)
            with { TemporalEvidence = fused.TemporalEvidence };
        return fused;
    }

    private FusionDiagnostics BuildDiagnostics(
        IReadOnlyList<SensorSample> input,
        IReadOnlyList<SensorSample> used,
        IReadOnlyList<string> rejected,
        double confidence,
        bool produced,
        string summary,
        DateTime timestampUtc)
    {
        return new FusionDiagnostics(
            FusionEngineName: Name,
            TimestampUtc: timestampUtc == default ? DateTime.UtcNow : timestampUtc,
            InputSampleCount: input.Count,
            UsedSampleCount: used.Count,
            RejectedSampleCount: rejected.Count,
            UsedSensorIds: used
                .Select(x => x.Sensor.SensorId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            RejectedSampleIds: rejected,
            Confidence: confidence,
            ProducedCandidate: produced,
            Summary: summary
        ).Sanitized();
    }

    private static double ComputeConfidence(GpsSampleData gps, bool hasImu)
    {
        var gpsConfidence = 0.65;

        if (gps.Hdop.HasValue)
        {
            gpsConfidence = gps.Hdop.Value switch
            {
                <= 0.0 => 0.20,
                <= 0.8 => 0.95,
                <= 1.5 => 0.85,
                <= 2.5 => 0.70,
                <= 5.0 => 0.45,
                _ => 0.25
            };
        }

        if (gps.FixType <= 0)
        {
            gpsConfidence *= 0.35;
        }

        if (gps.Satellites < 4)
        {
            gpsConfidence *= 0.60;
        }

        if (hasImu)
        {
            gpsConfidence += 0.10;
        }

        return Clamp01(gpsConfidence);
    }

    private static double Clamp01(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0.0;
        }

        if (value < 0.0)
        {
            return 0.0;
        }

        if (value > 1.0)
        {
            return 1.0;
        }

        return value;
    }
}
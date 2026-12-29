using Hydronom.Core.Fusion.Diagnostics;
using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Fusion.Quality;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Dvl.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;
using Hydronom.Core.State.Models;

namespace Hydronom.Core.Fusion.Estimation;

/// <summary>
/// Capability Driven State Estimation.
/// 
/// Bu estimator sensör isimlerine değil, eldeki kullanılabilir bilgiye ve capability fikrine göre
/// en iyi state tahminini üretmeye çalışır.
/// 
/// Temel prensip:
/// State sahibi sensör değildir; Hydronom'dur.
/// Sensörler yalnızca state üretimini besleyen kaynaklardır.
/// </summary>
public sealed class CapabilityDrivenStateEstimator : StateEstimator
{
    private FusedState? _lastEstimate;
    private DateTime _fusedUtc;

    /// <summary>Navigation by bottom track. Null until the vehicle delivers a DVL measurement.</summary>
    public HorizontalDeadReckoning? DeadReckoning { get; private set; }

    /// <summary>Corrects the bottom-track navigation with a position that somebody else measured. A vehicle without a DVL has nothing to correct.</summary>
    public PositionFixResult ApplyExternalFix(ExternalPositionFix fix) =>
        DeadReckoning?.Correct(fix) ?? new(false, 0, 0, 0, "NO_BOTTOM_TRACK_NAVIGATION");

    public CapabilityDrivenStateEstimator()
        : base("capability_driven_state_estimator")
    {
    }

    public override FusedState? Fuse(
        IReadOnlyList<SensorSample> samples,
        FusionContext context)
    {
        var safeContext = context.Sanitized();
        var input = samples ?? Array.Empty<SensorSample>();
        var used = FusionSampleCohort.Select(input, safeContext, includeDepth: true);

        if (_lastEstimate is { } cached &&
            (cached.VehicleId != safeContext.VehicleId || cached.FrameId != safeContext.FrameId ||
             (used.Length > 0 && cached.TemporalEvidence?.Domain != FusionSampleCohort.Domain(used[0]))))
            _lastEstimate = null;

        if (used.Length == 0 || (_lastEstimate is { } last && used.Max(x => x.TimestampUtc) < last.TimestampUtc))
        {
            LastDiagnostics = BuildDiagnostics(input, Array.Empty<SensorSample>(),
                FusionSampleCohort.Rejected(input, Array.Empty<SensorSample>()), 0, false,
                "CDSE no coherent or monotonic sample cohort.", safeContext.TimestampUtc);
            return null;
        }

        var gpsSample = used.FirstOrDefault(x => x.DataKind == SensorDataKind.Gps);
        var imuSample = used.FirstOrDefault(x => x.DataKind == SensorDataKind.Imu);
        var depthSample = used.FirstOrDefault(x => x.DataKind == SensorDataKind.Depth);
        var hasGps = gpsSample.Data is GpsSampleData;
        var hasImu = imuSample.Data is ImuSampleData;
        var hasDepth = depthSample.Data is DepthSampleData;
        var gps = hasGps ? (GpsSampleData)gpsSample.Data! : GpsSampleData.Empty;

        var end = used.Max(x => x.TimestampUtc);
        if (used.FirstOrDefault(x => x.DataKind == SensorDataKind.Dvl) is { Data: DvlSampleData velocity } dvlSample)
            (DeadReckoning ??= new()).SetVelocity(dvlSample, velocity);
        // The same cohort read twice must not move the vehicle twice.
        var reckoning = end > _fusedUtc ? DeadReckoning : null;
        _fusedUtc = end;
        var hasHeldXY = _lastEstimate?.TemporalEvidence is { } previousEvidence &&
            previousEvidence.Domain == FusionSampleCohort.Domain(used[0]) &&
            previousEvidence.HorizontalPosition.Hold(safeContext, end).Mode == FusionComponentMode.Held;
        var confidence = ComputeConfidence(gps, imuSample, depthSample, hasGps, hasImu, hasDepth, hasHeldXY);
        var rejected = FusionSampleCohort.Rejected(input, used);
        var summary = BuildModeSummary(hasGps, hasImu, hasDepth, hasHeldXY);
        var fused = FusionEstimateBuilder.Build(used, safeContext, _lastEstimate, confidence, rejected.Length, summary, reckoning);

        if (!fused.IsValid)
        {
            LastDiagnostics = BuildDiagnostics(input, Array.Empty<SensorSample>(),
                FusionSampleCohort.Rejected(input, Array.Empty<SensorSample>()), 0, false, "CDSE invalid result.", safeContext.TimestampUtc);
            return null;
        }
        // Repeated observations cannot replace estimator history or advance capture time.
        if (_lastEstimate is null || fused.TimestampUtc > _lastEstimate.Value.TimestampUtc)
            _lastEstimate = fused;

        LastDiagnostics = BuildDiagnostics(input, used, rejected, confidence, true, fused.Quality.Summary, safeContext.TimestampUtc)
            with { TemporalEvidence = fused.TemporalEvidence };
        return fused;
    }

    private static double ComputeConfidence(
        GpsSampleData gps,
        SensorSample imuSample,
        SensorSample depthSample,
        bool hasGps,
        bool hasImu,
        bool hasDepth,
        bool hasLastEstimate)
    {
        var confidence = 0.0;

        if (hasGps)
        {
            var gpsConfidence = 0.55;

            if (gps.Hdop.HasValue)
            {
                gpsConfidence = gps.Hdop.Value switch
                {
                    <= 0.0 => 0.12,
                    <= 0.8 => 0.62,
                    <= 1.5 => 0.56,
                    <= 2.5 => 0.46,
                    <= 5.0 => 0.30,
                    _ => 0.18
                };
            }

            if (gps.FixType <= 0)
            {
                gpsConfidence *= 0.35;
            }

            if (gps.Satellites > 0 && gps.Satellites < 4)
            {
                gpsConfidence *= 0.60;
            }

            confidence += gpsConfidence;
        }

        if (hasImu)
        {
            confidence += 0.24 * imuSample.Quality.Confidence;
        }

        if (hasDepth)
        {
            confidence += 0.18 * depthSample.Quality.Confidence;
        }

        if (!hasGps && hasLastEstimate)
        {
            confidence += 0.08;
        }

        if (!hasGps && hasImu && hasDepth)
        {
            confidence += 0.08;
        }

        if (!hasGps && (hasImu || hasDepth))
        {
            confidence = Math.Min(confidence, 0.48);
        }

        return Clamp01(confidence);
    }

    private static string BuildModeSummary(
        bool hasGps,
        bool hasImu,
        bool hasDepth,
        bool hasLastEstimate)
    {
        var parts = new List<string>
        {
            "CDSE"
        };

        parts.Add(hasGps ? "gps=ok" : "gps=missing");
        parts.Add(hasImu ? "imu=ok" : "imu=missing");
        parts.Add(hasDepth ? "depth=ok" : "depth=missing");

        if (!hasGps)
        {
            parts.Add(hasLastEstimate ? "xy=held_from_last_estimate" : "xy=unavailable_placeholder");
            parts.Add("mode=degraded_estimated");
        }
        else
        {
            parts.Add("mode=measured_estimated");
        }

        return string.Join("; ", parts);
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

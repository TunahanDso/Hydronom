using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Depth.Models;
using Hydronom.Core.Sensors.Dvl.Models;
using Hydronom.Core.Sensors.Encoder.Models;
using Hydronom.Core.Sensors.Gps.Models;
using Hydronom.Core.Sensors.Imu.Models;

namespace Hydronom.Core.Fusion.Estimation;

/// <summary>Deterministic one-observation-per-kind cohort. No implicit truth-frame or source-domain mixing.</summary>
internal static class FusionSampleCohort
{
    public static FusionInputDomain Domain(SensorSample sample) =>
        sample.SimulationProvenance.HasValue ? FusionInputDomain.SimulationTruth :
        sample.Source.Simulated ? FusionInputDomain.ProceduralSimulation :
        sample.Source.Replay ? FusionInputDomain.Replay :
        sample.Source.External ? FusionInputDomain.External : FusionInputDomain.Physical;

    public static SensorSample[] Select(IReadOnlyList<SensorSample> input, FusionContext context, bool includeDepth)
    {
        if (!context.IsValid) return Array.Empty<SensorSample>();

        var duplicateIds = input.GroupBy(x => x.SampleId, StringComparer.Ordinal)
            .Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        var candidates = input.Where(x => Eligible(x, context, includeDepth) && !duplicateIds.Contains(x.SampleId))
            .OrderByDescending(x => x.TimestampUtc)
            .ThenByDescending(x => x.Quality.Confidence)
            .ThenBy(x => x.SampleId, StringComparer.Ordinal).ToArray();

        if (candidates.Length == 0) return candidates;

        // If truth evidence exists, never displace it with unproven synthetic input.
        var anchor = candidates.FirstOrDefault(x => x.SimulationProvenance.HasValue);
        if (!anchor.SimulationProvenance.HasValue) anchor = candidates[0];
        var domain = Domain(anchor);
        return candidates.Where(x => Domain(x) == domain && SameCohort(anchor, x, context))
            .GroupBy(x => x.DataKind).Select(x => x.First()).ToArray();
    }

    public static string[] Rejected(IReadOnlyList<SensorSample> input, IReadOnlyList<SensorSample> used)
    {
        var ids = used.Select(x => x.SampleId).ToHashSet(StringComparer.Ordinal);
        return input.Where(x => !ids.Contains(x.SampleId))
            .Select(x => string.IsNullOrWhiteSpace(x.SampleId) ? "<missing-sample-id>" : x.SampleId).ToArray();
    }

    private static bool SameCohort(SensorSample anchor, SensorSample sample, FusionContext context)
    {
        if (anchor.SimulationProvenance is { } a)
            return sample.SimulationProvenance is { } b && a.TruthSampleUtc == b.TruthSampleUtc &&
                string.Equals(a.TruthTraceId, b.TruthTraceId, StringComparison.Ordinal);
        return Math.Abs((anchor.TimestampUtc - sample.TimestampUtc).TotalMilliseconds) <=
            Math.Min(context.MaxSampleAgeMs, context.MaxInterSampleSkewMs);
    }

    private static bool Eligible(SensorSample sample, FusionContext context, bool includeDepth)
    {
        if (!sample.IsValid || sample.IsStale(context.MaxSampleAgeMs, context.TimestampUtc) ||
            !sample.MatchesSimulationContext(context.VehicleId, context.FrameId) ||
            (sample.Source.Simulated != sample.Quality.Simulated) ||
            string.IsNullOrWhiteSpace(sample.SampleId) || string.IsNullOrWhiteSpace(sample.Sensor.SensorId) ||
            string.IsNullOrWhiteSpace(sample.Sensor.SourceId) || sample.Sensor.DataKind != sample.DataKind ||
            !double.IsFinite(sample.Quality.Confidence) || sample.Quality.Confidence is <= 0 or > 1 ||
            (sample.Source.Simulated && string.Equals(sample.Source.Endpoint, "physics_truth", StringComparison.Ordinal) &&
             !sample.SimulationProvenance.HasValue))
            return false;

        return (sample.DataKind, sample.Data) switch
        {
            (SensorDataKind.Gps, GpsSampleData gps) => gps.IsFinite && gps.HasLocalPosition &&
                gps.SpeedMps is not < 0 && gps.Hdop is not < 0,
            (SensorDataKind.Imu, ImuSampleData imu) => imu.IsFinite &&
                double.IsFinite(imu.GxRadSec * (180.0 / Math.PI)) &&
                double.IsFinite(imu.GyRadSec * (180.0 / Math.PI)) &&
                double.IsFinite(imu.GzRadSec * (180.0 / Math.PI)),
            (SensorDataKind.Depth, DepthSampleData depth) => includeDepth && depth.Valid && depth.IsFinite &&
                depth.DepthMeters >= 0,
            (SensorDataKind.Dvl, DvlSampleData dvl) => includeDepth && dvl.IsFinite && dvl.BottomLock,
            (SensorDataKind.WheelEncoder or SensorDataKind.Encoder, EncoderSampleData enc) => includeDepth && (enc.VelocityRadSec.HasValue || enc.Rpm.HasValue),
            _ => false
        };
    }
}

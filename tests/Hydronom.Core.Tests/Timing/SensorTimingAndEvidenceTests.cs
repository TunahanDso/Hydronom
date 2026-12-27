using Hydronom.Core.Fusion.Models;
using Hydronom.Core.Sensors.Common.Models;
using Hydronom.Core.Sensors.Common.Quality;
using Hydronom.Core.Sensors.Common.Timing;
using Xunit;

namespace Hydronom.Core.Tests.Timing;

public sealed class SensorTimingAndEvidenceTests
{
    private static readonly DateTime BaseUtc = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SensorTiming_OrderedUtcIsValidAndUnorderedIsNeverSilentlyRestamped()
    {
        var ordered = SensorTiming.FromCapture(
            captureUtc: BaseUtc,
            receiveUtc: BaseUtc.AddMilliseconds(5),
            publishUtc: BaseUtc.AddMilliseconds(8),
            targetRateHz: 50.0,
            effectiveRateHz: 49.5);

        Assert.True(ordered.HasOrderedUtc);
        Assert.Equal(8.0, ordered.CaptureAgeMs, 9);
        Assert.Equal(3.0, ordered.ReceiveToPublishMs, 9);

        var outOfOrder = SensorTiming.FromCapture(
            captureUtc: BaseUtc.AddMilliseconds(10),
            receiveUtc: BaseUtc,
            publishUtc: BaseUtc.AddMilliseconds(5));

        Assert.False(outOfOrder.HasOrderedUtc);
        Assert.Equal(BaseUtc.AddMilliseconds(10), outOfOrder.CaptureUtc);
        Assert.Equal(BaseUtc, outOfOrder.ReceiveUtc);

        var unspecified = SensorTiming.FromCapture(
            captureUtc: new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Unspecified),
            receiveUtc: BaseUtc,
            publishUtc: BaseUtc);
        Assert.False(unspecified.HasOrderedUtc);
    }

    [Fact]
    public void SensorSample_ValidatesProvenanceCoherenceAndStalenessBoundaries()
    {
        var identity = SensorIdentity.Create("gps0", "gps0", SensorDataKind.Gps, "gps_link");
        var timing = SensorTiming.FromCapture(BaseUtc, BaseUtc.AddMilliseconds(2), BaseUtc.AddMilliseconds(4));
        var provenance = new SimObservationProvenance(
            VehicleId: "hydronom-uuv-main",
            TruthFrameId: "map",
            TruthTraceId: "truth-001",
            TruthSampleUtc: BaseUtc);

        var validSimSample = SensorSample.Create(
            sensor: identity,
            source: SensorSourceInfo.Sim("sim_gps"),
            sequence: 1,
            dataKind: SensorDataKind.Gps,
            data: new object(),
            quality: SensorQuality.Good(SensorBackendKind.Sim, "sim_gps", simulated: true),
            timing: timing) with
        {
            SimulationProvenance = provenance
        };

        Assert.True(validSimSample.IsValid);
        Assert.True(validSimSample.MatchesSimulationContext("hydronom-uuv-main", "map"));
        Assert.False(validSimSample.MatchesSimulationContext("other-vehicle", "map"));
        Assert.False(validSimSample.MatchesSimulationContext("hydronom-uuv-main", "odom"));

        // Fresh at +100ms for 500ms budget; stale at +501ms; future publish relative to utcNow is stale.
        Assert.False(validSimSample.IsStale(500.0, BaseUtc.AddMilliseconds(100)));
        Assert.True(validSimSample.IsStale(500.0, BaseUtc.AddMilliseconds(501)));
        Assert.True(validSimSample.IsStale(500.0, BaseUtc.AddMilliseconds(1)));
        Assert.True(validSimSample.IsStale(double.NaN, BaseUtc.AddMilliseconds(100)));
        Assert.True(validSimSample.IsStale(0.0, BaseUtc.AddMilliseconds(100)));

        // Non-simulated source carrying SimulationProvenance must be invalid.
        var inconsistentReal = validSimSample with
        {
            Source = SensorSourceInfo.Real(SensorBackendKind.Serial, "real_gps", "serial", "COM3")
        };
        Assert.False(inconsistentReal.IsValid);

        // TimestampUtc mismatch with Timing.CaptureUtc must be invalid.
        var restamped = validSimSample with { TimestampUtc = BaseUtc.AddMilliseconds(1) };
        Assert.False(restamped.IsValid);
    }

    [Fact]
    public void FusionTemporalEvidence_EnforcesDomainTruthTraceAndComponentOrdering()
    {
        var gpsCapture = BaseUtc;
        var imuCapture = BaseUtc.AddMilliseconds(10);
        var evaluated = BaseUtc.AddMilliseconds(15);

        var gpsObs = new FusionObservation("s-gps", "gps0", "gps0", SensorDataKind.Gps, gpsCapture, "truth-1");
        var imuObs = new FusionObservation("s-imu", "imu0", "imu0", SensorDataKind.Imu, imuCapture, "truth-2");

        var validTruthEvidence = new FusionTemporalEvidence(
            Domain: FusionInputDomain.SimulationTruth,
            EvaluatedUtc: evaluated,
            CohortStartUtc: gpsCapture,
            CohortEndUtc: imuCapture,
            HorizontalPosition: new FusionComponentEvidence(FusionComponentMode.Measured, gpsObs),
            VerticalPosition: default,
            Yaw: new FusionComponentEvidence(FusionComponentMode.Measured, imuObs),
            Roll: new FusionComponentEvidence(FusionComponentMode.Measured, imuObs),
            Pitch: new FusionComponentEvidence(FusionComponentMode.Measured, imuObs),
            HorizontalVelocity: default,
            VerticalVelocity: default,
            AngularVelocity: new FusionComponentEvidence(FusionComponentMode.Measured, imuObs));

        Assert.True(validTruthEvidence.IsValidFor(imuCapture));
        Assert.Equal(gpsCapture, validTruthEvidence.OldestObservationUtc);
        Assert.Equal(15.0, validTruthEvidence.AgeMsAt(evaluated), 9);

        // Wrong candidate timestamp or unknown domain must be rejected.
        Assert.False(validTruthEvidence.IsValidFor(gpsCapture));
        Assert.False((validTruthEvidence with { Domain = FusionInputDomain.Unknown }).IsValidFor(imuCapture));

        // Physical domain cannot carry SimulationTruth trace IDs.
        Assert.False((validTruthEvidence with { Domain = FusionInputDomain.Physical }).IsValidFor(imuCapture));

        // SimulationTruth domain cannot accept missing TruthTraceId.
        var missingTraceObs = gpsObs with { TruthTraceId = null };
        var missingTrace = validTruthEvidence with
        {
            HorizontalPosition = new FusionComponentEvidence(FusionComponentMode.Measured, missingTraceObs)
        };
        Assert.False(missingTrace.IsValidFor(imuCapture));

        // All-unavailable evidence must be rejected.
        var allUnavailable = new FusionTemporalEvidence(
            Domain: FusionInputDomain.Physical,
            EvaluatedUtc: evaluated,
            CohortStartUtc: gpsCapture,
            CohortEndUtc: imuCapture,
            HorizontalPosition: default,
            VerticalPosition: default,
            Yaw: default,
            Roll: default,
            Pitch: default,
            HorizontalVelocity: default,
            VerticalVelocity: default,
            AngularVelocity: default);
        Assert.False(allUnavailable.IsValidFor(imuCapture));
    }
}

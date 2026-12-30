using System;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Observations;
using Hydronom.Core.Perception.Tracking;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Hardware;
using Xunit;

namespace Hydronom.Core.Tests;

/// <summary>
/// P13 Sections 10 &amp; 11:
/// Common PerceptionObservation validation + MultiVehicleObjectTracker cross-vehicle association,
/// strict anti-echo confidence guard, conflicting classes, velocity prediction, lost &amp; reacquired lifecycle.
/// </summary>
public sealed class P13ObservationAndMultiVehicleTrackingTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);

    private static PerceptionObservation MakeObs(
        string id,
        string vehicleId,
        string sensorId,
        string sensorType,
        DateTime captureUtc,
        Vec3 pos,
        WorldSarObjectCategory cls = WorldSarObjectCategory.Human,
        double unc = 1.5,
        double conf = 0.65,
        Vec3? vel = null) =>
        new(
            ObservationId: id,
            SourceVehicleId: vehicleId,
            SensorId: sensorId,
            SensorType: sensorType,
            CaptureTimestampUtc: captureUtc,
            ReceivedTimestampUtc: captureUtc.AddMilliseconds(40),
            CoordinateFrame: "map",
            PositionEstimate: pos,
            VelocityEstimate: vel,
            MeasurementUncertaintyM: unc,
            Confidence01: conf,
            Classification: cls,
            Provenance: HardwareEvidenceSource.SyntheticFixture,
            IsValid: true,
            ExpirationUtc: captureUtc.AddSeconds(20));

    [Fact]
    public void PerceptionObservation_ValidatesAllMandatoryFields_AndRejectsInvalidPayloads()
    {
        var good = MakeObs("obs-1", "demirag-01", "cam_thermal", "Camera_Thermal", T0, new Vec3(10, 20, 1));
        Assert.True(good.HasValidContract(out var err));
        Assert.Null(err);

        // NaN position rejected
        var nanObs = good with { PositionEstimate = new Vec3(double.NaN, 0, 0) };
        Assert.False(nanObs.HasValidContract(out var nanErr));
        Assert.Equal("NON_FINITE_POSITION", nanErr);

        // Undefined provenance rejected
        var unkProv = good with { Provenance = (HardwareEvidenceSource)999 };
        Assert.False(unkProv.HasValidContract(out var provErr));
        Assert.Equal("UNKNOWN_PROVENANCE", provErr);

        // Received before capture rejected
        var badTime = good with { ReceivedTimestampUtc = T0.AddSeconds(-1) };
        Assert.False(badTime.HasValidContract(out var timeErr));
        Assert.Equal("INVALID_RECEIVED_TIMESTAMP_UTC", timeErr);

        // Ensure PerceptionObservation type carries ZERO hidden simulation truth ID properties
        var propNames = typeof(PerceptionObservation).GetProperties().Select(p => p.Name).ToArray();
        Assert.DoesNotContain(propNames, n => n.Contains("Truth", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MultiVehicleTracker_FusesIndependentVehicles_AndStrictlyBlocksEchoConfidenceInflation()
    {
        var tracker = new MultiVehicleObjectTracker();

        // 1. DEMIRAG thermal camera observes human at (100, 200, 1) with conf=0.60
        var obsA = MakeObs("obs-a1", "demirag-01", "cam_thermal", "Camera_Thermal", T0, new Vec3(100.0, 200.0, 1.0), conf: 0.60, unc: 2.0);
        var r1 = tracker.Ingest(obsA, T0.AddMilliseconds(50));
        Assert.True(r1.Accepted);
        Assert.True(r1.CreatedNewTrack);
        var snap1 = Assert.Single(tracker.GetSnapshots(T0.AddMilliseconds(50)));
        double confAfterFirst = snap1.Confidence01;
        double uncAfterFirst = snap1.PositionUncertaintyM;

        // 2. ANTI-ECHO CRITICAL CHECK:
        // MAVERA and ARAZI relay/re-broadcast DEMIRAG's exact observation (even under new relay ObservationIds!)
        var relay1 = obsA.CreateRelayedCopy("mavera-01", T0.AddMilliseconds(120), "relay-mavera-01");
        var relay2 = relay1.CreateRelayedCopy("arazi-01", T0.AddMilliseconds(200), "relay-arazi-02");
        var echo1 = tracker.Ingest(relay1, T0.AddMilliseconds(150));
        var echo2 = tracker.Ingest(relay2, T0.AddMilliseconds(220));
        var exactDup = tracker.Ingest(obsA, T0.AddMilliseconds(250));

        Assert.False(echo1.Accepted);
        Assert.True(echo1.DuplicateOrEchoSuppressed);
        Assert.False(echo2.Accepted);
        Assert.True(echo2.DuplicateOrEchoSuppressed);
        Assert.False(exactDup.Accepted);
        Assert.True(exactDup.DuplicateOrEchoSuppressed);

        var snapAfterEchoes = Assert.Single(tracker.GetSnapshots(T0.AddMilliseconds(250)));
        Assert.Equal(1, snapAfterEchoes.TotalAcceptedObservations);
        Assert.Equal(3, snapAfterEchoes.SuppressedEchoCount);
        Assert.Equal(1, snapAfterEchoes.DistinctSourceVehicleCount);
        Assert.True(snapAfterEchoes.Confidence01 <= confAfterFirst + 1e-6,
            $"Echo MUST NOT inflate confidence! Before={confAfterFirst:F4}, After={snapAfterEchoes.Confidence01:F4}");
        Assert.True(snapAfterEchoes.PositionUncertaintyM >= uncAfterFirst - 1e-6);

        // 3. Independent observation from MAVERA RGB camera at t+0.5s MUST associate, confirm track, increase confidence & reduce uncertainty!
        var obsB = MakeObs("obs-b1", "mavera-01", "cam_rgb", "Camera_Rgb", T0.AddMilliseconds(500), new Vec3(101.0, 199.5, 1.0), conf: 0.72, unc: 1.4);
        var r2 = tracker.Ingest(obsB, T0.AddMilliseconds(600));
        Assert.True(r2.Accepted);
        Assert.False(r2.CreatedNewTrack);
        Assert.Equal(r1.TrackId, r2.TrackId);

        var snapFused = Assert.Single(tracker.GetSnapshots(T0.AddMilliseconds(600)));
        Assert.Equal(TrackLifecycleState.Confirmed, snapFused.TrackState);
        Assert.Equal(2, snapFused.DistinctSourceVehicleCount);
        Assert.Equal(2, snapFused.DistinctSourceSensorCount);
        Assert.True(snapFused.Confidence01 > confAfterFirst);
        Assert.True(snapFused.PositionUncertaintyM < uncAfterFirst);
    }

    [Fact]
    public void MultiVehicleTracker_HandlesConflicts_VelocityPrediction_LostAndReacquiredLifecycle()
    {
        var tracker = new MultiVehicleObjectTracker(new MultiVehicleTrackerOptions
        {
            CoastingAfterSeconds = 5.0,
            LostAfterSeconds = 12.0,
            AssociationGateMeters = 10.0,
            ReacquisitionGateMeters = 25.0
        });

        // Moving civil boat: velocity (2.0, 0.0, 0.0) m/s
        var o1 = MakeObs("boat-1", "mavera-01", "lidar_3d", "LiDAR_3D", T0, new Vec3(50, 100, 1),
            cls: WorldSarObjectCategory.CivilBoat, unc: 1.0, conf: 0.80, vel: new Vec3(2.0, 0.0, 0.0));
        var r1 = tracker.Ingest(o1, T0.AddMilliseconds(50));
        Assert.True(r1.Accepted);

        // Conflicting observation (ARAZI misclassifies as FloatingDebris) -> recorded in ConflictCount, dampens confidence
        var oConflict = MakeObs("boat-conflict", "arazi-01", "cam_rgb", "Camera_Rgb", T0.AddSeconds(1), new Vec3(52.2, 100.3, 1),
            cls: WorldSarObjectCategory.FloatingDebris, unc: 1.8, conf: 0.55);
        var rc = tracker.Ingest(oConflict, T0.AddSeconds(1.1));
        Assert.True(rc.Accepted);
        Assert.True(rc.ClassificationConflictDetected);

        var snapC = Assert.Single(tracker.GetSnapshots(T0.AddSeconds(1.1)));
        Assert.Equal(1, snapC.ConflictCount);
        Assert.Contains(WorldSarObjectCategory.FloatingDebris, snapC.ConflictingClassifications);

        // Coasting at t+7s -> predicted X should advance by ~2 m/s * 6s = +12m
        var snapCoast = Assert.Single(tracker.GetSnapshots(T0.AddSeconds(7.0)));
        Assert.Equal(TrackLifecycleState.Coasting, snapCoast.TrackState);
        Assert.True(snapCoast.PositionWorld.X > 60.0, $"Expected velocity-predicted X > 60m, got {snapCoast.PositionWorld.X:F2}");
        Assert.True(snapCoast.PositionUncertaintyM > snapC.PositionUncertaintyM);

        // Lost at t+15s
        var snapLost = Assert.Single(tracker.GetSnapshots(T0.AddSeconds(15.0)));
        Assert.Equal(TrackLifecycleState.Lost, snapLost.TrackState);

        // Reacquired at t+16s near predicted position (52 + 2*15 = 82m)
        var oReacq = MakeObs("boat-reacq", "demirag-01", "cam_rgb", "Camera_Rgb", T0.AddSeconds(16.0), new Vec3(81.5, 100.0, 1.0),
            cls: WorldSarObjectCategory.CivilBoat, unc: 1.5, conf: 0.82);
        var rr = tracker.Ingest(oReacq, T0.AddSeconds(16.1));
        Assert.True(rr.Accepted);
        Assert.True(rr.ReacquiredTrack);
        Assert.Equal(r1.TrackId, rr.TrackId);

        var snapReacq = Assert.Single(tracker.GetSnapshots(T0.AddSeconds(16.1)));
        Assert.Equal(TrackLifecycleState.Reacquired, snapReacq.TrackState);
    }

    [Fact]
    public void MultiVehicleTracker_FalseObservationRelayedByPeers_NeverConfirms_AndSharedErrorSourceDiscountsGain()
    {
        // 1. False observation from DEMIRAG relayed by MAVERA and ARAZI MUST stay Tentative and NEVER gain confidence!
        var falseTracker = new MultiVehicleObjectTracker();
        var falseObs = MakeObs("false-demirag-1", "demirag-01", "cam_rgb", "Camera_Rgb", T0, new Vec3(300, 40, 1.0),
            cls: WorldSarObjectCategory.Human, unc: 4.5, conf: 0.38);

        var rInit = falseTracker.Ingest(falseObs, T0.AddMilliseconds(40));
        Assert.True(rInit.Accepted);

        var rMaveraEcho = falseTracker.Ingest(falseObs.CreateRelayedCopy("mavera-01", T0.AddMilliseconds(110), "mavera-fwd-1"), T0.AddMilliseconds(120));
        var rAraziEcho = falseTracker.Ingest(falseObs.CreateRelayedCopy("arazi-01", T0.AddMilliseconds(180), "arazi-fwd-1"), T0.AddMilliseconds(200));

        Assert.False(rMaveraEcho.Accepted);
        Assert.True(rMaveraEcho.DuplicateOrEchoSuppressed);
        Assert.False(rAraziEcho.Accepted);
        Assert.True(rAraziEcho.DuplicateOrEchoSuppressed);

        var falseSnap = Assert.Single(falseTracker.GetSnapshots(T0.AddMilliseconds(200)));
        Assert.Equal(TrackLifecycleState.Tentative, falseSnap.TrackState); // NEVER promoted to Confirmed!
        Assert.Equal(1, falseSnap.DistinctSourceVehicleCount);
        Assert.Equal(2, falseSnap.SuppressedEchoCount);
        Assert.True(falseSnap.Confidence01 <= 0.38 + 1e-6);

        // 2. Correlated shared-error observations vs genuinely independent observations
        var correlatedTracker = new MultiVehicleObjectTracker();
        var independentTracker = new MultiVehicleObjectTracker();

        var c1 = MakeObs("c1", "demirag-01", "cam_rgb", "Camera_Rgb", T0, new Vec3(120, 30, 1), conf: 0.55, unc: 2.0)
            with { SharedErrorSourceTag = "fog_layer_basin" };
        var c2 = MakeObs("c2", "mavera-01", "cam_rgb", "Camera_Rgb", T0.AddMilliseconds(300), new Vec3(120.5, 30.2, 1), conf: 0.55, unc: 2.0)
            with { SharedErrorSourceTag = "fog_layer_basin" };

        var i1 = c1 with { ObservationId = "i1", SharedErrorSourceTag = "thermal_independent" };
        var i2 = c2 with { ObservationId = "i2", SharedErrorSourceTag = "lidar_independent" };

        correlatedTracker.Ingest(c1, T0.AddMilliseconds(50));
        correlatedTracker.Ingest(c2, T0.AddMilliseconds(350));
        independentTracker.Ingest(i1, T0.AddMilliseconds(50));
        independentTracker.Ingest(i2, T0.AddMilliseconds(350));

        var snapCorr = Assert.Single(correlatedTracker.GetSnapshots(T0.AddMilliseconds(350)));
        var snapIndep = Assert.Single(independentTracker.GetSnapshots(T0.AddMilliseconds(350)));

        Assert.Equal(1, snapCorr.CorrelatedEvidenceCount);
        Assert.Equal(0, snapIndep.CorrelatedEvidenceCount);
        Assert.True(snapIndep.Confidence01 > snapCorr.Confidence01,
            $"Independent evidence ({snapIndep.Confidence01:F4}) must outweigh shared-error correlated evidence ({snapCorr.Confidence01:F4})");
    }
}

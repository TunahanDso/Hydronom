using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Provenance;
using Hydronom.Runtime.DigitalTwin;
using Xunit;

namespace Hydronom.Runtime.Tests.DigitalTwin;

/// <summary>
/// HYD-ADT-02: Online State &amp; Parameter Synchronization acceptance and negative tests.
/// </summary>
public sealed class TwinStateAndParameterSynchronizerTests
{
    private static readonly DateTime BaseUtc = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private static ParameterProvenanceLedger CreateInitialLedger() =>
        ParameterProvenanceLedger.Create(
            profileId: "hydronom_usv_mavera_2026",
            vehicleId: "mavera-usv-2026",
            profileRevision: "2026.1",
            entries: new[]
            {
                new ParameterProvenanceEntry(
                    ParameterPath: "physical.mass.massKg",
                    NominalValue: 26.0,
                    MinValidValue: 20.0,
                    MaxValidValue: 35.0,
                    Unit: "kg",
                    SourceKind: ParameterSourceKind.Experiment,
                    MeasurementCondition: "Dry scale bench",
                    Revision: "2026.1",
                    Owner: "eng-lead",
                    RecordedUtc: BaseUtc),
                new ParameterProvenanceEntry(
                    ParameterPath: "physical.hydrodynamics.quadraticDrag.x",
                    NominalValue: 18.0,
                    MinValidValue: 8.0,
                    MaxValidValue: 32.0,
                    Unit: "N*s^2/m^2",
                    SourceKind: ParameterSourceKind.Experiment,
                    MeasurementCondition: "Tow tank",
                    Revision: "2026.1",
                    Owner: "eng-lead",
                    RecordedUtc: BaseUtc)
            },
            calibrationRunIds: new[] { "cal-run-01" });

    [Fact]
    public void Adt02_Synchronizer_SeparatesChannels_NeverFillsUnobservableAxes_HandlesJitterDuplicatesClockJumpAndSelfFeedback()
    {
        var sync = new TwinStateAndParameterSynchronizer("odom", "prof-h1", "model-h1", CreateInitialLedger());

        // 1. Valid planar 2D observation: Z and Vz are unobservable -> MUST remain null (never fabricated!).
        var p1 = new TwinSyncObservationPacket(
            Sequence: 1,
            SourceTimestampSeconds: 10.0,
            LocalReceiveTimeSeconds: 10.05,
            HydroLinkClockOffsetSeconds: 0.02,
            FrameId: "odom",
            ProfileHashSha256: "prof-h1",
            ModelHashSha256: "model-h1",
            Origin: TwinMeasurementOrigin.AcceptedOperationalEstimate,
            ObservedAxes: ObservedAxesFlags.Planar2D,
            EstX: 4.0, EstY: 1.5, EstZ: 999.0, // Even if a raw Z number sits in buffer, unflagged Z MUST stay null!
            EstVx: 1.2, EstVy: 0.1, EstVz: 999.0,
            EstYawDeg: 15.0,
            PositionCovarianceDiagM2: 0.04,
            CommandedForceBodyN: new Vec3(20, 0, 0),
            MeasuredForceBodyN: new Vec3(18.5, 0, 0),
            PredictedForceBodyN: new Vec3(19.0, 0, 0),
            InstantEnvironmentDisturbanceWorldMps: new Vec3(-0.3, 0.2, 0.0));

        var s1 = sync.Synchronize(p1);
        Assert.Equal(TwinSyncValidityStatus.Valid, s1.Validity);
        Assert.Equal(4.0, s1.PosX);
        Assert.Null(s1.PosZ);
        Assert.Null(s1.VelZ);
        Assert.NotEqual(s1.CommandedForceBodyN, s1.MeasuredForceBodyN);
        Assert.NotEqual(s1.MeasuredForceBodyN, s1.PredictedForceBodyN);

        // 2. Negative: Twin prediction feeding back as its own measurement is REJECTED!
        var selfFeedback = sync.Synchronize(p1 with { Sequence = 2, Origin = TwinMeasurementOrigin.TwinPrediction });
        Assert.Equal(TwinSyncValidityStatus.RejectedPredictionSelfFeedback, selfFeedback.Validity);

        // 3. Negative: Duplicate sequence is REJECTED!
        var dup = sync.Synchronize(p1);
        Assert.Equal(TwinSyncValidityStatus.RejectedDuplicatePacket, dup.Validity);

        // 4. Negative: Wrong frame is REJECTED!
        var badFrame = sync.Synchronize(p1 with { Sequence = 3, FrameId = "ned_wrong" });
        Assert.Equal(TwinSyncValidityStatus.RejectedWrongFrame, badFrame.Validity);

        // 5. Negative: Model hash change without reset is REJECTED!
        var modelChange = sync.Synchronize(p1 with { Sequence = 4, ModelHashSha256 = "model-h2" });
        Assert.Equal(TwinSyncValidityStatus.RejectedModelChanged, modelChange.Validity);

        // 6. Negative: Clock jump abstains cleanly!
        var clockJump = sync.Synchronize(p1 with { Sequence = 5, SourceTimestampSeconds = 15.0, LocalReceiveTimeSeconds = 15.05 });
        Assert.Equal(TwinSyncValidityStatus.AbstainedClockJump, clockJump.Validity);

        // 7. High jitter degrades gracefully (0.10 s interval followed by 0.40 s interval -> jitter 0.30 s > 0.15 s).
        var s2 = sync.Synchronize(p1 with { Sequence = 6, SourceTimestampSeconds = 10.10, LocalReceiveTimeSeconds = 10.15 });
        Assert.Equal(TwinSyncValidityStatus.Valid, s2.Validity);
        var s3 = sync.Synchronize(p1 with { Sequence = 7, SourceTimestampSeconds = 10.50, LocalReceiveTimeSeconds = 10.55 });
        Assert.Equal(TwinSyncValidityStatus.DegradedHighJitter, s3.Validity);
    }

    [Fact]
    public void Adt02_PersistentParameterGovernance_RejectsOutOfBoundsUnapprovedContaminated_AndSupportsRollback()
    {
        var initialLedger = CreateInitialLedger();
        string initialDigest = initialLedger.LedgerDigestSha256;
        var sync = new TwinStateAndParameterSynchronizer("odom", "prof-h1", "model-h1", initialLedger);

        var auth = new ParameterPromotionAuthorization("chief-engineer", "ECO-2026-042", BaseUtc.AddHours(1));

        // Negative 1: Out of physical bounds (mass = 90 kg > 35 kg) rejected without mutating active ledger.
        var outOfBounds = sync.EvaluateAndPromoteCandidate(
            new PersistentParameterCandidate("c1", "physical.mass.massKg", 90.0, 0.95, "cal-run-02", "heldout-01", 0.50, 0.20, "twin-id"),
            auth);
        Assert.False(outOfBounds.Promoted);
        Assert.Equal(initialDigest, sync.ActiveParameterLedger.LedgerDigestSha256);

        // Negative 2: Low identifiability rejected.
        var lowIdent = sync.EvaluateAndPromoteCandidate(
            new PersistentParameterCandidate("c2", "physical.mass.massKg", 27.5, 0.35, "cal-run-02", "heldout-01", 0.50, 0.20, "twin-id"),
            auth);
        Assert.False(lowIdent.Promoted);

        // Negative 3: Contaminated held-out dataset (same as calibration run) rejected.
        var contaminated = sync.EvaluateAndPromoteCandidate(
            new PersistentParameterCandidate("c3", "physical.mass.massKg", 27.5, 0.92, "cal-run-02", "cal-run-01", 0.50, 0.20, "twin-id"),
            auth);
        Assert.False(contaminated.Promoted);

        // Negative 4: Missing authorization rejected (online estimator NEVER mutates active profile autonomously!).
        var unapproved = sync.EvaluateAndPromoteCandidate(
            new PersistentParameterCandidate("c4", "physical.mass.massKg", 27.5, 0.92, "cal-run-02", "heldout-01", 0.50, 0.20, "twin-id"),
            authorization: null);
        Assert.False(unapproved.Promoted);
        Assert.Equal(initialDigest, sync.ActiveParameterLedger.LedgerDigestSha256);

        // Positive: All 5 governance gates pass -> versioned promotion succeeds, then clean rollback restores original digest!
        var promoted = sync.EvaluateAndPromoteCandidate(
            new PersistentParameterCandidate("c5", "physical.mass.massKg", 27.5, 0.92, "cal-run-02", "heldout-01", 0.50, 0.20, "twin-id"),
            auth);
        Assert.True(promoted.Promoted);
        Assert.NotEqual(initialDigest, sync.ActiveParameterLedger.LedgerDigestSha256);
        Assert.Equal(27.5, sync.ActiveParameterLedger.Entries.Single(e => e.ParameterPath == "physical.mass.massKg").NominalValue);

        var rolledBack = sync.RollbackLastParameterPromotion();
        Assert.True(rolledBack.Promoted);
        Assert.Equal(initialDigest, sync.ActiveParameterLedger.LedgerDigestSha256);
        Assert.Equal(26.0, sync.ActiveParameterLedger.Entries.Single(e => e.ParameterPath == "physical.mass.massKg").NominalValue);
    }
}

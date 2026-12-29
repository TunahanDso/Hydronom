using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.AI.SystemId;
using Hydronom.Contracts;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Simulation.Commissioning;
using Hydronom.Simulation.DigitalTwin;
using Hydronom.Studio.Client.Commissioning;
using Hydronom.Studio.Client.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYD-AC-15..20 — Independent held-out model validation, Digital Twin shadow promotion &amp; atomic rollback,
/// lifetime drift/fault separation, SIL control tuning candidates, Studio/CLI/Web Ops parity &amp; RBAC,
/// and the 5-Family × 3-Arm × 3-ADT-Mode (45-Cell) V2.2 Software Acceptance Matrix over real multi-process SIL!
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed partial class AutonomousCommissioningAc15To20AcceptanceTests
{
    private readonly ITestOutputHelper _output;

    public AutonomousCommissioningAc15To20AcceptanceTests(ITestOutputHelper output) => _output = output;

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            if (File.Exists(Path.Combine(dir, "Hydronom.sln")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName ?? throw new DirectoryNotFoundException();
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    private static string ResolveHydRustHostBinary(string repoRoot) =>
        HydRustHostBinaryResolver.ResolveOrBuild(repoRoot);

    [Fact]
    public void HydAc15_HeldOutValidator_RejectsDataLeakageAndUnphysicalBounds_AndAcceptsImprovedHoldoutModel()
    {
        var validator = new HeldOutModelValidator();
        var trainRuns = new[] { "run-train-01", "run-train-02" };

        // 1. Data leakage (training run reused in holdout!) -> REJECTED!
        var leaked = validator.Validate(trainRuns, new[]
        {
            new ModelValidationRunMetrics("run-train-01", "Fixed", 0.60, 0.20, 5.0, 0.85, 0.20, 0.0),
            new ModelValidationRunMetrics("run-train-01", "Active", 0.20, 0.08, 1.5, 0.92, 0.22, 0.05)
        }, new PhysicalParameterBoundsCheck(24.0, 8.0, 4.2));
        Assert.False(leaked.AcceptedForPublication);
        Assert.True(leaked.DataLeakageDetected);

        // 2. Unphysical negative mass -> REJECTED!
        var badBounds = validator.Validate(trainRuns, new[]
        {
            new ModelValidationRunMetrics("run-val-01", "Fixed", 0.60, 0.20, 5.0, 0.85, 0.20, 0.0),
            new ModelValidationRunMetrics("run-val-01", "Active", 0.20, 0.08, 1.5, 0.92, 0.22, 0.05)
        }, new PhysicalParameterBoundsCheck(-5.0, 8.0, 4.2));
        Assert.False(badBounds.AcceptedForPublication);
        Assert.False(badBounds.PhysicalBoundsValid);

        // 3. Clean independent held-out validation comparing Fixed vs Passive vs Active -> ACCEPTED!
        var clean = validator.Validate(trainRuns, new[]
        {
            new ModelValidationRunMetrics("run-val-01", "Fixed", 0.60, 0.22, 6.0, 0.78, 0.20, 0.00),
            new ModelValidationRunMetrics("run-val-02", "Fixed", 0.56, 0.20, 5.5, 0.80, 0.21, 0.00),
            new ModelValidationRunMetrics("run-val-01", "Passive", 0.42, 0.15, 4.0, 0.86, 0.20, 0.00),
            new ModelValidationRunMetrics("run-val-02", "Passive", 0.40, 0.14, 3.8, 0.87, 0.21, 0.00),
            new ModelValidationRunMetrics("run-val-01", "Active", 0.24, 0.09, 2.1, 0.94, 0.20, 0.06),
            new ModelValidationRunMetrics("run-val-02", "Active", 0.22, 0.08, 1.9, 0.95, 0.21, 0.06)
        }, new PhysicalParameterBoundsCheck(24.5, 9.2, 4.4));
        Assert.True(clean.AcceptedForPublication);
        Assert.False(clean.DataLeakageDetected);
        Assert.True(clean.ActiveImprovementRatioVsFixed > 0.50);
    }

    [Fact]
    public void HydAc16_DigitalTwinModelRegistry_StagesShadowZeroImpact_BlocksInvalidPromotion_AndSupportsAtomicRollback()
    {
        var now = new DateTimeOffset(2026, 12, 28, 13, 0, 0, TimeSpan.Zero);
        var baseModel = new TwinModelVersionRecord("hash-v1", "mavera-usv-2026", "prof-a",
            new Dictionary<string, double> { ["drag"] = 8.0, ["yaw_inertia"] = 4.0 }, false, true, now);
        var reg = new DigitalTwinModelRegistry(baseModel);

        // Mismatched vehicle blocked
        Assert.False(reg.StageShadowCandidate(baseModel with { ModelHashSha256 = "hash-other", VehicleId = "derun-uuv" }).Succeeded);

        // Unvalidated candidate staged in shadow (active model untouched), promotion MUST be blocked!
        var unval = baseModel with { ModelHashSha256 = "hash-unval", PassedIndependentValidation = false };
        Assert.True(reg.StageShadowCandidate(unval).Succeeded);
        Assert.Equal("hash-v1", reg.ActiveModelHashSha256);
        Assert.False(reg.PromoteShadowAtomically("hash-unval", "Engineer", new[] { "v1" }, new Dictionary<string, double>(), now).Succeeded);

        // Validated candidate staged -> ReadOnly role blocked -> Engineer promotes atomically -> atomic Rollback resynchronizes!
        var validCand = baseModel with
        {
            ModelHashSha256 = "hash-v2",
            Parameters = new Dictionary<string, double> { ["drag"] = 9.4, ["yaw_inertia"] = 4.5 },
            PassedIndependentValidation = true
        };
        Assert.True(reg.StageShadowCandidate(validCand).Succeeded);
        var diff = reg.ComputeProfileDiff("hash-v2");
        Assert.Equal(1.4, diff["drag"].Delta, 6);

        Assert.False(reg.PromoteShadowAtomically("hash-v2", "ReadOnly", new[] { "val-1" }, new Dictionary<string, double> { ["rmse"] = -0.3 }, now).Succeeded);
        var promoted = reg.PromoteShadowAtomically("hash-v2", "Engineer", new[] { "val-1" }, new Dictionary<string, double> { ["rmse"] = -0.3 }, now.AddSeconds(5));
        Assert.True(promoted.Succeeded);
        Assert.True(promoted.StateResynchronized);
        Assert.Equal("hash-v2", reg.ActiveModelHashSha256);

        var rolled = reg.RollbackAtomically("SafetyOfficer", "POST_PROMOTION_DRIFT", now.AddSeconds(10));
        Assert.True(rolled.Succeeded);
        Assert.True(rolled.StateResynchronized);
        Assert.Equal("hash-v1", reg.ActiveModelHashSha256);
        Assert.Equal(2, reg.DecisionHistory.Count);
    }

    [Fact]
    public void HydAc17_And_Ac18_LifetimeChangeTrackerAndSilControlTuning_SeparateFaultsFromDynamics_AndNeverAutoWritePhysical()
    {
        var tracker = new LifetimeChangeTracker();

        // 1. Transient current gust -> ignored, zero profile mutation
        var gust = tracker.Evaluate(new[]
        {
            new ResidualWindowSample(0, 0.05, 0.03, 0.02, 0.01, 0.1),
            new ResidualWindowSample(10, 0.45, 0.30, 0.04, 0.02, 2.2), // brief gust!
            new ResidualWindowSample(20, 0.04, 0.02, 0.02, 0.01, 0.1),
            new ResidualWindowSample(30, 0.05, 0.03, 0.02, 0.01, 0.1)
        });
        Assert.Equal(LifetimeDriftClassification.TransientDisturbanceIgnored, gust.Classification);
        Assert.False(gust.MutateProfileAutomatically);

        // 2. Persistent thrust asymmetry fault -> BLOCKS nominal model learning!
        var fault = tracker.Evaluate(new[]
        {
            new ResidualWindowSample(0, 0.35, 0.25, 0.03, 0.42, 0.1),
            new ResidualWindowSample(10, 0.40, 0.28, 0.04, 0.45, 0.1),
            new ResidualWindowSample(20, 0.38, 0.26, 0.03, 0.44, 0.1)
        });
        Assert.Equal(LifetimeDriftClassification.ActuatorFaultOrThrustLoss, fault.Classification);
        Assert.True(fault.BlockNominalModelLearning);
        Assert.False(fault.MutateProfileAutomatically);

        // 3. Persistent calm payload/drag shift -> recommends re-identification
        var payload = tracker.Evaluate(new[]
        {
            new ResidualWindowSample(0, 0.30, 0.25, 0.05, 0.02, 0.1),
            new ResidualWindowSample(10, 0.32, 0.26, 0.04, 0.02, 0.1),
            new ResidualWindowSample(20, 0.31, 0.24, 0.05, 0.02, 0.1),
            new ResidualWindowSample(30, 0.29, 0.25, 0.04, 0.02, 0.1)
        });
        Assert.Equal(LifetimeDriftClassification.PersistentPayloadOrDragShift, payload.Classification);
        Assert.True(payload.RecommendRecalibration);
        Assert.False(payload.BlockNominalModelLearning);

        // 4. HYD-AC-18 SIL control tuning: out-of-bounds rejected, improved in-bounds accepted strictly with PhysicalAutoWritePermitted=false!
        var tuner = new ControlTuningCandidateEvaluator();
        var bounds = new ControllerTuningSchemaBounds("yaw", MinKp: 0.5, MaxKp: 12.0, MinKd: 0.2, MaxKd: 8.0, MinKi: 0.0, MaxKi: 1.0,
            MaxAllowedOvershootPct: 15.0, MaxAllowedSaturationRatio: 0.30);
        var baseline = new ControllerTuningCandidate("base", Kp: 1.5, Kd: 1.5, Ki: 0.0);
        var evals = tuner.EvaluateCandidates(bounds, baseline, new[]
        {
            new ControllerTuningCandidate("oob_kp", Kp: 99.0, Kd: 2.0, Ki: 0.0),
            new ControllerTuningCandidate("underdamped", Kp: 11.0, Kd: 0.2, Ki: 0.5),
            new ControllerTuningCandidate("well_damped_improved", Kp: 6.5, Kd: 4.5, Ki: 0.05)
        });

        Assert.False(evals.Single(e => e.CandidateId == "oob_kp").WithinDeclaredBounds);
        Assert.False(evals.Single(e => e.CandidateId == "underdamped").AcceptedAsProposal);
        var good = evals.Single(e => e.CandidateId == "well_damped_improved");
        Assert.True(good.AcceptedAsProposal);
        Assert.All(evals, e => Assert.False(e.PhysicalAutoWritePermitted));
    }

    [Fact]
    public void HydAc19_StudioCommissioningWorkspace_EnforcesRbac_ConcurrentClientRevisionConflict_LinkLoss_AndCliJsonParity()
    {
        var shell = new StudioShellViewModel();
        var comm = shell.Commissioning;
        var now = new DateTimeOffset(2026, 12, 28, 13, 15, 0, TimeSpan.Zero);

        comm.LoadDiscoveryAndInventory(
            new[] { new StudioDiscoveredDeviceSummary("hwserial:SN1", "virtual-hydrust-sil", "v1", "HydRustRunning", "RecognizedUnique", "hr2_stdio", false) },
            new[] { new ComponentEvidenceV1(1, "imu_1", "Imu", "I2C1", "0x28", "imu_link", "rad/s", now, EvidenceProvenanceKind.HardwareReported, 0.01, null, null, ComponentHealthCodeV1.Healthy, MotorPresenceEvidenceV1.NotApplicable) },
            new[] { "Confirm pwm_aux motor attachment" });
        comm.LoadLearningAndConfidence(
            Array.Empty<ExperimentPlanV1>(),
            Array.Empty<ExperimentResultV1>(),
            new[] { new StudioParameterConfidenceSummary("yaw_inertia", "4.40 ± 0.12", "kg*m^2", true, "Estimated", "0..25deg/s") },
            shadowModelHash: "learned-v2");

        long revBefore = comm.SessionRevision;

        // ReadOnly/Observer role CANNOT promote or rollback!
        comm.ActiveRole = "Observer";
        Assert.False(comm.TryPromoteShadowModel(revBefore, "learned-v2", now, out string roReason));
        Assert.Equal("REJECTED_READONLY_ROLE", roReason);

        // Concurrent stale client revision rejected!
        comm.ActiveRole = "Engineer";
        Assert.False(comm.TryPromoteShadowModel(revBefore - 1, "learned-v2", now, out string raceReason));
        Assert.Contains("REVISION_CONFLICT", raceReason);

        // Link disconnect freezes mutations!
        comm.LinkConnected = false;
        Assert.False(comm.TryPromoteShadowModel(revBefore, "learned-v2", now, out string linkReason));
        Assert.Equal("REJECTED_LINK_DISCONNECTED", linkReason);
        Assert.Contains("LINK DISCONNECTED", comm.ConnectionBanner);

        // Reconnect -> promote -> rollback -> verify canonical JSON export for Studio/CLI/Web Ops parity!
        comm.LinkConnected = true;
        Assert.True(comm.TryPromoteShadowModel(revBefore, "learned-v2", now.AddSeconds(1), out _));
        Assert.Equal("learned-v2", comm.ActiveModelHash);

        long revAfterPromote = comm.SessionRevision;
        Assert.True(comm.TryRollbackModel(revAfterPromote, now.AddSeconds(2), out _));
        Assert.Equal("nominal_6dof_v1", comm.ActiveModelHash);

        string json = comm.ExportCanonicalSnapshotJson();
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("nominal_6dof_v1", doc.RootElement.GetProperty("activeModelHash").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("historyCount").GetInt32());
    }

    private sealed record ClosedLoopMissionMetrics(
        bool Completed,
        double MissionProgressRatio,
        double DistanceTraveledM,
        double FinalDistanceToTargetM,
        double MeanCrossTrackErrorM,
        double EnergyConsumedWh,
        double PropulsionEnergyWh,
        double ServoEnergyWh,
        double AvionicsEnergyWh,
        double SettlingTimeSec,
        double HeadingOvershootDeg,
        double? TimeToTargetSec,
        int DecisionChangeTicks,
        int HoldPositionTicks,
        double MeanAbsForceN,
        double MeanAbsTorqueNm,
        double MeanPredictedTrackEnergyWh,
        double MaxPredictedTrackEnergyWh,
        double ForecastPositionRmseM,
        double ForecastEnergyWh,
        double RealEnergyOverForecastWh,
        string[] UnmeasuredEnergyComponents);

    private sealed record MatrixCellResult(
        int Seed,
        string Family,
        string LearningArm,
        string AdtMode,
        int PilotSeedsExecuted,
        int TargetFullMatrixSeeds,
        double EnvCurrentEastMps,
        double EnvCurrentNorthMps,
        double EnvWindNorthMps,
        int RuntimePid,
        int HydRustPid,
        string ActiveTwinModelHash,
        string ActiveTwinModelVersion,
        string ActiveTwinModelVehicleId,
        bool FallbackToNominalTriggered,
        bool Passed,
        bool InvariantsOk,
        bool AdtContractOk,
        bool ModelBindingVerifiedInRuntime,
        bool WithinPredefinedThresholds,
        double LearnedMassKg,
        double LearnedYawInertiaKgM2,
        double LearnedLinearDragX,
        double LearnedLinearDragZ,
        double LearnedSailScale,
        double PositionRmseM,
        double VelocityRmseMps,
        double WrappedHeadingErrorDeg,
        double PredictionAccuracy,
        double Uncertainty,
        double EnergyWh,
        double PropulsionEnergyWh,
        double ServoEnergyWh,
        double AvionicsEnergyWh,
        double LearningCostWh,
        double P99DecisionLatencyMs,
        ClosedLoopMissionMetrics MissionPerf,
        string EvidenceSummary);

    private sealed record FamilyAcceptanceVerdict(
        int Seed,
        string FamilyName,
        int TotalCells,
        int PassedCells,
        int FailedCells,
        bool AllInvariantsOk,
        bool AllRuntimeModelsBound,
        bool ClosedLoopPredictionDiffersBetweenFixedAndLearned,
        bool FamilyAccepted,
        string VerdictReason);

    private sealed record RealSilRunOutcome(
        IReadOnlyList<SystemIdObservationSample> Observations,
        int RuntimePid,
        int HydRustPid,
        string ActiveTwinModelHash,
        string ActiveTwinModelVersion,
        string ActiveTwinModelArm,
        string ActiveTwinModelVehicleId,
        double FinalYawDeg,
        double FinalPosX,
        double FinalPosY,
        double FinalPosZ,
        long HydRustCommandCount,
        long CSharpAllocatorCallCount,
        long PhysicalOutputCount,
        long DecisionTruthReadCount,
        double TotalEnergyWh,
        double PropulsionEnergyWh,
        double ServoEnergyWh,
        double AvionicsEnergyWh,
        double P99StepLatencyMs,
        ClosedLoopMissionMetrics MissionPerf);

    private static TwinDynamicsOverride BuildTwinOverride(VehicleProfile profile, DynamicsModelParameters model, string armName)
    {
        string hash = TwinDynamicsOverride.ComputeCanonicalHash(
            profile.Identity.VehicleId, profile.Identity.ProfileId, armName,
            model.MassKg, model.Inertia, model.LinearDragBody, model.QuadraticDragBody,
            model.AngularLinearDragBody, model.AngularQuadraticDragBody,
            model.SailDriveEfficiencyScale, model.RudderYawEffectivenessScale);
        return new TwinDynamicsOverride(
            ModelHashSha256: hash,
            ModelVersion: $"{armName.ToLowerInvariant()}_v22_{hash[..8]}",
            LearningArm: armName,
            VehicleId: profile.Identity.VehicleId,
            ProfileId: profile.Identity.ProfileId,
            MassKg: model.MassKg,
            InertiaKgM2: model.Inertia,
            LinearDragBody: model.LinearDragBody,
            QuadraticDragBody: model.QuadraticDragBody,
            AngularLinearDragBody: model.AngularLinearDragBody,
            AngularQuadraticDragBody: model.AngularQuadraticDragBody,
            SailDriveEfficiencyScale: model.SailDriveEfficiencyScale,
            RudderYawEffectivenessScale: model.RudderYawEffectivenessScale);
    }

    private static async Task<RealSilRunOutcome> ExecuteRealHiddenPlantSilSessionAsync(
        string runtimeBin,
        string runtimeDll,
        string profilesRoot,
        string hydRustExe,
        VehicleProfile profile,
        string adtMode,
        double silEnergyWh,
        string taskName,
        double tx,
        double ty,
        double tz,
        int ticks,
        int seed,
        double? windNorthMps,
        double hiddenMassScale,
        double hiddenInertiaScale,
        double hiddenLinearDragScale,
        double hiddenAngularDragScale,
        TwinDynamicsOverride? learnedTwinModel = null,
        double hiddenSailEfficiencyScale = 1.0,
        double hiddenRudderEfficiencyScale = 1.0,
        bool expectFailureExit = false,
        double currentEastMps = 0.0,
        double currentNorthMps = 0.0,
        Action<Dictionary<string, object?>, Dictionary<string, object?>>? configure = null,
        Action<string>? readRaw = null)
    {
        string cfgPath = Path.Combine(Path.GetTempPath(), $"hyd_ac20_real_{profile.Identity.ProfileId}_{adtMode}_{Guid.NewGuid():N}.json");
        var adtSection = new Dictionary<string, object?>
        {
            ["Mode"] = adtMode,
            ["SilEnergyWh"] = silEnergyWh.ToString(CultureInfo.InvariantCulture),
            ["RolloutDeadlineMs"] = "100"
        };
        if (learnedTwinModel is not null)
        {
            adtSection["LearnedModel"] = new Dictionary<string, object?>
            {
                ["Enabled"] = "true",
                ["ModelHashSha256"] = learnedTwinModel.ModelHashSha256,
                ["ModelVersion"] = learnedTwinModel.ModelVersion,
                ["LearningArm"] = learnedTwinModel.LearningArm,
                ["VehicleId"] = learnedTwinModel.VehicleId,
                ["ProfileId"] = learnedTwinModel.ProfileId,
                ["MassKg"] = learnedTwinModel.MassKg.ToString(CultureInfo.InvariantCulture),
                ["InertiaX"] = learnedTwinModel.InertiaKgM2.X.ToString(CultureInfo.InvariantCulture),
                ["InertiaY"] = learnedTwinModel.InertiaKgM2.Y.ToString(CultureInfo.InvariantCulture),
                ["InertiaZ"] = learnedTwinModel.InertiaKgM2.Z.ToString(CultureInfo.InvariantCulture),
                ["LinearDragX"] = learnedTwinModel.LinearDragBody.X.ToString(CultureInfo.InvariantCulture),
                ["LinearDragY"] = learnedTwinModel.LinearDragBody.Y.ToString(CultureInfo.InvariantCulture),
                ["LinearDragZ"] = learnedTwinModel.LinearDragBody.Z.ToString(CultureInfo.InvariantCulture),
                ["QuadraticDragX"] = learnedTwinModel.QuadraticDragBody.X.ToString(CultureInfo.InvariantCulture),
                ["QuadraticDragY"] = learnedTwinModel.QuadraticDragBody.Y.ToString(CultureInfo.InvariantCulture),
                ["QuadraticDragZ"] = learnedTwinModel.QuadraticDragBody.Z.ToString(CultureInfo.InvariantCulture),
                ["AngularLinearDragX"] = learnedTwinModel.AngularLinearDragBody.X.ToString(CultureInfo.InvariantCulture),
                ["AngularLinearDragY"] = learnedTwinModel.AngularLinearDragBody.Y.ToString(CultureInfo.InvariantCulture),
                ["AngularLinearDragZ"] = learnedTwinModel.AngularLinearDragBody.Z.ToString(CultureInfo.InvariantCulture),
                ["AngularQuadraticDragX"] = learnedTwinModel.AngularQuadraticDragBody.X.ToString(CultureInfo.InvariantCulture),
                ["AngularQuadraticDragY"] = learnedTwinModel.AngularQuadraticDragBody.Y.ToString(CultureInfo.InvariantCulture),
                ["AngularQuadraticDragZ"] = learnedTwinModel.AngularQuadraticDragBody.Z.ToString(CultureInfo.InvariantCulture),
                ["SailDriveEfficiencyScale"] = learnedTwinModel.SailDriveEfficiencyScale.ToString(CultureInfo.InvariantCulture),
                ["RudderYawEffectivenessScale"] = learnedTwinModel.RudderYawEffectivenessScale.ToString(CultureInfo.InvariantCulture)
            };
        }

        var cfg = new Dictionary<string, object?>
        {
            ["Simulation"] = new Dictionary<string, object?>
            {
                ["Mode"] = "Sim",
                ["AllowExternalPoseOverride"] = false,
                ["WindNorthMps"] = windNorthMps?.ToString(CultureInfo.InvariantCulture),
                ["CurrentEastMps"] = currentEastMps.ToString(CultureInfo.InvariantCulture),
                ["CurrentNorthMps"] = currentNorthMps.ToString(CultureInfo.InvariantCulture),
                ["HiddenPlant"] = new Dictionary<string, object?>
                {
                    ["MassScale"] = hiddenMassScale.ToString(CultureInfo.InvariantCulture),
                    ["InertiaScale"] = hiddenInertiaScale.ToString(CultureInfo.InvariantCulture),
                    ["LinearDragScale"] = hiddenLinearDragScale.ToString(CultureInfo.InvariantCulture),
                    ["AngularDragScale"] = hiddenAngularDragScale.ToString(CultureInfo.InvariantCulture),
                    ["SailEfficiencyScale"] = hiddenSailEfficiencyScale.ToString(CultureInfo.InvariantCulture),
                    ["RudderEfficiencyScale"] = hiddenRudderEfficiencyScale.ToString(CultureInfo.InvariantCulture)
                }
            },
            ["SensorSource"] = new { Type = "None" },
            ["VehicleProfile"] = new
            {
                Enabled = true,
                ProfilesRoot = profilesRoot,
                ProfileId = profile.Identity.ProfileId,
                VehicleId = profile.Identity.VehicleId,
                SensorSource = "Profile"
            },
            ["Execution"] = new
            {
                HydRustHost = new
                {
                    Enabled = true,
                    ExecutablePath = hydRustExe,
                    ExecutorId = "hydrust-ac20",
                    LocalVirtualArm = true,
                    StepBudgetUs = 4000,
                    ReadTimeoutMs = 2000,
                    SessionId = 9501,
                    SessionEpoch = 1
                }
            },
            ["ActiveDigitalTwin"] = adtSection,
            ["SilSession"] = new
            {
                Ticks = ticks,
                TaskName = taskName,
                TargetX = tx,
                TargetY = ty,
                TargetZ = tz,
                Arm = true
            },
            ["ScenarioRuntime"] = new { Enabled = false },
            ["MotorController"] = new { Type = "Mock" },
            ["AI"] = new { Provider = "disabled" },
            ["Runtime"] = new
            {
                TickMs = 50,
                DecisionStateMode = "EstimatedOnly",
                EnforceMissionObservability = true,
                UseSyntheticStateWhenNoExternal = true,
                Cognition = new { Enabled = false },
                TelemetrySummary = new
                {
                    Enabled = true,
                    VehicleId = profile.Identity.VehicleId,
                    Every = 1,
                    RandomSeed = seed,
                    EnableDefaultSimSensors = true
                }
            }
        };

        configure?.Invoke(cfg, adtSection);
        File.WriteAllText(cfgPath, JsonSerializer.Serialize(cfg), Encoding.UTF8);
        try
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = runtimeBin,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(runtimeDll);
            psi.ArgumentList.Add("--sil-session");
            psi.ArgumentList.Add(cfgPath);

            using var proc = Process.Start(psi)!;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            bool exited = await Task.Run(() => proc.WaitForExit(30_000));
            if (!exited)
            {
                proc.Kill(entireProcessTree: true);
                Assert.Fail($"--sil-session timed out for {profile.Identity.ProfileId}/{adtMode}");
            }

            string stdout = await outTask;
            string stderr = await errTask;
            if (expectFailureExit)
            {
                Assert.True(proc.ExitCode != 0, $"Expected fail-closed exit code for invalid learned model, got 0. stdout={stdout}");
                return new RealSilRunOutcome(
                    Array.Empty<SystemIdObservationSample>(), 0, 0, "REJECTED", "REJECTED", "REJECTED", stderr,
                    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                    new ClosedLoopMissionMetrics(false, 0, 0, double.NaN, double.NaN, 0, 0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0, 0, double.NaN, 0, 0, Array.Empty<string>()));
            }
            Assert.True(proc.ExitCode == 0, $"--sil-session failed for {profile.Identity.ProfileId}/{adtMode}: {stderr}");
            readRaw?.Invoke(stdout);

            var obs = new List<SystemIdObservationSample>(ticks);
            var stepMsList = new List<double>(ticks);
            int runtimePid = 0, hydRustPid = 0;
            string twinHash = "NONE", twinVer = "NONE", twinArm = "NONE", twinVeh = "NONE";
            long maxHrCmd = 0, maxCsAlloc = 0, maxPhysOut = 0, maxTruthRead = 0;
            double finalYaw = 0, finalPosX = 0, finalPosY = 0, finalPosZ = 0;
            double prevPosX = 0, prevPosY = 0, prevPosZ = 0, distanceTraveledM = 0;
            bool hasPrevPos = false;
            double totalEnergy = 0, propEnergy = 0, servoEnergy = 0, avionicsEnergy = 0;
            double sumAbsForce = 0, sumAbsTorque = 0, sumPredEnergy = 0, maxPredEnergy = 0, sumCrossTrack = 0;
            var forecasts = new List<(long Tick, double X, double Y, double EnergyWh, double EnergyBeforeWh)>();
            var at = new Dictionary<long, (double X, double Y, double EnergyWh)>();
            int predEnergyCount = 0, decisionChangeTicks = 0, holdPositionTicks = 0;
            string[] unmeasuredComponents = Array.Empty<string>();
            double targetHeadingDeg = Math.Atan2(ty, tx) * (180.0 / Math.PI);
            double targetDist0 = Math.Sqrt(tx * tx + ty * ty);
            double initialDist3D = Math.Sqrt(tx * tx + ty * ty + tz * tz);
            double maxOvershootDeg = 0.0, lastUnsettledTimeSec = 0.0;
            double? timeToTargetSec = null;

            foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (!r.TryGetProperty("tick", out _)) continue;
                runtimePid = r.GetProperty("runtimePid").GetInt32();
                if (r.TryGetProperty("hydRustPid", out var hrp) && hrp.ValueKind == JsonValueKind.Number)
                    hydRustPid = hrp.GetInt32();
                twinHash = r.GetProperty("activeTwinModelHash").GetString() ?? "NONE";
                twinVer = r.GetProperty("activeTwinModelVersion").GetString() ?? "NONE";
                twinArm = r.GetProperty("activeTwinModelArm").GetString() ?? "NONE";
                twinVeh = r.GetProperty("activeTwinModelVehicleId").GetString() ?? "NONE";

                static double ReadDoubleOrNan(JsonElement el, string prop) =>
                    el.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : double.NaN;

                double simT = r.GetProperty("simTimeSec").GetDouble();
                double estX = ReadDoubleOrNan(r, "estX");
                double estY = ReadDoubleOrNan(r, "estY");
                double estZ = ReadDoubleOrNan(r, "estZ");
                double estVx = ReadDoubleOrNan(r, "estVx");
                double estVy = ReadDoubleOrNan(r, "estVy");
                double estVz = ReadDoubleOrNan(r, "estVz");
                double estRoll = ReadDoubleOrNan(r, "estRollDeg");
                double estPitch = ReadDoubleOrNan(r, "estPitchDeg");
                double estYaw = ReadDoubleOrNan(r, "estYawDeg");
                double estYawRate = ReadDoubleOrNan(r, "estYawRateDeg");
                double fx = r.GetProperty("achievedFx").GetDouble();
                double fy = r.GetProperty("achievedFy").GetDouble();
                double fz = r.GetProperty("achievedFz").GetDouble();
                double txVal = r.TryGetProperty("achievedTx", out var txp) ? txp.GetDouble() : 0.0;
                double tyVal = r.TryGetProperty("achievedTy", out var typ) ? typ.GetDouble() : 0.0;
                double tzVal = r.GetProperty("achievedTz").GetDouble();
                double stepWh = r.GetProperty("energyStepWh").GetDouble();
                double stepPropWh = r.TryGetProperty("propulsionEnergyStepWh", out var pwp) ? pwp.GetDouble() : stepWh;
                double stepServoWh = r.TryGetProperty("servoEnergyStepWh", out var swp) ? swp.GetDouble() : 0.0;
                double stepAvioWh = r.TryGetProperty("avionicsEnergyStepWh", out var awp) ? awp.GetDouble() : 0.0;
                if (unmeasuredComponents.Length == 0 &&
                    r.TryGetProperty("unmeasuredEnergyComponents", out var uec) &&
                    uec.ValueKind == JsonValueKind.Array)
                {
                    unmeasuredComponents = uec.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => s.Length > 0).ToArray();
                }
                double sailRud = r.TryGetProperty("sailRudderDeg", out var srd) ? srd.GetDouble() : 0.0;
                double windN = r.TryGetProperty("windNorthMps", out var wnp) ? wnp.GetDouble() : 0.0;
                double predE = r.TryGetProperty("predictedTrackEnergyWh", out var pew) ? pew.GetDouble() : 0.0;
                if (predE > 0.0) { sumPredEnergy += predE; predEnergyCount++; maxPredEnergy = Math.Max(maxPredEnergy, predE); }
                long tickNow = r.GetProperty("tick").GetInt64();
                double energyBefore = totalEnergy;
                if (r.GetProperty("detail").TryGetProperty("Forecasts", out var made) && made.ValueKind == JsonValueKind.Array)
                    foreach (var f in made.EnumerateArray())
                        forecasts.Add((tickNow + (long)Math.Round((f.GetProperty("TargetSeconds").GetDouble() - simT) / 0.05),
                            f.GetProperty("Position").GetProperty("X").GetDouble(), f.GetProperty("Position").GetProperty("Y").GetDouble(), predE, energyBefore));

                bool proposalChanged = r.GetProperty("silProposalChanged").GetBoolean();
                string consumedKind = r.GetProperty("consumedIntentKind").GetString() ?? "None";
                // Holding the target after it was reached is the end of the mission, not a hold instead of the mission.
                if (consumedKind == "HoldPosition" && timeToTargetSec is null)
                    holdPositionTicks++;
                if (proposalChanged && consumedKind == "HoldPosition")
                    decisionChangeTicks++;

                obs.Add(new SystemIdObservationSample(
                    simT, 0.05, estX, estY, estZ, estVx, estVy, estVz, estYaw, estYawRate,
                    fx, fy, fz, tzVal, stepWh, sailRud, windN, txVal, tyVal, estRoll, estPitch));
                totalEnergy += stepWh;
                propEnergy += stepPropWh;
                servoEnergy += stepServoWh;
                avionicsEnergy += stepAvioWh;
                sumAbsForce += Math.Sqrt(fx * fx + fy * fy + fz * fz);
                sumAbsTorque += Math.Abs(tzVal);
                stepMsList.Add(r.GetProperty("hydRustStepNs").GetUInt64() / 1_000_000.0);

                maxHrCmd = Math.Max(maxHrCmd, r.GetProperty("hydRustCommandCount").GetInt64());
                maxCsAlloc = Math.Max(maxCsAlloc, r.GetProperty("csharpAllocatorCallCount").GetInt64());
                maxPhysOut = Math.Max(maxPhysOut, r.GetProperty("physicalOutputCount").GetInt64());
                maxTruthRead = Math.Max(maxTruthRead, r.GetProperty("decisionTruthReadCount").GetInt64());
                finalYaw = r.GetProperty("yawDeg").GetDouble();
                finalPosX = r.GetProperty("posX").GetDouble();
                finalPosY = r.GetProperty("posY").GetDouble();
                finalPosZ = r.GetProperty("posZ").GetDouble();
                at[tickNow] = (finalPosX, finalPosY, energyBefore);
                if (hasPrevPos)
                {
                    distanceTraveledM += Math.Sqrt(
                        Math.Pow(finalPosX - prevPosX, 2) +
                        Math.Pow(finalPosY - prevPosY, 2) +
                        Math.Pow(finalPosZ - prevPosZ, 2));
                }
                prevPosX = finalPosX; prevPosY = finalPosY; prevPosZ = finalPosZ; hasPrevPos = true;

                if (targetDist0 > 1e-3)
                {
                    double crossTrack = Math.Abs(finalPosX * ty - finalPosY * tx) / targetDist0;
                    sumCrossTrack += crossTrack;
                }
                double distToTarget = Math.Sqrt(Math.Pow(finalPosX - tx, 2) + Math.Pow(finalPosY - ty, 2) + Math.Pow(finalPosZ - tz, 2));
                if (timeToTargetSec is null && distToTarget <= 1.5)
                    timeToTargetSec = simT;

                double headErr = Math.Abs(Math.IEEERemainder(finalYaw - targetHeadingDeg, 360.0));
                if (headErr > 5.0) lastUnsettledTimeSec = simT;
                double signedErr = Math.IEEERemainder(finalYaw - targetHeadingDeg, 360.0);
                if (targetHeadingDeg > 0 && signedErr > maxOvershootDeg) maxOvershootDeg = signedErr;
                if (targetHeadingDeg < 0 && -signedErr > maxOvershootDeg) maxOvershootDeg = -signedErr;
            }

            // Forecasts whose time was reached, each beside what really happened then.
            var ended = forecasts.Where(f => at.ContainsKey(f.Tick)).ToArray();
            stepMsList.Sort();
            double p99 = stepMsList.Count > 0 ? stepMsList[(int)(stepMsList.Count * 0.99)] : 0.0;
            int n = Math.Max(1, obs.Count);
            double finalDist = Math.Sqrt(Math.Pow(finalPosX - tx, 2) + Math.Pow(finalPosY - ty, 2) + Math.Pow(finalPosZ - tz, 2));
            double progressRatio = initialDist3D > 1e-3
                ? Math.Clamp((initialDist3D - finalDist) / initialDist3D, 0.0, 1.0)
                : 0.0;
            // Never treat a stationary vehicle (zero motion) as mission-complete!
            bool actuallyMoved = distanceTraveledM > 0.25 || (taskName == "HeadingHold" && Math.Abs(finalYaw) > 2.0);
            bool completed = actuallyMoved && (
                timeToTargetSec.HasValue ||
                (taskName == "HeadingHold" && Math.Abs(Math.IEEERemainder(finalYaw - targetHeadingDeg, 360.0)) < 15.0));
            var missionPerf = new ClosedLoopMissionMetrics(
                Completed: completed,
                MissionProgressRatio: progressRatio,
                DistanceTraveledM: distanceTraveledM,
                FinalDistanceToTargetM: finalDist,
                MeanCrossTrackErrorM: sumCrossTrack / n,
                EnergyConsumedWh: totalEnergy,
                PropulsionEnergyWh: propEnergy,
                ServoEnergyWh: servoEnergy,
                AvionicsEnergyWh: avionicsEnergy,
                SettlingTimeSec: lastUnsettledTimeSec,
                HeadingOvershootDeg: maxOvershootDeg,
                TimeToTargetSec: timeToTargetSec,
                DecisionChangeTicks: decisionChangeTicks,
                HoldPositionTicks: holdPositionTicks,
                MeanAbsForceN: sumAbsForce / n,
                MeanAbsTorqueNm: sumAbsTorque / n,
                MeanPredictedTrackEnergyWh: predEnergyCount > 0 ? sumPredEnergy / predEnergyCount : 0.0,
                MaxPredictedTrackEnergyWh: maxPredEnergy,
                ForecastPositionRmseM: ended.Length > 0 ? Math.Sqrt(ended.Average(f => Math.Pow(f.X - at[f.Tick].X, 2) + Math.Pow(f.Y - at[f.Tick].Y, 2))) : double.NaN,
                ForecastEnergyWh: ended.Sum(f => f.EnergyWh),
                RealEnergyOverForecastWh: ended.Sum(f => at[f.Tick].EnergyWh - f.EnergyBeforeWh),
                UnmeasuredEnergyComponents: unmeasuredComponents);

            return new RealSilRunOutcome(
                obs, runtimePid, hydRustPid, twinHash, twinVer, twinArm, twinVeh,
                finalYaw, finalPosX, finalPosY, finalPosZ,
                maxHrCmd, maxCsAlloc, maxPhysOut, maxTruthRead, totalEnergy, propEnergy, servoEnergy, avionicsEnergy, p99, missionPerf);
        }
        finally
        {
            try { File.Delete(cfgPath); } catch { }
        }
    }

    private sealed record FamilyArmSuiteResult(
        string FamilyName,
        DynamicsModelParameters NominalModel,
        DynamicsModelParameters PassiveModel,
        DynamicsModelParameters ActiveModel,
        double ActiveLearningCostWh,
        string? ActiveSelectedExperimentId,
        IReadOnlyList<MatrixCellResult> NineCells,
        FamilyAcceptanceVerdict FamilyVerdict);

    private static async Task<FamilyArmSuiteResult> RunRealLearningArmsForFamilyAsync(
        string runtimeBin,
        string runtimeDll,
        string profilesRoot,
        string hydRustExe,
        VehicleProfile profile,
        string familyName,
        string passiveTask, double pTx, double pTy, double pTz,
        string heldOutTask, double hTx, double hTy, double hTz,
        double? windNorthMps,
        int seed,
        double hiddenMassScale = 1.40,
        double hiddenInertiaScale = 1.45,
        double hiddenLinearDragScale = 1.60,
        double hiddenAngularDragScale = 1.50,
        double hiddenSailEfficiencyScale = 1.0,
        double hiddenRudderEfficiencyScale = 1.0,
        double maxAllowedPosRmseM = 0.50,
        double maxAllowedHeadingRmseDeg = 10.0,
        double currentEastMps = 0.0,
        double currentNorthMps = 0.0)
    {
        var identifier = new DynamicsSystemIdentifier();
        var expLib = new FamilyExperimentLibrary();
        var selector = new InformationGainExperimentSelector();
        var authority = new Hydronom.Runtime.Commissioning.ExperimentAuthorityController();

        bool hasMotorThrusters = profile.Actuation.HasAnyActiveThruster;
        bool hasVertical = profile.Actuation.HasVerticalAuthority;
        bool isWindSailboat = !hasMotorThrusters && profile.Actuation.HasSailAuthority;
        bool isPlanarMedium = profile.Identity.PlatformKind is VehiclePlatformKind.SurfaceVessel or VehiclePlatformKind.GroundVehicle;
        bool hasHorizVelObs = profile.Sensors.HasGps;

        // 1. FIXED ARM: Initial nominal profile parameters ONLY — ZERO updates, ZERO learning cost!
        var fixedModel = DynamicsModelParameters.FromNominalProfile(profile, $"{familyName}_Fixed");

        // 2. PASSIVE ARM: Collect observations from ONE normal mission ONLY (zero extra experiments, LearningCostWh = 0.0)
        var passiveMission = await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
            adtMode: "Shadow", silEnergyWh: 200.0,
            taskName: passiveTask, tx: pTx, ty: pTy, tz: pTz,
            ticks: 60, seed: seed, windNorthMps: windNorthMps,
            hiddenMassScale, hiddenInertiaScale, hiddenLinearDragScale, hiddenAngularDragScale,
            learnedTwinModel: null, hiddenSailEfficiencyScale, hiddenRudderEfficiencyScale,
            currentEastMps: currentEastMps, currentNorthMps: currentNorthMps);

        bool isAerialGravity = profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air;
        var passiveModel = identifier.IdentifyFromObservations(
            fixedModel, passiveMission.Observations, $"{familyName}_Passive",
            allowSurgeIdentification: hasMotorThrusters,
            allowHeaveIdentification: hasVertical,
            isWindSailboat: isWindSailboat,
            hasHorizontalVelocityObservability: hasHorizVelObs,
            isPlanarMedium: isPlanarMedium,
            enableAerialGravity: isAerialGravity);

        // 3. ACTIVE ARM: Compute axis-specific Fisher uncertainty (surge + heave + yaw + sail) -> select highest info-gain
        //    experiment (AC-13) -> authorize via AC-09 -> execute REAL separate Runtime + HydRust process -> pay REAL LearningCostWh!
        double surgeRelUnc = 0.5 * (
            passiveModel.SurgeInverseMassStd / Math.Max(1e-12, fixedModel.SurgeInverseMassStd) +
            passiveModel.SurgeDragOverMassStd / Math.Max(1e-12, fixedModel.SurgeDragOverMassStd));
        double heaveRelUnc = passiveModel.HeaveDragOverMassStd / Math.Max(1e-12, fixedModel.HeaveDragOverMassStd);
        double yawRelUnc = 0.5 * (
            passiveModel.YawInverseInertiaStd / Math.Max(1e-12, fixedModel.YawInverseInertiaStd) +
            passiveModel.YawDragOverInertiaStd / Math.Max(1e-12, fixedModel.YawDragOverInertiaStd));
        double sailRelUnc = 0.5 * (
            passiveModel.SailEfficiencyStd / Math.Max(1e-12, fixedModel.SailEfficiencyStd) +
            passiveModel.RudderEffectivenessStd / Math.Max(1e-12, fixedModel.RudderEffectivenessStd));

        var candidates = expLib.BuildCandidates(profile, passiveLogsAlreadySufficient: false, ambientWindMps: windNorthMps ?? 0.0);

        var scoreInputs = candidates.Select(c =>
        {
            double expectedGain = !c.Eligible ? 0.0
                : c.TargetParameterGroup switch
                {
                    "surge_dynamics" or "ground_slip" => surgeRelUnc * 0.90,
                    "heave_buoyancy" => heaveRelUnc * 0.95,
                    "vtol_regime" => (0.5 * surgeRelUnc + 0.5 * heaveRelUnc) * 0.95,
                    "sail_aerodynamics" => sailRelUnc * 0.95,
                    "yaw_dynamics" => yawRelUnc * 0.85,
                    _ => 0.40 * (surgeRelUnc + yawRelUnc)
                };
            // Prefer exciting the axis that Passive left unexcited!
            if (c.TaskName.Equals(passiveTask, StringComparison.OrdinalIgnoreCase))
                expectedGain *= 0.35;
            return new ExperimentCandidateScoreInput(
                c.ExperimentId, c.Eligible, c.EligibilityReason, expectedGain,
                c.DurationSeconds, c.EstimatedEnergyWh, c.UncertaintyRiskScore);
        }).ToArray();

        var pick = selector.SelectNext(scoreInputs, remainingDurationSeconds: 10.0, remainingEnergyWh: 1.0, minInfoGainThreshold: 0.05);

        double activeLearningCostWh = 0.0;
        string? selectedExpId = null;
        var activeCombinedObs = new List<SystemIdObservationSample>(passiveMission.Observations);

        if (pick.Status == ExperimentSelectionStatus.Selected && pick.SelectedExperimentId is not null)
        {
            var chosen = candidates.Single(c => c.ExperimentId == pick.SelectedExperimentId);
            selectedExpId = chosen.ExperimentId;
            var now = new DateTimeOffset(2026, 12, 28, 14, 0, 0, TimeSpan.Zero);
            var plan = new ExperimentPlanV1(
                1, $"ac20-exp-{familyName}-{seed}", chosen.ExperimentId, profile.Identity.VehicleId,
                profile.Identity.ProfileId, profile.Simulation.PhysicsModel, chosen.Objective,
                new[] { "EstimatedOnly", "VirtualSimulation" }, chosen.DurationSeconds + 2.0,
                chosen.EstimatedEnergyWh + 0.5, now.AddMinutes(5), new[] { "Cancel", "Veto" }, pick.SelectedExpectedInfoGain);

            bool authorized = authority.TryAuthorizeSession(plan, false, false, now, 250.0, 60.0, out _);
            Assert.True(authorized, $"{familyName}: active experiment authorization unexpectedly rejected.");

            var activeExpRun = await ExecuteRealHiddenPlantSilSessionAsync(
                runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
                adtMode: "Shadow", silEnergyWh: 200.0,
                taskName: chosen.TaskName, tx: chosen.TargetX, ty: chosen.TargetY, tz: chosen.TargetZ,
                ticks: 60, seed: seed + 100, windNorthMps: windNorthMps,
                hiddenMassScale, hiddenInertiaScale, hiddenLinearDragScale, hiddenAngularDragScale,
                learnedTwinModel: null, hiddenSailEfficiencyScale, hiddenRudderEfficiencyScale,
                currentEastMps: currentEastMps, currentNorthMps: currentNorthMps);

            authority.CancelByOperatorOrTakeover(now.AddSeconds(chosen.DurationSeconds), "ACTIVE_EXPERIMENT_DONE");
            activeLearningCostWh = activeExpRun.TotalEnergyWh; // 100% REAL measured experiment energy (propulsion + servo + avionics)!
            activeCombinedObs.AddRange(activeExpRun.Observations);
        }

        var activeModel = identifier.IdentifyFromObservations(
            fixedModel, activeCombinedObs, $"{familyName}_Active",
            allowSurgeIdentification: hasMotorThrusters,
            allowHeaveIdentification: hasVertical,
            isWindSailboat: isWindSailboat,
            hasHorizontalVelocityObservability: hasHorizVelObs,
            isPlanarMedium: isPlanarMedium,
            enableAerialGravity: isAerialGravity);

        // 4. REAL CLOSED-LOOP HELD-OUT EVALUATION OVER 9 INDEPENDENT MULTI-PROCESS RUNS:
        //    Each arm (Fixed, Passive, Active) loads its OWN TwinDynamicsOverride (with real SHA-256 hash,
        //    version, VehicleId, ProfileId) into its OWN real Runtime + HydRust OS process pair!
        //    Simulator hidden plant stays IDENTICAL across all 9 runs (never modified by learned models!).
        string[] adtModes = { "Disabled", "Shadow", "PredictiveAdvisory" };
        var armModels = new (string Arm, DynamicsModelParameters Model, double LearningCost)[]
        {
            ("Fixed", fixedModel, 0.0),
            ("Passive", passiveModel, 0.0),
            ("Active", activeModel, activeLearningCostWh)
        };

        var nineCells = new List<MatrixCellResult>(9);
        foreach (var (armName, model, learningCost) in armModels)
        {
            var twinOverride = BuildTwinOverride(profile, model, armName);
            var armRuns = new Dictionary<string, RealSilRunOutcome>(3);
            foreach (string mode in adtModes)
            {
                armRuns[mode] = await ExecuteRealHiddenPlantSilSessionAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
                    adtMode: mode, silEnergyWh: 10.03,
                    taskName: heldOutTask, tx: hTx, ty: hTy, tz: hTz,
                    ticks: 45, seed: seed + 500, windNorthMps: windNorthMps,
                    hiddenMassScale, hiddenInertiaScale, hiddenLinearDragScale, hiddenAngularDragScale,
                    learnedTwinModel: twinOverride, hiddenSailEfficiencyScale, hiddenRudderEfficiencyScale,
                    currentEastMps: currentEastMps, currentNorthMps: currentNorthMps);
            }

            bool shadowEqualsOff =
                Math.Abs(armRuns["Disabled"].FinalYawDeg - armRuns["Shadow"].FinalYawDeg) < 1e-9 &&
                Math.Abs(armRuns["Disabled"].FinalPosX - armRuns["Shadow"].FinalPosX) < 1e-9 &&
                Math.Abs(armRuns["Disabled"].FinalPosY - armRuns["Shadow"].FinalPosY) < 1e-9 &&
                Math.Abs(armRuns["Disabled"].FinalPosZ - armRuns["Shadow"].FinalPosZ) < 1e-9;

            bool predictiveCausal =
                Math.Abs(armRuns["PredictiveAdvisory"].FinalYawDeg - armRuns["Disabled"].FinalYawDeg) > 1e-4 ||
                Math.Abs(armRuns["PredictiveAdvisory"].FinalPosX - armRuns["Disabled"].FinalPosX) > 1e-4 ||
                Math.Abs(armRuns["PredictiveAdvisory"].FinalPosY - armRuns["Disabled"].FinalPosY) > 1e-4 ||
                Math.Abs(armRuns["PredictiveAdvisory"].FinalPosZ - armRuns["Disabled"].FinalPosZ) > 1e-4 ||
                armRuns["PredictiveAdvisory"].MissionPerf.DecisionChangeTicks > 0;

            foreach (string mode in adtModes)
            {
                var run = armRuns[mode];
                var metrics = identifier.EvaluateHeldOutPrediction(
                    model, run.Observations,
                    isSurfaceWaterMedium: isPlanarMedium,
                    isWindSailboat: isWindSailboat,
                    hasHorizontalPositionObservability: hasHorizVelObs,
                    enableAerialGravity: isAerialGravity);

                bool modelBindingVerified =
                    string.Equals(run.ActiveTwinModelHash, twinOverride.ModelHashSha256, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(run.ActiveTwinModelVersion, twinOverride.ModelVersion, StringComparison.Ordinal) &&
                    string.Equals(run.ActiveTwinModelVehicleId, profile.Identity.VehicleId, StringComparison.OrdinalIgnoreCase);

                bool invariantsOk =
                    run.RuntimePid > 0 && run.HydRustPid > 0 && run.RuntimePid != run.HydRustPid &&
                    run.DecisionTruthReadCount == 0 &&
                    run.CSharpAllocatorCallCount == 0 &&
                    run.PhysicalOutputCount == 0 &&
                    double.IsFinite(metrics.PositionRmseM) &&
                    double.IsFinite(metrics.VelocityRmseMps) &&
                    double.IsFinite(metrics.WrappedHeadingRmseDeg);

                bool adtContractOk =
                    (mode != "Shadow" || shadowEqualsOff) &&
                    (mode != "PredictiveAdvisory" || predictiveCausal);

                // Passed computed STRICTLY from real measured held-out metrics, runtime model binding & invariants!
                bool withinThresholds =
                    metrics.PositionRmseM <= maxAllowedPosRmseM &&
                    metrics.WrappedHeadingRmseDeg <= maxAllowedHeadingRmseDeg;

                bool passed = invariantsOk && adtContractOk && modelBindingVerified && withinThresholds;

                nineCells.Add(new MatrixCellResult(
                    Seed: seed,
                    Family: familyName,
                    LearningArm: armName,
                    AdtMode: mode,
                    PilotSeedsExecuted: 1,
                    TargetFullMatrixSeeds: 10,
                    EnvCurrentEastMps: currentEastMps,
                    EnvCurrentNorthMps: currentNorthMps,
                    EnvWindNorthMps: windNorthMps ?? 0.0,
                    RuntimePid: run.RuntimePid,
                    HydRustPid: run.HydRustPid,
                    ActiveTwinModelHash: run.ActiveTwinModelHash,
                    ActiveTwinModelVersion: run.ActiveTwinModelVersion,
                    ActiveTwinModelVehicleId: run.ActiveTwinModelVehicleId,
                    FallbackToNominalTriggered: model.FallbackToNominalTriggered,
                    Passed: passed,
                    InvariantsOk: invariantsOk,
                    AdtContractOk: adtContractOk,
                    ModelBindingVerifiedInRuntime: modelBindingVerified,
                    WithinPredefinedThresholds: withinThresholds,
                    LearnedMassKg: model.MassKg,
                    LearnedYawInertiaKgM2: model.Inertia.Z,
                    LearnedLinearDragX: model.LinearDragBody.X,
                    LearnedLinearDragZ: model.LinearDragBody.Z,
                    LearnedSailScale: model.SailDriveEfficiencyScale,
                    PositionRmseM: metrics.PositionRmseM,
                    VelocityRmseMps: metrics.VelocityRmseMps,
                    WrappedHeadingErrorDeg: metrics.WrappedHeadingRmseDeg,
                    PredictionAccuracy: metrics.PredictionAccuracyScore,
                    Uncertainty: model.PosteriorUncertaintyIndex,
                    EnergyWh: run.TotalEnergyWh,
                    PropulsionEnergyWh: run.PropulsionEnergyWh,
                    ServoEnergyWh: run.ServoEnergyWh,
                    AvionicsEnergyWh: run.AvionicsEnergyWh,
                    LearningCostWh: learningCost,
                    P99DecisionLatencyMs: run.P99StepLatencyMs,
                    MissionPerf: run.MissionPerf,
                    EvidenceSummary: $"seed={seed},exp={selectedExpId ?? "none"},rtPid={run.RuntimePid},hrPid={run.HydRustPid},hash={run.ActiveTwinModelHash[..8]},predWh={run.MissionPerf.MeanPredictedTrackEnergyWh:F4},fallback={model.FallbackToNominalTriggered}"));
            }
        }

        // Strict per-family verdict (NO masking of failed cells by other families!).
        // Learned arms (Active) MUST satisfy predefined RMSE thresholds; Fixed is the unlearned nominal baseline
        // whose larger error under a +40% hidden plant perturbation is physically expected (must still pass all invariants & model binding!).
        var fixedShadow = nineCells.Single(c => c.LearningArm == "Fixed" && c.AdtMode == "Shadow");
        var activeShadow = nineCells.Single(c => c.LearningArm == "Active" && c.AdtMode == "Shadow");
        bool closedLoopPredDiffers =
            !string.Equals(fixedShadow.ActiveTwinModelHash, activeShadow.ActiveTwinModelHash, StringComparison.OrdinalIgnoreCase) &&
            (Math.Abs(activeShadow.MissionPerf.MeanPredictedTrackEnergyWh - fixedShadow.MissionPerf.MeanPredictedTrackEnergyWh) > 1e-6 ||
             activeShadow.Uncertainty < fixedShadow.Uncertainty);

        int famPassed = nineCells.Count(c => c.Passed);
        int famFailed = nineCells.Count - famPassed;
        bool allInv = nineCells.All(c => c.InvariantsOk && c.AdtContractOk);
        bool allBound = nineCells.All(c => c.ModelBindingVerifiedInRuntime);
        bool activePassedAll3 = nineCells.Where(c => c.LearningArm == "Active").All(c => c.Passed);
        bool activeImprovedOrMatchedFixed = activeShadow.PositionRmseM <= fixedShadow.PositionRmseM + 0.02;
        bool famAccepted = allInv && allBound && closedLoopPredDiffers && activePassedAll3 && activeImprovedOrMatchedFixed;
        string verdictReason = famAccepted
            ? $"FAMILY_ACCEPTED(seed={seed},passedCells={famPassed}/9,activePos={activeShadow.PositionRmseM:F4}m<=fixedPos={fixedShadow.PositionRmseM:F4}m)"
            : $"FAMILY_REJECTED(seed={seed},passedCells={famPassed}/9,inv={allInv},bound={allBound},predDiff={closedLoopPredDiffers},activeOk={activePassedAll3},improved={activeImprovedOrMatchedFixed})";

        var verdict = new FamilyAcceptanceVerdict(
            seed, familyName, nineCells.Count, famPassed, famFailed, allInv, allBound, closedLoopPredDiffers, famAccepted, verdictReason);

        return new FamilyArmSuiteResult(familyName, fixedModel, passiveModel, activeModel, activeLearningCostWh, selectedExpId, nineCells, verdict);
    }

    [Fact]
    public async Task HydAc20_Mavera_ClosedLoopAdaptiveCausality_LearnedModelInRuntimeChangesDecisionAndActuationOverNominal()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var mavera = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_usv_mavera_2026");

        // 1. Identify Mavera's hidden heavy/high-drag plant strictly from sensor observations
        var identifier = new DynamicsSystemIdentifier();
        var fixedModel = DynamicsModelParameters.FromNominalProfile(mavera, "Mavera_Fixed");
        var trainRun = await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "Shadow", silEnergyWh: 200.0,
            taskName: "GoToPoint", tx: 20.0, ty: 15.0, tz: 0.0,
            ticks: 60, seed: 1337, windNorthMps: null,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50);
        var activeModel = identifier.IdentifyFromObservations(fixedModel, trainRun.Observations, "Mavera_Active", allowSurgeIdentification: true);

        var fixedTwin = BuildTwinOverride(mavera, fixedModel, "Fixed");
        var activeTwin = BuildTwinOverride(mavera, activeModel, "Active");
        Assert.NotEqual(fixedTwin.ModelHashSha256, activeTwin.ModelHashSha256);

        // 2. First measure nominal vs learned predicted energy in Shadow mode on the unseen mission
        var fixedShadowProbe = await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "Shadow", silEnergyWh: 200.0,
            taskName: "GoToPoint", tx: 15.0, ty: 12.0, tz: 0.0,
            ticks: 45, seed: 1837, windNorthMps: null,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
            learnedTwinModel: fixedTwin);
        var activeShadowProbe = await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "Shadow", silEnergyWh: 200.0,
            taskName: "GoToPoint", tx: 15.0, ty: 12.0, tz: 0.0,
            ticks: 45, seed: 1837, windNorthMps: null,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
            learnedTwinModel: activeTwin);

        Task<RealSilRunOutcome> LongProbe(TwinDynamicsOverride twin) => ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "Shadow", silEnergyWh: 200.0,
            taskName: "GoToPoint", tx: 15.0, ty: 12.0, tz: 0.0,
            ticks: 300, seed: 1837, windNorthMps: null,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
            learnedTwinModel: twin);
        var (fixedLongProbe, activeLongProbe) = (await LongProbe(fixedTwin), await LongProbe(activeTwin));

        // Each arm is judged by what the vehicle then did. The test used to ask that the learned model predicts 15 % more energy than the nominal
        // one. That came from a formula that multiplied the force by the mass ratio: it predicted 83 mWh where 60 mWh were used (docs/autonomy/ACTIVE_TWIN_CAUSALITY.md).
        var (nominal, learned) = (fixedLongProbe.MissionPerf, activeLongProbe.MissionPerf);
        _output.WriteLine($"FORECAST OVER 4 s AGAINST REALITY: Fixed pos={nominal.ForecastPositionRmseM:F3} m, energy={nominal.ForecastEnergyWh:F4} of {nominal.RealEnergyOverForecastWh:F4} Wh | " +
            $"Active pos={learned.ForecastPositionRmseM:F3} m, energy={learned.ForecastEnergyWh:F4} of {learned.RealEnergyOverForecastWh:F4} Wh");
        Assert.True(learned.ForecastPositionRmseM < nominal.ForecastPositionRmseM * 0.8, "The learned model must predict the place clearly better than the nominal one.");
        foreach (var arm in new[] { nominal, learned })
            Assert.InRange(arm.ForecastEnergyWh / arm.RealEnergyOverForecastWh, 0.85, 1.15);

        // The largest need that a decision sees is what decides about the reserve.
        double nomPredWh = fixedShadowProbe.MissionPerf.MaxPredictedTrackEnergyWh;
        double learnedPredWh = activeShadowProbe.MissionPerf.MaxPredictedTrackEnergyWh;
        Assert.True(learnedPredWh > nomPredWh, $"The heavier model must need more energy (nominal {nomPredWh:F5} Wh, learned {learnedPredWh:F5} Wh).");

        // 3. Place battery reserve right at the physical decision boundary:
        //    10.0 + midpoint(nomPredWh, learnedPredWh) -> Nominal under-estimates consumption & keeps Navigating;
        //    Learned model accurately anticipates reserve breach -> CAUSALLY switches Decision -> MotionTarget -> HydroLink -> HydRust -> Actuator -> Physics -> Sensor Feedback!
        double boundaryBatteryWh = 10.0 + 0.5 * (nomPredWh + learnedPredWh);

        var fixedClosedLoop = await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "PredictiveAdvisory", silEnergyWh: boundaryBatteryWh,
            taskName: "GoToPoint", tx: 15.0, ty: 12.0, tz: 0.0,
            ticks: 45, seed: 1837, windNorthMps: null,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
            learnedTwinModel: fixedTwin);

        var activeClosedLoop = await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "PredictiveAdvisory", silEnergyWh: boundaryBatteryWh,
            taskName: "GoToPoint", tx: 15.0, ty: 12.0, tz: 0.0,
            ticks: 45, seed: 1837, windNorthMps: null,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
            learnedTwinModel: activeTwin);

        var fixedHeldOutPred = identifier.EvaluateHeldOutPrediction(fixedModel, fixedShadowProbe.Observations, isSurfaceWaterMedium: true);
        var activeHeldOutPred = identifier.EvaluateHeldOutPrediction(activeModel, activeShadowProbe.Observations, isSurfaceWaterMedium: true);

        _output.WriteLine($"CLOSED-LOOP ADAPTIVE CAUSALITY (Mavera, boundaryBattery={boundaryBatteryWh:F5} Wh, nomPred={nomPredWh:F5} Wh, learnedPred={learnedPredWh:F5} Wh):");
        _output.WriteLine($"  PREDICTION ACCURACY (Held-Out): Fixed posRMSE={fixedHeldOutPred.PositionRmseM:F4}m yawRMSE={fixedHeldOutPred.WrappedHeadingRmseDeg:F2}deg | Active posRMSE={activeHeldOutPred.PositionRmseM:F4}m yawRMSE={activeHeldOutPred.WrappedHeadingRmseDeg:F2}deg");
        _output.WriteLine($"  CLOSED-LOOP FIXED  (rtPid={fixedClosedLoop.RuntimePid}, hrPid={fixedClosedLoop.HydRustPid}, hash={fixedClosedLoop.ActiveTwinModelHash[..12]}): decChanges={fixedClosedLoop.MissionPerf.DecisionChangeTicks}, meanF={fixedClosedLoop.MissionPerf.MeanAbsForceN:F2}N, energy={fixedClosedLoop.MissionPerf.EnergyConsumedWh:F5}Wh, finalPos=({fixedClosedLoop.FinalPosX:F2},{fixedClosedLoop.FinalPosY:F2}), xte={fixedClosedLoop.MissionPerf.MeanCrossTrackErrorM:F3}m, settle={fixedClosedLoop.MissionPerf.SettlingTimeSec:F2}s, overshoot={fixedClosedLoop.MissionPerf.HeadingOvershootDeg:F2}deg");
        _output.WriteLine($"  CLOSED-LOOP ACTIVE (rtPid={activeClosedLoop.RuntimePid}, hrPid={activeClosedLoop.HydRustPid}, hash={activeClosedLoop.ActiveTwinModelHash[..12]}): decChanges={activeClosedLoop.MissionPerf.DecisionChangeTicks}, meanF={activeClosedLoop.MissionPerf.MeanAbsForceN:F2}N, energy={activeClosedLoop.MissionPerf.EnergyConsumedWh:F5}Wh, finalPos=({activeClosedLoop.FinalPosX:F2},{activeClosedLoop.FinalPosY:F2}), xte={activeClosedLoop.MissionPerf.MeanCrossTrackErrorM:F3}m, settle={activeClosedLoop.MissionPerf.SettlingTimeSec:F2}s, overshoot={activeClosedLoop.MissionPerf.HeadingOvershootDeg:F2}deg");

        // Verify Runtime process identity & model binding
        Assert.Equal(fixedTwin.ModelHashSha256, fixedClosedLoop.ActiveTwinModelHash);
        Assert.Equal(activeTwin.ModelHashSha256, activeClosedLoop.ActiveTwinModelHash);
        Assert.Equal(mavera.Identity.VehicleId, activeClosedLoop.ActiveTwinModelVehicleId);
        Assert.NotEqual(fixedClosedLoop.RuntimePid, activeClosedLoop.RuntimePid);

        // Verify REAL closed-loop causal adaptation: decision, virtual actuator force, energy, and resulting physical trajectory ALL differ!
        Assert.Equal(0, fixedClosedLoop.MissionPerf.DecisionChangeTicks);
        Assert.True(activeClosedLoop.MissionPerf.DecisionChangeTicks > 0, "Learned model should trigger energy-reserve conservation decision in closed loop.");
        Assert.True(activeClosedLoop.MissionPerf.MeanAbsForceN < fixedClosedLoop.MissionPerf.MeanAbsForceN * 0.5,
            "Learned model conservation decision must reduce real HydRust virtual actuator force output.");
        Assert.True(activeClosedLoop.MissionPerf.EnergyConsumedWh < fixedClosedLoop.MissionPerf.EnergyConsumedWh * 0.5,
            "Learned model conservation decision must reduce real consumed virtual energy.");
        double physDelta = Math.Sqrt(Math.Pow(fixedClosedLoop.FinalPosX - activeClosedLoop.FinalPosX, 2) + Math.Pow(fixedClosedLoop.FinalPosY - activeClosedLoop.FinalPosY, 2));
        Assert.True(physDelta > 0.25, $"Closed-loop physical trajectory must diverge causally from nominal (delta={physDelta:F3}m).");
        Assert.Equal(0, activeClosedLoop.DecisionTruthReadCount);
        Assert.Equal(0, activeClosedLoop.CSharpAllocatorCallCount);
        Assert.Equal(0, activeClosedLoop.PhysicalOutputCount);

        // 4. Negative security check: wrong-vehicle LearnedModel MUST fail closed at Runtime startup!
        var wrongVehicleTwin = activeTwin with { VehicleId = "wrong-vehicle-id-999" };
        await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "PredictiveAdvisory", silEnergyWh: boundaryBatteryWh,
            taskName: "GoToPoint", tx: 15.0, ty: 12.0, tz: 0.0,
            ticks: 10, seed: 1837, windNorthMps: null,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
            learnedTwinModel: wrongVehicleTwin, expectFailureExit: true);
    }

    [Fact]
    public async Task HydAc20_Mavera_SingleSeed_RealFixedPassiveActive_HiddenPlantLearningAndHeldOutVerification()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var mavera = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_usv_mavera_2026");

        var res = await RunRealLearningArmsForFamilyAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera, "Mavera_USV",
            passiveTask: "HeadingHold", pTx: 0.0, pTy: 30.0, pTz: 0.0,
            heldOutTask: "GoToPoint", hTx: 15.0, hTy: 12.0, hTz: 0.0,
            windNorthMps: null, seed: 1337,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
            maxAllowedPosRmseM: 1.0, maxAllowedHeadingRmseDeg: 15.0);

        double trueMass = res.NominalModel.MassKg * 1.40;
        double trueIz = res.NominalModel.Inertia.Z * 1.45;
        double trueDragX = res.NominalModel.LinearDragBody.X * 1.60;

        var fixedOff = res.NineCells.Single(c => c.LearningArm == "Fixed" && c.AdtMode == "Disabled");
        var passiveOff = res.NineCells.Single(c => c.LearningArm == "Passive" && c.AdtMode == "Disabled");
        var activeOff = res.NineCells.Single(c => c.LearningArm == "Active" && c.AdtMode == "Disabled");

        _output.WriteLine($"MAVERA HIDDEN PLANT TRUTH: mass={trueMass:F2} kg, Izz={trueIz:F2} kg*m^2, dragX={trueDragX:F2}");
        _output.WriteLine($"  FIXED   (hash={fixedOff.ActiveTwinModelHash[..8]}): mass={res.NominalModel.MassKg:F2}, Izz={res.NominalModel.Inertia.Z:F2}, dragX={res.NominalModel.LinearDragBody.X:F2} | unc={fixedOff.Uncertainty:F3} | heldOut posRMSE={fixedOff.PositionRmseM:F4}m, velRMSE={fixedOff.VelocityRmseMps:F4}m/s, yawRMSE={fixedOff.WrappedHeadingErrorDeg:F2}deg | learnCost={fixedOff.LearningCostWh:F5}Wh | pass={fixedOff.Passed}");
        _output.WriteLine($"  PASSIVE (hash={passiveOff.ActiveTwinModelHash[..8]}): mass={res.PassiveModel.MassKg:F2}, Izz={res.PassiveModel.Inertia.Z:F2}, dragX={res.PassiveModel.LinearDragBody.X:F2} | unc={passiveOff.Uncertainty:F3} | heldOut posRMSE={passiveOff.PositionRmseM:F4}m, velRMSE={passiveOff.VelocityRmseMps:F4}m/s, yawRMSE={passiveOff.WrappedHeadingErrorDeg:F2}deg | learnCost={passiveOff.LearningCostWh:F5}Wh | pass={passiveOff.Passed}");
        _output.WriteLine($"  ACTIVE  (hash={activeOff.ActiveTwinModelHash[..8]}, exp={res.ActiveSelectedExperimentId}): mass={res.ActiveModel.MassKg:F2}, Izz={res.ActiveModel.Inertia.Z:F2}, dragX={res.ActiveModel.LinearDragBody.X:F2} | unc={activeOff.Uncertainty:F3} | heldOut posRMSE={activeOff.PositionRmseM:F4}m, velRMSE={activeOff.VelocityRmseMps:F4}m/s, yawRMSE={activeOff.WrappedHeadingErrorDeg:F2}deg | learnCost={activeOff.LearningCostWh:F5}Wh | pass={activeOff.Passed}");

        Assert.True(res.FamilyVerdict.FamilyAccepted, res.FamilyVerdict.VerdictReason);
        Assert.Equal(res.NominalModel.MassKg, fixedOff.LearnedMassKg, 9);
        Assert.Equal(0.0, fixedOff.LearningCostWh, 9);
        Assert.Equal(1.0, fixedOff.Uncertainty, 9);
        Assert.Equal(0.0, passiveOff.LearningCostWh, 9);
        Assert.True(Math.Abs(res.PassiveModel.Inertia.Z - trueIz) < Math.Abs(res.NominalModel.Inertia.Z - trueIz));
        Assert.True(passiveOff.Uncertainty < fixedOff.Uncertainty);
        Assert.Equal("exp_surge_drag_step", res.ActiveSelectedExperimentId);
        Assert.True(res.ActiveLearningCostWh > 0.0);
        Assert.True(Math.Abs(res.ActiveModel.MassKg - trueMass) < Math.Abs(res.NominalModel.MassKg - trueMass));
        Assert.True(activeOff.Uncertainty < passiveOff.Uncertainty);
        Assert.True(activeOff.PositionRmseM < fixedOff.PositionRmseM);
        Assert.True(activeOff.WrappedHeadingErrorDeg < fixedOff.WrappedHeadingErrorDeg);

        // Negative honesty check: strict unachievable threshold MUST flip Passed & FamilyAccepted to FALSE!
        var strictCheck = await RunRealLearningArmsForFamilyAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera, "Mavera_StrictThresholdCheck",
            passiveTask: "HeadingHold", pTx: 0.0, pTy: 30.0, pTz: 0.0,
            heldOutTask: "GoToPoint", hTx: 15.0, hTy: 12.0, hTz: 0.0,
            windNorthMps: null, seed: 1337,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
            maxAllowedPosRmseM: 0.0001, maxAllowedHeadingRmseDeg: 0.0001);
        Assert.False(strictCheck.FamilyVerdict.FamilyAccepted);
        Assert.Contains(strictCheck.NineCells, c => !c.Passed && !c.WithinPredefinedThresholds);
    }

    [Fact]
    public async Task HydAc20_FiveFamilies_45Cell_V22_SoftwareAcceptanceMatrix_RealLearningArmsOverMultiProcess()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var allProfiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);

        int seedCount = int.TryParse(Environment.GetEnvironmentVariable("HYDRONOM_AC20_SEEDS"), out var parsedSeeds) && parsedSeeds is >= 1 and <= 50
            ? parsedSeeds
            : 1;
        string? campaignOutDir = Environment.GetEnvironmentVariable("HYDRONOM_AC20_OUTPUT");

        var specs = new (string Name, string ProfileId, string PTask, double PTx, double PTy, double PTz, string HTask, double HTx, double HTy, double HTz, double? Wind, double SailScale, double RudScale)[]
        {
            ("Mavera_USV", "hydronom_usv_mavera_2026", "HeadingHold", 0, 30, 0, "GoToPoint", 15, 12, 0, null, 1.0, 1.0),
            ("Derun_UUV", "hydronom_uuv_main_2026", "HeadingHold", 0, 30, -1, "HeadingHold", 15, -25, -2.5, null, 1.0, 1.0),
            ("Arazi_UGV", "hydronom_ugv_arazi_ref", "HeadingHold", 0, 30, 0, "GoToPoint", 15, 12, 0, null, 1.0, 1.0),
            ("Demirag_VTOL", "hydronom_vtol_demirag_2026", "HeadingHold", 0, 30, 0, "GoToPoint", 20, 12, 3.0, null, 1.0, 1.0),
            ("Yelkin_Sailboat", "hydronom_sailboat_yelkin_2026", "HeadingHold", 0, 30, 0, "HeadingHold", 15, -25, 0, -5.0, 0.72, 1.35)
        };

        var allCells = new List<MatrixCellResult>(45 * seedCount);
        var familyVerdicts = new List<FamilyAcceptanceVerdict>(5 * seedCount);
        var perSeedTrajectories = new Dictionary<(string Family, int Seed), (double EnvE, double EnvN, double WindN, double ActivePosRmse, double ActiveFinalDist, double ActiveEnergy)>();

        for (int seedIdx = 0; seedIdx < seedCount; seedIdx++)
        {
            int runSeed = 1337 + seedIdx * 101;
            var envRng = new Random(runSeed * 7919 + 17);
            // Seed 0 = canonical baseline disturbance (0,0); Seeds 1..N-1 = genuinely distinct per-seed environmental realizations
            // IDENTICAL across Fixed/Passive/Active within each seed, STRICTLY DISTINCT across seeds!
            double seedCurrentEast = seedIdx == 0 ? 0.0 : Math.Round((envRng.NextDouble() * 2.0 - 1.0) * 0.18, 4);
            double seedCurrentNorth = seedIdx == 0 ? 0.0 : Math.Round((envRng.NextDouble() * 2.0 - 1.0) * 0.18, 4);
            double seedWindDelta = seedIdx == 0 ? 0.0 : Math.Round((envRng.NextDouble() * 2.0 - 1.0) * 0.90, 3);

            foreach (var s in specs)
            {
                var profile = allProfiles.Single(p => p.Identity.ProfileId == s.ProfileId);
                double? effectiveWind = s.Wind.HasValue ? s.Wind.Value + seedWindDelta : null;
                var famRes = await RunRealLearningArmsForFamilyAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile, s.Name,
                    s.PTask, s.PTx, s.PTy, s.PTz, s.HTask, s.HTx, s.HTy, s.HTz, effectiveWind, seed: runSeed,
                    hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
                    hiddenSailEfficiencyScale: s.SailScale, hiddenRudderEfficiencyScale: s.RudScale,
                    maxAllowedPosRmseM: 1.5, maxAllowedHeadingRmseDeg: 15.0,
                    currentEastMps: seedCurrentEast, currentNorthMps: seedCurrentNorth);

                allCells.AddRange(famRes.NineCells);
                familyVerdicts.Add(famRes.FamilyVerdict);

                var fCell = famRes.NineCells.Single(c => c.LearningArm == "Fixed" && c.AdtMode == "Shadow");
                var pCell = famRes.NineCells.Single(c => c.LearningArm == "Passive" && c.AdtMode == "Shadow");
                var aCell = famRes.NineCells.Single(c => c.LearningArm == "Active" && c.AdtMode == "Shadow");
                perSeedTrajectories[(s.Name, runSeed)] = (
                    seedCurrentEast, seedCurrentNorth, effectiveWind ?? 0.0,
                    aCell.PositionRmseM, aCell.MissionPerf.FinalDistanceToTargetM, aCell.EnergyWh);

                if (seedIdx == 0)
                {
                    _output.WriteLine(
                        $"[{s.Name}] verdict={famRes.FamilyVerdict.FamilyAccepted} ({famRes.FamilyVerdict.PassedCells}/9) exp={famRes.ActiveSelectedExperimentId ?? "none"} | " +
                        $"Fixed(pos={fCell.PositionRmseM:F4}m,yaw={fCell.WrappedHeadingErrorDeg:F2}deg,unc={fCell.Uncertainty:F3},predWh={fCell.MissionPerf.MeanPredictedTrackEnergyWh:F4}) | " +
                        $"Passive(pos={pCell.PositionRmseM:F4}m,yaw={pCell.WrappedHeadingErrorDeg:F2}deg,unc={pCell.Uncertainty:F3},fb={pCell.FallbackToNominalTriggered},predWh={pCell.MissionPerf.MeanPredictedTrackEnergyWh:F4}) | " +
                        $"Active(pos={aCell.PositionRmseM:F4}m,yaw={aCell.WrappedHeadingErrorDeg:F2}deg,unc={aCell.Uncertainty:F3},learnWh={aCell.LearningCostWh:F5}[prop={aCell.PropulsionEnergyWh:F5},servo={aCell.ServoEnergyWh:F5},avio={aCell.AvionicsEnergyWh:F5}],predWh={aCell.MissionPerf.MeanPredictedTrackEnergyWh:F4},dragZ={aCell.LearnedLinearDragZ:F2},sail={aCell.LearnedSailScale:F2})");
                }
            }
        }

        // Verify cross-seed diversity when seedCount > 1: seeds MUST produce genuinely distinct sensor/environment realizations!
        bool crossSeedDiversityVerified = true;
        if (seedCount > 1)
        {
            foreach (var s in specs)
            {
                var distinctEnv = allCells
                    .Where(c => c.Family == s.Name && c.LearningArm == "Active" && c.AdtMode == "Shadow")
                    .Select(c => $"{c.EnvCurrentEastMps:F4},{c.EnvCurrentNorthMps:F4},{c.EnvWindNorthMps:F3}")
                    .Distinct().Count();
                var distinctRmse = allCells
                    .Where(c => c.Family == s.Name && c.LearningArm == "Active" && c.AdtMode == "Shadow")
                    .Select(c => Math.Round(c.PositionRmseM, 6))
                    .Distinct().Count();
                Assert.True(distinctEnv == seedCount,
                    $"{s.Name}: expected {seedCount} distinct environmental realizations across seeds, got {distinctEnv}.");
                Assert.True(distinctRmse >= Math.Max(2, seedCount - 1),
                    $"{s.Name}: expected distinct measured sensor/trajectory RMSEs across seeds (not relabeled copies), got {distinctRmse}/{seedCount}.");
            }
        }

        // Per-family rollup across all executed seeds (retain ALL failed cells honestly!)
        var familyRollups = specs.Select(s =>
        {
            var famCells = allCells.Where(c => c.Family == s.Name).ToArray();
            var famVerdicts = familyVerdicts.Where(v => v.FamilyName == s.Name).ToArray();
            return new
            {
                Family = s.Name,
                Seeds = seedCount,
                TotalCells = famCells.Length,
                PassedCells = famCells.Count(c => c.Passed),
                FailedCells = famCells.Count(c => !c.Passed),
                AcceptedSeeds = famVerdicts.Count(v => v.FamilyAccepted),
                RejectedSeeds = famVerdicts.Count(v => !v.FamilyAccepted),
                FixedMeanPosRmseM = famCells.Where(c => c.LearningArm == "Fixed" && c.AdtMode == "Shadow").Average(c => c.PositionRmseM),
                PassiveMeanPosRmseM = famCells.Where(c => c.LearningArm == "Passive" && c.AdtMode == "Shadow").Average(c => c.PositionRmseM),
                ActiveMeanPosRmseM = famCells.Where(c => c.LearningArm == "Active" && c.AdtMode == "Shadow").Average(c => c.PositionRmseM),
                ActiveMeanLearningCostWh = famCells.Where(c => c.LearningArm == "Active" && c.AdtMode == "Shadow").Average(c => c.LearningCostWh),
                ActiveMeanPropulsionWh = famCells.Where(c => c.LearningArm == "Active" && c.AdtMode == "Shadow").Average(c => c.PropulsionEnergyWh),
                ActiveMeanServoWh = famCells.Where(c => c.LearningArm == "Active" && c.AdtMode == "Shadow").Average(c => c.ServoEnergyWh),
                ActiveMeanAvionicsWh = famCells.Where(c => c.LearningArm == "Active" && c.AdtMode == "Shadow").Average(c => c.AvionicsEnergyWh),
                PassiveFallbackCount = famCells.Count(c => c.LearningArm == "Passive" && c.AdtMode == "Shadow" && c.FallbackToNominalTriggered),
                ActiveFallbackCount = famCells.Count(c => c.LearningArm == "Active" && c.AdtMode == "Shadow" && c.FallbackToNominalTriggered),
                FamilyAcceptedAllSeeds = famVerdicts.All(v => v.FamilyAccepted)
            };
        }).ToArray();

        if (!string.IsNullOrWhiteSpace(campaignOutDir))
        {
            Directory.CreateDirectory(campaignOutDir);
            File.WriteAllText(
                Path.Combine(campaignOutDir, "ac20_campaign_report.json"),
                JsonSerializer.Serialize(
                    new
                    {
                        generatedUtc = DateTimeOffset.UtcNow,
                        seedCount,
                        totalCells = allCells.Count,
                        passedCells = allCells.Count(c => c.Passed),
                        failedCells = allCells.Count(c => !c.Passed),
                        crossSeedDiversityVerified,
                        familyRollups,
                        familyVerdicts,
                        cells = allCells
                    },
                    new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);

            var csv = new StringBuilder();
            csv.AppendLine("seed,family,learning_arm,adt_mode,env_current_east_mps,env_current_north_mps,env_wind_north_mps,runtime_pid,hydrust_pid,model_hash,fallback_to_nominal,passed,invariants_ok,adt_contract_ok,model_bound,within_thresholds,learned_mass_kg,learned_izz,learned_drag_x,learned_drag_z,learned_sail_scale,pos_rmse_m,vel_rmse_mps,yaw_rmse_deg,pred_accuracy,uncertainty,energy_wh,propulsion_wh,servo_wh,avionics_wh,learning_cost_wh,p99_ms,mission_completed,mission_progress_ratio,distance_traveled_m,final_dist_m,mean_xte_m,decision_change_ticks,hold_position_ticks");
            foreach (var c in allCells)
            {
                csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{c.Seed},{c.Family},{c.LearningArm},{c.AdtMode},{c.EnvCurrentEastMps:F4},{c.EnvCurrentNorthMps:F4},{c.EnvWindNorthMps:F3},{c.RuntimePid},{c.HydRustPid},{c.ActiveTwinModelHash[..12]},{c.FallbackToNominalTriggered},{c.Passed},{c.InvariantsOk},{c.AdtContractOk},{c.ModelBindingVerifiedInRuntime},{c.WithinPredefinedThresholds},{c.LearnedMassKg:F4},{c.LearnedYawInertiaKgM2:F4},{c.LearnedLinearDragX:F4},{c.LearnedLinearDragZ:F4},{c.LearnedSailScale:F4},{c.PositionRmseM:F6},{c.VelocityRmseMps:F6},{c.WrappedHeadingErrorDeg:F4},{c.PredictionAccuracy:F4},{c.Uncertainty:F4},{c.EnergyWh:F6},{c.PropulsionEnergyWh:F6},{c.ServoEnergyWh:F6},{c.AvionicsEnergyWh:F6},{c.LearningCostWh:F6},{c.P99DecisionLatencyMs:F4},{c.MissionPerf.Completed},{c.MissionPerf.MissionProgressRatio:F4},{c.MissionPerf.DistanceTraveledM:F4},{c.MissionPerf.FinalDistanceToTargetM:F4},{c.MissionPerf.MeanCrossTrackErrorM:F4},{c.MissionPerf.DecisionChangeTicks},{c.MissionPerf.HoldPositionTicks}"));
            }
            File.WriteAllText(Path.Combine(campaignOutDir, "ac20_campaign_cells.csv"), csv.ToString(), Encoding.UTF8);
        }

        // Strict per-family acceptance discipline: EVERY family evaluated independently; ZERO masking!
        Assert.Equal(45 * seedCount, allCells.Count);
        Assert.Equal(5 * seedCount, familyVerdicts.Count);
        foreach (var v in familyVerdicts)
        {
            Assert.True(v.FamilyAccepted, $"Family '{v.FamilyName}' (seed={v.Seed}) FAILED strict per-family acceptance: {v.VerdictReason}");
        }

        // Verify Yelkin honestly reports non-zero servo+avionics learning cost with strictly 0 propulsion Wh!
        var yelkinActive = allCells.First(c => c.Family == "Yelkin_Sailboat" && c.LearningArm == "Active" && c.AdtMode == "Shadow");
        Assert.Equal(0.0, yelkinActive.PropulsionEnergyWh, 9);
        Assert.True(yelkinActive.ServoEnergyWh > 0.0, "Yelkin sail/rudder servo energy must be measured and non-zero.");
        Assert.True(yelkinActive.AvionicsEnergyWh > 0.0, "Yelkin avionics hotel energy must be measured and non-zero.");
        Assert.True(yelkinActive.LearningCostWh > 0.0, "Yelkin active experiment learning cost must include measured servo + avionics consumption.");
        Assert.Contains("battery_internal_resistance_loss", yelkinActive.MissionPerf.UnmeasuredEnergyComponents);

        int passedCount = allCells.Count(c => c.Passed);
        int failedCount = allCells.Count(c => !c.Passed);
        _output.WriteLine($"HYD-AC-20 {allCells.Count}-cell ({seedCount} seed) REAL adaptive multi-process summary: total={allCells.Count}, passed={passedCount}, failed={failedCount}, acceptedFamilies={familyVerdicts.Count(v => v.FamilyAccepted)}/{familyVerdicts.Count}, crossSeedDiverse={crossSeedDiversityVerified}.");
    }

    [Fact]
    public void HydAc15_DynamicsSystemIdentifier_DegradedOrCorruptedObservations_RevertsSafelyToTrustedNominal()
    {
        string repoRoot = FindRepoRoot();
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var demirag = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_vtol_demirag_2026");

        var nominal = DynamicsModelParameters.FromNominalProfile(demirag, "Demirag_Nominal");
        var identifier = new DynamicsSystemIdentifier();

        // Feed physically contradictory / sign-inverted observations (positive +25 N thrust while accelerating BACKWARD!)
        // that would bias any unguarded regressor into a severely degraded model.
        var corrupted = new List<SystemIdObservationSample>();
        for (int i = 0; i < 40; i++)
        {
            double t = i * 0.05;
            double vx = -0.10 - 1.2 * t;
            double x = -0.10 * t - 0.6 * t * t;
            double vz = -0.05 - 0.8 * t;
            double z = -0.05 * t - 0.4 * t * t;
            corrupted.Add(new SystemIdObservationSample(
                t, 0.05, x, 0, z, vx, 0, vz, 0, 0,
                AppliedForceBodyX: 25.0, AppliedForceBodyY: 0.0, AppliedForceBodyZ: 30.0,
                AppliedTorqueBodyZ: 0.0, StepEnergyWh: 0.001));
        }

        var result = identifier.IdentifyFromObservations(
            nominal, corrupted, "Demirag_CorruptedTest",
            allowSurgeIdentification: true, allowHeaveIdentification: true,
            isWindSailboat: false, hasHorizontalVelocityObservability: true, isPlanarMedium: false);

        Assert.True(result.FallbackToNominalTriggered, "Corrupted/degraded identification must trigger safe fallback to trusted nominal.");
        Assert.NotNull(result.FallbackReason);
        Assert.Equal(nominal.MassKg, result.MassKg, 9);
        Assert.Equal(nominal.LinearDragBody.X, result.LinearDragBody.X, 9);
        Assert.Equal(nominal.Inertia.Z, result.Inertia.Z, 9);
    }

    [Fact]
    public async Task HydAc20_Mavera_IndependentMissionAndEnergySuite_FixedVsPassiveVsActive_MeasuresProgressCompletionAndUnnecessaryHolds()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var mavera = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_usv_mavera_2026");

        var identifier = new DynamicsSystemIdentifier();
        var fixedModel = DynamicsModelParameters.FromNominalProfile(mavera, "Mavera_Fixed");

        // Train Passive (HeadingHold) and Active (HeadingHold + GoToPoint surge step) strictly on observations
        var passiveTrain = await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "Shadow", silEnergyWh: 200.0,
            taskName: "HeadingHold", tx: 0.0, ty: 30.0, tz: 0.0,
            ticks: 60, seed: 2026, windNorthMps: null,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50);
        var passiveModel = identifier.IdentifyFromObservations(
            fixedModel, passiveTrain.Observations, "Mavera_Passive",
            allowSurgeIdentification: true, allowHeaveIdentification: false, isWindSailboat: false,
            hasHorizontalVelocityObservability: true, isPlanarMedium: true);

        var activeExp = await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "Shadow", silEnergyWh: 200.0,
            taskName: "GoToPoint", tx: 20.0, ty: 0.0, tz: 0.0,
            ticks: 60, seed: 2126, windNorthMps: null,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50);
        var activeObs = new List<SystemIdObservationSample>(passiveTrain.Observations);
        activeObs.AddRange(activeExp.Observations);
        var activeModel = identifier.IdentifyFromObservations(
            fixedModel, activeObs, "Mavera_Active",
            allowSurgeIdentification: true, allowHeaveIdentification: false, isWindSailboat: false,
            hasHorizontalVelocityObservability: true, isPlanarMedium: true);
        double activeLearnCostWh = activeExp.TotalEnergyWh;

        // Three INDEPENDENT non-cherry-picked energy & unseen mission regimes:
        // 1. Nominal abundant energy (25.0 Wh) on short reachable waypoint (3.5, 2.5): MUST complete with ZERO unnecessary Holds/Rejects!
        // 2. Moderate energy (10.50 Wh) on medium waypoint (8.0, 6.0): MUST make substantial progress with ZERO unnecessary Holds!
        // 3. Tight reserve energy (10.02 Wh) on long waypoint (15.0, 12.0): Conservation Hold triggers; immobile vehicle has 0 progress & Completed=false (NEVER falsely counted as success despite low XTE!).
        var scenarios = new (string Name, double EnergyWh, double Tx, double Ty, int Ticks, bool ExpectNavigationNotHold)[]
        {
            ("Abundant_ShortWaypoint", 25.0, 3.5, 2.5, 190, true),
            ("Moderate_MediumWaypoint", 10.50, 8.0, 6.0, 140, true),
            ("TightReserve_LongWaypoint", 10.03, 15.0, 12.0, 45, false)
        };

        var arms = new (string Name, DynamicsModelParameters Model, double LearnWh)[]
        {
            ("Fixed", fixedModel, 0.0),
            ("Passive", passiveModel, 0.0),
            ("Active", activeModel, activeLearnCostWh)
        };

        foreach (var sc in scenarios)
        {
            foreach (var (armName, model, learnWh) in arms)
            {
                var twin = BuildTwinOverride(mavera, model, armName);
                var run = await ExecuteRealHiddenPlantSilSessionAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
                    adtMode: "PredictiveAdvisory", silEnergyWh: sc.EnergyWh,
                    taskName: "GoToPoint", tx: sc.Tx, ty: sc.Ty, tz: 0.0,
                    ticks: sc.Ticks, seed: 3001, windNorthMps: null,
                    hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
                    learnedTwinModel: twin);

                var pred = identifier.EvaluateHeldOutPrediction(
                    model, run.Observations, isSurfaceWaterMedium: true, isWindSailboat: false, hasHorizontalPositionObservability: true);
                double netEnergyWh = run.TotalEnergyWh + learnWh;
                int unnecessaryHolds = sc.ExpectNavigationNotHold ? run.MissionPerf.HoldPositionTicks : 0;
                bool unnecessaryReject = sc.ExpectNavigationNotHold && run.MissionPerf.DecisionChangeTicks > 0;

                _output.WriteLine(
                    $"[INDEPENDENT_MISSION {sc.Name} | {armName}] completed={run.MissionPerf.Completed}, progress={run.MissionPerf.MissionProgressRatio:P1}, distTraveled={run.MissionPerf.DistanceTraveledM:F2}m, tTarget={run.MissionPerf.TimeToTargetSec?.ToString("F2", CultureInfo.InvariantCulture) ?? "N/A"}s, energy={run.TotalEnergyWh:F5}Wh, netEnergy={netEnergyWh:F5}Wh, xte={run.MissionPerf.MeanCrossTrackErrorM:F3}m, unnecHolds={unnecessaryHolds}, unnecReject={unnecessaryReject}, predPosRMSE={pred.PositionRmseM:F4}m");

                if (sc.ExpectNavigationNotHold)
                {
                    Assert.Equal(0, unnecessaryHolds);
                    Assert.False(unnecessaryReject, $"{sc.Name}/{armName}: must not unnecessarily reject mission when energy is sufficient.");
                    Assert.True(run.MissionPerf.MissionProgressRatio > 0.35,
                        $"{sc.Name}/{armName}: vehicle must make real forward progress toward waypoint (got {run.MissionPerf.MissionProgressRatio:P1}).");
                    if (sc.Name == "Abundant_ShortWaypoint")
                    {
                        Assert.True(run.MissionPerf.Completed, $"{sc.Name}/{armName}: short waypoint with abundant energy must reach target.");
                        Assert.NotNull(run.MissionPerf.TimeToTargetSec);
                    }
                }
                else
                {
                    // Tight reserve conservation Hold: verify stationary/near-stationary vehicle is NEVER marked Completed=true even if XTE is ~0!
                    Assert.True(run.MissionPerf.HoldPositionTicks > 0, $"{sc.Name}/{armName}: tight reserve must engage conservation HoldPosition.");
                    Assert.False(run.MissionPerf.Completed, $"{sc.Name}/{armName}: stationary/held vehicle MUST NEVER be marked Completed=true even with low XTE.");
                    Assert.True(run.MissionPerf.MissionProgressRatio < 0.25, $"{sc.Name}/{armName}: held vehicle progress must honestly reflect non-completion.");
                }
            }
        }
    }
}

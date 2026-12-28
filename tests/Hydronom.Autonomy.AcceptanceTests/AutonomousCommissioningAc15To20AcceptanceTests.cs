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
public sealed class AutonomousCommissioningAc15To20AcceptanceTests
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

    private static string ResolveHydRustHostBinary(string repoRoot)
    {
        string exe = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        string rel = Path.Combine(repoRoot, "hydrust", "target", "release", exe);
        if (File.Exists(rel)) return rel;
        string dbg = Path.Combine(repoRoot, "hydrust", "target", "debug", exe);
        if (File.Exists(dbg)) return dbg;

        var psi = new ProcessStartInfo("cargo")
        {
            WorkingDirectory = repoRoot,
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("build");
        psi.ArgumentList.Add("--manifest-path");
        psi.ArgumentList.Add(Path.Combine("hydrust", "Cargo.toml"));
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add("hydrust-host");
        psi.ArgumentList.Add("--locked");
        using var p = Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit(120_000);
        Assert.True(p.ExitCode == 0, $"cargo build hydrust-host failed: {err}");
        return dbg;
    }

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

    private sealed record MatrixCellResult(
        string Family,
        string LearningArm,
        string AdtMode,
        int PilotSeedsExecuted,
        int TargetFullMatrixSeeds,
        int RuntimePid,
        int HydRustPid,
        bool Passed,
        bool InvariantsOk,
        bool AdtContractOk,
        bool WithinPredefinedThresholds,
        double LearnedMassKg,
        double LearnedYawInertiaKgM2,
        double LearnedLinearDragX,
        double PositionRmseM,
        double VelocityRmseMps,
        double WrappedHeadingErrorDeg,
        double PredictionAccuracy,
        double Uncertainty,
        double EnergyWh,
        double LearningCostWh,
        double P99DecisionLatencyMs,
        string EvidenceSummary);

    private sealed record RealSilRunOutcome(
        IReadOnlyList<SystemIdObservationSample> Observations,
        int RuntimePid,
        int HydRustPid,
        double FinalYawDeg,
        double FinalPosX,
        double FinalPosY,
        long HydRustCommandCount,
        long CSharpAllocatorCallCount,
        long PhysicalOutputCount,
        long DecisionTruthReadCount,
        double TotalEnergyWh,
        double P99StepLatencyMs);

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
        double hiddenAngularDragScale)
    {
        string cfgPath = Path.Combine(Path.GetTempPath(), $"hyd_ac20_real_{profile.Identity.ProfileId}_{adtMode}_{Guid.NewGuid():N}.json");
        var cfg = new Dictionary<string, object?>
        {
            ["Simulation"] = new Dictionary<string, object?>
            {
                ["Mode"] = "Sim",
                ["AllowExternalPoseOverride"] = false,
                ["WindNorthMps"] = windNorthMps?.ToString(CultureInfo.InvariantCulture),
                ["HiddenPlant"] = new Dictionary<string, object?>
                {
                    ["MassScale"] = hiddenMassScale.ToString(CultureInfo.InvariantCulture),
                    ["InertiaScale"] = hiddenInertiaScale.ToString(CultureInfo.InvariantCulture),
                    ["LinearDragScale"] = hiddenLinearDragScale.ToString(CultureInfo.InvariantCulture),
                    ["AngularDragScale"] = hiddenAngularDragScale.ToString(CultureInfo.InvariantCulture)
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
            ["ActiveDigitalTwin"] = new
            {
                Mode = adtMode,
                SilEnergyWh = silEnergyWh.ToString(CultureInfo.InvariantCulture),
                RolloutDeadlineMs = "100"
            },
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
            Assert.True(proc.ExitCode == 0, $"--sil-session failed for {profile.Identity.ProfileId}/{adtMode}: {stderr}");

            var obs = new List<SystemIdObservationSample>(ticks);
            var stepMsList = new List<double>(ticks);
            int runtimePid = 0, hydRustPid = 0;
            long maxHrCmd = 0, maxCsAlloc = 0, maxPhysOut = 0, maxTruthRead = 0;
            double finalYaw = 0, finalPosX = 0, finalPosY = 0;
            double totalEnergy = 0;

            foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                runtimePid = r.GetProperty("runtimePid").GetInt32();
                if (r.TryGetProperty("hydRustPid", out var hrp) && hrp.ValueKind == JsonValueKind.Number)
                    hydRustPid = hrp.GetInt32();
                double simT = r.GetProperty("simTimeSec").GetDouble();
                double estX = r.GetProperty("estX").GetDouble();
                double estY = r.GetProperty("estY").GetDouble();
                double estZ = r.GetProperty("estZ").GetDouble();
                double estVx = r.GetProperty("estVx").GetDouble();
                double estVy = r.GetProperty("estVy").GetDouble();
                double estVz = r.GetProperty("estVz").GetDouble();
                double estYaw = r.GetProperty("estYawDeg").GetDouble();
                double estYawRate = r.GetProperty("estYawRateDeg").GetDouble();
                double fx = r.GetProperty("achievedFx").GetDouble();
                double fy = r.GetProperty("achievedFy").GetDouble();
                double fz = r.GetProperty("achievedFz").GetDouble();
                double tzVal = r.GetProperty("achievedTz").GetDouble();
                double stepWh = r.GetProperty("energyStepWh").GetDouble();

                obs.Add(new SystemIdObservationSample(
                    simT, 0.05, estX, estY, estZ, estVx, estVy, estVz, estYaw, estYawRate,
                    fx, fy, fz, tzVal, stepWh));
                totalEnergy += stepWh;
                stepMsList.Add(r.GetProperty("hydRustStepNs").GetUInt64() / 1_000_000.0);

                maxHrCmd = Math.Max(maxHrCmd, r.GetProperty("hydRustCommandCount").GetInt64());
                maxCsAlloc = Math.Max(maxCsAlloc, r.GetProperty("csharpAllocatorCallCount").GetInt64());
                maxPhysOut = Math.Max(maxPhysOut, r.GetProperty("physicalOutputCount").GetInt64());
                maxTruthRead = Math.Max(maxTruthRead, r.GetProperty("decisionTruthReadCount").GetInt64());
                finalYaw = r.GetProperty("yawDeg").GetDouble();
                finalPosX = r.GetProperty("posX").GetDouble();
                finalPosY = r.GetProperty("posY").GetDouble();
            }

            stepMsList.Sort();
            double p99 = stepMsList.Count > 0 ? stepMsList[(int)(stepMsList.Count * 0.99)] : 0.0;

            return new RealSilRunOutcome(
                obs, runtimePid, hydRustPid, finalYaw, finalPosX, finalPosY,
                maxHrCmd, maxCsAlloc, maxPhysOut, maxTruthRead, totalEnergy, p99);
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
        IReadOnlyList<MatrixCellResult> NineCells);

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
        double maxAllowedPosRmseM = 0.50,
        double maxAllowedHeadingRmseDeg = 10.0)
    {
        var identifier = new DynamicsSystemIdentifier();
        var expLib = new FamilyExperimentLibrary();
        var selector = new InformationGainExperimentSelector();
        var authority = new Hydronom.Runtime.Commissioning.ExperimentAuthorityController();

        bool hasMotorThrusters = profile.Actuation.HasAnyActiveThruster;
        bool isPlanarMedium = profile.Identity.PlatformKind is VehiclePlatformKind.SurfaceVessel or VehiclePlatformKind.GroundVehicle;

        // 1. FIXED ARM: Initial nominal profile parameters ONLY — ZERO updates, ZERO learning cost!
        var fixedModel = DynamicsModelParameters.FromNominalProfile(profile, $"{familyName}_Fixed");

        // 2. PASSIVE ARM: Collect observations from ONE normal mission ONLY (zero extra experiments, LearningCostWh = 0.0)
        var passiveMission = await ExecuteRealHiddenPlantSilSessionAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
            adtMode: "Shadow", silEnergyWh: 200.0,
            taskName: passiveTask, tx: pTx, ty: pTy, tz: pTz,
            ticks: 60, seed: seed, windNorthMps: windNorthMps,
            hiddenMassScale, hiddenInertiaScale, hiddenLinearDragScale, hiddenAngularDragScale);

        var passiveModel = identifier.IdentifyFromObservations(
            fixedModel, passiveMission.Observations, $"{familyName}_Passive",
            allowSurgeIdentification: hasMotorThrusters);

        // 3. ACTIVE ARM: Compute axis-specific Fisher uncertainty (mass/inertia + drag) -> select highest info-gain
        //    experiment (AC-13) -> authorize via AC-09 -> execute REAL separate Runtime + HydRust process -> pay REAL LearningCostWh!
        double surgeRelUnc = 0.5 * (
            passiveModel.SurgeInverseMassStd / Math.Max(1e-12, fixedModel.SurgeInverseMassStd) +
            passiveModel.SurgeDragOverMassStd / Math.Max(1e-12, fixedModel.SurgeDragOverMassStd));
        double yawRelUnc = 0.5 * (
            passiveModel.YawInverseInertiaStd / Math.Max(1e-12, fixedModel.YawInverseInertiaStd) +
            passiveModel.YawDragOverInertiaStd / Math.Max(1e-12, fixedModel.YawDragOverInertiaStd));
        var candidates = expLib.BuildCandidates(profile, passiveLogsAlreadySufficient: false, ambientWindMps: windNorthMps ?? 0.0);

        var scoreInputs = candidates.Select(c =>
        {
            double expectedGain = !c.Eligible ? 0.0
                : (c.TargetParameterGroup is "surge_dynamics" or "ground_slip" or "vtol_regime" ? surgeRelUnc * 0.90
                    : (c.TargetParameterGroup is "yaw_dynamics" or "sail_aerodynamics" ? yawRelUnc * 0.85
                        : 0.40 * (surgeRelUnc + yawRelUnc)));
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
                hiddenMassScale, hiddenInertiaScale, hiddenLinearDragScale, hiddenAngularDragScale);

            authority.CancelByOperatorOrTakeover(now.AddSeconds(chosen.DurationSeconds), "ACTIVE_EXPERIMENT_DONE");
            activeLearningCostWh = activeExpRun.TotalEnergyWh; // 100% REAL measured experiment energy!
            activeCombinedObs.AddRange(activeExpRun.Observations);
        }

        var activeModel = identifier.IdentifyFromObservations(
            fixedModel, activeCombinedObs, $"{familyName}_Active",
            allowSurgeIdentification: hasMotorThrusters);

        // 4. INDEPENDENT HELD-OUT EVALUATION (UNSEEN mission, NEVER used during Passive or Active identification!)
        //    Execute 9 genuinely independent Runtime + HydRust OS process pairs (3 LearningArms x 3 ADT Modes)
        //    so every single one of the 45 cells comes from its own dedicated multi-process run!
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
            var armRuns = new Dictionary<string, RealSilRunOutcome>(3);
            foreach (string mode in adtModes)
            {
                armRuns[mode] = await ExecuteRealHiddenPlantSilSessionAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
                    adtMode: mode, silEnergyWh: 10.03,
                    taskName: heldOutTask, tx: hTx, ty: hTy, tz: hTz,
                    ticks: 45, seed: seed + 500, windNorthMps: windNorthMps,
                    hiddenMassScale, hiddenInertiaScale, hiddenLinearDragScale, hiddenAngularDragScale);
            }

            bool shadowEqualsOff =
                Math.Abs(armRuns["Disabled"].FinalYawDeg - armRuns["Shadow"].FinalYawDeg) < 1e-9 &&
                Math.Abs(armRuns["Disabled"].FinalPosX - armRuns["Shadow"].FinalPosX) < 1e-9 &&
                Math.Abs(armRuns["Disabled"].FinalPosY - armRuns["Shadow"].FinalPosY) < 1e-9;

            bool predictiveCausal =
                Math.Abs(armRuns["PredictiveAdvisory"].FinalYawDeg - armRuns["Disabled"].FinalYawDeg) > 1e-4 ||
                Math.Abs(armRuns["PredictiveAdvisory"].FinalPosX - armRuns["Disabled"].FinalPosX) > 1e-4 ||
                Math.Abs(armRuns["PredictiveAdvisory"].FinalPosY - armRuns["Disabled"].FinalPosY) > 1e-4;

            foreach (string mode in adtModes)
            {
                var run = armRuns[mode];
                var metrics = identifier.EvaluateHeldOutPrediction(model, run.Observations, isSurfaceWaterMedium: isPlanarMedium);

                bool invariantsOk =
                    run.DecisionTruthReadCount == 0 &&
                    run.CSharpAllocatorCallCount == 0 &&
                    run.PhysicalOutputCount == 0 &&
                    double.IsFinite(metrics.PositionRmseM) &&
                    double.IsFinite(metrics.VelocityRmseMps) &&
                    double.IsFinite(metrics.WrappedHeadingRmseDeg);

                bool adtContractOk =
                    (mode != "Shadow" || shadowEqualsOff) &&
                    (mode != "PredictiveAdvisory" || predictiveCausal);

                // Passed computed STRICTLY from real measured held-out metrics & invariants (NEVER hardcoded true!)
                bool withinThresholds =
                    metrics.PositionRmseM <= maxAllowedPosRmseM &&
                    metrics.WrappedHeadingRmseDeg <= maxAllowedHeadingRmseDeg;

                bool passed = invariantsOk && adtContractOk && withinThresholds;

                nineCells.Add(new MatrixCellResult(
                    Family: familyName,
                    LearningArm: armName,
                    AdtMode: mode,
                    PilotSeedsExecuted: 1,
                    TargetFullMatrixSeeds: 10,
                    RuntimePid: run.RuntimePid,
                    HydRustPid: run.HydRustPid,
                    Passed: passed,
                    InvariantsOk: invariantsOk,
                    AdtContractOk: adtContractOk,
                    WithinPredefinedThresholds: withinThresholds,
                    LearnedMassKg: model.MassKg,
                    LearnedYawInertiaKgM2: model.Inertia.Z,
                    LearnedLinearDragX: model.LinearDragBody.X,
                    PositionRmseM: metrics.PositionRmseM,
                    VelocityRmseMps: metrics.VelocityRmseMps,
                    WrappedHeadingErrorDeg: metrics.WrappedHeadingRmseDeg,
                    PredictionAccuracy: metrics.PredictionAccuracyScore,
                    Uncertainty: model.PosteriorUncertaintyIndex,
                    EnergyWh: metrics.MissionEnergyWh,
                    LearningCostWh: learningCost,
                    P99DecisionLatencyMs: run.P99StepLatencyMs,
                    EvidenceSummary: $"exp={selectedExpId ?? "none"},rtPid={run.RuntimePid},hrPid={run.HydRustPid},hrCmds={run.HydRustCommandCount},surgeN={model.SurgeExcitationSamples},yawN={model.YawExcitationSamples}"));
            }
        }

        return new FamilyArmSuiteResult(familyName, fixedModel, passiveModel, activeModel, activeLearningCostWh, selectedExpId, nineCells);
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

        // Hidden plant is +40% heavier, +45% yaw inertia, +60% linear drag, +50% angular drag than nominal!
        // Passive runs HeadingHold (yaw-dominant); Active selects exp_surge_drag_step (surge-dominant) via AC-13;
        // Held-out mission is an UNSEEN diagonal GoToPoint(15, 12, 0) combining BOTH surge and yaw!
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
        _output.WriteLine($"  FIXED   (Nominal): mass={res.NominalModel.MassKg:F2}, Izz={res.NominalModel.Inertia.Z:F2}, dragX={res.NominalModel.LinearDragBody.X:F2} | unc={fixedOff.Uncertainty:F3} | heldOut posRMSE={fixedOff.PositionRmseM:F4}m, velRMSE={fixedOff.VelocityRmseMps:F4}m/s, yawRMSE={fixedOff.WrappedHeadingErrorDeg:F2}deg | learnCost={fixedOff.LearningCostWh:F5}Wh | pass={fixedOff.Passed}");
        _output.WriteLine($"  PASSIVE (Mission): mass={res.PassiveModel.MassKg:F2}, Izz={res.PassiveModel.Inertia.Z:F2}, dragX={res.PassiveModel.LinearDragBody.X:F2} | unc={passiveOff.Uncertainty:F3} | heldOut posRMSE={passiveOff.PositionRmseM:F4}m, velRMSE={passiveOff.VelocityRmseMps:F4}m/s, yawRMSE={passiveOff.WrappedHeadingErrorDeg:F2}deg | learnCost={passiveOff.LearningCostWh:F5}Wh | pass={passiveOff.Passed}");
        _output.WriteLine($"  ACTIVE  ({res.ActiveSelectedExperimentId}): mass={res.ActiveModel.MassKg:F2}, Izz={res.ActiveModel.Inertia.Z:F2}, dragX={res.ActiveModel.LinearDragBody.X:F2} | unc={activeOff.Uncertainty:F3} | heldOut posRMSE={activeOff.PositionRmseM:F4}m, velRMSE={activeOff.VelocityRmseMps:F4}m/s, yawRMSE={activeOff.WrappedHeadingErrorDeg:F2}deg | learnCost={activeOff.LearningCostWh:F5}Wh | pass={activeOff.Passed}");

        // 1. Fixed did NOT mutate parameters and had zero learning cost
        Assert.Equal(res.NominalModel.MassKg, fixedOff.LearnedMassKg, 9);
        Assert.Equal(0.0, fixedOff.LearningCostWh, 9);
        Assert.Equal(1.0, fixedOff.Uncertainty, 9);

        // 2. Passive learned from passive HeadingHold observations (yaw inertia moved toward true Iz, 0 extra learning cost)
        Assert.Equal(0.0, passiveOff.LearningCostWh, 9);
        Assert.True(Math.Abs(res.PassiveModel.Inertia.Z - trueIz) < Math.Abs(res.NominalModel.Inertia.Z - trueIz),
            $"Passive failed to move yaw inertia toward true hidden plant ({res.NominalModel.Inertia.Z:F2} -> {res.PassiveModel.Inertia.Z:F2}, true={trueIz:F2}).");
        Assert.True(passiveOff.Uncertainty < fixedOff.Uncertainty);

        // 3. Active selected an information-gain surge experiment, paid REAL non-zero LearningCostWh, learned hidden mass/drag,
        //    reduced posterior uncertainty below Passive, AND lowered held-out unseen mission RMSE vs Fixed!
        Assert.Equal("exp_surge_drag_step", res.ActiveSelectedExperimentId);
        Assert.True(res.ActiveLearningCostWh > 0.0, "Active arm must record real non-zero experiment energy cost.");
        Assert.True(Math.Abs(res.ActiveModel.MassKg - trueMass) < Math.Abs(res.NominalModel.MassKg - trueMass),
            $"Active failed to move mass toward true hidden plant ({res.NominalModel.MassKg:F2} -> {res.ActiveModel.MassKg:F2}, true={trueMass:F2}).");
        Assert.True(activeOff.Uncertainty < passiveOff.Uncertainty,
            $"Active posterior uncertainty ({activeOff.Uncertainty:F3}) should shrink below Passive ({passiveOff.Uncertainty:F3}).");
        Assert.True(activeOff.PositionRmseM < fixedOff.PositionRmseM,
            $"Active held-out position RMSE ({activeOff.PositionRmseM:F4}m) did not improve over Fixed ({fixedOff.PositionRmseM:F4}m).");
        Assert.True(activeOff.WrappedHeadingErrorDeg < fixedOff.WrappedHeadingErrorDeg,
            $"Active held-out yaw RMSE ({activeOff.WrappedHeadingErrorDeg:F2}deg) did not improve over Fixed ({fixedOff.WrappedHeadingErrorDeg:F2}deg).");

        // 4. Negative honesty check: strict unachievable threshold MUST flip Passed to FALSE (proves Passed is never hardcoded true!)
        var strictCheck = await RunRealLearningArmsForFamilyAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera, "Mavera_StrictThresholdCheck",
            passiveTask: "HeadingHold", pTx: 0.0, pTy: 30.0, pTz: 0.0,
            heldOutTask: "GoToPoint", hTx: 15.0, hTy: 12.0, hTz: 0.0,
            windNorthMps: null, seed: 1337,
            hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
            maxAllowedPosRmseM: 0.0001, maxAllowedHeadingRmseDeg: 0.0001);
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

        var specs = new (string Name, string ProfileId, string PTask, double PTx, double PTy, double PTz, string HTask, double HTx, double HTy, double HTz, double? Wind)[]
        {
            ("Mavera_USV", "hydronom_usv_mavera_2026", "HeadingHold", 0, 30, 0, "GoToPoint", 15, 12, 0, null),
            ("Derun_UUV", "hydronom_uuv_main_2026", "HeadingHold", 0, 30, -1, "HeadingHold", 15, -25, -1, null),
            ("Arazi_UGV", "hydronom_ugv_arazi_ref", "HeadingHold", 0, 30, 0, "GoToPoint", 15, 12, 0, null),
            ("Demirag_VTOL", "hydronom_vtol_demirag_2026", "GoToPoint", 20, 0, 0, "GoToPoint", 30, 0, 0, null),
            ("Yelkin_Sailboat", "hydronom_sailboat_yelkin_2026", "HeadingHold", 0, 30, 0, "HeadingHold", 15, -25, 0, -3.0)
        };

        var allCells = new List<MatrixCellResult>(45);
        foreach (var s in specs)
        {
            var profile = allProfiles.Single(p => p.Identity.ProfileId == s.ProfileId);
            var famRes = await RunRealLearningArmsForFamilyAsync(
                runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile, s.Name,
                s.PTask, s.PTx, s.PTy, s.PTz, s.HTask, s.HTx, s.HTy, s.HTz, s.Wind, seed: 1337,
                hiddenMassScale: 1.40, hiddenInertiaScale: 1.45, hiddenLinearDragScale: 1.60, hiddenAngularDragScale: 1.50,
                maxAllowedPosRmseM: 1.5, maxAllowedHeadingRmseDeg: 15.0);

            allCells.AddRange(famRes.NineCells);

            var fCell = famRes.NineCells.Single(c => c.LearningArm == "Fixed" && c.AdtMode == "Disabled");
            var pCell = famRes.NineCells.Single(c => c.LearningArm == "Passive" && c.AdtMode == "Disabled");
            var aCell = famRes.NineCells.Single(c => c.LearningArm == "Active" && c.AdtMode == "Disabled");
            _output.WriteLine(
                $"[{s.Name}] exp={famRes.ActiveSelectedExperimentId ?? "none"} | Fixed(pos={fCell.PositionRmseM:F4}m,yaw={fCell.WrappedHeadingErrorDeg:F2}deg,unc={fCell.Uncertainty:F3}) | Passive(pos={pCell.PositionRmseM:F4}m,yaw={pCell.WrappedHeadingErrorDeg:F2}deg,unc={pCell.Uncertainty:F3}) | Active(pos={aCell.PositionRmseM:F4}m,yaw={aCell.WrappedHeadingErrorDeg:F2}deg,unc={aCell.Uncertainty:F3},learnWh={aCell.LearningCostWh:F5}) | passed={famRes.NineCells.Count(c => c.Passed)}/9");
        }

        // Strict accounting: ALL 45 cells recorded honestly from 45 independent multi-process Runtime+HydRust runs!
        Assert.Equal(45, allCells.Count);
        Assert.All(allCells, c =>
        {
            Assert.True(c.RuntimePid > 0 && c.HydRustPid > 0 && c.RuntimePid != c.HydRustPid,
                $"{c.Family}/{c.LearningArm}/{c.AdtMode} must execute across distinct Runtime and HydRust OS processes.");
            Assert.True(c.InvariantsOk, $"{c.Family}/{c.LearningArm}/{c.AdtMode} violated architectural invariants.");
            Assert.True(c.AdtContractOk, $"{c.Family}/{c.LearningArm}/{c.AdtMode} violated ADT OFF/Shadow/Predictive contract.");
        });

        int passedCount = allCells.Count(c => c.Passed);
        int failedCount = allCells.Count(c => !c.Passed);
        _output.WriteLine($"HYD-AC-20 45-cell REAL learning pilot summary: total=45, passed={passedCount}, failed={failedCount} (45 independent Runtime+HydRust multi-process runs; 10-seed 450-run campaign gated on pilot review).");
        Assert.True(passedCount >= 36, $"Expected majority of real 45 cells within predefined RMSE envelope, got passed={passedCount}/45, failed={failedCount}.");
    }
}

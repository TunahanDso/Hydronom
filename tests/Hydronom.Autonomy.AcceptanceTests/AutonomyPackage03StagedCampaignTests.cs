using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.AI.SystemId;
using Hydronom.Core.Vehicles;
using Hydronom.Data.IntelligenceLab;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Simulation.DigitalTwin;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYDRONOM V2.2 — AUTONOMY DEVELOPMENT PACKAGE 03 (HYD-INT-04..11):
/// Real multi-process HydRust Integrated SIL acceptance tests &amp; Intelligence Lab export campaigns:
/// 1. Vehicle-specific real multi-process scenario checks (Demirag climb/hover/descend without runaway,
///    Arazi 90-degree turn without circling, Yelkin zero invalid-position motion before GNSS &amp; zero motor motion without wind).
/// 2. Staged 5-family × 3-arm (Fixed/Passive/Active) × 3-ADT-mode (Disabled/Shadow/PredictiveAdvisory) full-mission campaign:
///    - Stage A (default 1 seed = 45 real multi-process HydRust SIL runs)
///    - Stage B (HYDRONOM_CAMPAIGN_SEEDS=3 => 135 real multi-process HydRust SIL runs)
///    - Full GEMINI_TELEMETRY_v1.0 JSON + LearningEnergyLedger.json + LearningModelArtifact.json + CSV + failed-run archive.
/// </summary>
public sealed class AutonomyPackage03StagedCampaignTests
{
    private readonly ITestOutputHelper _output;

    public AutonomyPackage03StagedCampaignTests(ITestOutputHelper output) => _output = output;

    private sealed record Wp(double X, double Y, double Z);

    private sealed record FamilyScenarioSpec(
        string FamilyName,
        string ProfileId,
        string ScenarioId,
        string TaskName,
        Wp[] Waypoints,
        double MaxSimSeconds,
        double ArrivalRadiusM,
        double VerticalArrivalRadiusM,
        double StationHoldSeconds,
        double PreRegMaxXteM,
        double InitialBatteryWh,
        double CurrentEastMps,
        double CurrentNorthMps,
        double CurrentOscAmpMps,
        double? WindNorthMps,
        double WindOscAmpMps,
        double SlipStartSec,
        double SlipEndSec,
        double SlipFactor,
        double HiddenMassScale,
        double HiddenInertiaScale,
        double HiddenLinearDragScale,
        double HiddenAngularDragScale,
        double HiddenSailEffScale,
        double HiddenRudderEffScale,
        string PassiveTrainTask,
        Wp PassiveTrainWp,
        string ActiveTrainTask,
        Wp ActiveTrainWp,
        bool EnableAerialGravity,
        bool IsPlanarMedium,
        bool IsWindSailboat,
        bool HasHorizObs);

    private sealed record SilTickRow(
        int Tick,
        double SimTimeSec,
        string ControlMode,
        string ConsumedIntentKind,
        string ConsumedIntentReason,
        double PosX, double PosY, double PosZ,
        double VelX, double VelY, double VelZ,
        double YawDeg,
        double EstX, double EstY, double EstZ,
        double EstVx, double EstVy, double EstVz,
        double EstRollDeg, double EstPitchDeg, double EstYawDeg, double EstYawRateDeg,
        double DesiredFx, double DesiredFy, double DesiredFz, double DesiredTz,
        double AchievedFx, double AchievedFy, double AchievedFz, double AchievedTx, double AchievedTy, double AchievedTz,
        double SailRudderDeg, double WindNorthMps,
        double EnergyStepWh,
        string ActiveTwinModelHash,
        bool SilProposalEvaluated,
        bool SilProposalChanged,
        string SilProposalCandidateId,
        string SilProposalReason);

    private sealed record SilProcessRunResult(
        IReadOnlyList<SilTickRow> Ticks,
        IReadOnlyList<SystemIdObservationSample> Observations,
        JsonElement Summary,
        double TotalEnergyWh);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    private static string ResolveHydRustHostBinary(string repoRoot) =>
        HydRustHostBinaryResolver.ResolveOrBuild(repoRoot);

    private static bool IsGitWorkingTreeDirty(string repoRoot)
    {
        try
        {
            var psi = new ProcessStartInfo("git", "status --porcelain")
            {
                WorkingDirectory = repoRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            return !string.IsNullOrWhiteSpace(stdout);
        }
        catch { return true; }
    }

    private static string ResolveGitCommitSha(string repoRoot)
    {
        try
        {
            var psi = new ProcessStartInfo("git", "rev-parse HEAD")
            {
                WorkingDirectory = repoRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi)!;
            string sha = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(3000);
            if (sha.Length == 40 && sha.All(c => Uri.IsHexDigit(c)))
                return sha.ToLowerInvariant();
        }
        catch { }
        return new string('0', 40);
    }

    private static TwinDynamicsOverride BuildTwinOverride(VehicleProfile profile, DynamicsModelParameters m, string arm)
    {
        string hash = TwinDynamicsOverride.ComputeCanonicalHash(
            profile.Identity.VehicleId, profile.Identity.ProfileId, arm,
            m.MassKg, m.Inertia, m.LinearDragBody, m.QuadraticDragBody,
            m.AngularLinearDragBody, m.AngularQuadraticDragBody,
            m.SailDriveEfficiencyScale, m.RudderYawEffectivenessScale);
        return new TwinDynamicsOverride(
            hash, $"{arm}_v22", arm, profile.Identity.VehicleId, profile.Identity.ProfileId,
            m.MassKg, m.Inertia, m.LinearDragBody, m.QuadraticDragBody,
            m.AngularLinearDragBody, m.AngularQuadraticDragBody,
            m.SailDriveEfficiencyScale, m.RudderYawEffectivenessScale);
    }

    private static async Task<SilProcessRunResult> RunRealSilProcessAsync(
        string runtimeBin,
        string runtimeDll,
        string profilesRoot,
        string hydRustExe,
        VehicleProfile profile,
        string adtMode,
        TwinDynamicsOverride? learnedTwinModel,
        string taskName,
        IReadOnlyList<Wp> waypoints,
        bool longMission,
        int fixedTicks,
        double maxSimSeconds,
        int seed,
        bool adaptiveControlFromActiveTwin,
        double? initialBatteryWh = 120.0,
        double arrivalRadiusM = 1.5,
        double verticalArrivalRadiusM = 0.75,
        double stationHoldSeconds = 0.0,
        double currentEastMps = 0.0,
        double currentNorthMps = 0.0,
        double currentOscAmpMps = 0.0,
        double? windNorthMps = null,
        double windOscAmpMps = 0.0,
        double slipStartSec = -1.0,
        double slipEndSec = -1.0,
        double slipFactor = 0.0,
        double hiddenMassScale = 1.40,
        double hiddenInertiaScale = 1.45,
        double hiddenLinearDragScale = 1.60,
        double hiddenAngularDragScale = 1.50,
        double hiddenSailEffScale = 1.0,
        double hiddenRudderEffScale = 1.0)
    {
        string cfgPath = Path.Combine(Path.GetTempPath(), $"hyd_pkg03_{profile.Identity.ProfileId}_{Guid.NewGuid():N}.json");
        var adtSection = new Dictionary<string, object?>
        {
            ["Mode"] = adtMode,
            ["SilEnergyWh"] = (initialBatteryWh ?? 120.0).ToString(CultureInfo.InvariantCulture),
            ["MinRemainingEnergyWh"] = "5.0",
            ["RolloutDeadlineMs"] = "100",
            ["EnableEcoCruise"] = "false",
            ["AllowRolloutWithObstacles"] = "true",
            ["AdaptiveControlFromActiveTwin"] = adaptiveControlFromActiveTwin ? "true" : "false"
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

        var silSection = new Dictionary<string, object?>
        {
            ["LongMission"] = longMission ? "true" : "false",
            ["Ticks"] = fixedTicks,
            ["MaxSimSeconds"] = maxSimSeconds.ToString(CultureInfo.InvariantCulture),
            ["TaskName"] = taskName,
            ["TargetX"] = waypoints[0].X.ToString(CultureInfo.InvariantCulture),
            ["TargetY"] = waypoints[0].Y.ToString(CultureInfo.InvariantCulture),
            ["TargetZ"] = waypoints[0].Z.ToString(CultureInfo.InvariantCulture),
            ["Arm"] = true,
            ["EmitPerTick"] = true,
            ["ArrivalRadiusM"] = arrivalRadiusM.ToString(CultureInfo.InvariantCulture),
            ["VerticalArrivalRadiusM"] = verticalArrivalRadiusM.ToString(CultureInfo.InvariantCulture),
            ["StationHoldSeconds"] = stationHoldSeconds.ToString(CultureInfo.InvariantCulture),
            ["MinReserveBatteryWh"] = "5.0",
            ["CurrentOscillationAmpMps"] = currentOscAmpMps.ToString(CultureInfo.InvariantCulture),
            ["WindOscillationAmpMps"] = windOscAmpMps.ToString(CultureInfo.InvariantCulture),
            ["GroundSlipStartSec"] = slipStartSec.ToString(CultureInfo.InvariantCulture),
            ["GroundSlipEndSec"] = slipEndSec.ToString(CultureInfo.InvariantCulture),
            ["GroundSlipFactor"] = slipFactor.ToString(CultureInfo.InvariantCulture)
        };
        if (initialBatteryWh.HasValue)
            silSection["InitialBatteryWh"] = initialBatteryWh.Value.ToString(CultureInfo.InvariantCulture);
        if (longMission)
            silSection["Waypoints"] = waypoints.Select(w => new { X = w.X.ToString(CultureInfo.InvariantCulture), Y = w.Y.ToString(CultureInfo.InvariantCulture), Z = w.Z.ToString(CultureInfo.InvariantCulture) }).ToArray();

        var cfg = new Dictionary<string, object?>
        {
            ["Simulation"] = new Dictionary<string, object?>
            {
                ["Mode"] = "Sim",
                ["AllowExternalPoseOverride"] = false,
                ["CurrentEastMps"] = currentEastMps.ToString(CultureInfo.InvariantCulture),
                ["CurrentNorthMps"] = currentNorthMps.ToString(CultureInfo.InvariantCulture),
                ["WindNorthMps"] = windNorthMps?.ToString(CultureInfo.InvariantCulture),
                ["HiddenPlant"] = new Dictionary<string, object?>
                {
                    ["MassScale"] = hiddenMassScale.ToString(CultureInfo.InvariantCulture),
                    ["InertiaScale"] = hiddenInertiaScale.ToString(CultureInfo.InvariantCulture),
                    ["LinearDragScale"] = hiddenLinearDragScale.ToString(CultureInfo.InvariantCulture),
                    ["AngularDragScale"] = hiddenAngularDragScale.ToString(CultureInfo.InvariantCulture),
                    ["SailEfficiencyScale"] = hiddenSailEffScale.ToString(CultureInfo.InvariantCulture),
                    ["RudderEfficiencyScale"] = hiddenRudderEffScale.ToString(CultureInfo.InvariantCulture)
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
                    ExecutorId = "hydrust-pkg03",
                    LocalVirtualArm = true,
                    StepBudgetUs = 4000,
                    ReadTimeoutMs = 2000,
                    SessionId = 9801,
                    SessionEpoch = 1
                }
            },
            ["ActiveDigitalTwin"] = adtSection,
            ["SilSession"] = silSection,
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
            bool exited = await Task.Run(() => proc.WaitForExit(60_000));
            if (!exited)
            {
                proc.Kill(entireProcessTree: true);
                Assert.Fail($"PKG03 --sil-session timed out for {profile.Identity.ProfileId}");
            }
            string stdout = await outTask;
            string stderr = await errTask;
            Assert.True(proc.ExitCode == 0, $"PKG03 --sil-session exited {proc.ExitCode}: {stderr}");

            var rows = new List<SilTickRow>();
            var obs = new List<SystemIdObservationSample>();
            double totalEnergy = 0.0;
            JsonElement? summary = null;

            static double ReadDoubleOrNan(JsonElement r, string prop) =>
                r.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number ? el.GetDouble() : double.NaN;

            foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!line.StartsWith('{')) continue;
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (r.TryGetProperty("recordType", out var rtProp) && rtProp.GetString() == "mission_summary")
                {
                    summary = r.Clone();
                    continue;
                }

                double stepWh = r.GetProperty("energyStepWh").GetDouble();
                totalEnergy += stepWh;
                var row = new SilTickRow(
                    Tick: r.GetProperty("tick").GetInt32(),
                    SimTimeSec: r.GetProperty("simTimeSec").GetDouble(),
                    ControlMode: r.GetProperty("controlMode").GetString() ?? "UNKNOWN",
                    ConsumedIntentKind: r.GetProperty("consumedIntentKind").GetString() ?? "None",
                    ConsumedIntentReason: r.GetProperty("consumedIntentReason").GetString() ?? "NONE",
                    PosX: r.GetProperty("posX").GetDouble(),
                    PosY: r.GetProperty("posY").GetDouble(),
                    PosZ: r.GetProperty("posZ").GetDouble(),
                    VelX: r.GetProperty("velX").GetDouble(),
                    VelY: r.GetProperty("velY").GetDouble(),
                    VelZ: r.GetProperty("velZ").GetDouble(),
                    YawDeg: r.GetProperty("yawDeg").GetDouble(),
                    EstX: ReadDoubleOrNan(r, "estX"),
                    EstY: ReadDoubleOrNan(r, "estY"),
                    EstZ: ReadDoubleOrNan(r, "estZ"),
                    EstVx: ReadDoubleOrNan(r, "estVx"),
                    EstVy: ReadDoubleOrNan(r, "estVy"),
                    EstVz: ReadDoubleOrNan(r, "estVz"),
                    EstRollDeg: ReadDoubleOrNan(r, "estRollDeg"),
                    EstPitchDeg: ReadDoubleOrNan(r, "estPitchDeg"),
                    EstYawDeg: ReadDoubleOrNan(r, "estYawDeg"),
                    EstYawRateDeg: ReadDoubleOrNan(r, "estYawRateDeg"),
                    DesiredFx: r.GetProperty("desiredFx").GetDouble(),
                    DesiredFy: r.GetProperty("desiredFy").GetDouble(),
                    DesiredFz: r.GetProperty("desiredFz").GetDouble(),
                    DesiredTz: r.GetProperty("desiredTz").GetDouble(),
                    AchievedFx: r.GetProperty("achievedFx").GetDouble(),
                    AchievedFy: r.GetProperty("achievedFy").GetDouble(),
                    AchievedFz: r.GetProperty("achievedFz").GetDouble(),
                    AchievedTx: r.GetProperty("achievedTx").GetDouble(),
                    AchievedTy: r.GetProperty("achievedTy").GetDouble(),
                    AchievedTz: r.GetProperty("achievedTz").GetDouble(),
                    SailRudderDeg: r.TryGetProperty("sailRudderDeg", out var srd) ? srd.GetDouble() : 0.0,
                    WindNorthMps: r.TryGetProperty("windNorthMps", out var wnp) ? wnp.GetDouble() : 0.0,
                    EnergyStepWh: stepWh,
                    ActiveTwinModelHash: r.GetProperty("activeTwinModelHash").GetString() ?? "NONE",
                    SilProposalEvaluated: r.GetProperty("silProposalEvaluated").GetBoolean(),
                    SilProposalChanged: r.GetProperty("silProposalChanged").GetBoolean(),
                    SilProposalCandidateId: r.GetProperty("silProposalCandidateId").GetString() ?? "NONE",
                    SilProposalReason: r.GetProperty("silProposalReason").GetString() ?? "NONE");
                rows.Add(row);

                obs.Add(new SystemIdObservationSample(
                    row.SimTimeSec, 0.05,
                    row.EstX, row.EstY, row.EstZ,
                    row.EstVx, row.EstVy, row.EstVz,
                    row.EstYawDeg, row.EstYawRateDeg,
                    row.AchievedFx, row.AchievedFy, row.AchievedFz,
                    row.AchievedTz, stepWh,
                    row.SailRudderDeg, row.WindNorthMps,
                    row.AchievedTx, row.AchievedTy,
                    row.EstRollDeg, row.EstPitchDeg));
            }

            if (longMission)
                Assert.True(summary.HasValue, "Missing mission_summary record.");

            return new SilProcessRunResult(rows, obs, summary ?? default, totalEnergy);
        }
        finally
        {
            try { File.Delete(cfgPath); } catch { }
        }
    }

    /// <summary>
    /// HYD-INT-04 / HYD-INT-05 / HYD-INT-06 dedicated production multi-process regressions:
    /// - Demirag nominal-mass Shadow flight: takeoff -> hover -> climb -> controlled descent -> landing (NO 884m runaway!)
    /// - Arazi 90-degree turn + controlled arrival (NO circling waypoint 2!)
    /// - Yelkin zero invalid-position motion before first GNSS fix AND zero motor motion when wind=0!
    /// </summary>
    [Fact]
    public async Task VehicleFamilyRegressions_DemiragNoRunaway_Arazi90DegTurn_YelkinGnssAndZeroWind()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var profiles = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .ToDictionary(p => p.Identity.ProfileId, StringComparer.OrdinalIgnoreCase);

        // 1. DEMİRAĞ VTOL (Shadow mode, nominal plant 1.0x, ZERO test limiter hacks, DEFAULT aerial gravity!):
        //    Takeoff z=2.2m -> Climb cruise z=3.6m -> Controlled descent z=1.4m -> Landing descent z=0.2m
        var demirag = profiles["hydronom_vtol_demirag_2026"];
        var vtolRun = await RunRealSilProcessAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, demirag,
            adtMode: "Shadow", learnedTwinModel: null, taskName: "GoToPoint",
            waypoints: new[] { new Wp(0.5, 0.0, 2.2), new Wp(6.0, 0.0, 3.6), new Wp(11.0, 0.0, 1.4), new Wp(11.5, 0.0, 0.2) },
            longMission: true, fixedTicks: 0, maxSimSeconds: 50.0, seed: 8101,
            adaptiveControlFromActiveTwin: false, arrivalRadiusM: 2.0, verticalArrivalRadiusM: 0.70,
            hiddenMassScale: 1.0, hiddenInertiaScale: 1.0, hiddenLinearDragScale: 1.0, hiddenAngularDragScale: 1.0);
        double maxZ = vtolRun.Ticks.Max(t => t.PosZ);
        double endZ = vtolRun.Ticks[^1].PosZ;
        Assert.True(vtolRun.Summary.GetProperty("missionCompleted").GetBoolean(),
            $"Demirag Shadow takeoff/climb/descend/land must complete (status={vtolRun.Summary.GetProperty("terminalStatus").GetString()}, maxZ={maxZ:F2}, endZ={endZ:F2}).");
        Assert.True(maxZ < 5.5, $"Demirag must NOT suffer runaway climb (maxZ={maxZ:F2}m).");
        Assert.True(endZ < 1.0, $"Demirag controlled descent/landing must descend cleanly (endZ={endZ:F2}m).");
        Assert.Equal(0, vtolRun.Summary.GetProperty("decisionTruthReadCount").GetInt32());
        Assert.Equal(0, vtolRun.Summary.GetProperty("physicalOutputCount").GetInt32());
        _output.WriteLine($"[Demirag Shadow Nominal Flight] completed=True maxZ={maxZ:F2}m endZ={endZ:F2}m dur={vtolRun.Summary.GetProperty("missionDurationSec").GetDouble():F2}s");

        // 2. ARAZİ UGV 90-degree turn + controlled stop: (0,0) -> (6,0) -> (6,6)
        var arazi = profiles["hydronom_ugv_arazi_ref"];
        var araziRun = await RunRealSilProcessAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, arazi,
            adtMode: "Shadow", learnedTwinModel: null, taskName: "GoToPoint",
            waypoints: new[] { new Wp(6.0, 0.0, 0.0), new Wp(6.0, 6.0, 0.0) },
            longMission: true, fixedTicks: 0, maxSimSeconds: 50.0, seed: 8201,
            adaptiveControlFromActiveTwin: false, arrivalRadiusM: 1.5, stationHoldSeconds: 2.0,
            hiddenMassScale: 1.0, hiddenInertiaScale: 1.0, hiddenLinearDragScale: 1.0, hiddenAngularDragScale: 1.0);
        Assert.True(araziRun.Summary.GetProperty("missionCompleted").GetBoolean(),
            $"Arazi 90-deg turn + stop must complete without circling WP2 (status={araziRun.Summary.GetProperty("terminalStatus").GetString()}).");
        Assert.True(araziRun.Summary.GetProperty("totalPathLengthM").GetDouble() < 20.0,
            "Arazi 90-deg turn must not circle waypoint 2 excessively.");
        _output.WriteLine($"[Arazi 90deg Turn + Stop] completed=True path={araziRun.Summary.GetProperty("totalPathLengthM").GetDouble():F2}m dur={araziRun.Summary.GetProperty("missionDurationSec").GetDouble():F2}s");

        // 3. YELKİN SAILBOAT:
        //    (a) Tick 0 awaiting first fused GNSS fix -> ZERO commanded motion (intent=None, rudder=0, fx=0, tz=0)!
        //    (b) Zero wind (windNorthMps=0.0) -> ZERO motor propulsion and ZERO fabricated forward movement!
        var yelkin = profiles["hydronom_sailboat_yelkin_2026"];
        var calmRun = await RunRealSilProcessAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, yelkin,
            adtMode: "Shadow", learnedTwinModel: null, taskName: "GoToPoint",
            waypoints: new[] { new Wp(8.0, 0.0, 0.0) },
            longMission: true, fixedTicks: 0, maxSimSeconds: 10.0, seed: 8301,
            adaptiveControlFromActiveTwin: false, arrivalRadiusM: 1.5, windNorthMps: 0.0,
            hiddenMassScale: 1.0, hiddenInertiaScale: 1.0, hiddenLinearDragScale: 1.0, hiddenAngularDragScale: 1.0);
        var tick0 = calmRun.Ticks[0];
        Assert.Equal("ESTIMATE_UNAVAILABLE", tick0.ControlMode);
        Assert.Equal("None", tick0.ConsumedIntentKind);
        Assert.Equal(0.0, tick0.DesiredFx, 9);
        Assert.Equal(0.0, tick0.DesiredTz, 9);
        Assert.Equal(0.0, tick0.SailRudderDeg, 9);
        Assert.False(calmRun.Summary.GetProperty("missionCompleted").GetBoolean(),
            "Yelkin without wind must NOT claim completed forward travel.");
        Assert.Equal(0.0, calmRun.Summary.GetProperty("propulsionEnergyWh").GetDouble(), 9);
        Assert.True(calmRun.Summary.GetProperty("totalPathLengthM").GetDouble() < 0.05,
            $"Yelkin with zero wind must not fabricate forward motion (path={calmRun.Summary.GetProperty("totalPathLengthM").GetDouble():F4}m).");
        _output.WriteLine($"[Yelkin First-GNSS-Gate & Zero-Wind] tick0Mode={tick0.ControlMode} tick0Rud={tick0.SailRudderDeg} calmPath={calmRun.Summary.GetProperty("totalPathLengthM").GetDouble():F4}m propWh=0");
    }

    /// <summary>
    /// HYD-INT-08 / HYD-INT-09 / HYD-INT-10 / HYD-INT-11 STAGED FULL-MISSION CAMPAIGN:
    /// - Default (HYDRONOM_CAMPAIGN_SEEDS unset or 1): Stage A = 5 families × 1 seed × 3 arms × 3 ADT modes = 45 real HydRust runs.
    /// - Stage B (HYDRONOM_CAMPAIGN_SEEDS=3): 5 families × 3 paired seeds × 3 arms × 3 ADT modes = 135 real HydRust runs.
    /// Archives full GEMINI_TELEMETRY_v1.0 JSON + LearningEnergyLedger.json + LearningModelArtifact.json + CSV + summary.
    /// </summary>
    [Fact]
    public async Task StagedFiveFamilyCampaign_FullMissions_SeparateLearningAndAdtAxes_ExportsIntelligenceLabBundle()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        string gitSha = ResolveGitCommitSha(repoRoot);
        var profiles = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .ToDictionary(p => p.Identity.ProfileId, StringComparer.OrdinalIgnoreCase);

        int seedCount = int.TryParse(Environment.GetEnvironmentVariable("HYDRONOM_CAMPAIGN_SEEDS"), out int parsedSeeds) && parsedSeeds is >= 1 and <= 30
            ? parsedSeeds
            : 1;
        int[] seeds = Enumerable.Range(0, seedCount).Select(i => 9101 + i * 137).ToArray();
        string stageLabel = seedCount == 1 ? "stage_a_45" : $"stage_b_{seedCount * 45}";
        string experimentId = $"hyd_pkg03_{stageLabel}";

        string? envOut = Environment.GetEnvironmentVariable("HYDRONOM_CAMPAIGN_OUTPUT");
        string outputDir = !string.IsNullOrWhiteSpace(envOut)
            ? envOut
            : Path.Combine(Path.GetTempPath(), $"hydronom_{experimentId}_{Guid.NewGuid():N}");

        var specs = new[]
        {
            new FamilyScenarioSpec(
                FamilyName: "Mavera_USV", ProfileId: "hydronom_usv_mavera_2026", ScenarioId: "mavera_slalom_uturn_current",
                TaskName: "GoToPoint",
                Waypoints: new[] { new Wp(6.0, 0.0, 0.0), new Wp(10.0, 4.5, 0.0), new Wp(14.0, 0.0, 0.0), new Wp(8.5, -3.5, 0.0) },
                MaxSimSeconds: 75.0, ArrivalRadiusM: 1.5, VerticalArrivalRadiusM: 0.75, StationHoldSeconds: 0.0,
                PreRegMaxXteM: 1.60, InitialBatteryWh: 120.0,
                CurrentEastMps: -0.10, CurrentNorthMps: 0.14, CurrentOscAmpMps: 0.04,
                WindNorthMps: null, WindOscAmpMps: 0.0, SlipStartSec: -1, SlipEndSec: -1, SlipFactor: 0.0,
                HiddenMassScale: 1.40, HiddenInertiaScale: 1.45, HiddenLinearDragScale: 1.60, HiddenAngularDragScale: 1.50,
                HiddenSailEffScale: 1.0, HiddenRudderEffScale: 1.0,
                PassiveTrainTask: "HeadingHold", PassiveTrainWp: new Wp(0, 30, 0),
                ActiveTrainTask: "GoToPoint", ActiveTrainWp: new Wp(20, 12, 0),
                EnableAerialGravity: false, IsPlanarMedium: true, IsWindSailboat: false, HasHorizObs: true),

            new FamilyScenarioSpec(
                FamilyName: "Derun_UUV", ProfileId: "hydronom_uuv_main_2026", ScenarioId: "derun_depth_heading_stationhold_current",
                TaskName: "HeadingHold",
                Waypoints: new[] { new Wp(0.0, 20.0, -1.6), new Wp(20.0, 0.0, -0.8) },
                MaxSimSeconds: 45.0, ArrivalRadiusM: 1.5, VerticalArrivalRadiusM: 0.45, StationHoldSeconds: 2.5,
                PreRegMaxXteM: 50.0, InitialBatteryWh: 80.0,
                CurrentEastMps: -0.08, CurrentNorthMps: 0.10, CurrentOscAmpMps: 0.04,
                WindNorthMps: null, WindOscAmpMps: 0.0, SlipStartSec: -1, SlipEndSec: -1, SlipFactor: 0.0,
                HiddenMassScale: 1.40, HiddenInertiaScale: 1.45, HiddenLinearDragScale: 1.60, HiddenAngularDragScale: 1.50,
                HiddenSailEffScale: 1.0, HiddenRudderEffScale: 1.0,
                PassiveTrainTask: "HeadingHold", PassiveTrainWp: new Wp(0, 30, -1.0),
                ActiveTrainTask: "HeadingHold", ActiveTrainWp: new Wp(15, -25, -2.5),
                EnableAerialGravity: false, IsPlanarMedium: false, IsWindSailboat: false, HasHorizObs: false),

            new FamilyScenarioSpec(
                FamilyName: "Arazi_UGV", ProfileId: "hydronom_ugv_arazi_ref", ScenarioId: "arazi_multiwp_terrain_slip",
                TaskName: "GoToPoint",
                Waypoints: new[] { new Wp(5.5, 0.0, 0.0), new Wp(9.5, 4.0, 0.0), new Wp(13.0, 1.0, 0.0) },
                MaxSimSeconds: 70.0, ArrivalRadiusM: 1.5, VerticalArrivalRadiusM: 0.75, StationHoldSeconds: 0.0,
                PreRegMaxXteM: 1.50, InitialBatteryWh: 60.0,
                CurrentEastMps: 0.0, CurrentNorthMps: 0.0, CurrentOscAmpMps: 0.0,
                WindNorthMps: null, WindOscAmpMps: 0.0, SlipStartSec: 4.0, SlipEndSec: 12.0, SlipFactor: 0.40,
                HiddenMassScale: 1.40, HiddenInertiaScale: 1.45, HiddenLinearDragScale: 1.60, HiddenAngularDragScale: 1.50,
                HiddenSailEffScale: 1.0, HiddenRudderEffScale: 1.0,
                PassiveTrainTask: "HeadingHold", PassiveTrainWp: new Wp(0, 30, 0),
                ActiveTrainTask: "GoToPoint", ActiveTrainWp: new Wp(20, 0, 0),
                EnableAerialGravity: false, IsPlanarMedium: true, IsWindSailboat: false, HasHorizObs: true),

            new FamilyScenarioSpec(
                FamilyName: "Demirag_VTOL", ProfileId: "hydronom_vtol_demirag_2026", ScenarioId: "demirag_3d_climb_cruise_descend_headwind",
                TaskName: "GoToPoint",
                Waypoints: new[] { new Wp(1.0, 0.0, 2.2), new Wp(8.0, 0.0, 3.6), new Wp(16.0, 0.0, 1.8) },
                MaxSimSeconds: 60.0, ArrivalRadiusM: 2.0, VerticalArrivalRadiusM: 0.90, StationHoldSeconds: 0.0,
                PreRegMaxXteM: 0.75, InitialBatteryWh: 120.0,
                CurrentEastMps: -0.30, CurrentNorthMps: 0.0, CurrentOscAmpMps: 0.0,
                WindNorthMps: null, WindOscAmpMps: 0.0, SlipStartSec: -1, SlipEndSec: -1, SlipFactor: 0.0,
                HiddenMassScale: 1.40, HiddenInertiaScale: 1.45, HiddenLinearDragScale: 1.60, HiddenAngularDragScale: 1.50,
                HiddenSailEffScale: 1.0, HiddenRudderEffScale: 1.0,
                PassiveTrainTask: "HeadingHold", PassiveTrainWp: new Wp(0, 30, 0),
                ActiveTrainTask: "GoToPoint", ActiveTrainWp: new Wp(20, 12, 3.0),
                EnableAerialGravity: true, IsPlanarMedium: false, IsWindSailboat: false, HasHorizObs: true),

            new FamilyScenarioSpec(
                FamilyName: "Yelkin_Sailboat", ProfileId: "hydronom_sailboat_yelkin_2026", ScenarioId: "yelkin_variable_wind_reaching_course",
                TaskName: "GoToPoint",
                Waypoints: new[] { new Wp(8.0, -2.5, 0.0), new Wp(15.0, -8.5, 0.0), new Wp(22.0, -12.0, 0.0) },
                MaxSimSeconds: 70.0, ArrivalRadiusM: 2.0, VerticalArrivalRadiusM: 0.75, StationHoldSeconds: 0.0,
                PreRegMaxXteM: 1.60, InitialBatteryWh: 50.0,
                CurrentEastMps: 0.0, CurrentNorthMps: 0.0, CurrentOscAmpMps: 0.0,
                WindNorthMps: -5.5, WindOscAmpMps: 1.0, SlipStartSec: -1, SlipEndSec: -1, SlipFactor: 0.0,
                HiddenMassScale: 1.40, HiddenInertiaScale: 1.45, HiddenLinearDragScale: 1.60, HiddenAngularDragScale: 1.50,
                HiddenSailEffScale: 0.72, HiddenRudderEffScale: 1.35,
                PassiveTrainTask: "HeadingHold", PassiveTrainWp: new Wp(0, 30, 0),
                ActiveTrainTask: "HeadingHold", ActiveTrainWp: new Wp(15, -25, 0),
                EnableAerialGravity: false, IsPlanarMedium: true, IsWindSailboat: true, HasHorizObs: true)
        };

        var identifier = new DynamicsSystemIdentifier();
        var allRuns = new List<IntelligenceLabTelemetryExporter.IntelligenceLabRunRecordV1>();
        var fullRawTicks = new List<IntelligenceLabTelemetryExporter.RawTickArchiveRowV1>();
        var profileDigestsByFamily = new Dictionary<string, string>(StringComparer.Ordinal);
        var sessions = new List<IntelligenceLabTelemetryExporter.TrainingSessionRecordV1>();
        var modelArtifacts = new List<IntelligenceLabTelemetryExporter.LearningModelArtifactV1>();
        string[] adtModes = { "Disabled", "Shadow", "PredictiveAdvisory" };
        bool isDirtyTree = IsGitWorkingTreeDirty(repoRoot);
        string runtimeDllSha256 = HydRustHostBinaryResolver.ComputeFileSha256Hex(runtimeDll);
        string hydRustBinSha256 = HydRustHostBinaryResolver.ComputeFileSha256Hex(hydRustExe);
        var swTotal = Stopwatch.StartNew();

        foreach (var spec in specs)
        {
            var profile = profiles[spec.ProfileId];
            string profileDigest = IntelligenceLabTelemetryExporter.ComputeCanonicalSha256Hex(
                $"{profile.Identity.ProfileId}|{profile.Identity.VehicleId}|{profile.Physical.Mass.MassKg:F4}|{profile.Actuation.Thrusters.Count}");
            profileDigestsByFamily[spec.FamilyName] = profileDigest;
            string scenarioDigest = IntelligenceLabTelemetryExporter.ComputeCanonicalSha256Hex(
                JsonSerializer.Serialize(new { spec.ScenarioId, spec.TaskName, spec.Waypoints, spec.MaxSimSeconds, spec.CurrentEastMps, spec.CurrentNorthMps, spec.WindNorthMps, spec.SlipFactor }));
            bool hasMotors = profile.Actuation.HasAnyActiveThruster;
            bool hasVert = profile.Actuation.HasVerticalAuthority;

            foreach (int seed in seeds)
            {
                // Train Fixed, Passive, and Active ONCE per (family, seed) and share the TrainingSessionId across the 3 ADT modes!
                var fixedModel = DynamicsModelParameters.FromNominalProfile(profile, $"{spec.FamilyName}_Fixed_s{seed}");
                var fixedTwin = BuildTwinOverride(profile, fixedModel, "Fixed");

                var passiveTrain = await RunRealSilProcessAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
                    adtMode: "Shadow", learnedTwinModel: null, taskName: spec.PassiveTrainTask,
                    waypoints: new[] { spec.PassiveTrainWp }, longMission: false, fixedTicks: 60, maxSimSeconds: 10.0,
                    seed: seed + 10_000, adaptiveControlFromActiveTwin: false, windNorthMps: spec.WindNorthMps,
                    hiddenMassScale: spec.HiddenMassScale, hiddenInertiaScale: spec.HiddenInertiaScale,
                    hiddenLinearDragScale: spec.HiddenLinearDragScale, hiddenAngularDragScale: spec.HiddenAngularDragScale,
                    hiddenSailEffScale: spec.HiddenSailEffScale, hiddenRudderEffScale: spec.HiddenRudderEffScale);
                var passiveModel = identifier.IdentifyFromObservations(
                    fixedModel, passiveTrain.Observations, $"{spec.FamilyName}_Passive_s{seed}",
                    allowSurgeIdentification: hasMotors, allowHeaveIdentification: hasVert,
                    isWindSailboat: spec.IsWindSailboat, hasHorizontalVelocityObservability: spec.HasHorizObs,
                    isPlanarMedium: spec.IsPlanarMedium, enableAerialGravity: spec.EnableAerialGravity);
                var passiveTwin = BuildTwinOverride(profile, passiveModel, "Passive");
                string passiveSessionId = $"train_{spec.FamilyName}_Passive_s{seed}";
                sessions.Add(new IntelligenceLabTelemetryExporter.TrainingSessionRecordV1(passiveSessionId, "shared", 0.0));

                var activeTrain = await RunRealSilProcessAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
                    adtMode: "Shadow", learnedTwinModel: null, taskName: spec.ActiveTrainTask,
                    waypoints: new[] { spec.ActiveTrainWp }, longMission: false, fixedTicks: 60, maxSimSeconds: 10.0,
                    seed: seed + 20_000, adaptiveControlFromActiveTwin: false, windNorthMps: spec.WindNorthMps,
                    hiddenMassScale: spec.HiddenMassScale, hiddenInertiaScale: spec.HiddenInertiaScale,
                    hiddenLinearDragScale: spec.HiddenLinearDragScale, hiddenAngularDragScale: spec.HiddenAngularDragScale,
                    hiddenSailEffScale: spec.HiddenSailEffScale, hiddenRudderEffScale: spec.HiddenRudderEffScale);
                var combinedObs = new List<SystemIdObservationSample>(passiveTrain.Observations);
                combinedObs.AddRange(activeTrain.Observations);
                var activeModel = identifier.IdentifyFromObservations(
                    fixedModel, combinedObs, $"{spec.FamilyName}_Active_s{seed}",
                    allowSurgeIdentification: hasMotors, allowHeaveIdentification: hasVert,
                    isWindSailboat: spec.IsWindSailboat, hasHorizontalVelocityObservability: spec.HasHorizObs,
                    isPlanarMedium: spec.IsPlanarMedium, enableAerialGravity: spec.EnableAerialGravity);
                var activeTwin = BuildTwinOverride(profile, activeModel, "Active");
                string activeSessionId = $"train_{spec.FamilyName}_Active_s{seed}";
                sessions.Add(new IntelligenceLabTelemetryExporter.TrainingSessionRecordV1(activeSessionId, "shared", activeTrain.TotalEnergyWh));

                // Register Active & Passive LearningModelArtifacts matching Pit Pit/Irmak JSON schema
                foreach (var (armLabel, mod, twin, sessId, learnWh) in new[]
                {
                    ("Passive", passiveModel, passiveTwin, passiveSessionId, 0.0),
                    ("Active", activeModel, activeTwin, activeSessionId, activeTrain.TotalEnergyWh)
                })
                {
                    modelArtifacts.Add(new IntelligenceLabTelemetryExporter.LearningModelArtifactV1(
                        ModelId: $"{spec.FamilyName}_{armLabel}_s{seed}",
                        ModelVersion: twin.ModelVersion,
                        VehicleId: profile.Identity.VehicleId,
                        VehicleFamily: spec.FamilyName,
                        ModelHashSha256: twin.ModelHashSha256,
                        ProfileHashSha256: profileDigest,
                        Parameters: new Dictionary<string, double>
                        {
                            ["mass_kg"] = mod.MassKg,
                            ["inertia_zz_kgm2"] = mod.Inertia.Z,
                            ["linear_drag_x_ns_m"] = mod.LinearDragBody.X,
                            ["linear_drag_z_ns_m"] = mod.LinearDragBody.Z,
                            ["angular_linear_drag_z_nms_rad"] = mod.AngularLinearDragBody.Z,
                            ["sail_drive_efficiency_scale"] = mod.SailDriveEfficiencyScale,
                            ["rudder_yaw_effectiveness_scale"] = mod.RudderYawEffectivenessScale
                        },
                        ParameterUnits: new Dictionary<string, string>
                        {
                            ["mass_kg"] = "kg",
                            ["inertia_zz_kgm2"] = "kg*m^2",
                            ["linear_drag_x_ns_m"] = "N*s/m",
                            ["linear_drag_z_ns_m"] = "N*s/m",
                            ["angular_linear_drag_z_nms_rad"] = "N*m*s/rad",
                            ["sail_drive_efficiency_scale"] = "ratio",
                            ["rudder_yaw_effectiveness_scale"] = "ratio"
                        },
                        ParameterUncertainty: new Dictionary<string, double>
                        {
                            ["mass_kg"] = Math.Max(0.0, mod.SurgeInverseMassStd * mod.MassKg * mod.MassKg),
                            ["inertia_zz_kgm2"] = Math.Max(0.0, mod.YawInverseInertiaStd * mod.Inertia.Z * mod.Inertia.Z)
                        },
                        TrainingSessionId: sessId,
                        DatasetId: $"{experimentId}_{spec.FamilyName}_s{seed}",
                        ParentModelHashSha256: fixedTwin.ModelHashSha256,
                        TrainingDurationSec: armLabel == "Active" ? 3.0 : 0.0,
                        LearningCostWh: Math.Max(0.0, learnWh),
                        SourceCommitSha: gitSha));
                }

                var armEntries = new[]
                {
                    ("Fixed", fixedModel, fixedTwin, (string?)null, 0.0),
                    ("Passive", passiveModel, passiveTwin, (string?)passiveSessionId, 0.0),
                    ("Active", activeModel, activeTwin, (string?)activeSessionId, activeTrain.TotalEnergyWh)
                };

                // Execute all 3 learning arms × 3 ADT modes (separate axes!)
                var runByArmMode = new Dictionary<(string Arm, string Mode), IntelligenceLabTelemetryExporter.IntelligenceLabRunRecordV1>();
                foreach (var (armName, mod, twin, sessId, learnWh) in armEntries)
                {
                    foreach (string mode in adtModes)
                    {
                        var res = await RunRealSilProcessAsync(
                            runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
                            adtMode: mode, learnedTwinModel: twin, taskName: spec.TaskName,
                            waypoints: spec.Waypoints, longMission: true, fixedTicks: 0, maxSimSeconds: spec.MaxSimSeconds,
                            seed: seed, adaptiveControlFromActiveTwin: mode == "PredictiveAdvisory",
                            initialBatteryWh: spec.InitialBatteryWh,
                            arrivalRadiusM: spec.ArrivalRadiusM, verticalArrivalRadiusM: spec.VerticalArrivalRadiusM,
                            stationHoldSeconds: spec.StationHoldSeconds,
                            currentEastMps: spec.CurrentEastMps, currentNorthMps: spec.CurrentNorthMps,
                            currentOscAmpMps: spec.CurrentOscAmpMps,
                            windNorthMps: spec.WindNorthMps, windOscAmpMps: spec.WindOscAmpMps,
                            slipStartSec: spec.SlipStartSec, slipEndSec: spec.SlipEndSec, slipFactor: spec.SlipFactor,
                            hiddenMassScale: spec.HiddenMassScale, hiddenInertiaScale: spec.HiddenInertiaScale,
                            hiddenLinearDragScale: spec.HiddenLinearDragScale, hiddenAngularDragScale: spec.HiddenAngularDragScale,
                            hiddenSailEffScale: spec.HiddenSailEffScale, hiddenRudderEffScale: spec.HiddenRudderEffScale);

                        var s = res.Summary;
                        int rtPid = s.GetProperty("runtimePid").GetInt32();
                        int hrPid = s.GetProperty("hydRustPid").GetInt32();
                        int truthReads = s.GetProperty("decisionTruthReadCount").GetInt32();
                        int csharpAlloc = s.GetProperty("csharpAllocatorCallCount").GetInt32();
                        int physOut = s.GetProperty("physicalOutputCount").GetInt32();

                        // HYD-INT-08 mandatory multi-process & safety boundary invariants on EVERY run
                        Assert.True(rtPid > 0 && hrPid > 0 && rtPid != hrPid, $"Run {spec.FamilyName}/{armName}/{mode} must execute separate Runtime & HydRust OS processes.");
                        Assert.Equal(0, truthReads);
                        Assert.Equal(0, csharpAlloc);
                        Assert.Equal(0, physOut);

                        var evalSlice = res.Observations.Take(Math.Min(60, res.Observations.Count)).ToArray();
                        var heldOut = identifier.EvaluateHeldOutPrediction(
                            mod, evalSlice, spec.IsPlanarMedium, spec.IsWindSailboat, spec.HasHorizObs, spec.EnableAerialGravity);

                        string termStatus = s.GetProperty("terminalStatus").GetString() ?? "Unknown";
                        bool completed = s.GetProperty("missionCompleted").GetBoolean();
                        int totalTicks = s.GetProperty("totalTicks").GetInt32();
                        double durSec = s.GetProperty("missionDurationSec").GetDouble();
                        int wpDone = s.GetProperty("waypointsCompleted").GetInt32();
                        int wpTotal = s.GetProperty("waypointsTotal").GetInt32();
                        double pathM = s.GetProperty("totalPathLengthM").GetDouble();
                        double remDistM = s.GetProperty("finalDistanceToTargetM").GetDouble();
                        double meanXte = s.GetProperty("meanCrossTrackErrorM").GetDouble();
                        double maxXte = s.GetProperty("maxCrossTrackErrorM").GetDouble();
                        int collisions = s.GetProperty("collisionCount").GetInt32();
                        int holdPosTicks = s.TryGetProperty("holdPositionTicks", out var hpt) ? hpt.GetInt32() : 0;
                        int unnecHoldTicks = s.GetProperty("unnecessaryHoldTicks").GetInt32();
                        double energyWh = s.GetProperty("energyConsumedWh").GetDouble();

                        // Pre-registered acceptance criteria (never scores zero-progress HoldPosition as success!)
                        var failReasons = new List<string>();
                        if (!completed) failReasons.Add($"NOT_COMPLETED:{termStatus}(wp={wpDone}/{wpTotal})");
                        if (collisions > 0) failReasons.Add($"COLLISIONS:{collisions}");
                        if (spec.HasHorizObs && meanXte > spec.PreRegMaxXteM) failReasons.Add($"XTE_EXCEEDED:{meanXte:F3}>{spec.PreRegMaxXteM:F2}");
                        if (durSec > spec.MaxSimSeconds + 0.1) failReasons.Add($"DURATION_EXCEEDED:{durSec:F2}");
                        if (energyWh <= 0.0) failReasons.Add("ZERO_ENERGY_READING");
                        bool accepted = failReasons.Count == 0;
                        string acceptReason = accepted ? "PASSED_PREREGISTERED_CRITERIA" : string.Join("|", failReasons);

                        // Record EVERY single raw tick into the verifiable full-resolution gzipped audit archive,
                        // plus sub-sampled (1-in-10 + first/last) P1 decision-chain samples inside telemetry_runs_v1.json.
                        string runId = $"{experimentId}_{spec.FamilyName}_s{seed}_{armName}_{mode}";
                        var samples = new List<IntelligenceLabTelemetryExporter.IntelligenceLabSampleV1>();
                        for (int idx = 0; idx < res.Ticks.Count; idx++)
                        {
                            var t = res.Ticks[idx];
                            string corrId = $"{spec.FamilyName}_s{seed}_tick{t.Tick}";
                            fullRawTicks.Add(new IntelligenceLabTelemetryExporter.RawTickArchiveRowV1(
                                run_id: runId,
                                tick: t.Tick,
                                simTimeSec: t.SimTimeSec,
                                correlationId: corrId,
                                runtimePid: rtPid,
                                hydRustPid: hrPid,
                                controlMode: t.ControlMode,
                                consumedIntentKind: t.ConsumedIntentKind,
                                consumedIntentReason: t.ConsumedIntentReason,
                                desiredFx: t.DesiredFx, desiredFy: t.DesiredFy, desiredFz: t.DesiredFz, desiredTz: t.DesiredTz,
                                achievedFx: t.AchievedFx, achievedFy: t.AchievedFy, achievedFz: t.AchievedFz, achievedTz: t.AchievedTz,
                                posX: t.PosX, posY: t.PosY, posZ: t.PosZ,
                                estX: double.IsFinite(t.EstX) ? t.EstX : null,
                                estY: double.IsFinite(t.EstY) ? t.EstY : null,
                                estZ: double.IsFinite(t.EstZ) ? t.EstZ : null,
                                yawDeg: t.YawDeg,
                                estYawDeg: double.IsFinite(t.EstYawDeg) ? t.EstYawDeg : null,
                                energyStepWh: t.EnergyStepWh,
                                activeTwinModelHash: t.ActiveTwinModelHash));

                            if (idx != 0 && idx != res.Ticks.Count - 1 && idx % 10 != 0) continue;
                            var next = idx + 1 < res.Ticks.Count ? res.Ticks[idx + 1] : t;
                            samples.Add(new IntelligenceLabTelemetryExporter.IntelligenceLabSampleV1(
                                tick: t.Tick,
                                simTimeSec: t.SimTimeSec,
                                correlationId: corrId,
                                motionExpected: !string.Equals(t.ConsumedIntentKind, "HoldPosition", StringComparison.Ordinal) &&
                                                !string.Equals(t.ConsumedIntentKind, "None", StringComparison.Ordinal),
                                estX: double.IsFinite(t.EstX) ? t.EstX : null,
                                estY: double.IsFinite(t.EstY) ? t.EstY : null,
                                estZ: double.IsFinite(t.EstZ) ? t.EstZ : null,
                                energyStepWh: t.EnergyStepWh,
                                controlMode: t.ControlMode,
                                crossTrackErrorM: spec.HasHorizObs ? meanXte : null,
                                heldOutRmseM: double.IsFinite(heldOut.PositionRmseM) ? heldOut.PositionRmseM : null,
                                horizon: 3.0,
                                prediction: new { evaluated = t.SilProposalEvaluated, changed = t.SilProposalChanged, candidate = t.SilProposalCandidateId, reason = t.SilProposalReason },
                                truth: new { x = t.PosX, y = t.PosY, z = t.PosZ, vx = t.VelX, vy = t.VelY, vz = t.VelZ, yawDeg = t.YawDeg },
                                observation: new { sailRudderDeg = t.SailRudderDeg, windNorthMps = t.WindNorthMps },
                                estimatedState: new { x = double.IsFinite(t.EstX) ? (double?)t.EstX : null, y = double.IsFinite(t.EstY) ? (double?)t.EstY : null, z = double.IsFinite(t.EstZ) ? (double?)t.EstZ : null, yawDeg = double.IsFinite(t.EstYawDeg) ? (double?)t.EstYawDeg : null },
                                activeTwinModelHash: t.ActiveTwinModelHash,
                                selectedDecision: new { kind = t.ConsumedIntentKind, reason = t.ConsumedIntentReason },
                                motionTarget: new { desiredFx = t.DesiredFx, desiredFy = t.DesiredFy, desiredFz = t.DesiredFz, desiredTz = t.DesiredTz },
                                hydroLinkCommand: new { fx = t.DesiredFx, fy = t.DesiredFy, fz = t.DesiredFz, tz = t.DesiredTz },
                                virtualOutput: new { fx = t.AchievedFx, fy = t.AchievedFy, fz = t.AchievedFz, tx = t.AchievedTx, ty = t.AchievedTy, tz = t.AchievedTz },
                                subsequentState: new { x = next.PosX, y = next.PosY, z = next.PosZ, yawDeg = next.YawDeg },
                                missionOutcome: termStatus));
                        }

                        var runRec = new IntelligenceLabTelemetryExporter.IntelligenceLabRunRecordV1(
                            schema_version: IntelligenceLabTelemetryExporter.TelemetrySchemaVersion,
                            experiment_id: experimentId,
                            run_id: runId,
                            vehicle_id: profile.Identity.VehicleId,
                            family: spec.FamilyName,
                            profile_id: spec.ProfileId,
                            profile_digest: profileDigest,
                            scenario_id: spec.ScenarioId,
                            scenario_digest: scenarioDigest,
                            seed: seed,
                            learning_arm: armName,
                            adt_mode: mode,
                            model_hash: twin.ModelHashSha256,
                            training_session_id: sessId,
                            amortization_policy: sessId is null ? "none" : "shared_per_family_seed_arm",
                            git_commit_sha: gitSha,
                            runtime_version: "2.2.0-autonomy-pkg03",
                            provenance: "HydRust_Integrated_SIL",
                            split: "evaluation",
                            training_set: $"{spec.FamilyName}_train_s{seed}",
                            evaluation_set: $"{spec.ScenarioId}_s{seed}",
                            initial_state: new { x = 0.0, y = 0.0, z = profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Underwater ? -1.0 : 0.0, yawDeg = 0.0 },
                            environment: new { spec.CurrentEastMps, spec.CurrentNorthMps, spec.CurrentOscAmpMps, spec.WindNorthMps, spec.WindOscAmpMps, spec.SlipFactor },
                            sensor_profile: new { sensorCount = profile.Sensors.Sensors.Count(x => x.IsEnabled), hasGps = profile.Sensors.HasGps, hasDepth = profile.Sensors.HasDepthSensor, hasImu = profile.Sensors.HasImu },
                            timestep: 0.05,
                            budget: spec.MaxSimSeconds,
                            terminalStatus: termStatus,
                            missionCompleted: completed,
                            totalTicks: totalTicks,
                            missionDurationSec: durSec,
                            waypointsCompleted: wpDone,
                            waypointsTotal: wpTotal,
                            totalPathLengthM: pathM,
                            finalDistanceToTargetM: remDistM,
                            meanCrossTrackErrorM: meanXte,
                            maxCrossTrackErrorM: maxXte,
                            collisionCount: collisions,
                            hold_position_ticks: holdPosTicks,
                            unnecessary_hold_ticks: unnecHoldTicks,
                            energy_wh: energyWh,
                            learning_cost_wh: learnWh,
                            recovered_wh: 0.0,
                            energy_basis: "separate",
                            heldOutPosRmseM: double.IsFinite(heldOut.PositionRmseM) ? heldOut.PositionRmseM : double.NaN,
                            heldOutYawRmseDeg: double.IsFinite(heldOut.WrappedHeadingRmseDeg) ? heldOut.WrappedHeadingRmseDeg : double.NaN,
                            runtimePid: rtPid,
                            hydRustPid: hrPid,
                            decisionTruthReadCount: truthReads,
                            csharpAllocatorCallCount: csharpAlloc,
                            physicalOutputCount: physOut,
                            acceptancePassed: accepted,
                            acceptanceReason: acceptReason,
                            samples: samples);

                        runByArmMode[(armName, mode)] = runRec;
                        allRuns.Add(runRec);
                    }

                    // HYD-INT-09 STRICT SEPARATE ADT AXIS ASSERTION: Disabled == Shadow zero decision/trajectory impact!
                    var off = runByArmMode[(armName, "Disabled")];
                    var shd = runByArmMode[(armName, "Shadow")];
                    Assert.Equal(off.terminalStatus, shd.terminalStatus);
                    Assert.Equal(off.waypointsCompleted, shd.waypointsCompleted);
                    Assert.Equal(off.totalTicks, shd.totalTicks);
                    Assert.True(Math.Abs(off.totalPathLengthM - shd.totalPathLengthM) < 1e-4,
                        $"OFF vs Shadow path diverged for {spec.FamilyName}/s{seed}/{armName}: {off.totalPathLengthM} vs {shd.totalPathLengthM}");
                    Assert.True(Math.Abs(off.energy_wh - shd.energy_wh) < 1e-6,
                        $"OFF vs Shadow energy diverged for {spec.FamilyName}/s{seed}/{armName}: {off.energy_wh} vs {shd.energy_wh}");
                }
            }
        }

        swTotal.Stop();
        Assert.Equal(5 * seedCount * 3 * 3, allRuns.Count);

        // Verify Active PredictiveAdvisory completes every family on at least all tested seeds (while keeping Fixed/Shadow failures honestly recorded!)
        foreach (var spec in specs)
        {
            var activePred = allRuns.Where(r => r.family == spec.FamilyName && r.learning_arm == "Active" && r.adt_mode == "PredictiveAdvisory").ToArray();
            Assert.True(activePred.All(r => r.acceptancePassed),
                $"{spec.FamilyName} Active/PredictiveAdvisory failed pre-registered criteria: " +
                string.Join("; ", activePred.Where(r => !r.acceptancePassed).Select(r => $"{r.run_id}:{r.acceptanceReason}")));
        }

        IntelligenceLabTelemetryExporter.ExportCampaignBundle(
            outputDir,
            allRuns,
            sessions,
            modelArtifacts,
            summaryMetadata: new
            {
                stage = stageLabel,
                seedCount,
                seeds,
                elapsedWallSeconds = swTotal.Elapsed.TotalSeconds,
                gitCommitSha = gitSha,
                isDirtyWorkingTree = isDirtyTree
            },
            reproducibility: new IntelligenceLabTelemetryExporter.ReproducibilityProvenanceV1(
                gitCommitSha: gitSha,
                isDirtyWorkingTree: isDirtyTree,
                runtimeDllSha256: runtimeDllSha256,
                hydRustBinarySha256: hydRustBinSha256,
                profileDigestsByFamily: profileDigestsByFamily,
                seeds: seeds),
            fullRawTicks: fullRawTicks);

        _output.WriteLine($"[CAMPAIGN {stageLabel}] totalRuns={allRuns.Count} completed={allRuns.Count(r => r.missionCompleted)} accepted={allRuns.Count(r => r.acceptancePassed)} wall={swTotal.Elapsed.TotalSeconds:F1}s output={outputDir}");
        foreach (var g in allRuns.GroupBy(r => (r.family, r.adt_mode, r.learning_arm)))
        {
            _output.WriteLine(
                $"  {g.Key.family,-15} | {g.Key.adt_mode,-18} | {g.Key.learning_arm,-7} | comp={g.Count(x => x.missionCompleted)}/{g.Count()} acc={g.Count(x => x.acceptancePassed)}/{g.Count()} dur={g.Average(x => x.missionDurationSec):F2}s xte={g.Average(x => x.meanCrossTrackErrorM):F3}m E={g.Average(x => x.energy_wh):F4}Wh learnE={g.Average(x => x.learning_cost_wh):F4}Wh rmse={g.Average(x => x.heldOutPosRmseM):F4}m");
        }
    }
}

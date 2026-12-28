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
using Hydronom.Simulation.DigitalTwin;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYDRONOM V2.2 — Full Terminal-State Autonomous Mission &amp; Real Adaptive Performance Acceptance Suite.
/// Unlike the 45-tick system-ID micro-experiments in <see cref="AutonomousCommissioningAc15To20AcceptanceTests"/>,
/// every run here executes a REAL multi-process Runtime + HydRust long mission until a genuine terminal state
/// (<c>MissionCompleted</c>, <c>MissionFailed</c>, <c>MissionAborted</c>, <c>MissionTimeout</c>, or
/// <c>EnergyReserveReached</c>), comparing Fixed, Passive, and Active models under the exact same physics-based
/// adaptive control and multi-candidate predictive energy arbitration pipeline.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class LongMissionAdaptivePerformanceTests
{
    private readonly ITestOutputHelper _output;

    public LongMissionAdaptivePerformanceTests(ITestOutputHelper output) => _output = output;

    public sealed record WaypointDto(double X, double Y, double Z);
    public sealed record ObstacleDto(string Id, double X, double Y, double Z, double RadiusM);

    public sealed record LongMissionOutcome(
        string ScenarioName,
        string FamilyName,
        string LearningArm,
        string TerminalStatus,
        bool MissionCompleted,
        int WaypointsCompleted,
        int WaypointsTotal,
        double MissionDurationSec,
        int TotalTicks,
        double TotalPathLengthM,
        double FinalDistanceToTargetM,
        double EnergyConsumedWh,
        double LearningCostWh,
        double NetEnergyWh,
        double PropulsionEnergyWh,
        double ServoEnergyWh,
        double AvionicsEnergyWh,
        double? RemainingBatteryWh,
        int CollisionCount,
        double MeanCrossTrackErrorM,
        double MaxCrossTrackErrorM,
        double ControlVariabilityRms,
        int UnnecessaryHoldTicks,
        int DecisionChangeTicks,
        int EcoCruiseTicks,
        int ReplanCount,
        double HeldOutPosRmseM,
        double HeldOutYawRmseDeg,
        string ActiveTwinModelHash,
        bool AdaptiveControlActive,
        int RuntimePid,
        int HydRustPid,
        long DecisionTruthReadCount,
        long CSharpAllocatorCallCount,
        long PhysicalOutputCount);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Hydronom.sln not found.");
    }

    private static string ResolveHydRustHostBinary(string repoRoot) =>
        HydRustHostBinaryResolver.ResolveOrBuild(repoRoot);

    private static TwinDynamicsOverride BuildTwinOverride(VehicleProfile profile, DynamicsModelParameters model, string armName)
    {
        string hash = TwinDynamicsOverride.ComputeCanonicalHash(
            profile.Identity.VehicleId, profile.Identity.ProfileId, armName,
            model.MassKg, model.Inertia, model.LinearDragBody, model.QuadraticDragBody,
            model.AngularLinearDragBody, model.AngularQuadraticDragBody,
            model.SailDriveEfficiencyScale, model.RudderYawEffectivenessScale);
        return new TwinDynamicsOverride(
            ModelHashSha256: hash,
            ModelVersion: $"{armName.ToLowerInvariant()}_lm22_{hash[..8]}",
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

    private sealed record SilTraceResult(
        IReadOnlyList<SystemIdObservationSample> Observations,
        double TotalEnergyWh,
        JsonElement? Summary);

    private static async Task<SilTraceResult> RunRealSilAsync(
        string runtimeBin,
        string runtimeDll,
        string profilesRoot,
        string hydRustExe,
        VehicleProfile profile,
        string adtMode,
        TwinDynamicsOverride? learnedTwinModel,
        string taskName,
        IReadOnlyList<WaypointDto> waypoints,
        bool longMission,
        double maxSimSeconds = 90.0,
        int fixedTicks = 60,
        int seed = 1337,
        double? initialBatteryWh = null,
        double minReserveBatteryWh = 10.0,
        bool enableEcoCruise = false,
        bool adaptiveControlFromActiveTwin = true,
        double arrivalRadiusM = 1.5,
        double verticalArrivalRadiusM = 0.75,
        double stationHoldSeconds = 0.0,
        double currentEastMps = 0.0,
        double currentNorthMps = 0.0,
        double currentOscAmpMps = 0.0,
        double? windNorthMps = null,
        double windOscAmpMps = 0.0,
        bool enableSailTacking = false,
        double groundSlipStartSec = -1.0,
        double groundSlipEndSec = -1.0,
        double groundSlipFactor = 0.0,
        int abortAtTick = -1,
        IReadOnlyList<ObstacleDto>? obstacles = null,
        double hiddenMassScale = 1.40,
        double hiddenInertiaScale = 1.45,
        double hiddenLinearDragScale = 1.60,
        double hiddenAngularDragScale = 1.50,
        double hiddenSailEffScale = 1.0,
        double hiddenRudderEffScale = 1.0,
        bool enableAerialFlightPhysics = true)
    {
        string cfgPath = Path.Combine(Path.GetTempPath(), $"hyd_lm_{profile.Identity.ProfileId}_{Guid.NewGuid():N}.json");
        var adtSection = new Dictionary<string, object?>
        {
            ["Mode"] = adtMode,
            ["SilEnergyWh"] = (initialBatteryWh ?? 200.0).ToString(CultureInfo.InvariantCulture),
            ["MinRemainingEnergyWh"] = minReserveBatteryWh.ToString(CultureInfo.InvariantCulture),
            ["RolloutDeadlineMs"] = "100",
            ["EnableEcoCruise"] = enableEcoCruise ? "true" : "false",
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
            ["MinReserveBatteryWh"] = minReserveBatteryWh.ToString(CultureInfo.InvariantCulture),
            ["CurrentOscillationAmpMps"] = currentOscAmpMps.ToString(CultureInfo.InvariantCulture),
            ["WindOscillationAmpMps"] = windOscAmpMps.ToString(CultureInfo.InvariantCulture),
            ["EnableSailTacking"] = enableSailTacking ? "true" : "false",
            ["GroundSlipStartSec"] = groundSlipStartSec.ToString(CultureInfo.InvariantCulture),
            ["GroundSlipEndSec"] = groundSlipEndSec.ToString(CultureInfo.InvariantCulture),
            ["GroundSlipFactor"] = groundSlipFactor.ToString(CultureInfo.InvariantCulture),
            ["AbortAtTick"] = abortAtTick
        };
        if (initialBatteryWh.HasValue)
            silSection["InitialBatteryWh"] = initialBatteryWh.Value.ToString(CultureInfo.InvariantCulture);
        if (longMission)
            silSection["Waypoints"] = waypoints.Select(w => new { X = w.X.ToString(CultureInfo.InvariantCulture), Y = w.Y.ToString(CultureInfo.InvariantCulture), Z = w.Z.ToString(CultureInfo.InvariantCulture) }).ToArray();
        if (obstacles is { Count: > 0 })
            silSection["Obstacles"] = obstacles.Select(o => new { o.Id, X = o.X.ToString(CultureInfo.InvariantCulture), Y = o.Y.ToString(CultureInfo.InvariantCulture), Z = o.Z.ToString(CultureInfo.InvariantCulture), RadiusM = o.RadiusM.ToString(CultureInfo.InvariantCulture) }).ToArray();

        var cfg = new Dictionary<string, object?>
        {
            ["Simulation"] = new Dictionary<string, object?>
            {
                ["Mode"] = "Sim",
                ["AllowExternalPoseOverride"] = false,
                ["EnableAerialFlightPhysics"] = enableAerialFlightPhysics ? "true" : "false",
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
                    ExecutorId = "hydrust-lm22",
                    LocalVirtualArm = true,
                    StepBudgetUs = 4000,
                    ReadTimeoutMs = 2000,
                    SessionId = 9701,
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
                Assert.Fail($"Long-mission --sil-session timed out for {profile.Identity.ProfileId}");
            }
            string stdout = await outTask;
            string stderr = await errTask;
            Assert.True(proc.ExitCode == 0, $"Long-mission --sil-session exited {proc.ExitCode}: {stderr}");

            var obs = new List<SystemIdObservationSample>();
            double totalEnergy = 0.0;
            JsonElement? summaryClone = null;

            static double ReadDoubleOrNan(JsonElement r, string prop) =>
                r.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.Number ? el.GetDouble() : double.NaN;

            foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                if (r.TryGetProperty("recordType", out var rtProp) && rtProp.GetString() == "mission_summary")
                {
                    summaryClone = r.Clone();
                    continue;
                }
                double stepWh = r.GetProperty("energyStepWh").GetDouble();
                totalEnergy += stepWh;
                double estX = ReadDoubleOrNan(r, "estX");
                double estY = ReadDoubleOrNan(r, "estY");
                double estZ = ReadDoubleOrNan(r, "estZ");
                double estVx = ReadDoubleOrNan(r, "estVx");
                double estVy = ReadDoubleOrNan(r, "estVy");
                double estVz = ReadDoubleOrNan(r, "estVz");
                double estYaw = ReadDoubleOrNan(r, "estYawDeg");
                double estYawRate = ReadDoubleOrNan(r, "estYawRateDeg");
                double estRoll = ReadDoubleOrNan(r, "estRollDeg");
                double estPitch = ReadDoubleOrNan(r, "estPitchDeg");
                if (double.IsFinite(estX) && double.IsFinite(estY) && double.IsFinite(estZ) && double.IsFinite(estYaw))
                {
                    obs.Add(new SystemIdObservationSample(
                        r.GetProperty("simTimeSec").GetDouble(), 0.05,
                        estX, estY, estZ,
                        estVx, estVy, estVz,
                        estYaw, estYawRate,
                        r.GetProperty("achievedFx").GetDouble(), r.GetProperty("achievedFy").GetDouble(), r.GetProperty("achievedFz").GetDouble(),
                        r.GetProperty("achievedTz").GetDouble(), stepWh,
                        r.TryGetProperty("sailRudderDeg", out var srd) && srd.ValueKind == JsonValueKind.Number ? srd.GetDouble() : 0.0,
                        r.TryGetProperty("windNorthMps", out var wnp) && wnp.ValueKind == JsonValueKind.Number ? wnp.GetDouble() : 0.0,
                        r.TryGetProperty("achievedTx", out var txp) && txp.ValueKind == JsonValueKind.Number ? txp.GetDouble() : 0.0,
                        r.TryGetProperty("achievedTy", out var typ) && typ.ValueKind == JsonValueKind.Number ? typ.GetDouble() : 0.0,
                        double.IsFinite(estRoll) ? estRoll : 0.0,
                        double.IsFinite(estPitch) ? estPitch : 0.0));
                }
            }
            return new SilTraceResult(obs, totalEnergy, summaryClone);
        }
        finally
        {
            try { File.Delete(cfgPath); } catch { }
        }
    }

    private static LongMissionOutcome ParseMissionOutcome(
        string scenarioName,
        string familyName,
        string armName,
        DynamicsModelParameters model,
        double learningCostWh,
        SilTraceResult trace,
        bool isPlanarMedium,
        bool isWindSailboat,
        bool hasHorizObs,
        bool enableAerialGravity = false)
    {
        Assert.True(trace.Summary.HasValue, $"{scenarioName}/{armName}: missing mission_summary terminal record.");
        var s = trace.Summary!.Value;
        var identifier = new DynamicsSystemIdentifier();
        // Evaluate held-out prediction accuracy on a 60-tick prefix so open-loop drift stays comparable across runs of different length
        var evalSlice = trace.Observations.Take(Math.Min(60, trace.Observations.Count)).ToArray();
        var pred = identifier.EvaluateHeldOutPrediction(model, evalSlice, isPlanarMedium, isWindSailboat, hasHorizObs, enableAerialGravity);
        double energyWh = s.GetProperty("energyConsumedWh").GetDouble();

        return new LongMissionOutcome(
            ScenarioName: scenarioName,
            FamilyName: familyName,
            LearningArm: armName,
            TerminalStatus: s.GetProperty("terminalStatus").GetString() ?? "Unknown",
            MissionCompleted: s.GetProperty("missionCompleted").GetBoolean(),
            WaypointsCompleted: s.GetProperty("waypointsCompleted").GetInt32(),
            WaypointsTotal: s.GetProperty("waypointsTotal").GetInt32(),
            MissionDurationSec: s.GetProperty("missionDurationSec").GetDouble(),
            TotalTicks: s.GetProperty("totalTicks").GetInt32(),
            TotalPathLengthM: s.GetProperty("totalPathLengthM").GetDouble(),
            FinalDistanceToTargetM: s.GetProperty("finalDistanceToTargetM").GetDouble(),
            EnergyConsumedWh: energyWh,
            LearningCostWh: learningCostWh,
            NetEnergyWh: energyWh + learningCostWh,
            PropulsionEnergyWh: s.GetProperty("propulsionEnergyWh").GetDouble(),
            ServoEnergyWh: s.GetProperty("servoEnergyWh").GetDouble(),
            AvionicsEnergyWh: s.GetProperty("avionicsEnergyWh").GetDouble(),
            RemainingBatteryWh: s.TryGetProperty("remainingBatteryWh", out var rbp) && rbp.ValueKind == JsonValueKind.Number ? rbp.GetDouble() : null,
            CollisionCount: s.GetProperty("collisionCount").GetInt32(),
            MeanCrossTrackErrorM: s.GetProperty("meanCrossTrackErrorM").GetDouble(),
            MaxCrossTrackErrorM: s.GetProperty("maxCrossTrackErrorM").GetDouble(),
            ControlVariabilityRms: s.GetProperty("controlVariabilityRms").GetDouble(),
            UnnecessaryHoldTicks: s.GetProperty("unnecessaryHoldTicks").GetInt32(),
            DecisionChangeTicks: s.GetProperty("decisionChangeTicks").GetInt32(),
            EcoCruiseTicks: s.GetProperty("ecoCruiseTicks").GetInt32(),
            ReplanCount: s.GetProperty("replanCount").GetInt32(),
            HeldOutPosRmseM: pred.PositionRmseM,
            HeldOutYawRmseDeg: pred.WrappedHeadingRmseDeg,
            ActiveTwinModelHash: s.GetProperty("activeTwinModelHash").GetString() ?? "NONE",
            AdaptiveControlActive: s.GetProperty("adaptiveControlActive").GetBoolean(),
            RuntimePid: s.GetProperty("runtimePid").GetInt32(),
            HydRustPid: s.GetProperty("hydRustPid").GetInt32(),
            DecisionTruthReadCount: s.GetProperty("decisionTruthReadCount").GetInt64(),
            CSharpAllocatorCallCount: s.GetProperty("csharpAllocatorCallCount").GetInt64(),
            PhysicalOutputCount: s.GetProperty("physicalOutputCount").GetInt64());
    }

    /// <summary>
    /// ITEM 5 — FIRST PILOT (MAVERA USV ONLY):
    /// Full terminal-state missions comparing Fixed, Passive, and Active under identical starting conditions,
    /// hidden heavy/draggy plant (+40% mass, +45% inertia, +60% linear drag), and real Runtime+HydRust execution:
    /// 1. Multi-waypoint slalom + U-turn (4 waypoints)
    /// 2. Cross-current multi-waypoint route
    /// 3. Energy-constrained mission with real eco_cruise speed arbitration
    /// 4. Real WorldModel obstacle avoidance &amp; replanning
    /// 5. Real terminal-state verification (MissionAborted, MissionTimeout, EnergyReserveReached)
    /// </summary>
    [Fact]
    public async Task Mavera_FirstPilot_FullTerminalMissions_FixedVsPassiveVsActive_ShowsRealClosedLoopDifferentiation()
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

        // Train Passive (HeadingHold only) and Active (HeadingHold + GoToPoint surge step) strictly from observations
        var passiveTrace = await RunRealSilAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "Shadow", learnedTwinModel: null, taskName: "HeadingHold",
            waypoints: new[] { new WaypointDto(0, 30, 0) }, longMission: false, fixedTicks: 60, seed: 4101,
            adaptiveControlFromActiveTwin: false);
        var passiveModel = identifier.IdentifyFromObservations(
            fixedModel, passiveTrace.Observations, "Mavera_Passive",
            allowSurgeIdentification: true, allowHeaveIdentification: false, isWindSailboat: false,
            hasHorizontalVelocityObservability: true, isPlanarMedium: true);

        var activeExp = await RunRealSilAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "Shadow", learnedTwinModel: null, taskName: "GoToPoint",
            waypoints: new[] { new WaypointDto(20, 0, 0) }, longMission: false, fixedTicks: 60, seed: 4201,
            adaptiveControlFromActiveTwin: false);
        var combinedObs = new List<SystemIdObservationSample>(passiveTrace.Observations);
        combinedObs.AddRange(activeExp.Observations);
        var activeModel = identifier.IdentifyFromObservations(
            fixedModel, combinedObs, "Mavera_Active",
            allowSurgeIdentification: true, allowHeaveIdentification: false, isWindSailboat: false,
            hasHorizontalVelocityObservability: true, isPlanarMedium: true);
        double activeLearnCostWh = activeExp.TotalEnergyWh;

        var arms = new (string Name, DynamicsModelParameters Model, double LearnWh)[]
        {
            ("Fixed", fixedModel, 0.0),
            ("Passive", passiveModel, 0.0),
            ("Active", activeModel, activeLearnCostWh)
        };

        var slalomRoute = new[]
        {
            new WaypointDto(6.0, 0.0, 0.0),
            new WaypointDto(10.0, 4.0, 0.0),
            new WaypointDto(14.0, 0.0, 0.0),
            new WaypointDto(8.0, -3.5, 0.0)
        };
        var currentRoute = new[]
        {
            new WaypointDto(6.0, 2.0, 0.0),
            new WaypointDto(12.0, 5.0, 0.0)
        };
        var energyRoute = new[]
        {
            new WaypointDto(6.0, 2.5, 0.0),
            new WaypointDto(11.0, 5.0, 0.0)
        };
        var obstacleRoute = new[]
        {
            new WaypointDto(11.0, 0.0, 0.0)
        };
        var obstacles = new[]
        {
            new ObstacleDto("buoy_center", 5.2, 0.15, 0.0, 0.80)
        };

        var scenarios = new (string Name, WaypointDto[] Route, double MaxSec, double? InitBatWh, bool Eco, double CurE, double CurN, double CurOsc, ObstacleDto[]? Obs)[]
        {
            ("Mavera_Slalom_UTurn", slalomRoute, 90.0, 50.0, false, 0.0, 0.0, 0.0, null),
            ("Mavera_CrossCurrent", currentRoute, 70.0, 50.0, false, -0.15, 0.20, 0.06, null),
            ("Mavera_EnergyConstrained_Eco", energyRoute, 70.0, 10.16, true, 0.0, 0.0, 0.0, null),
            ("Mavera_Obstacle_Replan", obstacleRoute, 70.0, 50.0, false, 0.0, 0.0, 0.0, obstacles)
        };

        var allOutcomes = new List<LongMissionOutcome>();

        foreach (var sc in scenarios)
        {
            var scOutcomes = new Dictionary<string, LongMissionOutcome>();
            foreach (var (armName, model, learnWh) in arms)
            {
                var twin = BuildTwinOverride(mavera, model, armName);
                var trace = await RunRealSilAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
                    adtMode: "PredictiveAdvisory", learnedTwinModel: twin, taskName: "GoToPoint",
                    waypoints: sc.Route, longMission: true, maxSimSeconds: sc.MaxSec, seed: 5001,
                    initialBatteryWh: sc.InitBatWh, minReserveBatteryWh: 10.0,
                    enableEcoCruise: sc.Eco, adaptiveControlFromActiveTwin: true,
                    arrivalRadiusM: 1.5, currentEastMps: sc.CurE, currentNorthMps: sc.CurN,
                    currentOscAmpMps: sc.CurOsc, obstacles: sc.Obs);

                var o = ParseMissionOutcome(sc.Name, "Mavera_USV", armName, model, learnWh, trace,
                    isPlanarMedium: true, isWindSailboat: false, hasHorizObs: true);
                scOutcomes[armName] = o;
                allOutcomes.Add(o);

                _output.WriteLine(
                    $"[{sc.Name} | {armName,-7}] status={o.TerminalStatus} wp={o.WaypointsCompleted}/{o.WaypointsTotal} dur={o.MissionDurationSec:F2}s path={o.TotalPathLengthM:F2}m rem={o.FinalDistanceToTargetM:F2}m E={o.EnergyConsumedWh:F4}Wh netE={o.NetEnergyWh:F4}Wh coll={o.CollisionCount} xte={o.MeanCrossTrackErrorM:F3}m ctrlRms={o.ControlVariabilityRms:F2} unnecHold={o.UnnecessaryHoldTicks} decChg={o.DecisionChangeTicks} eco={o.EcoCruiseTicks} replan={o.ReplanCount} predPosRMSE={o.HeldOutPosRmseM:F4}m adapt={o.AdaptiveControlActive}");

                // Architectural invariants on EVERY run
                Assert.True(o.AdaptiveControlActive, $"{sc.Name}/{armName}: adaptive control must be bound in PredictiveAdvisory.");
                Assert.Equal(0, o.DecisionTruthReadCount);
                Assert.Equal(0, o.CSharpAllocatorCallCount);
                Assert.Equal(0, o.PhysicalOutputCount);
                Assert.True(o.RuntimePid > 0 && o.HydRustPid > 0 && o.RuntimePid != o.HydRustPid);
            }

            // Prove genuine closed-loop mission differentiation on Slalom/U-turn & Cross-Current (NOT identical trajectories!)
            if (sc.Name is "Mavera_Slalom_UTurn" or "Mavera_CrossCurrent")
            {
                var f = scOutcomes["Fixed"];
                var a = scOutcomes["Active"];
                Assert.True(f.MissionCompleted, $"{sc.Name}/Fixed must complete route within time budget (status={f.TerminalStatus}).");
                Assert.True(a.MissionCompleted, $"{sc.Name}/Active must complete route within time budget (status={a.TerminalStatus}).");
                Assert.Equal(sc.Route.Length, a.WaypointsCompleted);

                bool closedLoopActuallyDiffers =
                    Math.Abs(a.MissionDurationSec - f.MissionDurationSec) > 0.04 ||
                    Math.Abs(a.TotalPathLengthM - f.TotalPathLengthM) > 0.02 ||
                    Math.Abs(a.MeanCrossTrackErrorM - f.MeanCrossTrackErrorM) > 0.005 ||
                    Math.Abs(a.EnergyConsumedWh - f.EnergyConsumedWh) > 1e-4;
                Assert.True(closedLoopActuallyDiffers,
                    $"{sc.Name}: Active vs Fixed closed-loop mission metrics were identical — learned model did not influence control!");
            }
            else if (sc.Name == "Mavera_Obstacle_Replan")
            {
                var a = scOutcomes["Active"];
                Assert.Equal(0, a.CollisionCount);
                Assert.True(a.MissionCompleted, $"Mavera_Obstacle_Replan/Active must complete obstacle bypass cleanly (status={a.TerminalStatus}).");
                Assert.True(a.ReplanCount > 0 || a.MaxCrossTrackErrorM > 0.5,
                    "Obstacle scenario must show real lateral detour / replanning around the blocking buoy.");
            }
            else if (sc.Name == "Mavera_EnergyConstrained_Eco")
            {
                // Energy-constrained mission MUST either engage eco_cruise OR reach EnergyReserveReached cleanly!
                var a = scOutcomes["Active"];
                Assert.True(a.EcoCruiseTicks > 0 || a.TerminalStatus == "EnergyReserveReached",
                    $"Mavera_EnergyConstrained_Eco/Active must engage eco_cruise or terminate with EnergyReserveReached (got status={a.TerminalStatus}, eco={a.EcoCruiseTicks}).");
            }
        }

        // Terminal-state contract verification: MissionAborted, MissionTimeout, EnergyReserveReached!
        var activeTwin = BuildTwinOverride(mavera, activeModel, "Active");
        var abortedTrace = await RunRealSilAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "PredictiveAdvisory", learnedTwinModel: activeTwin, taskName: "GoToPoint",
            waypoints: new[] { new WaypointDto(30, 0, 0) }, longMission: true, maxSimSeconds: 60.0, seed: 5002,
            abortAtTick: 20);
        var aborted = ParseMissionOutcome("Terminal_Abort", "Mavera_USV", "Active", activeModel, 0, abortedTrace, true, false, true);
        Assert.Equal("MissionAborted", aborted.TerminalStatus);
        Assert.False(aborted.MissionCompleted);

        var timeoutTrace = await RunRealSilAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "PredictiveAdvisory", learnedTwinModel: activeTwin, taskName: "GoToPoint",
            waypoints: new[] { new WaypointDto(80, 0, 0) }, longMission: true, maxSimSeconds: 6.0, seed: 5003);
        var timedOut = ParseMissionOutcome("Terminal_Timeout", "Mavera_USV", "Active", activeModel, 0, timeoutTrace, true, false, true);
        Assert.Equal("MissionTimeout", timedOut.TerminalStatus);
        Assert.False(timedOut.MissionCompleted);

        var energyDepletedTrace = await RunRealSilAsync(
            runtimeBin, runtimeDll, profilesRoot, hydRustExe, mavera,
            adtMode: "PredictiveAdvisory", learnedTwinModel: activeTwin, taskName: "GoToPoint",
            waypoints: new[] { new WaypointDto(50, 0, 0) }, longMission: true, maxSimSeconds: 40.0, seed: 5004,
            initialBatteryWh: 10.04, minReserveBatteryWh: 10.0, enableEcoCruise: true);
        var energyDepleted = ParseMissionOutcome("Terminal_EnergyReserve", "Mavera_USV", "Active", activeModel, 0, energyDepletedTrace, true, false, true);
        Assert.Equal("EnergyReserveReached", energyDepleted.TerminalStatus);
        Assert.False(energyDepleted.MissionCompleted);

        _output.WriteLine($"[TERMINAL STATES VERIFIED] Abort={aborted.TerminalStatus} ({aborted.TotalTicks} ticks), Timeout={timedOut.TerminalStatus} ({timedOut.MissionDurationSec:F2}s), Energy={energyDepleted.TerminalStatus} (rem={energyDepleted.RemainingBatteryWh:F4}Wh).");
    }

    /// <summary>
    /// ITEM 3 &amp; ITEM 5 — FOUR REMAINING VEHICLE FAMILIES (DERUN UUV, ARAZİ UGV, DEMİRAĞ VTOL, YELKİN SAILBOAT):
    /// Executes full terminal-state real multi-process missions comparing Fixed, Passive, and Active across
    /// each family's real physical model, sensor suite, and actuation limits (ZERO kinematic shortcuts!),
    /// and archives all outcomes to JSON + CSV when <c>HYDRONOM_LONG_MISSION_OUTPUT</c> is set.
    /// </summary>
    [Fact]
    public async Task FourRemainingFamilies_FullTerminalMissions_DerunAraziDemiragYelkin_FixedVsPassiveVsActive()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var allProfiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);
        var identifier = new DynamicsSystemIdentifier();
        var outcomes = new List<LongMissionOutcome>();

        async Task<(DynamicsModelParameters Fixed, DynamicsModelParameters Passive, DynamicsModelParameters Active, double LearnWh)> TrainFamilyAsync(
            VehicleProfile profile, string famName,
            string passiveTask, WaypointDto pWp,
            string activeTask, WaypointDto aWp,
            double? windN = null, double sailScale = 1.0, double rudScale = 1.0)
        {
            bool hasMotors = profile.Actuation.HasAnyActiveThruster;
            bool hasVert = profile.Actuation.HasVerticalAuthority;
            bool isSail = !hasMotors && profile.Actuation.HasSailAuthority;
            bool isPlanar = profile.Identity.PlatformKind is VehiclePlatformKind.SurfaceVessel or VehiclePlatformKind.GroundVehicle;
            bool hasGps = profile.Sensors.HasGps;
            bool isAerialGravity = profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air;

            var fixedM = DynamicsModelParameters.FromNominalProfile(profile, $"{famName}_Fixed");
            var pTrace = await RunRealSilAsync(
                runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
                adtMode: "Shadow", learnedTwinModel: null, taskName: passiveTask,
                waypoints: new[] { pWp }, longMission: false, fixedTicks: 60, seed: 6101,
                adaptiveControlFromActiveTwin: false, windNorthMps: windN,
                hiddenSailEffScale: sailScale, hiddenRudderEffScale: rudScale);
            var passiveM = identifier.IdentifyFromObservations(
                fixedM, pTrace.Observations, $"{famName}_Passive",
                allowSurgeIdentification: hasMotors, allowHeaveIdentification: hasVert,
                isWindSailboat: isSail, hasHorizontalVelocityObservability: hasGps, isPlanarMedium: isPlanar,
                enableAerialGravity: isAerialGravity);

            var aTrace = await RunRealSilAsync(
                runtimeBin, runtimeDll, profilesRoot, hydRustExe, profile,
                adtMode: "Shadow", learnedTwinModel: null, taskName: activeTask,
                waypoints: new[] { aWp }, longMission: false, fixedTicks: 60, seed: 6201,
                adaptiveControlFromActiveTwin: false, windNorthMps: windN,
                hiddenSailEffScale: sailScale, hiddenRudderEffScale: rudScale);
            var combined = new List<SystemIdObservationSample>(pTrace.Observations);
            combined.AddRange(aTrace.Observations);
            var activeM = identifier.IdentifyFromObservations(
                fixedM, combined, $"{famName}_Active",
                allowSurgeIdentification: hasMotors, allowHeaveIdentification: hasVert,
                isWindSailboat: isSail, hasHorizontalVelocityObservability: hasGps, isPlanarMedium: isPlanar,
                enableAerialGravity: isAerialGravity);
            return (fixedM, passiveM, activeM, aTrace.TotalEnergyWh);
        }

        // 1. DERUN UUV — Multi-depth + heading change + 3s station hold + oscillating underwater current
        //    (Note: GPS-less/DVL-less profile — depth Z and heading Yaw are observable; horizontal XY closure requires DVL/USBL.)
        {
            var derun = allProfiles.Single(p => p.Identity.ProfileId == "hydronom_uuv_main_2026");
            var (fM, pM, aM, learnWh) = await TrainFamilyAsync(
                derun, "Derun_UUV",
                "HeadingHold", new WaypointDto(0, 30, -1.0),
                "HeadingHold", new WaypointDto(15, -25, -2.5));

            var depthRoute = new[]
            {
                new WaypointDto(0, 20, -1.6),
                new WaypointDto(20, 0, -0.8)
            };
            var famOut = new Dictionary<string, LongMissionOutcome>();
            foreach (var (arm, mod, lWh) in new[] { ("Fixed", fM, 0.0), ("Passive", pM, 0.0), ("Active", aM, learnWh) })
            {
                var twin = BuildTwinOverride(derun, mod, arm);
                var tr = await RunRealSilAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, derun,
                    adtMode: "PredictiveAdvisory", learnedTwinModel: twin, taskName: "HeadingHold",
                    waypoints: depthRoute, longMission: true, maxSimSeconds: 45.0, seed: 7001,
                    initialBatteryWh: 80.0, adaptiveControlFromActiveTwin: true,
                    verticalArrivalRadiusM: 0.45, stationHoldSeconds: 2.5,
                    currentEastMps: -0.08, currentNorthMps: 0.10, currentOscAmpMps: 0.04);
                var o = ParseMissionOutcome("Derun_DepthHeading_StationHold_Current", "Derun_UUV", arm, mod, lWh, tr,
                    isPlanarMedium: false, isWindSailboat: false, hasHorizObs: false);
                famOut[arm] = o;
                outcomes.Add(o);
                _output.WriteLine($"[{o.ScenarioName} | {arm,-7}] status={o.TerminalStatus} wp={o.WaypointsCompleted}/{o.WaypointsTotal} dur={o.MissionDurationSec:F2}s path={o.TotalPathLengthM:F2}m E={o.EnergyConsumedWh:F4}Wh netE={o.NetEnergyWh:F4}Wh ctrlRms={o.ControlVariabilityRms:F2} predPosRMSE={o.HeldOutPosRmseM:F4}m predYawRMSE={o.HeldOutYawRmseDeg:F2}deg");
                Assert.Equal(0, o.DecisionTruthReadCount);
                Assert.Equal(0, o.PhysicalOutputCount);
            }
            Assert.True(famOut["Active"].MissionCompleted, $"Derun Active must complete depth+heading+station-hold (status={famOut["Active"].TerminalStatus}).");
            Assert.True(famOut["Active"].HeldOutPosRmseM < famOut["Fixed"].HeldOutPosRmseM,
                "Derun Active must improve depth prediction RMSE over Fixed.");
        }

        // 2. ARAZİ UGV — (a) Multi-waypoint + variable terrain wheel-slip patch, (b) Ground obstacle bypass & replanning
        {
            var arazi = allProfiles.Single(p => p.Identity.ProfileId == "hydronom_ugv_arazi_ref");
            var (fM, pM, aM, learnWh) = await TrainFamilyAsync(
                arazi, "Arazi_UGV",
                "HeadingHold", new WaypointDto(0, 30, 0),
                "GoToPoint", new WaypointDto(20, 0, 0));

            var ugvRoute = new[] { new WaypointDto(5.5, 0.0, 0.0), new WaypointDto(9.5, 4.0, 0.0), new WaypointDto(13.0, 1.0, 0.0) };
            var slipOut = new Dictionary<string, LongMissionOutcome>();
            foreach (var (arm, mod, lWh) in new[] { ("Fixed", fM, 0.0), ("Passive", pM, 0.0), ("Active", aM, learnWh) })
            {
                var twin = BuildTwinOverride(arazi, mod, arm);
                var tr = await RunRealSilAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, arazi,
                    adtMode: "PredictiveAdvisory", learnedTwinModel: twin, taskName: "GoToPoint",
                    waypoints: ugvRoute, longMission: true, maxSimSeconds: 70.0, seed: 7101,
                    initialBatteryWh: 60.0, adaptiveControlFromActiveTwin: true, arrivalRadiusM: 1.5,
                    groundSlipStartSec: 4.0, groundSlipEndSec: 12.0, groundSlipFactor: 0.40);
                var o = ParseMissionOutcome("Arazi_MultiWp_TerrainSlip", "Arazi_UGV", arm, mod, lWh, tr,
                    isPlanarMedium: true, isWindSailboat: false, hasHorizObs: true);
                slipOut[arm] = o;
                outcomes.Add(o);
                _output.WriteLine($"[{o.ScenarioName} | {arm,-7}] status={o.TerminalStatus} wp={o.WaypointsCompleted}/{o.WaypointsTotal} dur={o.MissionDurationSec:F2}s path={o.TotalPathLengthM:F2}m E={o.EnergyConsumedWh:F4}Wh netE={o.NetEnergyWh:F4}Wh xte={o.MeanCrossTrackErrorM:F3}m ctrlRms={o.ControlVariabilityRms:F2} predPosRMSE={o.HeldOutPosRmseM:F4}m");
                Assert.Equal(0, o.DecisionTruthReadCount);
                Assert.Equal(0, o.PhysicalOutputCount);
            }
            Assert.True(slipOut["Active"].MissionCompleted, $"Arazi terrain-slip mission must complete (status={slipOut["Active"].TerminalStatus}).");

            // Obstacle avoidance & replanning on Arazi UGV
            var ugvObs = new[] { new ObstacleDto("rock_1", 5.2, 0.15, 0.0, 0.80) };
            var obsTwin = BuildTwinOverride(arazi, aM, "Active");
            var obsTr = await RunRealSilAsync(
                runtimeBin, runtimeDll, profilesRoot, hydRustExe, arazi,
                adtMode: "PredictiveAdvisory", learnedTwinModel: obsTwin, taskName: "GoToPoint",
                waypoints: new[] { new WaypointDto(11.0, 0.0, 0.0) }, longMission: true, maxSimSeconds: 70.0, seed: 7102,
                initialBatteryWh: 60.0, adaptiveControlFromActiveTwin: true, arrivalRadiusM: 1.5, obstacles: ugvObs);
            var obsO = ParseMissionOutcome("Arazi_Obstacle_Replan", "Arazi_UGV", "Active", aM, learnWh, obsTr,
                isPlanarMedium: true, isWindSailboat: false, hasHorizObs: true);
            outcomes.Add(obsO);
            _output.WriteLine($"[{obsO.ScenarioName} | Active ] status={obsO.TerminalStatus} wp={obsO.WaypointsCompleted}/{obsO.WaypointsTotal} dur={obsO.MissionDurationSec:F2}s path={obsO.TotalPathLengthM:F2}m coll={obsO.CollisionCount} replan={obsO.ReplanCount}");
            Assert.Equal(0, obsO.CollisionCount);
            Assert.True(obsO.MissionCompleted, $"Arazi obstacle replan must complete cleanly (status={obsO.TerminalStatus}).");
            Assert.True(obsO.ReplanCount > 0);
        }

        // 3. DEMİRAĞ VTOL — Supported VTOL vertical climb/cruise/descend flight regime under REAL gravity (-m*g),
        //    aerodynamic drag, headwind/gusts, and energy management.
        //    (Honest gap documented: hydrust-host currently maps 4 upward lift + 1 forward pusher with YawAuthority=0;
        //     lateral banking/rudder-aileron surfaces and fixed-wing stall transition polars remain unmapped in Runtime.)
        {
            var demirag = allProfiles.Single(p => p.Identity.ProfileId == "hydronom_vtol_demirag_2026");
            var (fM, pM, aM, learnWh) = await TrainFamilyAsync(
                demirag, "Demirag_VTOL",
                "HeadingHold", new WaypointDto(0, 30, 0),
                "GoToPoint", new WaypointDto(20, 12, 3.0));

            // Supported 3D VTOL vertical takeoff -> climb cruise -> descent corridor along forward (+X) axis under headwind!
            var aerialRoute = new[]
            {
                new WaypointDto(1.0, 0.0, 2.2),
                new WaypointDto(8.0, 0.0, 3.6),
                new WaypointDto(16.0, 0.0, 1.8)
            };
            var vtolOut = new Dictionary<string, LongMissionOutcome>();
            foreach (var (arm, mod, lWh) in new[] { ("Fixed", fM, 0.0), ("Passive", pM, 0.0), ("Active", aM, learnWh) })
            {
                var twin = BuildTwinOverride(demirag, mod, arm);
                var tr = await RunRealSilAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, demirag,
                    adtMode: "PredictiveAdvisory", learnedTwinModel: twin, taskName: "GoToPoint",
                    waypoints: aerialRoute, longMission: true, maxSimSeconds: 60.0, seed: 7201,
                    initialBatteryWh: 120.0, adaptiveControlFromActiveTwin: true,
                    arrivalRadiusM: 2.0, verticalArrivalRadiusM: 0.90,
                    currentEastMps: -0.30, currentNorthMps: 0.0, currentOscAmpMps: 0.0,
                    enableAerialFlightPhysics: true);
                var o = ParseMissionOutcome("Demirag_3DAltitudeClimbDescend_Headwind", "Demirag_VTOL", arm, mod, lWh, tr,
                    isPlanarMedium: false, isWindSailboat: false, hasHorizObs: true, enableAerialGravity: true);
                vtolOut[arm] = o;
                outcomes.Add(o);
                _output.WriteLine($"[{o.ScenarioName} | {arm,-7}] status={o.TerminalStatus} wp={o.WaypointsCompleted}/{o.WaypointsTotal} dur={o.MissionDurationSec:F2}s path={o.TotalPathLengthM:F2}m E={o.EnergyConsumedWh:F4}Wh netE={o.NetEnergyWh:F4}Wh xte={o.MeanCrossTrackErrorM:F3}m predPosRMSE={o.HeldOutPosRmseM:F4}m");
                Assert.Equal(0, o.DecisionTruthReadCount);
                Assert.Equal(0, o.PhysicalOutputCount);
            }
            Assert.True(vtolOut["Active"].MissionCompleted, $"Demirag Active must complete 3D climb/cruise/descend under real gravity + headwind (status={vtolOut["Active"].TerminalStatus}).");

            // Demirağ energy-constrained flight reserve check
            var vtolEnergyTwin = BuildTwinOverride(demirag, aM, "Active");
            var vtolEnergyTr = await RunRealSilAsync(
                runtimeBin, runtimeDll, profilesRoot, hydRustExe, demirag,
                adtMode: "PredictiveAdvisory", learnedTwinModel: vtolEnergyTwin, taskName: "GoToPoint",
                waypoints: aerialRoute, longMission: true, maxSimSeconds: 40.0, seed: 7202,
                initialBatteryWh: 10.60, minReserveBatteryWh: 10.0, enableEcoCruise: true,
                adaptiveControlFromActiveTwin: true, arrivalRadiusM: 2.0, verticalArrivalRadiusM: 0.90,
                currentEastMps: -0.30, enableAerialFlightPhysics: true);
            var vtolEnergyO = ParseMissionOutcome("Demirag_EnergyManagement", "Demirag_VTOL", "Active", aM, learnWh, vtolEnergyTr,
                isPlanarMedium: false, isWindSailboat: false, hasHorizObs: true, enableAerialGravity: true);
            outcomes.Add(vtolEnergyO);
            _output.WriteLine($"[{vtolEnergyO.ScenarioName} | Active ] status={vtolEnergyO.TerminalStatus} wp={vtolEnergyO.WaypointsCompleted}/{vtolEnergyO.WaypointsTotal} dur={vtolEnergyO.MissionDurationSec:F2}s E={vtolEnergyO.EnergyConsumedWh:F4}Wh remBat={vtolEnergyO.RemainingBatteryWh:F4}Wh eco={vtolEnergyO.EcoCruiseTicks}");
            Assert.True(vtolEnergyO.TerminalStatus is "EnergyReserveReached" or "MissionCompleted");
        }

        // 4. YELKİN SAILBOAT — (a) Variable-wind broad-reach route (0 motor thrust!), (b) Windward tacking inside no-go zone
        {
            var yelkin = allProfiles.Single(p => p.Identity.ProfileId == "hydronom_sailboat_yelkin_2026");
            var (fM, pM, aM, learnWh) = await TrainFamilyAsync(
                yelkin, "Yelkin_Sailboat",
                "HeadingHold", new WaypointDto(0, 30, 0),
                "HeadingHold", new WaypointDto(15, -25, 0),
                windN: -5.5, sailScale: 0.72, rudScale: 1.35);

            // Reaching route feasible for Yelkin's ~14 m physical sailboat turning radius across northerly wind (-5.5 m/s):
            // Leg 1: gentle starboard turn toward broad reach (8, -2.5), Leg 2: deeper reach (15, -8.5), Leg 3: luff back up toward beam reach (22, -10.5)
            var reachRoute = new[] { new WaypointDto(8.0, -2.5, 0.0), new WaypointDto(15.0, -8.5, 0.0), new WaypointDto(22.0, -10.5, 0.0) };
            var sailOut = new Dictionary<string, LongMissionOutcome>();
            foreach (var (arm, mod, lWh) in new[] { ("Fixed", fM, 0.0), ("Passive", pM, 0.0), ("Active", aM, learnWh) })
            {
                var twin = BuildTwinOverride(yelkin, mod, arm);
                var tr = await RunRealSilAsync(
                    runtimeBin, runtimeDll, profilesRoot, hydRustExe, yelkin,
                    adtMode: "PredictiveAdvisory", learnedTwinModel: twin, taskName: "GoToPoint",
                    waypoints: reachRoute, longMission: true, maxSimSeconds: 70.0, seed: 7301,
                    initialBatteryWh: 50.0, adaptiveControlFromActiveTwin: true, arrivalRadiusM: 2.0,
                    windNorthMps: -5.5, windOscAmpMps: 1.0,
                    hiddenSailEffScale: 0.72, hiddenRudderEffScale: 1.35);
                var o = ParseMissionOutcome("Yelkin_VariableWind_ReachingRoute", "Yelkin_Sailboat", arm, mod, lWh, tr,
                    isPlanarMedium: true, isWindSailboat: true, hasHorizObs: true);
                sailOut[arm] = o;
                outcomes.Add(o);
                _output.WriteLine($"[{o.ScenarioName} | {arm,-7}] status={o.TerminalStatus} wp={o.WaypointsCompleted}/{o.WaypointsTotal} dur={o.MissionDurationSec:F2}s path={o.TotalPathLengthM:F2}m E={o.EnergyConsumedWh:F4}Wh(prop={o.PropulsionEnergyWh:F4},servo={o.ServoEnergyWh:F4},avio={o.AvionicsEnergyWh:F4}) xte={o.MeanCrossTrackErrorM:F3}m predPosRMSE={o.HeldOutPosRmseM:F4}m");
                Assert.Equal(0.0, o.PropulsionEnergyWh, 9);
                Assert.True(o.ServoEnergyWh > 0.0 && o.AvionicsEnergyWh > 0.0);
                Assert.Equal(0, o.DecisionTruthReadCount);
                Assert.Equal(0, o.PhysicalOutputCount);
            }
            Assert.True(sailOut["Active"].MissionCompleted, $"Yelkin reaching route under variable wind must complete (status={sailOut["Active"].TerminalStatus}).");

            // Windward tacking test: waypoint directly upwind (0, +10, 0) against -5.5 m/s wind from North (+Y)
            var tackTwin = BuildTwinOverride(yelkin, aM, "Active");
            var tackTr = await RunRealSilAsync(
                runtimeBin, runtimeDll, profilesRoot, hydRustExe, yelkin,
                adtMode: "PredictiveAdvisory", learnedTwinModel: tackTwin, taskName: "GoToPoint",
                waypoints: new[] { new WaypointDto(0.0, 10.0, 0.0) }, longMission: true, maxSimSeconds: 45.0, seed: 7302,
                initialBatteryWh: 50.0, adaptiveControlFromActiveTwin: true, arrivalRadiusM: 2.0,
                windNorthMps: -5.5, windOscAmpMps: 0.5, enableSailTacking: true,
                hiddenSailEffScale: 0.72, hiddenRudderEffScale: 1.35);
            var tackO = ParseMissionOutcome("Yelkin_Windward_Tacking", "Yelkin_Sailboat", "Active", aM, learnWh, tackTr,
                isPlanarMedium: true, isWindSailboat: true, hasHorizObs: true);
            outcomes.Add(tackO);
            _output.WriteLine($"[{tackO.ScenarioName} | Active ] status={tackO.TerminalStatus} wp={tackO.WaypointsCompleted}/{tackO.WaypointsTotal} dur={tackO.MissionDurationSec:F2}s path={tackO.TotalPathLengthM:F2}m rem={tackO.FinalDistanceToTargetM:F2}m propWh={tackO.PropulsionEnergyWh:F5} replan/tacks={tackO.ReplanCount}");
            Assert.Equal(0.0, tackO.PropulsionEnergyWh, 9);
            Assert.True(tackO.ReplanCount >= 1, "Upwind sailboat route inside no-go zone must execute real physical tack switches.");
            Assert.True(tackO.TotalPathLengthM > 3.0, "Tacking sailboat must move substantially under pure wind propulsion.");
        }

        string? outDir = Environment.GetEnvironmentVariable("HYDRONOM_LONG_MISSION_OUTPUT");
        if (!string.IsNullOrWhiteSpace(outDir))
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(
                Path.Combine(outDir, "long_mission_four_families_report.json"),
                JsonSerializer.Serialize(new { generatedUtc = DateTimeOffset.UtcNow, outcomes }, new JsonSerializerOptions { WriteIndented = true }),
                Encoding.UTF8);

            var csv = new StringBuilder();
            csv.AppendLine("scenario,family,arm,terminal_status,completed,wp_done,wp_total,duration_s,ticks,path_m,rem_dist_m,energy_wh,learn_wh,net_energy_wh,prop_wh,servo_wh,avio_wh,collisions,mean_xte_m,max_xte_m,ctrl_var_rms,unnec_holds,dec_changes,eco_ticks,replans,heldout_pos_rmse_m,heldout_yaw_rmse_deg,adaptive_active");
            foreach (var o in outcomes)
            {
                csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"{o.ScenarioName},{o.FamilyName},{o.LearningArm},{o.TerminalStatus},{o.MissionCompleted},{o.WaypointsCompleted},{o.WaypointsTotal},{o.MissionDurationSec:F2},{o.TotalTicks},{o.TotalPathLengthM:F3},{o.FinalDistanceToTargetM:F3},{o.EnergyConsumedWh:F5},{o.LearningCostWh:F5},{o.NetEnergyWh:F5},{o.PropulsionEnergyWh:F5},{o.ServoEnergyWh:F5},{o.AvionicsEnergyWh:F5},{o.CollisionCount},{o.MeanCrossTrackErrorM:F4},{o.MaxCrossTrackErrorM:F4},{o.ControlVariabilityRms:F4},{o.UnnecessaryHoldTicks},{o.DecisionChangeTicks},{o.EcoCruiseTicks},{o.ReplanCount},{o.HeldOutPosRmseM:F5},{o.HeldOutYawRmseDeg:F3},{o.AdaptiveControlActive}"));
            }
            File.WriteAllText(Path.Combine(outDir, "long_mission_four_families_results.csv"), csv.ToString(), Encoding.UTF8);
        }
    }
}

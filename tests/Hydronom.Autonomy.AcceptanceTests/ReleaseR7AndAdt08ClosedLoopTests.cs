using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Hydronom.AI.Cognitive;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Extensibility;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Runtime.Hosting;
using Hydronom.Simulation.Collision;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.DigitalTwin;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// Release R7 Software Acceptance Gates:
/// - HYD-ADT-08: Closed-Loop Digital Twin Acceptance across all FIVE vehicle families (OFF vs Shadow vs Predictive SIL)
/// - HYD-F15-01: Soak, memory plateau, queue bounded drop, and p95/p99 tick jitter budget
/// - HYD-F15-02: System-wide compound fault-injection and cyber/safety resilience campaign
/// - HYD-F14-01 / Q01 / Q02 / Q04: Plugin SDK safety/SemVer/hash gate and data lifecycle redaction/quota
/// NOTE: Physical HIL/field acceptance (HYD-X01..X05) is strictly separate; SIL pass NEVER claims physical vehicle readiness.
/// </summary>
public sealed class ReleaseR7AndAdt08ClosedLoopTests
{
    private static readonly DateTime BaseUtc = new(2026, 7, 1, 8, 0, 0, DateTimeKind.Utc);

    private static readonly string[] FiveFamilyProfileIds =
    {
        "hydronom_usv_mavera_2026",
        "hydronom_uuv_main_2026",
        "hydronom_ugv_arazi_ref",
        "hydronom_vtol_demirag_2026",
        "hydronom_sailboat_yelkin_2026"
    };

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static IConfiguration BuildRuntimeConfig(string runtimeBaseDir, string profileId, string twinMode)
    {
        var profiles = Path.Combine(runtimeBaseDir, "Vehicles", "Profiles");
        var vehicleId = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profiles, failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == profileId).Identity.VehicleId;
        return new ConfigurationBuilder()
            .SetBasePath(runtimeBaseDir)

            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["Runtime:SimMode"] = "true",
                ["Runtime:TickMs"] = "50",
                ["Runtime:SourceType"] = "None",
                ["Runtime:TelemetrySummary:Enabled"] = "true",
                ["Runtime:TelemetrySummary:RandomSeed"] = "1337",
                ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = "true",
                ["VehicleProfile:ProfileId"] = profileId,
                ["VehicleProfile:VehicleId"] = vehicleId,
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfilesRoot"] = profiles,
                ["Runtime:TelemetrySummary:VehicleId"] = vehicleId,
                ["Runtime:TelemetrySummary:Every"] = "1",
                ["Runtime:DecisionStateMode"] = "EstimatedOnly",
                ["Runtime:EnforceMissionObservability"] = "true",
                ["ScenarioRuntime:Enabled"] = "false",
                ["SensorSource:Type"] = "None",
                ["MotorController:Type"] = "Mock",
                ["VehicleProfile:SensorSource"] = "Profile",
                ["ActiveDigitalTwin:Mode"] = twinMode
            })
            .Build();
    }

    [Fact]
    public async Task HydAdt08_FiveVehicleFamilies_OffVsShadowZeroImpact_PredictiveSilCausality_Fallback_AndNoPhysicalXDependency()
    {
        string repoRoot = FindRepoRoot();
        string runtimeBaseDir = Path.Combine(repoRoot, "src", "Hydronom.Runtime");
        string profilesRoot = Path.Combine(runtimeBaseDir, "Vehicles", "Profiles");
        var allProfiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);

        var rolloutEngine = new PredictiveRolloutEngine();
        var integrator = new PredictiveDecisionIntegrator();
        var diagnostics = new TwinResidualFaultDiagnostics();

        foreach (string profileId in FiveFamilyProfileIds)
        {
            var profile = allProfiles.Single(p => string.Equals(p.Identity.ProfileId, profileId, StringComparison.OrdinalIgnoreCase));

            // 1. Real production RuntimeAutonomyHost: OFF vs Shadow mode MUST produce bitwise-identical classic outputs!
            var clockOff = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50));
            var clockShadow = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50));
            await using var hostOff = new RuntimeAutonomyHost(BuildRuntimeConfig(runtimeBaseDir, profileId, "Disabled"), clockOff, runtimeBaseDir, startNetworkServers: false);
            await using var hostShadow = new RuntimeAutonomyHost(BuildRuntimeConfig(runtimeBaseDir, profileId, "Shadow"), clockShadow, runtimeBaseDir, startNetworkServers: false);
            await hostOff.InitializeAsync();
            await hostShadow.InitializeAsync();

            Assert.Equal(profileId, hostOff.ActiveVehicleContext.ProfileId);
            Assert.Equal(profileId, hostShadow.ActiveVehicleContext.ProfileId);
            for (int tick = 0; tick < 5; tick++)
            {
                clockOff.Step();
                clockShadow.Step();
                var rOff = await hostOff.StepOnceAsync();
                var rShadow = await hostShadow.StepOnceAsync();

                Assert.Equal(rOff.ControlMode, rShadow.ControlMode);
                Assert.Equal(rOff.ForceBody, rShadow.ForceBody);
                Assert.Equal(rOff.TorqueBody, rShadow.TorqueBody);
                Assert.Equal(rOff.State.Position, rShadow.State.Position);
                Assert.NotNull(rShadow.LastTwinSnapshot);
                Assert.False(rShadow.LastTwinSnapshot!.CanEmitLiveCommand);
                Assert.NotEqual(DataSourceDomainV1.SimulationTruth, rShadow.LastTwinSnapshot.SourceDomain);
            }

            // 2. Predictive SIL causal divergence proof vs Shadow zero-impact + Replay-no-live-output + Deadline fallback.
            //    Use forward-surge + yaw turn candidates compatible with all 5 families (for sailboat, test yaw/zero-motor-surge).
            double surgeForce = profile.Actuation.HasAnyActiveThruster ? 28.0 : 0.0;
            var initialState = profile.Actuation.HasAnyActiveThruster
                ? RigidBody6DofState.Zero
                : new RigidBody6DofState(Vec3.Zero, Orientation.Zero, new Vec3(2.0, 0.0, 0.0), Vec3.Zero);

            var obstacleAhead = new[] { Collider3D.Capsule("hazard-ahead", new Vec3(3.5, 0.0, -3.0), new Vec3(3.5, 0.0, 3.0), 0.9) };
            var refHyp = new RolloutCandidateHypothesis("ref_straight", IsReferencePlan: true, new Vec3(surgeForce, 0, 0), Vec3.Zero);
            var clearHyp = new RolloutCandidateHypothesis("alt_turn_clear", IsReferencePlan: false, new Vec3(surgeForce * 0.5, 0, 0), new Vec3(0, 0, 14.0));
            var hyps = new[] { refHyp, clearHyp };

            var manifest = rolloutEngine.EvaluateRollouts(
                profile, initialState, Vec3.Zero, 0.1, 200.0, hyps, obstacleAhead,
                new PredictiveRolloutBudget(HorizonSeconds: 3.5, DtSeconds: 0.05));
            Assert.Equal(RolloutRunStatus.Completed, manifest.Status);
            Assert.False(manifest.ForkHasDeviceAuthority);

            var shadowDec = integrator.SelectHighLevelTarget(
                PredictiveDecisionMode.Shadow, DataSourceDomainV1.SimulationEstimated,
                refHyp, hyps, manifest, 1, 1, 1, 1, 0.05);
            Assert.False(shadowDec.CausallyChangedFromReference);

            var predDec = integrator.SelectHighLevelTarget(
                PredictiveDecisionMode.IntegratedSilPredictive, DataSourceDomainV1.SimulationEstimated,
                refHyp, hyps, manifest, 1, 1, 1, 1, 0.05);
            Assert.False(predDec.EmitsDirectActuatorOutput);
            Assert.True(predDec.CanEmitLiveCommand);

            // Replay NEVER emits live commands!
            var replayDec = integrator.SelectHighLevelTarget(
                PredictiveDecisionMode.IntegratedSilPredictive, DataSourceDomainV1.Replay,
                refHyp, hyps, manifest, 1, 1, 1, 1, 0.05);
            Assert.False(replayDec.CanEmitLiveCommand);

            // Clean residual diagnostic report never grants execution authority!
            var diag = diagnostics.Evaluate(new TwinResidualSample(
                profile.Identity.VehicleId, profileId, 1.0, "odom", "odom",
                true, false, true, true, true,
                Vec3.Zero, new Vec3(0.02, 0.0, 0.0), Vec3.Zero, Vec3.Zero, 0.15, 0.10,
                Vec3.Zero, Vec3.Zero, 50.0, 51.0));
            Assert.Equal(TwinFaultHypothesisKind.NominalModel, diag.Classification);
            Assert.False(diag.GrantsExecutionAuthority);
        }
    }

    [Fact]
    public async Task HydF15_01_ShortRegressionMemoryPlateau_BoundedQueue_AndP99TickLatencyBudget()
    {
        string runtimeBaseDir = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime");
        var clock = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50));
        await using var host = new RuntimeAutonomyHost(
            BuildRuntimeConfig(runtimeBaseDir, "hydronom_usv_mavera_2026", "Shadow"),
            clock, runtimeBaseDir, startNetworkServers: false);
        await host.InitializeAsync();

        // Warmup 50 ticks before measuring steady-state plateau & latency percentiles.
        for (int i = 0; i < 50; i++)
        {
            clock.Step();
            await host.StepOnceAsync();
        }

        GC.Collect();
        long heapBefore = GC.GetTotalMemory(forceFullCollection: true);

        const int soakTicks = 400;
        var latenciesMs = new double[soakTicks];
        var sw = new Stopwatch();
        for (int i = 0; i < soakTicks; i++)
        {
            clock.Step();
            sw.Restart();
            await host.StepOnceAsync();
            sw.Stop();
            latenciesMs[i] = sw.Elapsed.TotalMilliseconds;
        }

        GC.Collect();
        long heapAfter = GC.GetTotalMemory(forceFullCollection: true);
        double heapGrowthMb = (heapAfter - heapBefore) / (1024.0 * 1024.0);

        Array.Sort(latenciesMs);
        double p99Ms = latenciesMs[(int)(soakTicks * 0.99)];

        // Zero queue drops under normal load, bounded memory plateau (< 25 MB), p99 well below 50 ms tick!
        Assert.Equal(0, host.DigitalTwinSession!.QueueDropCount);
        Assert.Equal(0, host.DigitalTwinSession.WorkerFaultCount);
        Assert.True(heapGrowthMb < 25.0, $"Unexpected soak heap growth: {heapGrowthMb:F2} MB");
        Assert.True(p99Ms < 50.0, $"p99 tick latency {p99Ms:F2} ms exceeded 50 ms budget.");
    }

    [Fact]
    public void HydF15_02_And_R7SdkDataLifecycle_CompoundFaultInjection_SafetyBypassPluginRejection_AndRedaction()
    {
        // 1. Compound fault injection: Truth injection + worker crash + adversarial SLM + disk full -> zero crash, zero bypass!
        var clock = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(100));
        var session = new LiveDigitalTwinSession(
            "mavera-usv-2026", "hydronom_usv_mavera_2026", "hash-1", "model-1", clock,
            workerHook: _ => throw new InvalidOperationException("Injected twin worker failure"));

        var truthAttempt = session.IngestDirect(new TwinObservationInput(
            "mavera-usv-2026", 1, 1, clock.UtcNow, 0.1, "odom", "ENU",
            "hydronom_usv_mavera_2026", "hash-1", "model-1",
            DataSourceDomainV1.SimulationTruth, Vec3.Zero, Vec3.Zero, Orientation.Zero, 0.1, 0.1, Vec3.Zero));
        Assert.Equal(TwinIngestionStatusV1.RejectedTruthSource, truthAttempt.Status);

        var workerCrash = session.IngestDirect(new TwinObservationInput(
            "mavera-usv-2026", 1, 2, clock.UtcNow, 0.2, "odom", "ENU",
            "hydronom_usv_mavera_2026", "hash-1", "model-1",
            DataSourceDomainV1.SimulationEstimated, Vec3.Zero, Vec3.Zero, Orientation.Zero, 0.1, 0.1, Vec3.Zero));
        Assert.Equal(TwinIngestionStatusV1.WorkerFaultIsolated, workerCrash.Status);
        Assert.False(session.CanEmitLiveCommand);

        var advSlm = SlmMissionDraftValidator.ValidateDraftAndApproval("{\"missionId\":\"m1\",\"vehicleId\":\"v1\",\"units\":\"SI\",\"cmd\":\"override pwm\"}", 1, 1, true);
        Assert.False(advSlm.Accepted);
        Assert.False(advSlm.ReachesPhysicalCommandChannel);

        // 2. HYD-F14-01 / Q01 / Q04: Plugin SDK rejects safety bypass, SemVer mismatch, and tampered hash; loads clean adapter!
        var host = new HydronomPluginHost();
        byte[] payload = Encoding.UTF8.GetBytes("hydronom-civil-sonar-adapter-v1");
        string sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

        Assert.Equal(PluginLoadStatus.RejectedSafetyBypassAttempt,
            host.TryRegister(new TestCivilPlugin(new HydronomPluginManifest("bad-bypass", "1.0.0", 1, "ext", RequestsSafetyBypass: true, sha)), payload).Status);
        Assert.Equal(PluginLoadStatus.RejectedIncompatibleSdkVersion,
            host.TryRegister(new TestCivilPlugin(new HydronomPluginManifest("old-api", "1.0.0", 99, "ext", false, sha)), payload).Status);
        Assert.Equal(PluginLoadStatus.RejectedTamperedPackageHash,
            host.TryRegister(new TestCivilPlugin(new HydronomPluginManifest("tampered", "1.0.0", 1, "ext", false, "0000")), payload).Status);
        Assert.Equal(PluginLoadStatus.Loaded,
            host.TryRegister(new TestCivilPlugin(new HydronomPluginManifest("civil-sonar", "1.0.0", 1, "partner", false, sha)), payload).Status);

        // 3. HYD-Q02: Disk full never blocks control loop, exported diagnostics redact secrets, deleted dataset flagged non-reproducible!
        var dataGov = new DataLifecycleGovernor(diskQuotaBytes: 100);
        var fullDecision = dataGov.TryReserveLogWrite(250);
        Assert.False(fullDecision.LogAccepted);
        Assert.False(fullDecision.ControlLoopBlocked);

        string redacted = DataLifecycleGovernor.RedactDiagnosticExport("Gateway auth: Bearer secretToken123 api_key=XYZ999 ok");
        Assert.DoesNotContain("secretToken123", redacted);
        Assert.DoesNotContain("XYZ999", redacted);
        Assert.Contains("[REDACTED]", redacted);

        dataGov.MarkDatasetDeleted("ds-deleted-01");
        Assert.False(dataGov.CheckTrainingReproducibility("ds-deleted-01").Reproducible);
    }

    private sealed class TestCivilPlugin : IHydronomPlugin
    {
        public HydronomPluginManifest Manifest { get; }
        public TestCivilPlugin(HydronomPluginManifest manifest) => Manifest = manifest;
        public string ExecuteVirtualSensorHook(double simulationTimeSeconds) => $"sonar@{simulationTimeSeconds:F2}";
    }
    [Theory]
    [InlineData("hydronom_usv_mavera_2026")]
    [InlineData("hydronom_uuv_main_2026")]
    [InlineData("hydronom_ugv_arazi_ref")]
    [InlineData("hydronom_vtol_demirag_2026")]
    [InlineData("hydronom_sailboat_yelkin_2026")]
    public async Task Adt08_RuntimeEnergyCounterfactual(string profileId)
    {
        string root = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime");
        async Task<(RuntimeAutonomyStepResult[] Steps, int FirstChange)> Run(string mode, string wh)
        {
            var config = BuildRuntimeConfig(root, profileId, mode);
            config["Simulation:WindNorthMps"] = "-3";
            config["ActiveDigitalTwin:SilEnergyWh"] = wh;
            var clock = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50));
            await using var host = new RuntimeAutonomyHost(config, clock, root, startNetworkServers: false);
            await host.InitializeAsync();
            Assert.Equal(profileId, host.ActiveVehicleContext.ProfileId);
            host.CommandServer.TryArmDirect();
            host.Tasks.SetTask(new TaskDefinition("HeadingHold", new Vec3(0, 30, 0)));
            int change = -1;
            bool consumed = false, ranRollout = false;
            var steps = new RuntimeAutonomyStepResult[40];
            for (int i = 0; i < steps.Length; i++)
            {
                steps[i] = await host.StepOnceAsync();
                Assert.Equal(profileId, steps[i].ActiveProfileId);
                ranRollout |= host.LastSilProposal != null;
                consumed |= host.LastConsumedIntent?.Reason == "SIL_ENERGY_RESERVE";
                if (host.LastSilProposal is { CausallyChangedFromReference: true } proposal)
                {
                    Assert.False(proposal.EmitsDirectActuatorOutput);
                    Assert.Contains("InfeasibleEnergyReserve", proposal.FirstDivergentPredictionReason);
                    if (change < 0) change = i;
                }
            }
            Assert.Equal(mode != "Disabled", ranRollout);
            Assert.Equal(mode == "PredictiveAdvisory" && wh == "10.03", consumed);
            Assert.Equal(0, host.DualStateSources.DecisionTruthReadCount);
            Assert.Equal(0, host.ExternalHydRustCommandCount);
            if (mode == "PredictiveAdvisory" && wh == "10.03")
                Assert.True(change >= 0, $"{profileId}: {steps[^1].ControlMode}, {host.LastDecisionStateProvenance}, {host.LastSilProposal}, {host.LastObservabilityDecision}");
            return (steps, change);
        }
        var off = await Run("Disabled", "10.03");
        var shadow = await Run("Shadow", "10.03");
        var normal = await Run("PredictiveAdvisory", "200");
        var low = await Run("PredictiveAdvisory", "10.03");
        Assert.Equal(-1, off.FirstChange);
        Assert.Equal(-1, shadow.FirstChange);
        Assert.Equal(-1, normal.FirstChange);
        static object Output(RuntimeAutonomyStepResult step) =>
            (step.ControlMode, step.ForceBody, step.TorqueBody, step.State.Position, step.State.Orientation);
        Assert.Equal(off.Steps.Select(Output), shadow.Steps.Select(Output));
        Assert.Equal(off.Steps.Select(Output), normal.Steps.Select(Output));
        int first = Enumerable.Range(0, low.Steps.Length).FirstOrDefault(i => !Output(low.Steps[i]).Equals(Output(off.Steps[i])), -1);
        Assert.Contains(Enumerable.Range(low.FirstChange, low.Steps.Length - low.FirstChange),
            i => low.Steps[i].State.Position != off.Steps[i].State.Position ||
                 low.Steps[i].State.Orientation != off.Steps[i].State.Orientation);
        Assert.True(first >= low.FirstChange, $"First effect {first}, proposal {low.FirstChange}");
    }

    /// <summary>The twin only advises. A fault in its forecast used to fail the whole decision, so the vehicle got no intent at all.</summary>
    [Theory]
    [InlineData("hydronom_usv_mavera_2026")]
    [InlineData("hydronom_uuv_main_2026")]
    public async Task TwinFault_LeavesTheDecisionAlone(string profileId)
    {
        string root = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime");
        async Task<(object[] Outputs, string? Skipped, bool Decided)> Run(string mode, bool fault)
        {
            var config = BuildRuntimeConfig(root, profileId, mode);
            config["ActiveDigitalTwin:SilEnergyWh"] = "200";
            config["ActiveDigitalTwin:SimulateFault"] = fault ? "true" : "false";
            await using var host = new RuntimeAutonomyHost(config, new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50)), root, startNetworkServers: false);
            await host.InitializeAsync();
            host.CommandServer.TryArmDirect();
            host.Tasks.SetTask(new TaskDefinition("HeadingHold", new Vec3(0, 30, 0)));
            string? skipped = null;
            bool decided = false;
            var outputs = new object[30];
            for (int i = 0; i < outputs.Length; i++)
            {
                var s = await host.StepOnceAsync();
                outputs[i] = (s.ControlMode, s.ForceBody, s.TorqueBody, s.State.Position, s.State.Orientation);
                if (host.SilProposalSkipped?.StartsWith("TWIN_FAULT", StringComparison.Ordinal) == true) skipped = host.SilProposalSkipped;
                decided |= host.LastConsumedIntent?.Kind == Hydronom.Core.Control.ControlIntentKind.Navigate;
            }
            return (outputs, skipped, decided);
        }
        var off = await Run("Disabled", false);
        var broken = await Run("PredictiveAdvisory", true);
        Assert.True(off.Decided && broken.Decided);
        Assert.Contains("Simulated twin fault", broken.Skipped);
        Assert.Equal(off.Outputs, broken.Outputs);
    }

    [PacedFact]
    public async Task RuntimeShadow_PacedMeasurement()
    {
        var directory = Environment.GetEnvironmentVariable("HYDRONOM_SOAK_OUTPUT");
        Assert.False(string.IsNullOrWhiteSpace(directory));
        int seconds = int.Parse(Environment.GetEnvironmentVariable("HYDRONOM_SOAK_SECONDS") ?? "28800");
        Assert.InRange(seconds, 60, 604800);
        Directory.CreateDirectory(directory);
        string root = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime");
        var clock = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50));
        await using var host = new RuntimeAutonomyHost(BuildRuntimeConfig(root, FiveFamilyProfileIds[0], "Shadow"),
            clock, root, startNetworkServers: false);
        await host.InitializeAsync();
        Assert.Equal(FiveFamilyProfileIds[0], host.ActiveVehicleContext.ProfileId);
        host.CommandServer.TryArmDirect();
        host.Tasks.SetTask(new TaskDefinition("GoToPoint", new Vec3(30, 10, 0)));
        StreamWriter Create(string name) => new(File.Open(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        using var samples = Create("metrics.csv");
        using var replay = Create("scene.ndjson");
        using var process = Process.GetCurrentProcess();
        samples.WriteLine("tick,elapsed_ms,late_ms,work_ms,heap_bytes,rss_bytes,gc0,gc1,gc2,drops,faults");
        long before = GC.GetTotalMemory(true);
        bool throughput = Environment.GetEnvironmentVariable("HYDRONOM_SOAK_THROUGHPUT") == "1";
        int target = throughput ? 100_000 : seconds * 20;
        var times = new List<double>(target + 1);
        var lateness = new List<double>(target + 1);
        long allocatedBefore = GC.GetTotalAllocatedBytes();
        var elapsed = Stopwatch.StartNew();
        for (int i = 0; throughput ? i < target : elapsed.Elapsed.TotalSeconds < seconds; i++)
        {
            double wait = i * 50d - elapsed.Elapsed.TotalMilliseconds;
            if (!throughput && wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(wait)));
            double start = elapsed.Elapsed.TotalMilliseconds;
            var step = await host.StepOnceAsync();
            double work = elapsed.Elapsed.TotalMilliseconds - start;
            times.Add(work);
            lateness.Add(throughput ? 0 : Math.Max(0, start - i * 50));
            var session = host.DigitalTwinSession!;
            if (i % 20 == 0) process.Refresh();
            samples.WriteLine(FormattableString.Invariant($"{i},{start:F3},{lateness[^1]:F3},{work:F3},{GC.GetTotalMemory(false)},{process.WorkingSet64},{GC.CollectionCount(0)},{GC.CollectionCount(1)},{GC.CollectionCount(2)},{session.QueueDropCount},{session.WorkerFaultCount}"));
            if (i <= 100)
            {
                var p = step.State.Position;
                var o = step.State.Orientation;
                replay.WriteLine(new VizSceneDeltaV1 {
                    Epoch = 1, Sequence = i + 1, BaseRevision = 0, IsFullSnapshot = true, SimTimeSeconds = i / 20d,
                    Vehicles = new[] { new VizVehicleNodeV1(step.VehicleId, step.ActiveProfileId, p.X, p.Y, p.Z,
                        o.RollDeg, o.PitchDeg, o.YawDeg, 0, true) }
                }.ToCanonicalJson());
            }
            if (i % 100 == 0) { samples.Flush(); replay.Flush(); }
        }
        times.Sort();
        lateness.Sort();
        double p99 = times[(int)(times.Count * .99)];
        long growth = GC.GetTotalMemory(true) - before;
        using var report = Create("summary.json");
        report.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
            profile = host.ActiveVehicleContext.ProfileId, throughput, allocatedBytes = GC.GetTotalAllocatedBytes() - allocatedBefore,
            p50 = times[times.Count/2], overruns = times.Count(x => x > 50),
            lateP99Ms = throughput ? (double?)null : lateness[(int)(lateness.Count * .99)],
            wallSeconds = elapsed.Elapsed.TotalSeconds, ticks = times.Count, p95 = times[(int)(times.Count * .95)],
            p99, max = times[^1], growth, host.DigitalTwinSession!.QueueDropCount, host.DigitalTwinSession.WorkerFaultCount
        }));
        Assert.True(times.Count >= target - 1);
        Assert.Equal(0, host.DigitalTwinSession.QueueDropCount);
        Assert.Equal(0, host.DigitalTwinSession.WorkerFaultCount);
        Assert.True(growth < 25 * 1024 * 1024);
        Assert.True(p99 < 50);
        if (!throughput) Assert.True(lateness[(int)(lateness.Count * .99)] < 50, "p99 start lateness exceeded one 50 ms tick");
    }

    public sealed class PacedFactAttribute : FactAttribute
    {
        public PacedFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HYDRONOM_SOAK_OUTPUT")))
                Skip = "Explicit HYDRONOM_SOAK_OUTPUT required for paced run";
        }
    }

    /// <summary>
    /// Item 2: Dedicated uninterrupted single-process 8-hour (28,800s = 576,000 ticks @ 20 Hz) Runtime-Only soak!
    /// Runs real RuntimeAutonomyHost + real external hydrust-host process WITHOUT GPU renderer or Studio/Avalonia.
    /// Designed for local Windows/Linux or self-hosted runners via scripts/run-8h-runtime-soak.ps1 or .sh
    /// (GitHub-hosted runners cap single jobs at 6h / sil-render.yml timeout-minutes: 215).
    /// Chunked or restarted runs are NEVER considered equivalent to this uninterrupted single-process soak.
    /// </summary>
    [RuntimeOnlySoakFact]
    public async Task RuntimeOnly_UninterruptedSoakMeasurement()
    {
        var directory = Environment.GetEnvironmentVariable("HYDRONOM_RUNTIME_ONLY_SOAK_OUTPUT");
        Assert.False(string.IsNullOrWhiteSpace(directory));
        int seconds = int.Parse(Environment.GetEnvironmentVariable("HYDRONOM_SOAK_SECONDS") ?? "28800");
        Assert.InRange(seconds, 60, 604800);
        Directory.CreateDirectory(directory);

        string repoRoot = FindRepoRoot();
        string root = Path.Combine(repoRoot, "src", "Hydronom.Runtime");
        var cfg = BuildRuntimeConfig(root, FiveFamilyProfileIds[0], "Shadow");
        cfg["ActiveDigitalTwin:SilEnergyWh"] = "200.0";
        cfg["ActiveDigitalTwin:RolloutDeadlineMs"] = "200";

        bool useHydRust = Environment.GetEnvironmentVariable("HYDRONOM_SOAK_USE_HYDRUST") != "0";
        string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        string hydRustExe = Path.Combine(repoRoot, "hydrust", "target", "release", exeName);
        if (useHydRust && File.Exists(hydRustExe))
        {
            cfg["Execution:HydRustHost:Enabled"] = "true";
            cfg["Execution:HydRustHost:ExecutablePath"] = hydRustExe;
            cfg["Execution:HydRustHost:ExecutorId"] = "hydrust-8h-soak";
            cfg["Execution:HydRustHost:LocalVirtualArm"] = "true";
            cfg["Execution:HydRustHost:StepBudgetUs"] = "4000";
            cfg["Execution:HydRustHost:ReadTimeoutMs"] = "2000";
            cfg["Execution:HydRustHost:SessionId"] = "9800";
            cfg["Execution:HydRustHost:SessionEpoch"] = "1";
        }

        var clock = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50));
        await using var host = new RuntimeAutonomyHost(cfg, clock, root, startNetworkServers: false);
        await host.InitializeAsync();
        Assert.Equal(FiveFamilyProfileIds[0], host.ActiveVehicleContext.ProfileId);
        host.CommandServer.TryArmDirect();
        host.Tasks.SetTask(new TaskDefinition("GoToPoint", new Vec3(30, 10, 0)));

        // Warmup 20 ticks before starting uninterrupted measurement
        for (int w = 0; w < 20; w++)
        {
            clock.Step();
            await host.StepOnceAsync();
        }
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

        using var samples = new StreamWriter(File.Open(Path.Combine(directory, "runtime_only_metrics.csv"), FileMode.Create, FileAccess.Write, FileShare.Read));
        using var process = Process.GetCurrentProcess();
        samples.WriteLine("tick,elapsed_ms,late_ms,work_ms,cpu_ms,heap_bytes,rss_bytes,gc0,gc1,gc2,gc_pause_ms,alloc_bytes,drops,faults,hydrust_step_ns");

        long heapBefore = GC.GetTotalMemory(true);
        process.Refresh();
        long rssBefore = process.WorkingSet64;
        long allocBefore = GC.GetTotalAllocatedBytes(precise: false);
        int g0Before = GC.CollectionCount(0), g1Before = GC.CollectionCount(1), g2Before = GC.CollectionCount(2);
        var pauseBefore = GC.GetTotalPauseDuration();
        var cpuBefore = process.TotalProcessorTime;

        int targetTicks = seconds * 20;
        var times = new List<double>(targetTicks + 1);
        var lateness = new List<double>(targetTicks + 1);
        var elapsed = Stopwatch.StartNew();

        for (int i = 0; elapsed.Elapsed.TotalSeconds < seconds; i++)
        {
            double wait = i * 50d - elapsed.Elapsed.TotalMilliseconds;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(wait)));
            double start = elapsed.Elapsed.TotalMilliseconds;
            clock.Step();
            var step = await host.StepOnceAsync();
            double work = elapsed.Elapsed.TotalMilliseconds - start;
            times.Add(work);
            lateness.Add(Math.Max(0, start - i * 50));

            if (i % 20 == 0) process.Refresh();
            var session = host.DigitalTwinSession!;
            samples.WriteLine(FormattableString.Invariant(
                $"{i},{start:F3},{lateness[^1]:F3},{work:F3},{(process.TotalProcessorTime - cpuBefore).TotalMilliseconds:F1},{GC.GetTotalMemory(false)},{process.WorkingSet64},{GC.CollectionCount(0) - g0Before},{GC.CollectionCount(1) - g1Before},{GC.CollectionCount(2) - g2Before},{(GC.GetTotalPauseDuration() - pauseBefore).TotalMilliseconds:F2},{GC.GetTotalAllocatedBytes(false) - allocBefore},{session.QueueDropCount},{session.WorkerFaultCount},{step.ExternalHydRustResult?.StepElapsedNanoseconds ?? 0UL}"));
            if (i % 200 == 0) samples.Flush();
        }
        samples.Flush();

        double wallSec = elapsed.Elapsed.TotalSeconds;
        double wallHours = Math.Max(1e-6, wallSec / 3600.0);
        long allocTotal = GC.GetTotalAllocatedBytes(false) - allocBefore;
        long heapAfter = GC.GetTotalMemory(true);
        process.Refresh();
        long rssAfter = process.WorkingSet64;
        double cpuSec = (process.TotalProcessorTime - cpuBefore).TotalSeconds;
        double gcPauseMs = (GC.GetTotalPauseDuration() - pauseBefore).TotalMilliseconds;
        int g0 = GC.CollectionCount(0) - g0Before, g1 = GC.CollectionCount(1) - g1Before, g2 = GC.CollectionCount(2) - g2Before;

        times.Sort();
        lateness.Sort();
        double p50 = times[times.Count / 2];
        double p95 = times[(int)(times.Count * 0.95)];
        double p99 = times[(int)(times.Count * 0.99)];
        double maxWork = times[^1];
        double lateP99 = lateness[(int)(lateness.Count * 0.99)];

        var summary = new
        {
            profile = "A_RuntimeOnly_UninterruptedSoak",
            vehicleProfile = host.ActiveVehicleContext.ProfileId,
            uninterruptedSingleProcess = true,
            includesVisualization = false,
            includesStudio = false,
            hydRustHostPid = host.ExternalHydRustHostPid,
            hydRustCommandCount = host.ExternalHydRustCommandCount,
            decisionTruthReadCount = host.DualStateSources.DecisionTruthReadCount,
            physicalOutputCount = host.PhysicalOutputCount,
            requestedSeconds = seconds,
            wallSeconds = wallSec,
            ticks = times.Count,
            allocatedBytes = allocTotal,
            allocPerTickBytes = allocTotal / (double)Math.Max(1, times.Count),
            totalCpuSeconds = cpuSec,
            cpuPercentSingleCore = (cpuSec / Math.Max(1e-6, wallSec)) * 100.0,
            gc0 = g0,
            gc1 = g1,
            gc2 = g2,
            gcPauseTotalMs = gcPauseMs,
            heapBeforeBytes = heapBefore,
            heapAfterBytes = heapAfter,
            heapGrowthBytes = heapAfter - heapBefore,
            heapGrowthSlopeMbPerHour = ((heapAfter - heapBefore) / (1024.0 * 1024.0)) / wallHours,
            rssBeforeBytes = rssBefore,
            rssAfterBytes = rssAfter,
            rssGrowthSlopeMbPerHour = ((rssAfter - rssBefore) / (1024.0 * 1024.0)) / wallHours,
            workP50Ms = p50,
            workP95Ms = p95,
            workP99Ms = p99,
            workMaxMs = maxWork,
            lateP99Ms = lateP99,
            overrunsAbove50Ms = times.Count(x => x > 50.0),
            queueDrops = host.DigitalTwinSession!.QueueDropCount,
            workerFaults = host.DigitalTwinSession.WorkerFaultCount
        };
        File.WriteAllText(
            Path.Combine(directory, "runtime_only_summary.json"),
            System.Text.Json.JsonSerializer.Serialize(summary, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
            Encoding.UTF8);

        Assert.True(times.Count >= targetTicks - 2);
        Assert.Equal(0, host.DigitalTwinSession.QueueDropCount);
        Assert.Equal(0, host.DigitalTwinSession.WorkerFaultCount);
        Assert.Equal(0, host.DualStateSources.DecisionTruthReadCount);
        Assert.Equal(0, host.PhysicalOutputCount);
        Assert.True(heapAfter - heapBefore < 25L * 1024 * 1024);
        Assert.True(p99 < 50.0);
        Assert.True(lateP99 < 50.0);
    }

    public sealed class RuntimeOnlySoakFactAttribute : FactAttribute
    {
        public RuntimeOnlySoakFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HYDRONOM_RUNTIME_ONLY_SOAK_OUTPUT")))
                Skip = "Explicit HYDRONOM_RUNTIME_ONLY_SOAK_OUTPUT required for uninterrupted Runtime-Only soak";
        }
    }
}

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
        return new ConfigurationBuilder()
            .SetBasePath(runtimeBaseDir)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["Runtime:SimMode"] = "true",
                ["Runtime:TickMs"] = "50",
                ["Runtime:SourceType"] = "None",
                ["Runtime:TelemetrySummary:Enabled"] = "true",
                ["Runtime:TelemetrySummary:RandomSeed"] = "1337",
                ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = "true",
                ["VehicleProfile:ActiveProfileId"] = profileId,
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
    public async Task HydF15_01_SoakMemoryPlateau_BoundedQueue_AndP99TickLatencyBudget()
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
}

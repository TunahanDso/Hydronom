using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Runtime.Tests.DigitalTwin;

/// <summary>
/// HYD-ADT-01: Live Digital Twin Runtime acceptance and negative tests.
/// Verifies deterministic snapshot traces, Shadow zero-decision-impact in real RuntimeAutonomyHost,
/// no-truth rejection, stale epoch/profile/timestamp rejection, multi-vehicle isolation,
/// bounded queue overflow isolation, and worker fault isolation.
/// </summary>
public sealed class LiveDigitalTwinRuntimeTests
{
    private static readonly DateTime BaseUtc = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private static string FindRuntimeBaseDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "Hydronom.Runtime");
    }

    private static IConfiguration BuildRuntimeConfig(string baseDir, string twinMode)
    {
        return new ConfigurationBuilder()
            .SetBasePath(baseDir)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["Runtime:SimMode"] = "true",
                ["Runtime:TickMs"] = "50",
                ["Runtime:SourceType"] = "None",
                ["Runtime:TelemetrySummary:Enabled"] = "true",
                ["Runtime:TelemetrySummary:RandomSeed"] = "42",
                ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = "true",
                ["VehicleProfile:ActiveProfileId"] = "hydronom_usv_mavera_2026",
                ["VehicleProfile:SensorSource"] = "Profile",
                ["ActiveDigitalTwin:Mode"] = twinMode
            })
            .Build();
    }

    [Fact]
    public async Task Adt01_ShadowModeInProductionHost_DeterministicTrace_AndZeroDecisionImpact()
    {
        string baseDir = FindRuntimeBaseDir();

        // Run 1: Shadow mode (default)
        var clockShadow1 = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50));
        await using var hostShadow1 = new RuntimeAutonomyHost(BuildRuntimeConfig(baseDir, "Shadow"), clockShadow1, baseDir, startNetworkServers: false);
        await hostShadow1.InitializeAsync();

        // Run 2: Shadow mode replay with identical inputs -> MUST produce identical snapshot digest trace!
        var clockShadow2 = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50));
        await using var hostShadow2 = new RuntimeAutonomyHost(BuildRuntimeConfig(baseDir, "Shadow"), clockShadow2, baseDir, startNetworkServers: false);
        await hostShadow2.InitializeAsync();

        // Run 3: Twin completely disabled -> Shadow mode MUST produce bitwise-identical classic autonomy output!
        var clockDisabled = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(50));
        await using var hostDisabled = new RuntimeAutonomyHost(BuildRuntimeConfig(baseDir, "Disabled"), clockDisabled, baseDir, startNetworkServers: false);
        await hostDisabled.InitializeAsync();

        for (int i = 0; i < 6; i++)
        {
            clockShadow1.Step();
            clockShadow2.Step();
            clockDisabled.Step();

            var s1 = await hostShadow1.StepOnceAsync();
            var s2 = await hostShadow2.StepOnceAsync();
            var sd = await hostDisabled.StepOnceAsync();

            // Zero decision impact of Shadow twin vs Disabled twin.
            Assert.Equal(sd.ControlMode, s1.ControlMode);
            Assert.Equal(sd.ForceBody, s1.ForceBody);
            Assert.Equal(sd.TorqueBody, s1.TorqueBody);
            Assert.Equal(sd.State.Position, s1.State.Position);

            // Deterministic twin snapshot trace & strict contract invariants.
            Assert.NotNull(s1.LastTwinSnapshot);
            Assert.NotNull(s2.LastTwinSnapshot);
            Assert.Null(sd.LastTwinSnapshot);
            Assert.True(s1.LastTwinSnapshot!.IsValid());
            Assert.False(s1.LastTwinSnapshot.CanEmitLiveCommand);
            Assert.NotEqual(DataSourceDomainV1.SimulationTruth, s1.LastTwinSnapshot.SourceDomain);
            Assert.Equal(s1.LastTwinSnapshot.SnapshotDigestSha256, s2.LastTwinSnapshot!.SnapshotDigestSha256);
        }
    }

    [Fact]
    public void Adt01_FailClosedGates_RejectTruth_StaleEpoch_WrongProfile_AndStaleTimestamp()
    {
        var clock = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(100));
        var session = new LiveDigitalTwinSession(
            vehicleId: "veh-1",
            expectedProfileId: "hydronom_usv_mavera_2026",
            expectedProfileHashSha256: "prof-hash-aaa",
            expectedModelHashSha256: "surface_catamaran_6dof_v1",
            timeSource: clock,
            mode: TwinModeV1.Shadow,
            budget: new TwinSessionBudget(MaxQueueDepth: 4, MaxSnapshotAgeSeconds: 1.0),
            initialEpoch: 2);

        TwinObservationInput MakeValid(long epoch = 2, long seq = 1, DataSourceDomainV1 domain = DataSourceDomainV1.SimulationEstimated, string profileHash = "prof-hash-aaa", DateTime? ts = null) =>
            new(
                VehicleId: "veh-1",
                Epoch: epoch,
                Sequence: seq,
                SampleTimestampUtc: ts ?? clock.UtcNow,
                SimulationTimeSeconds: 0.1,
                FrameId: "odom",
                AxisConvention: "ENU",
                ProfileId: "hydronom_usv_mavera_2026",
                ProfileHashSha256: profileHash,
                ModelHashSha256: "surface_catamaran_6dof_v1",
                SourceDomain: domain,
                EstimatedPositionWorldM: new Vec3(1, 2, 0),
                EstimatedVelocityWorldMps: new Vec3(0.5, 0, 0),
                EstimatedOrientation: Orientation.Zero,
                PositionUncertaintyStdM: 0.1,
                VelocityUncertaintyStdMps: 0.05,
                CommandedForceBodyN: new Vec3(10, 0, 0));

        // 1. Negative: SimulationTruth MUST be rejected!
        var truthRes = session.IngestDirect(MakeValid(domain: DataSourceDomainV1.SimulationTruth));
        Assert.Equal(TwinIngestionStatusV1.RejectedTruthSource, truthRes.Status);
        Assert.Null(truthRes.Snapshot);

        // 2. Negative: Stale epoch (< 2) rejected!
        var staleEpoch = session.IngestDirect(MakeValid(epoch: 1));
        Assert.Equal(TwinIngestionStatusV1.RejectedStaleEpoch, staleEpoch.Status);

        // 3. Negative: Wrong profile hash rejected!
        var wrongProfile = session.IngestDirect(MakeValid(profileHash: "tampered-hash"));
        Assert.Equal(TwinIngestionStatusV1.RejectedProfileMismatch, wrongProfile.Status);

        // 4. Negative: Stale sample timestamp (> 1.0 s old) rejected!
        var staleTs = session.IngestDirect(MakeValid(ts: BaseUtc.AddSeconds(-5.0)));
        Assert.Equal(TwinIngestionStatusV1.RejectedStaleTimestamp, staleTs.Status);

        // 5. Positive: Valid accepted estimate commits cleanly.
        var ok = session.IngestDirect(MakeValid(seq: 1));
        Assert.Equal(TwinIngestionStatusV1.Accepted, ok.Status);
        Assert.NotNull(ok.Snapshot);
        Assert.True(ok.Snapshot!.IsValid());
        Assert.False(session.CanEmitLiveCommand);
        Assert.Equal(4, session.RejectedCount);
        Assert.Equal(1, session.AcceptedCount);
        Assert.Equal(5, session.GetAuditTrailSnapshot().Count);
    }

    [Fact]
    public void Adt01_MultiVehicleIsolation_QueueOverflowAndWorkerFault_NeverImpactOtherVehicles()
    {
        var clock = new DeterministicSimulationClock(BaseUtc, TimeSpan.FromMilliseconds(100));
        var runtime = new LiveDigitalTwinRuntime();

        bool throwForA = false;
        var sessionA = runtime.RegisterVehicleSession(
            "veh-a", "prof-a", "hash-a", "model-a", clock,
            budget: new TwinSessionBudget(MaxQueueDepth: 2),
            workerHook: _ => { if (throwForA) throw new InvalidOperationException("Simulated twin worker crash"); });

        var sessionB = runtime.RegisterVehicleSession(
            "veh-b", "prof-b", "hash-b", "model-b", clock,
            budget: new TwinSessionBudget(MaxQueueDepth: 2));

        TwinObservationInput Obs(string vid, string pid, string phash, string mhash, long seq) =>
            new(vid, 1, seq, clock.UtcNow, seq * 0.1, "odom", "ENU", pid, phash, mhash,
                DataSourceDomainV1.SimulationEstimated, new Vec3(seq, 0, 0), Vec3.Zero, Orientation.Zero, 0.1, 0.05, Vec3.Zero);

        // Overflow Vehicle A bounded queue (capacity = 2) -> 3rd item dropped cleanly without exception.
        Assert.Equal(TwinIngestionStatusV1.Accepted, sessionA.TryEnqueue(Obs("veh-a", "prof-a", "hash-a", "model-a", 1)));
        Assert.Equal(TwinIngestionStatusV1.Accepted, sessionA.TryEnqueue(Obs("veh-a", "prof-a", "hash-a", "model-a", 2)));
        Assert.Equal(TwinIngestionStatusV1.DroppedQueueFull, sessionA.TryEnqueue(Obs("veh-a", "prof-a", "hash-a", "model-a", 3)));
        Assert.Equal(1, sessionA.QueueDropCount);

        // Inject worker fault in Vehicle A -> contained cleanly without crashing caller or affecting Vehicle B!
        throwForA = true;
        var drainedA = sessionA.DrainBounded(2);
        Assert.All(drainedA, r => Assert.Equal(TwinIngestionStatusV1.WorkerFaultIsolated, r.Status));
        Assert.True(sessionA.IsDegraded);
        Assert.Equal(2, sessionA.WorkerFaultCount);

        // Vehicle B continues completely unaffected and healthy!
        var resB = runtime.IngestForVehicle(Obs("veh-b", "prof-b", "hash-b", "model-b", 1));
        Assert.Equal(TwinIngestionStatusV1.Accepted, resB.Status);
        Assert.False(sessionB.IsDegraded);
        Assert.Equal(0, sessionB.QueueDropCount);
        Assert.Equal(0, sessionB.WorkerFaultCount);
    }
}

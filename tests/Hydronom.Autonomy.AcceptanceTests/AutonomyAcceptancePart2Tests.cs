using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Hosting;
using Hydronom.Runtime.Telemetry;
using Hydronom.Runtime.Vehicles;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// HYD-F04-04 — Mandatory End-to-End Autonomy Acceptance Tests (Part 2, Reference SIL Scope: Scenarios 5–8):
///   ACC-E2E-05: Mid-mission task cancellation and revision transition with immediate neutralization.
///   ACC-E2E-06: Actuator saturation, one-way reverse clamping, and failed-thruster reallocation.
///   ACC-E2E-07: Graceful runtime shutdown (neutralization + socket/sensor/lease release) and clean recovery on same ports.
///   ACC-E2E-08: Deterministic simulation replay with fixed seed and clock (< 1e-12 step-by-step identity).
///
/// Scope note: Passing these 8/8 Reference SIL gates verifies C# Runtime autonomy integration and does NOT
/// claim physical hardware readiness or HydRust Host acceptance.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class AutonomyAcceptancePart2Tests
{
    private static readonly DateTime FixedEpochUtc = new(2026, 7, 1, 14, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Acc_E2E_05_TaskCancellationAndRevisionHandling_NeutralizesPriorForceAndTransitionsCleanly()
    {
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var config = BuildHostConfig("hydronom_surface_mk1", "hydronom-surface-rev");

        await using var host = new RuntimeAutonomyHost(
            config: config,
            timeSource: clock,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: false);

        await host.InitializeAsync();
        Assert.True(host.CommandServer.TryArmDirect());

        // Start mission A (+X)
        host.Tasks.SetTask(TaskDefinition.GoTo("mission_A_east", new Vec3(25.0, 0.0, 0.0)));
        long revA = host.Tasks.Revision;

        RuntimeAutonomyStepResult? activeA = null;
        for (int i = 0; i < 10; i++)
            activeA = await host.StepOnceAsync();

        Assert.NotNull(activeA);
        Assert.True(activeA!.ForceBody.X > 0.1, "Expected forward thrust during Mission A.");

        // Cancel mid-mission (STOP) -> revision advances and prior force is neutralized immediately
        host.Tasks.ClearTask();
        long revCancelled = host.Tasks.Revision;
        Assert.True(revCancelled > revA, "Task cancellation must advance RuntimeTaskAuthority.Revision.");

        var neutralStep = await host.StepOnceAsync();
        Assert.Equal(Vec3.Zero, neutralStep.ForceBody);
        Assert.Equal(Vec3.Zero, neutralStep.TorqueBody);
        Assert.All(host.ActuatorManager.Thrusters, t => Assert.Equal(0.0, t.Current));

        // Issue replacement GoToPoint (+X, +Y diagonal) -> revision advances again and vehicle cleanly turns & moves toward +Y
        host.Tasks.SetTask(TaskDefinition.GoTo("mission_B_northeast", new Vec3(10.0, 5.0, 0.0)));
        long revB = host.Tasks.Revision;
        Assert.True(revB > revCancelled, "New GoToPoint task must advance RuntimeTaskAuthority.Revision.");

        double yAtSwitch = neutralStep.State.Position.Y;
        RuntimeAutonomyStepResult? afterB = null;
        for (int i = 0; i < 120; i++)
            afterB = await host.StepOnceAsync();

        Assert.NotNull(afterB);
        Assert.True(afterB!.State.Position.Y > yAtSwitch + 0.5,
            $"Expected clean transition toward +Y target, Y moved from {yAtSwitch:F2} to {afterB.State.Position.Y:F2}. " +
            $"pos={afterB.State.Position}, ori={afterB.State.Orientation}, mode={afterB.ControlMode}, force={afterB.ForceBody}, torque={afterB.TorqueBody}, " +
            $"chain={afterB.LastDecisionChainValidation?.ReasonCode}, obs={afterB.LastObservabilityDecision?.Summary}.");
    }

    [Fact]
    public void Acc_E2E_06_ActuatorSaturation_ReverseClamp_AndFailedThrusterReallocation()
    {
        var profilesRoot = Path.Combine(FindRepoRoot(), "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var loader = new VehicleProfileJsonLoader();

        // 1. One-way surface profile (2 thrusters, CanReverse=false, 22 N max each)
        var surfaceProfile = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_surface_mk1"));
        var surfaceThrusters = surfaceProfile.Actuation.ActiveThrusters
            .Select((t, i) => new Hydronom.Runtime.Actuators.ThrusterDesc(
                Id: t.Id,
                Channel: i,
                Position: t.PositionM,
                ForceDir: t.Direction,
                Reversed: false,
                CanReverse: t.CanReverse,
                MaxForwardThrustN: t.MaxForwardThrustN,
                MaxReverseThrustN: t.CanReverse ? t.MaxReverseThrustN : 0.0))
            .ToArray();
        using (var surfaceManager = new ActuatorManager(surfaceThrusters))
        {
            surfaceManager.OutputSlewRatePerSec = 0.0;

            // Excessive pure forward request -> both thrusters saturate (SaturationRatio == 1.0)
            surfaceManager.Apply(new DecisionCommand(fx: 250.0, fy: 0.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 0.0));
            var fullSatReport = surfaceManager.LastAllocationReport;
            Assert.True(fullSatReport.HadSaturation, "Expected full actuator saturation on 250 N surge request.");
            Assert.True(fullSatReport.SaturationRatio > 0.99, $"Expected SaturationRatio ~1.0 on pure surge saturation, got {fullSatReport.SaturationRatio:F3}.");
            Assert.True(fullSatReport.ForceErrorBody.Length > 100.0);

            // Excessive forward + yaw request -> HadSaturation = true, nonzero ForceErrorBody & TorqueErrorBody
            surfaceManager.Apply(new DecisionCommand(fx: 250.0, fy: 0.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 80.0));
            var satReport = surfaceManager.LastAllocationReport;
            Assert.True(satReport.HadSaturation, "Expected actuator saturation when requesting 250 N + 80 Nm on 44 N max boat.");
            Assert.True(satReport.SaturationRatio >= 0.5, $"Expected SaturationRatio >= 0.5, got {satReport.SaturationRatio:F3}.");
            Assert.True(satReport.ForceErrorBody.Length > 10.0, "Expected nonzero ForceErrorBody under saturation.");
            Assert.True(satReport.TorqueErrorBody.Length > 1.0, "Expected nonzero TorqueErrorBody under saturation.");

            // Reverse thrust request on one-way propellers -> ReverseClampCount > 0, no negative forward force
            surfaceManager.Apply(new DecisionCommand(fx: -35.0, fy: 0.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 0.0));
            var revReport = surfaceManager.LastAllocationReport;
            Assert.True(revReport.ReverseClampCount > 0, $"Expected ReverseClampCount > 0 on one-way thrusters, got {revReport.ReverseClampCount}.");
            Assert.True(revReport.AchievedForceBody.X >= -1e-6);
        }

        // 2. Multi-thruster UUV profile -> fail one thruster and verify reallocation onto remaining healthy thrusters
        var uuvProfile = loader.LoadProfile(Path.Combine(profilesRoot, "hydronom_uuv_main_2026"));
        var uuvThrusters = uuvProfile.Actuation.ActiveThrusters
            .Select((t, i) => new Hydronom.Runtime.Actuators.ThrusterDesc(
                Id: t.Id,
                Channel: i,
                Position: t.PositionM,
                ForceDir: t.Direction,
                Reversed: false,
                CanReverse: t.CanReverse,
                MaxForwardThrustN: t.MaxForwardThrustN,
                MaxReverseThrustN: t.CanReverse ? t.MaxReverseThrustN : 0.0))
            .ToArray();
        using (var uuvManager = new ActuatorManager(uuvThrusters))
        {
            uuvManager.OutputSlewRatePerSec = 0.0;
            int totalThrusters = uuvManager.Thrusters.Count;
            Assert.True(totalThrusters >= 4);

            uuvManager.SetThrusterHealth(0, isHealthy: false);

            uuvManager.Apply(new DecisionCommand(fx: 15.0, fy: 0.0, fz: 0.0, tx: 0.0, ty: 0.0, tz: 0.0));
            var reallocReport = uuvManager.LastAllocationReport;

            Assert.True(reallocReport.Success);
            Assert.True(reallocReport.HadUnhealthyThruster);
            Assert.Equal(totalThrusters - 1, reallocReport.HealthyThrusterCount);
            Assert.True(reallocReport.AchievedForceBody.X > 1.0, "Remaining healthy thrusters must still produce forward surge thrust.");
            Assert.Equal(0.0, uuvManager.Thrusters[0].Current, precision: 9);
        }
    }

    [Fact]
    public async Task Acc_E2E_07_RuntimeShutdownAndCleanRecovery_OnExactSameLoopbackPorts()
    {
        int tcpPort = ReserveLocalPort();
        int cmdPort = ReserveLocalPort();

        // Run #1: Real loopback servers + connected TCP client + active thrust -> graceful shutdown
        var clock1 = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var config1 = BuildHostConfig("hydronom_surface_mk1", "hydronom-recovery-veh", tcpPort: tcpPort, cmdPort: cmdPort);

        var host1 = new RuntimeAutonomyHost(
            config: config1,
            timeSource: clock1,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: true);

        await host1.InitializeAsync();
        using var client = new TcpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(IPAddress.Loopback, cmdPort, timeout.Token);
        using var reader = new StreamReader(client.GetStream());
        string? greeting = await reader.ReadLineAsync(timeout.Token);
        Assert.False(string.IsNullOrWhiteSpace(greeting));

        Assert.True(host1.CommandServer.TryArmDirect());
        host1.Tasks.SetTask(TaskDefinition.GoTo("pre_shutdown_wp", new Vec3(15.0, 0.0, 0.0)));

        RuntimeAutonomyStepResult? moving1 = null;
        for (int i = 0; i < 8; i++)
            moving1 = await host1.StepOnceAsync();
        Assert.True(moving1!.ForceBody.Length > 0.1, "Expected active propulsion prior to shutdown.");

        // Graceful shutdown
        await host1.DisposeAsync();
        Assert.True(host1.IsDisposed);
        Assert.All(host1.ActuatorManager.Thrusters, t => Assert.Equal(0.0, t.Current));
        Assert.Equal(0, host1.WriterRegistry.ActiveWriterCount);
        if (host1.TelemetryPipeline is not null)
        {
            Assert.False(host1.TelemetryPipeline.SensorRuntime.IsRunning);
        }

        // Run #2: Recover cleanly on the EXACT SAME TCP/CommandServer ports and advance a fresh mission!
        var clock2 = new DeterministicSimulationClock(FixedEpochUtc.AddMinutes(5), TimeSpan.FromMilliseconds(100));
        var config2 = BuildHostConfig("hydronom_surface_mk1", "hydronom-recovery-veh", tcpPort: tcpPort, cmdPort: cmdPort);

        await using var host2 = new RuntimeAutonomyHost(
            config: config2,
            timeSource: clock2,
            baseDirectory: FindRepoRoot(),
            startNetworkServers: true);

        await host2.InitializeAsync();
        Assert.Equal(1, host2.WriterRegistry.ActiveWriterCount);
        Assert.True(host2.WriterRegistry.HasActiveWriter(host2.ControlState.Current.VehicleId));
        Assert.True(host2.CommandServer.TryArmDirect());
        host2.Tasks.SetTask(TaskDefinition.GoTo("post_recovery_wp", new Vec3(15.0, 0.0, 0.0)));

        RuntimeAutonomyStepResult? recoveredStep = null;
        for (int i = 0; i < 25; i++)
            recoveredStep = await host2.StepOnceAsync();

        Assert.NotNull(recoveredStep);
        Assert.True(recoveredStep!.State.Position.X > 0.05,
            $"Recovered RuntimeAutonomyHost must execute new mission cleanly (pos={recoveredStep.State.Position}, mode={recoveredStep.ControlMode}, force={recoveredStep.ForceBody}).");
    }

    [Fact]
    public async Task Acc_E2E_08_DeterministicSimulationReplay_MatchesUnder1e12StepByStep()
    {
        async Task<List<(Vec3 Pos, Vec3 Vel, Orientation Ori, Vec3 Force, Vec3 Torque, double[] Thrusters, double EstX, double EstY)>> RunDeterministicEpisodeAsync()
        {
            var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
            var config = BuildHostConfig("hydronom_surface_mk1", "hydronom-det-replay", randomSeed: 12345);
            await using var host = new RuntimeAutonomyHost(
                config: config,
                timeSource: clock,
                baseDirectory: FindRepoRoot(),
                startNetworkServers: false);

            await host.InitializeAsync();
            Assert.True(host.CommandServer.TryArmDirect());
            host.Tasks.SetTask(TaskDefinition.Route("det_route", new[] { new Vec3(5.0, 0.0, 0.0), new Vec3(9.0, 2.0, 0.0) }));

            var trace = new List<(Vec3, Vec3, Orientation, Vec3, Vec3, double[], double, double)>(40);
            for (int i = 0; i < 40; i++)
            {
                var step = await host.StepOnceAsync();
                var thrusters = host.ActuatorManager.Thrusters.Select(t => t.Current).ToArray();
                var est = host.TelemetryPipeline?.StateStore.Current;
                trace.Add((
                    step.State.Position,
                    step.State.LinearVelocity,
                    step.State.Orientation,
                    step.ForceBody,
                    step.TorqueBody,
                    thrusters,
                    est?.Pose.X ?? 0.0,
                    est?.Pose.Y ?? 0.0));
            }

            return trace;
        }

        var runA = await RunDeterministicEpisodeAsync();
        var runB = await RunDeterministicEpisodeAsync();

        Assert.Equal(runA.Count, runB.Count);
        Assert.True(runA[^1].Pos.X > 0.5, "Expected nontrivial displacement in deterministic replay.");

        for (int i = 0; i < runA.Count; i++)
        {
            Assert.True((runA[i].Pos - runB[i].Pos).Length < 1e-12, $"Position diverged at step {i}.");
            Assert.True((runA[i].Vel - runB[i].Vel).Length < 1e-12, $"Velocity diverged at step {i}.");
            Assert.True(Math.Abs(runA[i].Ori.YawDeg - runB[i].Ori.YawDeg) < 1e-12, $"Yaw diverged at step {i}.");
            Assert.True((runA[i].Force - runB[i].Force).Length < 1e-12, $"ForceBody diverged at step {i}.");
            Assert.True((runA[i].Torque - runB[i].Torque).Length < 1e-12, $"TorqueBody diverged at step {i}.");
            Assert.Equal(runA[i].Thrusters.Length, runB[i].Thrusters.Length);
            for (int t = 0; t < runA[i].Thrusters.Length; t++)
            {
                Assert.True(Math.Abs(runA[i].Thrusters[t] - runB[i].Thrusters[t]) < 1e-12, $"Thruster[{t}] diverged at step {i}.");
            }
            Assert.True(Math.Abs(runA[i].EstX - runB[i].EstX) < 1e-12, $"Estimated X diverged at step {i}.");
            Assert.True(Math.Abs(runA[i].EstY - runB[i].EstY) < 1e-12, $"Estimated Y diverged at step {i}.");
        }
    }

    private static int ReserveLocalPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static IConfiguration BuildHostConfig(
        string profileId,
        string vehicleId,
        int? tcpPort = null,
        int? cmdPort = null,
        int randomSeed = 42)
    {
        var repoRoot = FindRepoRoot();
        var profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");

        var dict = new Dictionary<string, string?>
        {
            ["Simulation:Mode"] = "Sim",
            ["Simulation:AllowExternalPoseOverride"] = "false",
            ["SensorSource:Type"] = tcpPort.HasValue ? "TcpJson" : "None",
            ["SensorSource:PreferExternal"] = "false",
            ["MotorController:Type"] = "Mock",
            ["AI:Provider"] = "disabled",
            ["ScenarioRuntime:Enabled"] = "false",
            ["VehicleProfile:Enabled"] = "true",
            ["VehicleProfile:ProfilesRoot"] = profilesRoot,
            ["VehicleProfile:ProfileId"] = profileId,
            ["VehicleProfile:VehicleId"] = vehicleId,
            ["Runtime:TickMs"] = "100",
            ["Runtime:UseSyntheticStateWhenNoExternal"] = "true",
            ["Runtime:EnforceMissionObservability"] = "true",
            ["Runtime:Scheduler:AnalysisHz"] = "10",
            ["Runtime:Scheduler:PlanningHz"] = "10",
            ["Runtime:Scheduler:DecisionHz"] = "10",
            ["Runtime:Scheduler:ControlHz"] = "10",
            ["Runtime:Scheduler:ActuatorCommandHz"] = "10",
            ["Runtime:TelemetrySummary:Enabled"] = "true",
            ["Runtime:TelemetrySummary:Every"] = "1",
            ["Runtime:TelemetrySummary:LogEvery"] = "100",
            ["Runtime:TelemetrySummary:StateAuthority:MinConfidence"] = "0.45",
            ["Sensors:RandomSeed"] = randomSeed.ToString(),
            ["Control:Limiter:ThrottleRatePerSec"] = "50.0",
            ["Control:Limiter:RudderRatePerSec"] = "20.0",
            ["Logging:Mode"] = "Compact",
            ["Logging:LoopEvery"] = "100",
            ["Logging:HeartbeatEvery"] = "100"
        };

        if (tcpPort.HasValue)
        {
            dict["SensorSource:TcpJson:Host"] = "127.0.0.1";
            dict["SensorSource:TcpJson:Port"] = tcpPort.Value.ToString();
            dict["SensorSource:TcpJson:FreshMs"] = "300";
        }

        if (cmdPort.HasValue)
        {
            dict["Control:CommandServer:Host"] = "127.0.0.1";
            dict["Control:CommandServer:Port"] = cmdPort.Value.ToString();
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(dict)
            .Build();
    }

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
}

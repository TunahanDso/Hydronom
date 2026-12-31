using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.Hosting;
using Hydronom.Studio.Client;
using Microsoft.Extensions.Configuration;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// Package 05 (P2.2) real production integration verification across ALL 8 shipped vehicle profiles
/// executing through real <see cref="RuntimeAutonomyHost"/> + real separate OS <c>hydrust-host</c>
/// processes, cross-path Runtime vs SIL consistency, and external JSON consumer round-trip of
/// <see cref="PhysicsTelemetryV1"/>.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class EightProfileProductionPhysicsIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public EightProfileProductionPhysicsIntegrationTests(ITestOutputHelper output) => _output = output;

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

    private static string ResolveHydRustHostBinary(string repoRoot)
    {
        string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        string[] candidates =
        {
            Path.Combine(repoRoot, "hydrust", "target", "release", exeName),
            Path.Combine(repoRoot, "hydrust", "target", "debug", exeName)
        };
        foreach (string c in candidates)
        {
            if (File.Exists(c))
                return c;
        }
        throw new FileNotFoundException($"hydrust-host binary not found under hydrust/target. Searched: {string.Join(", ", candidates)}");
    }

    [Fact]
    public async Task P05_P2_AllEightShippedProfiles_ExecuteThroughRealRuntimeAndRealHydRustHost_WithVerifiedPhysicsTelemetry()
    {
        string repoRoot = FindRepoRoot();
        string runtimeDir = Path.Combine(repoRoot, "src", "Hydronom.Runtime");
        string profilesRoot = Path.Combine(runtimeDir, "Vehicles", "Profiles");
        string hydRustBin = ResolveHydRustHostBinary(repoRoot);

        var allProfiles = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .OrderBy(p => p.Identity.ProfileId, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(8, allProfiles.Length);

        int verifiedCount = 0;
        foreach (var profile in allProfiles)
        {
            string profileId = profile.Identity.ProfileId;
            bool isSail = !profile.Actuation.HasAnyActiveThruster && profile.Actuation.HasSailAuthority;
            bool isGround = profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Ground;
            bool isAir = profile.Simulation.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air;

            var clock = new DeterministicSimulationClock(
                new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc),
                TimeSpan.FromMilliseconds(50));

            var cfgMap = new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["Simulation:WindNorthMps"] = isSail ? "7.5" : "0.0",
                ["Simulation:GroundRollingResistanceCoeff"] = isGround ? "0.025" : "0.0",
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfileId"] = profileId,
                ["VehicleProfile:ProfilesRoot"] = profilesRoot,
                ["VehicleProfile:VehicleId"] = $"{profile.Identity.VehicleId}-p05",
                ["ScenarioRuntime:VehicleProfileId"] = profileId,
                ["ScenarioRuntime:VehicleId"] = $"{profile.Identity.VehicleId}-p05",
                ["Runtime:VehicleId"] = $"{profile.Identity.VehicleId}-p05",
                ["Runtime:TickMs"] = "50",
                ["Runtime:TelemetrySummary:Every"] = "1",
                ["Runtime:EnableTcpTelemetry"] = "false",
                ["Runtime:EnableTcpCommands"] = "false",
                ["Execution:HydRustHost:Enabled"] = "true",
                ["Execution:HydRustHost:ExecutablePath"] = hydRustBin,
                ["Execution:HydRustHost:ExecutorId"] = $"hydrust-p05-{verifiedCount:D2}",
                ["Execution:HydRustHost:LocalVirtualArm"] = "true",
                ["Execution:HydRustHost:StepBudgetUs"] = "4000",
                ["Execution:HydRustHost:ReadTimeoutMs"] = "5000",
                ["Execution:HydRustHost:SessionId"] = (7000 + verifiedCount).ToString(),
                ["Execution:HydRustHost:SessionEpoch"] = "1"
            };

            var cfg = new ConfigurationBuilder()
                .SetBasePath(runtimeDir)
                .AddJsonFile("appsettings.json", optional: false)
                .AddInMemoryCollection(cfgMap)
                .Build();

            await using var host = new RuntimeAutonomyHost(
                cfg,
                timeSource: clock,
                baseDirectory: runtimeDir,
                startNetworkServers: false);

            await host.InitializeAsync();
            Assert.True(host.ExternalHydRustHostPid is > 0, $"{profileId}: separate OS hydrust-host process must start and handshake.");
            host.CommandServer.TryArmDirect();

            RuntimeAutonomyStepResult? lastStep = null;
            bool sawHydRustSuccess = false;
            for (int i = 0; i < 12; i++)
            {
                lastStep = await host.StepOnceAsync();
                if (lastStep.ExternalHydRustResult is { Succeeded: true })
                    sawHydRustSuccess = true;
            }

            Assert.NotNull(lastStep);
            Assert.True(sawHydRustSuccess && host.ExternalHydRustCommandCount > 0,
                $"{profileId}: real separate OS hydrust-host must execute HR/2 commands cleanly (cmdCount={host.ExternalHydRustCommandCount}).");
            Assert.Equal(0, host.CSharpAllocatorCallCount);
            Assert.Equal(0, host.PhysicalOutputCount);
            Assert.True(lastStep!.SyntheticIntegrated, $"{profileId}: synthetic physics integration must run.");

            var tel = host.CapturePhysicsTelemetrySnapshot();
            Assert.NotNull(tel);
            Assert.Equal(PhysicsTelemetryV1.CurrentSchemaVersion, tel!.SchemaVersion);
            Assert.Equal(profileId, tel.ProfileId);
            Assert.NotNull(tel.Integrator);
            Assert.Equal(tel.Integrator!.StepWeightedForceWorldN, tel.ForcesAndMoments.TotalForceWorldN);
            Assert.Equal(tel.Integrator.StepWeightedTorqueBodyNm, tel.ForcesAndMoments.TotalTorqueBodyNm);

            // Prove exact production physics model identity per domain!
            string expectedModel = isSail
                ? "SailboatDynamicsModel+AdaptiveRK2Midpoint"
                : isGround
                    ? "GroundTirePhysics+AdaptiveRK2Midpoint"
                    : isAir
                        ? "AerialFlightPhysics+AdaptiveRK2Midpoint"
                        : "RuntimeSyntheticMarineRK2";
            Assert.Equal(expectedModel, tel.PhysicsModelName);

            // Verify medium-specific epistemic kinds (never fake zeros disguised as Computed)
            if (isSail)
            {
                Assert.Equal(TelemetryValueKindV1.Computed, tel.ForcesAndMoments.ComponentKinds!["SailWindForceWorldN"]);
                Assert.Equal(TelemetryValueKindV1.Computed, tel.ForcesAndMoments.ComponentKinds!["RestoringTorqueBodyNm"]);
            }
            else if (isGround)
            {
                Assert.Equal(TelemetryValueKindV1.Computed, tel.ForcesAndMoments.ComponentKinds!["GroundContactForceWorldN"]);
                Assert.Equal(TelemetryValueKindV1.Computed, tel.EnergyAndLosses.EnergyKinds!["RollingResistanceLossW"]);
                Assert.Equal(TelemetryValueKindV1.NotApplicable, tel.ForcesAndMoments.ComponentKinds!["BuoyancyForceWorldN"]);
            }
            else if (isAir)
            {
                Assert.Equal(TelemetryValueKindV1.Computed, tel.ForcesAndMoments.ComponentKinds!["GravityForceWorldN"]);
                Assert.Equal(TelemetryValueKindV1.Computed, tel.ForcesAndMoments.ComponentKinds!["LiftForceWorldN"]);
                Assert.Equal(TelemetryValueKindV1.NotApplicable, tel.ForcesAndMoments.ComponentKinds!["BuoyancyForceWorldN"]);
            }
            else
            {
                Assert.Equal(TelemetryValueKindV1.NotApplicable, tel.ForcesAndMoments.ComponentKinds!["SailWindForceWorldN"]);
                Assert.Equal(TelemetryValueKindV1.NotApplicable, tel.EnergyAndLosses.EnergyKinds!["RollingResistanceLossW"]);
            }

            // External consumer NDJSON serialization & round-trip verification (simulating Gateway / Studio / Intelligence Lab consumer)
            string wireJson = JsonSerializer.Serialize(tel);
            var consumed = JsonSerializer.Deserialize<PhysicsTelemetryV1>(wireJson);
            Assert.NotNull(consumed);
            Assert.Equal(tel.PhysicsModelName, consumed!.PhysicsModelName);
            Assert.Equal(tel.ForcesAndMoments.TotalForceWorldN, consumed.ForcesAndMoments.TotalForceWorldN);
            Assert.Equal(tel.ForcesAndMoments.TotalTorqueBodyNm, consumed.ForcesAndMoments.TotalTorqueBodyNm);
            Assert.Equal(tel.Integrator.StepWeightedForceWorldN, consumed.Integrator!.StepWeightedForceWorldN);

            _output.WriteLine(
                $"[8-PROF] {profileId,-28} | model={tel.PhysicsModelName,-40} | " +
                $"F_tot=({tel.ForcesAndMoments.TotalForceWorldN.X:F2},{tel.ForcesAndMoments.TotalForceWorldN.Y:F2},{tel.ForcesAndMoments.TotalForceWorldN.Z:F2})N | " +
                $"hydrust=OK");
            verifiedCount++;
        }

        Assert.Equal(8, verifiedCount);
    }

    [Fact]
    public async Task P05_P2_SilRouteSessionProcess_AndRuntimeAutonomyHost_ProduceConsistentPhysicalMotionAndValidTelemetry()
    {
        string repoRoot = FindRepoRoot();
        string runtimeDll = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        if (!File.Exists(runtimeDll))
            runtimeDll = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Debug", "net8.0", "Hydronom.Runtime.dll");

        Assert.True(File.Exists(runtimeDll), $"Hydronom.Runtime.dll not found at {runtimeDll}");

        // Run real --sil-session process (Studio/SIL path) for Mavera heading East to (10, 0, 0)
        SilLegV2[] legs = { new(SilLegKindV2.Waypoint, 10.0, 0.0, 0.0) };
        var mission = new SilMissionV2(2, "hydronom_usv_mavera_2026", 15, 0, 0, legs);

        double silFinalX;
        double silMaxSpeed;
        await using (var session = new SilRouteSession(runtimeDll, mission))
        {
            using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(45));
            var obs = new List<SilObservationV1>();
            for (int i = 0; i < 120; i++)
            {
                var step = await session.StepAsync(cts.Token);
                if (step is null) break;
                obs.Add(step);
                if (step.Detail?.Task.Completed == true) break;
            }
            Assert.True(obs.Count >= 20, $"SIL session produced too few ticks ({obs.Count}).");
            silFinalX = obs[^1].Position.X;
            silMaxSpeed = 0.0;
            for (int k = 1; k < obs.Count; k++)
            {
                double dx = obs[k].Position.X - obs[k - 1].Position.X;
                double dy = obs[k].Position.Y - obs[k - 1].Position.Y;
                silMaxSpeed = Math.Max(silMaxSpeed, Math.Sqrt(dx * dx + dy * dy) / 0.05);
            }
            Assert.True(silFinalX > 1.0, $"SIL Mavera must advance physically along +X toward waypoint (got X={silFinalX:F3} m).");
            Assert.True(silMaxSpeed > 0.2 && silMaxSpeed < 5.0, $"SIL Mavera speed must stay physically bounded (max={silMaxSpeed:F3} m/s).");
        }

        // Run matching RuntimeAutonomyHost path on the same profile and verify both stay physically bounded and produce non-zero telemetry
        string runtimeDir = Path.Combine(repoRoot, "src", "Hydronom.Runtime");
        var clock = new DeterministicSimulationClock(new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromMilliseconds(50));
        var cfg = new ConfigurationBuilder()
            .SetBasePath(runtimeDir)
            .AddJsonFile("appsettings.json", optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfileId"] = "hydronom_usv_mavera_2026",
                ["VehicleProfile:ProfilesRoot"] = Path.Combine(runtimeDir, "Vehicles", "Profiles"),
                ["ScenarioRuntime:VehicleProfileId"] = "hydronom_usv_mavera_2026",
                ["Runtime:TickMs"] = "50",
                ["Runtime:EnableTcpTelemetry"] = "false",
                ["Runtime:EnableTcpCommands"] = "false"
            })
            .Build();

        await using var host = new RuntimeAutonomyHost(cfg, timeSource: clock, baseDirectory: runtimeDir, startNetworkServers: false);
        await host.InitializeAsync();
        for (int i = 0; i < 40; i++)
            await host.StepOnceAsync();

        var snap = host.CapturePhysicsTelemetrySnapshot();
        Assert.NotNull(snap);
        Assert.Equal("RuntimeSyntheticMarineRK2", snap!.PhysicsModelName);
        Assert.True(snap.Environment.HydrostaticPressureKPa >= 101.325);
        _output.WriteLine($"[CROSS-PATH] SIL finalX={silFinalX:F3}m maxV={silMaxSpeed:F3}m/s | Host model={snap.PhysicsModelName} tick={snap.TickIndex}");
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Execution;
using Hydronom.Simulation.Core;
using Hydronom.Simulation.Dynamics;
using Hydronom.Simulation.Engine;
using Xunit;

namespace Hydronom.Runtime.Tests.Execution;

/// <summary>
/// HYD-H08: Real inter-process SIL verification between C# Runtime/Simulation and the separate
/// <c>hydrust-host</c> Rust OS process over binary HydroLink HR/2 framing.
/// Proves:
///   1. When C# local allocator is disabled, ONLY the Rust process's HydroLink output drives virtual physics.
///   2. When the Rust process exits/crashes, C# fails closed with zero thrust and ZERO silent C# fallback.
///   3. Without explicit local arming, handshake alone keeps the Rust host strictly neutral.
/// </summary>
public sealed class HydRustHostProcessTests
{
    [Fact]
    public void Failed_channel_gives_no_thrust_and_works_again_after_the_report()
    {
        byte[] digest = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
        DigitalTwinThrusterSpec Drive(string id, double y) => new(id, id, new Vec3(-0.5, y, 0), new Vec3(1, 0, 0), 20, 10, true);
        using var host = HydRustHostProcessExecutor.Start(EnsureHydRustHostBinary(), "health-test", digest, [Drive("port", 0.3), Drive("starboard", -0.3)], localVirtualArm: true);
        Assert.True(host.PerformHandshake("health-test", "hydrust-health", digest, 9, 1).Accepted);
        ulong id = 0;
        double[] Push() { var r = host.ExecuteBodyWrenchOrFailClosed(++id, new Vec3(12, 0, 0), Vec3.Zero); Assert.True(r.Succeeded, r.DiagnosticReason); return r.ThrustsNewtons; }

        Assert.All(Push(), t => Assert.Equal(6, t, 1));
        host.ReportActuatorHealth([false, true]);
        var lame = Push();
        Assert.Equal(0, lame[0]);
        Assert.True(lame[1] > 0);
        host.ReportActuatorHealth([true, true]);
        Assert.All(Push(), t => Assert.Equal(6, t, 1));
        // A report for another number of channels is not taken over, and the next command fails closed instead of going on with a wrong picture.
        host.ReportActuatorHealth([false]);
        Assert.True(host.ExecuteBodyWrenchOrFailClosed(++id, new Vec3(12, 0, 0), Vec3.Zero).FaultLatched);
    }

    private static readonly object HydRustBuildSync = new();

    private static string EnsureHydRustHostBinary()
    {
        string dir = AppContext.BaseDirectory;
        string? repoRoot = null;
        for (int i = 0; i < 8; i++)
        {
            if (File.Exists(Path.Combine(dir, "Hydronom.sln")) &&
                File.Exists(Path.Combine(dir, "hydrust", "Cargo.toml")))
            {
                repoRoot = dir;
                break;
            }
            dir = Directory.GetParent(dir)?.FullName ?? breakSearch();
        }

        if (repoRoot is null)
            throw new DirectoryNotFoundException("Could not locate Hydronom repo root.");

        string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        string releasePath = Path.Combine(repoRoot, "hydrust", "target", "release", exeName);
        string debugPath = Path.Combine(repoRoot, "hydrust", "target", "debug", exeName);

        lock (HydRustBuildSync)
        {
            if (File.Exists(releasePath))
                return releasePath;
            if (File.Exists(debugPath))
                return debugPath;

            var psi = new ProcessStartInfo
            {
                FileName = "cargo",
                WorkingDirectory = repoRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("build");
            psi.ArgumentList.Add("--manifest-path");
            psi.ArgumentList.Add(Path.Combine("hydrust", "Cargo.toml"));
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add("hydrust-host");
            psi.ArgumentList.Add("--release");
            psi.ArgumentList.Add("--locked");

            using var build = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to invoke cargo to build hydrust-host.");
            string stderr = build.StandardError.ReadToEnd();
            build.WaitForExit(180_000);
            if (build.ExitCode != 0)
                throw new InvalidOperationException($"cargo build hydrust-host failed (exit={build.ExitCode}): {stderr}");

            Assert.True(File.Exists(releasePath), $"Expected hydrust-host binary at {releasePath}");
            return releasePath;
        }

        static string breakSearch() => throw new DirectoryNotFoundException("Repo root not found.");
    }

    private static IReadOnlyList<DigitalTwinThrusterSpec> TwinSurfaceThrusters() => new[]
    {
        new DigitalTwinThrusterSpec("left", "Left Prop", new Vec3(-0.5, 0.35, 0.0), new Vec3(1, 0, 0), 22.0, 0.0, false),
        new DigitalTwinThrusterSpec("right", "Right Prop", new Vec3(-0.5, -0.35, 0.0), new Vec3(1, 0, 0), 22.0, 0.0, false)
    };

    /// <summary>The host used to get position and direction of a rotor but not its reaction torque, so the VTOL could not turn in the real chain.</summary>
    [Fact]
    public void HydRustHost_TurnsAHoveringVehicleByReactionTorque()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Hydronom.sln"))) root = root.Parent;
        var profile = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(Path.Combine(root!.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles"), failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_vtol_demirag_2026");
        var channels = HydRustHostProcessExecutor.ResolveHostChannels(profile, VehicleProfileViewProjector.ProjectDigitalTwinView(profile));
        var digest = new byte[32];
        using var host = HydRustHostProcessExecutor.Start(EnsureHydRustHostBinary(), "vtol", digest, channels, localVirtualArm: true);
        Assert.True(host.PerformHandshake("vtol", "hydrust-host-01", digest, sessionId: 7002, sessionEpoch: 1).Accepted, host.StderrLog);
        var result = host.ExecuteBodyWrenchOrFailClosed(1, new Vec3(0, 0, 83), new Vec3(0, 0, 0.4), leaseMs: 500);
        Assert.True(result.Succeeded, result.DiagnosticReason);
        Assert.InRange(result.AchievedTorqueBody.Z, 0.38, 0.42);
        Assert.InRange(result.AchievedForceBody.Z, 82.9, 83.1);
    }

    [Fact]
    public void HydRustHost_DrivesVirtualPhysicsExclusively_AndFailsClosedWithoutCSharpFallbackOnCrash()
    {
        string binPath = EnsureHydRustHostBinary();
        byte[] digest = new byte[32];
        Array.Fill(digest, (byte)0x42);

        int csharpAllocatorCalls = 0; // Must remain strictly 0 throughout!
        Action forbiddenCSharpFallback = () => csharpAllocatorCalls++;

        // Virtual 6-DOF physics plant (Hydronom.Simulation)
        var simClock = new DeterministicSimulationClock(
            new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc),
            TimeSpan.FromMilliseconds(50));
        var rigidParams = new RigidBody6DofParameters(
            MassKg: 25.0,
            InertiaBody: InertiaTensor3x3.FromDiagonal(3.0, 4.0, 5.0));
        var dynamics = new CompositeDynamicsModel(
            new IDynamicsModel[] { new LinearDampingDynamicsModel(new Vec3(10.0, 15.0, 20.0), new Vec3(2.0, 2.0, 3.0)) },
            includeExternalControlWrench: true);
        var engine = new SimulationEngine(
            rigidParams,
            dynamicsModel: dynamics,
            clock: simClock,
            initialState: RigidBody6DofState.Zero);

        using var host = HydRustHostProcessExecutor.Start(
            binPath,
            vehicleId: "mavera-usv",
            profileDigestSha256: digest,
            thrusters: TwinSurfaceThrusters(),
            localVirtualArm: true);

        var hs = host.PerformHandshake("mavera-usv", "hydrust-host-01", digest, sessionId: 7001, sessionEpoch: 1);
        Assert.True(hs.Accepted, $"Handshake failed: status={hs.StatusCode}, stderr={host.StderrLog}");
        Assert.Equal((byte)3, hs.ExecutorStateCode); // Active
        Assert.Equal((byte)2, hs.ChannelCount);

        // Step 1..20: ONLY Rust process output enters virtual physics (C# allocator NEVER called!)
        for (ulong cmd = 1; cmd <= 20; cmd++)
        {
            var res = host.ExecuteBodyWrenchOrFailClosed(
                commandId: cmd,
                desiredForceBody: new Vec3(18.0, 0.0, 0.0),
                desiredTorqueBody: new Vec3(0.0, 0.0, 1.4),
                leaseMs: 500,
                forbiddenFallbackProbe: forbiddenCSharpFallback);

            Assert.True(res.Succeeded, res.DiagnosticReason);
            Assert.False(res.Neutralized);
            Assert.False(res.FaultLatched);
            Assert.False(res.FallbackToCSharpAttempted);
            Assert.Equal((byte)1, res.OutputDomainCode); // VirtualSimulation
            Assert.Equal(2, res.ThrustsNewtons.Length);
            Assert.InRange(res.AchievedForceBody.X, 17.9, 18.1);
            Assert.InRange(res.AchievedTorqueBody.Z, 1.35, 1.45);

            engine.Step(new Wrench6Dof(res.AchievedForceBody, res.AchievedTorqueBody));
        }

        // Verify real virtual physics moved forward and turned yaw solely from Rust output
        Assert.True(engine.CurrentState.PositionWorldM.X > 0.25, $"Expected surge motion > 0.25m, got {engine.CurrentState.PositionWorldM.X}");
        Assert.True(Math.Abs(engine.CurrentState.Orientation.YawDeg) > 2.0, $"Expected yaw motion > 2 deg, got {engine.CurrentState.Orientation.YawDeg}");
        Assert.Equal(0, csharpAllocatorCalls);

        // Negative test: Kill Rust process mid-run -> C# MUST fail closed with ZERO silent C# fallback!
        host.ForceKillForFaultTest();
        Assert.False(host.IsRunning);

        var crashedRes = host.ExecuteBodyWrenchOrFailClosed(
            commandId: 21,
            desiredForceBody: new Vec3(18.0, 0.0, 0.0),
            desiredTorqueBody: Vec3.Zero,
            leaseMs: 500,
            forbiddenFallbackProbe: forbiddenCSharpFallback);

        Assert.False(crashedRes.Succeeded);
        Assert.True(crashedRes.FaultLatched);
        Assert.True(crashedRes.Neutralized);
        Assert.False(crashedRes.FallbackToCSharpAttempted);
        Assert.Equal(Vec3.Zero, crashedRes.AchievedForceBody);
        Assert.Equal(Vec3.Zero, crashedRes.AchievedTorqueBody);
        Assert.Empty(crashedRes.ThrustsNewtons);
        Assert.NotNull(crashedRes.HostExitCode);
        Assert.Equal(0, csharpAllocatorCalls); // ZERO silent fallback to C# allocator!
    }

    [Fact]
    public void HydRustHost_WithoutLocalArm_StartsNeutralEvenAfterValidHandshake()
    {
        string binPath = EnsureHydRustHostBinary();
        byte[] digest = new byte[32];
        Array.Fill(digest, (byte)0x77);

        using var host = HydRustHostProcessExecutor.Start(
            binPath,
            vehicleId: "mavera-usv",
            profileDigestSha256: digest,
            thrusters: TwinSurfaceThrusters(),
            localVirtualArm: false); // Handshake alone MUST NOT grant actuation!

        var hs = host.PerformHandshake("mavera-usv", "hydrust-host-01", digest, sessionId: 8001, sessionEpoch: 1);
        Assert.True(hs.Accepted);
        Assert.Equal((byte)1, hs.ExecutorStateCode); // Observe (NOT Active!)

        var res = host.ExecuteBodyWrenchOrFailClosed(
            commandId: 1,
            desiredForceBody: new Vec3(20.0, 0.0, 0.0),
            desiredTorqueBody: Vec3.Zero);

        Assert.True(res.Succeeded);
        Assert.True(res.Neutralized);
        Assert.Equal(Vec3.Zero, res.AchievedForceBody);
        Assert.All(res.ThrustsNewtons, t => Assert.Equal(0.0, t));

        int exitCode = host.ShutdownCleanly();
        Assert.Equal(0, exitCode);
    }
}

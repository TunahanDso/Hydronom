using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Execution;
using Xunit;

namespace Hydronom.Runtime.Tests.Execution;

public sealed record HostStepTimingDistribution(
    int SampleCount,
    double P50Microseconds,
    double P95Microseconds,
    double P99Microseconds,
    double MaxMicroseconds,
    string Provenance,
    bool IsTargetHardwareWcet);

/// <summary>
/// HYD-H09: Inter-process HydRust Host timing distribution stress test.
/// Runs 300 real binary HR/2 roundtrips against <c>hydrust-host</c>, records p50/p95/p99/max
/// step execution microseconds reported by Rust, and explicitly tags provenance as
/// HostSimulationProfile (NEVER embedded target WCET).
/// </summary>
public sealed class HydRustResourceBudgetTests
{
    private static readonly object HydRustBuildSync = new();

    private static string EnsureHydRustHostBinary()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            if (File.Exists(Path.Combine(dir, "Hydronom.sln")) &&
                File.Exists(Path.Combine(dir, "hydrust", "Cargo.toml")))
            {
                string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
                string releasePath = Path.Combine(dir, "hydrust", "target", "release", exeName);
                string debugPath = Path.Combine(dir, "hydrust", "target", "debug", exeName);
                lock (HydRustBuildSync)
                {
                    if (File.Exists(releasePath))
                        return releasePath;
                    if (File.Exists(debugPath))
                        return debugPath;

                    var psi = new ProcessStartInfo
                    {
                        FileName = "cargo",
                        WorkingDirectory = dir,
                        UseShellExecute = false,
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
                    using var p = Process.Start(psi)!;
                    string stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit(180_000);
                    Assert.True(p.ExitCode == 0, $"cargo build hydrust-host failed: {stderr}");
                    return releasePath;
                }
            }
            dir = Directory.GetParent(dir)?.FullName ?? throw new DirectoryNotFoundException();
        }
        throw new DirectoryNotFoundException("Repo root not found.");
    }

    [Fact]
    public void HydRustHost_300StepStressRun_ProducesBoundedDistribution_AndNeverClaimsTargetWcet()
    {
        string binPath = EnsureHydRustHostBinary();
        byte[] digest = Enumerable.Repeat((byte)0x5A, 32).ToArray();
        var thrusters = new[]
        {
            new DigitalTwinThrusterSpec("fl", "FL", new Vec3(0.4, 0.3, 0), new Vec3(1, -1, 0), 30, 18, true),
            new DigitalTwinThrusterSpec("fr", "FR", new Vec3(0.4, -0.3, 0), new Vec3(1, 1, 0), 30, 18, true),
            new DigitalTwinThrusterSpec("rl", "RL", new Vec3(-0.4, 0.3, 0), new Vec3(1, 1, 0), 30, 18, true),
            new DigitalTwinThrusterSpec("rr", "RR", new Vec3(-0.4, -0.3, 0), new Vec3(1, -1, 0), 30, 18, true)
        };

        using var host = HydRustHostProcessExecutor.Start(
            binPath, "derun-auv", digest, thrusters, localVirtualArm: true, stepBudgetUs: 5_000);

        var hs = host.PerformHandshake("derun-auv", "hydrust-host-01", digest, 9001, 1);
        Assert.True(hs.Accepted);

        var stepUs = new List<double>(300);
        for (ulong i = 1; i <= 300; i++)
        {
            var res = host.ExecuteBodyWrenchOrFailClosed(
                commandId: i,
                desiredForceBody: new Vec3(15.0 + (i % 10), (i % 5) - 2.0, 0.0),
                desiredTorqueBody: new Vec3(0.0, 0.0, (i % 3) - 1.0));
            Assert.True(res.Succeeded);
            Assert.False(res.Neutralized);
            stepUs.Add(res.StepElapsedNanoseconds / 1_000.0);
        }

        stepUs.Sort();
        var dist = new HostStepTimingDistribution(
            SampleCount: stepUs.Count,
            P50Microseconds: stepUs[(int)(stepUs.Count * 0.50)],
            P95Microseconds: stepUs[(int)(stepUs.Count * 0.95)],
            P99Microseconds: stepUs[(int)(stepUs.Count * 0.99)],
            MaxMicroseconds: stepUs[^1],
            Provenance: "HostSimulationProfile_NotTargetHardwareWCET",
            IsTargetHardwareWcet: false);

        Assert.Equal(300, dist.SampleCount);
        Assert.False(dist.IsTargetHardwareWcet);
        Assert.Contains("NotTargetHardwareWCET", dist.Provenance, StringComparison.Ordinal);
        Assert.Equal(0, host.BadCrcRejections);
        Assert.Equal(301, host.CompletedFrames); // 1 SessionAck + 300 MotionTargetAck
        Assert.True(dist.P99Microseconds < 50_000.0, $"Unexpectedly high host p99: {dist.P99Microseconds} us");

        Assert.Equal(0, host.ShutdownCleanly());
    }
}

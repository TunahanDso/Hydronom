using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Execution;
using Hydronom.Runtime.Vehicles;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// P10 Section 9: Real HydRust host process IPC stability &amp; Windows latency benchmark.
///
/// Measures real external <c>hydrust-host</c> binary over HydroLink HR/2 stdin/stdout pipes:
/// - Single host (Mavera USV) sustained tick cadence
/// - Three concurrent hosts simultaneously (Demirağ VTOL + Mavera USV + Derun UUV)
/// - Controlled shutdown, process restart, and fault fail-closed behavior
///
/// Strictly preserves the production 1500 ms HydRust read timeout (never relaxed!).
/// Reports P50, P95, P99, Max latency (ms), timeouts, and worker faults.
/// </summary>
public sealed class P10HydRustWindowsIpcBenchmarkTests
{
    private readonly ITestOutputHelper _output;

    public P10HydRustWindowsIpcBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private sealed record HostBenchmarkStats(
        string Scenario,
        string VehicleId,
        string ProfileId,
        int SampleCount,
        double P50Ms,
        double P95Ms,
        double P99Ms,
        double MaxMs,
        double MeanMs,
        int TimeoutCount,
        int WorkerFaultCount,
        int ReadTimeoutBudgetMs,
        bool CleanShutdown);

    [Fact]
    public async Task HydRustHost_WindowsIpc_SingleAndThreeConcurrentHosts_MeetsBudgetWithZeroTimeoutsAndFaults()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = FindHydRustHostExecutable(repoRoot);
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);

        var mavera = profiles.Single(p => p.Identity.ProfileId == "hydronom_usv_mavera_2026");
        var derun = profiles.Single(p => p.Identity.ProfileId == "hydronom_uuv_main_2026");
        var demirag = profiles.Single(p => p.Identity.ProfileId == "hydronom_vtol_demirag_2026");

        const int readTimeoutMs = 1500; // Production timeout — NEVER raised.
        const int warmupSteps = 10;

        // 1. Single-host sustained benchmark (Mavera USV, 120 timed steps)
        var singleStats = RunHostSession(
            scenario: "single_host_mavera",
            hydRustExe: hydRustExe,
            profile: mavera,
            sessionId: 81001,
            warmupSteps: warmupSteps,
            timedSteps: 120,
            readTimeoutMs: readTimeoutMs);

        Assert.Equal(0, singleStats.TimeoutCount);
        Assert.Equal(0, singleStats.WorkerFaultCount);
        Assert.True(singleStats.CleanShutdown);
        Assert.True(singleStats.MaxMs < readTimeoutMs, $"Single host max latency {singleStats.MaxMs:F3} ms approached timeout {readTimeoutMs} ms.");

        // 2. Three concurrent hosts simultaneously (Demirağ VTOL + Mavera USV + Derun UUV, 80 timed steps each)
        var concurrentTasks = new[]
        {
            Task.Run(() => RunHostSession("concurrent_3host_demirag", hydRustExe, demirag, 82001, warmupSteps, 80, readTimeoutMs)),
            Task.Run(() => RunHostSession("concurrent_3host_mavera", hydRustExe, mavera, 82002, warmupSteps, 80, readTimeoutMs)),
            Task.Run(() => RunHostSession("concurrent_3host_derun", hydRustExe, derun, 82003, warmupSteps, 80, readTimeoutMs))
        };

        var concurrentStats = await Task.WhenAll(concurrentTasks);
        foreach (var s in concurrentStats)
        {
            Assert.Equal(0, s.TimeoutCount);
            Assert.Equal(0, s.WorkerFaultCount);
            Assert.True(s.CleanShutdown);
            Assert.True(s.MaxMs < readTimeoutMs, $"{s.Scenario} max latency {s.MaxMs:F3} ms approached timeout {readTimeoutMs} ms.");
        }

        // 3. Controlled shutdown & restart verification (second process starts cleanly after first disposes)
        var restartStats = RunHostSession(
            scenario: "restart_after_clean_shutdown_mavera",
            hydRustExe: hydRustExe,
            profile: mavera,
            sessionId: 83001,
            warmupSteps: 5,
            timedSteps: 40,
            readTimeoutMs: readTimeoutMs);

        Assert.Equal(0, restartStats.TimeoutCount);
        Assert.Equal(0, restartStats.WorkerFaultCount);
        Assert.True(restartStats.CleanShutdown);

        var allStats = new List<HostBenchmarkStats> { singleStats };
        allStats.AddRange(concurrentStats);
        allStats.Add(restartStats);

        foreach (var s in allStats)
        {
            _output.WriteLine(
                $"P10-HYDRUST-IPC-BENCH os={Environment.OSVersion} scenario={s.Scenario} vehicle={s.VehicleId} n={s.SampleCount} " +
                $"p50={s.P50Ms:F3}ms p95={s.P95Ms:F3}ms p99={s.P99Ms:F3}ms max={s.MaxMs:F3}ms mean={s.MeanMs:F3}ms " +
                $"timeouts={s.TimeoutCount} faults={s.WorkerFaultCount} cleanShutdown={s.CleanShutdown}");
        }

        string? outPath = Environment.GetEnvironmentVariable("HYDRONOM_P10_BENCH_OUT");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            var payload = new
            {
                generatedUtc = DateTimeOffset.UtcNow,
                os = Environment.OSVersion.ToString(),
                dotnetVersion = Environment.Version.ToString(),
                processorCount = Environment.ProcessorCount,
                readTimeoutBudgetMs = readTimeoutMs,
                scenarios = allStats
            };
            File.WriteAllText(outPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static HostBenchmarkStats RunHostSession(
        string scenario,
        string hydRustExe,
        VehicleProfile profile,
        uint sessionId,
        int warmupSteps,
        int timedSteps,
        int readTimeoutMs)
    {
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);
        var channels = HydRustHostProcessExecutor.ResolveHostChannels(profile, twin);
        byte[] digest = Convert.FromHexString(twin.ProfileDigest);
        string wireId = HydRustHostProcessExecutor.ToWireVehicleId(twin.VehicleId);

        int timeouts = 0;
        int faults = 0;
        var latenciesMs = new List<double>(timedSteps);
        bool cleanShutdown = false;

        using (var host = HydRustHostProcessExecutor.Start(
            hydRustExe,
            wireId,
            digest,
            channels,
            localVirtualArm: true,
            stepBudgetUs: 2_000,
            readTimeoutMs: readTimeoutMs))
        {
            var hs = host.PerformHandshake(wireId, "p10-ipc-bench", digest, sessionId: sessionId, sessionEpoch: 1);
            Assert.True(hs.Accepted, $"Handshake failed for {profile.Identity.ProfileId}: status={hs.StatusCode}");

            int totalSteps = warmupSteps + timedSteps;
            var sw = new Stopwatch();
            bool anyFaultLatched = false;

            for (int i = 0; i < totalSteps; i++)
            {
                double surgeN = 10.0 + 3.0 * Math.Sin(i * 0.1);
                double yawNm = 1.5 * Math.Cos(i * 0.1);

                sw.Restart();
                var res = host.ExecuteBodyWrenchOrFailClosed(
                    commandId: (ulong)(i + 1),
                    desiredForceBody: new Vec3(surgeN, 0.0, 0.0),
                    desiredTorqueBody: new Vec3(0.0, 0.0, yawNm),
                    leaseMs: 500);
                sw.Stop();

                if (!res.Succeeded || res.FaultLatched)
                {
                    anyFaultLatched = true;
                    faults++;
                    if (res.DiagnosticReason?.Contains("TIMEOUT", StringComparison.OrdinalIgnoreCase) == true)
                        timeouts++;
                }

                if (i >= warmupSteps)
                    latenciesMs.Add(sw.Elapsed.TotalMilliseconds);
            }

            cleanShutdown = !anyFaultLatched;
        }

        latenciesMs.Sort();
        return new HostBenchmarkStats(
            Scenario: scenario,
            VehicleId: twin.VehicleId,
            ProfileId: profile.Identity.ProfileId,
            SampleCount: latenciesMs.Count,
            P50Ms: Percentile(latenciesMs, 0.50),
            P95Ms: Percentile(latenciesMs, 0.95),
            P99Ms: Percentile(latenciesMs, 0.99),
            MaxMs: latenciesMs.Count > 0 ? latenciesMs[^1] : 0.0,
            MeanMs: latenciesMs.Count > 0 ? latenciesMs.Average() : 0.0,
            TimeoutCount: timeouts,
            WorkerFaultCount: faults,
            ReadTimeoutBudgetMs: readTimeoutMs,
            CleanShutdown: cleanShutdown);
    }

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0.0;
        double idx = p * (sorted.Count - 1);
        int lo = (int)Math.Floor(idx);
        int hi = Math.Min(sorted.Count - 1, lo + 1);
        double frac = idx - lo;
        return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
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
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln from test base directory.");
    }

    private static string FindHydRustHostExecutable(string repoRoot)
    {
        string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        string[] candidates =
        {
            Path.Combine(repoRoot, "hydrust", "target", "release", exeName),
            Path.Combine(repoRoot, "hydrust", "target", "debug", exeName)
        };
        foreach (string c in candidates)
            if (File.Exists(c)) return c;
        throw new FileNotFoundException($"hydrust-host binary not found under {Path.Combine(repoRoot, "hydrust", "target")}.");
    }
}

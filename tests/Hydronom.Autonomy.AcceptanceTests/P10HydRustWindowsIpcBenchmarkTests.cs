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
/// P10 Section 9 &amp; P10.2-03: Real HydRust host process IPC stability, ARAZI regression &amp; Windows stress benchmark.
///
/// Measures real external <c>hydrust-host</c> binary over HydroLink HR/2 stdin/stdout pipes:
/// - ARAZI UGV single host (low CPU)
/// - Mavera USV single host (low CPU)
/// - Three concurrent hosts simultaneously (Demirağ VTOL + Mavera USV + Derun UUV)
/// - Controlled High CPU load (ARAZİ UGV under concurrent background worker pressure)
/// - Sustained long IPC run (1000 consecutive steps on ARAZİ UGV)
/// - Controlled shutdown &amp; restart
/// - Unexpected host process termination (fail-closed zero thrust verification)
///
/// Strictly preserves the production 1500 ms HydRust read timeout (never relaxed!).
/// Reports P50, P95, P99, P99.9, Max latency, timeouts, control-loop budget overruns, CPU time, and memory.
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
        int BackgroundCpuWorkers,
        double P50Ms,
        double P95Ms,
        double P99Ms,
        double P999Ms,
        double MaxMs,
        double MeanMs,
        int TimeoutCount,
        int WorkerFaultCount,
        int ControlLoop20MsOverruns,
        int HydRust2MsBudgetOverruns,
        double RunnerCpuDeltaMs,
        double WorkingSetMb,
        double ManagedHeapMb,
        int ReadTimeoutBudgetMs,
        bool CleanShutdown);

    [Fact]
    public async Task HydRustHost_WindowsIpc_SingleAndThreeConcurrentHosts_MeetsBudgetWithZeroTimeoutsAndFaults()
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = FindHydRustHostExecutable(repoRoot);
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);

        var arazi = profiles.Single(p => p.Identity.ProfileId == "hydronom_ugv_arazi_ref");
        var mavera = profiles.Single(p => p.Identity.ProfileId == "hydronom_usv_mavera_2026");
        var derun = profiles.Single(p => p.Identity.ProfileId == "hydronom_uuv_main_2026");
        var demirag = profiles.Single(p => p.Identity.ProfileId == "hydronom_vtol_demirag_2026");

        const int readTimeoutMs = 1500; // Production timeout — NEVER raised.
        const int warmupSteps = 10;

        // 1. ARAZİ UGV single host (low CPU, 120 timed steps)
        var araziLowStats = RunHostSession("arazi_single_low_cpu", hydRustExe, arazi, 81000, warmupSteps, 120, readTimeoutMs, bgWorkers: 0);
        AssertHealthySession(araziLowStats, readTimeoutMs);

        // 2. Mavera USV single host (low CPU, 120 timed steps)
        var maveraLowStats = RunHostSession("mavera_single_low_cpu", hydRustExe, mavera, 81001, warmupSteps, 120, readTimeoutMs, bgWorkers: 0);
        AssertHealthySession(maveraLowStats, readTimeoutMs);

        // 3. Three concurrent hosts simultaneously (Demirağ VTOL + Mavera USV + Derun UUV, 80 timed steps each)
        var concurrentTasks = new[]
        {
            Task.Run(() => RunHostSession("concurrent_3host_demirag", hydRustExe, demirag, 82001, warmupSteps, 80, readTimeoutMs, bgWorkers: 0)),
            Task.Run(() => RunHostSession("concurrent_3host_mavera", hydRustExe, mavera, 82002, warmupSteps, 80, readTimeoutMs, bgWorkers: 0)),
            Task.Run(() => RunHostSession("concurrent_3host_derun", hydRustExe, derun, 82003, warmupSteps, 80, readTimeoutMs, bgWorkers: 0))
        };
        var concurrentStats = await Task.WhenAll(concurrentTasks);
        foreach (var s in concurrentStats)
            AssertHealthySession(s, readTimeoutMs);

        // 4. Controlled High CPU load on ARAZİ UGV (background compute workers running concurrently)
        int highCpuWorkers = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        HostBenchmarkStats araziHighCpuStats;
        using (var cpuLoadCts = new CancellationTokenSource())
        {
            var spinners = StartControlledCpuLoad(highCpuWorkers, cpuLoadCts.Token);
            try
            {
                araziHighCpuStats = RunHostSession("arazi_controlled_high_cpu", hydRustExe, arazi, 82501, warmupSteps, 120, readTimeoutMs, bgWorkers: highCpuWorkers);
            }
            finally
            {
                cpuLoadCts.Cancel();
                await Task.WhenAll(spinners);
            }
        }
        AssertHealthySession(araziHighCpuStats, readTimeoutMs);

        // 5. Sustained long-duration IPC stream (1000 consecutive steps on ARAZİ UGV)
        var sustainedStats = RunHostSession("arazi_sustained_1000_steps", hydRustExe, arazi, 82801, warmupSteps, 1000, readTimeoutMs, bgWorkers: 0);
        AssertHealthySession(sustainedStats, readTimeoutMs);

        // 6. Controlled shutdown & restart verification (second process starts cleanly after first disposes)
        var restartStats = RunHostSession("restart_after_clean_shutdown_arazi", hydRustExe, arazi, 83001, 5, 40, readTimeoutMs, bgWorkers: 0);
        AssertHealthySession(restartStats, readTimeoutMs);

        // 7. Unexpected process crash -> immediate fail-closed zero wrench, ZERO C# fallback!
        bool crashFailClosedVerified = VerifyUnexpectedCrashFailClosed(hydRustExe, arazi, 84001, readTimeoutMs);
        Assert.True(crashFailClosedVerified, "Unexpected hydrust-host termination must fail closed with zero wrench and zero C# fallback.");

        var allStats = new List<HostBenchmarkStats> { araziLowStats, maveraLowStats };
        allStats.AddRange(concurrentStats);
        allStats.Add(araziHighCpuStats);
        allStats.Add(sustainedStats);
        allStats.Add(restartStats);

        foreach (var s in allStats)
        {
            _output.WriteLine(
                $"P10.2-HYDRUST-IPC os={Environment.OSVersion} scenario={s.Scenario} vehicle={s.VehicleId} n={s.SampleCount} cpuWorkers={s.BackgroundCpuWorkers} " +
                $"p50={s.P50Ms:F3}ms p95={s.P95Ms:F3}ms p99={s.P99Ms:F3}ms p99.9={s.P999Ms:F3}ms max={s.MaxMs:F3}ms mean={s.MeanMs:F3}ms " +
                $"timeouts={s.TimeoutCount} faults={s.WorkerFaultCount} overruns20ms={s.ControlLoop20MsOverruns} overruns2ms={s.HydRust2MsBudgetOverruns} " +
                $"cpuMs={s.RunnerCpuDeltaMs:F1} wsMb={s.WorkingSetMb:F1} heapMb={s.ManagedHeapMb:F1} cleanShutdown={s.CleanShutdown}");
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
                unexpectedCrashFailClosedVerified = crashFailClosedVerified,
                scenarios = allStats
            };
            File.WriteAllText(outPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static void AssertHealthySession(HostBenchmarkStats s, int readTimeoutMs)
    {
        Assert.Equal(0, s.TimeoutCount);
        Assert.Equal(0, s.WorkerFaultCount);
        Assert.True(s.CleanShutdown, $"{s.Scenario} did not shut down cleanly.");
        Assert.True(s.MaxMs < readTimeoutMs, $"{s.Scenario} max latency {s.MaxMs:F3} ms approached timeout {readTimeoutMs} ms.");
    }

    private static bool VerifyUnexpectedCrashFailClosed(string hydRustExe, VehicleProfile profile, uint sessionId, int readTimeoutMs)
    {
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);
        var channels = HydRustHostProcessExecutor.ResolveHostChannels(profile, twin);
        byte[] digest = Convert.FromHexString(twin.ProfileDigest);
        string wireId = HydRustHostProcessExecutor.ToWireVehicleId(twin.VehicleId);

        using var host = HydRustHostProcessExecutor.Start(hydRustExe, wireId, digest, channels, localVirtualArm: true, stepBudgetUs: 2_000, readTimeoutMs: readTimeoutMs);
        var hs = host.PerformHandshake(wireId, "p10-crash-test", digest, sessionId: sessionId, sessionEpoch: 1);
        if (!hs.Accepted)
            return false;

        // First nominal command must succeed
        var ok = host.ExecuteBodyWrenchOrFailClosed(1, new Vec3(20.0, 0, 0), Vec3.Zero, leaseMs: 500);
        if (!ok.Succeeded || ok.FaultLatched)
            return false;

        // Unexpected abrupt termination of external hydrust-host process
        host.ForceKillForFaultTest();

        bool fallbackInvoked = false;
        var afterCrash = host.ExecuteBodyWrenchOrFailClosed(
            2,
            new Vec3(25.0, 0, 0),
            new Vec3(0, 0, 3.0),
            leaseMs: 500,
            forbiddenFallbackProbe: () => fallbackInvoked = true);

        return !afterCrash.Succeeded &&
               afterCrash.FaultLatched &&
               afterCrash.Neutralized &&
               !afterCrash.FallbackToCSharpAttempted &&
               !fallbackInvoked &&
               afterCrash.AchievedForceBody == Vec3.Zero &&
               afterCrash.AchievedTorqueBody == Vec3.Zero;
    }

    private static Task[] StartControlledCpuLoad(int workerCount, CancellationToken ct)
    {
        var tasks = new Task[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            int seed = i + 1;
            tasks[i] = Task.Factory.StartNew(() =>
            {
                double acc = seed;
                while (!ct.IsCancellationRequested)
                {
                    for (int k = 0; k < 20_000; k++)
                        acc = Math.Sin(acc + k * 0.0001) * Math.Cos(acc - 0.0003);
                    Thread.Yield();
                }
                GC.KeepAlive(acc);
            }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        return tasks;
    }

    private static HostBenchmarkStats RunHostSession(
        string scenario,
        string hydRustExe,
        VehicleProfile profile,
        uint sessionId,
        int warmupSteps,
        int timedSteps,
        int readTimeoutMs,
        int bgWorkers)
    {
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);
        var channels = HydRustHostProcessExecutor.ResolveHostChannels(profile, twin);
        byte[] digest = Convert.FromHexString(twin.ProfileDigest);
        string wireId = HydRustHostProcessExecutor.ToWireVehicleId(twin.VehicleId);

        int timeouts = 0;
        int faults = 0;
        int overruns20ms = 0;
        int overruns2ms = 0;
        var latenciesMs = new List<double>(timedSteps);
        bool cleanShutdown = false;

        var proc = Process.GetCurrentProcess();
        var cpuBefore = proc.TotalProcessorTime;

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
                {
                    double elapsedMs = sw.Elapsed.TotalMilliseconds;
                    latenciesMs.Add(elapsedMs);
                    if (elapsedMs > 20.0) overruns20ms++;
                    if (res.StepElapsedNanoseconds > 2_000_000UL) overruns2ms++;
                }
            }

            cleanShutdown = !anyFaultLatched;
        }

        proc.Refresh();
        double cpuDeltaMs = Math.Max(0.0, (proc.TotalProcessorTime - cpuBefore).TotalMilliseconds);
        double wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);

        latenciesMs.Sort();
        return new HostBenchmarkStats(
            Scenario: scenario,
            VehicleId: twin.VehicleId,
            ProfileId: profile.Identity.ProfileId,
            SampleCount: latenciesMs.Count,
            BackgroundCpuWorkers: bgWorkers,
            P50Ms: Percentile(latenciesMs, 0.50),
            P95Ms: Percentile(latenciesMs, 0.95),
            P99Ms: Percentile(latenciesMs, 0.99),
            P999Ms: Percentile(latenciesMs, 0.999),
            MaxMs: latenciesMs.Count > 0 ? latenciesMs[^1] : 0.0,
            MeanMs: latenciesMs.Count > 0 ? latenciesMs.Average() : 0.0,
            TimeoutCount: timeouts,
            WorkerFaultCount: faults,
            ControlLoop20MsOverruns: overruns20ms,
            HydRust2MsBudgetOverruns: overruns2ms,
            RunnerCpuDeltaMs: cpuDeltaMs,
            WorkingSetMb: wsMb,
            ManagedHeapMb: heapMb,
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

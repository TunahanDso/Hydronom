using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// Isolated SIL timing scenarios required by ATLAS P07 completion.
/// Records wall-step latency percentiles; does not raise HydRust timeouts.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class P07IsolatedSilTimingTests
{
    private readonly ITestOutputHelper _output;

    public P07IsolatedSilTimingTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task IsolatedSil_LowCpu_SingleHost_ReportsLatencyPercentiles()
    {
        var sample = await MeasureHostAsync("low-cpu-single", cpuWorkers: 0, ticks: 80);
        WriteSample(sample);
        Assert.True(sample.Count >= 70, "Low-CPU SIL run produced too few timed ticks.");
        Assert.True(sample.MaxMs < 1500, "A tick waited on the HydRust read timeout budget.");
    }

    [Fact]
    public async Task IsolatedSil_HighCpu_SingleHost_ReportsLatencyPercentiles()
    {
        var sample = await MeasureHostAsync("high-cpu-single", cpuWorkers: Math.Max(4, Environment.ProcessorCount * 2), ticks: 80);
        WriteSample(sample);
        Assert.True(sample.Count >= 70, "High-CPU SIL run produced too few timed ticks.");
        Assert.True(sample.MaxMs < 1500, "Busy thread-pool load still hit the HydRust read timeout.");
    }

    [Fact]
    public async Task IsolatedSil_ThreeConcurrentHosts_ReportsLatencyPercentiles()
    {
        var tasks = new[]
        {
            MeasureHostAsync("triple-a", cpuWorkers: 0, ticks: 40),
            MeasureHostAsync("triple-b", cpuWorkers: 0, ticks: 40),
            MeasureHostAsync("triple-c", cpuWorkers: 0, ticks: 40)
        };
        var samples = await Task.WhenAll(tasks);
        foreach (var sample in samples)
        {
            WriteSample(sample);
            Assert.True(sample.Count >= 30);
            Assert.True(sample.MaxMs < 1500);
        }
    }

    [Fact]
    public async Task IsolatedSil_ProcessRestart_And_ControlledShutdown_Succeed()
    {
        string repoRoot = FindRepoRoot();
        string hydRust = HydRustHostBinaryResolver.ResolveOrBuild(repoRoot);
        await using (var host = await StartHostAsync(repoRoot, hydRust, "restart-1"))
        {
            host.CommandServer.TryArmDirect();
            for (int i = 0; i < 8; i++)
                await host.StepOnceAsync();
        }

        await using (var host = await StartHostAsync(repoRoot, hydRust, "restart-2"))
        {
            host.CommandServer.TryArmDirect();
            var step = await host.StepOnceAsync();
            Assert.NotNull(step);
        }
    }

    [Fact]
    public async Task IsolatedSil_HydRustDisconnect_FailsClosedWithoutRaisingTimeout()
    {
        string repoRoot = FindRepoRoot();
        string hydRust = HydRustHostBinaryResolver.ResolveOrBuild(repoRoot);
        await using var host = await StartHostAsync(repoRoot, hydRust, "disconnect");
        host.CommandServer.TryArmDirect();
        for (int i = 0; i < 6; i++)
            await host.StepOnceAsync();

        Assert.True(host.ExternalHydRustHostPid is > 0, "HydRust host PID must be visible before disconnect.");
        using (var hydRustProc = Process.GetProcessById(host.ExternalHydRustHostPid!.Value))
        {
            hydRustProc.Kill(entireProcessTree: true);
            hydRustProc.WaitForExit(3_000);
        }
        var after = await host.StepOnceAsync();
        Assert.True(after.ForceBody.Length < 1e-6, "HydRust disconnect must fail closed to zero wrench.");
    }

    private async Task<LatencySample> MeasureHostAsync(string label, int cpuWorkers, int ticks)
    {
        string repoRoot = FindRepoRoot();
        string hydRust = HydRustHostBinaryResolver.ResolveOrBuild(repoRoot);
        using var busy = StartCpuLoad(cpuWorkers);
        await using var host = await StartHostAsync(repoRoot, hydRust, label);
        host.CommandServer.TryArmDirect();
        host.Tasks.SetTask(TaskDefinition.GoTo("p07-sil", new Vec3(8.0, 0.0, 0.0)));

        for (int i = 0; i < 8; i++)
            await host.StepOnceAsync();

        var times = new List<double>(ticks);
        for (int i = 0; i < ticks; i++)
        {
            var sw = Stopwatch.StartNew();
            await host.StepOnceAsync();
            sw.Stop();
            times.Add(sw.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        return new LatencySample(
            label,
            times.Count,
            Percentile(times, 0.50),
            Percentile(times, 0.95),
            Percentile(times, 0.99),
            times[^1],
            cpuWorkers,
            1337);
    }

    private void WriteSample(LatencySample sample)
    {
        string line = string.Format(
            CultureInfo.InvariantCulture,
            "P07-SIL {0} n={1} p50={2:F3}ms p95={3:F3}ms p99={4:F3}ms max={5:F3}ms cpuWorkers={6} seed={7}",
            sample.Label, sample.Count, sample.P50Ms, sample.P95Ms, sample.P99Ms, sample.MaxMs, sample.CpuWorkers, sample.Seed);
        _output.WriteLine(line);
        Console.WriteLine(line);
    }

    private static async Task<RuntimeAutonomyHost> StartHostAsync(string repoRoot, string hydRust, string vehicleSuffix)
    {
        var values = new Dictionary<string, string?>
        {
            ["Simulation:Mode"] = "Sim",
            ["Simulation:AllowExternalPoseOverride"] = "false",
            ["SensorSource:Type"] = "None",
            ["VehicleProfile:Enabled"] = "true",
            ["VehicleProfile:ProfilesRoot"] = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles"),
            ["VehicleProfile:ProfileId"] = "hydronom_usv_mavera_2026",
            ["VehicleProfile:VehicleId"] = "p07-" + vehicleSuffix,
            ["VehicleProfile:SensorSource"] = "Profile",
            ["Execution:HydRustHost:Enabled"] = "true",
            ["Execution:HydRustHost:ExecutablePath"] = hydRust,
            ["Execution:HydRustHost:ExecutorId"] = "p07-sil",
            ["Execution:HydRustHost:LocalVirtualArm"] = "true",
            ["Execution:HydRustHost:ReadTimeoutMs"] = "1500",
            ["Runtime:TickMs"] = "20",
            ["Runtime:UseSyntheticStateWhenNoExternal"] = "true",
            ["Runtime:TelemetrySummary:Enabled"] = "false",
            ["Runtime:TelemetrySummary:RandomSeed"] = "1337",
            ["MotorController:Type"] = "Mock",
            ["AI:Provider"] = "disabled"
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var host = new RuntimeAutonomyHost(
            config,
            timeSource: new DeterministicSimulationClock(DateTime.UtcNow, TimeSpan.FromMilliseconds(20)),
            baseDirectory: repoRoot,
            startNetworkServers: false);
        await host.InitializeAsync();
        return host;
    }

    private static CpuLoad StartCpuLoad(int workers)
    {
        var cts = new CancellationTokenSource();
        var threads = new Thread[Math.Max(0, workers)];
        for (int i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(() =>
            {
                double x = 1.0001;
                while (!cts.IsCancellationRequested)
                    x = Math.Sqrt(x) * 1.0000001 + 0.0000001;
            })
            { IsBackground = true, Name = "p07-cpu-load" };
            threads[i].Start();
        }
        return new CpuLoad(cts, threads);
    }

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return double.NaN;
        double idx = (sorted.Count - 1) * p;
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        if (lo == hi) return sorted[lo];
        double w = idx - lo;
        return sorted[lo] * (1 - w) + sorted[hi] * w;
    }

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            if (File.Exists(Path.Combine(dir, "Hydronom.sln")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName ?? throw new DirectoryNotFoundException();
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    private sealed record LatencySample(string Label, int Count, double P50Ms, double P95Ms, double P99Ms, double MaxMs, int CpuWorkers, int Seed);

    private sealed class CpuLoad : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        private readonly Thread[] _threads;
        public CpuLoad(CancellationTokenSource cts, Thread[] threads)
        {
            _cts = cts;
            _threads = threads;
        }
        public void Dispose()
        {
            _cts.Cancel();
            foreach (var thread in _threads)
                thread.Join(500);
            _cts.Dispose();
        }
    }
}

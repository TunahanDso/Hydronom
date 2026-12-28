using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Runtime.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

[Collection("RuntimeAutonomyHost")]
public sealed class RuntimePerformanceProfileTests
{
    private readonly ITestOutputHelper _output;

    public RuntimePerformanceProfileTests(ITestOutputHelper output) => _output = output;

    private sealed class GcAllocListener : EventListener
    {
        public readonly ConcurrentDictionary<string, (long Count, long Bytes, long LohCount)> ByType = new(StringComparer.Ordinal);
        public long Gen0Events, Gen1Events, Gen2Events;
        public readonly ConcurrentDictionary<string, long> GcReasons = new(StringComparer.Ordinal);

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "Microsoft-Windows-DotNETRuntime")
            {
                // GCKeyword (0x1) + GCHeapAndTypeNames / AllocationTick (0x80000) -> Verbose gets AllocationTick!
                EnableEvents(eventSource, EventLevel.Verbose, (EventKeywords)(0x1 | 0x80000));
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName == "GCAllocationTick_V4" || e.EventName == "GCAllocationTick_V3" || e.EventName == "GCAllocationTick_V2")
            {
                long amount = 0;
                int kind = 0;
                string typeName = "unknown";
                if (e.PayloadNames is not null && e.Payload is not null)
                {
                    for (int i = 0; i < e.PayloadNames.Count && i < e.Payload.Count; i++)
                    {
                        string n = e.PayloadNames[i];
                        if (n == "AllocationAmount64" && e.Payload[i] is ulong u64) amount = (long)u64;
                        else if (n == "AllocationAmount" && amount == 0 && e.Payload[i] is uint u32) amount = u32;
                        else if (n == "AllocationKind" && e.Payload[i] is uint k) kind = (int)k;
                        else if (n == "TypeName" && e.Payload[i] is string s) typeName = s;
                    }
                }
                ByType.AddOrUpdate(
                    typeName,
                    _ => (1, amount, kind == 1 ? 1 : 0),
                    (_, cur) => (cur.Count + 1, cur.Bytes + amount, cur.LohCount + (kind == 1 ? 1 : 0)));
            }
            else if (e.EventName == "GCStart_V2" || e.EventName == "GCStart_V1")
            {
                int depth = -1;
                string reason = "unknown";
                if (e.PayloadNames is not null && e.Payload is not null)
                {
                    for (int i = 0; i < e.PayloadNames.Count && i < e.Payload.Count; i++)
                    {
                        if (e.PayloadNames[i] == "Depth" && e.Payload[i] is uint d) depth = (int)d;
                        else if (e.PayloadNames[i] == "Reason" && e.Payload[i] is not null) reason = e.Payload[i]!.ToString()!;
                    }
                }
                if (depth == 0) Gen0Events++;
                else if (depth == 1) Gen1Events++;
                else if (depth >= 2) Gen2Events++;
                GcReasons.AddOrUpdate($"gen{depth}:{reason}", 1, (_, c) => c + 1);
            }
        }
    }

    [Fact]
    public async Task Profile_MaveraShadow_AllocationAndGcBreakdown_SeparatingRuntimeFromHarness()
    {
        string repoRoot = FindRepoRoot();
        string runtimeRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime");
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Simulation:Mode"] = "Sim",
                ["Simulation:AllowExternalPoseOverride"] = "false",
                ["SensorSource:Type"] = "None",
                ["VehicleProfile:Enabled"] = "true",
                ["VehicleProfile:ProfilesRoot"] = Path.Combine(runtimeRoot, "Vehicles", "Profiles"),
                ["VehicleProfile:ProfileId"] = "hydronom_usv_mavera_2026",
                ["VehicleProfile:VehicleId"] = "hydronom-usv-mavera-2026",
                ["VehicleProfile:SensorSource"] = "Profile",
                ["ActiveDigitalTwin:Mode"] = "Shadow",
                ["ActiveDigitalTwin:SilEnergyWh"] = "200.0",
                ["ActiveDigitalTwin:RolloutDeadlineMs"] = "200",
                ["ScenarioRuntime:Enabled"] = "false",
                ["MotorController:Type"] = "Mock",
                ["AI:Provider"] = "disabled",
                ["Runtime:TickMs"] = "50",
                ["Runtime:DecisionStateMode"] = "EstimatedOnly",
                ["Runtime:EnforceMissionObservability"] = "true",
                ["Runtime:UseSyntheticStateWhenNoExternal"] = "true",
                ["Runtime:Cognition:Enabled"] = "false",
                ["Runtime:TelemetrySummary:Enabled"] = "true",
                ["Runtime:TelemetrySummary:VehicleId"] = "hydronom-usv-mavera-2026",
                ["Runtime:TelemetrySummary:Every"] = "1",
                ["Runtime:TelemetrySummary:RandomSeed"] = "1337",
                ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = "true"
            })
            .Build();

        var clock = new DeterministicSimulationClock(new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromMilliseconds(50));
        await using var host = new RuntimeAutonomyHost(cfg, clock, runtimeRoot, startNetworkServers: false);
        await host.InitializeAsync();
        host.CommandServer.TryArmDirect();
        host.Tasks.SetTask(new TaskDefinition("GoToPoint", new Vec3(30, 10, 0)));

        // Warmup 20 ticks, then clear any residual Gen2 garbage from earlier tests in the process before measuring
        for (int i = 0; i < 20; i++)
        {
            clock.Step();
            await host.StepOnceAsync();
        }
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

        const int sampleTicks = 200;
        using var listener = new GcAllocListener();
        int g0Before = GC.CollectionCount(0);
        int g1Before = GC.CollectionCount(1);
        int g2Before = GC.CollectionCount(2);
        var pauseBefore = GC.GetTotalPauseDuration();
        long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
        using var proc = Process.GetCurrentProcess();
        var cpuBefore = proc.TotalProcessorTime;
        var times = new double[sampleTicks];
        var sw = new Stopwatch();

        for (int i = 0; i < sampleTicks; i++)
        {
            clock.Step();
            sw.Restart();
            await host.StepOnceAsync();
            sw.Stop();
            times[i] = sw.Elapsed.TotalMilliseconds;
        }

        long allocRuntime = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
        var cpuDelta = proc.TotalProcessorTime - cpuBefore;
        var gcPauseDelta = GC.GetTotalPauseDuration() - pauseBefore;
        int g0 = GC.CollectionCount(0) - g0Before;
        int g1 = GC.CollectionCount(1) - g1Before;
        int g2 = GC.CollectionCount(2) - g2Before;
        proc.Refresh();
        double rssMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        Array.Sort(times);
        double p50 = times[sampleTicks / 2];
        double p95 = times[(int)(sampleTicks * 0.95)];
        double p99 = times[(int)(sampleTicks * 0.99)];

        // Separately measure soak measurement harness overhead (CSV formatting + Refresh + GC.GetTotalMemory)
        long harnessAllocBefore = GC.GetTotalAllocatedBytes(precise: true);
        using var harnessSink = new StringWriter();
        var session = host.DigitalTwinSession!;
        for (int i = 0; i < sampleTicks; i++)
        {
            if (i % 20 == 0) proc.Refresh();
            harnessSink.WriteLine(FormattableString.Invariant(
                $"{i},{i * 50.0:F3},{0.1:F3},{times[i]:F3},{GC.GetTotalMemory(false)},{proc.WorkingSet64},{GC.CollectionCount(0)},{GC.CollectionCount(1)},{GC.CollectionCount(2)},{session.QueueDropCount},{session.WorkerFaultCount}"));
        }
        long allocHarness = GC.GetTotalAllocatedBytes(precise: true) - harnessAllocBefore;
        long totalLohEvents = listener.ByType.Values.Sum(v => v.LohCount);

        _output.WriteLine($"RUNTIME-ONLY ({sampleTicks} ticks): allocPerTick={allocRuntime / (double)sampleTicks:N0} B ({allocRuntime / (double)sampleTicks / 1024.0:F2} KiB/tick), total={allocRuntime / (1024.0 * 1024.0):F2} MiB, LOH={totalLohEvents}");
        _output.WriteLine($"HARNESS-ONLY ({sampleTicks} ticks): allocPerTick={allocHarness / (double)sampleTicks:N0} B ({allocHarness / (double)sampleTicks / 1024.0:F2} KiB/tick), total={allocHarness / 1024.0:F2} KiB");
        _output.WriteLine($"GC: gen0={g0}, gen1={g1}, gen2={g2}, gcPause={gcPauseDelta.TotalMilliseconds:F2} ms | CPU={cpuDelta.TotalMilliseconds:F1} ms | RSS={rssMb:F1} MiB, Heap={heapMb:F2} MiB | p50={p50:F3} ms, p95={p95:F3} ms, p99={p99:F3} ms");
        _output.WriteLine("GC reasons: " + string.Join(", ", listener.GcReasons.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}")));
        _output.WriteLine("TOP ALLOCATING TYPES (sampled at ~100KiB ticks + LOH):");
        foreach (var kv in listener.ByType.OrderByDescending(k => k.Value.Bytes).Take(12))
        {
            _output.WriteLine($"  {kv.Key}: bytes={kv.Value.Bytes:N0}, events={kv.Value.Count}, loh={kv.Value.LohCount}");
        }

        // Regression gates: ZERO LOH allocations, ZERO Gen2 GCs over 200 steady-state ticks, < 400 KiB/tick!
        Assert.Equal(0, totalLohEvents);
        Assert.Equal(0, g2);
        Assert.True(allocRuntime / (double)sampleTicks < 400 * 1024, $"Expected < 400 KiB/tick, got {allocRuntime / (double)sampleTicks / 1024.0:F2} KiB/tick");
        Assert.True(p99 < 50.0);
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
        throw new DirectoryNotFoundException("Hydronom.sln not found.");
    }
}

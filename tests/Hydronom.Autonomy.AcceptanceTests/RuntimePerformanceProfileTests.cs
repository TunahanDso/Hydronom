using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Runtime.Hosting;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using HydronomOps.Gateway.Endpoints;
using HydronomOps.Gateway.Services.Commissioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
        _output.WriteLine("GC reasons: " + string.Join(", ", listener.GcReasons.ToArray().OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}")));
        _output.WriteLine("TOP ALLOCATING TYPES (sampled at ~100KiB ticks + LOH):");
        foreach (var kv in listener.ByType.ToArray().OrderByDescending(k => k.Value.Bytes).Take(12))
        {
            _output.WriteLine($"  {kv.Key}: bytes={kv.Value.Bytes:N0}, events={kv.Value.Count}, loh={kv.Value.LohCount}");
        }

        // Regression gates: ZERO LOH allocations, ZERO Gen2 GCs over 200 steady-state ticks, < 400 KiB/tick!
        Assert.Equal(0, totalLohEvents);
        Assert.Equal(0, g2);
        Assert.True(allocRuntime / (double)sampleTicks < 400 * 1024, $"Expected < 400 KiB/tick, got {allocRuntime / (double)sampleTicks / 1024.0:F2} KiB/tick");
        Assert.True(p99 < 50.0);
    }

    /// <summary>
    /// BENCHMARK PROFILE A — Runtime Only (Onboard Compute Budget):
    /// Real Hydronom Runtime + Real separate OS hydrust-host + HydroLink HR/2 + Sensor Fusion + AI/ADT + Physics.
    /// ZERO GPU renderer, ZERO Studio/Avalonia.
    /// </summary>
    [Fact]
    public async Task ProfileA_RuntimeOnly_MaveraWithHydRustHost_SeparatesOnboardComputeFromRendering()
    {
        string repoRoot = FindRepoRoot();
        string runtimeRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime");
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);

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
                ["Execution:HydRustHost:Enabled"] = "true",
                ["Execution:HydRustHost:ExecutablePath"] = hydRustExe,
                ["Execution:HydRustHost:ExecutorId"] = "hydrust-bench-a",
                ["Execution:HydRustHost:LocalVirtualArm"] = "true",
                ["Execution:HydRustHost:StepBudgetUs"] = "4000",
                ["Execution:HydRustHost:ReadTimeoutMs"] = "2000",
                ["Execution:HydRustHost:SessionId"] = "9601",
                ["Execution:HydRustHost:SessionEpoch"] = "1",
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

        for (int i = 0; i < 20; i++)
        {
            clock.Step();
            await host.StepOnceAsync();
        }
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

        const int ticks = 200;
        int g0Before = GC.CollectionCount(0), g1Before = GC.CollectionCount(1), g2Before = GC.CollectionCount(2);
        var pauseBefore = GC.GetTotalPauseDuration();
        long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
        using var proc = Process.GetCurrentProcess();
        var cpuBefore = proc.TotalProcessorTime;
        var tickMs = new double[ticks];
        var hrStepMs = new double[ticks];
        var sw = new Stopwatch();

        for (int i = 0; i < ticks; i++)
        {
            clock.Step();
            sw.Restart();
            var step = await host.StepOnceAsync();
            sw.Stop();
            tickMs[i] = sw.Elapsed.TotalMilliseconds;
            hrStepMs[i] = (step.ExternalHydRustResult?.StepElapsedNanoseconds ?? 0UL) / 1_000_000.0;
        }

        long allocBytes = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
        double cpuMs = (proc.TotalProcessorTime - cpuBefore).TotalMilliseconds;
        double gcPauseMs = (GC.GetTotalPauseDuration() - pauseBefore).TotalMilliseconds;
        int g0 = GC.CollectionCount(0) - g0Before, g1 = GC.CollectionCount(1) - g1Before, g2 = GC.CollectionCount(2) - g2Before;
        proc.Refresh();
        double rssMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        Array.Sort(tickMs);
        Array.Sort(hrStepMs);

        var summary = new
        {
            profile = "A_RuntimeOnly",
            includesVisualization = false,
            includesStudio = false,
            hydRustSeparateProcess = host.ExternalHydRustHostPid is > 0,
            hydRustPid = host.ExternalHydRustHostPid,
            ticks,
            allocPerTickBytes = allocBytes / (double)ticks,
            allocPerTickKiB = allocBytes / (double)ticks / 1024.0,
            cpuMs,
            gc0 = g0,
            gc1 = g1,
            gc2 = g2,
            gcPauseMs,
            rssMb,
            heapMb,
            tickP50Ms = tickMs[ticks / 2],
            tickP95Ms = tickMs[(int)(ticks * 0.95)],
            tickP99Ms = tickMs[(int)(ticks * 0.99)],
            hydRustStepP99Ms = hrStepMs[(int)(ticks * 0.99)],
            hydRustCommands = host.ExternalHydRustCommandCount,
            decisionTruthReads = host.DualStateSources.DecisionTruthReadCount,
            physicalOutputs = host.PhysicalOutputCount
        };

        WriteBenchmarkArtifact("profile_a_runtime_only.json", summary);
        _output.WriteLine($"[PROFILE A — RUNTIME ONLY] ticks={ticks}, hrPid={summary.hydRustPid}, alloc={summary.allocPerTickKiB:F2} KiB/tick, cpu={cpuMs:F1}ms, gc={g0}/{g1}/{g2} (pause={gcPauseMs:F2}ms), RSS={rssMb:F1}MiB, Heap={heapMb:F2}MiB, tick p50/p95/p99={summary.tickP50Ms:F3}/{summary.tickP95Ms:F3}/{summary.tickP99Ms:F3}ms, hydRust p99={summary.hydRustStepP99Ms:F4}ms");

        Assert.True(summary.hydRustSeparateProcess);
        Assert.Equal(0, summary.decisionTruthReads);
        Assert.Equal(0, summary.physicalOutputs);
        Assert.Equal(0, g2);
        Assert.True(summary.tickP99Ms < 50.0);
    }

    /// <summary>
    /// BENCHMARK PROFILE B — Studio Only (Ground-Station Visualization &amp; Replay Budget):
    /// Studio Replay/ViewModel + SceneProjectionAdapter + Rust wgpu FFI renderer (when compiled).
    /// Explicitly separated from onboard vehicle compute!
    /// </summary>
    [Fact]
    public void ProfileB_StudioOnly_ViewportAndReplayOverRustWgpu_MeasuresCpuAndGpuSeparately()
    {
        string repoRoot = FindRepoRoot();
        string? nativeLibPath = TryLocateCompiledVizLibrary(repoRoot);

        // Exercise real Studio SceneProjectionAdapter + Replay framing
        const int frames = 60;
        const int width = 320, height = 180;
        var deltas = new byte[frames][];
        for (int i = 0; i < frames; i++)
        {
            var delta = new VizSceneDeltaV1
            {
                Epoch = 1,
                BaseRevision = i,
                Sequence = i + 1,
                IsFullSnapshot = true,
                SimTimeSeconds = i * 0.05,
                Domain = VizSceneDomainV1.SurfaceSea,
                CameraMode = VizCameraModeV1.Follow,
                LidarRayCount = 32,
                Vehicles =
                [
                    new VizVehicleNodeV1("mavera-usv-2026", "hydronom_usv_mavera_2026", i * 0.08, i * 0.02, 0.0, 0.0, 0.0, 12.0 + i * 0.2, 0.8, true)
                ]
            };
            deltas[i] = SceneProjectionAdapter.EncodeUtf8Delta(delta);
        }

        if (nativeLibPath is null)
        {
            // Fallback honest report when visualization native library was not compiled in a CPU-only build
            var noNativeSummary = new
            {
                profile = "B_StudioOnly",
                nativeWgpuLibraryLoaded = false,
                adapterClassification = "uncompiled_native_viz_skipped",
                framesEncoded = frames
            };
            WriteBenchmarkArtifact("profile_b_studio_only.json", noNativeSummary);
            _output.WriteLine("[PROFILE B — STUDIO ONLY] Native hydronom_viz_ffi library not present; skipped native GPU render (scene delta encoding verified).");
            return;
        }

        IntPtr libHandle = NativeLibrary.Load(nativeLibPath);
        try
        {
            var backend = new LoadedNativeVizBackend(libHandle);
            using var renderer = new PersistentNativeVizRenderer(width, height, maxVramMb: 128, backend: backend);
            var pixelBuffer = new byte[width * height * 4];

            // Warmup 5 frames (shader pipeline & GPU surface init)
            for (int w = 0; w < 5; w++)
            {
                bool ok = renderer.TryRenderFrameInto(deltas[0], pixelBuffer, out string warmErr);
                Assert.True(ok, $"Warmup wgpu render failed: {warmErr}");
            }

            long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
            using var proc = Process.GetCurrentProcess();
            var cpuBefore = proc.TotalProcessorTime;
            var frameMs = new double[frames];
            var sw = new Stopwatch();
            VizNativeFrameStats lastStats = default;

            for (int i = 0; i < frames; i++)
            {
                sw.Restart();
                bool ok = renderer.TryRenderFrameInto(deltas[i], pixelBuffer, out string err);
                sw.Stop();
                Assert.True(ok, $"Frame {i} render failed: {err}");
                frameMs[i] = sw.Elapsed.TotalMilliseconds;
                lastStats = renderer.LastStats;
            }

            long allocBytes = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
            double cpuMs = (proc.TotalProcessorTime - cpuBefore).TotalMilliseconds;
            proc.Refresh();
            double rssMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            Array.Sort(frameMs);
            double p50 = frameMs[frames / 2];
            double p95 = frameMs[(int)(frames * 0.95)];
            double p99 = frameMs[(int)(frames * 0.99)];
            double avgFps = 1000.0 / Math.Max(0.01, frameMs.Average());

            var summary = new
            {
                profile = "B_StudioOnly",
                includesRuntime = false,
                nativeWgpuLibraryLoaded = true,
                nativeLibFile = Path.GetFileName(nativeLibPath),
                resolution = $"{width}x{height}",
                frames,
                contextCreateCount = renderer.CreateCount,
                contextDestroyCount = renderer.DestroyCount,
                allocPerFrameBytes = allocBytes / (double)frames,
                studioCpuMs = cpuMs,
                rssMb,
                frameP50Ms = p50,
                frameP95Ms = p95,
                frameP99Ms = p99,
                effectiveFps = avgFps,
                nativeLastFrameTimeMs = lastStats.LastFrameTimeUs / 1000.0,
                nativeFramesRendered = lastStats.FrameCount,
                allocatedVramBytes = lastStats.AllocatedVramBytes
            };

            WriteBenchmarkArtifact("profile_b_studio_only.json", summary);
            _output.WriteLine($"[PROFILE B — STUDIO ONLY (wgpu)] res={width}x{height}, frames={frames}, ctxCreates={renderer.CreateCount}, cpu={cpuMs:F1}ms, alloc={summary.allocPerFrameBytes / 1024.0:F2} KiB/frame, RSS={rssMb:F1}MiB, VRAM={lastStats.AllocatedVramBytes / (1024.0 * 1024.0):F2}MiB, frame p50/p95/p99={p50:F2}/{p95:F2}/{p99:F2}ms, fps={avgFps:F1}");

            // Persistent context MUST be reused across all frames (CreateCount == 1!)
            Assert.Equal(1, renderer.CreateCount);
            Assert.True(lastStats.FrameCount >= (ulong)frames);
        }
        finally
        {
            NativeLibrary.Free(libHandle);
        }
    }

    /// <summary>
    /// BENCHMARK PROFILE C — Integrated End-to-End (Runtime + HydRust + Gateway + Studio Viewport concurrently):
    /// Measures onboard Runtime+HydRust compute latency SEPARATELY from concurrent Gateway + Studio wgpu rendering load!
    /// </summary>
    [Fact]
    public async Task ProfileC_Integrated_ConcurrentRuntimeHydRustGatewayAndStudioViewport_EndToEndSeparation()
    {
        string repoRoot = FindRepoRoot();
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);
        string? nativeLibPath = TryLocateCompiledVizLibrary(repoRoot);

        // 1. Start live Kestrel Gateway endpoint (real HTTP service)
        var builder = WebApplication.CreateBuilder(Array.Empty<string>());
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var commState = new StudioShellViewModel().Commissioning;
        app.MapGet("/api/health", () => Microsoft.AspNetCore.Http.Results.Ok(new { status = "ok", profile = "C_Integrated" }));
        app.MapGet(CommissioningEndpointExtensions.StatusPath, () => Microsoft.AspNetCore.Http.Results.Content(commState.ExportCanonicalSnapshotJson(), "application/json"));
        await app.StartAsync();

        string cfgPath = Path.Combine(Path.GetTempPath(), $"hyd_bench_c_{Guid.NewGuid():N}.json");
        try
        {
            string baseUrl = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

            var cfg = new
            {
                Simulation = new { Mode = "Sim", AllowExternalPoseOverride = false },
                SensorSource = new { Type = "None" },
                VehicleProfile = new
                {
                    Enabled = true,
                    ProfilesRoot = profilesRoot,
                    ProfileId = "hydronom_usv_mavera_2026",
                    VehicleId = "hydronom-usv-mavera-2026",
                    SensorSource = "Profile"
                },
                Execution = new
                {
                    HydRustHost = new
                    {
                        Enabled = true,
                        ExecutablePath = hydRustExe,
                        ExecutorId = "hydrust-bench-c",
                        LocalVirtualArm = true,
                        StepBudgetUs = 4000,
                        ReadTimeoutMs = 2000,
                        SessionId = 9603,
                        SessionEpoch = 1
                    }
                },
                ActiveDigitalTwin = new { Mode = "Shadow", SilEnergyWh = "200.0", RolloutDeadlineMs = "100" },
                SilSession = new { Ticks = 60, TaskName = "GoToPoint", TargetX = 20.0, TargetY = 10.0, TargetZ = 0.0, Arm = true },
                ScenarioRuntime = new { Enabled = false },
                MotorController = new { Type = "Mock" },
                AI = new { Provider = "disabled" },
                Runtime = new
                {
                    TickMs = 50,
                    DecisionStateMode = "EstimatedOnly",
                    EnforceMissionObservability = true,
                    UseSyntheticStateWhenNoExternal = true,
                    Cognition = new { Enabled = false },
                    TelemetrySummary = new { Enabled = true, VehicleId = "hydronom-usv-mavera-2026", Every = 1, RandomSeed = 1337, EnableDefaultSimSensors = true }
                }
            };
            File.WriteAllText(cfgPath, JsonSerializer.Serialize(cfg), Encoding.UTF8);

            // 2. Launch REAL separate OS Runtime + HydRust processes concurrently with Studio rendering & Gateway polling!
            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = runtimeBin,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(runtimeDll);
            psi.ArgumentList.Add("--sil-session");
            psi.ArgumentList.Add(cfgPath);

            var integratedWall = Stopwatch.StartNew();
            using var rtProc = Process.Start(psi)!;
            var rtStdoutTask = rtProc.StandardOutput.ReadToEndAsync();
            var rtStderrTask = rtProc.StandardError.ReadToEndAsync();

            // Concurrent Gateway HTTP health/commissioning poll + Studio wgpu rendering while Runtime+HydRust execute!
            int gatewayOkCount = 0;
            var gwLatMs = new List<double>();
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
            for (int g = 0; g < 10; g++)
            {
                var gsw = Stopwatch.StartNew();
                var resp = await http.GetAsync(CommissioningEndpointExtensions.StatusPath);
                gsw.Stop();
                if (resp.IsSuccessStatusCode) gatewayOkCount++;
                gwLatMs.Add(gsw.Elapsed.TotalMilliseconds);
            }

            int studioRenderedFrames = 0;
            double studioRenderP95Ms = 0.0;
            if (nativeLibPath is not null)
            {
                IntPtr lib = NativeLibrary.Load(nativeLibPath);
                try
                {
                    var backend = new LoadedNativeVizBackend(lib);
                    using var renderer = new PersistentNativeVizRenderer(320, 180, maxVramMb: 128, backend: backend);
                    var pixels = new byte[320 * 180 * 4];
                    var fTimes = new List<double>(25);
                    for (int f = 0; f < 25; f++)
                    {
                        var delta = SceneProjectionAdapter.EncodeUtf8Delta(new VizSceneDeltaV1
                        {
                            Epoch = 1, BaseRevision = f, Sequence = f + 1, IsFullSnapshot = true,
                            SimTimeSeconds = f * 0.05, Domain = VizSceneDomainV1.SurfaceSea,
                            Vehicles = [new VizVehicleNodeV1("mavera-usv-2026", "hydronom_usv_mavera_2026", f * 0.1, 0, 0, 0, 0, 0, 0.5, true)]
                        });
                        var fsw = Stopwatch.StartNew();
                        bool ok = renderer.TryRenderFrameInto(delta, pixels, out string err);
                        fsw.Stop();
                        Assert.True(ok, err);
                        fTimes.Add(fsw.Elapsed.TotalMilliseconds);
                        studioRenderedFrames++;
                    }
                    fTimes.Sort();
                    studioRenderP95Ms = fTimes[(int)(fTimes.Count * 0.95)];
                }
                finally
                {
                    NativeLibrary.Free(lib);
                }
            }

            Assert.True(rtProc.WaitForExit(30_000), "Integrated Runtime process timed out.");
            integratedWall.Stop();
            string stdout = await rtStdoutTask;
            string stderr = await rtStderrTask;
            Assert.True(rtProc.ExitCode == 0, $"Integrated Runtime exited {rtProc.ExitCode}: {stderr}");

            var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(60, lines.Length);

            var hrStepMs = new List<double>(lines.Length);
            int rtPid = 0, hrPid = 0;
            foreach (string line in lines)
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                rtPid = r.GetProperty("runtimePid").GetInt32();
                hrPid = r.GetProperty("hydRustPid").GetInt32();
                hrStepMs.Add(r.GetProperty("hydRustStepNs").GetUInt64() / 1_000_000.0);
                Assert.Equal(0, r.GetProperty("decisionTruthReadCount").GetInt64());
                Assert.Equal(0, r.GetProperty("physicalOutputCount").GetInt64());
            }
            hrStepMs.Sort();
            gwLatMs.Sort();

            var summary = new
            {
                profile = "C_Integrated",
                runtimePid = rtPid,
                hydRustPid = hrPid,
                separateProcessesVerified = rtPid > 0 && hrPid > 0 && rtPid != hrPid,
                runtimeTicks = lines.Length,
                hydRustStepP99Ms = hrStepMs[(int)(hrStepMs.Count * 0.99)],
                gatewayPollsSucceeded = gatewayOkCount,
                gatewayP95Ms = gwLatMs[(int)(gwLatMs.Count * 0.95)],
                studioNativeWgpuRendered = studioRenderedFrames > 0,
                studioRenderedFrames,
                studioRenderP95Ms,
                totalWallMs = integratedWall.Elapsed.TotalMilliseconds
            };

            WriteBenchmarkArtifact("profile_c_integrated.json", summary);
            _output.WriteLine($"[PROFILE C — INTEGRATED] rtPid={rtPid}, hrPid={hrPid}, rtTicks={lines.Length}, hydRustP99={summary.hydRustStepP99Ms:F4}ms, gwOk={gatewayOkCount}/10 (p95={summary.gatewayP95Ms:F2}ms), studioFrames={studioRenderedFrames} (p95={studioRenderP95Ms:F2}ms), wall={summary.totalWallMs:F0}ms");

            Assert.True(summary.separateProcessesVerified);
            Assert.Equal(10, gatewayOkCount);
        }
        finally
        {
            try { File.Delete(cfgPath); } catch { }
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// ZERO-VISUALIZATION-LIBRARY PROOF (Item 1):
    /// Copies Hydronom.Runtime into a clean isolated directory with ZERO visualization/GUI libraries
    /// (no hydronom_viz_ffi, no wgpu, no Avalonia, no Skia) and proves Runtime + HydRust execute cleanly!
    /// </summary>
    [Fact]
    public async Task RuntimeOnly_ExecutesWithoutVisualizationLibrariesLoadedOrPresent()
    {
        string repoRoot = FindRepoRoot();
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        string hydRustExe = ResolveHydRustHostBinary(repoRoot);

        string isolatedDir = Path.Combine(Path.GetTempPath(), $"hyd_runtime_noviz_{Guid.NewGuid():N}");
        Directory.CreateDirectory(isolatedDir);
        string cfgPath = Path.Combine(isolatedDir, "noviz_sil.json");

        try
        {
            string[] forbiddenPatterns = { "hydronom_viz", "wgpu", "avalonia", "skia", "harfbuzz" };

            // Copy ONLY non-visualization runtime artifacts into clean isolated directory
            foreach (string srcFile in Directory.GetFiles(runtimeBin, "*", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(srcFile);
                if (forbiddenPatterns.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase)))
                    continue;
                File.Copy(srcFile, Path.Combine(isolatedDir, name), overwrite: true);
            }

            // Strictly verify ZERO visualization/GUI libraries exist anywhere in isolatedDir
            var foundForbidden = Directory.GetFiles(isolatedDir, "*", SearchOption.AllDirectories)
                .Where(f => forbiddenPatterns.Any(p => Path.GetFileName(f).Contains(p, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            Assert.Empty(foundForbidden);

            // Also verify Hydronom.Runtime.deps.json contains ZERO references to Avalonia or hydronom_viz_ffi
            string depsPath = Path.Combine(isolatedDir, "Hydronom.Runtime.deps.json");
            if (File.Exists(depsPath))
            {
                string depsText = File.ReadAllText(depsPath);
                Assert.DoesNotContain("Avalonia", depsText, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("hydronom_viz", depsText, StringComparison.OrdinalIgnoreCase);
            }

            var cfg = new
            {
                Simulation = new { Mode = "Sim", AllowExternalPoseOverride = false },
                SensorSource = new { Type = "None" },
                VehicleProfile = new
                {
                    Enabled = true,
                    ProfilesRoot = profilesRoot,
                    ProfileId = "hydronom_usv_mavera_2026",
                    VehicleId = "hydronom-usv-mavera-2026",
                    SensorSource = "Profile"
                },
                Execution = new
                {
                    HydRustHost = new
                    {
                        Enabled = true,
                        ExecutablePath = hydRustExe,
                        ExecutorId = "hydrust-noviz",
                        LocalVirtualArm = true,
                        StepBudgetUs = 4000,
                        ReadTimeoutMs = 2000,
                        SessionId = 9604,
                        SessionEpoch = 1
                    }
                },
                ActiveDigitalTwin = new { Mode = "Shadow", SilEnergyWh = "200.0", RolloutDeadlineMs = "100" },
                SilSession = new { Ticks = 30, TaskName = "GoToPoint", TargetX = 15.0, TargetY = 10.0, TargetZ = 0.0, Arm = true },
                ScenarioRuntime = new { Enabled = false },
                MotorController = new { Type = "Mock" },
                AI = new { Provider = "disabled" },
                Runtime = new
                {
                    TickMs = 50,
                    DecisionStateMode = "EstimatedOnly",
                    EnforceMissionObservability = true,
                    UseSyntheticStateWhenNoExternal = true,
                    Cognition = new { Enabled = false },
                    TelemetrySummary = new { Enabled = true, VehicleId = "hydronom-usv-mavera-2026", Every = 1, RandomSeed = 1337, EnableDefaultSimSensors = true }
                }
            };
            File.WriteAllText(cfgPath, JsonSerializer.Serialize(cfg), Encoding.UTF8);

            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = isolatedDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(Path.Combine(isolatedDir, "Hydronom.Runtime.dll"));
            psi.ArgumentList.Add("--sil-session");
            psi.ArgumentList.Add(cfgPath);

            using var proc = Process.Start(psi)!;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            Assert.True(proc.WaitForExit(30_000), "Zero-viz Runtime process timed out.");
            string stdout = await outTask;
            string stderr = await errTask;
            Assert.True(proc.ExitCode == 0, $"Zero-viz Runtime failed (exit={proc.ExitCode}): {stderr}");

            var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(30, lines.Length);
            using var lastDoc = JsonDocument.Parse(lines[^1]);
            var r = lastDoc.RootElement;
            Assert.True(r.GetProperty("hydRustCommandCount").GetInt64() > 0);
            Assert.Equal(0, r.GetProperty("decisionTruthReadCount").GetInt64());
            Assert.Equal(0, r.GetProperty("physicalOutputCount").GetInt64());

            _output.WriteLine($"[ZERO-VIZ PROOF] Isolated dir ({Directory.GetFiles(isolatedDir).Length} files, 0 viz/Avalonia/wgpu/Skia libs) ran 30 ticks cleanly: rtPid={r.GetProperty("runtimePid").GetInt32()}, hrPid={r.GetProperty("hydRustPid").GetInt32()}, hrCmds={r.GetProperty("hydRustCommandCount").GetInt64()}.");
        }
        finally
        {
            try { Directory.Delete(isolatedDir, recursive: true); } catch { }
        }
    }

    private static void WriteBenchmarkArtifact(string fileName, object payload)
    {
        string? outDir = Environment.GetEnvironmentVariable("HYDRONOM_BENCHMARK_OUTPUT");
        if (string.IsNullOrWhiteSpace(outDir)) return;
        Directory.CreateDirectory(outDir);
        File.WriteAllText(
            Path.Combine(outDir, fileName),
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }),
            Encoding.UTF8);
    }

    private static string ResolveHydRustHostBinary(string repoRoot)
    {
        string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        string release = Path.Combine(repoRoot, "hydrust", "target", "release", exeName);
        if (File.Exists(release)) return release;
        string debug = Path.Combine(repoRoot, "hydrust", "target", "debug", exeName);
        if (File.Exists(debug)) return debug;
        throw new FileNotFoundException($"hydrust-host binary not found under {Path.Combine(repoRoot, "hydrust", "target")}.");
    }

    private static string? TryLocateCompiledVizLibrary(string repoRoot)
    {
        string fileName = OperatingSystem.IsWindows()
            ? "hydronom_viz_ffi.dll"
            : OperatingSystem.IsMacOS() ? "libhydronom_viz_ffi.dylib" : "libhydronom_viz_ffi.so";
        string[] candidates =
        [
            Path.Combine(repoRoot, "visualization", "target", "release", fileName),
            Path.Combine(repoRoot, "visualization", "target", "debug", fileName)
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private sealed class LoadedNativeVizBackend : INativeVizBackend
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint AbiFn();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr CreateFn(uint abi, uint w, uint h, uint mb);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ResizeFn(IntPtr ctx, uint w, uint h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ApplyFn(IntPtr ctx, byte[] json, nuint size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int RenderFn(IntPtr ctx, [Out] byte[] pixels, nuint size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StatsFn(IntPtr ctx, out VizNativeFrameStats stats);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DestroyFn(IntPtr ctx);

        private readonly AbiFn _abi;
        private readonly CreateFn _create;
        private readonly ResizeFn _resize;
        private readonly ApplyFn _apply;
        private readonly RenderFn _render;
        private readonly StatsFn _stats;
        private readonly DestroyFn _destroy;

        public LoadedNativeVizBackend(IntPtr lib)
        {
            _abi = Marshal.GetDelegateForFunctionPointer<AbiFn>(NativeLibrary.GetExport(lib, "viz_abi_version"));
            _create = Marshal.GetDelegateForFunctionPointer<CreateFn>(NativeLibrary.GetExport(lib, "viz_create"));
            _resize = Marshal.GetDelegateForFunctionPointer<ResizeFn>(NativeLibrary.GetExport(lib, "viz_resize"));
            _apply = Marshal.GetDelegateForFunctionPointer<ApplyFn>(NativeLibrary.GetExport(lib, "viz_apply_delta"));
            _render = Marshal.GetDelegateForFunctionPointer<RenderFn>(NativeLibrary.GetExport(lib, "viz_render_frame"));
            _stats = Marshal.GetDelegateForFunctionPointer<StatsFn>(NativeLibrary.GetExport(lib, "viz_get_stats"));
            _destroy = Marshal.GetDelegateForFunctionPointer<DestroyFn>(NativeLibrary.GetExport(lib, "viz_destroy"));
        }

        public uint GetAbiVersion() => _abi();
        public IntPtr Create(uint abiVersion, uint width, uint height, uint maxVramMb) => _create(abiVersion, width, height, maxVramMb);
        public int Resize(IntPtr ctx, uint width, uint height) => _resize(ctx, width, height);
        public int ApplyDelta(IntPtr ctx, byte[] json, nuint size) => _apply(ctx, json, size);
        public int RenderFrame(IntPtr ctx, byte[] pixels, nuint size) => _render(ctx, pixels, size);
        public int GetStats(IntPtr ctx, out VizNativeFrameStats stats) => _stats(ctx, out stats);
        public void Destroy(IntPtr ctx) => _destroy(ctx);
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

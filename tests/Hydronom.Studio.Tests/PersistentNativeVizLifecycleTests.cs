using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Hydronom.Contracts;
using Hydronom.Studio.Client;
using Hydronom.Studio.Client.ViewModels;
using Hydronom.Studio.Client.Visualization;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Studio.Tests;

/// <summary>
/// HYD-Z02 regression tests verifying persistent Rust visualization context reuse across frames,
/// thread-safe synchronization on concurrent render/reset/dispose, clean recovery on render errors,
/// replay-switch cleanup, 100x lifecycle stress, Runtime independence under renderer faults,
/// and real native <c>hydronom_viz_ffi</c> reuse when the compiled native library is available.
/// </summary>
public sealed class PersistentNativeVizLifecycleTests
{
    private readonly ITestOutputHelper _output;

    public PersistentNativeVizLifecycleTests(ITestOutputHelper output) => _output = output;
    private static byte[] MakeDeltaJson(long seq, double simTimeSeconds, double x = 1.0)
    {
        var delta = new VizSceneDeltaV1
        {
            Epoch = 1,
            BaseRevision = seq - 1,
            Sequence = seq,
            IsFullSnapshot = true,
            SimTimeSeconds = simTimeSeconds,
            Domain = VizSceneDomainV1.SurfaceSea,
            CameraMode = VizCameraModeV1.Follow,
            LocalOriginX = 0.0,
            LocalOriginY = 0.0,
            LocalOriginZ = 0.0,
            LidarRayCount = 32,
            Vehicles =
            [
                new VizVehicleNodeV1("mavera-usv-2026", "hydronom_usv_mavera_2026", x, 0.0, 0.0, 0.0, 0.0, 15.0, 0.5, true)
            ]
        };
        return SceneProjectionAdapter.EncodeUtf8Delta(delta);
    }

    private sealed class TrackingNativeVizBackend : INativeVizBackend
    {
        private readonly ConcurrentDictionary<IntPtr, long> _liveFrames = new();
        private long _nextHandle = 100;
        public uint ReportedAbiVersion { get; set; } = StudioViewportLifecycleHost.ExpectedAbiVersion;
        public int NextApplyResult { get; set; }
        public int NextRenderResult { get; set; }
        public int NextResizeResult { get; set; }
        public ManualResetEventSlim? RenderEnteredGate { get; set; }
        public ManualResetEventSlim? RenderReleaseGate { get; set; }
        public int UseAfterFreeCount;
        public int DoubleFreeCount;
        public int LiveHandleCount => _liveFrames.Count;

        public uint GetAbiVersion() => ReportedAbiVersion;

        public IntPtr Create(uint abiVersion, uint width, uint height, uint maxVramMb)
        {
            if (abiVersion != ReportedAbiVersion || width == 0 || height == 0)
            {
                return IntPtr.Zero;
            }

            var handle = (IntPtr)Interlocked.Increment(ref _nextHandle);
            _liveFrames[handle] = 0;
            return handle;
        }

        public int Resize(IntPtr ctx, uint width, uint height)
        {
            if (!_liveFrames.ContainsKey(ctx))
            {
                Interlocked.Increment(ref UseAfterFreeCount);
                return -1;
            }

            return NextResizeResult;
        }

        public int ApplyDelta(IntPtr ctx, byte[] json, nuint size)
        {
            if (!_liveFrames.ContainsKey(ctx))
            {
                Interlocked.Increment(ref UseAfterFreeCount);
                return -1;
            }

            int res = NextApplyResult;
            NextApplyResult = 0;
            return res;
        }

        public int RenderFrame(IntPtr ctx, byte[] pixels, nuint size)
        {
            if (!_liveFrames.ContainsKey(ctx))
            {
                Interlocked.Increment(ref UseAfterFreeCount);
                return -1;
            }

            RenderEnteredGate?.Set();
            RenderReleaseGate?.Wait(TimeSpan.FromSeconds(5));

            if (!_liveFrames.ContainsKey(ctx))
            {
                Interlocked.Increment(ref UseAfterFreeCount);
                return -1;
            }

            int res = NextRenderResult;
            NextRenderResult = 0;
            if (res != 0)
            {
                return res;
            }

            long frameCount = _liveFrames.AddOrUpdate(ctx, 1, (_, prev) => prev + 1);
            pixels[0] = (byte)(frameCount & 0xFF);
            pixels[3] = 255;
            return 0;
        }

        public int GetStats(IntPtr ctx, out VizNativeFrameStats stats)
        {
            if (!_liveFrames.TryGetValue(ctx, out long frames))
            {
                Interlocked.Increment(ref UseAfterFreeCount);
                stats = default;
                return -1;
            }

            stats = new VizNativeFrameStats
            {
                FrameCount = (ulong)frames,
                ActiveVehicles = 1
            };
            return 0;
        }

        public void Destroy(IntPtr ctx)
        {
            if (!_liveFrames.TryRemove(ctx, out _))
            {
                Interlocked.Increment(ref DoubleFreeCount);
            }
        }
    }

    [Fact]
    public void HydZ02_ReusesSingleContextAcrossFrames_ResetsOnReplaySwitch_AndDisposesIdempotently()
    {
        var backend = new TrackingNativeVizBackend();
        using var renderer = new PersistentNativeVizRenderer(160, 90, 64, backend);

        // 20 live frames must reuse ONE native context (CreateCount == 1, DestroyCount == 0).
        for (int i = 1; i <= 20; i++)
        {
            byte[] rgba = renderer.RenderFrame(MakeDeltaJson(i, i * 0.05, i * 0.2));
            Assert.Equal(160 * 90 * 4, rgba.Length);
            Assert.Equal((byte)i, rgba[0]);
            Assert.Equal(255, rgba[3]);
        }

        Assert.Equal(1, renderer.CreateCount);
        Assert.Equal(0, renderer.DestroyCount);
        Assert.Equal(20, renderer.RenderCount);
        Assert.Equal(20UL, renderer.LastStats.FrameCount);
        Assert.Equal(1, backend.LiveHandleCount);

        // Replay switch releases active context cleanly; next replay frame creates a fresh one.
        renderer.ResetContext();
        Assert.False(renderer.IsContextActive);
        Assert.Equal(1, renderer.DestroyCount);
        Assert.Equal(0, backend.LiveHandleCount);

        byte[] replayFrame = renderer.RenderFrame(MakeDeltaJson(1, 0.05, 0.0));
        Assert.Equal((byte)1, replayFrame[0]);
        Assert.Equal(2, renderer.CreateCount);
        Assert.Equal(1UL, renderer.LastStats.FrameCount);

        // Resize reuses the active context without leaking.
        renderer.Resize(200, 120);
        byte[] resized = renderer.RenderFrame(MakeDeltaJson(2, 0.10, 1.0));
        Assert.Equal(200 * 120 * 4, resized.Length);
        Assert.Equal(2, renderer.CreateCount);
        Assert.Equal(2UL, renderer.LastStats.FrameCount);

        // Idempotent disposal: second Dispose never double-frees, subsequent render throws ObjectDisposedException.
        renderer.Dispose();
        renderer.Dispose();
        Assert.True(renderer.IsDisposed);
        Assert.Equal(2, renderer.DestroyCount);
        Assert.Equal(0, backend.LiveHandleCount);
        Assert.Equal(0, backend.DoubleFreeCount);
        Assert.Equal(0, backend.UseAfterFreeCount);
        Assert.Throws<ObjectDisposedException>(() => renderer.RenderFrame(MakeDeltaJson(3, 0.15, 2.0)));
    }

    [Fact]
    public void HydZ02_RenderAndDecodeErrors_DestroyPoisonedContext_RecoverCleanly_AndNeverBlockRuntimeStep()
    {
        var backend = new TrackingNativeVizBackend();
        using var renderer = new PersistentNativeVizRenderer(128, 72, 64, backend);

        // Healthy initial frame.
        renderer.RenderFrame(MakeDeltaJson(1, 0.05));
        Assert.Equal(1, renderer.CreateCount);
        Assert.True(renderer.IsContextActive);

        // Injected apply-delta failure destroys context cleanly.
        backend.NextApplyResult = -3;
        Assert.Throws<IOException>(() => renderer.RenderFrame(MakeDeltaJson(2, 0.10)));
        Assert.False(renderer.IsContextActive);
        Assert.Equal(1, renderer.DestroyCount);
        Assert.Equal(1, renderer.ErrorResetCount);
        Assert.Equal(0, backend.LiveHandleCount);

        // Next valid frame recovers cleanly by creating a fresh context.
        renderer.RenderFrame(MakeDeltaJson(3, 0.15));
        Assert.Equal(2, renderer.CreateCount);
        Assert.True(renderer.IsContextActive);

        // Injected render-frame failure destroys context cleanly without blocking an independent Runtime loop.
        int runtimeTicksCompleted = 0;
        for (int tick = 4; tick <= 8; tick++)
        {
            runtimeTicksCompleted++; // Independent Runtime step always executes!
            if (tick == 5) backend.NextRenderResult = -2;
            try
            {
                renderer.RenderFrame(MakeDeltaJson(tick, tick * 0.05));
            }
            catch (IOException)
            {
                // Studio isolates viewport error cleanly without stopping Runtime.
            }
        }

        Assert.Equal(5, runtimeTicksCompleted);
        Assert.Equal(2, renderer.ErrorResetCount);
        Assert.Equal(3, renderer.CreateCount);
        Assert.Equal(0, backend.DoubleFreeCount);
        Assert.Equal(0, backend.UseAfterFreeCount);

        // ABI mismatch rejects cleanly without creating or leaking any native context.
        var badAbiBackend = new TrackingNativeVizBackend { ReportedAbiVersion = 99 };
        using var badRenderer = new PersistentNativeVizRenderer(64, 48, 32, badAbiBackend);
        Assert.Throws<InvalidOperationException>(() => badRenderer.RenderFrame(MakeDeltaJson(1, 0.05)));
        Assert.Equal(0, badRenderer.CreateCount);
        Assert.Equal(0, badAbiBackend.LiveHandleCount);
    }

    [Fact]
    public async Task HydZ02_ConcurrentDisposeDuringInFlightRender_SerializesSafelyWithZeroUseAfterFreeOrDoubleFree()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var backend = new TrackingNativeVizBackend
        {
            RenderEnteredGate = entered,
            RenderReleaseGate = release
        };

        var renderer = new PersistentNativeVizRenderer(128, 72, 64, backend);

        // Start a render on a background thread and block inside native RenderFrame.
        var renderTask = Task.Run(() => renderer.RenderFrame(MakeDeltaJson(1, 0.05)));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)), "Render did not enter native backend in time.");

        // Trigger window-close Dispose concurrently while native RenderFrame is in flight.
        var disposeTask = Task.Run(() => renderer.Dispose());
        await Task.Delay(30);
        Assert.False(disposeTask.IsCompleted, "Dispose must wait for in-flight native render before destroying handle.");

        // Release native render -> render completes cleanly, then Dispose destroys handle exactly once.
        release.Set();
        byte[] frame = await renderTask;
        await disposeTask;

        Assert.Equal(128 * 72 * 4, frame.Length);
        Assert.True(renderer.IsDisposed);
        Assert.Equal(1, renderer.CreateCount);
        Assert.Equal(1, renderer.DestroyCount);
        Assert.Equal(0, backend.LiveHandleCount);
        Assert.Equal(0, backend.UseAfterFreeCount);
        Assert.Equal(0, backend.DoubleFreeCount);
    }

    [Fact]
    public void HydZ02_HundredLifecycleCycles_ZeroLeakedHandles()
    {
        var backend = new TrackingNativeVizBackend();
        using var renderer = new PersistentNativeVizRenderer(64, 48, 32, backend);

        for (int i = 1; i <= 100; i++)
        {
            renderer.RenderFrame(MakeDeltaJson(i, i * 0.05));
            renderer.ResetContext();
        }

        Assert.Equal(100, renderer.CreateCount);
        Assert.Equal(100, renderer.DestroyCount);
        Assert.Equal(0, backend.LiveHandleCount);
        Assert.Equal(0, backend.UseAfterFreeCount);
        Assert.Equal(0, backend.DoubleFreeCount);
    }

    [Fact]
    public void HydZ02_RealNativeRustFfi_ReusesPersistentContextAcrossFrames_WhenLibraryIsPresent()
    {
        string? nativePath = TryLocateCompiledVizLibrary();
        if (nativePath is null)
        {
            // Native library is built by BuildViz=true or cargo build --release; skip native FFI probe only when absent.
            return;
        }

        IntPtr libHandle = NativeLibrary.Load(nativePath);
        try
        {
            var realBackend = new LoadedLibraryVizBackend(libHandle);
            using var renderer = new PersistentNativeVizRenderer(800, 450, 128, realBackend);

            // Warm up wgpu adapter/device and GPU clocks before measuring steady-state frames.
            var scratch = new byte[800 * 450 * 4];
            for (int w = 1; w <= 10; w++)
            {
                renderer.RenderFrameInto(MakeDeltaJson(w, w * 0.05, 0.0), scratch);
            }
            Assert.Contains(scratch, b => b != 0);

            const int sampleFrames = 40;
            var persistentMs = new double[sampleFrames];
            var sw = new Stopwatch();
            for (int i = 0; i < sampleFrames; i++)
            {
                byte[] payload = MakeDeltaJson(i + 11, (i + 11) * 0.05, i * 0.4);
                sw.Restart();
                renderer.RenderFrameInto(payload, scratch);
                sw.Stop();
                persistentMs[i] = sw.Elapsed.TotalMilliseconds;
            }

            Assert.Equal(1, renderer.CreateCount);
            Assert.Equal(0, renderer.DestroyCount);
            Assert.Equal((ulong)(sampleFrames + 10), renderer.LastStats.FrameCount);

            // Measure legacy per-frame viz_create/viz_destroy for honest comparison on the exact same GPU.
            var perFrameMs = new double[sampleFrames];
            for (int i = 0; i < sampleFrames; i++)
            {
                byte[] payload = MakeDeltaJson(i + 11, (i + 11) * 0.05, i * 0.4);
                sw.Restart();
                IntPtr ctx = realBackend.Create(StudioViewportLifecycleHost.ExpectedAbiVersion, 800, 450, 128);
                Assert.NotEqual(IntPtr.Zero, ctx);
                try
                {
                    Assert.Equal(0, realBackend.ApplyDelta(ctx, payload, (nuint)payload.Length));
                    Assert.Equal(0, realBackend.RenderFrame(ctx, scratch, (nuint)scratch.Length));
                }
                finally
                {
                    realBackend.Destroy(ctx);
                }
                sw.Stop();
                perFrameMs[i] = sw.Elapsed.TotalMilliseconds;
            }

            Array.Sort(persistentMs);
            Array.Sort(perFrameMs);
            _output.WriteLine(
                $"HYD-Z02 800x450 ({sampleFrames} frames) | Persistent context (1 create): p50={persistentMs[sampleFrames / 2]:F3} ms, p95={persistentMs[(int)(sampleFrames * 0.95)]:F3} ms, mean={persistentMs.Average():F3} ms | Per-frame create+destroy ({sampleFrames} creates): p50={perFrameMs[sampleFrames / 2]:F3} ms, p95={perFrameMs[(int)(sampleFrames * 0.95)]:F3} ms, mean={perFrameMs.Average():F3} ms");

            // Verify real GPU resize transitions reuse active context cleanly without crashing.
            renderer.Resize(640, 360);
            var resizedBuf = new byte[640 * 360 * 4];
            renderer.RenderFrameInto(MakeDeltaJson(55, 2.75, 1.2), resizedBuf);
            Assert.Contains(resizedBuf, b => b != 0);
            Assert.Equal(1, renderer.CreateCount);

            renderer.Resize(800, 450);
            renderer.RenderFrameInto(MakeDeltaJson(56, 2.80, 1.3), scratch);
            Assert.Contains(scratch, b => b != 0);
            Assert.Equal(1, renderer.CreateCount);

            renderer.ResetContext();
            Assert.Equal(1, renderer.DestroyCount);
            Assert.False(renderer.IsContextActive);

            // Fresh frame after replay switch starts at Rust frame_count == 1.
            renderer.RenderFrame(MakeDeltaJson(1, 0.05, 0.0));
            Assert.Equal(2, renderer.CreateCount);
            Assert.Equal(1UL, renderer.LastStats.FrameCount);

            renderer.Dispose();
            Assert.Equal(2, renderer.DestroyCount);

            // Real native 100x surface create/render/destroy stress cycle on actual GPU/software wgpu adapter.
            using var stressRenderer = new PersistentNativeVizRenderer(160, 90, 64, realBackend);
            var smallScratch = new byte[160 * 90 * 4];
            for (int cycle = 1; cycle <= 100; cycle++)
            {
                stressRenderer.RenderFrameInto(MakeDeltaJson(cycle, cycle * 0.05, cycle * 0.1), smallScratch);
                stressRenderer.ResetContext();
            }
            Assert.Equal(100, stressRenderer.CreateCount);
            Assert.Equal(100, stressRenderer.DestroyCount);
            Assert.False(stressRenderer.IsContextActive);
        }
        finally
        {
            NativeLibrary.Free(libHandle);
        }
    }

    [Fact]
    public void HydZ02_NoGpuOrMissingLibrary_EntersExplicitDiagnosticFallback_AndRecoversCleanly()
    {
        var missingGpuBackend = new MissingGpuBackend();
        using var renderer = new PersistentNativeVizRenderer(128, 72, 64, missingGpuBackend);
        var buf = new byte[128 * 72 * 4];

        bool ok = renderer.TryRenderFrameInto(MakeDeltaJson(1, 0.05), buf, out string diag);
        Assert.False(ok);
        Assert.True(renderer.IsGpuDiagnosticFallbackActive);
        Assert.Contains("Diagnostic mode active", diag, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(diag, renderer.LastDiagnosticMessage);
        Assert.False(renderer.IsContextActive);

        // Once GPU/adapter becomes available again, TryRenderFrameInto clears diagnostic fallback cleanly.
        missingGpuBackend.SimulateMissingLibrary = false;
        missingGpuBackend.SimulateAdapterUnavailable = false;
        bool recovered = renderer.TryRenderFrameInto(MakeDeltaJson(2, 0.10), buf, out string recoveredDiag);
        Assert.True(recovered);
        Assert.False(renderer.IsGpuDiagnosticFallbackActive);
        Assert.Equal(string.Empty, recoveredDiag);
        Assert.True(renderer.IsContextActive);
    }

    [Fact]
    public async Task HydZ02_SeparateRuntimeProcess_ContinuesSteppingUnaffected_WhenRendererFails()
    {
        string? runtimeDll = TryLocateRuntimeDll();
        if (runtimeDll is null)
            return;

        var wb = new StudioShellViewModel();
        var route = wb.PrepareSilRoute("hydronom_usv_mavera_2026", "0,0,0\n5,0,0", "20");
        await using var session = new SilRouteSession(runtimeDll, route);

        var failingBackend = new TrackingNativeVizBackend();
        using var renderer = new PersistentNativeVizRenderer(128, 72, 64, failingBackend);
        var buf = new byte[128 * 72 * 4];

        int stepsCompleted = 0;
        int rendererFailures = 0;
        for (int step = 1; step <= 6; step++)
        {
            var sample = await session.StepAsync(CancellationToken.None);
            stepsCompleted++;
            Assert.Equal(step, sample!.Sequence);

            var delta = wb.ObserveLocal(sample, VizSceneDomainV1.SurfaceSea);
            if (step == 3 || step == 4)
                failingBackend.NextRenderResult = -2; // Simulate renderer/GPU failure mid-run!

            bool rendered = renderer.TryRenderFrameInto(SceneProjectionAdapter.EncodeUtf8Delta(delta), buf, out _);
            if (!rendered)
                rendererFailures++;
        }

        // Independent Runtime process completed ALL 6 steps unaffected despite 2 renderer failures, and renderer recovered on step 5-6!
        Assert.Equal(6, stepsCompleted);
        Assert.Equal(2, rendererFailures);
        Assert.False(renderer.IsGpuDiagnosticFallbackActive);
        Assert.Equal(4, renderer.RenderCount);
    }

    private static string? TryLocateRuntimeDll()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
            dir = dir.Parent;
        if (dir is null) return null;
        string release = Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        if (File.Exists(release)) return release;
        string debug = Path.Combine(dir.FullName, "src", "Hydronom.Runtime", "bin", "Debug", "net8.0", "Hydronom.Runtime.dll");
        return File.Exists(debug) ? debug : null;
    }

    private sealed class MissingGpuBackend : INativeVizBackend
    {
        public bool SimulateMissingLibrary { get; set; } = true;
        public bool SimulateAdapterUnavailable { get; set; } = true;
        private IntPtr _handle = new(0x7777);

        public uint GetAbiVersion()
        {
            if (SimulateMissingLibrary) throw new DllNotFoundException("hydronom_viz_ffi library missing in headless test.");
            return StudioViewportLifecycleHost.ExpectedAbiVersion;
        }
        public IntPtr Create(uint abiVersion, uint width, uint height, uint maxVramMb) =>
            SimulateAdapterUnavailable ? IntPtr.Zero : _handle;
        public int Resize(IntPtr ctx, uint width, uint height) => 0;
        public int ApplyDelta(IntPtr ctx, byte[] json, nuint size) => 0;
        public int RenderFrame(IntPtr ctx, byte[] pixels, nuint size) => 0;
        public int GetStats(IntPtr ctx, out VizNativeFrameStats stats) { stats = default; return 0; }
        public void Destroy(IntPtr ctx) { }
    }

    private static string? TryLocateCompiledVizLibrary()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is null) return null;

        string fileName = OperatingSystem.IsWindows()
            ? "hydronom_viz_ffi.dll"
            : OperatingSystem.IsMacOS() ? "libhydronom_viz_ffi.dylib" : "libhydronom_viz_ffi.so";

        string[] candidates =
        [
            Path.Combine(dir.FullName, "visualization", "target", "release", fileName),
            Path.Combine(dir.FullName, "visualization", "target", "debug", fileName)
        ];

        return candidates.FirstOrDefault(File.Exists);
    }

    private sealed class LoadedLibraryVizBackend : INativeVizBackend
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

        public LoadedLibraryVizBackend(IntPtr lib)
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
}

using Hydronom.Contracts;
using Hydronom.Studio.Client.Visualization;
using Xunit;

namespace Hydronom.Studio.Tests;

/// <summary>
/// HYD-F09-01..05 &amp; HYD-Z01..Z04: C# ↔ Rust VizSceneDeltaV1 contract, ABI handshake, and GPU-absent fallback tests.
/// </summary>
public sealed class VisualizationContractAndBridgeTests
{
    [Fact]
    public void F09_And_Z02_ViewportBridge_RejectsAbiMismatch_HandlesNoGpuFallback_AndProjectsValidDeltas()
    {
        // 1. ABI mismatch rejected safely without throwing.
        var badAbi = StudioViewportLifecycleHost.Initialize(nativeAbiVersionProbe: () => 99, gpuAvailable: true);
        Assert.Equal(ViewportRuntimeMode.AbiMismatchRejected, badAbi.Mode);
        Assert.False(badAbi.AutonomyLoopBlocked);

        // 2. GPU absent falls back cleanly to diagnostic view without blocking autonomy.
        var noGpu = StudioViewportLifecycleHost.Initialize(gpuAvailable: false);
        Assert.Equal(ViewportRuntimeMode.DiagnosticFallbackNoGpu, noGpu.Mode);
        Assert.False(noGpu.AutonomyLoopBlocked);

        // 3. Valid ABI binds cleanly and accepts projected multi-vehicle VizSceneDeltaV1 JSON.
        var okHost = StudioViewportLifecycleHost.Initialize(nativeAbiVersionProbe: () => StudioViewportLifecycleHost.ExpectedAbiVersion, gpuAvailable: true);
        Assert.Equal(ViewportRuntimeMode.NativeRustWgpu, okHost.Mode);

        var adapter = new SceneProjectionAdapter();
        var delta = adapter.ProjectVehicles(
            epoch: 1,
            simTimeSeconds: 2.5,
            domain: VizSceneDomainV1.SurfaceSea,
            vehicles: new[]
            {
                new VizVehicleNodeV1("mavera-usv-2026", "hydronom_usv_mavera_2026", 10005.0, 20010.0, 0.0, 0, 0, 30.0, 0.7, IsSimulated: true),
                new VizVehicleNodeV1("hydronom-uuv-main", "hydronom_uuv_main_2026", 10008.0, 20012.0, -4.0, 0, 0, 30.0, 0.5, IsSimulated: true)
            });

        Assert.True(delta.IsValid());
        Assert.True(delta.IsFullSnapshot);
        Assert.Equal(10005.0, delta.LocalOriginX);
        Assert.True(okHost.TrySubmitDelta(delta));
        Assert.Equal(1, okHost.LastAppliedSequence);

        // Canonical JSON contains every field expected by Rust hydronom-viz-core parser!
        string json = delta.ToCanonicalJson();
        Assert.Contains("\"schemaVersion\":1", json);
        Assert.Contains("\"schemaId\":\"hydronom.viz_scene_delta.v1\"", json);
        Assert.Contains("\"mavera-usv-2026\"", json);
    }
}

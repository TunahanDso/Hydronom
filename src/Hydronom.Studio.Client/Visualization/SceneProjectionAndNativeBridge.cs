using System.Runtime.InteropServices;
using System.Text;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Visualization;

[StructLayout(LayoutKind.Sequential)]
public struct VizNativeFrameStats
{
    public ulong FrameCount;
    public ulong LastFrameTimeUs;
    public uint ActiveVehicles;
    public uint ActiveObstacles;
    public uint ActiveLidarRays;
    public ulong AllocatedVramBytes;
    public ulong NeedsFullSnapshotCount;
}

public enum ViewportRuntimeMode
{
    NativeRustWgpu = 0,
    DiagnosticFallbackNoGpu = 1,
    AbiMismatchRejected = 2
}

/// <summary>
/// Safe versioned C-ABI P/Invoke contract &amp; GPU-absent diagnostic fallback manager (HYD-F09-02 / HYD-Z02).
/// Autonomy/Runtime has ZERO dependency on this bridge; renderer loss falls back cleanly to Studio diagnostics.
/// </summary>
public sealed class StudioViewportLifecycleHost
{
    public const uint ExpectedAbiVersion = 1;

    public ViewportRuntimeMode Mode { get; private set; }
    public string DiagnosticMessage { get; private set; }
    public long LastAppliedSequence { get; private set; }
    public bool AutonomyLoopBlocked => false;

    private StudioViewportLifecycleHost(ViewportRuntimeMode mode, string diagnostic)
    {
        Mode = mode;
        DiagnosticMessage = diagnostic;
    }

    public static StudioViewportLifecycleHost Initialize(Func<uint>? nativeAbiVersionProbe = null, bool gpuAvailable = true)
    {
        if (!gpuAvailable)
        {
            return new StudioViewportLifecycleHost(
                ViewportRuntimeMode.DiagnosticFallbackNoGpu,
                "GPU adapter unavailable; Studio running in diagnostic fallback view without blocking Runtime autonomy.");
        }

        if (nativeAbiVersionProbe is null)
        {
            return new StudioViewportLifecycleHost(
                ViewportRuntimeMode.DiagnosticFallbackNoGpu,
                "Native hydronom_viz_ffi library not loaded in headless mode; diagnostic view active.");
        }

        try
        {
            uint actualAbi = nativeAbiVersionProbe();
            if (actualAbi != ExpectedAbiVersion)
            {
                return new StudioViewportLifecycleHost(
                    ViewportRuntimeMode.AbiMismatchRejected,
                    $"ABI mismatch: expected v{ExpectedAbiVersion}, native library reported v{actualAbi}; native viewport rejected safely.");
            }

            return new StudioViewportLifecycleHost(
                ViewportRuntimeMode.NativeRustWgpu,
                $"Native hydronom_viz_ffi ABI v{actualAbi} bound cleanly.");
        }
        catch (Exception ex)
        {
            return new StudioViewportLifecycleHost(
                ViewportRuntimeMode.DiagnosticFallbackNoGpu,
                $"Native renderer probe faulted ({ex.GetType().Name}); isolated to diagnostic fallback.");
        }
    }

    public bool TrySubmitDelta(VizSceneDeltaV1 delta)
    {
        ArgumentNullException.ThrowIfNull(delta);
        if (!delta.IsValid() || Mode == ViewportRuntimeMode.AbiMismatchRejected)
        {
            return false;
        }

        // Track sequence safely even in diagnostic fallback mode so UI stays synchronized.
        if (delta.IsFullSnapshot || delta.Sequence > LastAppliedSequence)
        {
            LastAppliedSequence = delta.Sequence;
            return true;
        }

        return false;
    }
}

/// <summary>
/// Projects Gateway/Data vehicle telemetry snapshots into versioned <see cref="VizSceneDeltaV1"/>
/// payloads using local-origin rebasing for large worlds (HYD-F09-04 / HYD-Z01).
/// </summary>
public sealed class SceneProjectionAdapter
{
    private long _sequence;

    public VizSceneDeltaV1 ProjectVehicles(
        long epoch,
        double simTimeSeconds,
        VizSceneDomainV1 domain,
        IReadOnlyList<VizVehicleNodeV1> vehicles,
        bool forceFullSnapshot = false,
        int lidarRayCount = 181,
        double visualWaveAmplitudeM = 0.25)
    {
        long prev = _sequence;
        long seq = ++_sequence;
        bool isFull = forceFullSnapshot || prev == 0;

        double ox = vehicles.Count > 0 ? vehicles[0].X : 0.0;
        double oy = vehicles.Count > 0 ? vehicles[0].Y : 0.0;
        double oz = vehicles.Count > 0 ? vehicles[0].Z : 0.0;

        return new VizSceneDeltaV1
        {
            Epoch = epoch,
            BaseRevision = isFull ? 0 : prev,
            Sequence = seq,
            IsFullSnapshot = isFull,
            SimTimeSeconds = simTimeSeconds,
            Domain = domain,
            CameraMode = VizCameraModeV1.Follow,
            LocalOriginX = ox,
            LocalOriginY = oy,
            LocalOriginZ = oz,
            VisualWaveAmplitudeM = visualWaveAmplitudeM,
            UnderwaterFogDensity = domain == VizSceneDomainV1.Underwater ? 0.45 : 0.0,
            LidarRayCount = lidarRayCount,
            Vehicles = vehicles
        };
    }

    public static byte[] EncodeUtf8Delta(VizSceneDeltaV1 delta) =>
        Encoding.UTF8.GetBytes(delta.ToCanonicalJson());
}

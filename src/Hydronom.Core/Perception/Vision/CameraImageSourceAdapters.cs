using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Perception.World;

namespace Hydronom.Core.Perception.Vision;

/// <summary>
/// P13.3 Section 2: Reads recorded binary / PPM image sequences or recorded raw video frame dumps
/// from disk as an <see cref="ICameraImageProvider"/> (supports RGB8, THERMAL8, DEPTH16, STEREO_RGB8).
/// </summary>
public sealed class DiskFrameSequenceImageProvider : ICameraImageProvider
{
    private readonly string[] _frameFiles;
    private readonly int _widthPx;
    private readonly int _heightPx;
    private readonly string _pixelFormat;
    private readonly string _detectionLevelTag;
    private int _cursor;

    public DiskFrameSequenceImageProvider(
        string directoryPath,
        int widthPx,
        int heightPx,
        string pixelFormat = "RGB8",
        string searchPattern = "*.raw",
        string detectionLevelTag = "ImageProcessing")
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            throw new DirectoryNotFoundException($"Frame sequence directory not found: {directoryPath}");
        _frameFiles = Directory.GetFiles(directoryPath, searchPattern).OrderBy(p => p, StringComparer.Ordinal).ToArray();
        _widthPx = widthPx;
        _heightPx = heightPx;
        _pixelFormat = pixelFormat;
        _detectionLevelTag = detectionLevelTag;
    }

    public string ProviderName => "disk_frame_sequence_provider";
    public bool SupportsRenderedPixels => _frameFiles.Length > 0;
    public int FrameCount => _frameFiles.Length;

    public async ValueTask<CameraRenderedFrame?> TryCaptureFrameAsync(CameraCaptureRequest request, CancellationToken ct = default)
    {
        if (_frameFiles.Length == 0) return null;
        string path = _frameFiles[_cursor % _frameFiles.Length];
        _cursor++;
        byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        return new CameraRenderedFrame(
            request.SensorId,
            request.CaptureTimestampUtc,
            _widthPx,
            _heightPx,
            _pixelFormat,
            bytes,
            _detectionLevelTag);
    }
}

/// <summary>
/// P13.3 Section 2 &amp; 8: Documented zero-coupling adapter allowing Claude's Rust/wgpu renderer to push
/// rendered RGB/Depth/Thermal frame buffers into Hydronom's pixel processing pipeline without modifying Rust code.
/// </summary>
public sealed class RustWgpuRenderFrameAdapter : ICameraImageProvider
{
    private readonly object _gate = new();
    private CameraRenderedFrame? _latestFrame;

    public string ProviderName => "rust_wgpu_render_frame_adapter";
    public bool SupportsRenderedPixels { get { lock (_gate) return _latestFrame is not null; } }

    public void SubmitRenderedFrame(
        string sensorId,
        DateTimeOffset captureTimestampUtc,
        int widthPx,
        int heightPx,
        string pixelFormat,
        ReadOnlyMemory<byte> pixelBuffer)
    {
        if (widthPx <= 0 || heightPx <= 0 || pixelBuffer.IsEmpty)
            throw new ArgumentException("Rendered frame must have positive dimensions and non-empty pixel buffer.");
        lock (_gate)
        {
            _latestFrame = new CameraRenderedFrame(
                sensorId, captureTimestampUtc, widthPx, heightPx, pixelFormat, pixelBuffer.ToArray(), "RenderedImage");
        }
    }

    public ValueTask<CameraRenderedFrame?> TryCaptureFrameAsync(CameraCaptureRequest request, CancellationToken ct = default)
    {
        lock (_gate)
            return ValueTask.FromResult(_latestFrame);
    }
}

/// <summary>
/// P13.3 Section 2: Safety-guarded adapter stub for future physical V4L2/USB/CSI cameras.
/// Strictly refuses device access without ExplicitOperatorDeviceApproval=true and NEVER fakes physical frames.
/// </summary>
public sealed class PhysicalCameraAdapterGuard : ICameraImageProvider
{
    private readonly string _deviceEndpoint;
    private readonly bool _explicitOperatorDeviceApproval;

    public PhysicalCameraAdapterGuard(string deviceEndpoint = "/dev/video0", bool explicitOperatorDeviceApproval = false)
    {
        _deviceEndpoint = deviceEndpoint;
        _explicitOperatorDeviceApproval = explicitOperatorDeviceApproval;
    }

    public string ProviderName => $"physical_camera_guard:{_deviceEndpoint}";
    public bool SupportsRenderedPixels => false;

    public ValueTask<CameraRenderedFrame?> TryCaptureFrameAsync(CameraCaptureRequest request, CancellationToken ct = default)
    {
        if (!_explicitOperatorDeviceApproval)
        {
            throw new UnauthorizedAccessException(
                $"OPERATOR_DEVICE_APPROVAL_REQUIRED: Physical camera '{_deviceEndpoint}' cannot be opened without explicit operator approval.");
        }
        // No physical camera hardware attached in CI/SIL; honestly returns null (NOT_VERIFIED)
        return ValueTask.FromResult<CameraRenderedFrame?>(null);
    }
}

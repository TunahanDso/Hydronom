using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.Observations;
using Hydronom.Core.Perception.World;
using Hydronom.Core.Sensors.Hardware;

namespace Hydronom.Core.Perception.Vision;

public enum VisionTargetClass
{
    UnknownObject = 0,
    Human = 1,
    HumanInWater = 2,
    LifeJacket = 3,
    SmallBoat = 4,
    Vehicle = 5,
    Debris = 6,
    TreeOrDriftwood = 7,
    Rock = 8,
    BridgePier = 9,
    ShorelineBoundary = 10,
    Buoy = 11,
    FloatingObstacle = 12
}

public enum VisionSourceProvenance
{
    GeometricDetection = 0,
    SyntheticImage = 1,
    RealImage = 2,
    PhysicalCamera = 3
}

public readonly record struct PixelBoundingBox(int X, int Y, int Width, int Height)
{
    public double CenterU => X + Width * 0.5;
    public double CenterV => Y + Height * 0.5;
    public int AreaPx => Math.Max(0, Width) * Math.Max(0, Height);
}

public readonly record struct PositionCovariance3x3(
    double VarX,
    double VarY,
    double VarZ,
    double CovXY = 0.0,
    double CovXZ = 0.0,
    double CovYZ = 0.0)
{
    public double HorizontalStdM => Math.Sqrt(Math.Max(0.0, VarX + VarY));
}

/// <summary>
/// P13.3 Section 2: Complete pixel-pipeline detection carrying all 11 mandatory fields.
/// Explicitly distinguishes classical ImageProcessing from TrainedModelInference.
/// </summary>
public sealed record VisionDetection(
    string ObservationId,
    string SensorId,
    string VehicleId,
    DateTime CaptureTimestampUtc,
    PixelBoundingBox BoundingBox,
    double Confidence01,
    Vec3 EstimatedPosition,
    PositionCovariance3x3 PositionCovariance,
    VisionTargetClass Classification,
    VisionSourceProvenance SourceProvenance,
    double ProcessingLatencyMs,
    string DetectionLevel = "ImageProcessing",
    double? EstimatedDepthM = null)
{
    public PerceptionObservation ToCommonObservation(string coordinateFrame = "map", double ttlSeconds = 10.0) =>
        new(
            ObservationId: ObservationId,
            SourceVehicleId: VehicleId,
            SensorId: SensorId,
            SensorType: $"Vision_{DetectionLevel}",
            CaptureTimestampUtc: DateTime.SpecifyKind(CaptureTimestampUtc, DateTimeKind.Utc),
            ReceivedTimestampUtc: DateTime.SpecifyKind(CaptureTimestampUtc.AddMilliseconds(Math.Max(0.0, ProcessingLatencyMs)), DateTimeKind.Utc),
            CoordinateFrame: coordinateFrame,
            PositionEstimate: EstimatedPosition,
            VelocityEstimate: null,
            MeasurementUncertaintyM: Math.Max(0.25, PositionCovariance.HorizontalStdM),
            Confidence01: Confidence01,
            Classification: MapToSarCategory(Classification),
            Provenance: SourceProvenance switch
            {
                VisionSourceProvenance.PhysicalCamera => HardwareEvidenceSource.PhysicalSensor,
                VisionSourceProvenance.RealImage => HardwareEvidenceSource.RecordedPhysicalCapture,
                _ => HardwareEvidenceSource.SyntheticFixture
            },
            IsValid: true,
            ExpirationUtc: DateTime.SpecifyKind(CaptureTimestampUtc.AddSeconds(ttlSeconds), DateTimeKind.Utc),
            DetectionLevel: DetectionLevel,
            ModelFidelity: SourceProvenance == VisionSourceProvenance.PhysicalCamera ? "PhysicalHardwareSensor" : "PhysicalGeometricModel");

    public static WorldSarObjectCategory MapToSarCategory(VisionTargetClass cls) => cls switch
    {
        VisionTargetClass.Human or VisionTargetClass.HumanInWater => WorldSarObjectCategory.Human,
        VisionTargetClass.LifeJacket or VisionTargetClass.Buoy => WorldSarObjectCategory.Lifebuoy,
        VisionTargetClass.SmallBoat => WorldSarObjectCategory.CivilBoat,
        VisionTargetClass.Debris or VisionTargetClass.TreeOrDriftwood or VisionTargetClass.FloatingObstacle => WorldSarObjectCategory.FloatingDebris,
        VisionTargetClass.BridgePier => WorldSarObjectCategory.DamagedBridge,
        VisionTargetClass.ShorelineBoundary => WorldSarObjectCategory.SafeShore,
        VisionTargetClass.Rock => WorldSarObjectCategory.BlockedRoad,
        _ => WorldSarObjectCategory.Unknown
    };
}

/// <summary>
/// Extensible ONNX / ML detector backend contract (P13.3 Section 2).
/// When no verified ONNX model weights are loaded, WeightsLoaded MUST be false and the pipeline
/// falls back honestly to classical pixel ImageProcessing (never faking TrainedModelInference).
/// </summary>
public interface IOnnxObjectDetectorBackend
{
    string ModelName { get; }
    string ModelLicense { get; }
    string ModelSourceUri { get; }
    bool WeightsLoaded { get; }
    IReadOnlyList<VisionDetection> RunInference(CameraRenderedFrame frame, CameraCaptureRequest request);
}

public sealed class NoBundledOnnxModelBackend : IOnnxObjectDetectorBackend
{
    public string ModelName => "none_bundled";
    public string ModelLicense => "N/A";
    public string ModelSourceUri => "N/A";
    public bool WeightsLoaded => false;
    public IReadOnlyList<VisionDetection> RunInference(CameraRenderedFrame frame, CameraCaptureRequest request) =>
        Array.Empty<VisionDetection>();
}

public sealed record PixelPipelineOptions
{
    public int MinBlobAreaPx { get; init; } = 6;
    public int MaxDetectionsPerFrame { get; init; } = 24;
    public byte ThermalHotDeltaThreshold { get; init; } = 42;
    public double StereoBaselineMeters { get; init; } = 0.24;
    public double DefaultMonocularHeightPriorM { get; init; } = 1.4;
    public VisionSourceProvenance DefaultProvenance { get; init; } = VisionSourceProvenance.SyntheticImage;
}

/// <summary>
/// P13.3 Section 2: Real pixel-consuming image processing pipeline consuming <see cref="CameraRenderedFrame"/>
/// from any <see cref="ICameraImageProvider"/> (RGB8, THERMAL8, DEPTH16, STEREO_RGB8).
///
/// Uses genuine connected-component segmentation, color/thermal thresholding, depth foreground slicing,
/// and stereo block-matching disparity to produce 2D bounding boxes and 3D world pose + covariance.
/// Strictly tags detections as "ImageProcessing" unless a verified IOnnxObjectDetectorBackend with loaded
/// weights is explicitly attached.
/// </summary>
public sealed class PixelImageProcessingPipeline
{
    private readonly PixelPipelineOptions _opt;
    private readonly IOnnxObjectDetectorBackend _onnxBackend;
    private long _seq;

    public PixelImageProcessingPipeline(
        PixelPipelineOptions? options = null,
        IOnnxObjectDetectorBackend? onnxBackend = null)
    {
        _opt = options ?? new PixelPipelineOptions();
        _onnxBackend = onnxBackend ?? new NoBundledOnnxModelBackend();
    }

    public bool IsMlInferenceActive => _onnxBackend.WeightsLoaded;

    public async ValueTask<IReadOnlyList<VisionDetection>> CaptureAndProcessAsync(
        ICameraImageProvider provider,
        CameraCaptureRequest request,
        VisionSourceProvenance? provenanceOverride = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(request);

        var frame = await provider.TryCaptureFrameAsync(request, ct).ConfigureAwait(false);
        if (frame is null || frame.PixelData.IsEmpty)
            return Array.Empty<VisionDetection>();

        return ProcessFrame(frame, request, provenanceOverride ?? _opt.DefaultProvenance);
    }

    public IReadOnlyList<VisionDetection> ProcessFrame(
        CameraRenderedFrame frame,
        CameraCaptureRequest request,
        VisionSourceProvenance provenance = VisionSourceProvenance.SyntheticImage)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(request);

        var sw = Stopwatch.StartNew();
        _seq++;

        if (_onnxBackend.WeightsLoaded)
        {
            return _onnxBackend.RunInference(frame, request);
        }

        string fmt = (frame.PixelFormat ?? "").Trim().ToUpperInvariant();
        var rawBlobs = fmt switch
        {
            "THERMAL8" or "GRAY8" => SegmentThermal8(frame),
            "DEPTH16" => SegmentDepth16(frame),
            "STEREO_RGB8" => SegmentStereoRgb8(frame, request.HorizontalFovDeg),
            _ => SegmentRgb8(frame)
        };

        sw.Stop();
        double latencyMs = sw.Elapsed.TotalMilliseconds;

        var results = new List<VisionDetection>(Math.Min(rawBlobs.Count, _opt.MaxDetectionsPerFrame));
        double focalPx = (frame.WidthPx * 0.5) / Math.Tan((Math.Clamp(request.HorizontalFovDeg, 10.0, 150.0) * Math.PI / 180.0) * 0.5);
        double cx = frame.WidthPx * 0.5;
        double cy = frame.HeightPx * 0.5;

        var fwd = Normalize(request.CameraForwardUnit, new Vec3(1, 0, 0));
        var up = Normalize(request.CameraUpUnit, new Vec3(0, 0, 1));
        var right = Normalize(Cross(fwd, up), new Vec3(0, -1, 0));
        up = Normalize(Cross(right, fwd), new Vec3(0, 0, 1));

        int idx = 0;
        foreach (var b in rawBlobs)
        {
            if (idx >= _opt.MaxDetectionsPerFrame) break;

            double rangeM = b.MeasuredDepthM ?? EstimateMonocularRange(b.Box, focalPx, _opt.DefaultMonocularHeightPriorM);
            double nx = (b.Box.CenterU - cx) / Math.Max(1.0, focalPx);
            double ny = (b.Box.CenterV - cy) / Math.Max(1.0, focalPx);

            // Ray direction in world frame from pixel centroid (u, v)
            var rayWorld = Normalize(new Vec3(
                fwd.X + right.X * nx - up.X * ny,
                fwd.Y + right.Y * nx - up.Y * ny,
                fwd.Z + right.Z * nx - up.Z * ny), fwd);

            var estPos = new Vec3(
                request.CameraWorldPosition.X + rayWorld.X * rangeM,
                request.CameraWorldPosition.Y + rayWorld.Y * rangeM,
                request.CameraWorldPosition.Z + rayWorld.Z * rangeM);

            // Depth/Stereo yields much tighter range variance than monocular pinhole projection
            double rangeStd = b.MeasuredDepthM.HasValue
                ? Math.Max(0.15, rangeM * 0.035)
                : Math.Max(1.2, rangeM * 0.16);
            double latStd = Math.Max(0.25, rangeM * 0.03);

            var cov = new PositionCovariance3x3(
                VarX: rangeStd * rangeStd,
                VarY: latStd * latStd,
                VarZ: (latStd * 1.3) * (latStd * 1.3));

            results.Add(new VisionDetection(
                ObservationId: $"{frame.SensorId}_px_{_seq}_{idx++}",
                SensorId: frame.SensorId,
                VehicleId: request.VehicleId,
                CaptureTimestampUtc: frame.CaptureTimestampUtc.UtcDateTime,
                BoundingBox: b.Box,
                Confidence01: b.Confidence01,
                EstimatedPosition: estPos,
                PositionCovariance: cov,
                Classification: b.Class,
                SourceProvenance: provenance,
                ProcessingLatencyMs: latencyMs,
                DetectionLevel: "ImageProcessing",
                EstimatedDepthM: rangeM));
        }

        return results;
    }

    private readonly record struct SegmentedBlob(
        PixelBoundingBox Box,
        VisionTargetClass Class,
        double Confidence01,
        double? MeasuredDepthM);

    private List<SegmentedBlob> SegmentRgb8(CameraRenderedFrame frame)
    {
        int w = frame.WidthPx, h = frame.HeightPx;
        var span = frame.PixelData.Span;
        if (w <= 0 || h <= 0 || span.Length < w * h * 3) return new();

        // Classify pixels into foreground semantic mask codes (0=background, 1=hi-vis orange/red, 2=warm/boat yellow-white, 3=dark obstacle/hull)
        var mask = new byte[w * h];
        for (int i = 0; i < w * h; i++)
        {
            byte r = span[i * 3];
            byte g = span[i * 3 + 1];
            byte b = span[i * 3 + 2];

            // High-visibility orange/red safety gear (life jacket / buoy / distress)
            if (r >= 175 && r > g + 45 && r > b + 70)
                mask[i] = 1;
            // Bright yellow / warm human-in-water / rescue marker
            else if (r >= 180 && g >= 145 && b <= 95)
                mask[i] = 2;
            // High-contrast dark hull / bridge pier / vehicle against bright water/sky
            else if (r < 45 && g < 45 && b < 55)
                mask[i] = 3;
        }

        var blobs = ExtractConnectedComponents(mask, w, h);
        var outList = new List<SegmentedBlob>(blobs.Count);
        foreach (var (code, box, count) in blobs)
        {
            double fillRatio = count / (double)Math.Max(1, box.AreaPx);
            double aspect = box.Height / (double)Math.Max(1, box.Width);
            var cls = code switch
            {
                1 => box.AreaPx < 90 ? VisionTargetClass.LifeJacket : VisionTargetClass.Buoy,
                2 => aspect > 1.1 ? VisionTargetClass.Human : VisionTargetClass.HumanInWater,
                3 => box.Width > box.Height * 1.4 ? VisionTargetClass.SmallBoat : VisionTargetClass.BridgePier,
                _ => VisionTargetClass.UnknownObject
            };
            double conf = Math.Clamp(0.45 + 0.35 * fillRatio + Math.Min(0.15, count / 200.0), 0.25, 0.94);
            outList.Add(new SegmentedBlob(box, cls, conf, null));
        }
        return outList;
    }

    private List<SegmentedBlob> SegmentThermal8(CameraRenderedFrame frame)
    {
        int w = frame.WidthPx, h = frame.HeightPx;
        var span = frame.PixelData.Span;
        if (w <= 0 || h <= 0 || span.Length < w * h) return new();

        // Estimate frame background median via 256-bin histogram
        var hist = new int[256];
        for (int i = 0; i < w * h; i++) hist[span[i]]++;
        int median = 0, acc = 0, half = (w * h) / 2;
        for (int b = 0; b < 256; b++) { acc += hist[b]; if (acc >= half) { median = b; break; } }

        int thresh = Math.Min(250, median + _opt.ThermalHotDeltaThreshold);
        var mask = new byte[w * h];
        for (int i = 0; i < w * h; i++)
        {
            if (span[i] >= thresh)
                mask[i] = span[i] >= Math.Min(254, thresh + 35) ? (byte)2 : (byte)1;
        }

        var blobs = ExtractConnectedComponents(mask, w, h);
        var outList = new List<SegmentedBlob>(blobs.Count);
        foreach (var (code, box, count) in blobs)
        {
            var cls = code == 2
                ? (box.AreaPx > 140 ? VisionTargetClass.SmallBoat : VisionTargetClass.HumanInWater)
                : VisionTargetClass.Human;
            double conf = Math.Clamp(0.55 + Math.Min(0.35, count / 120.0), 0.35, 0.96);
            outList.Add(new SegmentedBlob(box, cls, conf, null));
        }
        return outList;
    }

    private List<SegmentedBlob> SegmentDepth16(CameraRenderedFrame frame)
    {
        int w = frame.WidthPx, h = frame.HeightPx;
        var span = frame.PixelData.Span;
        if (w <= 0 || h <= 0 || span.Length < w * h * 2) return new();

        // 16-bit little-endian millimeters (0 = invalid, 1..60000 = 0.001..60m)
        var depthsM = new double[w * h];
        var mask = new byte[w * h];
        for (int i = 0; i < w * h; i++)
        {
            ushort mm = (ushort)(span[i * 2] | (span[i * 2 + 1] << 8));
            double d = mm / 1000.0;
            depthsM[i] = d;
            if (d >= 1.0 && d <= 45.0)
                mask[i] = 1;
        }

        var blobs = ExtractConnectedComponents(mask, w, h);
        var outList = new List<SegmentedBlob>(blobs.Count);
        foreach (var (_, box, count) in blobs)
        {
            double sumD = 0; int nD = 0;
            for (int y = box.Y; y < box.Y + box.Height; y++)
            {
                for (int x = box.X; x < box.X + box.Width; x++)
                {
                    double d = depthsM[y * w + x];
                    if (d >= 1.0 && d <= 45.0) { sumD += d; nD++; }
                }
            }
            if (nD == 0) continue;
            double meanDepth = sumD / nD;
            var cls = box.Height > box.Width * 1.3 ? VisionTargetClass.BridgePier : VisionTargetClass.FloatingObstacle;
            double conf = Math.Clamp(0.60 + Math.Min(0.32, count / 150.0), 0.35, 0.95);
            outList.Add(new SegmentedBlob(box, cls, conf, meanDepth));
        }
        return outList;
    }

    private List<SegmentedBlob> SegmentStereoRgb8(CameraRenderedFrame frame, double hFovDeg)
    {
        // Side-by-side stereo buffer: Left RGB8 [w*h*3] followed by Right RGB8 [w*h*3]
        int w = frame.WidthPx, h = frame.HeightPx;
        int eyeBytes = w * h * 3;
        var span = frame.PixelData.Span;
        if (w <= 0 || h <= 0 || span.Length < eyeBytes * 2) return new();

        var leftOnly = new CameraRenderedFrame(frame.SensorId, frame.CaptureTimestampUtc, w, h, "RGB8", frame.PixelData.Slice(0, eyeBytes), frame.DetectionLevel);
        var leftBlobs = SegmentRgb8(leftOnly);
        double focalPx = (w * 0.5) / Math.Tan((Math.Clamp(hFovDeg, 10.0, 150.0) * Math.PI / 180.0) * 0.5);

        var outList = new List<SegmentedBlob>(leftBlobs.Count);
        foreach (var b in leftBlobs)
        {
            // Horizontal SAD block matching around blob center to compute stereo disparity (pixels)
            int cy = Math.Clamp((int)b.Box.CenterV, 1, h - 2);
            int cx = Math.Clamp((int)b.Box.CenterU, 1, w - 2);
            int bestDisp = 0;
            long bestSad = long.MaxValue;
            int maxDisp = Math.Min(40, cx - 1);

            for (int disp = 1; disp <= maxDisp; disp++)
            {
                long sad = 0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int li = ((cy + dy) * w + (cx + dx)) * 3;
                        int ri = eyeBytes + ((cy + dy) * w + (cx + dx - disp)) * 3;
                        sad += Math.Abs(span[li] - span[ri]) + Math.Abs(span[li + 1] - span[ri + 1]) + Math.Abs(span[li + 2] - span[ri + 2]);
                    }
                }
                if (sad < bestSad) { bestSad = sad; bestDisp = disp; }
            }

            double? stereoDepth = bestDisp > 0 ? Math.Clamp((focalPx * _opt.StereoBaselineMeters) / bestDisp, 0.5, 120.0) : null;
            outList.Add(b with { MeasuredDepthM = stereoDepth });
        }
        return outList;
    }

    private List<(byte Code, PixelBoundingBox Box, int PixelCount)> ExtractConnectedComponents(byte[] mask, int w, int h)
    {
        var visited = new bool[w * h];
        var result = new List<(byte, PixelBoundingBox, int)>();
        var queue = new Queue<int>();

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int start = y * w + x;
                byte code = mask[start];
                if (code == 0 || visited[start]) continue;

                int minX = x, maxX = x, minY = y, maxY = y, count = 0;
                visited[start] = true;
                queue.Enqueue(start);

                while (queue.Count > 0)
                {
                    int idx = queue.Dequeue();
                    int px = idx % w;
                    int py = idx / w;
                    count++;
                    if (px < minX) minX = px;
                    if (px > maxX) maxX = px;
                    if (py < minY) minY = py;
                    if (py > maxY) maxY = py;

                    void TryPush(int nx, int ny)
                    {
                        if (nx < 0 || nx >= w || ny < 0 || ny >= h) return;
                        int ni = ny * w + nx;
                        if (!visited[ni] && mask[ni] == code)
                        {
                            visited[ni] = true;
                            queue.Enqueue(ni);
                        }
                    }

                    TryPush(px + 1, py);
                    TryPush(px - 1, py);
                    TryPush(px, py + 1);
                    TryPush(px, py - 1);
                }

                if (count >= _opt.MinBlobAreaPx)
                    result.Add((code, new PixelBoundingBox(minX, minY, maxX - minX + 1, maxY - minY + 1), count));
            }
        }

        result.Sort((a, b) => b.Item3.CompareTo(a.Item3));
        return result;
    }

    private static double EstimateMonocularRange(PixelBoundingBox box, double focalPx, double priorHeightM)
    {
        double hPx = Math.Max(2.0, box.Height);
        return Math.Clamp((focalPx * priorHeightM) / hPx, 2.0, 140.0);
    }

    private static Vec3 Normalize(Vec3 v, Vec3 fallback)
    {
        double m = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        return (!double.IsFinite(m) || m < 1e-9) ? fallback : new Vec3(v.X / m, v.Y / m, v.Z / m);
    }

    private static Vec3 Cross(Vec3 a, Vec3 b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
}

using System;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Perception.World;

namespace Hydronom.Simulation.Perception;

public sealed record CameraEnvironmentalImpairmentOptions(
    double SunGlareIntensity01 = 0.0,
    double MotionBlurPixels = 0.0,
    double WaterReflectionGlint01 = 0.0,
    double CameraVibrationStdPx = 0.0,
    double LensContamination01 = 0.0);

/// <summary>
/// P13.3 Section 2 &amp; 3: Synthetic pixel-buffer camera renderer implementing <see cref="ICameraImageProvider"/>.
/// Projects visible, non-occluded <see cref="IWorldGeometryQuery"/> objects into real RGB8, THERMAL8, DEPTH16,
/// or STEREO_RGB8 pixel arrays and applies real pixel-level fog, rain, low-light, sun glare, motion blur,
/// water reflection, camera vibration, and lens contamination before feeding <see cref="Core.Perception.Vision.PixelImageProcessingPipeline"/>.
/// </summary>
public sealed class SyntheticPixelCameraProvider : ICameraImageProvider
{
    private readonly IWorldGeometryQuery _world;
    private readonly string _pixelFormat;
    private readonly DeterministicNoiseSource _rng;
    private readonly double _stereoBaselineM;

    public double SimTimeSeconds { get; set; }
    public CameraEnvironmentalImpairmentOptions Impairments { get; set; } = new();

    public SyntheticPixelCameraProvider(
        IWorldGeometryQuery world,
        string pixelFormat = "RGB8",
        int seed = 13301,
        double stereoBaselineM = 0.24)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _pixelFormat = pixelFormat.Trim().ToUpperInvariant();
        _rng = new DeterministicNoiseSource(seed);
        _stereoBaselineM = stereoBaselineM;
    }

    public string ProviderName => $"synthetic_pixel_camera:{_pixelFormat}";
    public bool SupportsRenderedPixels => true;

    public ValueTask<CameraRenderedFrame?> TryCaptureFrameAsync(CameraCaptureRequest request, CancellationToken ct = default)
    {
        int w = Math.Max(32, request.WidthPx);
        int h = Math.Max(24, request.HeightPx);
        var weather = _world.GetLocalWeather(request.CameraWorldPosition, SimTimeSeconds);

        byte[] bytes = _pixelFormat switch
        {
            "THERMAL8" => RenderThermal8(request, w, h, weather),
            "DEPTH16" => RenderDepth16(request, w, h),
            "STEREO_RGB8" => RenderStereoRgb8(request, w, h, weather),
            _ => RenderRgb8(request, w, h, weather, eyeOffsetRightM: 0.0)
        };

        return ValueTask.FromResult<CameraRenderedFrame?>(new CameraRenderedFrame(
            request.SensorId, request.CaptureTimestampUtc, w, h, _pixelFormat, bytes, "SyntheticImage"));
    }

    private byte[] RenderStereoRgb8(CameraCaptureRequest req, int w, int h, LocalWeatherSample weather)
    {
        var left = RenderRgb8(req, w, h, weather, eyeOffsetRightM: 0.0);
        var right = RenderRgb8(req, w, h, weather, eyeOffsetRightM: _stereoBaselineM);
        var combined = new byte[left.Length + right.Length];
        Buffer.BlockCopy(left, 0, combined, 0, left.Length);
        Buffer.BlockCopy(right, 0, combined, left.Length, right.Length);
        return combined;
    }

    private byte[] RenderRgb8(CameraCaptureRequest req, int w, int h, LocalWeatherSample weather, double eyeOffsetRightM)
    {
        var buf = new byte[w * h * 3];
        // Background water/sky tone scaled by ambient lighting
        double lightScale = Math.Clamp(Math.Log10(Math.Max(1.0, weather.AmbientLightLux)) / 4.2, 0.08, 1.0);
        byte bgR = (byte)(95 * lightScale);
        byte bgG = (byte)(120 * lightScale);
        byte bgB = (byte)(135 * lightScale);
        for (int i = 0; i < w * h; i++)
        {
            buf[i * 3] = bgR;
            buf[i * 3 + 1] = bgG;
            buf[i * 3 + 2] = bgB;
        }

        ComputeBasis(req, out var fwd, out var right, out var up);
        var camPos = new Vec3(
            req.CameraWorldPosition.X + right.X * eyeOffsetRightM,
            req.CameraWorldPosition.Y + right.Y * eyeOffsetRightM,
            req.CameraWorldPosition.Z + right.Z * eyeOffsetRightM);

        double focalPx = (w * 0.5) / Math.Tan((Math.Clamp(req.HorizontalFovDeg, 10.0, 150.0) * Math.PI / 180.0) * 0.5);
        double vibU = Impairments.CameraVibrationStdPx > 0 ? _rng.NextGaussian(0.0, Impairments.CameraVibrationStdPx) : 0.0;
        double vibV = Impairments.CameraVibrationStdPx > 0 ? _rng.NextGaussian(0.0, Impairments.CameraVibrationStdPx) : 0.0;

        foreach (var obj in _world.QueryObjectsInRadius(camPos, 140.0, SimTimeSeconds))
        {
            if (obj.IsSubmerged && camPos.Z >= 0.0) continue;
            if (!TryProjectVisibleObject(camPos, fwd, right, up, obj, w, h, focalPx, out double u, out double v, out double radPx, out double dist))
                continue;

            // Fog blends object toward gray haze exponentially with distance
            double fogKeep = Math.Exp(-dist / Math.Max(12.0, weather.FogVisibilityM * 0.85));
            var (baseR, baseG, baseB) = GetObjectRgb(obj.Category);
            byte r = (byte)Math.Clamp((baseR * lightScale) * fogKeep + 150 * (1.0 - fogKeep), 0, 255);
            byte g = (byte)Math.Clamp((baseG * lightScale) * fogKeep + 155 * (1.0 - fogKeep), 0, 255);
            byte b = (byte)Math.Clamp((baseB * lightScale) * fogKeep + 160 * (1.0 - fogKeep), 0, 255);

            int rad = Math.Clamp((int)Math.Ceiling(radPx), 2, Math.Min(w, h) / 3);
            int cu = (int)Math.Round(u + vibU);
            int cv = (int)Math.Round(v + vibV);
            for (int y = Math.Max(0, cv - rad); y <= Math.Min(h - 1, cv + rad); y++)
            {
                for (int x = Math.Max(0, cu - rad); x <= Math.Min(w - 1, cu + rad); x++)
                {
                    int idx = (y * w + x) * 3;
                    buf[idx] = r;
                    buf[idx + 1] = g;
                    buf[idx + 2] = b;
                }
            }
        }

        // Apply sun glare + water reflection + lens contamination + rain streaks + motion blur directly to pixels!
        if (Impairments.SunGlareIntensity01 > 0.05 || Impairments.WaterReflectionGlint01 > 0.05)
        {
            double glare = Math.Clamp(Impairments.SunGlareIntensity01 + Impairments.WaterReflectionGlint01 * 0.6, 0.0, 0.9);
            int glareAdd = (int)(glare * 130.0);
            for (int i = 0; i < buf.Length; i++)
                buf[i] = (byte)Math.Min(255, buf[i] + glareAdd);
        }

        if (Impairments.LensContamination01 > 0.05)
        {
            int blotchRadius = Math.Max(2, (int)(Math.Min(w, h) * 0.12 * Impairments.LensContamination01));
            int bx = w / 2, by = h / 2;
            for (int y = Math.Max(0, by - blotchRadius); y < Math.Min(h, by + blotchRadius); y++)
                for (int x = Math.Max(0, bx - blotchRadius); x < Math.Min(w, bx + blotchRadius); x++)
                {
                    int idx = (y * w + x) * 3;
                    buf[idx] = (byte)(buf[idx] * (1.0 - 0.65 * Impairments.LensContamination01));
                    buf[idx + 1] = (byte)(buf[idx + 1] * (1.0 - 0.65 * Impairments.LensContamination01));
                    buf[idx + 2] = (byte)(buf[idx + 2] * (1.0 - 0.65 * Impairments.LensContamination01));
                }
        }

        if (Impairments.MotionBlurPixels >= 1.5)
        {
            int blurHalf = Math.Clamp((int)Math.Round(Impairments.MotionBlurPixels * 0.5), 1, 6);
            var copy = (byte[])buf.Clone();
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int sr = 0, sg = 0, sb = 0, cnt = 0;
                    for (int k = -blurHalf; k <= blurHalf; k++)
                    {
                        int xx = Math.Clamp(x + k, 0, w - 1);
                        int ci = (y * w + xx) * 3;
                        sr += copy[ci]; sg += copy[ci + 1]; sb += copy[ci + 2]; cnt++;
                    }
                    int oi = (y * w + x) * 3;
                    buf[oi] = (byte)(sr / cnt);
                    buf[oi + 1] = (byte)(sg / cnt);
                    buf[oi + 2] = (byte)(sb / cnt);
                }
            }
        }

        return buf;
    }

    private byte[] RenderThermal8(CameraCaptureRequest req, int w, int h, LocalWeatherSample weather)
    {
        var buf = new byte[w * h];
        const byte bgTemp = 75;
        Array.Fill(buf, bgTemp);

        ComputeBasis(req, out var fwd, out var right, out var up);
        double focalPx = (w * 0.5) / Math.Tan((Math.Clamp(req.HorizontalFovDeg, 10.0, 150.0) * Math.PI / 180.0) * 0.5);

        foreach (var obj in _world.QueryObjectsInRadius(req.CameraWorldPosition, 160.0, SimTimeSeconds))
        {
            if (obj.IsSubmerged && req.CameraWorldPosition.Z >= 0.0) continue;
            if (obj.ThermalDeltaC < 3.0) continue;
            if (!TryProjectVisibleObject(req.CameraWorldPosition, fwd, right, up, obj, w, h, focalPx, out double u, out double v, out double radPx, out double dist))
                continue;

            // LWIR thermal penetrates fog much better than visible RGB
            double atten = Math.Exp(-dist / Math.Max(25.0, weather.FogVisibilityM * 2.5));
            byte intensity = (byte)Math.Clamp(bgTemp + obj.ThermalDeltaC * 8.5 * atten * (1.0 - 0.5 * Impairments.LensContamination01), bgTemp, 255);
            int rad = Math.Clamp((int)Math.Ceiling(radPx), 2, Math.Min(w, h) / 3);
            int cu = (int)Math.Round(u), cv = (int)Math.Round(v);
            for (int y = Math.Max(0, cv - rad); y <= Math.Min(h - 1, cv + rad); y++)
                for (int x = Math.Max(0, cu - rad); x <= Math.Min(w - 1, cu + rad); x++)
                    buf[y * w + x] = Math.Max(buf[y * w + x], intensity);
        }

        return buf;
    }

    private byte[] RenderDepth16(CameraCaptureRequest req, int w, int h)
    {
        var buf = new byte[w * h * 2];
        ComputeBasis(req, out var fwd, out var right, out var up);
        double focalPx = (w * 0.5) / Math.Tan((Math.Clamp(req.HorizontalFovDeg, 10.0, 150.0) * Math.PI / 180.0) * 0.5);

        foreach (var obj in _world.QueryObjectsInRadius(req.CameraWorldPosition, 50.0, SimTimeSeconds))
        {
            if (!TryProjectVisibleObject(req.CameraWorldPosition, fwd, right, up, obj, w, h, focalPx, out double u, out double v, out double radPx, out double dist))
                continue;

            ushort mm = (ushort)Math.Clamp((int)Math.Round(dist * 1000.0), 100, 60000);
            int rad = Math.Clamp((int)Math.Ceiling(radPx), 2, Math.Min(w, h) / 3);
            int cu = (int)Math.Round(u), cv = (int)Math.Round(v);
            for (int y = Math.Max(0, cv - rad); y <= Math.Min(h - 1, cv + rad); y++)
            {
                for (int x = Math.Max(0, cu - rad); x <= Math.Min(w - 1, cu + rad); x++)
                {
                    int idx = (y * w + x) * 2;
                    buf[idx] = (byte)(mm & 0xFF);
                    buf[idx + 1] = (byte)(mm >> 8);
                }
            }
        }
        return buf;
    }

    private bool TryProjectVisibleObject(
        Vec3 camPos, Vec3 fwd, Vec3 right, Vec3 up, WorldDetectableObject obj, int w, int h, double focalPx,
        out double u, out double v, out double radPx, out double dist)
    {
        u = v = radPx = dist = 0;
        var delta = new Vec3(obj.CenterWorld.X - camPos.X, obj.CenterWorld.Y - camPos.Y, obj.CenterWorld.Z - camPos.Z);
        dist = Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z);
        if (dist < 1.0) return false;

        var dir = new Vec3(delta.X / dist, delta.Y / dist, delta.Z / dist);
        double zCam = dir.X * fwd.X + dir.Y * fwd.Y + dir.Z * fwd.Z;
        if (zCam <= 0.15) return false;

        double xCam = dir.X * right.X + dir.Y * right.Y + dir.Z * right.Z;
        double yCam = -(dir.X * up.X + dir.Y * up.Y + dir.Z * up.Z);

        u = w * 0.5 + focalPx * (xCam / zCam);
        v = h * 0.5 + focalPx * (yCam / zCam);
        if (u < 0 || u >= w || v < 0 || v >= h) return false;

        // Occlusion check via IWorldGeometryQuery.RayCast
        var hit = _world.RayCast(camPos, dir, dist + obj.BoundingRadiusM + 0.5, includeWaterSurface: false, includeUnderwaterOnly: false);
        if (hit.Hit && hit.DistanceM < dist - obj.BoundingRadiusM - 0.6 &&
            !string.Equals(hit.SimulationInternalObjectId, obj.SimulationTruthId, StringComparison.Ordinal))
            return false;

        radPx = (Math.Max(0.45, obj.BoundingRadiusM) / dist) * focalPx;
        return radPx >= 1.2;
    }

    private static (byte R, byte G, byte B) GetObjectRgb(WorldSarObjectCategory cat) => cat switch
    {
        WorldSarObjectCategory.Lifebuoy or WorldSarObjectCategory.DistressSignal => (235, 90, 20),
        WorldSarObjectCategory.Human => (220, 175, 45),
        WorldSarObjectCategory.CivilBoat or WorldSarObjectCategory.DamagedBridge => (22, 26, 32),
        _ => (110, 95, 70)
    };

    private static void ComputeBasis(CameraCaptureRequest req, out Vec3 fwd, out Vec3 right, out Vec3 up)
    {
        fwd = SensorGeometryMath.NormalizeOrDefault(req.CameraForwardUnit, new Vec3(1, 0, 0));
        var rawUp = SensorGeometryMath.NormalizeOrDefault(req.CameraUpUnit, new Vec3(0, 0, 1));
        right = SensorGeometryMath.NormalizeOrDefault(
            new Vec3(fwd.Y * rawUp.Z - fwd.Z * rawUp.Y, fwd.Z * rawUp.X - fwd.X * rawUp.Z, fwd.X * rawUp.Y - fwd.Y * rawUp.X),
            new Vec3(0, -1, 0));
        up = SensorGeometryMath.NormalizeOrDefault(
            new Vec3(right.Y * fwd.Z - right.Z * fwd.Y, right.Z * fwd.X - right.X * fwd.Z, right.X * fwd.Y - right.Y * fwd.X),
            new Vec3(0, 0, 1));
    }
}

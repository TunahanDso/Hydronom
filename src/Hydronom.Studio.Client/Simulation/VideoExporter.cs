using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.Simulation;

public enum VideoFormat { Mp4, Png }

/// <summary>One recording to draw again. Times are simulated seconds; the end does not belong to the picture sequence.</summary>
/// <param name="Camera">Used as it stands now. The export works on a copy.</param>
public sealed record VideoRequest(SimulationRun Run, VizSceneDomainV1 Domain, byte[] VehicleModel, ViewportCamera Camera, ViewportLayers Layers,
    ViewportAtmosphere Atmosphere, VideoFormat Format, int Width, int Height, int Fps, double From, double To, string Output)
{
    public int Frames => FrameCount(From, To, Fps);
    public static int FrameCount(double from, double to, int fps) => (int)Math.Max(0, Math.Ceiling((to - from) * fps - 1e-6));
}

/// <summary>Finds FFmpeg. Studio does not contain it, and never takes another one than the operator named.</summary>
public static class VideoEncoder
{
    public const string Variable = "HYDRONOM_FFMPEG";

    public static string? Locate(string chosen, string baseDirectory)
    {
        string name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        foreach (string? named in new[] { chosen, Environment.GetEnvironmentVariable(Variable) })
            if (!string.IsNullOrWhiteSpace(named)) return File.Exists(named) ? Path.GetFullPath(named) : null;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Prepend(baseDirectory)
            .Where(Path.IsPathFullyQualified).Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists);
    }
}

/// <summary>
/// Streams the frames of a recording to the offline <c>hydronom-viz-worker</c>. The worker gives a file its final name only after it
/// decoded the expected frames, so a failed or cancelled export leaves nothing that looks finished.
/// </summary>
public static class VideoExporter
{
    public static string WorkerPath(string baseDirectory) =>
        Path.Combine(baseDirectory, "hydronom-viz-worker" + (OperatingSystem.IsWindows() ? ".exe" : ""));

    /// <summary>Returns the codec, or "png".</summary>
    public static async Task<string> ExportAsync(string worker, string? ffmpeg, VideoRequest request, Action<int>? progress, CancellationToken ct)
    {
        if (!File.Exists(worker)) throw new FileNotFoundException("The video worker is not next to Studio. Build with BuildViz=true.", worker);
        if (request.Format == VideoFormat.Mp4 && ffmpeg is null) throw new FileNotFoundException("FFmpeg was not found.");
        if (File.Exists(request.Output) || Directory.Exists(request.Output)) throw new IOException($"{request.Output} already exists");
        string partial = request.Format == VideoFormat.Mp4 ? Path.ChangeExtension(request.Output, ".partial.mp4") : request.Output + ".partial";
        if (File.Exists(partial) || Directory.Exists(partial)) throw new IOException($"{partial} already exists");
        Directory.CreateDirectory(Path.GetDirectoryName(request.Output)!);
        string model = Path.GetTempFileName();
        bool finished = false;
        try
        {
            await File.WriteAllBytesAsync(model, request.VehicleModel, ct).ConfigureAwait(false);
            string codec = await RunAsync(worker, ffmpeg, request, model, progress, ct).ConfigureAwait(false);
            finished = request.Format == VideoFormat.Mp4 ? File.Exists(request.Output) : Directory.Exists(request.Output);
            return finished ? codec : throw new IOException("The video worker reported success without a result");
        }
        finally
        {
            File.Delete(model);
            if (!finished)
            {
                if (File.Exists(partial)) File.Delete(partial);
                if (Directory.Exists(partial)) Directory.Delete(partial, true);
            }
        }
    }

    private static async Task<string> RunAsync(string worker, string? ffmpeg, VideoRequest r, string model, Action<int>? progress, CancellationToken ct)
    {
        var info = new ProcessStartInfo(worker) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "record", Path.GetFullPath(r.Output), Text(r.Width), Text(r.Height), Text(r.Fps), Text(r.Frames), model }) info.ArgumentList.Add(argument);
        if (r.Format == VideoFormat.Mp4) info.ArgumentList.Add(ffmpeg!);
        using var process = Process.Start(info) ?? throw new IOException("The video worker did not start");
        try
        {
            string? codec = null;
            var errors = process.StandardError.ReadToEndAsync(ct);
            var output = Task.Run(async () =>
            {
                while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    if (line.StartsWith("frame ", StringComparison.Ordinal)) progress?.Invoke(int.Parse(line.AsSpan(6), CultureInfo.InvariantCulture));
                    else if (line.StartsWith("done ", StringComparison.Ordinal)) codec = line[5..];
                }
            }, ct);
            try
            {
                var stream = process.StandardInput.BaseStream;
                foreach (byte[] frame in Frames(r)) await stream.WriteAsync((byte[])[.. frame, (byte)'\n'], ct).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException) { } // The worker stopped early. Its exit code and message say why.
            await output.ConfigureAwait(false);
            string error = (await errors.ConfigureAwait(false)).Trim();
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode == 0 && codec != null ? codec : throw new IOException($"The video worker failed ({process.ExitCode}): {error}");
        }
        catch
        {
            if (!process.HasExited) process.Kill(true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); // Its files can be deleted only then.
            throw;
        }
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>One JSON line for each picture: the camera, the path since the picture before, and the scene.</summary>
    public static IEnumerable<byte[]> Frames(VideoRequest r)
    {
        var camera = r.Camera.Detach();
        int drawnTo = 0;
        for (int i = 0; i < r.Frames; i++)
        {
            double t = r.From + (double)i / r.Fps;
            var s = r.Run.Sample(t)!;
            int index = r.Run.IndexAt(t);
            camera.Advance(i == 0 ? 0 : 1.0 / r.Fps, new(s.Position.X, s.Position.Y, s.Position.Z, s.YawDeg, t));
            var v = camera.ToNative(r.Layers, r.Atmosphere, t);
            var twin = r.Layers.HasFlag(ViewportLayers.Twin) ? r.Run.TwinPath(index) : null;
            yield return JsonSerializer.SerializeToUtf8Bytes(new
            {
                camera = v.Camera, orthographic = (v.Flags & 1) != 0, trackVehicle = (v.Flags & 2) != 0, layers = v.Layers, target = new[] { v.TargetX, v.TargetY, v.TargetZ },
                yawDeg = v.YawDeg, pitchDeg = v.PitchDeg, distanceM = v.DistanceM, fovDeg = v.FovDeg, timeS = v.TimeS, waveAmplitudeM = v.WaveAmplitudeM, visibilityM = v.VisibilityM,
                sunAzimuthDeg = v.SunAzimuthDeg, sunElevationDeg = v.SunElevationDeg, floorDepthM = v.FloorDepthM,
                trail = Enumerable.Range(drawnTo, index + 1 - drawnTo).Select(k => r.Run[k].Position).Select(p => new[] { p.X, p.Y, p.Z }),
                scene = System.Text.Encoding.UTF8.GetString(SimulationScene.Build(s, r.Run.Mission, r.Domain, i + 1, 0, r.Run.World, twin, r.Run).ToCanonicalUtf8())
            });
            drawnTo = index + 1;
        }
    }
}

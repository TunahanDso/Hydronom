using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Projects;
using Hydronom.Studio.Client.Simulation;
using Hydronom.Studio.Client.Vehicles;
using Hydronom.Studio.Client.Visualization;
using Xunit;

namespace Hydronom.Studio.Tests;

public sealed class VideoExportTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), $"hydronom-video-{Guid.NewGuid():N}");
    private static readonly string? Worker = Environment.GetEnvironmentVariable("HYDRONOM_VIDEO_WORKER");
    public VideoExportTests() => Directory.CreateDirectory(_home);
    public void Dispose() => Directory.Delete(_home, true);

    private static SimulationRun Run(double seconds)
    {
        var mission = StudioProject.MaveraSample.ToMission();
        var run = new SimulationRun(mission, 0.78, DateTimeOffset.UnixEpoch);
        for (int i = 1; i * 0.05 <= seconds + 1e-9; i++) run.Append(new(1, mission.ProfileId, "v", i, i * 0.05, new(i * 0.05, 0, 0), 0, 0, i * 0.5, "AUTO"));
        return run;
    }

    private static byte[] Model()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Hydronom.sln"))) at = at.Parent;
        return VehicleProfileCatalog.Load(Path.Combine(at.FullName, "src", "Hydronom.Runtime", "Vehicles", "Profiles", StudioProject.MaveraSample.ProfileId)).RenderModelUtf8;
    }

    private VideoRequest Request(VideoFormat format, string name, double seconds = 1, int fps = 30, ViewportCameraKind camera = ViewportCameraKind.Follow)
    {
        var eye = new ViewportCamera();
        eye.Select(camera, 1.35);
        return new(Run(seconds), VizSceneDomainV1.SurfaceSea, Model(), eye, ViewportLayers.Default, new(), format, 640, 360, fps, 0, seconds, Path.Combine(_home, "out", name));
    }

    [Theory]
    [InlineData(0, 1, 30, 30)]
    [InlineData(0, 63.7, 30, 1911)]
    [InlineData(0, 63.7, 60, 3822)]
    [InlineData(1.5, 1.51, 60, 1)]
    [InlineData(2, 2, 60, 0)]
    public void FrameCount_CoversTheRangeWithoutItsEnd(double from, double to, int fps, int frames) => Assert.Equal(frames, VideoRequest.FrameCount(from, to, fps));

    [Fact]
    public void Frames_FollowTheRecording_AndCarryItsWholePathOnce()
    {
        var request = Request(VideoFormat.Png, "x", 2, 60) with { From = 0.5 };
        var frames = VideoExporter.Frames(request).Select(f => JsonDocument.Parse(f).RootElement).ToArray();
        Assert.Equal(90, frames.Length);
        Assert.DoesNotContain(VideoExporter.Frames(request), f => f.Contains((byte)'\n'));
        for (int i = 0; i < frames.Length; i++)
        {
            double t = 0.5 + i / 60.0;
            var scene = JsonDocument.Parse(frames[i].GetProperty("scene").GetString()!).RootElement;
            Assert.Equal(t, frames[i].GetProperty("timeS").GetDouble(), 9);
            Assert.Equal(t, scene.GetProperty("vehicles")[0].GetProperty("x").GetDouble(), 6); // The vehicle moves at 1 m/s.
        }
        Assert.Equal(10, frames[0].GetProperty("trail").GetArrayLength());
        Assert.Equal(request.Run.IndexAt(0.5 + 89 / 60.0) + 1, frames.Sum(f => f.GetProperty("trail").GetArrayLength()));
        Assert.False(request.Camera.InTransition);
    }

    [Fact]
    public async Task MissingTools_StopTheExport_AndLeaveNoFile()
    {
        string tool = Path.Combine(_home, "tool");
        var request = Request(VideoFormat.Mp4, "a.mp4");
        await Assert.ThrowsAsync<FileNotFoundException>(() => VideoExporter.ExportAsync(tool, tool, request, null, default));
        File.WriteAllText(tool, "");
        Assert.Contains("FFmpeg", (await Assert.ThrowsAsync<FileNotFoundException>(() => VideoExporter.ExportAsync(tool, null, request, null, default))).Message);
        Assert.False(Directory.Exists(Path.Combine(_home, "out")));

        // A tool that the operator named is never replaced by another one.
        Assert.Null(VideoEncoder.Locate(Path.Combine(_home, "gone"), _home));
        Assert.Equal(tool, VideoEncoder.Locate(tool, _home));
    }

    /// <summary>Needs the native worker and a graphics adapter: scripts/check-sil-video.sh sets both variables.</summary>
    [Fact]
    public async Task RealWorker_WritesCheckedFiles_AndNothingAfterAFailureOrCancel()
    {
        if (Worker is null) return;
        string? ffmpeg = VideoEncoder.Locate("", AppContext.BaseDirectory);
        Assert.NotNull(ffmpeg);
        int seen = 0;
        var png = Request(VideoFormat.Png, "frames");
        Assert.Equal("png", await VideoExporter.ExportAsync(Worker, null, png, n => seen = n, default));
        Assert.Equal((30, 30), (seen, Directory.GetFiles(png.Output, "frame_*.png").Length));
        foreach (int fps in new[] { 30, 60 })
        {
            var mp4 = Request(VideoFormat.Mp4, $"v{fps}.mp4", fps: fps);
            Assert.Contains(await VideoExporter.ExportAsync(Worker, ffmpeg, mp4, null, default), new[] { "libx264", "libopenh264", "h264_mf", "mpeg4" });
            Assert.True(new FileInfo(mp4.Output).Length > 10_000);
        }
        if (Environment.GetEnvironmentVariable("HYDRONOM_VIDEO_KEEP") is { Length: > 0 } keep)
            foreach (string file in Directory.GetFiles(Path.Combine(_home, "out"), "*.mp4")) File.Copy(file, Path.Combine(keep, Path.GetFileName(file)));

        // The worker itself is an executable that is not FFmpeg.
        var broken = Request(VideoFormat.Mp4, "broken.mp4");
        await Assert.ThrowsAsync<IOException>(() => VideoExporter.ExportAsync(Worker, Worker, broken, null, default));
        using var cancel = new CancellationTokenSource();
        var cancelled = Request(VideoFormat.Mp4, "cancelled.mp4", 20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => VideoExporter.ExportAsync(Worker, ffmpeg, cancelled, n => { if (n == 10) cancel.Cancel(); }, cancel.Token));
        Assert.Equal(["frames", "v30.mp4", "v60.mp4"], Directory.GetFileSystemEntries(Path.Combine(_home, "out")).Select(Path.GetFileName).Order());
    }
}

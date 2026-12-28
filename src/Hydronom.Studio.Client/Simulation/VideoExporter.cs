using System.Diagnostics;

namespace Hydronom.Studio.Client.Simulation;

/// <summary>Runs the offline <c>hydronom-viz-worker</c>. Cancelling ends only the process started here.</summary>
public static class VideoExporter
{
    public static string WorkerPath(string baseDirectory) =>
        Path.Combine(baseDirectory, "hydronom-viz-worker" + (OperatingSystem.IsWindows() ? ".exe" : ""));

    public static async Task<string> ExportAsync(string worker, string sceneFile, string outputDirectory, string? modelFile, CancellationToken ct)
    {
        if (!File.Exists(worker)) throw new FileNotFoundException("The video worker is not next to Studio. Build with BuildViz=true.", worker);
        var info = new ProcessStartInfo(worker) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in new[] { Path.GetFullPath(sceneFile), Path.GetFullPath(outputDirectory), "mp4" }) info.ArgumentList.Add(argument);
        if (modelFile != null) info.ArgumentList.Add(Path.GetFullPath(modelFile));
        using var process = Process.Start(info) ?? throw new IOException("Video worker did not start");
        try
        {
            string error = await process.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            string video = Path.Combine(outputDirectory, "replay.mp4");
            return process.ExitCode == 0 && File.Exists(video) ? video
                : throw new IOException($"Video worker failed ({process.ExitCode}): {error.Trim()}");
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(true);
            throw;
        }
    }
}

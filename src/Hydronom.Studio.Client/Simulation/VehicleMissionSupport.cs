using System.Diagnostics;
using System.Text.Json;
using Hydronom.Contracts;

namespace Hydronom.Studio.Client.Simulation;

/// <summary>Asks the Runtime for its own verdict on a vehicle package. Studio does not repeat the rules.</summary>
public sealed class RuntimeProfileInspector(string runtimeDll)
{
    /// <param name="profilesRoot">Folder of the package when it is not one of the shipped packages.</param>
    public async Task<SilProfileReportV2> InspectAsync(string profileId, string? profilesRoot, CancellationToken ct)
    {
        if (!File.Exists(runtimeDll)) throw new FileNotFoundException($"Runtime not found: {runtimeDll}");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, ArgumentList = { runtimeDll, "--sil-route" }
        };
        using var process = Process.Start(start) ?? throw new IOException("Could not start Runtime");
        string? lastError = null;
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) lastError = e.Data; };
        process.BeginErrorReadLine();
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new SilProfileQueryV2(2, SilProfileQueryV2.ProfileReport, profileId, profilesRoot)).AsMemory(), limit.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            string? json = await process.StandardOutput.ReadLineAsync(limit.Token).ConfigureAwait(false);
            return json is null ? throw new IOException(lastError ?? "Runtime gave no profile report")
                : JsonSerializer.Deserialize<SilProfileReportV2>(json) is { Version: 2, Errors: not null, Warnings: not null, Legs: not null } report && report.ProfileId == profileId
                    ? report : throw new InvalidDataException("Inconsistent profile report");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("The Runtime did not answer in 20 s"); }
        finally { if (!process.HasExited) process.Kill(true); }
    }
}

public static class MissionGeometry
{
    /// <summary>Planned points. A vertical leg stays above or below the point before it; the start is the origin.</summary>
    public static Vector3SiV1[] Path(IEnumerable<SilLegV2> legs)
    {
        double x = 0, y = 0;
        return legs.Select(l =>
        {
            if (!l.IsVertical) (x, y) = (l.X, l.Y);
            return new Vector3SiV1(x, y, l.Z);
        }).ToArray();
    }

    public static double Length(IEnumerable<SilLegV2> legs)
    {
        double total = 0;
        var from = new Vector3SiV1(0, 0, 0);
        foreach (var p in Path(legs)) { total += SimulationRun.Distance(from, p); from = p; }
        return total;
    }
}

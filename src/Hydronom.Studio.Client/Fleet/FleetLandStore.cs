using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Hydronom.Contracts;
using Hydronom.Studio.Client.Visualization;

namespace Hydronom.Studio.Client.Fleet;

/// <summary>
/// The whole land of a river basin for the pictures. A record carries only a coarse grid, and the seed makes the rest; the simulator writes it once into a folder.
/// Land that does not fit the heights of the record, for example from another version of the simulator, is not shown.
/// </summary>
public static class FleetLandStore
{
    /// <summary>Half a centimetre is lost in the file, and as much in the record.</summary>
    private const double SameM = 0.02;

    public static async Task<SceneLand?> LoadAsync(string program, FleetSceneV1 scene, string folder, CancellationToken stop)
    {
        if (scene.Basin is not { } basin) return null;
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"land-{basin.Seed}-{File.GetLastWriteTimeUtc(program).Ticks:x}.json");
        if (!File.Exists(file)) await WriteAsync(program, basin.Seed, file, stop).ConfigureAwait(false);
        byte[] text = await File.ReadAllBytesAsync(file, stop).ConfigureAwait(false);
        var land = JsonSerializer.Deserialize<FleetLandV1>(text) ?? throw new InvalidDataException("The land is empty");
        if (Misfit(land, scene) is not (<= SameM and var _)) throw new InvalidDataException($"The land of seed {basin.Seed} does not fit this record");
        return new(text, JsonSerializer.SerializeToUtf8Bytes(basin));
    }

    /// <summary>Largest difference of the heights where both grids have a point. Null when they share none.</summary>
    public static double? Misfit(FleetLandV1 land, FleetSceneV1 scene)
    {
        var near = land.Near;
        var heights = MemoryMarshal.Cast<byte, int>(near.HeightsCm);
        double? worst = null;
        for (int j = 0; j < scene.GridRows; j++)
            for (int i = 0; i < scene.GridColumns; i++)
            {
                double x = (scene.GridMinX + i * scene.GridStepM - near.MinM) / near.StepM, y = (scene.GridMinY + j * scene.GridStepM - near.MinM) / near.StepM;
                int c = (int)Math.Round(x), r = (int)Math.Round(y);
                if (Math.Abs(x - c) > 1e-6 || Math.Abs(y - r) > 1e-6 || c < 0 || r < 0 || c >= near.N || r >= near.N) continue;
                worst = Math.Max(worst ?? 0, Math.Abs(heights[r * near.N + c] / 100.0 - scene.GroundZ[j * scene.GridColumns + i]));
            }
        return worst;
    }

    private static async Task WriteAsync(string program, int seed, string file, CancellationToken stop)
    {
        bool managed = program.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo(managed ? "dotnet" : program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(program)! };
        string part = $"{file}.{Environment.ProcessId}.part";
        foreach (string a in (string[])[.. managed ? new[] { program } : [], "land", "--seed", seed.ToString(System.Globalization.CultureInfo.InvariantCulture), "--out", part]) info.ArgumentList.Add(a);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("The fleet simulator did not start");
        try
        {
            string problems = await process.StandardError.ReadToEndAsync(stop).ConfigureAwait(false);
            await process.WaitForExitAsync(stop).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException(problems.Trim());
            File.Move(part, file, overwrite: true);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            File.Delete(part);
        }
    }
}

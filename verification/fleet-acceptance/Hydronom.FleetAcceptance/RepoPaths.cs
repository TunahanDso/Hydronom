using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Hydronom.FleetAcceptance;

public sealed class RepoPaths
{
    public required string Root { get; init; }
    public required string FleetSimDll { get; init; }
    public required string RuntimeDll { get; init; }
    public required string HydRustHost { get; init; }
    public required string Scenario { get; init; }
    public required string LabRoot { get; init; }

    public static RepoPaths Find(string? start = null)
    {
        string dir = Path.GetFullPath(start ?? AppContext.BaseDirectory);
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
        {
            if (File.Exists(Path.Combine(d.FullName, "Hydronom.sln")))
                return FromRoot(d.FullName);
        }
        throw new DirectoryNotFoundException("Hydronom repository root was not found.");
    }

    public static RepoPaths FromRoot(string root)
    {
        string hydrust = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "hydrust-host.exe" : "hydrust-host";
        string[] hydrustPlaces =
        [
            Path.Combine(root, "hydrust", "target", "release", hydrust),
            Path.Combine(root, "hydrust", "target", "debug", hydrust)
        ];
        string? host = hydrustPlaces.FirstOrDefault(File.Exists);
        string fleet = FirstExisting(
            Path.Combine(root, "src", "Hydronom.FleetSim", "bin", "Release", "net8.0", "Hydronom.FleetSim.dll"),
            Path.Combine(root, "src", "Hydronom.FleetSim", "bin", "Debug", "net8.0", "Hydronom.FleetSim.dll"));
        string runtime = FirstExisting(
            Path.Combine(root, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll"),
            Path.Combine(root, "src", "Hydronom.Runtime", "bin", "Debug", "net8.0", "Hydronom.Runtime.dll"));
        return new RepoPaths
        {
            Root = root,
            FleetSimDll = fleet,
            RuntimeDll = runtime,
            HydRustHost = host ?? hydrustPlaces[0],
            Scenario = Path.Combine(root, "src", "Hydronom.FleetSim", "Scenarios", "operation_blue_horizon_v1.json"),
            LabRoot = Path.Combine(root, "verification", "fleet-acceptance")
        };
    }

    public void EnsureBuilt()
    {
        if (!File.Exists(FleetSimDll)) throw new FileNotFoundException("Hydronom.FleetSim is not built.", FleetSimDll);
        if (!File.Exists(RuntimeDll)) throw new FileNotFoundException("Hydronom.Runtime is not built.", RuntimeDll);
        if (!File.Exists(HydRustHost)) throw new FileNotFoundException("hydrust-host is not built.", HydRustHost);
        if (!File.Exists(Scenario)) throw new FileNotFoundException("Blue Horizon scenario is missing.", Scenario);
    }

    public static string GitHead(string root)
    {
        try
        {
            var start = new ProcessStartInfo("git")
            {
                ArgumentList = { "rev-parse", "HEAD" },
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var p = Process.Start(start) ?? throw new InvalidOperationException("git did not start");
            string sha = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(5000);
            return p.ExitCode == 0 && sha.Length >= 7 ? sha : "unknown";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    private static string FirstExisting(params string[] paths) =>
        paths.FirstOrDefault(File.Exists) ?? paths[0];
}

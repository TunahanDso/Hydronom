using System.Diagnostics;

namespace Hydronom.PhysicsValidation;

public static class LabRunner
{
    public const int DefaultSeed = 20261230;
    public const string ProductionBaseCommit = "44c663533402305c7f611c56434aad2d34491bf5";

    public static LabRunResult Run(string hydronomRoot, int seed, string? commitOverride = null)
    {
        string tested = ReadCommit(hydronomRoot);
        string labHead = ReadCommit(FindLabRepoRoot());
        bool productionMatch = ProductionSourcesMatchBase(hydronomRoot);
        string commit = commitOverride ?? tested;
        var profiles = ProfileCatalog.LoadAll(hydronomRoot);
        var ctx = new LabContext
        {
            HydronomRoot = hydronomRoot,
            Commit = commit,
            Seed = seed,
            Profiles = profiles
        };
        var experiments = Experiments.RunAll(ctx);
        var convergence = Convergence.Run(ctx);
        var tests = new List<TestCaseResult>();
        tests.AddRange(SelfChecks.Run());
        foreach (var e in experiments)
        {
            bool passed = e.Outcome == Outcome.Pass;
            tests.Add(new TestCaseResult(
                e.ExperimentId,
                e.Check,
                passed,
                $"{e.Outcome}: {e.MeasuredResult}"));
        }
        return new LabRunResult
        {
            CommitUnderTest = commit,
            TestedSourceCommit = tested,
            ProductionBaseCommit = ProductionBaseCommit,
            ProductionSourcesIdenticalToBase = productionMatch,
            LabHeadCommit = labHead,
            HydronomRootLabel = LabelRoot(hydronomRoot),
            Seed = seed,
            SeedUsage = "Seed drives randomized frame round-trip and quaternion samples. Other experiments are deterministic given the seed.",
            Experiments = experiments,
            Convergence = convergence,
            Tests = tests
        };
    }

    public static string ResolveHydronomRoot(string? explicitRoot)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
            return Path.GetFullPath(explicitRoot);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "..", ".."));
    }

    private static string LabelRoot(string hydronomRoot)
    {
        string full = Path.GetFullPath(hydronomRoot);
        string labRepo = FindLabRepoRoot();
        if (string.Equals(full, Path.GetFullPath(labRepo), StringComparison.Ordinal))
            return "repository-under-test";
        string leaf = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(leaf) ? "external-tree" : "external-tree:" + leaf;
    }

    private static string FindLabRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static bool ProductionSourcesMatchBase(string hydronomRoot)
    {
        try
        {
            var psi = new ProcessStartInfo("git", $"diff --quiet {ProductionBaseCommit} -- src tests Hydronom.sln")
            {
                WorkingDirectory = hydronomRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p is null)
                return false;
            p.WaitForExit(15000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadCommit(string hydronomRoot)
    {
        try
        {
            var psi = new ProcessStartInfo("git", "rev-parse HEAD")
            {
                WorkingDirectory = hydronomRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p is null)
                return "unknown";
            string output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(5000);
            return string.IsNullOrWhiteSpace(output) ? "unknown" : output;
        }
        catch
        {
            return "unknown";
        }
    }
}

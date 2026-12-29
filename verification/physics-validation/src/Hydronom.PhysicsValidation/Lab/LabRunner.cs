using System.Diagnostics;

namespace Hydronom.PhysicsValidation;

public static class LabRunner
{
    public const int DefaultSeed = 20261230;

    public static LabRunResult Run(string hydronomRoot, int seed, string? commitOverride = null)
    {
        string commit = commitOverride ?? ReadCommit(hydronomRoot);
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
            bool passed = e.Check == CheckKind.SelfCheck
                ? e.Outcome == Outcome.Pass
                : e.Outcome == Outcome.Pass;
            if (e.Check != CheckKind.SelfCheck)
                passed = e.Outcome == Outcome.Pass;
            tests.Add(new TestCaseResult(
                e.ExperimentId,
                e.Check,
                passed,
                $"{e.Outcome}: {e.MeasuredResult}"));
        }
        return new LabRunResult
        {
            CommitUnderTest = commit,
            HydronomRoot = hydronomRoot,
            Seed = seed,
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

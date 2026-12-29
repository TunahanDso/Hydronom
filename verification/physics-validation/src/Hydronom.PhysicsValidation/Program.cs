using Hydronom.PhysicsValidation;

static int Usage()
{
    Console.WriteLine("Hydronom NEPTUNE Physics Validation Lab");
    Console.WriteLine("  run [--root PATH] [--seed N] [--out LABROOT] [--commit SHA]");
    Console.WriteLine("  self-check");
    Console.WriteLine("  tests [--root PATH] [--seed N]");
    return 2;
}

string cmd = args.Length == 0 ? "run" : args[0];
string? root = GetOpt(args, "--root");
string? commit = GetOpt(args, "--commit");
int seed = int.TryParse(GetOpt(args, "--seed"), out var s) ? s : LabRunner.DefaultSeed;
string hydronomRoot = LabRunner.ResolveHydronomRoot(root);
string labRoot = GetOpt(args, "--out") ?? Reporting.FindLabRoot();

if (cmd is "-h" or "--help" or "help")
    return Usage();

if (cmd == "self-check")
{
    var checks = SelfChecks.Run();
    foreach (var c in checks)
        Console.WriteLine($"{(c.Passed ? "PASS" : "FAIL")} {c.Name} {c.Detail}");
    int fail = checks.Count(c => !c.Passed);
    Console.WriteLine($"self-check: {checks.Count - fail} passed, {fail} failed");
    return fail == 0 ? 0 : 1;
}

if (cmd is "run" or "tests")
{
    var result = LabRunner.Run(hydronomRoot, seed, commit);
    if (cmd == "run")
        Reporting.WriteAll(labRoot, result);

    int selfFail = result.Tests.Count(t => t.Kind == CheckKind.SelfCheck && !t.Passed);
    int plantFail = result.Tests.Count(t => t.Kind != CheckKind.SelfCheck && !t.Passed);
    int plantPass = result.Tests.Count(t => t.Kind != CheckKind.SelfCheck && t.Passed);
    int selfPass = result.Tests.Count(t => t.Kind == CheckKind.SelfCheck && t.Passed);
    Console.WriteLine($"commit={result.CommitUnderTest}");
    Console.WriteLine($"testedSource={result.TestedSourceCommit}");
    Console.WriteLine($"productionIdenticalToBase={result.ProductionSourcesIdenticalToBase}");
    Console.WriteLine($"root={result.HydronomRootLabel}");
    Console.WriteLine($"seed={result.Seed}");
    Console.WriteLine($"experiments={result.Experiments.Count} pass={result.Experiments.Count(e => e.Outcome == Outcome.Pass)} fail={result.Experiments.Count(e => e.Outcome == Outcome.Fail)} absent={result.Experiments.Count(e => e.Outcome == Outcome.Absent)}");
    Console.WriteLine($"self-check pass={selfPass} fail={selfFail}");
    Console.WriteLine($"plant/known-defect pass={plantPass} fail={plantFail}");
    if (cmd == "tests")
    {
        foreach (var t in result.Tests.Where(t => !t.Passed))
            Console.WriteLine($"FAIL [{t.Kind}] {t.Name}: {t.Detail}");
        // Self-check failures are laboratory defects. Plant failures stay visible and fail the test command.
        return selfFail == 0 && plantFail == 0 ? 0 : 1;
    }
    return selfFail == 0 ? 0 : 1;
}

return Usage();

static string? GetOpt(string[] args, string name)
{
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i] == name)
            return args[i + 1];
    return null;
}

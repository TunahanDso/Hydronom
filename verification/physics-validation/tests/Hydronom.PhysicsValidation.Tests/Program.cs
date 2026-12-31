using Hydronom.PhysicsValidation;

string hydronomRoot = LabRunner.ResolveHydronomRoot(GetOpt(args, "--root"));
int seed = int.TryParse(GetOpt(args, "--seed"), out var s) ? s : LabRunner.DefaultSeed;
string? commit = GetOpt(args, "--commit");
bool selfOnly = args.Contains("--self-check");

if (selfOnly)
{
    var checks = SelfChecks.Run();
    int fail = 0;
    foreach (var c in checks)
    {
        Console.WriteLine($"{(c.Passed ? "PASS" : "FAIL")} [SelfCheck] {c.Name}");
        if (!c.Passed) fail++;
    }
    Console.WriteLine($"self-check passed={checks.Count - fail} failed={fail}");
    return fail == 0 ? 0 : 1;
}

var run = LabRunner.Run(hydronomRoot, seed, commit);
int selfFail = 0, plantFail = 0, selfPass = 0, plantPass = 0;
foreach (var t in run.Tests)
{
    Console.WriteLine($"{(t.Passed ? "PASS" : "FAIL")} [{t.Kind}] {t.Name}");
    if (t.Kind == CheckKind.SelfCheck)
    {
        if (t.Passed) selfPass++; else selfFail++;
    }
    else
    {
        if (t.Passed) plantPass++; else plantFail++;
    }
}

Console.WriteLine($"commit={run.CommitUnderTest} seed={run.Seed}");
Console.WriteLine($"SELF-CHECK pass={selfPass} fail={selfFail}");
Console.WriteLine($"PLANT/KNOWN-DEFECT pass={plantPass} fail={plantFail}");
Console.WriteLine("Known defects remain failures; they are not converted into passes.");
return selfFail == 0 && plantFail == 0 ? 0 : 1;

static string? GetOpt(string[] args, string name)
{
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i] == name)
            return args[i + 1];
    return null;
}

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Hosting;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;

namespace Hydronom.ResilienceLab.Execution;

/// <summary>
/// Per-commit isolated OS worker process host for 'runtime_host_hydrust' scenarios.
/// Ensures each compared commit loads its OWN compiled Hydronom.Runtime.dll (and Hydronom.* dependencies)
/// in a separate child OS process rather than sharing the parent CLI's linked Hydronom.Runtime assembly.
/// Verifies SHA-256 of the actual loaded RuntimeAutonomyHost assembly against the target repository's
/// Hydronom.Runtime.dll; if isolation cannot be verified, marks RuntimeIsolationVerified=false.
/// </summary>
public static class IsolatedRuntimeHostWorker
{
    private static readonly object CacheLock = new();
    private static readonly string[] HydronomAssemblyPrefixes =
    {
        "Hydronom.Runtime.",
        "Hydronom.Core.",
        "Hydronom.Contracts.",
        "Hydronom.Simulation.",
        "Hydronom.AI.",
        "Hydronom.Data."
    };

    public static string GetCurrentProcessRuntimeAssemblySha256() =>
        RepoLocator.ComputeFileSha256(typeof(RuntimeAutonomyHost).Assembly.Location);

    public static async Task<RunExecutionRecord> RunWithIsolationAsync(
        ResolvedRepoPaths targetPaths,
        ScenarioDefinition scenario,
        VehicleProfile profile,
        bool applyFaults,
        string role,
        string runId,
        CancellationToken ct = default)
    {
        string expectedRuntimeSha = targetPaths.RuntimeDllSha256;
        string expectedHydRustSha = targetPaths.HydRustExeSha256;

        if (string.IsNullOrWhiteSpace(expectedRuntimeSha) || !File.Exists(targetPaths.RuntimeDllPath))
        {
            return BuildIsolationFailedRecord(targetPaths, scenario, profile, role, runId,
                $"Missing target Hydronom.Runtime.dll at '{targetPaths.RuntimeDllPath}'.");
        }

        if (scenario.Mission.RequireHydRustHost &&
            (string.IsNullOrWhiteSpace(expectedHydRustSha) || !File.Exists(targetPaths.HydRustHostExePath)))
        {
            return BuildIsolationFailedRecord(targetPaths, scenario, profile, role, runId,
                $"Missing target hydrust-host binary at '{targetPaths.HydRustHostExePath}'.");
        }

        string currentProcSha = GetCurrentProcessRuntimeAssemblySha256();
        if (string.Equals(currentProcSha, expectedRuntimeSha, StringComparison.OrdinalIgnoreCase))
        {
            // Target repo's Hydronom.Runtime.dll is bit-identical to the currently loaded assembly.
            var runner = new RuntimeHostHydRustRunner(targetPaths);
            return await runner.RunSingleHostAsync(scenario, profile, applyFaults, role, runId, ct);
        }

        // Target commit has a DIFFERENT Hydronom.Runtime.dll -> spawn an isolated child OS worker process
        // backed strictly by the target commit's compiled Hydronom.* assemblies!
        string workerDll = PrepareIsolatedWorkerDirectory(targetPaths, expectedRuntimeSha);
        string tempDir = BuildUniqueWorkerTempDir(runId);
        Directory.CreateDirectory(tempDir);

        string scFile = Path.Combine(tempDir, "scenario.json");
        string outFile = Path.Combine(tempDir, "run_record.json");
        File.WriteAllText(scFile, JsonSerializer.Serialize(scenario, ResilienceJson.Pretty), new UTF8Encoding(false));

        using var supervisor = new ProcessSupervisor();
        var wallSw = Stopwatch.StartNew();
        DateTime startedUtc = DateTime.UtcNow;

        try
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = targetPaths.RepoRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(workerDll);
            psi.ArgumentList.Add("_host-worker");
            psi.ArgumentList.Add("--repo-root");
            psi.ArgumentList.Add(targetPaths.RepoRoot);
            psi.ArgumentList.Add("--scenario");
            psi.ArgumentList.Add(scFile);
            psi.ArgumentList.Add("--role");
            psi.ArgumentList.Add(role);
            psi.ArgumentList.Add("--run-id");
            psi.ArgumentList.Add(runId);
            psi.ArgumentList.Add("--apply-faults");
            psi.ArgumentList.Add(applyFaults ? "true" : "false");
            psi.ArgumentList.Add("--out");
            psi.ArgumentList.Add(outFile);

            var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start isolated runtime worker process.");
            supervisor.TrackProcess(proc);
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = proc.StandardError.ReadToEndAsync(ct);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(60.0, scenario.SimulationDurationSec * 2.5)));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                supervisor.TerminateAllTracked();
                throw;
            }

            string stderr = await stderrTask;
            _ = await stdoutTask;
            wallSw.Stop();

            int orphans = supervisor.CountSurvivingOrphans(1000);
            if (orphans > 0) supervisor.TerminateAllTracked();

            if (proc.ExitCode != 0 || !File.Exists(outFile))
            {
                return BuildIsolationFailedRecord(targetPaths, scenario, profile, role, runId,
                    $"Isolated runtime worker exited with code {proc.ExitCode}. stderr={EvidenceArchiveWriter.RedactSensitiveText(stderr)}",
                    exitCode: proc.ExitCode, startedUtc: startedUtc, wallSec: wallSw.Elapsed.TotalSeconds, orphans: orphans);
            }

            var rec = JsonSerializer.Deserialize<RunExecutionRecord>(
                File.ReadAllText(outFile, Encoding.UTF8), ResilienceJson.Pretty);

            if (rec is null)
            {
                return BuildIsolationFailedRecord(targetPaths, scenario, profile, role, runId,
                    "Isolated runtime worker produced empty/unparseable RunExecutionRecord JSON.",
                    exitCode: proc.ExitCode, startedUtc: startedUtc, wallSec: wallSw.Elapsed.TotalSeconds, orphans: orphans);
            }

            // Independent SHA-256 verification: worker MUST have loaded the target commit's exact Hydronom.Runtime.dll!
            bool shaMatch = string.Equals(rec.RuntimeAssemblySha256, expectedRuntimeSha, StringComparison.OrdinalIgnoreCase);
            return rec with
            {
                RuntimeIsolationVerified = shaMatch && rec.RuntimeIsolationVerified,
                OsProcessLaunchCount = rec.OsProcessLaunchCount + 1, // +1 for isolated worker OS process
                OrphanProcessCount = Math.Max(rec.OrphanProcessCount, orphans)
            };
        }
        finally
        {
            supervisor.TerminateAllTracked();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static string PrepareIsolatedWorkerDirectory(ResolvedRepoPaths targetPaths, string targetRuntimeSha)
    {
        string shortSha = targetRuntimeSha.Length >= 16 ? targetRuntimeSha[..16] : targetRuntimeSha;
        string cliBinDir = ResolveCliBinDirectory();
        string cliDllHash = RepoLocator.ComputeFileSha256(Path.Combine(cliBinDir, "hydronom-resilience.dll"));
        string cacheKey = $"{shortSha}_{(cliDllHash.Length >= 8 ? cliDllHash[..8] : "cli")}";
        string workerDir = Path.Combine(Path.GetTempPath(), "hydronom_rl_workers", cacheKey);
        string workerDll = Path.Combine(workerDir, "hydronom-resilience.dll");

        lock (CacheLock)
        {
            string marker = Path.Combine(workerDir, ".ready");
            if (File.Exists(marker) && File.Exists(workerDll))
            {
                string cachedRtSha = RepoLocator.ComputeFileSha256(Path.Combine(workerDir, "Hydronom.Runtime.dll"));
                if (string.Equals(cachedRtSha, targetRuntimeSha, StringComparison.OrdinalIgnoreCase))
                    return workerDll;
            }

            string stageDir = $"{workerDir}_stage_{Guid.NewGuid():N}";
            Directory.CreateDirectory(stageDir);
            try
            {
                // 1. Copy Resilience Lab CLI host files (including .runtimeconfig.json & .deps.json)
                foreach (string file in Directory.GetFiles(cliBinDir, "*", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(file);
                    File.Copy(file, Path.Combine(stageDir, name), overwrite: true);
                }

                // 2. Overlay ALL target commit Hydronom.* assemblies from targetPaths.RuntimeBinDir
                foreach (string file in Directory.GetFiles(targetPaths.RuntimeBinDir, "*", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(file);
                    if (HydronomAssemblyPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    {
                        File.Copy(file, Path.Combine(stageDir, name), overwrite: true);
                    }
                }

                File.WriteAllText(Path.Combine(stageDir, ".ready"), targetRuntimeSha, new UTF8Encoding(false));

                Directory.CreateDirectory(Path.GetDirectoryName(workerDir)!);
                if (!Directory.Exists(workerDir))
                {
                    try
                    {
                        Directory.Move(stageDir, workerDir);
                    }
                    catch (IOException)
                    {
                        // Another concurrent process won the race to populate workerDir.
                    }
                }
            }
            finally
            {
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { }
            }
        }

        return workerDll;
    }

    /// <summary>
    /// Builds a collision-free per-invocation temporary directory path for isolated worker staging.
    /// Truncates only the diagnostic runId prefix (never the unique GUID suffix) so concurrent
    /// xUnit workers executing the same long scenario ID never share or delete each other's files.
    /// </summary>
    public static string BuildUniqueWorkerTempDir(string runId)
    {
        string safeRun = string.IsNullOrWhiteSpace(runId)
            ? "run"
            : new string(runId.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').Take(20).ToArray());
        if (string.IsNullOrEmpty(safeRun))
            safeRun = "run";
        return Path.Combine(Path.GetTempPath(), $"hydronom_rl_iso_{safeRun}_{Guid.NewGuid():N}");
    }

    private static string ResolveCliBinDirectory()
    {
        string baseDir = AppContext.BaseDirectory;
        if (HasCompleteCliHost(baseDir))
            return baseDir;

        // When invoked from xUnit test host, locate built CLI output directory with runtimeconfig.json
        string repoRoot = RepoLocator.FindRepoRoot();
        string releaseCli = Path.Combine(repoRoot, "verification", "resilience-lab", "Hydronom.ResilienceLab", "bin", "Release", "net8.0");
        if (HasCompleteCliHost(releaseCli))
            return releaseCli;

        string debugCli = Path.Combine(repoRoot, "verification", "resilience-lab", "Hydronom.ResilienceLab", "bin", "Debug", "net8.0");
        if (HasCompleteCliHost(debugCli))
            return debugCli;

        throw new FileNotFoundException("Could not locate hydronom-resilience.dll + runtimeconfig.json to stage isolated per-commit runtime worker.");
    }

    private static bool HasCompleteCliHost(string dir) =>
        File.Exists(Path.Combine(dir, "hydronom-resilience.dll")) &&
        File.Exists(Path.Combine(dir, "hydronom-resilience.runtimeconfig.json")) &&
        File.Exists(Path.Combine(dir, "hydronom-resilience.deps.json"));

    private static RunExecutionRecord BuildIsolationFailedRecord(
        ResolvedRepoPaths paths,
        ScenarioDefinition scenario,
        VehicleProfile profile,
        string role,
        string runId,
        string reason,
        int exitCode = -1,
        DateTime? startedUtc = null,
        double wallSec = 0.0,
        int orphans = 0)
    {
        var now = DateTime.UtcNow;
        return new RunExecutionRecord
        {
            RunId = runId,
            ScenarioId = scenario.ScenarioId,
            Role = role,
            ExecutionScope = ExecutionScopeKind.ProductionHostWithHydRust,
            VehicleFamily = scenario.VehicleFamily,
            VehicleProfile = profile.Identity.ProfileId,
            VehicleProfileDigest = VehicleProfileViewProjector.ProjectDigitalTwinView(profile).ProfileDigest,
            ConfigDigestSha256 = string.Empty,
            ScenarioDigestSha256 = scenario.ComputeCanonicalDigest(),
            GitCommitSha = paths.GitCommitSha,
            RuntimeAssemblySha256 = string.Empty,
            HydRustBinarySha256 = paths.HydRustExeSha256,
            RuntimeIsolationVerified = false,
            Seed = scenario.Seed,
            StartedUtc = startedUtc ?? now,
            FinishedUtc = now,
            OsProcessLaunchCount = 1,
            ProcessExitCode = exitCode,
            ShutdownDurationSec = wallSec,
            OrphanProcessCount = orphans,
            UnexpectedTerminationCount = 1,
            MissionOutcome = MissionOutcomeKind.NotExecuted,
            RawTerminalStatus = "IsolationFailed",
            RealRuntimeOutputObserved = false,
            RuntimeStderrRedacted = EvidenceArchiveWriter.RedactSensitiveText(reason)
        };
    }
}

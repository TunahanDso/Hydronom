using System.Diagnostics;
using Hydronom.Core.Vehicles;

namespace Hydronom.ResilienceLab.Execution;

public sealed record ResolvedRepoPaths(
    string RepoRoot,
    string ResilienceLabRoot,
    string RuntimeBinDir,
    string RuntimeDllPath,
    string HydRustHostExePath,
    string ProfilesRoot,
    string LinkProxyDllPath,
    string GitCommitSha);

/// <summary>
/// Resolves real production Hydronom artifacts (Hydronom.Runtime.dll, hydrust-host, vehicle profiles, Git SHA)
/// without modifying any production files.
/// </summary>
public static class RepoLocator
{
    public static string FindRepoRoot(string? startDirectory = null)
    {
        var dir = new DirectoryInfo(startDirectory ?? Directory.GetCurrentDirectory());
        for (int i = 0; i < 12 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 12 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Hydronom.sln in current or parent directories.");
    }

    public static ResolvedRepoPaths Resolve(string? explicitRepoRoot = null)
    {
        string repoRoot = explicitRepoRoot is not null
            ? Path.GetFullPath(explicitRepoRoot)
            : FindRepoRoot();

        string labRoot = Path.Combine(repoRoot, "verification", "resilience-lab");

        string releaseRuntimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string debugRuntimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Debug", "net8.0");
        string runtimeBinDir = File.Exists(Path.Combine(releaseRuntimeBin, "Hydronom.Runtime.dll"))
            ? releaseRuntimeBin
            : debugRuntimeBin;
        string runtimeDllPath = Path.Combine(runtimeBinDir, "Hydronom.Runtime.dll");

        string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
        string releaseHr = Path.Combine(repoRoot, "hydrust", "target", "release", exeName);
        string debugHr = Path.Combine(repoRoot, "hydrust", "target", "debug", exeName);
        string hydRustPath = File.Exists(releaseHr) ? releaseHr : debugHr;

        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");

        string linkProxyRelease = Path.Combine(labRoot, "Hydronom.ResilienceLab.LinkProxy", "bin", "Release", "net8.0", "Hydronom.ResilienceLab.LinkProxy.dll");
        string linkProxyDebug = Path.Combine(labRoot, "Hydronom.ResilienceLab.LinkProxy", "bin", "Debug", "net8.0", "Hydronom.ResilienceLab.LinkProxy.dll");
        string linkProxyLocal = Path.Combine(AppContext.BaseDirectory, "Hydronom.ResilienceLab.LinkProxy.dll");
        string linkProxyDll = File.Exists(linkProxyLocal) ? linkProxyLocal
            : File.Exists(linkProxyRelease) ? linkProxyRelease
            : linkProxyDebug;

        string gitSha = TryReadGitHeadSha(repoRoot);

        return new ResolvedRepoPaths(
            RepoRoot: repoRoot,
            ResilienceLabRoot: labRoot,
            RuntimeBinDir: runtimeBinDir,
            RuntimeDllPath: runtimeDllPath,
            HydRustHostExePath: hydRustPath,
            ProfilesRoot: profilesRoot,
            LinkProxyDllPath: linkProxyDll,
            GitCommitSha: gitSha);
    }

    public static VehicleProfile LoadVehicleProfile(string profilesRoot, string profileId)
    {
        var profiles = new VehicleProfileJsonLoader().LoadProfilesFromRoot(profilesRoot, failOnInvalid: true);
        var match = profiles.FirstOrDefault(p =>
            string.Equals(p.Identity.ProfileId, profileId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            throw new InvalidOperationException($"Vehicle profile '{profileId}' not found under '{profilesRoot}'.");
        return match;
    }

    public static string TryReadGitHeadSha(string repoRoot)
    {
        try
        {
            string gitPath = Path.Combine(repoRoot, ".git");
            string gitDir = gitPath;
            if (File.Exists(gitPath))
            {
                string pointer = File.ReadAllText(gitPath).Trim();
                if (pointer.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                {
                    gitDir = Path.GetFullPath(Path.Combine(repoRoot, pointer["gitdir:".Length..].Trim()));
                }
            }

            string headFile = Path.Combine(gitDir, "HEAD");
            if (!File.Exists(headFile)) return "unknown";
            string head = File.ReadAllText(headFile).Trim();
            if (head.StartsWith("ref:", StringComparison.OrdinalIgnoreCase))
            {
                string refRel = head["ref:".Length..].Trim().Replace('/', Path.DirectorySeparatorChar);
                string refPath = Path.Combine(gitDir, refRel);
                if (File.Exists(refPath))
                    return File.ReadAllText(refPath).Trim();

                string commonDirFile = Path.Combine(gitDir, "commondir");
                if (File.Exists(commonDirFile))
                {
                    string commonDir = Path.GetFullPath(Path.Combine(gitDir, File.ReadAllText(commonDirFile).Trim()));
                    string commonRefPath = Path.Combine(commonDir, refRel);
                    if (File.Exists(commonRefPath))
                        return File.ReadAllText(commonRefPath).Trim();
                }
            }
            else if (head.Length >= 7)
            {
                return head;
            }
        }
        catch
        {
            // Fallback to git CLI if packed-refs is used.
        }

        try
        {
            var psi = new ProcessStartInfo("git", "rev-parse HEAD")
            {
                WorkingDirectory = repoRoot,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                string sha = proc.StandardOutput.ReadToEnd().Trim();
                proc.WaitForExit(3000);
                if (proc.ExitCode == 0 && sha.Length >= 7)
                    return sha;
            }
        }
        catch
        {
            // Ignore when git is not on PATH.
        }

        return "unknown";
    }
}

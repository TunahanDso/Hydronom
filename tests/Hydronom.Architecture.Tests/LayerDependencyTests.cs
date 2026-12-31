using System.Reflection;
using System.Text.Json;
using Hydronom.AI.Safety;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Studio.Client;
using Xunit;

namespace Hydronom.Architecture.Tests;

public sealed class LayerDependencyTests
{
    /// <summary>
    /// Canonical allowed project-reference graph per docs/architecture/HYDRONOM_ECOSYSTEM_ARCHITECTURE.md.
    /// Any new src/ project or unplanned cross-layer dependency must fail this regression test until explicitly approved.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string[]> AllowedSrcProjectReferences =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Hydronom.Core"] = Array.Empty<string>(),
            ["Hydronom.Contracts"] = Array.Empty<string>(),
            ["Hydronom.Data"] = new[] { "Hydronom.Contracts", "Hydronom.Core" },
            ["Hydronom.Simulation"] = new[] { "Hydronom.Core" },
            ["Hydronom.AI"] = new[] { "Hydronom.Core" },
            ["Hydronom.Runtime"] = new[] { "Hydronom.AI", "Hydronom.Contracts", "Hydronom.Core", "Hydronom.Simulation" },
            ["HydronomOps.Gateway"] = new[] { "Hydronom.Contracts" },
            ["Hydronom.Studio.Client"] = new[] { "Hydronom.Contracts" },
            ["Hydronom.Studio"] = new[] { "Hydronom.Studio.Client" },
            ["Hydronom.FleetSim"] = new[] { "Hydronom.Contracts", "Hydronom.Core", "Hydronom.GroundStation", "Hydronom.Simulation" },
            ["Hydronom.GroundStation"] = new[] { "Hydronom.AI", "Hydronom.Core" },
            ["Hydronom.ControlApp"] = Array.Empty<string>(),
            ["Hydronom.Discovery"] = new[] { "Hydronom.Contracts" }
        };

    [Fact]
    public void SrcProjects_MustMatchApprovedLayerDependencyMatrix()
    {
        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var srcProjects = ArchitectureTestHelper.DiscoverSrcProjects(repoRoot);

        Assert.NotEmpty(srcProjects);

        var unclassified = srcProjects.Keys
            .Where(name => !AllowedSrcProjectReferences.ContainsKey(name))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            unclassified.Length == 0,
            $"Unclassified src/ project(s) detected: {string.Join(", ", unclassified)}. " +
            "Register their allowed layer dependencies in LayerDependencyTests.");

        foreach (var (projectName, csprojPath) in srcProjects.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var actualRefs = ArchitectureTestHelper.ReadProjectReferences(csprojPath);
            var allowed = AllowedSrcProjectReferences[projectName];
            var forbidden = actualRefs.Except(allowed, StringComparer.Ordinal).ToArray();

            Assert.True(
                forbidden.Length == 0,
                $"Layer boundary violation in {projectName}: forbidden project reference(s) [{string.Join(", ", forbidden)}]. " +
                $"Allowed: [{string.Join(", ", allowed)}].");
        }
    }

    [Fact]
    public void SrcProjectGraph_MustBeStrictlyAcyclic()
    {
        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var srcProjects = ArchitectureTestHelper.DiscoverSrcProjects(repoRoot);
        var adjacency = srcProjects.ToDictionary(
            kv => kv.Key,
            kv => ArchitectureTestHelper.ReadProjectReferences(kv.Value),
            StringComparer.Ordinal);

        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string node, Stack<string> path)
        {
            if (visited.Contains(node))
            {
                return;
            }

            if (!visiting.Add(node))
            {
                throw new InvalidOperationException(
                    $"Circular project dependency detected involving '{node}': {string.Join(" -> ", path.Reverse())} -> {node}");
            }

            path.Push(node);
            if (adjacency.TryGetValue(node, out var deps))
            {
                foreach (var dep in deps)
                {
                    Visit(dep, path);
                }
            }

            path.Pop();
            visiting.Remove(node);
            visited.Add(node);
        }

        foreach (var node in adjacency.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            Visit(node, new Stack<string>());
        }
    }

    [Fact]
    public void CoreAssembly_MustBeLeafWithZeroHydronomUiOrWebReferences()
    {
        var coreRefs = GetLoadedAssemblyReferenceNames(typeof(Vec3).Assembly);

        AssertNoMatchingReference(coreRefs, "Hydronom.", "Hydronom.Core must have zero Hydronom.* assembly dependencies.");
        AssertNoMatchingReference(coreRefs, "Avalonia", "Hydronom.Core must not depend on Avalonia UI.");
        AssertNoMatchingReference(coreRefs, "Microsoft.AspNetCore", "Hydronom.Core must not depend on ASP.NET Core.");
    }

    [Fact]
    public void ContractsAssembly_MustHaveZeroInternalUiGatewayOrRuntimeReferences()
    {
        var contractRefs = GetLoadedAssemblyReferenceNames(typeof(RuntimeStatusV1).Assembly);

        AssertNoMatchingReference(contractRefs, "Hydronom.", "Hydronom.Contracts must have zero internal Hydronom.* dependencies.");
        AssertNoMatchingReference(contractRefs, "Avalonia", "Hydronom.Contracts must not depend on Avalonia UI.");
        AssertNoMatchingReference(contractRefs, "Microsoft.AspNetCore", "Hydronom.Contracts must not depend on ASP.NET Core.");
    }

    [Fact]
    public void AiAssembly_MustNotDependOnRuntimeGatewayStudioOrDirectActuation()
    {
        var aiRefs = GetLoadedAssemblyReferenceNames(typeof(AiSafetyGate).Assembly);

        Assert.Contains("Hydronom.Core", aiRefs);
        AssertNoMatchingReference(aiRefs, "Hydronom.Runtime", "Hydronom.AI must not reference Hydronom.Runtime.");
        AssertNoMatchingReference(aiRefs, "HydronomOps.Gateway", "Hydronom.AI must not reference HydronomOps.Gateway.");
        AssertNoMatchingReference(aiRefs, "Hydronom.Studio", "Hydronom.AI must not reference Hydronom.Studio*.");
        AssertNoMatchingReference(aiRefs, "Avalonia", "Hydronom.AI must not reference Avalonia UI.");

        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var aiSourceFiles = Directory.EnumerateFiles(
            Path.Combine(repoRoot, "src", "Hydronom.AI"),
            "*.cs",
            SearchOption.AllDirectories);

        foreach (var file in aiSourceFiles)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("ActuatorManager", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Hydronom.Core.Modules", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Hydronom.Runtime", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void StudioClientAssembly_MustOnlyDependOnContractsNotGatewayOrRuntime()
    {
        var clientRefs = GetLoadedAssemblyReferenceNames(typeof(GatewayStatusClient).Assembly);

        Assert.Contains("Hydronom.Contracts", clientRefs);
        AssertNoMatchingReference(clientRefs, "HydronomOps.Gateway", "Hydronom.Studio.Client must communicate via HTTP/Contracts, never reference Gateway.");
        AssertNoMatchingReference(clientRefs, "Hydronom.Runtime", "Hydronom.Studio.Client must not reference Hydronom.Runtime.");
        AssertNoMatchingReference(clientRefs, "Hydronom.Core", "Hydronom.Studio.Client must stay decoupled from Hydronom.Core.");
        AssertNoMatchingReference(clientRefs, "Hydronom.Studio", "Hydronom.Studio.Client must not reference Hydronom.Studio.");
        AssertNoMatchingReference(clientRefs, "Avalonia", "Hydronom.Studio.Client must remain UI-framework independent.");
    }

    [Fact]
    public void CompiledSrcAssemblies_MustRespectAllowedHydronomReferences()
    {
        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var configuration = ArchitectureTestHelper.GetBuildConfiguration();
        var srcProjects = ArchitectureTestHelper.DiscoverSrcProjects(repoRoot);

        var inspectedCount = 0;

        foreach (var (projectName, csprojPath) in srcProjects.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var projectDir = Path.GetDirectoryName(csprojPath)!;
            var dllPath = Path.Combine(projectDir, "bin", configuration, "net8.0", $"{projectName}.dll");
            if (!File.Exists(dllPath))
            {
                continue;
            }

            inspectedCount++;
            var compiledRefs = ArchitectureTestHelper.ReadCompiledAssemblyReferences(dllPath);
            var hydronomRefs = compiledRefs
                .Where(r => r.StartsWith("Hydronom", StringComparison.Ordinal))
                .ToArray();

            var allowedTransitive = GetAllowedTransitiveHydronomReferences(projectName);
            var forbidden = hydronomRefs.Except(allowedTransitive, StringComparer.Ordinal).ToArray();

            Assert.True(
                forbidden.Length == 0,
                $"Compiled assembly {projectName}.dll ({configuration}) has forbidden Hydronom reference(s): [{string.Join(", ", forbidden)}]. " +
                $"Allowed (transitive): [{string.Join(", ", allowedTransitive)}].");

            if (!string.Equals(projectName, "Hydronom.Studio", StringComparison.Ordinal))
            {
                AssertNoMatchingReference(
                    compiledRefs,
                    "Avalonia",
                    $"Non-Studio compiled assembly {projectName}.dll must not reference Avalonia.");
            }
        }

        // At minimum, the four directly referenced assemblies must always be compiled and inspected.
        Assert.True(
            inspectedCount >= 4,
            $"Expected at least 4 compiled src/ assemblies under bin/{configuration}/net8.0, found {inspectedCount}.");
    }

    [Fact]
    public void NonStudioSrcProjects_MustNotDeclareAvaloniaPackages()
    {
        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var srcProjects = ArchitectureTestHelper.DiscoverSrcProjects(repoRoot);

        foreach (var (projectName, csprojPath) in srcProjects)
        {
            if (string.Equals(projectName, "Hydronom.Studio", StringComparison.Ordinal))
            {
                continue;
            }

            var packages = ArchitectureTestHelper.ReadPackageReferences(csprojPath);
            var avaloniaPackages = packages
                .Where(p => p.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            Assert.True(
                avaloniaPackages.Length == 0,
                $"Project {projectName} must not declare Avalonia package(s): [{string.Join(", ", avaloniaPackages)}].");
        }
    }

    [Fact]
    public void SolutionMembership_MustCoverAllSrcAndTestsProjectsWithoutDuplicates()
    {
        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var solutionProjects = ArchitectureTestHelper.ReadSolutionProjectPaths(repoRoot);

        Assert.Equal(
            solutionProjects.Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            solutionProjects.Count);

        var diskProjects = Directory.EnumerateFiles(Path.Combine(repoRoot, "src"), "*.csproj", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(repoRoot, "tests"), "*.csproj", SearchOption.AllDirectories))
            .Select(p => ArchitectureTestHelper.ToRelativeRepoPath(repoRoot, p))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        var sortedSolution = solutionProjects.OrderBy(p => p, StringComparer.Ordinal).ToArray();
        Assert.Equal(diskProjects, sortedSolution);
    }

    [Fact]
    public void UiAndGatewayLayers_MustNotOwnOrReferenceAutonomyTimeSource()
    {
        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var restrictedDirs = new[]
        {
            Path.Combine(repoRoot, "src", "Hydronom.Studio"),
            Path.Combine(repoRoot, "src", "Hydronom.Studio.Client"),
            Path.Combine(repoRoot, "src", "HydronomOps.Gateway")
        };

        foreach (var dir in restrictedDirs)
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file);
                Assert.DoesNotContain("Hydronom.Core.Time", text, StringComparison.Ordinal);
                Assert.DoesNotContain("DeterministicSimulationClock", text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void SmokeInventory_MustClassifyEveryTestProjectWithValidMode()
    {
        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var inventoryPath = Path.Combine(repoRoot, "scripts", "smoke-inventory.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(inventoryPath));

        var validModes = new HashSet<string>(StringComparer.Ordinal)
        {
            "standalone", "gateway", "hardware", "replay", "xunit"
        };

        var declared = new List<string>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var project = item.GetProperty("project").GetString();
            var mode = item.GetProperty("mode").GetString();
            var reason = item.GetProperty("reason").GetString();

            Assert.False(string.IsNullOrWhiteSpace(project));
            Assert.False(string.IsNullOrWhiteSpace(mode));
            Assert.Contains(mode!, validModes);
            Assert.False(string.IsNullOrWhiteSpace(reason));
            declared.Add(project!);
        }

        var actual = Directory.EnumerateFiles(Path.Combine(repoRoot, "tests"), "*.csproj", SearchOption.AllDirectories)
            .Select(p => ArchitectureTestHelper.ToRelativeRepoPath(repoRoot, p))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        declared.Sort(StringComparer.Ordinal);
        Assert.Equal(actual, declared);
    }

    private static string[] GetAllowedTransitiveHydronomReferences(string projectName)
    {
        var closure = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>(AllowedSrcProjectReferences[projectName]);
        while (queue.Count > 0)
        {
            var dep = queue.Dequeue();
            if (!closure.Add(dep))
            {
                continue;
            }

            if (AllowedSrcProjectReferences.TryGetValue(dep, out var nested))
            {
                foreach (var n in nested)
                {
                    queue.Enqueue(n);
                }
            }
        }

        return closure.OrderBy(n => n, StringComparer.Ordinal).ToArray();
    }

    private static string[] GetLoadedAssemblyReferenceNames(Assembly assembly) =>
        assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    private static void AssertNoMatchingReference(IEnumerable<string> references, string prefix, string message)
    {
        var matches = references
            .Where(r => r.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.True(
            matches.Length == 0,
            $"{message} Found: [{string.Join(", ", matches)}].");
    }
}

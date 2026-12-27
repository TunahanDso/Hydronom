using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Hydronom.Architecture.Tests;

internal static class ArchitectureTestHelper
{
    private static readonly Regex SolutionProjectRegex = new(
        @"^Project\(""[^""]+""\)\s*=\s*""[^""]+"",\s*""([^""]+\.csproj)""",
        RegexOptions.Multiline | RegexOptions.Compiled);

    public static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate Hydronom.sln ascending from '{AppContext.BaseDirectory}'.");
    }

    public static string GetBuildConfiguration()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        // Typical path: .../bin/<Configuration>/net8.0/
        if (dir.Parent is { } configDir &&
            (string.Equals(configDir.Name, "Release", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(configDir.Name, "Debug", StringComparison.OrdinalIgnoreCase)))
        {
            return configDir.Name;
        }

        return "Release";
    }

    public static Dictionary<string, string> DiscoverSrcProjects(string repoRoot)
    {
        var srcDir = Path.Combine(repoRoot, "src");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var csproj in Directory.EnumerateFiles(srcDir, "*.csproj", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(csproj);
            result[name] = csproj;
        }

        return result;
    }

    public static IReadOnlyList<string> ReadProjectReferences(string csprojPath)
    {
        var doc = XDocument.Load(csprojPath);
        return doc.Descendants()
            .Where(e => e.Name.LocalName == "ProjectReference")
            .Select(e => e.Attribute("Include")?.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => Path.GetFileNameWithoutExtension(v!.Replace('\\', Path.DirectorySeparatorChar)))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<string> ReadPackageReferences(string csprojPath)
    {
        var doc = XDocument.Load(csprojPath);
        return doc.Descendants()
            .Where(e => e.Name.LocalName == "PackageReference")
            .Select(e => e.Attribute("Include")?.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Trim())
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<string> ReadSolutionProjectPaths(string repoRoot)
    {
        var slnText = File.ReadAllText(Path.Combine(repoRoot, "Hydronom.sln"));
        return SolutionProjectRegex.Matches(slnText)
            .Select(m => m.Groups[1].Value.Replace('\\', '/'))
            .ToArray();
    }

    public static string ToRelativeRepoPath(string repoRoot, string fullPath) =>
        Path.GetRelativePath(repoRoot, fullPath).Replace('\\', '/');

    public static IReadOnlyList<string> ReadCompiledAssemblyReferences(string assemblyDllPath)
    {
        using var stream = File.OpenRead(assemblyDllPath);
        using var peReader = new PEReader(stream);
        var metadataReader = peReader.GetMetadataReader();
        var refs = new List<string>();
        foreach (var handle in metadataReader.AssemblyReferences)
        {
            var reference = metadataReader.GetAssemblyReference(handle);
            refs.Add(metadataReader.GetString(reference.Name));
        }

        refs.Sort(StringComparer.Ordinal);
        return refs;
    }
}

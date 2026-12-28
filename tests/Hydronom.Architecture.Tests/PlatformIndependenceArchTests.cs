using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Hydronom.Architecture.Tests;

/// <summary>
/// HYD-P08 Architecture Gate:
/// Proves that Hydronom.Core contains ZERO platform-name conditional branching (mavera, derun, demirag, arazi, yelkin).
/// Core autonomy, planning, fusion, and control MUST branch strictly on capabilities and physics contracts.
/// </summary>
public sealed class PlatformIndependenceArchTests
{
    private static readonly Regex ForbiddenVehicleNameBranchRegex = new(
        @"\b(mavera|derun|demirag|demirağ|arazi|yelkin)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom.sln.");
    }

    [Fact]
    public void HydP08_HydronomCore_ContainsZeroVehicleNameBranching()
    {
        string coreDir = Path.Combine(FindRepoRoot(), "src", "Hydronom.Core");
        Assert.True(Directory.Exists(coreDir));

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(coreDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("//") || trimmed.StartsWith("*") || trimmed.StartsWith("/*"))
                    continue;

                if (ForbiddenVehicleNameBranchRegex.IsMatch(lines[i]))
                {
                    string rel = Path.GetRelativePath(coreDir, file);
                    violations.Add($"{rel}:{i + 1}: {trimmed}");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "HYD-P08 violation: Hydronom.Core must NEVER branch on specific vehicle names:\n" + string.Join("\n", violations));
    }
}

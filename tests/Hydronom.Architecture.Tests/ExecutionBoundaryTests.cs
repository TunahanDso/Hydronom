using Hydronom.Core.Control;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;
using Hydronom.Core.Modules.Control;
using Xunit;

namespace Hydronom.Architecture.Tests;

/// <summary>
/// Compiled dependency and source-level boundary tests for HYD-B01:
/// - Zero physical I/O / serial driver access from Hydronom.Runtime Sim paths.
/// - PlatformControlModule stays strictly decoupled from hardware/channel actuation.
/// - Only MockMotorController implements IMotorController in C# src/.
/// - ExecutionBoundaryPolicy enforces strict mode/writer separation.
/// </summary>
public sealed class ExecutionBoundaryTests
{
    [Fact]
    public void RuntimeAssemblyAndSource_MustHaveZeroPhysicalSerialOrHardwareIoReferences()
    {
        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var configuration = ArchitectureTestHelper.GetBuildConfiguration();
        var runtimeDll = Path.Combine(
            repoRoot, "src", "Hydronom.Runtime", "bin", configuration, "net8.0", "Hydronom.Runtime.dll");

        Assert.True(File.Exists(runtimeDll), $"Expected compiled Runtime assembly at {runtimeDll}.");

        var compiledRefs = ArchitectureTestHelper.ReadCompiledAssemblyReferences(runtimeDll);
        Assert.DoesNotContain(compiledRefs, r => r.StartsWith("System.IO.Ports", StringComparison.OrdinalIgnoreCase));

        var runtimeSources = Directory.EnumerateFiles(
            Path.Combine(repoRoot, "src", "Hydronom.Runtime"),
            "*.cs",
            SearchOption.AllDirectories);

        foreach (var file in runtimeSources)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("System.IO.Ports", text, StringComparison.Ordinal);
            Assert.DoesNotContain("new SerialPort", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PlatformControlModule_MustNotDependOnActuatorOrHardwareChannelIo()
    {
        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var controlDir = Path.Combine(repoRoot, "src", "Hydronom.Core", "Modules", "Control");
        var files = Directory.EnumerateFiles(controlDir, "PlatformControlModule*.cs", SearchOption.TopDirectoryOnly);

        Assert.NotEmpty(files);

        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("ActuatorManager", text, StringComparison.Ordinal);
            Assert.DoesNotContain("IMotorController", text, StringComparison.Ordinal);
            Assert.DoesNotContain("IActuator", text, StringComparison.Ordinal);
            Assert.DoesNotContain("SerialPort", text, StringComparison.Ordinal);
            Assert.DoesNotContain("System.IO.Ports", text, StringComparison.Ordinal);
        }

        // Verify PlatformControlModule assembly has no reference to Hydronom.Runtime.
        var coreRefs = typeof(PlatformControlModule).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();
        Assert.DoesNotContain(coreRefs, r => r.StartsWith("Hydronom.Runtime", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SrcAssemblies_MustNotContainHiddenPhysicalMotorControllerImplementations()
    {
        var coreMotorControllers = typeof(IMotorController).Assembly
            .GetTypes()
            .Where(t => !t.IsAbstract && !t.IsInterface && typeof(IMotorController).IsAssignableFrom(t))
            .ToArray();

        Assert.Single(coreMotorControllers);
        Assert.Equal(typeof(MockMotorController), coreMotorControllers[0]);

        var repoRoot = ArchitectureTestHelper.FindRepositoryRoot();
        var srcFiles = Directory.EnumerateFiles(Path.Combine(repoRoot, "src"), "*.cs", SearchOption.AllDirectories);
        var implementingFiles = srcFiles
            .Where(f => File.ReadAllText(f).Contains(": IMotorController", StringComparison.Ordinal))
            .Select(f => ArchitectureTestHelper.ToRelativeRepoPath(repoRoot, f))
            .ToArray();

        Assert.Equal(new[] { "src/Hydronom.Core/Modules/MockMotorController.cs" }, implementingFiles);
    }

    [Theory]
    [InlineData(HydronomExecutionMode.ReferenceSil)]
    [InlineData(HydronomExecutionMode.EstimatedSil)]
    [InlineData(HydronomExecutionMode.IntegratedSil)]
    [InlineData(HydronomExecutionMode.Replay)]
    [InlineData(HydronomExecutionMode.Shadow)]
    public void NonPhysicalModes_MustStrictlyForbidPhysicalIo(HydronomExecutionMode mode)
    {
        var policy = ExecutionBoundaryPolicy.GetPolicy(mode);
        Assert.False(policy.AllowsPhysicalIo);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            ExecutionBoundaryPolicy.ValidateWriterRegistration(
                mode,
                policy.PermittedWriterKind,
                accessesPhysicalIo: true));

        Assert.Contains("EXECUTION_BOUNDARY_VIOLATION", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HydronomExecutionMode.EstimatedSil)]
    [InlineData(HydronomExecutionMode.IntegratedSil)]
    [InlineData(HydronomExecutionMode.Replay)]
    [InlineData(HydronomExecutionMode.Shadow)]
    [InlineData(HydronomExecutionMode.Hil)]
    [InlineData(HydronomExecutionMode.Field)]
    public void CSharpReferenceSimAdapter_MustBeRejectedOutsideReferenceSil(HydronomExecutionMode forbiddenMode)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ExecutionBoundaryPolicy.ValidateWriterRegistration(
                forbiddenMode,
                ActuationWriterKind.CSharpReferenceSimAdapter,
                accessesPhysicalIo: false));

        Assert.Contains("EXECUTION_BOUNDARY_VIOLATION", ex.Message, StringComparison.Ordinal);
    }
}

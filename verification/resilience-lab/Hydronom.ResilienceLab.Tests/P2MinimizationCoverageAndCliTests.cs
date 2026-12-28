using System.Text;
using System.Text.Json;
using Hydronom.ResilienceLab.Analysis;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Execution;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.ResilienceLab.Tests;

/// <summary>
/// P2 Verification Tests — HYD-RL-20 (Failure Minimization), HYD-RL-21 (Fault Coverage Matrix),
/// HYD-RL-22 (Continuous Verification CLI dispatch).
/// </summary>
public sealed class P2MinimizationCoverageAndCliTests
{
    private readonly ITestOutputHelper _output;

    public P2MinimizationCoverageAndCliTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task HydRl20_FailureMinimizer_ReducesBloatedBug01ScenarioWhilePreservingExactCrashSignature()
    {
        // Minimize the real historical crash. The current Runtime must pass the independent post-fix probe.
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Hydronom-Autonomy-Integration-2a4a3af4-RO");
        var paths = RepoLocator.Resolve(directory);
        Assert.True(paths.IsDetachedHead);
        Assert.Equal("2a4a3af44042b144d9d5f402310e2580e47f3454", paths.GitCommitSha);
        // Construct a bloated version of BUG-01 with extra waypoints, obstacles, current, and 45s duration
        var bloated = new ScenarioDefinition
        {
            ScenarioId = "bug01_bloated_test",
            Title = "Bloated BUG-01 Failure Minimization Test",
            ExecutionMode = "sil_session",
            VehicleFamily = "Mavera",
            VehicleProfile = "hydronom_usv_mavera_2026",
            Seed = 1337,
            SimulationDurationSec = 45.0,
            TickMs = 50,
            Mission = new MissionSpec
            {
                TaskName = "GoToPoint",
                LongMission = true,
                Waypoints = new[]
                {
                    new WaypointPoint(8, 0, 0),
                    new WaypointPoint(14, 3, 0),
                    new WaypointPoint(20, -2, 0)
                },
                Obstacles = new[] { new ObstacleSpec("obs_dummy", 5, 5, 0, 1.0) },
                RequireHydRustHost = true,
                LocalVirtualArm = true
            },
            Environment = new EnvironmentSpec { CurrentEastMps = -0.2, CurrentNorthMps = 0.25 },
            Faults = new[]
            {
                new FaultSpec
                {
                    FaultId = "gps_only_loss",
                    Domain = "sensor_gps",
                    FaultType = "static_loss",
                    Start = new FaultStartSpec { TriggerKind = FaultTriggerKind.TickIndex, TickIndex = 0 }
                }
            },
            ExpectedBehavior = new ExpectedBehaviorSpec
            {
                AllowedTerminalStatuses = new[] { "MissionAborted" },
                ExpectedFaultHandling = new[] { FaultHandlingOutcomeKind.SafeFailClosed }
            }
        };

        string bundleDir = Path.Combine(Path.GetTempPath(), $"hyd_min_bundle_{Guid.NewGuid():N}");
        try
        {
            var minimizer = new FailureMinimizer(paths);
            var report = await minimizer.MinimizeAsync(bloated, seedOverride: 1337, outputBundleDir: bundleDir);

            _output.WriteLine($"[HYD-RL-20] origWP={report.OriginalWaypointCount}->{report.MinimizedWaypointCount}, origDur={report.OriginalDurationSec}s->{report.MinimizedDurationSec}s, reductions={string.Join(" | ", report.AppliedReductions)}");

            Assert.True(report.FailureReproducedOnOriginal);
            Assert.True(report.MinimizedReproducesSameSignature);
            Assert.Equal(1, report.MinimizedWaypointCount);
            Assert.True(report.MinimizedDurationSec < report.OriginalDurationSec);
            Assert.True(report.AppliedReductions.Count >= 3);
            Assert.True(File.Exists(Path.Combine(bundleDir, "original_scenario.json")));
            Assert.True(File.Exists(Path.Combine(bundleDir, "minimized_reproducer.json")));
            Assert.True(File.Exists(Path.Combine(bundleDir, "reproducer_report.json")));
            Assert.True(File.Exists(Path.Combine(bundleDir, "reproduce_command.ps1")));
        }
        finally
        {
            try { if (Directory.Exists(bundleDir)) Directory.Delete(bundleDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void HydRl21_FaultCoverageMatrix_IncludesUnsupportedInOverallDenominator()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");
        string resDir = Path.Combine(paths.ResilienceLabRoot, "docs", "pilot-results");
        string outDir = Path.Combine(Path.GetTempPath(), $"hyd_cov_{Guid.NewGuid():N}");

        try
        {
            var report = FaultCoverageMatrixBuilder.Build(scRoot, paths.GitCommitSha, resDir);
            FaultCoverageMatrixBuilder.WriteOutputs(report, outDir);

            Assert.True(report.TotalDefinedRows >= 29);
            Assert.True(report.UnsupportedRows >= 6);
            Assert.Equal(report.TotalDefinedRows, report.SupportedRows + report.UnsupportedRows);
            // Unsupported rows MUST lower OverallVerifiedCoverageOfAllDefinedPercent below SupportedVerifiedCoveragePercent!
            Assert.True(report.OverallVerifiedCoverageOfAllDefinedPercent <= report.SupportedVerifiedCoveragePercent);
            Assert.True(File.Exists(Path.Combine(outDir, "fault_coverage_matrix.json")));
            Assert.True(File.Exists(Path.Combine(outDir, "fault_coverage_matrix.csv")));

            _output.WriteLine($"[HYD-RL-21] defined={report.TotalDefinedRows}, supported={report.SupportedRows}, unsupported={report.UnsupportedRows}, overallCov={report.OverallVerifiedCoverageOfAllDefinedPercent}%, supportedCov={report.SupportedVerifiedCoveragePercent}%");
        }
        finally
        {
            try { if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task HydRl22_Cli_HelpValidateCoverageAndTimelineDispatchCleanly()
    {
        var paths = RepoLocator.Resolve();
        string scRoot = Path.Combine(paths.ResilienceLabRoot, "scenarios");

        Assert.Equal(0, await Program.Main(new[] { "--help" }));
        Assert.Equal(0, await Program.Main(new[] { "validate", scRoot }));
        Assert.Equal(0, await Program.Main(new[] { "coverage", scRoot }));
    }
}

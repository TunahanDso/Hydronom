using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;
using Xunit;

namespace Hydronom.ResilienceLab.Tests;

public sealed class EvidenceArchiveTests
{
    [Fact]
    public void RedactSensitiveText_ScrubsUserProfilePathsAndTokens()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string fakeToken = "gho" + "_1234567890ABCDEF1234";
        string fakeJwt = "eyJhbGciOiJIUzI1NiJ9" + ".abcdef";
        string raw = $"Path={userProfile}\\secret.txt Auth=Bearer {fakeJwt} Token={fakeToken}";
        string redacted = EvidenceArchiveWriter.RedactSensitiveText(raw);

        Assert.DoesNotContain(userProfile, redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fakeToken, redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fakeJwt, redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<USERPROFILE>", redacted);
        Assert.Contains("<REDACTED_TOKEN>", redacted);
    }

    [Fact]
    public void WriteArchive_SealsChecksumsAndDetectsTampering()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"hydronom_rl_archive_test_{Guid.NewGuid():N}");
        try
        {
            var sc = new ScenarioDefinition
            {
                ScenarioId = "archive_seal_test",
                VehicleFamily = "Mavera",
                VehicleProfile = "hydronom_usv_mavera_2026",
                Mission = new MissionSpec { Waypoints = new[] { new WaypointPoint(5, 0, 0) } }
            };

            var run = new RunExecutionRecord
            {
                RunId = "run_1",
                ScenarioId = sc.ScenarioId,
                Role = "baseline",
                ExecutionScope = ExecutionScopeKind.ProductionSilTwoProcess,
                VehicleFamily = sc.VehicleFamily,
                VehicleProfile = sc.VehicleProfile,
                VehicleProfileDigest = "0000",
                ConfigDigestSha256 = "1111",
                ScenarioDigestSha256 = sc.ComputeCanonicalDigest(),
                GitCommitSha = "abcdef1",
                Seed = 1337,
                StartedUtc = DateTime.UtcNow.AddSeconds(-2),
                FinishedUtc = DateTime.UtcNow,
                RuntimePid = 1234,
                HydRustPid = 5678,
                MissionOutcome = MissionOutcomeKind.MissionCompleted,
                RawTerminalStatus = "MissionCompleted",
                MissionCompleted = true,
                RealRuntimeOutputObserved = true,
                Trace = new[]
                {
                    new TickTraceRecord(0, 0.05, 1234, 5678, sc.VehicleProfile, "mavera-usv-2026", "AUTO",
                        1, 0, 0, 0, 1, false, false, "RUST_HOST_APPLIED", 10, 0, 0, 0, 10, 0, 0, 0,
                        0.1, 0, 0, 0.5, 0, 0, 0, 0.1, 0, 0, 0, 0.001, 49.99, 0, 0, 0, false, false, false, "NONE", "Navigate", "OK")
                },
                RuntimeStderrRedacted = $"Simulated log from {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)} with {"gho" + "_SecretToken1234567890"}"
            };

            var eval = new ExperimentEvaluationResult
            {
                ExperimentRunId = "exp_archive_seal_1",
                ScenarioId = sc.ScenarioId,
                Title = "Archive Seal Test",
                VehicleFamily = sc.VehicleFamily,
                VehicleProfile = sc.VehicleProfile,
                Seed = 1337,
                ExecutionScope = ExecutionScopeKind.ProductionSilTwoProcess,
                Classification = TestClassification.PASS,
                MissionOutcome = MissionOutcomeKind.MissionCompleted,
                FaultHandlingOutcome = FaultHandlingOutcomeKind.NotApplicable,
                SummaryReason = "Verified",
                BaselineRun = run,
                Metrics = new ResilienceMetricsSummary { ProcessSurvival = true }
            };

            EvidenceArchiveWriter.WriteArchive(tempDir, sc, eval);

            // Verify clean archive passes SHA-256 verification and redaction
            var (valid, errors, manifest) = EvidenceArchiveWriter.VerifyArchive(tempDir);
            Assert.True(valid, string.Join("; ", errors));
            Assert.NotNull(manifest);
            Assert.True(File.Exists(Path.Combine(tempDir, "hydronom_data_archive", "manifest.json")));
            Assert.True(File.Exists(Path.Combine(tempDir, "intelligence_lab_compat.json")));

            string savedLog = File.ReadAllText(Path.Combine(tempDir, "runtime.log"));
            Assert.DoesNotContain("SecretToken1234567890", savedLog);

            // Tamper with terminal_state.json -> verification MUST fail!
            File.AppendAllText(Path.Combine(tempDir, "terminal_state.json"), "\n// tampered");
            var (validAfterTamper, tamperErrors, _) = EvidenceArchiveWriter.VerifyArchive(tempDir);
            Assert.False(validAfterTamper);
            Assert.Contains(tamperErrors, e => e.Contains("Checksum mismatch", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}

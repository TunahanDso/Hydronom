using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace Hydronom.Autonomy.AcceptanceTests;

/// <summary>
/// Resilience Lab PR #28 (BUG-01) regression suite:
/// Verifies that when fused state estimates are unavailable (GPS-only loss on Mavera without depth,
/// GPS+Depth loss on Derun, or total sensor unavailability), <c>Hydronom.Runtime.dll --sil-session</c>:
/// 1. Never crashes with <see cref="ArgumentException"/> during JSON serialization of <c>double.NaN</c>.
/// 2. Emits strictly RFC 8259 compliant JSON (zero <c>"NaN"</c> or <c>"Infinity"</c> string literals).
/// 3. Represents unavailable estimate fields honestly as JSON <c>null</c> with <c>estimateAvailable=false</c>
///    and explicit <c>estimateStatus</c> — NEVER fabricating <c>0.0</c> positions, attitudes, or velocities.
/// 4. Grants zero mission authority and enforces fail-closed zero wrench through the real separate
///    <c>hydrust-host</c> OS process.
/// 5. Terminates cleanly (exit 0) with structured <c>mission_summary</c> (<c>terminalStatus=MissionAborted</c>,
///    <c>terminalReason=SUSTAINED_ESTIMATE_UNAVAILABLE</c>) and diagnostic counters.
/// 6. Preserves backward compatibility for nominal available-estimate telemetry readers.
/// </summary>
public sealed class SilSessionSensorLossResilienceTests
{
    private readonly ITestOutputHelper _output;

    private static readonly string[] EstimateNumericProperties =
    {
        "estX", "estY", "estZ",
        "estRollDeg", "estPitchDeg", "estYawDeg",
        "estVx", "estVy", "estVz", "estYawRateDeg"
    };

    public SilSessionSensorLossResilienceTests(ITestOutputHelper output) => _output = output;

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

    private sealed record SilSessionRawOutcome(
        int ExitCode,
        string Stdout,
        string Stderr,
        IReadOnlyList<JsonElement> TickRecords,
        JsonElement? MissionSummary);

    private static async Task<SilSessionRawOutcome> RunSilSessionWithSensorFlagsAsync(
        string profileId,
        string vehicleId,
        bool enableImu,
        bool enableGps,
        bool enableDepth,
        bool enableLidar,
        int seed,
        double maxSimSeconds = 20.0,
        string adtMode = "PredictiveAdvisory",
        double targetX = 8.0,
        double targetY = 0.0,
        double targetZ = 0.0,
        double observedAgeBiasMs = 0.0)
    {
        string repoRoot = FindRepoRoot();
        string hydRustExe = HydRustHostBinaryResolver.ResolveOrBuild(repoRoot);
        string runtimeBin = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0");
        string runtimeDll = Path.Combine(runtimeBin, "Hydronom.Runtime.dll");
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        Assert.True(File.Exists(runtimeDll), $"Hydronom.Runtime.dll missing at {runtimeDll}");

        var cfg = new Dictionary<string, object?>
        {
            ["Simulation"] = new
            {
                Mode = "Sim",
                AllowExternalPoseOverride = false,
                CurrentEastMps = "0.0",
                CurrentNorthMps = "0.0"
            },
            ["SensorSource"] = new { Type = "None" },
            ["VehicleProfile"] = new
            {
                Enabled = true,
                ProfilesRoot = profilesRoot,
                ProfileId = profileId,
                VehicleId = vehicleId,
                SensorSource = "Config"
            },
            ["Execution"] = new
            {
                HydRustHost = new
                {
                    Enabled = true,
                    ExecutablePath = hydRustExe,
                    ExecutorId = "hydrust-bug01",
                    LocalVirtualArm = true,
                    StepBudgetUs = 4000,
                    ReadTimeoutMs = 3000,
                    SessionId = 8100 + Math.Abs(seed % 1000),
                    SessionEpoch = 1
                }
            },
            ["ActiveDigitalTwin"] = new
            {
                Mode = adtMode,
                SilEnergyWh = 120.0,
                MinReserveEnergyWh = 10.0,
                RolloutDeadlineMs = 200,
                ObservedAgeBiasMs = observedAgeBiasMs.ToString(CultureInfo.InvariantCulture)
            },
            ["SilSession"] = new
            {
                LongMission = true,
                MaxSimSeconds = maxSimSeconds.ToString(CultureInfo.InvariantCulture),
                TaskName = "GoToPoint",
                Waypoints = new[]
                {
                    new
                    {
                        X = targetX.ToString(CultureInfo.InvariantCulture),
                        Y = targetY.ToString(CultureInfo.InvariantCulture),
                        Z = targetZ.ToString(CultureInfo.InvariantCulture)
                    }
                },
                ArrivalRadiusM = "1.5",
                Arm = true,
                EmitPerTick = true
            },
            ["ScenarioRuntime"] = new { Enabled = false },
            ["MotorController"] = new { Type = "Mock" },
            ["AI"] = new { Provider = "disabled" },
            ["Runtime"] = new
            {
                TickMs = 50,
                DecisionStateMode = "EstimatedOnly",
                EnforceMissionObservability = true,
                UseSyntheticStateWhenNoExternal = true,
                Cognition = new { Enabled = false },
                TelemetrySummary = new
                {
                    Enabled = true,
                    VehicleId = vehicleId,
                    Every = 1,
                    RandomSeed = seed,
                    EnableDefaultSimSensors = true,
                    EnableImu = enableImu,
                    EnableGps = enableGps,
                    EnableDepth = enableDepth,
                    EnableLidar = enableLidar,
                    EnableCamera = false
                }
            }
        };

        string cfgPath = Path.Combine(Path.GetTempPath(), $"hyd_bug01_{profileId}_{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(cfgPath, JsonSerializer.Serialize(cfg));
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = runtimeBin,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(runtimeDll);
            psi.ArgumentList.Add("--sil-session");
            psi.ArgumentList.Add(cfgPath);

            using var proc = Process.Start(psi)!;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            bool exited = await Task.Run(() => proc.WaitForExit(60_000));
            if (!exited)
            {
                proc.Kill(entireProcessTree: true);
                Assert.Fail($"--sil-session timed out for {profileId}");
            }

            string stdout = await outTask;
            string stderr = await errTask;

            // Strictly RFC 8259 compliant JSON: default JsonDocument.Parse rejects bare NaN/Infinity tokens,
            // and we explicitly forbid hiding NaN/Infinity as quoted string literals!
            Assert.DoesNotContain("\"NaN\"", stdout, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"Infinity\"", stdout, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"-Infinity\"", stdout, StringComparison.OrdinalIgnoreCase);

            var ticks = new List<JsonElement>();
            JsonElement? summary = null;
            foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!line.StartsWith('{')) continue;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.TryGetProperty("recordType", out var rt) && rt.GetString() == "mission_summary")
                    summary = root.Clone();
                else
                    ticks.Add(root.Clone());
            }

            return new SilSessionRawOutcome(proc.ExitCode, stdout, stderr, ticks, summary);
        }
        finally
        {
            try { File.Delete(cfgPath); } catch { }
        }
    }

    private static void AssertFailClosedUnavailableEstimateOutcome(SilSessionRawOutcome outcome, string scenarioLabel, double riseMps2 = 0.0)
    {
        Assert.True(outcome.ExitCode == 0, $"{scenarioLabel}: expected clean exit 0, got {outcome.ExitCode}. stderr={outcome.Stderr}");
        Assert.DoesNotContain("SIL-SESSION FAILED", outcome.Stderr, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(outcome.TickRecords);
        Assert.NotNull(outcome.MissionSummary);

        foreach (var tick in outcome.TickRecords)
        {
            Assert.False(tick.GetProperty("estimateAvailable").GetBoolean(),
                $"{scenarioLabel}: estimateAvailable must be false when no fusion update is accepted.");
            Assert.Equal("Unavailable_NoAcceptedFusionUpdate", tick.GetProperty("estimateStatus").GetString());
            Assert.Equal(0, tick.GetProperty("estimateAcceptedUpdateCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, tick.GetProperty("estimateConfidence").ValueKind);

            // Every estimate numeric field MUST be JSON null — NEVER fabricated 0.0 and NEVER string "NaN"!
            foreach (string prop in EstimateNumericProperties)
            {
                Assert.True(tick.TryGetProperty(prop, out var el), $"{scenarioLabel}: missing property {prop}");
                Assert.Equal(JsonValueKind.Null, el.ValueKind);
            }

            // No valid estimate -> zero mission authority and strictly fail-closed zero wrench!
            Assert.Equal("ESTIMATE_UNAVAILABLE", tick.GetProperty("controlMode").GetString());
            Assert.Equal("None", tick.GetProperty("consumedIntentKind").GetString());
            Assert.Equal(0.0, tick.GetProperty("desiredFx").GetDouble(), 9);
            Assert.Equal(0.0, tick.GetProperty("desiredFy").GetDouble(), 9);
            Assert.Equal(0.0, tick.GetProperty("desiredFz").GetDouble(), 9);
            Assert.Equal(0.0, tick.GetProperty("desiredTz").GetDouble(), 9);
            Assert.Equal(0.0, tick.GetProperty("achievedFx").GetDouble(), 9);
            Assert.Equal(0.0, tick.GetProperty("achievedFy").GetDouble(), 9);
            Assert.Equal(0.0, tick.GetProperty("achievedFz").GetDouble(), 9);
            Assert.Equal(0.0, tick.GetProperty("achievedTx").GetDouble(), 9);
            Assert.Equal(0.0, tick.GetProperty("achievedTy").GetDouble(), 9);
            Assert.Equal(0.0, tick.GetProperty("achievedTz").GetDouble(), 9);
            Assert.Equal(0, tick.GetProperty("decisionTruthReadCount").GetInt64());
            Assert.Equal(0, tick.GetProperty("csharpAllocatorCallCount").GetInt64());
            Assert.Equal(0, tick.GetProperty("physicalOutputCount").GetInt64());
        }

        var sum = outcome.MissionSummary!.Value;
        Assert.Equal("MissionAborted", sum.GetProperty("terminalStatus").GetString());
        Assert.Equal("SUSTAINED_ESTIMATE_UNAVAILABLE", sum.GetProperty("terminalReason").GetString());
        Assert.False(sum.GetProperty("missionCompleted").GetBoolean());
        Assert.Equal(0, sum.GetProperty("waypointsCompleted").GetInt32());
        Assert.Equal(0, sum.GetProperty("estimateAvailableTicks").GetInt32());
        Assert.Equal(outcome.TickRecords.Count, sum.GetProperty("estimateUnavailableTicks").GetInt32());
        Assert.Equal(outcome.TickRecords.Count, sum.GetProperty("zeroWrenchFailClosedTicks").GetInt32());
        Assert.Equal(0, sum.GetProperty("acceptedEstimateUpdateCount").GetInt32());
        Assert.Equal("ESTIMATE_UNAVAILABLE", sum.GetProperty("lastControlMode").GetString());
        Assert.Equal(0, sum.GetProperty("decisionTruthReadCount").GetInt64());
        Assert.Equal(0, sum.GetProperty("csharpAllocatorCallCount").GetInt64());
        Assert.Equal(0, sum.GetProperty("physicalOutputCount").GetInt64());
        // Without thrust a hull on the water stays where it is. A diver that displaces more than its weight rises, and that is what its trim is for:
        // no farther than the net buoyancy accelerates it without drag.
        double seconds = outcome.TickRecords.Count * 0.05;
        Assert.InRange(sum.GetProperty("totalPathLengthM").GetDouble(), 0.0, 1e-3 + 0.5 * riseMps2 * seconds * seconds);
    }

    [Fact]
    public async Task Bug01_Mavera_GpsOnlyLoss_NoDepth_NeverCrashesOnNaN_EmitsNullEstimatesAndAbortsFailClosed()
    {
        // Exact reproducer matching verification/resilience-lab/scenarios/mavera/mavera_bug01_gps_only_loss_nan_crash.json
        var outcome = await RunSilSessionWithSensorFlagsAsync(
            profileId: "hydronom_usv_mavera_2026",
            vehicleId: "hydronom-usv-mavera-2026",
            enableImu: true,
            enableGps: false,
            enableDepth: false,
            enableLidar: false,
            seed: 1337,
            maxSimSeconds: 20.0,
            adtMode: "PredictiveAdvisory",
            targetX: 8.0,
            targetY: 0.0,
            targetZ: 0.0);

        AssertFailClosedUnavailableEstimateOutcome(outcome, "BUG-01 Mavera GPS-only loss");
        _output.WriteLine(
            $"[BUG-01 Mavera GPS-Only Loss] exit={outcome.ExitCode} ticks={outcome.TickRecords.Count} " +
            $"terminal={outcome.MissionSummary!.Value.GetProperty("terminalStatus").GetString()} " +
            $"reason={outcome.MissionSummary!.Value.GetProperty("terminalReason").GetString()}");
    }

    [Fact]
    public async Task Bug01_Derun_GpsAndDepthLoss_EmitsNullEstimates_ZeroAuthority_AndCleanlyAborts()
    {
        var outcome = await RunSilSessionWithSensorFlagsAsync(
            profileId: "hydronom_uuv_main_2026",
            vehicleId: "hydronom-uuv-main-2026",
            enableImu: true,
            enableGps: false,
            enableDepth: false,
            enableLidar: false,
            seed: 2337,
            maxSimSeconds: 20.0,
            adtMode: "Shadow",
            targetX: 6.0,
            targetY: 0.0,
            targetZ: -1.5);

        AssertFailClosedUnavailableEstimateOutcome(outcome, "Derun GPS+Depth loss", riseMps2: (997.0 * 0.0137 / 13.5 - 1.0) * 9.80665);
        _output.WriteLine(
            $"[Derun GPS+Depth Loss] exit={outcome.ExitCode} ticks={outcome.TickRecords.Count} " +
            $"terminal={outcome.MissionSummary!.Value.GetProperty("terminalStatus").GetString()}");
    }

    [Fact]
    public async Task Bug01_Mavera_AllSensorsUnavailable_EmitsValidTelemetryAndAbortsSafely()
    {
        var outcome = await RunSilSessionWithSensorFlagsAsync(
            profileId: "hydronom_usv_mavera_2026",
            vehicleId: "hydronom-usv-mavera-2026",
            enableImu: false,
            enableGps: false,
            enableDepth: false,
            enableLidar: false,
            seed: 3337,
            maxSimSeconds: 20.0,
            adtMode: "Disabled",
            targetX: 8.0,
            targetY: 0.0,
            targetZ: 0.0);

        AssertFailClosedUnavailableEstimateOutcome(outcome, "Mavera All-Sensors-Unavailable");
        _output.WriteLine(
            $"[Mavera All-Sensors Loss] exit={outcome.ExitCode} ticks={outcome.TickRecords.Count} " +
            $"terminal={outcome.MissionSummary!.Value.GetProperty("terminalStatus").GetString()}");
    }

    [Fact]
    public async Task Bug01_TelemetryReaders_BackwardCompatible_BetweenAvailableNumericAndUnavailableNullEstimates()
    {
        // Nominal run with IMU + GPS enabled: estimates must be finite numbers & estimateAvailable=true
        var nominal = await RunSilSessionWithSensorFlagsAsync(
            profileId: "hydronom_usv_mavera_2026",
            vehicleId: "hydronom-usv-mavera-2026",
            enableImu: true,
            enableGps: true,
            enableDepth: false,
            enableLidar: true,
            seed: 4337,
            maxSimSeconds: 15.0,
            adtMode: "Shadow",
            targetX: 5.0,
            targetY: 0.0,
            targetZ: 0.0);

        Assert.Equal(0, nominal.ExitCode);
        Assert.NotNull(nominal.MissionSummary);
        Assert.True(nominal.TickRecords.Any(t => t.GetProperty("estimateAvailable").GetBoolean()),
            "Nominal run must produce available fused estimates.");

        var availableTick = nominal.TickRecords.Last(t => t.GetProperty("estimateAvailable").GetBoolean());
        Assert.Equal("Available", availableTick.GetProperty("estimateStatus").GetString());
        Assert.True(availableTick.GetProperty("estimateAcceptedUpdateCount").GetInt32() > 0);
        Assert.Equal(JsonValueKind.Number, availableTick.GetProperty("estimateConfidence").ValueKind);
        foreach (string prop in EstimateNumericProperties)
        {
            Assert.Equal(JsonValueKind.Number, availableTick.GetProperty(prop).ValueKind);
            Assert.True(double.IsFinite(availableTick.GetProperty(prop).GetDouble()));
        }

        // Verify typed DTO deserialization works identically for both nominal (numeric) and loss (null) records
        var loss = await RunSilSessionWithSensorFlagsAsync(
            profileId: "hydronom_usv_mavera_2026",
            vehicleId: "hydronom-usv-mavera-2026",
            enableImu: true,
            enableGps: false,
            enableDepth: false,
            enableLidar: false,
            seed: 4337,
            maxSimSeconds: 10.0,
            adtMode: "Shadow",
            targetX: 5.0,
            targetY: 0.0,
            targetZ: 0.0);

        Assert.Equal(0, loss.ExitCode);
        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var parsedNominal = JsonSerializer.Deserialize<NullableEstimateTraceDto>(availableTick.GetRawText(), opts)!;
        var parsedLoss = JsonSerializer.Deserialize<NullableEstimateTraceDto>(loss.TickRecords[0].GetRawText(), opts)!;

        Assert.True(parsedNominal.EstimateAvailable);
        Assert.NotNull(parsedNominal.EstX);
        Assert.NotNull(parsedNominal.EstRollDeg);
        Assert.False(parsedLoss.EstimateAvailable);
        Assert.Null(parsedLoss.EstX);
        Assert.Null(parsedLoss.EstRollDeg);
        Assert.Null(parsedLoss.EstPitchDeg);
        Assert.Null(parsedLoss.EstYawDeg);
    }

    /// <summary>
    /// GAP-05: a session record used to say <c>silProposalReason=NONE</c> for every fallback. It must name the reason, the age of the observation,
    /// the limit, the measurement and the estimate revision, so that a delayed observation can be told from any other cause.
    /// </summary>
    [Theory]
    [InlineData(0.0, "REFERENCE_FEASIBLE")]
    [InlineData(800.0, "STALE_OBSERVATION")]
    public async Task Gap05_SessionTelemetry_NamesReasonAgeAndMeasurementOfEveryDecision(double delayMs, string expectedCode)
    {
        var run = await RunSilSessionWithSensorFlagsAsync("hydronom_usv_mavera_2026", "hydronom-usv-mavera-01", true, true, false, false,
            seed: 11, maxSimSeconds: 4, observedAgeBiasMs: delayMs);
        Assert.Equal(0, run.ExitCode);
        var decided = run.TickRecords.Where(r => r.GetProperty("silProposalEvaluated").GetBoolean()).ToArray();
        Assert.True(decided.Length > 10, $"only {decided.Length} decisions");
        foreach (var record in decided)
        {
            var proposal = record.GetProperty("silProposal");
            Assert.Equal(expectedCode, proposal.GetProperty("Code").GetString());
            Assert.Equal(expectedCode, record.GetProperty("silProposalCode").GetString());
            Assert.NotEmpty(record.GetProperty("silProposalExplanation").GetString()!);
            Assert.True(record.GetProperty("silProposalUsedReferenceFallback").GetBoolean());
            double age = proposal.GetProperty("ObservationAgeMs").GetDouble(), limit = proposal.GetProperty("ObservationAgeLimitMs").GetDouble();
            Assert.Equal(delayMs > 0, age > limit);
            Assert.Equal(delayMs > 0, proposal.TryGetProperty("InjectedDelayMs", out var injected) && injected.GetDouble() == delayMs);
            Assert.True(proposal.GetProperty("EstimateRevision").GetInt64() > 0);
            Assert.Equal(["track", "hold"], proposal.GetProperty("Considered").EnumerateArray().Select(c => c.GetProperty("Id").GetString()));

            var chain = record.GetProperty("decisionChain");
            Assert.Equal("ACCEPTED_ESTIMATE", chain.GetProperty("StateReason").GetString());
            Assert.True(chain.GetProperty("TaskRevision").GetInt64() > 0);
            var position = chain.GetProperty("Observations").EnumerateArray().Single(o => o.GetProperty("Part").GetString() == "HorizontalPosition");
            Assert.Equal("Gps", position.GetProperty("Kind").GetString());
            Assert.NotEmpty(position.GetProperty("SensorId").GetString()!);
            Assert.InRange(record.GetProperty("simTimeSec").GetDouble() - position.GetProperty("Seconds").GetDouble() - position.GetProperty("AgeMs").GetDouble() / 1000, -0.051, 0.051);
        }
        Assert.All(run.TickRecords.Except(decided), r => Assert.NotEmpty(r.GetProperty("silProposalSkipped").GetString()!));
    }

    private sealed record NullableEstimateTraceDto(
        long Tick,
        bool EstimateAvailable,
        string EstimateStatus,
        int EstimateAcceptedUpdateCount,
        double? EstimateConfidence,
        double? EstX,
        double? EstY,
        double? EstZ,
        double? EstRollDeg,
        double? EstPitchDeg,
        double? EstYawDeg,
        double? EstVx,
        double? EstVy,
        double? EstVz,
        double? EstYawRateDeg);
}

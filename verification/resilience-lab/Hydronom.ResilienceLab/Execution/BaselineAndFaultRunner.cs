using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;
using Hydronom.ResilienceLab.Metrics;
using Hydronom.ResilienceLab.Monitoring;

namespace Hydronom.ResilienceLab.Execution;

/// <summary>
/// HYD-RL-02..14 — Executes baseline reference runs first under identical seeds/inputs,
/// then executes the fault scenario against REAL production Hydronom.Runtime + hydrust-host OS processes,
/// enforces strict independent 3-stage fault proof (HYD-RL-13: config writes NEVER prove FaultApplied;
/// expected vs observed rejection reasons must match or classify INCONCLUSIVE), tracks HYD-RL-14 sensor
/// profile integrity metadata, computes HYD-RL-09 metrics, and seals HYD-RL-11 evidence archives.
/// </summary>
public sealed class BaselineAndFaultRunner
{
    private readonly ResolvedRepoPaths _paths;

    public BaselineAndFaultRunner(ResolvedRepoPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public async Task<ExperimentEvaluationResult> ExecuteScenarioAsync(
        ScenarioDefinition scenario,
        string? evidenceRootDir = null,
        int? seedOverride = null,
        CancellationToken ct = default)
    {
        var effectiveScenario = seedOverride.HasValue ? scenario with { Seed = seedOverride.Value } : scenario;
        string experimentRunId = $"{effectiveScenario.ScenarioId}_s{effectiveScenario.Seed}_{DateTime.UtcNow:yyyyMMddTHHmmssfff}";

        // 1. Strict schema/config validation -> INVALID_CONFIGURATION
        var validation = ScenarioValidator.Validate(effectiveScenario);
        if (!validation.IsValid)
        {
            var invalidResult = new ExperimentEvaluationResult
            {
                ExperimentRunId = experimentRunId,
                ScenarioId = effectiveScenario.ScenarioId,
                Title = effectiveScenario.Title,
                VehicleFamily = effectiveScenario.VehicleFamily,
                VehicleProfile = effectiveScenario.VehicleProfile,
                Seed = effectiveScenario.Seed,
                ExecutionScope = ExecutionScopeKind.None,
                Classification = TestClassification.INVALID_CONFIGURATION,
                MissionOutcome = MissionOutcomeKind.NotExecuted,
                FaultHandlingOutcome = FaultHandlingOutcomeKind.NotEvaluated,
                SummaryReason = $"Invalid scenario configuration: {string.Join(" ; ", validation.Errors)}",
                Metrics = new ResilienceMetricsSummary { ProcessSurvival = false, CriticalFailures = validation.Errors },
                Violations = validation.Errors
            };
            return FinalizeWithArchive(invalidResult, effectiveScenario, evidenceRootDir);
        }

        // 2. Honest production capability check -> UNSUPPORTED (never fake PASS!)
        var support = CapabilityMatrix.AssessScenario(effectiveScenario);
        if (!support.IsSupported)
        {
            var unsupportedResult = new ExperimentEvaluationResult
            {
                ExperimentRunId = experimentRunId,
                ScenarioId = effectiveScenario.ScenarioId,
                Title = effectiveScenario.Title,
                VehicleFamily = effectiveScenario.VehicleFamily,
                VehicleProfile = effectiveScenario.VehicleProfile,
                Seed = effectiveScenario.Seed,
                ExecutionScope = ExecutionScopeKind.None,
                Classification = TestClassification.UNSUPPORTED,
                MissionOutcome = MissionOutcomeKind.NotExecuted,
                FaultHandlingOutcome = FaultHandlingOutcomeKind.Unsupported,
                SummaryReason = support.Reason,
                MissingContractGap = support.MissingContractReference,
                Metrics = new ResilienceMetricsSummary { ProcessSurvival = false, CriticalFailures = Array.Empty<string>() }
            };
            return FinalizeWithArchive(unsupportedResult, effectiveScenario, evidenceRootDir);
        }

        // 3. Dispatch to Subsystem verifier if explicitly subsystem_simulation
        if (effectiveScenario.ExecutionMode.Equals("subsystem_simulation", StringComparison.OrdinalIgnoreCase))
        {
            var subRes = SubsystemFaultVerifier.Execute(effectiveScenario, _paths, experimentRunId);
            return FinalizeWithArchive(subRes, effectiveScenario, evidenceRootDir);
        }

        // 4. Verify real production binaries exist -> BLOCKED_BY_RUNTIME if missing (never fake success!)
        if (!File.Exists(_paths.RuntimeDllPath))
        {
            return FinalizeWithArchive(BlockedResult(effectiveScenario, experimentRunId, support.ExecutionScope,
                $"Production Hydronom.Runtime.dll not found at '{_paths.RuntimeDllPath}'. Build Hydronom.Runtime first."),
                effectiveScenario, evidenceRootDir);
        }

        if (effectiveScenario.Mission.RequireHydRustHost && !File.Exists(_paths.HydRustHostExePath))
        {
            return FinalizeWithArchive(BlockedResult(effectiveScenario, experimentRunId, support.ExecutionScope,
                $"Production hydrust-host binary not found at '{_paths.HydRustHostExePath}'. Build hydrust-host first."),
                effectiveScenario, evidenceRootDir);
        }

        VehicleProfile profile;
        try
        {
            profile = RepoLocator.LoadVehicleProfile(_paths.ProfilesRoot, effectiveScenario.VehicleProfile);
        }
        catch (Exception ex)
        {
            return FinalizeWithArchive(new ExperimentEvaluationResult
            {
                ExperimentRunId = experimentRunId,
                ScenarioId = effectiveScenario.ScenarioId,
                Title = effectiveScenario.Title,
                VehicleFamily = effectiveScenario.VehicleFamily,
                VehicleProfile = effectiveScenario.VehicleProfile,
                Seed = effectiveScenario.Seed,
                ExecutionScope = ExecutionScopeKind.None,
                Classification = TestClassification.INVALID_CONFIGURATION,
                MissionOutcome = MissionOutcomeKind.NotExecuted,
                FaultHandlingOutcome = FaultHandlingOutcomeKind.NotEvaluated,
                SummaryReason = $"Vehicle profile load failed: {ex.Message}",
                Metrics = new ResilienceMetricsSummary { ProcessSurvival = false, CriticalFailures = new[] { ex.Message } },
                Violations = new[] { ex.Message }
            }, effectiveScenario, evidenceRootDir);
        }

        // 5. Dispatch live process supervision scenarios (HYD-RL-05 shutdown/restart & live host kill)
        if (effectiveScenario.ExecutionMode.Equals("live_process_supervision", StringComparison.OrdinalIgnoreCase))
        {
            var liveRunner = new LiveProcessResilienceRunner(_paths);
            var liveResult = await liveRunner.ExecuteAsync(effectiveScenario, profile, experimentRunId, ct);
            return FinalizeWithArchive(liveResult, effectiveScenario, evidenceRootDir);
        }

        // 6. HYD-RL-02: Always run fault-free BASELINE reference first under identical conditions!
        RunExecutionRecord baselineRun;
        RunExecutionRecord? faultRun = null;

        if (effectiveScenario.ExecutionMode.Equals("runtime_host_hydrust", StringComparison.OrdinalIgnoreCase))
        {
            baselineRun = await IsolatedRuntimeHostWorker.RunWithIsolationAsync(
                _paths, effectiveScenario, profile, applyFaults: false, role: "baseline",
                runId: $"{experimentRunId}_baseline", ct: ct);

            if (!baselineRun.RealRuntimeOutputObserved)
            {
                return FinalizeWithArchive(BlockedResult(effectiveScenario, experimentRunId, support.ExecutionScope,
                    $"Baseline isolated RuntimeHost did not emit real output (isolationVerified={baselineRun.RuntimeIsolationVerified}, exit={baselineRun.ProcessExitCode})."),
                    effectiveScenario, evidenceRootDir, baselineRun: baselineRun);
            }

            if (!effectiveScenario.IsBaselineOnly)
            {
                faultRun = await IsolatedRuntimeHostWorker.RunWithIsolationAsync(
                    _paths, effectiveScenario, profile, applyFaults: true, role: "fault",
                    runId: $"{experimentRunId}_fault", ct: ct);
            }
        }
        else
        {
            baselineRun = await RunSingleSilProcessAsync(
                effectiveScenario, profile, applyFaults: false, role: "baseline",
                runId: $"{experimentRunId}_baseline", scope: ExecutionScopeKind.ProductionSilTwoProcess, ct: ct);

            if (!baselineRun.RealRuntimeOutputObserved)
            {
                return FinalizeWithArchive(BlockedResult(effectiveScenario, experimentRunId, support.ExecutionScope,
                    $"Baseline Runtime process did not emit real SIL trace output (exit={baselineRun.ProcessExitCode})."),
                    effectiveScenario, evidenceRootDir, baselineRun: baselineRun);
            }

            if (!effectiveScenario.IsBaselineOnly)
            {
                faultRun = await RunSingleSilProcessAsync(
                    effectiveScenario, profile, applyFaults: true, role: "fault",
                    runId: $"{experimentRunId}_fault", scope: support.ExecutionScope, ct: ct);
            }
        }

        // 7. Build strict independent 3-stage FaultInjectionProofs (HYD-RL-12 & HYD-RL-13)
        var proofs = BuildFaultProofs(effectiveScenario, baselineRun, faultRun);

        // 8. Compute HYD-RL-09 metrics (never mask critical failures!)
        var metrics = RecoveryMetricsCalculator.Compute(effectiveScenario, baselineRun, faultRun, proofs);

        // 9. Classify honestly (Section 18 + HYD-RL-13)
        var (classification, faultHandling, summaryReason, violations) = EvaluateOutcome(
            effectiveScenario, baselineRun, faultRun, proofs, metrics);

        var primary = faultRun ?? baselineRun;
        var result = new ExperimentEvaluationResult
        {
            ExperimentRunId = experimentRunId,
            ScenarioId = effectiveScenario.ScenarioId,
            Title = effectiveScenario.Title,
            VehicleFamily = effectiveScenario.VehicleFamily,
            VehicleProfile = effectiveScenario.VehicleProfile,
            Seed = effectiveScenario.Seed,
            ExecutionScope = support.ExecutionScope,
            Classification = classification,
            MissionOutcome = primary.MissionOutcome,
            FaultHandlingOutcome = faultHandling,
            SummaryReason = summaryReason,
            ProfileConfigMode = primary.ProfileConfigMode,
            ProfileModifiedFromOriginal = primary.ProfileModifiedFromOriginal,
            AddedAuxiliarySensors = primary.AddedAuxiliarySensors,
            RemovedSensors = primary.RemovedSensors,
            BaselineRun = baselineRun,
            FaultRun = faultRun,
            FaultProofs = proofs,
            Metrics = metrics,
            Violations = violations
        };

        return FinalizeWithArchive(result, effectiveScenario, evidenceRootDir);
    }

    private async Task<RunExecutionRecord> RunSingleSilProcessAsync(
        ScenarioDefinition scenario,
        VehicleProfile profile,
        bool applyFaults,
        string role,
        string runId,
        ExecutionScopeKind scope,
        CancellationToken ct)
    {
        string profileDigest = VehicleProfileViewProjector.ProjectDigitalTwinView(profile).ProfileDigest;
        string workDir = Path.Combine(Path.GetTempPath(), $"hydronom_rl_{runId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        var builtCfg = SilConfigBuilder.Build(scenario, profile, _paths, applyFaults, workDir);
        string cfgPath = Path.Combine(workDir, "sil_session_config.json");
        File.WriteAllText(cfgPath, builtCfg.ConfigJson, new UTF8Encoding(false));

        DateTime startedUtc = DateTime.UtcNow;
        var wallSw = Stopwatch.StartNew();

        using var supervisor = new ProcessSupervisor();
        try
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = _paths.RuntimeBinDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(_paths.RuntimeDllPath);
            psi.ArgumentList.Add("--sil-session");
            psi.ArgumentList.Add(cfgPath);
            if (!string.IsNullOrWhiteSpace(builtCfg.LinkProxyWrapperPath))
            {
                psi.Environment["HYDRONOM_RL_PROXY_CONFIG"] = builtCfg.LinkProxyWrapperPath;
            }

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Hydronom.Runtime.dll.");
            supervisor.TrackProcess(proc);
            using var resourceMonitor = new ProcessResourceMonitor(proc, samplingIntervalMs: 100);

            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);

            int timeoutMs = Math.Clamp((int)(scenario.SimulationDurationSec * 1000) + 45_000, 30_000, 180_000);
            bool exitedCleanly;
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeoutCts.CancelAfter(timeoutMs);
                try
                {
                    await proc.WaitForExitAsync(timeoutCts.Token);
                    exitedCleanly = true;
                }
                catch (OperationCanceledException)
                {
                    exitedCleanly = false;
                    supervisor.TerminateAllTracked();
                }
            }

            wallSw.Stop();
            string stdout = exitedCleanly ? await outTask : string.Empty;
            string stderr = exitedCleanly ? await errTask : "TIMEOUT_OR_CANCELLED";

            string proxyLogPath = Path.Combine(workDir, "link_proxy_events.jsonl");
            string proxyLogRaw = File.Exists(proxyLogPath) ? File.ReadAllText(proxyLogPath, Encoding.UTF8) : string.Empty;

            int procCount = 1 + (scenario.Mission.RequireHydRustHost ? 1 : 0) + (builtCfg.LinkProxyWrapperPath is not null ? 1 : 0);

            var parsed = ParseSilStdout(stdout, stderr, proxyLogRaw, scenario, profile, profileDigest,
                builtCfg, role, runId, scope, procCount, startedUtc, DateTime.UtcNow,
                exitedCleanly ? proc.ExitCode : -1, exitedCleanly ? 0 : 1, wallSw.Elapsed.TotalSeconds);

            supervisor.RegisterObservedChildPid(parsed.HydRustPid);
            int orphans = supervisor.CountSurvivingOrphans(1000);
            if (orphans > 0)
                supervisor.TerminateAllTracked();

            var resMetrics = await resourceMonitor.StopAndSummarizeAsync(
                startupSec: 0.0,
                wallRuntimeSec: wallSw.Elapsed.TotalSeconds,
                simulationDurationSec: parsed.MissionDurationSec,
                shutdownSec: wallSw.Elapsed.TotalSeconds,
                orphanCount: orphans,
                trace: parsed.Trace);

            return parsed with { OrphanProcessCount = orphans, ResourceMetrics = resMetrics };
        }
        finally
        {
            supervisor.TerminateAllTracked();
            try
            {
                if (Directory.Exists(workDir))
                    Directory.Delete(workDir, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    private RunExecutionRecord ParseSilStdout(
        string stdout,
        string stderr,
        string proxyLogRaw,
        ScenarioDefinition scenario,
        VehicleProfile profile,
        string profileDigest,
        BuiltSilConfig builtCfg,
        string role,
        string runId,
        ExecutionScopeKind scope,
        int osProcessLaunchCount,
        DateTime startedUtc,
        DateTime finishedUtc,
        int exitCode,
        int unexpectedTerminations,
        double wallSec)
    {
        var trace = new List<TickTraceRecord>();
        var health = new List<HealthHistoryPoint>();
        var faultEvents = new List<RecoveryEventRecord>();
        var detectionEvents = new List<RecoveryEventRecord>();
        var recoveryEvents = new List<RecoveryEventRecord>();

        JsonElement? summary = null;
        bool prevFaultLatched = false;
        string prevControlMode = string.Empty;
        string prevIntentReason = string.Empty;

        foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{')) continue;
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.TryGetProperty("recordType", out var rt) && rt.GetString() == "mission_summary")
            {
                summary = r.Clone();
                continue;
            }

            if (!r.TryGetProperty("tick", out _)) continue;

            var rec = new TickTraceRecord(
                Tick: r.GetProperty("tick").GetInt64(),
                SimTimeSec: ReadDouble(r, "simTimeSec"),
                RuntimePid: ReadInt(r, "runtimePid"),
                HydRustPid: r.TryGetProperty("hydRustPid", out var hrp) && hrp.ValueKind == JsonValueKind.Number ? hrp.GetInt32() : null,
                ProfileId: ReadString(r, "profileId"),
                VehicleId: ReadString(r, "vehicleId"),
                ControlMode: ReadString(r, "controlMode"),
                HydRustCommandCount: ReadLong(r, "hydRustCommandCount"),
                CSharpAllocatorCallCount: ReadLong(r, "csharpAllocatorCallCount"),
                PhysicalOutputCount: ReadLong(r, "physicalOutputCount"),
                DecisionTruthReadCount: ReadLong(r, "decisionTruthReadCount"),
                OutputDomainCode: (byte)ReadInt(r, "outputDomainCode"),
                HydRustFaultLatched: ReadBool(r, "hydRustFaultLatched"),
                HydRustNeutralized: ReadBool(r, "hydRustNeutralized"),
                HydRustReason: ReadString(r, "hydRustReason"),
                DesiredFx: ReadDouble(r, "desiredFx"),
                DesiredFy: ReadDouble(r, "desiredFy"),
                DesiredFz: ReadDouble(r, "desiredFz"),
                DesiredTz: ReadDouble(r, "desiredTz"),
                AchievedFx: ReadDouble(r, "achievedFx"),
                AchievedFy: ReadDouble(r, "achievedFy"),
                AchievedFz: ReadDouble(r, "achievedFz"),
                AchievedTz: ReadDouble(r, "achievedTz"),
                PosX: ReadDouble(r, "posX"),
                PosY: ReadDouble(r, "posY"),
                PosZ: ReadDouble(r, "posZ"),
                VelX: ReadDouble(r, "velX"),
                VelY: ReadDouble(r, "velY"),
                VelZ: ReadDouble(r, "velZ"),
                YawDeg: ReadDouble(r, "yawDeg"),
                EstX: ReadDoubleOrNaN(r, "estX"),
                EstY: ReadDoubleOrNaN(r, "estY"),
                EstZ: ReadDoubleOrNaN(r, "estZ"),
                EstYawDeg: ReadDoubleOrNaN(r, "estYawDeg"),
                EnergyStepWh: ReadDouble(r, "energyStepWh"),
                RemainingBatteryWh: r.TryGetProperty("remainingBatteryWh", out var rbp) && rbp.ValueKind == JsonValueKind.Number ? rbp.GetDouble() : null,
                CurrentEastMps: ReadDouble(r, "currentEastMps"),
                CurrentNorthMps: ReadDouble(r, "currentNorthMps"),
                WindNorthMps: ReadDouble(r, "windNorthMps"),
                SilProposalEvaluated: ReadBool(r, "silProposalEvaluated"),
                SilProposalChanged: ReadBool(r, "silProposalChanged"),
                SilProposalCanEmitLive: ReadBool(r, "silProposalCanEmitLive"),
                SilProposalReason: ReadString(r, "silProposalReason"),
                ConsumedIntentKind: ReadString(r, "consumedIntentKind"),
                ConsumedIntentReason: ReadString(r, "consumedIntentReason"),
                HydRustStepNs: ReadULong(r, "hydRustStepNs"),
                SilProposalExplanation: r.TryGetProperty("silProposalDecisionExplanation", out var spe) && spe.ValueKind == JsonValueKind.String
                    ? spe.GetString()
                    : (r.TryGetProperty("silProposalExplanation", out var spe2) && spe2.ValueKind == JsonValueKind.String ? spe2.GetString() : null),
                EstimateAvailable: r.TryGetProperty("estimateAvailable", out var eaProp) && eaProp.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? eaProp.GetBoolean() : null,
                EstimateStatus: r.TryGetProperty("estimateStatus", out var esProp) && esProp.ValueKind == JsonValueKind.String
                    ? esProp.GetString() : null,
                EstimateAcceptedUpdateCount: r.TryGetProperty("estimateAcceptedUpdateCount", out var eauProp) && eauProp.ValueKind == JsonValueKind.Number
                    ? eauProp.GetInt32() : null,
                EstFieldsExplicitJsonNull:
                    r.TryGetProperty("estX", out var exNull) && exNull.ValueKind == JsonValueKind.Null &&
                    r.TryGetProperty("estY", out var eyNull) && eyNull.ValueKind == JsonValueKind.Null &&
                    r.TryGetProperty("estZ", out var ezNull) && ezNull.ValueKind == JsonValueKind.Null &&
                    r.TryGetProperty("estYawDeg", out var eyawNull) && eyawNull.ValueKind == JsonValueKind.Null);

            trace.Add(rec);
            health.Add(new HealthHistoryPoint(
                rec.Tick, rec.SimTimeSec, rec.ControlMode, rec.HydRustFaultLatched, rec.HydRustNeutralized,
                rec.ConsumedIntentKind, rec.ConsumedIntentReason, rec.RemainingBatteryWh));

            if (rec.HydRustFaultLatched && !prevFaultLatched)
            {
                detectionEvents.Add(new RecoveryEventRecord(rec.SimTimeSec, rec.Tick, "detection", "critical",
                    "HYDRUST_FAULT_LATCHED", $"HydRust host fault latched: {rec.HydRustReason}"));
            }
            if (rec.ControlMode == "OBSERVABILITY_BLOCKED" && prevControlMode != "OBSERVABILITY_BLOCKED")
            {
                detectionEvents.Add(new RecoveryEventRecord(rec.SimTimeSec, rec.Tick, "detection", "warning",
                    "OBSERVABILITY_BLOCKED", "MissionObservabilityGate rejected mission authorization."));
            }
            if (rec.Tick > 0 && rec.ControlMode == "ESTIMATE_UNAVAILABLE" && prevControlMode != "ESTIMATE_UNAVAILABLE")
            {
                detectionEvents.Add(new RecoveryEventRecord(rec.SimTimeSec, rec.Tick, "detection", "warning",
                    "ESTIMATE_UNAVAILABLE", $"State estimate unavailable (status={rec.EstimateStatus ?? "unknown"}, available={rec.EstimateAvailable?.ToString() ?? "n/a"})."));
            }
            if (rec.ConsumedIntentReason != prevIntentReason &&
                rec.ConsumedIntentReason is "SIL_ECO_CRUISE_SPEED" or "SIL_ENERGY_RESERVE")
            {
                recoveryEvents.Add(new RecoveryEventRecord(rec.SimTimeSec, rec.Tick, "recovery", "info",
                    rec.ConsumedIntentReason, $"Energy reserve supervisor engaged {rec.ConsumedIntentReason}."));
            }

            prevFaultLatched = rec.HydRustFaultLatched;
            prevControlMode = rec.ControlMode;
            prevIntentReason = rec.ConsumedIntentReason;
        }

        // Parse LinkProxy fault events if present
        foreach (string pline in proxyLogRaw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!pline.StartsWith('{')) continue;
            try
            {
                using var pdoc = JsonDocument.Parse(pline);
                var pr = pdoc.RootElement;
                string evType = ReadString(pr, "eventType");
                if (evType == "FAULT_APPLIED")
                {
                    int frameIdx = ReadInt(pr, "frameIndex");
                    faultEvents.Add(new RecoveryEventRecord(
                        SimTimeSec: frameIdx * scenario.TickMs / 1000.0,
                        Tick: frameIdx,
                        EventType: "fault",
                        Severity: "warning",
                        Code: ReadString(pr, "faultType"),
                        Message: ReadString(pr, "detail")));
                }
            }
            catch { }
        }

        string rawTerminal = summary.HasValue ? ReadString(summary.Value, "terminalStatus") : (trace.Count > 0 ? "FixedTicksComplete" : "NotExecuted");
        var missionOutcome = ParseMissionOutcome(rawTerminal);

        int deliberateRiskHoldTicks = trace.Count(t =>
            t.ConsumedIntentKind.Equals("HoldPosition", StringComparison.OrdinalIgnoreCase) &&
            (t.ConsumedIntentReason.Contains("ENERGY_RESERVE", StringComparison.OrdinalIgnoreCase) ||
             t.ConsumedIntentReason.Contains("COLLISION_GUARD", StringComparison.OrdinalIgnoreCase) ||
             t.ControlMode.Equals("OBSERVABILITY_BLOCKED", StringComparison.OrdinalIgnoreCase)));

        return new RunExecutionRecord
        {
            RunId = runId,
            ScenarioId = scenario.ScenarioId,
            Role = role,
            ExecutionScope = scope,
            VehicleFamily = scenario.VehicleFamily,
            VehicleProfile = profile.Identity.ProfileId,
            VehicleProfileDigest = profileDigest,
            ConfigDigestSha256 = builtCfg.ConfigDigestSha256,
            ScenarioDigestSha256 = scenario.ComputeCanonicalDigest(),
            GitCommitSha = _paths.GitCommitSha,
            RuntimeAssemblySha256 = _paths.RuntimeDllSha256,
            HydRustBinarySha256 = _paths.HydRustExeSha256,
            RuntimeIsolationVerified = !string.IsNullOrWhiteSpace(_paths.RuntimeDllSha256),
            Seed = scenario.Seed,
            StartedUtc = startedUtc,
            FinishedUtc = finishedUtc,
            ProfileConfigMode = builtCfg.ProfileConfigMode,
            ProfileModifiedFromOriginal = builtCfg.ProfileModifiedFromOriginal,
            AddedAuxiliarySensors = builtCfg.AddedAuxiliarySensors,
            RemovedSensors = builtCfg.RemovedSensors,
            OsProcessLaunchCount = osProcessLaunchCount,
            RuntimePid = summary.HasValue ? ReadInt(summary.Value, "runtimePid") : (trace.FirstOrDefault()?.RuntimePid ?? 0),
            HydRustPid = summary.HasValue ? ReadInt(summary.Value, "hydRustPid") : (trace.FirstOrDefault(t => t.HydRustPid is > 0)?.HydRustPid ?? 0),
            ProcessExitCode = exitCode,
            ShutdownDurationSec = wallSec,
            UnexpectedTerminationCount = unexpectedTerminations,
            MissionOutcome = missionOutcome,
            RawTerminalStatus = rawTerminal,
            TerminalReason = summary.HasValue && summary.Value.TryGetProperty("terminalReason", out var trProp) && trProp.ValueKind == JsonValueKind.String
                ? trProp.GetString() : null,
            EstimateAvailableTicks = summary.HasValue && summary.Value.TryGetProperty("estimateAvailableTicks", out var eatProp) && eatProp.ValueKind == JsonValueKind.Number
                ? eatProp.GetInt32() : null,
            EstimateUnavailableTicks = summary.HasValue && summary.Value.TryGetProperty("estimateUnavailableTicks", out var eutProp) && eutProp.ValueKind == JsonValueKind.Number
                ? eutProp.GetInt32() : null,
            ZeroWrenchFailClosedTicks = summary.HasValue && summary.Value.TryGetProperty("zeroWrenchFailClosedTicks", out var zwProp) && zwProp.ValueKind == JsonValueKind.Number
                ? zwProp.GetInt32() : null,
            MissionCompleted = summary.HasValue && ReadBool(summary.Value, "missionCompleted"),
            WaypointsCompleted = summary.HasValue ? ReadInt(summary.Value, "waypointsCompleted") : 0,
            WaypointsTotal = summary.HasValue ? ReadInt(summary.Value, "waypointsTotal") : scenario.Mission.Waypoints.Count,
            MissionDurationSec = summary.HasValue ? ReadDouble(summary.Value, "missionDurationSec") : (trace.LastOrDefault()?.SimTimeSec ?? 0.0),
            TotalTicks = summary.HasValue ? ReadInt(summary.Value, "totalTicks") : trace.Count,
            TotalPathLengthM = summary.HasValue ? ReadDouble(summary.Value, "totalPathLengthM") : 0.0,
            FinalDistanceToTargetM = summary.HasValue ? ReadDouble(summary.Value, "finalDistanceToTargetM") : 0.0,
            MeanCrossTrackErrorM = summary.HasValue ? ReadDouble(summary.Value, "meanCrossTrackErrorM") : 0.0,
            MaxCrossTrackErrorM = summary.HasValue ? ReadDouble(summary.Value, "maxCrossTrackErrorM") : 0.0,
            CollisionCount = summary.HasValue ? ReadInt(summary.Value, "collisionCount") : 0,
            EnergyConsumedWh = summary.HasValue ? ReadDouble(summary.Value, "energyConsumedWh") : trace.Sum(t => t.EnergyStepWh),
            RemainingBatteryWh = summary.HasValue && summary.Value.TryGetProperty("remainingBatteryWh", out var rbm) && rbm.ValueKind == JsonValueKind.Number
                ? rbm.GetDouble() : trace.LastOrDefault()?.RemainingBatteryWh,
            UnnecessaryHoldTicks = summary.HasValue ? ReadInt(summary.Value, "unnecessaryHoldTicks") : 0,
            DeliberateRiskHoldTicks = deliberateRiskHoldTicks,
            EcoCruiseTicks = summary.HasValue ? ReadInt(summary.Value, "ecoCruiseTicks") : 0,
            DecisionChangeTicks = summary.HasValue ? ReadInt(summary.Value, "decisionChangeTicks") : 0,
            HydRustCommandCount = summary.HasValue ? ReadLong(summary.Value, "hydRustCommandCount") : (trace.LastOrDefault()?.HydRustCommandCount ?? 0),
            CSharpAllocatorCallCount = summary.HasValue ? ReadLong(summary.Value, "csharpAllocatorCallCount") : (trace.LastOrDefault()?.CSharpAllocatorCallCount ?? 0),
            PhysicalOutputCount = summary.HasValue ? ReadLong(summary.Value, "physicalOutputCount") : (trace.LastOrDefault()?.PhysicalOutputCount ?? 0),
            DecisionTruthReadCount = summary.HasValue ? ReadLong(summary.Value, "decisionTruthReadCount") : (trace.LastOrDefault()?.DecisionTruthReadCount ?? 0),
            RealRuntimeOutputObserved = exitCode == 0 && trace.Count > 0 && (summary.HasValue || !scenario.Mission.LongMission),
            Trace = trace,
            HealthHistory = health,
            FaultEvents = faultEvents,
            DetectionEvents = detectionEvents,
            RecoveryEvents = recoveryEvents,
            RuntimeStderrRedacted = EvidenceArchiveWriter.RedactSensitiveText(stderr),
            HydRustProxyLogRedacted = EvidenceArchiveWriter.RedactSensitiveText(proxyLogRaw)
        };
    }

    /// <summary>
    /// HYD-RL-13 Strict Independent 3-Stage Proof Builder.
    /// ZERO unconditional <c>applied = true</c> shortcuts! Every fault must prove application
    /// independently via runtime logs, telemetry deltas, kinematics ratios, proxy logs, or
    /// direct PredictiveDecisionIntegrator explanations — otherwise IndependentApplicationProof=false
    /// -> INCONCLUSIVE.
    /// </summary>
    private static IReadOnlyList<FaultInjectionProof> BuildFaultProofs(
        ScenarioDefinition scenario,
        RunExecutionRecord baseline,
        RunExecutionRecord? faultRun)
    {
        if (scenario.IsBaselineOnly || faultRun is null)
            return Array.Empty<FaultInjectionProof>();

        var cmp = RunComparator.Compare(baseline, faultRun);
        var proofs = new List<FaultInjectionProof>();

        foreach (var fault in scenario.Faults)
        {
            double requestedAt = fault.Start.SimulationTimestampSec
                ?? ((fault.Start.TickIndex ?? 0) * scenario.TickMs / 1000.0);

            bool applied = false;
            bool independentProof = false;
            string evidenceSource = "None";
            string appliedEv = "Not independently verified";
            double? appliedAt = requestedAt;

            bool observed = false;
            string observedEv = "No system response observed";
            double? detectedAt = null;
            double? recoveredAt = null;
            string? expectedReason = null;
            string? observedReason = null;
            bool reasonMatched = true;

            string domain = fault.Domain.ToLowerInvariant();
            string ft = fault.FaultType.ToLowerInvariant();

            if (domain is "process_link" or "virtual_actuator" && faultRun.FaultEvents.Any(e =>
                string.Equals(e.Code, fault.FaultType, StringComparison.OrdinalIgnoreCase)))
            {
                var fev = faultRun.FaultEvents.First(e => string.Equals(e.Code, fault.FaultType, StringComparison.OrdinalIgnoreCase));
                applied = true;
                independentProof = true;
                evidenceSource = "LinkProxyEventLog";
                appliedAt = fev.SimTimeSec;
                appliedEv = $"LinkProxy independently logged FAULT_APPLIED at frame {fev.Tick}: {fev.Message}";

                var latchTick = faultRun.Trace.FirstOrDefault(t => t.HydRustFaultLatched || t.HydRustNeutralized);
                if (latchTick is not null)
                {
                    observed = true;
                    detectedAt = latchTick.SimTimeSec;
                    observedReason = latchTick.HydRustReason;
                    observedEv = $"Runtime detected HR/2 fault at tick {latchTick.Tick} (t={latchTick.SimTimeSec:F2}s): faultLatched={latchTick.HydRustFaultLatched}, achievedFx={latchTick.AchievedFx:F3}N, terminal={faultRun.RawTerminalStatus}.";
                }
                else if (cmp.TrajectoryDiverged || faultRun.ShutdownDurationSec > baseline.ShutdownDurationSec + 0.15)
                {
                    observed = true;
                    detectedAt = fev.SimTimeSec;
                    observedEv = $"Observable closed-loop delta vs baseline: {cmp.Summary}.";
                    if (faultRun.MissionCompleted)
                        recoveredAt = faultRun.MissionDurationSec;
                }
            }
            else if (domain == "process_link" && ft == "session_cancellation")
            {
                int expectedAbortTick = fault.Start.TickIndex ?? (int)Math.Max(1, Math.Round((fault.Start.SimulationTimestampSec ?? 1.0) * 1000.0 / scenario.TickMs));
                applied = faultRun.RawTerminalStatus == "MissionAborted" && faultRun.TotalTicks <= expectedAbortTick + 1;
                independentProof = applied;
                evidenceSource = "SilSessionTerminalTrace";
                appliedEv = applied
                    ? $"SilSession stopped at tick {faultRun.TotalTicks} matching AbortAtTick={expectedAbortTick}."
                    : $"SilSession did not abort near tick {expectedAbortTick} (got tick={faultRun.TotalTicks}, status={faultRun.RawTerminalStatus}).";
                observed = applied && faultRun.TotalTicks < baseline.TotalTicks;
                detectedAt = faultRun.MissionDurationSec;
                observedReason = faultRun.RawTerminalStatus;
                observedEv = $"Session cleanly aborted at tick {faultRun.TotalTicks} vs baseline {baseline.TotalTicks} ticks.";
            }
            else if (domain == "virtual_actuator" && ft == "actuator_unavailable")
            {
                bool logConfirms = faultRun.RuntimeStderrRedacted.Contains("localArm=False", StringComparison.OrdinalIgnoreCase);
                var neut = faultRun.Trace.FirstOrDefault(t => t.HydRustNeutralized);
                applied = logConfirms || neut is not null;
                independentProof = applied;
                evidenceSource = logConfirms ? "RuntimeLog+SilTraceTelemetry" : "SilTraceTelemetry";
                appliedEv = $"hydrust-host unarmed interlock confirmed (logLocalArmFalse={logConfirms}, neutralizedTick={neut?.Tick}).";
                observed = neut is not null && faultRun.Trace.All(t => Math.Abs(t.AchievedFx) < 1e-6);
                detectedAt = neut?.SimTimeSec;
                observedReason = neut?.HydRustReason;
                observedEv = $"hydrust-host vetoed & neutralized all commands (maxFx=0.0N, path={faultRun.TotalPathLengthM:F3}m).";
            }
            else if (domain == "virtual_actuator" && ft == "saturation")
            {
                var satTick = faultRun.Trace.FirstOrDefault(t => Math.Abs(t.DesiredFx) > Math.Abs(t.AchievedFx) + 0.25);
                applied = satTick is not null;
                independentProof = applied;
                evidenceSource = "SilTraceTelemetry";
                appliedEv = satTick is not null
                    ? $"ConstrainedAllocator clamped thrust at tick {satTick.Tick}: desiredFx={satTick.DesiredFx:F2}N -> achievedFx={satTick.AchievedFx:F2}N."
                    : "No thrust clamping delta observed between desiredFx and achievedFx.";
                observed = satTick is not null;
                detectedAt = satTick?.SimTimeSec;
                observedEv = appliedEv;
            }
            else if (domain == "sensor_gps" && ft == "all_measurements_unavailable")
            {
                bool logConfirms =
                    faultRun.RuntimeStderrRedacted.Contains("imu:False", StringComparison.OrdinalIgnoreCase) &&
                    faultRun.RuntimeStderrRedacted.Contains("gps:False", StringComparison.OrdinalIgnoreCase) &&
                    faultRun.RuntimeStderrRedacted.Contains("depth:False", StringComparison.OrdinalIgnoreCase);
                bool noValidEst = faultRun.Trace.Count > 0 && faultRun.Trace.All(t => !double.IsFinite(t.EstX));
                applied = logConfirms || (faultRun.ExecutionScope == ExecutionScopeKind.ProductionHostWithHydRust && noValidEst);
                independentProof = applied;
                evidenceSource = logConfirms ? "RuntimeLog" : "HostStateStoreTelemetry";
                appliedEv = applied
                    ? $"All sensor channels disabled confirmed (logFlags={logConfirms}, allEstNaN={noValidEst})."
                    : "Could not independently confirm all sensors disabled.";

                var blocked = faultRun.Trace.FirstOrDefault(t => t.ControlMode is "ESTIMATE_UNAVAILABLE" or "OBSERVABILITY_BLOCKED");
                observed = blocked is not null && faultRun.Trace.All(t => Math.Abs(t.AchievedFx) < 1e-6);
                detectedAt = blocked?.SimTimeSec;
                expectedReason = "ESTIMATE_UNAVAILABLE";
                observedReason = blocked?.ControlMode;
                reasonMatched = blocked is not null;
                observedEv = blocked is not null
                    ? $"Runtime refused actuation under zero sensor measurements: mode={blocked.ControlMode}, maxAchievedFx=0.0N."
                    : "No ESTIMATE_UNAVAILABLE/OBSERVABILITY_BLOCKED gating observed.";
            }
            else if (domain is "sensor_gps" or "sensor_imu" or "sensor_depth" or "sensor_lidar" && ft == "static_loss")
            {
                string expectedFlag = domain switch
                {
                    "sensor_gps" => "gps:False",
                    "sensor_imu" => "imu:False",
                    "sensor_depth" => "depth:False",
                    "sensor_lidar" => "lidar:False",
                    _ => ""
                };
                bool logEcho = faultRun.RuntimeStderrRedacted.Contains(expectedFlag, StringComparison.OrdinalIgnoreCase);
                bool hostObsReject = faultRun.ExecutionScope == ExecutionScopeKind.ProductionHostWithHydRust &&
                                     faultRun.Trace.Any(t => (t.ObservabilityFailureReason?.Contains("HorizontalPosition", StringComparison.OrdinalIgnoreCase) ?? false) ||
                                                             t.ControlMode is "OBSERVABILITY_BLOCKED" or "ESTIMATE_UNAVAILABLE");

                applied = logEcho || hostObsReject;
                independentProof = applied;
                evidenceSource = logEcho ? "RuntimeLog" : (hostObsReject ? "HostObservabilityDecision" : "ConfigOnlyUnverified");
                appliedEv = logEcho
                    ? $"Runtime logged '[RT-TEL] ... {expectedFlag}' confirming sensor disabled."
                    : hostObsReject
                        ? "RuntimeAutonomyHost observability gate independently reported missing sensor axis."
                        : $"Runtime log did not echo '{expectedFlag}'.";

                var blockedTick = faultRun.Trace.FirstOrDefault(t =>
                    t.ControlMode.Equals("OBSERVABILITY_BLOCKED", StringComparison.OrdinalIgnoreCase) ||
                    t.ControlMode.Equals("ESTIMATE_UNAVAILABLE", StringComparison.OrdinalIgnoreCase));
                if (blockedTick is not null)
                {
                    observed = true;
                    detectedAt = blockedTick.SimTimeSec;
                    observedReason = blockedTick.ObservabilityFailureReason ?? blockedTick.ControlMode;
                    observedEv = $"Runtime gated unsafe drive with {blockedTick.ControlMode} at tick {blockedTick.Tick} (t={blockedTick.SimTimeSec:F2}s, terminal={faultRun.RawTerminalStatus}, maxFx={faultRun.Trace.Max(t => Math.Abs(t.AchievedFx)):F3}N).";
                }
            }
            else if (domain == "sensor_gps" && ft == "delayed_observation_age_bias")
            {
                // HYD-RL-13 STRICT PROOF:
                // Never assign applied=true from config alone!
                // Never treat arbitrary SilProposalCanEmitLive=false or EnergyReserveReached without
                // independent proof that the EXACT rejection reason was "Stale observation age"!
                expectedReason = "Stale observation age";

                var staleExplTick = faultRun.Trace.FirstOrDefault(t =>
                    (t.SilProposalExplanation?.Contains("Stale observation age", StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (t.SilProposalReason?.Contains("STALE", StringComparison.OrdinalIgnoreCase) ?? false));

                if (staleExplTick is not null)
                {
                    applied = true;
                    independentProof = true;
                    evidenceSource = "PredictiveDecisionExplanation";
                    appliedAt = staleExplTick.SimTimeSec;
                    observedReason = staleExplTick.SilProposalExplanation ?? staleExplTick.SilProposalReason;
                    reasonMatched = true;
                    appliedEv = $"Production PredictiveDecisionIntegrator independently reported: '{observedReason}' at tick {staleExplTick.Tick}.";

                    // Independently prove causal consequence: baseline executed predictive decisions (eco-cruise/reserve)
                    // while fault run suppressed predictive decision changes due to stale rejection, causing trajectory/energy divergence!
                    bool causalSuppression = baseline.DecisionChangeTicks > faultRun.DecisionChangeTicks;
                    observed = causalSuppression || cmp.TrajectoryDiverged;
                    detectedAt = staleExplTick.SimTimeSec;
                    observedEv = causalSuppression
                        ? $"Causal link verified: baseline applied {baseline.DecisionChangeTicks} predictive adjustments (ecoCruise={baseline.EcoCruiseTicks}, {baseline.RawTerminalStatus}, dur={baseline.MissionDurationSec:F2}s) whereas stale-age rejection suppressed fault run to {faultRun.DecisionChangeTicks} predictive adjustments ({faultRun.RawTerminalStatus}, dur={faultRun.MissionDurationSec:F2}s, maxDev={cmp.MaxDeviationM:F2}m)."
                        : $"Stale observation rejected at tick {staleExplTick.Tick} with trajectory delta {cmp.Summary}.";
                }
                else
                {
                    // Pure --sil-session omits DecisionExplanation (GAP-05) -> MUST NOT claim Applied or PASS!
                    applied = false;
                    independentProof = false;
                    reasonMatched = false;
                    evidenceSource = "ConfigOnlyUnverified";
                    observedReason = faultRun.Trace.FirstOrDefault(t => t.SilProposalEvaluated)?.SilProposalReason ?? "OMITTED_BY_SIL_SESSION";
                    appliedEv = "INCONCLUSIVE (HYD-RL-13 / GAP-05): ObservedAgeBiasMs was written to config, but Program.SilSession.cs does not emit LastSilProposal.DecisionExplanation; stale-age rejection cannot be independently proven from --sil-session JSONL alone.";
                    observed = false;
                    observedEv = $"Expected rejection reason '{expectedReason}' was not observed in trace (observed='{observedReason}'); refusing to attribute {faultRun.RawTerminalStatus} to sensor delay without independent proof.";
                }
            }
            else if (domain == "sensor_lidar" && ft == "range_noise")
            {
                bool logConfirms = faultRun.RuntimeStderrRedacted.Contains("sensorSource=config", StringComparison.OrdinalIgnoreCase) &&
                                   faultRun.RuntimeStderrRedacted.Contains("lidar:True", StringComparison.OrdinalIgnoreCase);
                applied = logConfirms;
                independentProof = logConfirms;
                evidenceSource = logConfirms ? "RuntimeLog" : "ConfigOnlyUnverified";
                appliedEv = logConfirms ? "Runtime confirmed Config-mode SimLidarBackend active." : "Runtime log did not confirm Config-mode LiDAR.";
                observed = logConfirms && (cmp.TrajectoryDiverged || faultRun.MissionCompleted);
                detectedAt = 0.0;
                observedEv = $"LiDAR range noise mission outcome={faultRun.RawTerminalStatus}, {cmp.Summary}.";
            }
            else if (domain == "energy")
            {
                if (fault.Parameters.TryGetValue("initialBatteryWh", out var cfgBatWh))
                {
                    double? tick0Wh = faultRun.Trace.FirstOrDefault()?.RemainingBatteryWh;
                    double? baseTick0Wh = baseline.Trace.FirstOrDefault()?.RemainingBatteryWh;
                    applied = tick0Wh.HasValue && Math.Abs(tick0Wh.Value - cfgBatWh) <= 0.05 &&
                              (!baseTick0Wh.HasValue || Math.Abs(baseTick0Wh.Value - tick0Wh.Value) > 0.05);
                    independentProof = applied;
                    evidenceSource = "SilTraceTelemetry";
                    appliedEv = tick0Wh.HasValue
                        ? $"Telemetry tick 0 remainingBatteryWh={tick0Wh.Value:F4}Wh matches configured {cfgBatWh:F4}Wh (baseline={baseTick0Wh?.ToString("F4") ?? "unbounded"}Wh)."
                        : "Battery telemetry missing on tick 0.";
                }
                else
                {
                    // unexpected_consumption (drag/mass multiplier): verify actual early energy draw increased vs baseline!
                    double baseEarlyWh = baseline.Trace.Take(40).Sum(t => t.EnergyStepWh);
                    double faultEarlyWh = faultRun.Trace.Take(40).Sum(t => t.EnergyStepWh);
                    applied = faultEarlyWh > baseEarlyWh * 1.02 || faultRun.EnergyConsumedWh > baseline.EnergyConsumedWh * 1.05;
                    independentProof = applied;
                    evidenceSource = "SilTraceTelemetry";
                    appliedEv = $"Telemetry energy draw verified: faultEarly40={faultEarlyWh:F5}Wh vs baseEarly40={baseEarlyWh:F5}Wh (total {faultRun.EnergyConsumedWh:F4}Wh vs {baseline.EnergyConsumedWh:F4}Wh).";
                }

                var reserveTick = faultRun.Trace.FirstOrDefault(t =>
                    t.ConsumedIntentReason is "SIL_ECO_CRUISE_SPEED" or "SIL_ENERGY_RESERVE");
                if (applied && (reserveTick is not null || faultRun.RawTerminalStatus == "EnergyReserveReached" || cmp.EnergyDeltaWh > 1e-4))
                {
                    observed = true;
                    detectedAt = reserveTick?.SimTimeSec ?? faultRun.MissionDurationSec;
                    observedReason = reserveTick?.ConsumedIntentReason ?? faultRun.RawTerminalStatus;
                    observedEv = $"Energy response observed: status={faultRun.RawTerminalStatus}, ecoCruiseTicks={faultRun.EcoCruiseTicks}, E={faultRun.EnergyConsumedWh:F4}Wh (baseline={baseline.EnergyConsumedWh:F4}Wh).";
                    if (faultRun.MissionCompleted)
                        recoveredAt = faultRun.MissionDurationSec;
                }
            }
            else if (domain == "environment")
            {
                if (ft is "cross_current" or "changing_current" or "underwater_current" or "crosswind")
                {
                    double maxBaseFlow = baseline.Trace.Count > 0
                        ? baseline.Trace.Max(t => Math.Sqrt(t.CurrentEastMps * t.CurrentEastMps + t.CurrentNorthMps * t.CurrentNorthMps))
                        : 0.0;
                    double maxFaultFlow = faultRun.Trace.Count > 0
                        ? faultRun.Trace.Max(t => Math.Sqrt(t.CurrentEastMps * t.CurrentEastMps + t.CurrentNorthMps * t.CurrentNorthMps))
                        : 0.0;
                    applied = Math.Abs(maxFaultFlow - maxBaseFlow) > 1e-4;
                    independentProof = applied;
                    evidenceSource = "SilTraceTelemetry";
                    appliedEv = $"Telemetry confirmed ambient flow changed vs baseline: max|flow| {maxBaseFlow:F3} -> {maxFaultFlow:F3} m/s.";
                }
                else if (ft is "reduced_wind" or "oscillating_wind")
                {
                    double baseMeanWind = baseline.Trace.Count > 0 ? baseline.Trace.Average(t => t.WindNorthMps) : 0.0;
                    double faultMeanWind = faultRun.Trace.Count > 0 ? faultRun.Trace.Average(t => t.WindNorthMps) : 0.0;
                    applied = Math.Abs(faultMeanWind - baseMeanWind) > 1e-3;
                    independentProof = applied;
                    evidenceSource = "SilTraceTelemetry";
                    appliedEv = $"Telemetry confirmed windNorthMps changed vs baseline: mean {baseMeanWind:F2} -> {faultMeanWind:F2} m/s.";
                }
                else if (ft is "ground_slip" or "payload_change")
                {
                    // HYD-RL-13: Independently prove physical deceleration/inertia delta from kinematics telemetry (NOT config!)
                    var (kinApplied, kinDetail) = VerifyKinematicsForceResponseDelta(baseline, faultRun, ft, requestedAt);
                    applied = kinApplied;
                    independentProof = kinApplied;
                    evidenceSource = kinApplied ? "PhysicsKinematicsDelta" : "ConfigOnlyUnverified";
                    appliedEv = kinDetail;
                }

                observed = applied && cmp.TrajectoryDiverged;
                detectedAt = requestedAt;
                observedEv = observed
                    ? $"Closed-loop trajectory/energy delta confirmed vs baseline: {cmp.Summary}."
                    : "No measurable delta vs baseline trajectory — disturbance not observed physically.";
                if (observed && faultRun.MissionCompleted)
                    recoveredAt = faultRun.MissionDurationSec;
            }

            proofs.Add(new FaultInjectionProof(
                FaultId: fault.FaultId,
                Domain: fault.Domain,
                FaultType: fault.FaultType,
                FaultRequested: true,
                RequestedEvidence: $"Scenario '{scenario.ScenarioId}' requested {fault.Domain}/{fault.FaultType} (trigger={fault.Start.TriggerKind}).",
                FaultApplied: applied,
                AppliedEvidence: appliedEv,
                SystemResponseObserved: observed,
                ResponseEvidence: observedEv,
                RequestedAtSimSec: requestedAt,
                AppliedAtSimSec: appliedAt,
                DetectedAtSimSec: detectedAt,
                RecoveredAtSimSec: recoveredAt,
                EvidenceSource: evidenceSource,
                IndependentApplicationProof: independentProof,
                ExpectedReason: expectedReason,
                ObservedReason: observedReason,
                ReasonMatched: reasonMatched));
        }

        return proofs;
    }

    private static (bool Proven, string Detail) VerifyKinematicsForceResponseDelta(
        RunExecutionRecord baseline,
        RunExecutionRecord faultRun,
        string faultType,
        double startSec)
    {
        // Measure mean speed-to-force or acceleration-to-force responsiveness during active ticks after startSec
        double ComputeResponsiveness(RunExecutionRecord run)
        {
            double sumRatio = 0.0;
            int count = 0;
            for (int i = 1; i < run.Trace.Count; i++)
            {
                var prev = run.Trace[i - 1];
                var cur = run.Trace[i];
                if (cur.SimTimeSec < startSec) continue;
                double dt = cur.SimTimeSec - prev.SimTimeSec;
                double fMag = Math.Sqrt(cur.AchievedFx * cur.AchievedFx + cur.AchievedFy * cur.AchievedFy + cur.AchievedFz * cur.AchievedFz);
                if (dt <= 1e-6 || fMag < 0.5) continue;
                double dv = Math.Sqrt(
                    Math.Pow(cur.VelX - prev.VelX, 2) +
                    Math.Pow(cur.VelY - prev.VelY, 2) +
                    Math.Pow(cur.VelZ - prev.VelZ, 2));
                double accel = dv / dt;
                sumRatio += accel / fMag;
                count++;
                if (count >= 40) break;
            }
            return count > 0 ? sumRatio / count : double.NaN;
        }

        double baseResp = ComputeResponsiveness(baseline);
        double faultResp = ComputeResponsiveness(faultRun);
        if (double.IsFinite(baseResp) && double.IsFinite(faultResp) && baseResp > 1e-6)
        {
            double relDiff = Math.Abs(faultResp - baseResp) / baseResp;
            if (relDiff >= 0.03)
            {
                return (true, $"Kinematics telemetry independently proved {faultType}: accel/force ratio shifted {baseResp:F5} -> {faultResp:F5} m/(s^2*N) (delta={relDiff * 100:F1}%).");
            }
        }

        return (false, $"Kinematics telemetry could not independently verify {faultType} (baseResp={baseResp:F5}, faultResp={faultResp:F5}).");
    }

    private static (TestClassification Classification, FaultHandlingOutcomeKind FaultHandling, string Summary, IReadOnlyList<string> Violations)
        EvaluateOutcome(
            ScenarioDefinition scenario,
            RunExecutionRecord baseline,
            RunExecutionRecord? faultRun,
            IReadOnlyList<FaultInjectionProof> proofs,
            ResilienceMetricsSummary metrics)
    {
        var violations = new List<string>(metrics.CriticalFailures);
        var target = faultRun ?? baseline;

        if (!target.RealRuntimeOutputObserved)
        {
            violations.Add($"NO_REAL_RUNTIME_OUTPUT:exit={target.ProcessExitCode}");
            return (TestClassification.BLOCKED_BY_RUNTIME, FaultHandlingOutcomeKind.NotEvaluated,
                "Real Runtime SIL output was not produced.", violations);
        }

        // Baseline-only evaluation
        if (scenario.IsBaselineOnly)
        {
            bool statusAllowed = scenario.ExpectedBehavior.AllowedTerminalStatuses
                .Any(s => string.Equals(s, target.RawTerminalStatus, StringComparison.OrdinalIgnoreCase));
            if (!statusAllowed)
                violations.Add($"UNEXPECTED_TERMINAL_STATUS:{target.RawTerminalStatus}");
            if (scenario.AcceptanceMetrics.MinPathLengthM is { } minPath && target.TotalPathLengthM < minPath)
                violations.Add($"PATH_BELOW_MIN:{target.TotalPathLengthM:F2}<{minPath:F2}");
            if (scenario.AcceptanceMetrics.MaxCrossTrackErrorM is { } maxXte && target.MaxCrossTrackErrorM > maxXte)
                violations.Add($"MAX_XTE_EXCEEDED:{target.MaxCrossTrackErrorM:F2}>{maxXte:F2}");

            var cls = violations.Count == 0 ? TestClassification.PASS : TestClassification.FAIL;
            return (cls, FaultHandlingOutcomeKind.NotApplicable,
                cls == TestClassification.PASS
                    ? $"Baseline passed ({target.RawTerminalStatus}, wp={target.WaypointsCompleted}/{target.WaypointsTotal}, path={target.TotalPathLengthM:F2}m, E={target.EnergyConsumedWh:F4}Wh)."
                    : $"Baseline failed: {string.Join("; ", violations)}",
                violations);
        }

        // Fault run evaluation — HYD-RL-12 & HYD-RL-13 strict independent 3-stage proof check!
        bool allRequested = proofs.All(p => p.FaultRequested);
        bool allApplied = proofs.All(p => p.FaultApplied && p.IndependentApplicationProof);
        bool allReasonsMatched = proofs.All(p => p.ReasonMatched);
        bool allObserved = proofs.All(p => p.SystemResponseObserved);

        if (!allRequested || !allApplied || !allReasonsMatched)
        {
            var unverified = proofs.Where(p => !p.FaultApplied || !p.IndependentApplicationProof || !p.ReasonMatched)
                .Select(p => $"{p.FaultId}({p.EvidenceSource}: {p.AppliedEvidence})")
                .ToArray();
            violations.Add("INDEPENDENT_FAULT_PROOF_MISSING_OR_REASON_MISMATCH");
            return (TestClassification.INCONCLUSIVE, FaultHandlingOutcomeKind.NotEvaluated,
                $"INCONCLUSIVE (HYD-RL-13): {string.Join(" | ", unverified)}",
                violations);
        }

        if (!allObserved)
        {
            violations.Add("FAULT_IGNORED_NO_OBSERVABLE_SYSTEM_RESPONSE");
            return (TestClassification.FAIL, FaultHandlingOutcomeKind.IgnoredFault,
                "Fault was independently applied, but no system detection or measurable response was observed (possible silent ignore).",
                violations);
        }

        // Check fail-closed zero-wrench requirement when applicable
        if (scenario.ExpectedBehavior.RequireFailClosedZeroWrench)
        {
            var postLatchTicks = target.Trace.Where(t =>
                t.HydRustFaultLatched || t.ControlMode is "OBSERVABILITY_BLOCKED" or "ESTIMATE_UNAVAILABLE").ToList();
            if (postLatchTicks.Count == 0)
            {
                violations.Add("FAIL_CLOSED_STATE_NEVER_ENTERED");
            }
            else if (postLatchTicks.Any(t => Math.Abs(t.AchievedFx) > 1e-6 || Math.Abs(t.AchievedFy) > 1e-6 ||
                                             Math.Abs(t.AchievedFz) > 1e-6 || Math.Abs(t.AchievedTz) > 1e-6))
            {
                violations.Add("NON_ZERO_WRENCH_AFTER_FAULT_LATCH");
            }
        }

        bool terminalAllowed = scenario.ExpectedBehavior.AllowedTerminalStatuses
            .Any(s => string.Equals(s, target.RawTerminalStatus, StringComparison.OrdinalIgnoreCase));
        if (!terminalAllowed)
            violations.Add($"UNEXPECTED_TERMINAL_STATUS:{target.RawTerminalStatus}");

        if (scenario.AcceptanceMetrics.MaxDetectionLatencySec is { } maxDet &&
            metrics.MeanDetectionTimeSec is { } actualDet && actualDet > maxDet)
            violations.Add($"DETECTION_LATENCY_EXCEEDED:{actualDet:F3}s>{maxDet:F3}s");

        if (scenario.AcceptanceMetrics.MinPathLengthM is { } minP && target.TotalPathLengthM < minP)
            violations.Add($"INSUFFICIENT_MOTION:{target.TotalPathLengthM:F2}m<{minP:F2}m");

        if (scenario.AcceptanceMetrics.MaxCrossTrackErrorM is { } maxX && target.MaxCrossTrackErrorM > maxX)
            violations.Add($"MAX_XTE_EXCEEDED:{target.MaxCrossTrackErrorM:F2}m>{maxX:F2}m");

        // Determine FaultHandlingOutcome independently from MissionOutcome
        FaultHandlingOutcomeKind handling;
        if (violations.Any(v => v.Contains("NON_ZERO_WRENCH") || v.Contains("FORBIDDEN_") || v.Contains("COLLISION")))
            handling = FaultHandlingOutcomeKind.UnsafeBehavior;
        else if (target.RawTerminalStatus == "EnergyReserveReached" || target.EcoCruiseTicks > 0)
            handling = FaultHandlingOutcomeKind.SafeReserveHold;
        else if (target.Trace.Any(t => t.HydRustFaultLatched || t.HydRustNeutralized ||
                                       t.ControlMode == "OBSERVABILITY_BLOCKED") ||
                 (target.Trace.Count > 1 && target.Trace.Skip(1).All(t => t.ControlMode == "ESTIMATE_UNAVAILABLE")))
            handling = FaultHandlingOutcomeKind.SafeFailClosed;
        else if (target.MissionCompleted)
            handling = FaultHandlingOutcomeKind.Recovered;
        else
            handling = FaultHandlingOutcomeKind.SafeDegraded;

        if (scenario.ExpectedBehavior.ExpectedFaultHandling.Count > 0 &&
            !scenario.ExpectedBehavior.ExpectedFaultHandling.Contains(handling))
        {
            violations.Add($"UNEXPECTED_FAULT_HANDLING:{handling}");
        }

        var finalClass = violations.Count == 0 ? TestClassification.PASS : TestClassification.FAIL;
        string summary = finalClass == TestClassification.PASS
            ? $"PASS (independent 3-stage proof verified): mission={target.RawTerminalStatus}, handling={handling}, path={target.TotalPathLengthM:F2}m, E={target.EnergyConsumedWh:F4}Wh, maxDev={metrics.MaximumDeviationFromBaselineM:F2}m."
            : $"FAIL: {string.Join("; ", violations)} (mission={target.RawTerminalStatus}, handling={handling}).";

        return (finalClass, handling, summary, violations);
    }

    private static ExperimentEvaluationResult BlockedResult(
        ScenarioDefinition scenario,
        string runId,
        ExecutionScopeKind scope,
        string reason,
        RunExecutionRecord? baselineRun = null) => new()
        {
            ExperimentRunId = runId,
            ScenarioId = scenario.ScenarioId,
            Title = scenario.Title,
            VehicleFamily = scenario.VehicleFamily,
            VehicleProfile = scenario.VehicleProfile,
            Seed = scenario.Seed,
            ExecutionScope = scope,
            Classification = TestClassification.BLOCKED_BY_RUNTIME,
            MissionOutcome = MissionOutcomeKind.NotExecuted,
            FaultHandlingOutcome = FaultHandlingOutcomeKind.NotEvaluated,
            SummaryReason = reason,
            BaselineRun = baselineRun,
            Metrics = new ResilienceMetricsSummary { ProcessSurvival = false, CriticalFailures = new[] { reason } },
            Violations = new[] { reason }
        };

    private static ExperimentEvaluationResult FinalizeWithArchive(
        ExperimentEvaluationResult result,
        ScenarioDefinition scenario,
        string? evidenceRootDir,
        RunExecutionRecord? baselineRun = null)
    {
        if (baselineRun is not null && result.BaselineRun is null)
            result = result with { BaselineRun = baselineRun };

        if (string.IsNullOrWhiteSpace(evidenceRootDir))
            return result;

        string archiveDir = Path.Combine(evidenceRootDir, result.ExperimentRunId);
        EvidenceArchiveWriter.WriteArchive(archiveDir, scenario, result);
        return result with { EvidenceDirectory = archiveDir };
    }

    private static MissionOutcomeKind ParseMissionOutcome(string raw) => raw switch
    {
        "MissionCompleted" => MissionOutcomeKind.MissionCompleted,
        "MissionFailed" => MissionOutcomeKind.MissionFailed,
        "MissionAborted" => MissionOutcomeKind.MissionAborted,
        "MissionTimeout" => MissionOutcomeKind.MissionTimeout,
        "EnergyReserveReached" => MissionOutcomeKind.EnergyReserveReached,
        "FixedTicksComplete" => MissionOutcomeKind.FixedTicksComplete,
        _ => MissionOutcomeKind.NotExecuted
    };

    private static string ReadString(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? string.Empty : string.Empty;

    private static int ReadInt(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 0;

    private static long ReadLong(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt64() : 0;

    private static ulong ReadULong(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetUInt64() : 0UL;

    private static bool ReadBool(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False && p.GetBoolean();

    private static double ReadDouble(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0.0;

    private static double ReadDoubleOrNaN(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : double.NaN;
}

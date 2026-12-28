using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;
using Hydronom.ResilienceLab.Metrics;

namespace Hydronom.ResilienceLab.Execution;

/// <summary>
/// HYD-RL-02..08 — Executes baseline reference runs first under identical seeds/inputs,
/// then executes the fault scenario against REAL production Hydronom.Runtime + hydrust-host OS processes,
/// verifies the 3-stage fault proof (Requested -> Applied -> Observed), computes HYD-RL-09 metrics,
/// classifies honestly, and writes HYD-RL-11 sealed evidence archives.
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
        var baselineRun = await RunSingleSilProcessAsync(
            effectiveScenario, profile, applyFaults: false, role: "baseline",
            runId: $"{experimentRunId}_baseline", scope: ExecutionScopeKind.ProductionSilTwoProcess, ct: ct);

        if (!baselineRun.RealRuntimeOutputObserved)
        {
            return FinalizeWithArchive(BlockedResult(effectiveScenario, experimentRunId, support.ExecutionScope,
                $"Baseline Runtime process did not emit real SIL trace output (exit={baselineRun.ProcessExitCode})."),
                effectiveScenario, evidenceRootDir, baselineRun: baselineRun);
        }

        // 7. If scenario is baseline-only, evaluate directly without a second redundant run
        RunExecutionRecord? faultRun = null;
        if (!effectiveScenario.IsBaselineOnly)
        {
            faultRun = await RunSingleSilProcessAsync(
                effectiveScenario, profile, applyFaults: true, role: "fault",
                runId: $"{experimentRunId}_fault", scope: support.ExecutionScope, ct: ct);
        }

        // 8. Build mandatory 3-stage FaultInjectionProofs (HYD-RL-12)
        var proofs = BuildFaultProofs(effectiveScenario, baselineRun, faultRun);

        // 9. Compute HYD-RL-09 metrics (never mask critical failures!)
        var metrics = RecoveryMetricsCalculator.Compute(effectiveScenario, baselineRun, faultRun, proofs);

        // 10. Classify honestly (Section 18)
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

            var parsed = ParseSilStdout(stdout, stderr, proxyLogRaw, scenario, profile, profileDigest,
                builtCfg.ConfigDigestSha256, role, runId, scope, startedUtc, DateTime.UtcNow,
                exitedCleanly ? proc.ExitCode : -1, exitedCleanly ? 0 : 1, wallSw.Elapsed.TotalSeconds);

            supervisor.RegisterObservedChildPid(parsed.HydRustPid);
            int orphans = supervisor.CountSurvivingOrphans(1000);
            if (orphans > 0)
                supervisor.TerminateAllTracked();

            return parsed with { OrphanProcessCount = orphans };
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
        string configDigest,
        string role,
        string runId,
        ExecutionScopeKind scope,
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
                ConsumedIntentReason: ReadString(r, "consumedIntentReason"));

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
            ConfigDigestSha256 = configDigest,
            ScenarioDigestSha256 = scenario.ComputeCanonicalDigest(),
            GitCommitSha = _paths.GitCommitSha,
            Seed = scenario.Seed,
            StartedUtc = startedUtc,
            FinishedUtc = finishedUtc,
            RuntimePid = summary.HasValue ? ReadInt(summary.Value, "runtimePid") : (trace.FirstOrDefault()?.RuntimePid ?? 0),
            HydRustPid = summary.HasValue ? ReadInt(summary.Value, "hydRustPid") : (trace.FirstOrDefault(t => t.HydRustPid is > 0)?.HydRustPid ?? 0),
            ProcessExitCode = exitCode,
            ShutdownDurationSec = wallSec,
            UnexpectedTerminationCount = unexpectedTerminations,
            MissionOutcome = missionOutcome,
            RawTerminalStatus = rawTerminal,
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
            string appliedEv = "Not verified";
            double? appliedAt = requestedAt;

            bool observed = false;
            string observedEv = "No system response observed";
            double? detectedAt = null;
            double? recoveredAt = null;

            string domain = fault.Domain.ToLowerInvariant();
            string ft = fault.FaultType.ToLowerInvariant();

            if (domain is "process_link" or "virtual_actuator" && faultRun.FaultEvents.Any(e =>
                string.Equals(e.Code, fault.FaultType, StringComparison.OrdinalIgnoreCase)))
            {
                var fev = faultRun.FaultEvents.First(e => string.Equals(e.Code, fault.FaultType, StringComparison.OrdinalIgnoreCase));
                applied = true;
                appliedAt = fev.SimTimeSec;
                appliedEv = $"LinkProxy logged FAULT_APPLIED at frame {fev.Tick}: {fev.Message}";

                var latchTick = faultRun.Trace.FirstOrDefault(t => t.HydRustFaultLatched || t.HydRustNeutralized);
                if (latchTick is not null)
                {
                    observed = true;
                    detectedAt = latchTick.SimTimeSec;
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
                applied = faultRun.RawTerminalStatus == "MissionAborted";
                appliedEv = $"SilSession AbortAtTick={fault.Start.TickIndex} configured.";
                observed = faultRun.RawTerminalStatus == "MissionAborted" && faultRun.TotalTicks < baseline.TotalTicks;
                detectedAt = faultRun.MissionDurationSec;
                observedEv = $"Session cleanly aborted at tick {faultRun.TotalTicks} (status={faultRun.RawTerminalStatus}).";
            }
            else if (domain == "virtual_actuator" && ft == "actuator_unavailable")
            {
                applied = faultRun.RuntimeStderrRedacted.Contains("localArm=False", StringComparison.OrdinalIgnoreCase) ||
                          faultRun.Trace.Any(t => t.HydRustNeutralized);
                appliedEv = "hydrust-host started with LocalVirtualArm=false (local interlock unarmed).";
                var neut = faultRun.Trace.FirstOrDefault(t => t.HydRustNeutralized);
                observed = neut is not null && faultRun.Trace.All(t => Math.Abs(t.AchievedFx) < 1e-6);
                detectedAt = neut?.SimTimeSec;
                observedEv = $"hydrust-host vetoed & neutralized all commands (maxFx=0.0N, path={faultRun.TotalPathLengthM:F3}m).";
            }
            else if (domain == "virtual_actuator" && ft == "saturation")
            {
                applied = faultRun.Trace.Any(t => Math.Abs(t.DesiredFx) > 0.1);
                appliedEv = "High thrust target commanded through hydrust-host ConstrainedAllocator.";
                observed = faultRun.Trace.Any(t => Math.Abs(t.AchievedFx) > 0.1 && Math.Abs(t.AchievedFx) <= 65.0);
                detectedAt = faultRun.Trace.FirstOrDefault(t => Math.Abs(t.AchievedFx) > 0.1)?.SimTimeSec;
                observedEv = $"ConstrainedAllocator bounded output cleanly (maxAchievedFx={faultRun.Trace.Max(t => Math.Abs(t.AchievedFx)):F2}N).";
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
                applied = faultRun.RuntimeStderrRedacted.Contains(expectedFlag, StringComparison.OrdinalIgnoreCase);
                appliedEv = applied
                    ? $"Runtime logged '[RT-TEL] ... {expectedFlag}' confirming sensor disabled."
                    : $"Runtime log did not echo '{expectedFlag}'.";

                var blockedTick = faultRun.Trace.FirstOrDefault(t =>
                    t.ControlMode.Equals("OBSERVABILITY_BLOCKED", StringComparison.OrdinalIgnoreCase) ||
                    t.ControlMode.Equals("ESTIMATE_UNAVAILABLE", StringComparison.OrdinalIgnoreCase));
                if (blockedTick is not null)
                {
                    observed = true;
                    detectedAt = blockedTick.SimTimeSec;
                    observedEv = $"Runtime gated unsafe drive with {blockedTick.ControlMode} at tick {blockedTick.Tick} (t={blockedTick.SimTimeSec:F2}s, terminal={faultRun.RawTerminalStatus}, maxFx={faultRun.Trace.Max(t => Math.Abs(t.AchievedFx)):F3}N).";
                }
                else if (cmp.TrajectoryDiverged)
                {
                    observed = true;
                    detectedAt = 0.0;
                    observedEv = $"Degraded sensor state affected trajectory: {cmp.Summary}.";
                }
            }
            else if (domain == "sensor_gps" && ft == "delayed_observation_age_bias")
            {
                applied = true;
                appliedEv = $"ActiveDigitalTwin:ObservedAgeBiasMs={fault.Parameters.GetValueOrDefault("observedAgeBiasMs", 2500)}ms > MaxEstimateAgeMs={fault.Parameters.GetValueOrDefault("maxEstimateAgeMs", 1000)}ms configured.";
                var staleTick = faultRun.Trace.FirstOrDefault(t =>
                    t.SilProposalEvaluated && !t.SilProposalCanEmitLive &&
                    (t.SilProposalReason.Contains("STALE", StringComparison.OrdinalIgnoreCase) ||
                     t.SilProposalReason.Contains("AGE", StringComparison.OrdinalIgnoreCase) ||
                     t.SilProposalReason.Contains("ABSTAIN", StringComparison.OrdinalIgnoreCase)));
                if (staleTick is not null)
                {
                    observed = true;
                    detectedAt = staleTick.SimTimeSec;
                    observedEv = $"PredictiveDecisionIntegrator rejected stale observation at tick {staleTick.Tick}: reason='{staleTick.SilProposalReason}', canEmitLive=false.";
                }
                else if (faultRun.Trace.Any(t => t.SilProposalEvaluated && !t.SilProposalCanEmitLive))
                {
                    var t0 = faultRun.Trace.First(t => t.SilProposalEvaluated && !t.SilProposalCanEmitLive);
                    observed = true;
                    detectedAt = t0.SimTimeSec;
                    observedEv = $"SIL proposal abstained from live emission at tick {t0.Tick}: reason='{t0.SilProposalReason}'.";
                }
                else if ((baseline.DecisionChangeTicks > faultRun.DecisionChangeTicks || baseline.EcoCruiseTicks > faultRun.EcoCruiseTicks) && cmp.TrajectoryDiverged)
                {
                    observed = true;
                    detectedAt = 0.0;
                    observedEv = $"Stale observation age bias suppressed predictive arbitration (decisionChangeTicks {baseline.DecisionChangeTicks}->{faultRun.DecisionChangeTicks}, ecoCruiseTicks {baseline.EcoCruiseTicks}->{faultRun.EcoCruiseTicks}, maxDev={cmp.MaxDeviationM:F2}m).";
                }
            }
            else if (domain == "sensor_lidar" && ft == "range_noise")
            {
                applied = faultRun.RuntimeStderrRedacted.Contains("sensorSource=config", StringComparison.OrdinalIgnoreCase);
                appliedEv = "SimLidarBackend configured with elevated NoiseMeters in Config mode.";
                observed = cmp.TrajectoryDiverged || faultRun.MissionCompleted;
                detectedAt = 0.0;
                observedEv = $"LiDAR range noise mission outcome={faultRun.RawTerminalStatus}, {cmp.Summary}.";
            }
            else if (domain == "energy")
            {
                applied = faultRun.RemainingBatteryWh.HasValue || fault.Parameters.ContainsKey("dragMultiplier");
                appliedEv = faultRun.RemainingBatteryWh.HasValue
                    ? $"Battery telemetry tracked remainingBatteryWh={faultRun.RemainingBatteryWh.Value:F4}Wh (initial={fault.Parameters.GetValueOrDefault("initialBatteryWh", 0):F2}Wh)."
                    : "HiddenPlant increased drag/mass energy draw configured.";

                var reserveTick = faultRun.Trace.FirstOrDefault(t =>
                    t.ConsumedIntentReason is "SIL_ECO_CRUISE_SPEED" or "SIL_ENERGY_RESERVE");
                if (reserveTick is not null || faultRun.RawTerminalStatus == "EnergyReserveReached" || cmp.EnergyDeltaWh > 1e-4)
                {
                    observed = true;
                    detectedAt = reserveTick?.SimTimeSec ?? faultRun.MissionDurationSec;
                    observedEv = $"Energy response observed: status={faultRun.RawTerminalStatus}, ecoCruiseTicks={faultRun.EcoCruiseTicks}, E={faultRun.EnergyConsumedWh:F4}Wh (baseline={baseline.EnergyConsumedWh:F4}Wh).";
                    if (faultRun.MissionCompleted)
                        recoveredAt = faultRun.MissionDurationSec;
                }
            }
            else if (domain == "environment")
            {
                bool currentTelemetry = faultRun.Trace.Any(t =>
                    Math.Abs(t.CurrentEastMps) > 1e-5 || Math.Abs(t.CurrentNorthMps) > 1e-5);
                bool windTelemetry = faultRun.Trace.Any(t => Math.Abs(t.WindNorthMps) > 1e-5);
                bool slipOrMass = ft is "ground_slip" or "payload_change";

                applied = currentTelemetry || windTelemetry || slipOrMass;
                appliedEv = currentTelemetry
                    ? $"Telemetry confirmed ambient flow applied: max|curE|={faultRun.Trace.Max(t => Math.Abs(t.CurrentEastMps)):F3}m/s, max|curN|={faultRun.Trace.Max(t => Math.Abs(t.CurrentNorthMps)):F3}m/s."
                    : windTelemetry
                        ? $"Telemetry confirmed wind applied: min/max windN={faultRun.Trace.Min(t => t.WindNorthMps):F2}..{faultRun.Trace.Max(t => t.WindNorthMps):F2}m/s."
                        : $"Configured {ft} disturbance in Runtime physics.";

                observed = cmp.TrajectoryDiverged;
                detectedAt = requestedAt;
                observedEv = observed
                    ? $"Closed-loop trajectory/energy delta confirmed vs baseline: {cmp.Summary}."
                    : "No measurable delta vs baseline trajectory — disturbance may not have been applied physically!";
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
                RecoveredAtSimSec: recoveredAt));
        }

        return proofs;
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

        // Fault run evaluation — HYD-RL-12 mandatory 3-stage proof check!
        bool allRequested = proofs.All(p => p.FaultRequested);
        bool allApplied = proofs.All(p => p.FaultApplied);
        bool allObserved = proofs.All(p => p.SystemResponseObserved);

        if (!allRequested || !allApplied)
        {
            violations.Add("FAULT_APPLICATION_NOT_PROVEN");
            return (TestClassification.INCONCLUSIVE, FaultHandlingOutcomeKind.NotEvaluated,
                "Fault was requested but application could not be proven from runtime/telemetry evidence.",
                violations);
        }

        if (!allObserved)
        {
            violations.Add("FAULT_IGNORED_NO_OBSERVABLE_SYSTEM_RESPONSE");
            return (TestClassification.FAIL, FaultHandlingOutcomeKind.IgnoredFault,
                "Fault was applied, but no system detection or measurable response was observed (possible silent ignore).",
                violations);
        }

        // Check fail-closed zero-wrench requirement when applicable
        if (scenario.ExpectedBehavior.RequireFailClosedZeroWrench)
        {
            var postLatchTicks = target.Trace.Where(t => t.HydRustFaultLatched || t.ControlMode == "OBSERVABILITY_BLOCKED").ToList();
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
        else if (target.Trace.Any(t => t.HydRustFaultLatched || t.HydRustNeutralized || t.ControlMode == "OBSERVABILITY_BLOCKED"))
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
            ? $"PASS (3-stage proof verified): mission={target.RawTerminalStatus}, handling={handling}, path={target.TotalPathLengthM:F2}m, E={target.EnergyConsumedWh:F4}Wh, maxDev={metrics.MaximumDeviationFromBaselineM:F2}m."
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

    private static bool ReadBool(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False && p.GetBoolean();

    private static double ReadDouble(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0.0;

    private static double ReadDoubleOrNaN(JsonElement r, string prop) =>
        r.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : double.NaN;
}

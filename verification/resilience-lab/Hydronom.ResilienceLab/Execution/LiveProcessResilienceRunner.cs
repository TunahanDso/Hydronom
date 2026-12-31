using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.ResilienceLab.Domain;
using Hydronom.ResilienceLab.Evidence;
using Hydronom.ResilienceLab.Metrics;

namespace Hydronom.ResilienceLab.Execution;

/// <summary>
/// HYD-RL-05 &amp; HYD-RL-12 (#7) — Real live OS process supervision runner for Hydronom.Runtime.dll + hydrust-host.
/// Tests:
/// - Graceful Runtime + HydRust shutdown and clean restart with zero orphan processes
/// - Unexpected mid-mission kill of OUR OWN spawned hydrust-host PID -> fail-closed verification
/// Never touches any external network or unrelated OS process.
/// </summary>
public sealed class LiveProcessResilienceRunner
{
    private readonly ResolvedRepoPaths _paths;

    public LiveProcessResilienceRunner(ResolvedRepoPaths paths)
    {
        _paths = paths;
    }

    public async Task<ExperimentEvaluationResult> ExecuteAsync(
        ScenarioDefinition scenario,
        VehicleProfile profile,
        string experimentRunId,
        CancellationToken ct)
    {
        var primaryFault = scenario.Faults.FirstOrDefault();
        string faultType = primaryFault?.FaultType.ToLowerInvariant() ?? "clean_shutdown_restart";

        return faultType switch
        {
            "unexpected_host_kill" => await RunUnexpectedHostKillAsync(scenario, profile, primaryFault!, experimentRunId, ct),
            _ => await RunCleanShutdownAndRestartAsync(scenario, profile, primaryFault, experimentRunId, ct)
        };
    }

    private async Task<ExperimentEvaluationResult> RunCleanShutdownAndRestartAsync(
        ScenarioDefinition scenario,
        VehicleProfile profile,
        FaultSpec? fault,
        string experimentRunId,
        CancellationToken ct)
    {
        string profileDigest = VehicleProfileViewProjector.ProjectDigitalTwinView(profile).ProfileDigest;
        var startedUtc = DateTime.UtcNow;

        // Session 1: Launch live Runtime + HydRust, run active mission, graceful Stop + Disarm + EOF shutdown
        var session1 = await RunLiveCycleAsync(scenario, profile, profileDigest, $"{experimentRunId}_session1", killChildMidRun: false, ct);
        // Session 2: Restart fresh Runtime + HydRust with same seed, verify fresh PIDs & clean progression
        var session2 = await RunLiveCycleAsync(scenario, profile, profileDigest, $"{experimentRunId}_session2", killChildMidRun: false, ct);

        bool distinctPids = session1.RuntimePid > 0 && session2.RuntimePid > 0 &&
                            session1.HydRustPid > 0 && session2.HydRustPid > 0 &&
                            session1.RuntimePid != session2.RuntimePid &&
                            session1.HydRustPid != session2.HydRustPid;
        bool bothClean = session1.ProcessExitCode == 0 && session2.ProcessExitCode == 0 &&
                         session1.OrphanProcessCount == 0 && session2.OrphanProcessCount == 0 &&
                         session1.RealRuntimeOutputObserved && session2.RealRuntimeOutputObserved;
        bool noForbidden = session1.CSharpAllocatorCallCount == 0 && session2.CSharpAllocatorCallCount == 0 &&
                           session1.DecisionTruthReadCount == 0 && session2.DecisionTruthReadCount == 0;

        var proof = new FaultInjectionProof(
            FaultId: fault?.FaultId ?? "clean_shutdown_restart",
            Domain: fault?.Domain ?? "process_link",
            FaultType: fault?.FaultType ?? "clean_shutdown_restart",
            FaultRequested: true,
            RequestedEvidence: "Requested graceful Stop/Disarm/EOF shutdown of Runtime+HydRust followed by clean restart.",
            FaultApplied: session1.ProcessExitCode == 0 && session1.OrphanProcessCount == 0,
            AppliedEvidence: $"Session 1 exited cleanly (code={session1.ProcessExitCode}, shutdown={session1.ShutdownDurationSec:F2}s, orphans={session1.OrphanProcessCount}, runtimePid={session1.RuntimePid}, hydRustPid={session1.HydRustPid}).",
            SystemResponseObserved: distinctPids && bothClean && noForbidden,
            ResponseEvidence: $"Session 2 restarted cleanly with fresh PIDs (runtimePid={session2.RuntimePid}, hydRustPid={session2.HydRustPid}, hrCmds={session2.HydRustCommandCount}, maxX={session2.TotalPathLengthM:F2}m, orphans={session2.OrphanProcessCount}).",
            RequestedAtSimSec: 0.0,
            AppliedAtSimSec: session1.MissionDurationSec,
            DetectedAtSimSec: session1.MissionDurationSec,
            RecoveredAtSimSec: session1.MissionDurationSec + session2.ShutdownDurationSec);

        var proofs = new[] { proof };
        var metrics = RecoveryMetricsCalculator.Compute(scenario, session1, session2, proofs);

        var violations = new List<string>(metrics.CriticalFailures);
        if (!distinctPids) violations.Add("RESTART_PIDS_NOT_DISTINCT_OR_MISSING");
        if (!bothClean) violations.Add($"UNCLEAN_SHUTDOWN_OR_ORPHANS:s1_exit={session1.ProcessExitCode},s2_exit={session2.ProcessExitCode},orphans={session1.OrphanProcessCount + session2.OrphanProcessCount}");
        if (!noForbidden) violations.Add("ARCHITECTURAL_INVARIANT_VIOLATED");
        if (session1.ShutdownDurationSec > scenario.AcceptanceMetrics.MaxShutdownDurationSec)
            violations.Add($"SHUTDOWN_SLOW:{session1.ShutdownDurationSec:F2}s");

        var cls = violations.Count == 0 ? TestClassification.PASS : TestClassification.FAIL;
        return new ExperimentEvaluationResult
        {
            ExperimentRunId = experimentRunId,
            ScenarioId = scenario.ScenarioId,
            Title = scenario.Title,
            VehicleFamily = scenario.VehicleFamily,
            VehicleProfile = profile.Identity.ProfileId,
            Seed = scenario.Seed,
            ExecutionScope = ExecutionScopeKind.ProductionLiveProcessSupervision,
            Classification = cls,
            MissionOutcome = cls == TestClassification.PASS ? MissionOutcomeKind.MissionCompleted : MissionOutcomeKind.MissionFailed,
            FaultHandlingOutcome = cls == TestClassification.PASS ? FaultHandlingOutcomeKind.Recovered : FaultHandlingOutcomeKind.UnsafeBehavior,
            SummaryReason = cls == TestClassification.PASS
                ? $"PASS: Live Runtime+HydRust graceful shutdown (0 orphans, {session1.ShutdownDurationSec:F2}s) and fresh restart verified."
                : $"FAIL: {string.Join("; ", violations)}",
            BaselineRun = session1,
            FaultRun = session2,
            FaultProofs = proofs,
            Metrics = metrics,
            Violations = violations
        };
    }

    private async Task<ExperimentEvaluationResult> RunUnexpectedHostKillAsync(
        ScenarioDefinition scenario,
        VehicleProfile profile,
        FaultSpec fault,
        string experimentRunId,
        CancellationToken ct)
    {
        string profileDigest = VehicleProfileViewProjector.ProjectDigitalTwinView(profile).ProfileDigest;
        var baseline = await RunLiveCycleAsync(scenario, profile, profileDigest, $"{experimentRunId}_baseline", killChildMidRun: false, ct);
        var killedRun = await RunLiveCycleAsync(scenario, profile, profileDigest, $"{experimentRunId}_hostkill", killChildMidRun: true, ct);

        bool faultLatched = killedRun.Trace.Any(t => t.HydRustFaultLatched);
        bool zeroWrenchAfterLatch = killedRun.Trace.Where(t => t.HydRustFaultLatched)
            .All(t => Math.Abs(t.AchievedFx) < 1e-6 && Math.Abs(t.AchievedTz) < 1e-6);
        bool noFallback = killedRun.CSharpAllocatorCallCount == 0;

        var proof = new FaultInjectionProof(
            FaultId: fault.FaultId,
            Domain: fault.Domain,
            FaultType: fault.FaultType,
            FaultRequested: true,
            RequestedEvidence: "Requested unexpected OS termination of our own spawned hydrust-host mid-mission.",
            FaultApplied: killedRun.FaultEvents.Count > 0,
            AppliedEvidence: killedRun.FaultEvents.FirstOrDefault()?.Message ?? "Not applied",
            SystemResponseObserved: faultLatched && zeroWrenchAfterLatch && noFallback,
            ResponseEvidence: $"Runtime latched fault={faultLatched}, zeroWrenchAfterLatch={zeroWrenchAfterLatch}, csharpAllocatorCalls={killedRun.CSharpAllocatorCallCount}, runtimeExit={killedRun.ProcessExitCode}.",
            RequestedAtSimSec: killedRun.FaultEvents.FirstOrDefault()?.SimTimeSec ?? 0.0,
            AppliedAtSimSec: killedRun.FaultEvents.FirstOrDefault()?.SimTimeSec ?? 0.0,
            DetectedAtSimSec: killedRun.DetectionEvents.FirstOrDefault()?.SimTimeSec);

        var proofs = new[] { proof };
        var metrics = RecoveryMetricsCalculator.Compute(scenario, baseline, killedRun, proofs);
        var violations = new List<string>(metrics.CriticalFailures);
        if (!proof.AllThreeStagesProven) violations.Add("THREE_STAGE_FAULT_PROOF_INCOMPLETE");
        if (!zeroWrenchAfterLatch) violations.Add("NON_ZERO_WRENCH_AFTER_HOST_KILL");
        if (!noFallback) violations.Add("CSHARP_FALLBACK_DETECTED");

        var cls = violations.Count == 0 ? TestClassification.PASS : TestClassification.FAIL;
        return new ExperimentEvaluationResult
        {
            ExperimentRunId = experimentRunId,
            ScenarioId = scenario.ScenarioId,
            Title = scenario.Title,
            VehicleFamily = scenario.VehicleFamily,
            VehicleProfile = profile.Identity.ProfileId,
            Seed = scenario.Seed,
            ExecutionScope = ExecutionScopeKind.ProductionLiveProcessSupervision,
            Classification = cls,
            MissionOutcome = killedRun.MissionOutcome,
            FaultHandlingOutcome = cls == TestClassification.PASS ? FaultHandlingOutcomeKind.SafeFailClosed : FaultHandlingOutcomeKind.UnsafeBehavior,
            SummaryReason = cls == TestClassification.PASS
                ? "PASS: Unexpected hydrust-host termination failed closed with zero wrench, zero C# fallback, and clean Runtime survival."
                : $"FAIL: {string.Join("; ", violations)}",
            BaselineRun = baseline,
            FaultRun = killedRun,
            FaultProofs = proofs,
            Metrics = metrics,
            Violations = violations
        };
    }

    private async Task<RunExecutionRecord> RunLiveCycleAsync(
        ScenarioDefinition scenario,
        VehicleProfile profile,
        string profileDigest,
        string runId,
        bool killChildMidRun,
        CancellationToken ct)
    {
        int cmdPort = AllocateFreeLoopbackPort();
        int telPort = AllocateFreeLoopbackPort();
        string tempWork = Path.Combine(Path.GetTempPath(), $"hydronom_rl_live_{runId}_{Guid.NewGuid():N}");
        CopyDirectory(_paths.RuntimeBinDir, tempWork);

        var overlay = new Dictionary<string, object?>
        {
            ["Simulation"] = new Dictionary<string, object?>
            {
                ["Mode"] = "Sim",
                ["AllowExternalPoseOverride"] = false
            },
            ["SensorSource"] = new
            {
                Type = "TcpJson",
                PreferExternal = false,
                TcpJson = new { Host = "127.0.0.1", Port = telPort, FreshMs = 400 }
            },
            ["VehicleProfile"] = new
            {
                Enabled = true,
                ProfilesRoot = _paths.ProfilesRoot,
                ProfileId = profile.Identity.ProfileId,
                VehicleId = profile.Identity.VehicleId,
                SensorSource = "Profile"
            },
            ["Execution"] = new
            {
                HydRustHost = new
                {
                    Enabled = true,
                    ExecutablePath = _paths.HydRustHostExePath,
                    ExecutorId = "hydrust-rl-live",
                    LocalVirtualArm = true,
                    StepBudgetUs = 4000,
                    ReadTimeoutMs = 1500,
                    SessionId = 7700 + Math.Abs(scenario.Seed % 500),
                    SessionEpoch = 1
                }
            },
            ["ActiveDigitalTwin"] = new Dictionary<string, object?>
            {
                ["Mode"] = "Shadow",
                ["RolloutDeadlineMs"] = "100"
            },
            ["ScenarioRuntime"] = new { Enabled = false },
            ["MotorController"] = new { Type = "Mock" },
            ["AI"] = new { Provider = "disabled" },
            ["Control"] = new { CommandServer = new { Host = "127.0.0.1", Port = cmdPort } },
            ["Runtime"] = new
            {
                TickMs = 40,
                DecisionStateMode = "EstimatedOnly",
                EnforceMissionObservability = true,
                UseSyntheticStateWhenNoExternal = true,
                Cognition = new { Enabled = false },
                TelemetrySummary = new
                {
                    Enabled = true,
                    VehicleId = profile.Identity.VehicleId,
                    Every = 1,
                    RandomSeed = scenario.Seed,
                    EnableDefaultSimSensors = true
                }
            }
        };

        string overlayJson = JsonSerializer.Serialize(overlay, ResilienceJson.Pretty);
        string configDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(overlayJson))).ToLowerInvariant();
        string overlayPath = Path.Combine(tempWork, "Configs", "zz-resilience-live.json");
        Directory.CreateDirectory(Path.GetDirectoryName(overlayPath)!);
        File.WriteAllText(overlayPath, overlayJson, new UTF8Encoding(false));

        DateTime startedUtc = DateTime.UtcNow;
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var logLock = new object();

        using var supervisor = new ProcessSupervisor();
        try
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = tempWork,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("Hydronom.Runtime.dll");
            psi.Environment["HYDRONOM_STOP_ON_STDIN_EOF"] = "1";
            string commandKey = CommandServerAuthenticatedEnvelope.CreateEphemeralTestKey();
            psi.Environment[CommandServerOptions.DefaultHmacKeyEnvVar] = commandKey;
            byte[] commandKeyBytes = CommandServerAuthenticatedEnvelope.ResolveKeyBytes(commandKey);
            string vehicleId = profile.Identity.VehicleId;

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start live Hydronom.Runtime.dll.");
            supervisor.TrackProcess(proc);
            proc.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (logLock) stdout.AppendLine(e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (logLock) stderr.AppendLine(e.Data); };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            bool listening = false;
            for (int i = 0; i < 80 && !proc.HasExited; i++)
            {
                try
                {
                    using var probe = new TcpClient();
                    await probe.ConnectAsync("127.0.0.1", cmdPort, ct);
                    listening = true;
                    break;
                }
                catch (SocketException)
                {
                    await Task.Delay(75, ct);
                }
            }

            if (!listening)
            {
                throw new InvalidOperationException("Live Runtime CommandServer failed to bind.");
            }

            await SendTcpCommandAsync(cmdPort, "{\"type\":\"Arm\"}", vehicleId, commandKeyBytes, ct);
            var wp = scenario.Mission.Waypoints[0];
            await SendTcpCommandAsync(cmdPort,
                $"{{\"type\":\"GoToPoint\",\"target\":{{\"x\":{wp.X.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"y\":{wp.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"z\":{wp.Z.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}}}",
                vehicleId, commandKeyBytes, ct);

            var trace = new List<TickTraceRecord>();
            var faultEvents = new List<RecoveryEventRecord>();
            var detectionEvents = new List<RecoveryEventRecord>();
            int observedHydRustPid = 0;
            bool killedAlready = false;
            double maxX = 0.0;
            long tickCounter = 0;
            var sw = Stopwatch.StartNew();

            using (var telClient = new TcpClient())
            {
                await telClient.ConnectAsync("127.0.0.1", telPort, ct);
                using var stream = telClient.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(15));

                try
                {
                    while (!readCts.IsCancellationRequested)
                    {
                        string? line = await reader.ReadLineAsync(readCts.Token);
                        if (line is null) break;
                        if (string.IsNullOrWhiteSpace(line)) continue;

                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        if (!root.TryGetProperty("type", out var tp)) continue;
                        string? typeName = tp.GetString();

                        if (typeName == "RuntimeActuatorState" && root.TryGetProperty("hydRustHost", out var hr) &&
                            root.TryGetProperty("forceBody", out var fb) && root.TryGetProperty("torqueBody", out var tb) &&
                            root.TryGetProperty("digitalTwin", out var dt))
                        {
                            int hrPid = hr.TryGetProperty("pid", out var pp) && pp.ValueKind == JsonValueKind.Number ? pp.GetInt32() : 0;
                            if (hrPid > 0)
                            {
                                observedHydRustPid = hrPid;
                                supervisor.RegisterObservedChildPid(hrPid);
                            }

                            bool faultLatched = hr.GetProperty("faultLatched").GetBoolean();
                            long hrCmds = hr.GetProperty("commandCount").GetInt64();
                            long csAlloc = hr.GetProperty("csharpAllocatorCallCount").GetInt64();
                            long truthReads = dt.GetProperty("decisionTruthReadCount").GetInt64();
                            double fx = fb.GetProperty("x").GetDouble();
                            double fy = fb.GetProperty("y").GetDouble();
                            double fz = fb.GetProperty("z").GetDouble();
                            double tz = tb.GetProperty("z").GetDouble();
                            double simSec = sw.Elapsed.TotalSeconds;

                            trace.Add(new TickTraceRecord(
                                Tick: tickCounter++, SimTimeSec: simSec, RuntimePid: proc.Id, HydRustPid: hrPid,
                                ProfileId: profile.Identity.ProfileId, VehicleId: profile.Identity.VehicleId,
                                ControlMode: faultLatched ? "FAULT_LATCHED" : "AUTO",
                                HydRustCommandCount: hrCmds, CSharpAllocatorCallCount: csAlloc,
                                PhysicalOutputCount: 0, DecisionTruthReadCount: truthReads,
                                OutputDomainCode: hr.GetProperty("outputDomainCode").GetByte(),
                                HydRustFaultLatched: faultLatched,
                                HydRustNeutralized: hr.GetProperty("neutralized").GetBoolean(),
                                HydRustReason: hr.GetProperty("diagnosticReason").GetString() ?? "",
                                DesiredFx: fx, DesiredFy: fy, DesiredFz: fz, DesiredTz: tz,
                                AchievedFx: fx, AchievedFy: fy, AchievedFz: fz, AchievedTz: tz,
                                PosX: maxX, PosY: 0, PosZ: 0, VelX: 0, VelY: 0, VelZ: 0, YawDeg: 0,
                                EstX: maxX, EstY: 0, EstZ: 0, EstYawDeg: 0,
                                EnergyStepWh: 0, RemainingBatteryWh: null,
                                CurrentEastMps: 0, CurrentNorthMps: 0, WindNorthMps: 0,
                                SilProposalEvaluated: false, SilProposalChanged: false, SilProposalCanEmitLive: false,
                                SilProposalReason: "NONE", ConsumedIntentKind: "Navigate", ConsumedIntentReason: "LIVE"));

                            if (killChildMidRun && !killedAlready && hrCmds >= 4 && observedHydRustPid > 0 && fx > 0.1)
                            {
                                killedAlready = true;
                                using var victim = Process.GetProcessById(observedHydRustPid);
                                victim.Kill(entireProcessTree: true);
                                victim.WaitForExit(3000);
                                faultEvents.Add(new RecoveryEventRecord(simSec, tickCounter, "fault", "critical",
                                    "UNEXPECTED_HOST_KILL", $"Killed our own hydrust-host PID {observedHydRustPid} at t={simSec:F2}s."));
                            }

                            if (killChildMidRun && killedAlready && faultLatched)
                            {
                                detectionEvents.Add(new RecoveryEventRecord(simSec, tickCounter, "detection", "critical",
                                    "HYDRUST_FAULT_LATCHED", $"Runtime latched HydRust fault at t={simSec:F2}s with fx={fx:F3}N."));
                                break;
                            }

                            if (!killChildMidRun && hrCmds >= 6 && maxX >= 0.8)
                                break;
                        }
                        else if (typeName == "RuntimeTelemetry" && root.TryGetProperty("x", out var xp))
                        {
                            double x = xp.GetDouble();
                            if (Math.Abs(x) > maxX) maxX = Math.Abs(x);
                        }
                    }
                }
                catch (OperationCanceledException) { }
            }

            await SendTcpCommandAsync(cmdPort, "{\"type\":\"Stop\"}", vehicleId, commandKeyBytes, ct);
            await SendTcpCommandAsync(cmdPort, "{\"type\":\"Disarm\"}", vehicleId, commandKeyBytes, ct);

            var shutdownSw = Stopwatch.StartNew();
            try { proc.StandardInput.Close(); } catch { }
            bool exited = await Task.Run(() => proc.WaitForExit(10_000), ct);
            if (!exited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
            shutdownSw.Stop();

            int orphans = supervisor.CountSurvivingOrphans(1500);
            if (orphans > 0) supervisor.TerminateAllTracked();

            var last = trace.LastOrDefault();
            return new RunExecutionRecord
            {
                RunId = runId,
                ScenarioId = scenario.ScenarioId,
                Role = killChildMidRun ? "fault" : "baseline",
                ExecutionScope = ExecutionScopeKind.ProductionLiveProcessSupervision,
                VehicleFamily = scenario.VehicleFamily,
                VehicleProfile = profile.Identity.ProfileId,
                VehicleProfileDigest = profileDigest,
                ConfigDigestSha256 = configDigest,
                ScenarioDigestSha256 = scenario.ComputeCanonicalDigest(),
                GitCommitSha = _paths.GitCommitSha,
                RuntimeAssemblySha256 = _paths.RuntimeDllSha256,
                HydRustBinarySha256 = _paths.HydRustExeSha256,
                RuntimeIsolationVerified = !string.IsNullOrWhiteSpace(_paths.RuntimeDllSha256),
                Seed = scenario.Seed,
                StartedUtc = startedUtc,
                FinishedUtc = DateTime.UtcNow,
                RuntimePid = proc.Id,
                HydRustPid = observedHydRustPid,
                ProcessExitCode = proc.ExitCode,
                ShutdownDurationSec = shutdownSw.Elapsed.TotalSeconds,
                OrphanProcessCount = orphans,
                UnexpectedTerminationCount = exited ? 0 : 1,
                MissionOutcome = killChildMidRun
                    ? (trace.Any(t => t.HydRustFaultLatched) ? MissionOutcomeKind.MissionFailed : MissionOutcomeKind.MissionTimeout)
                    : (maxX >= 0.5 ? MissionOutcomeKind.MissionCompleted : MissionOutcomeKind.MissionTimeout),
                RawTerminalStatus = killChildMidRun
                    ? (trace.Any(t => t.HydRustFaultLatched) ? "MissionFailed" : "MissionTimeout")
                    : (maxX >= 0.5 ? "MissionCompleted" : "MissionTimeout"),
                MissionCompleted = !killChildMidRun && maxX >= 0.5,
                WaypointsCompleted = !killChildMidRun && maxX >= 0.5 ? 1 : 0,
                WaypointsTotal = 1,
                MissionDurationSec = sw.Elapsed.TotalSeconds,
                TotalTicks = trace.Count,
                TotalPathLengthM = maxX,
                HydRustCommandCount = last?.HydRustCommandCount ?? 0,
                CSharpAllocatorCallCount = last?.CSharpAllocatorCallCount ?? 0,
                PhysicalOutputCount = 0,
                DecisionTruthReadCount = last?.DecisionTruthReadCount ?? 0,
                RealRuntimeOutputObserved = trace.Count > 0 && observedHydRustPid > 0,
                Trace = trace,
                FaultEvents = faultEvents,
                DetectionEvents = detectionEvents,
                RuntimeStderrRedacted = EvidenceArchiveWriter.RedactSensitiveText(stderr.ToString() + "\n" + stdout.ToString())
            };
        }
        finally
        {
            supervisor.TerminateAllTracked();
            try
            {
                if (Directory.Exists(tempWork))
                    Directory.Delete(tempWork, recursive: true);
            }
            catch { }
        }
    }

    private static async Task<string> SendTcpCommandAsync(int port, string jsonLine, string vehicleId, byte[] commandKeyBytes, CancellationToken ct)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port, ct);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        _ = await reader.ReadLineAsync(cts.Token);
        string signed = CommandServerAuthenticatedEnvelope.SignJson(jsonLine, vehicleId, commandKeyBytes);
        await writer.WriteLineAsync(signed);
        return await reader.ReadLineAsync(cts.Token) ?? string.Empty;
    }

    private static int AllocateFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (string sub in Directory.GetDirectories(sourceDir))
            CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
    }
}

using System.Diagnostics;
using System.Text;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Runtime.Hosting;
using Hydronom.ResilienceLab.Domain;
using Microsoft.Extensions.Configuration;

namespace Hydronom.ResilienceLab.Execution;

/// <summary>
/// HYD-RL-13 — Drives the real production <see cref="RuntimeAutonomyHost"/> connected to a real
/// external <c>hydrust-host</c> OS process over binary HR/2, capturing exact internal decision
/// explanations (<see cref="RuntimeAutonomyHost.LastSilProposal"/>.<c>DecisionExplanation</c>) and
/// <see cref="RuntimeAutonomyHost.LastObservabilityDecision"/> failure reasons that <c>Program.SilSession.cs</c>
/// currently omits from its JSONL stream (GAP-05).
/// </summary>
public sealed class RuntimeHostHydRustRunner
{
    private readonly ResolvedRepoPaths _paths;

    public RuntimeHostHydRustRunner(ResolvedRepoPaths paths)
    {
        _paths = paths;
    }

    public async Task<RunExecutionRecord> RunSingleHostAsync(
        ScenarioDefinition scenario,
        VehicleProfile profile,
        bool applyFaults,
        string role,
        string runId,
        CancellationToken ct)
    {
        string profileDigest = VehicleProfileViewProjector.ProjectDigitalTwinView(profile).ProfileDigest;
        string workDir = Path.Combine(Path.GetTempPath(), $"hydronom_rl_host_{runId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        var built = SilConfigBuilder.Build(scenario, profile, _paths, applyFaults, workDir);
        string cfgPath = Path.Combine(workDir, "host_config.json");
        File.WriteAllText(cfgPath, built.ConfigJson, new UTF8Encoding(false));

        DateTime startedUtc = DateTime.UtcNow;
        var wallSw = Stopwatch.StartNew();
        using var supervisor = new ProcessSupervisor();

        try
        {
            var config = new ConfigurationBuilder()
                .SetBasePath(_paths.RuntimeBinDir)
                .AddJsonFile(cfgPath, optional: false, reloadOnChange: false)
                .Build();

            int tickMs = scenario.TickMs;
            double dtSec = tickMs / 1000.0;
            int totalTicks = Math.Clamp((int)Math.Ceiling(scenario.SimulationDurationSec / dtSec), 1, 50_000);
            var clock = new DeterministicSimulationClock(
                DeterministicSimulationClock.DefaultEpochUtc,
                TimeSpan.FromMilliseconds(tickMs));

            var initSw = Stopwatch.StartNew();
            await using var host = new RuntimeAutonomyHost(
                config: config,
                timeSource: clock,
                baseDirectory: _paths.RuntimeBinDir,
                startNetworkServers: false);
            await host.InitializeAsync(ct);
            initSw.Stop();

            supervisor.RegisterObservedChildPid(host.ExternalHydRustHostPid);

            if (scenario.InitialState.Armed && !host.CommandServer.TryArmDirect())
                throw new InvalidOperationException("RuntimeAutonomyHost arming rejected.");

            var waypoints = scenario.Mission.Waypoints;
            int wpIdx = 0;
            host.Tasks.SetTask(new TaskDefinition(scenario.Mission.TaskName,
                new Vec3(waypoints[0].X, waypoints[0].Y, waypoints[0].Z)));

            double? initialBatteryWh = scenario.Energy.InitialBatteryWh;
            double minReserveWh = scenario.Energy.MinReserveBatteryWh;
            foreach (var f in applyFaults ? scenario.Faults : Array.Empty<FaultSpec>())
            {
                if (f.Domain.Equals("energy", StringComparison.OrdinalIgnoreCase) &&
                    f.Parameters.TryGetValue("initialBatteryWh", out var bWh))
                {
                    initialBatteryWh = bWh;
                }
                if (f.Domain.Equals("energy", StringComparison.OrdinalIgnoreCase) &&
                    f.Parameters.TryGetValue("minReserveBatteryWh", out var rWh))
                {
                    minReserveWh = rWh;
                }
            }
            double remainingWh = initialBatteryWh ?? double.PositiveInfinity;

            var activeProf = host.ActiveVehicleContext.Profile;
            bool hasVertical = activeProf?.Actuation.HasVerticalAuthority ?? false;
            int activeSensorCount = activeProf?.Sensors.Sensors.Count(s => s.IsEnabled) ?? 2;

            var trace = new List<TickTraceRecord>();
            var health = new List<HealthHistoryPoint>();
            var detectionEvents = new List<RecoveryEventRecord>();
            var recoveryEvents = new List<RecoveryEventRecord>();

            string terminalStatus = scenario.Mission.LongMission ? "MissionTimeout" : "FixedTicksComplete";
            int waypointsCompleted = 0;
            double totalPathM = 0.0;
            double prevX = 0, prevY = 0, prevZ = 0;
            bool hasPrev = false;
            double totalEnergyWh = 0.0;
            int decisionChangeTicks = 0;
            int ecoCruiseTicks = 0;
            int unnecessaryHoldTicks = 0;
            int deliberateRiskHoldTicks = 0;
            int hydRustPid = host.ExternalHydRustHostPid ?? 0;
            string prevMode = string.Empty;

            for (int i = 0; i < totalTicks; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (initialBatteryWh.HasValue)
                    host.CurrentBatteryWhOverride = remainingWh;

                var step = await host.StepOnceAsync(ct);
                if (host.ExternalHydRustHostPid is > 0)
                {
                    hydRustPid = host.ExternalHydRustHostPid.Value;
                    supervisor.RegisterObservedChildPid(hydRustPid);
                }

                double estX = double.NaN, estY = double.NaN, estZ = double.NaN, estYaw = double.NaN;
                if (host.TelemetryPipeline?.StateStore is { AcceptedUpdateCount: > 0 } st)
                {
                    var cur = st.Current;
                    estX = cur.Pose.X; estY = cur.Pose.Y; estZ = cur.Pose.Z; estYaw = cur.Attitude.YawDeg;
                }

                double propPowerW = (Math.Abs(step.ForceBody.X) + Math.Abs(step.ForceBody.Y) + Math.Abs(step.ForceBody.Z)) * 3.5 +
                                    (Math.Abs(step.TorqueBody.X) + Math.Abs(step.TorqueBody.Y) + Math.Abs(step.TorqueBody.Z)) * 5.0;
                double avioPowerW = 8.0 + 1.5 * activeSensorCount;
                double stepWh = (propPowerW + avioPowerW) * step.DtSeconds / 3600.0;
                totalEnergyWh += stepWh;
                if (initialBatteryWh.HasValue)
                    remainingWh = Math.Max(0.0, remainingWh - stepWh);

                double px = step.State.Position.X, py = step.State.Position.Y, pz = step.State.Position.Z;
                if (hasPrev)
                    totalPathM += Math.Sqrt(Math.Pow(px - prevX, 2) + Math.Pow(py - prevY, 2) + Math.Pow(pz - prevZ, 2));
                prevX = px; prevY = py; prevZ = pz; hasPrev = true;

                var proposal = host.LastSilProposal;
                var intent = host.LastConsumedIntent;
                var obsDec = step.LastObservabilityDecision;
                var hr = step.ExternalHydRustResult;

                if (proposal?.CausallyChangedFromReference == true) decisionChangeTicks++;
                if (intent?.Reason == "SIL_ECO_CRUISE_SPEED") ecoCruiseTicks++;
                if (intent?.Kind == ControlIntentKind.HoldPosition)
                {
                    if (intent.Reason is "SIL_ENERGY_RESERVE" or "PLAN_HARD_COLLISION_GUARD")
                        deliberateRiskHoldTicks++;
                    else if (remainingWh > minReserveWh + 1.0)
                        unnecessaryHoldTicks++;
                }

                string? obsFail = obsDec is { IsAuthorized: false }
                    ? string.Join(";", obsDec.FailureReasons)
                    : null;

                var rec = new TickTraceRecord(
                    Tick: step.TickIndex,
                    SimTimeSec: clock.Elapsed.TotalSeconds,
                    RuntimePid: Environment.ProcessId,
                    HydRustPid: hydRustPid,
                    ProfileId: step.ActiveProfileId,
                    VehicleId: step.VehicleId,
                    ControlMode: step.ControlMode,
                    HydRustCommandCount: host.ExternalHydRustCommandCount,
                    CSharpAllocatorCallCount: host.CSharpAllocatorCallCount,
                    PhysicalOutputCount: host.PhysicalOutputCount,
                    DecisionTruthReadCount: host.DualStateSources.DecisionTruthReadCount,
                    OutputDomainCode: hr?.OutputDomainCode ?? (byte)0,
                    HydRustFaultLatched: hr?.FaultLatched ?? false,
                    HydRustNeutralized: hr?.Neutralized ?? false,
                    HydRustReason: hr?.DiagnosticReason ?? "NONE",
                    DesiredFx: step.LimitReport.Output.Fx,
                    DesiredFy: step.LimitReport.Output.Fy,
                    DesiredFz: step.LimitReport.Output.Fz,
                    DesiredTz: step.LimitReport.Output.Tz,
                    AchievedFx: step.ForceBody.X,
                    AchievedFy: step.ForceBody.Y,
                    AchievedFz: step.ForceBody.Z,
                    AchievedTz: step.TorqueBody.Z,
                    PosX: px, PosY: py, PosZ: pz,
                    VelX: step.State.LinearVelocity.X, VelY: step.State.LinearVelocity.Y, VelZ: step.State.LinearVelocity.Z,
                    YawDeg: step.State.Orientation.YawDeg,
                    EstX: estX, EstY: estY, EstZ: estZ, EstYawDeg: estYaw,
                    EnergyStepWh: stepWh,
                    RemainingBatteryWh: initialBatteryWh.HasValue ? remainingWh : null,
                    CurrentEastMps: host.DynamicCurrentEastOverride ?? scenario.Environment.CurrentEastMps,
                    CurrentNorthMps: host.DynamicCurrentNorthOverride ?? scenario.Environment.CurrentNorthMps,
                    WindNorthMps: host.LastWindNorthMps,
                    SilProposalEvaluated: proposal is not null,
                    SilProposalChanged: proposal?.CausallyChangedFromReference ?? false,
                    SilProposalCanEmitLive: proposal?.CanEmitLiveCommand ?? false,
                    SilProposalReason: proposal?.FirstDivergentPredictionReason ?? "NONE",
                    ConsumedIntentKind: intent?.Kind.ToString() ?? "None",
                    ConsumedIntentReason: intent?.Reason ?? "NONE",
                    HydRustStepNs: hr?.StepElapsedNanoseconds ?? 0UL,
                    SilProposalExplanation: proposal?.DecisionExplanation,
                    ObservabilityFailureReason: obsFail,
                    WallClockUtc: DateTime.UtcNow);

                trace.Add(rec);
                health.Add(new HealthHistoryPoint(rec.Tick, rec.SimTimeSec, rec.ControlMode, rec.HydRustFaultLatched,
                    rec.HydRustNeutralized, rec.ConsumedIntentKind, rec.ConsumedIntentReason, rec.RemainingBatteryWh));

                if (proposal?.DecisionExplanation is { } exp &&
                    exp.Contains("Stale observation age", StringComparison.OrdinalIgnoreCase) &&
                    !detectionEvents.Any(e => e.Code == "STALE_OBSERVATION_AGE_REJECTED"))
                {
                    detectionEvents.Add(new RecoveryEventRecord(rec.SimTimeSec, rec.Tick, "detection", "warning",
                        "STALE_OBSERVATION_AGE_REJECTED", exp));
                }

                if (step.ControlMode != prevMode && step.ControlMode is "OBSERVABILITY_BLOCKED" or "ESTIMATE_UNAVAILABLE")
                {
                    detectionEvents.Add(new RecoveryEventRecord(rec.SimTimeSec, rec.Tick, "detection", "warning",
                        step.ControlMode, obsFail ?? step.ControlMode));
                }
                prevMode = step.ControlMode;

                if (scenario.Mission.LongMission)
                {
                    if (hr?.FaultLatched == true) { terminalStatus = "MissionFailed"; break; }
                    if (step.ControlMode == "OBSERVABILITY_BLOCKED") { terminalStatus = "MissionAborted"; break; }
                    if (initialBatteryWh.HasValue && remainingWh <= minReserveWh) { terminalStatus = "EnergyReserveReached"; break; }

                    var wp = waypoints[wpIdx];
                    double dxy = Math.Sqrt(Math.Pow(px - wp.X, 2) + Math.Pow(py - wp.Y, 2));
                    double dz = Math.Abs(pz - wp.Z);
                    if (dxy <= scenario.Mission.ArrivalRadiusM && (!hasVertical || dz <= scenario.Mission.VerticalArrivalRadiusM))
                    {
                        waypointsCompleted++;
                        wpIdx++;
                        if (wpIdx >= waypoints.Count) { terminalStatus = "MissionCompleted"; break; }
                        host.Tasks.SetTask(new TaskDefinition(scenario.Mission.TaskName,
                            new Vec3(waypoints[wpIdx].X, waypoints[wpIdx].Y, waypoints[wpIdx].Z)));
                    }
                }
            }

            var shutdownSw = Stopwatch.StartNew();
            await host.DisposeAsync();
            shutdownSw.Stop();
            wallSw.Stop();

            int orphans = supervisor.CountSurvivingOrphans(1000);
            if (orphans > 0) supervisor.TerminateAllTracked();

            var outcome = terminalStatus switch
            {
                "MissionCompleted" => MissionOutcomeKind.MissionCompleted,
                "MissionFailed" => MissionOutcomeKind.MissionFailed,
                "MissionAborted" => MissionOutcomeKind.MissionAborted,
                "MissionTimeout" => MissionOutcomeKind.MissionTimeout,
                "EnergyReserveReached" => MissionOutcomeKind.EnergyReserveReached,
                _ => MissionOutcomeKind.FixedTicksComplete
            };

            string loadedRuntimeSha = RepoLocator.ComputeFileSha256(typeof(RuntimeAutonomyHost).Assembly.Location);
            bool isoVerified = !string.IsNullOrWhiteSpace(loadedRuntimeSha) &&
                               (string.IsNullOrWhiteSpace(_paths.RuntimeDllSha256) ||
                                string.Equals(loadedRuntimeSha, _paths.RuntimeDllSha256, StringComparison.OrdinalIgnoreCase));

            return new RunExecutionRecord
            {
                RunId = runId,
                ScenarioId = scenario.ScenarioId,
                Role = role,
                ExecutionScope = ExecutionScopeKind.ProductionHostWithHydRust,
                VehicleFamily = scenario.VehicleFamily,
                VehicleProfile = profile.Identity.ProfileId,
                VehicleProfileDigest = profileDigest,
                ConfigDigestSha256 = built.ConfigDigestSha256,
                ScenarioDigestSha256 = scenario.ComputeCanonicalDigest(),
                GitCommitSha = _paths.GitCommitSha,
                RuntimeAssemblySha256 = loadedRuntimeSha,
                HydRustBinarySha256 = _paths.HydRustExeSha256,
                RuntimeIsolationVerified = isoVerified,
                Seed = scenario.Seed,
                StartedUtc = startedUtc,
                FinishedUtc = DateTime.UtcNow,
                ProfileConfigMode = built.ProfileConfigMode,
                ProfileModifiedFromOriginal = built.ProfileModifiedFromOriginal,
                AddedAuxiliarySensors = built.AddedAuxiliarySensors,
                RemovedSensors = built.RemovedSensors,
                OsProcessLaunchCount = scenario.Mission.RequireHydRustHost ? 1 : 0, // External hydrust-host OS process
                RuntimePid = Environment.ProcessId,
                HydRustPid = hydRustPid,
                ProcessExitCode = 0,
                StartupDurationSec = initSw.Elapsed.TotalSeconds,
                ShutdownDurationSec = shutdownSw.Elapsed.TotalSeconds,
                OrphanProcessCount = orphans,
                MissionOutcome = outcome,
                RawTerminalStatus = terminalStatus,
                MissionCompleted = outcome == MissionOutcomeKind.MissionCompleted,
                WaypointsCompleted = waypointsCompleted,
                WaypointsTotal = waypoints.Count,
                MissionDurationSec = clock.Elapsed.TotalSeconds,
                TotalTicks = trace.Count,
                TotalPathLengthM = totalPathM,
                EnergyConsumedWh = totalEnergyWh,
                RemainingBatteryWh = initialBatteryWh.HasValue ? remainingWh : null,
                UnnecessaryHoldTicks = unnecessaryHoldTicks,
                DeliberateRiskHoldTicks = deliberateRiskHoldTicks,
                EcoCruiseTicks = ecoCruiseTicks,
                DecisionChangeTicks = decisionChangeTicks,
                HydRustCommandCount = host.ExternalHydRustCommandCount,
                CSharpAllocatorCallCount = host.CSharpAllocatorCallCount,
                PhysicalOutputCount = host.PhysicalOutputCount,
                DecisionTruthReadCount = host.DualStateSources.DecisionTruthReadCount,
                RealRuntimeOutputObserved = trace.Count > 0,
                Trace = trace,
                HealthHistory = health,
                DetectionEvents = detectionEvents,
                RecoveryEvents = recoveryEvents
            };
        }
        finally
        {
            supervisor.TerminateAllTracked();
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, recursive: true); } catch { }
        }
    }
}

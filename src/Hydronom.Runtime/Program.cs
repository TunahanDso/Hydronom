using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Runtime.Planning;
using Hydronom.Runtime.Lifecycle;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.Cognition;
using Hydronom.Runtime.Tasks;
using Hydronom.AI.Orchestration;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;
using Hydronom.Core.Modules.Control;
using Hydronom.Runtime.Scenarios.Runtime;
using Hydronom.Runtime.Scheduling;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Tuning;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.World.Runtime;

partial class Program
{
    private static async Task RunRuntimeAsync(RuntimeLifetime lifetime)
    {
        var ct = lifetime.Token;
        ct.ThrowIfCancellationRequested();
        var config = BuildRuntimeConfiguration();
        if (config is IDisposable configResource)
            lifetime.RegisterCleanup("configuration", () => { configResource.Dispose(); return ValueTask.CompletedTask; });
        ConfigureRuntimeCulture();

        var runtime = ReadRuntimeOptions(config);
        var configPhysics = ReadPhysicsOptions(config);

        var vehicleProfileBinding = VehicleProfileRuntimeBootstrapper.Bootstrap(
            config,
            AppContext.BaseDirectory);

        var activeVehicleContext = vehicleProfileBinding.ActiveContext;

        var physics = ResolveEffectivePhysicsOptions(config, configPhysics, activeVehicleContext);
        var world = await ReadScenarioAwareWorldOptionsAsync(
            config,
            ReadWorldOptions(config));
        var externalPoseOptions = ReadExternalPoseOptions(config, runtime);

        PrintBootstrapSummary(runtime, physics, externalPoseOptions);
        PrintWorldBootstrapSummary(world);

        Console.WriteLine(vehicleProfileBinding.BuildSummary());
        var runtimeWorldModel = new RuntimeWorldModel();

        // Python sensor hub retired: do not launch archived code.
        if (ReadBool(config, "Python:AutoStart", false))
            throw new InvalidOperationException("Python sensor hub is archived. Use the active Hydronom sensor runtime.");
        if (ReadBool(config, "Twin:Enabled", false))
            throw new InvalidOperationException("The retired Twin publisher is archived; use explicit supported telemetry.");

        var analysisImpl = CreateAnalysisModule(config);
        IAnalysisModule analysis = analysisImpl;

        var decision = CreateDecisionModule(config);
        var controlModule = new PlatformControlModule();

        var tasks = new RuntimeTaskAuthority(CreateTaskManager(config));

        var planningHost = new RuntimePlanningHost(
            config,
            tasks,
            runtimeWorldModel);

        var planningCache = new RuntimePlanningCache();

        var feedback = CreateFeedbackRecorder(config);
        var motors = CreateMotorController(config);

        var controlState = new SimulationControlState(
            RuntimeVehicleIdentity.Resolve(config, activeVehicleContext),
            runtime.AllowExternalPoseOverrideInSim && externalPoseOptions.PreferExternalEffective);
        var state = controlState.Current.State;
        var externalPoseState = new ExternalPoseState();

        var writerRegistry = new VehicleActuationWriterRegistry(HydronomExecutionMode.ReferenceSil);
        var actuatorSystem = CreateActuatorSystem(config, motors, activeVehicleContext, writerRegistry, controlState.Current.VehicleId);
        var actuatorManager = actuatorSystem.Manager;
        lifetime.RegisterCleanup("actuation writer lease", () => { actuatorSystem.WriterLease.Dispose(); return ValueTask.CompletedTask; });
        lifetime.RegisterCleanup("actuator manager", () => { actuatorManager.Dispose(); return ValueTask.CompletedTask; });

        var controlCapability = activeVehicleContext.HasProfile
            ? activeVehicleContext.CapabilityProfile
            : actuatorManager.CapabilityProfile;

        controlModule.SetCapabilityProfile(controlCapability);

        Console.WriteLine(
            activeVehicleContext.HasProfile
                ? $"[CFG] PlatformControl capability bind -> vehicle-profile {controlModule.CapabilityProfile.Summary}"
                : $"[CFG] PlatformControl capability bind -> actuator-manager {controlModule.CapabilityProfile.Summary}");

        var limiter = CreateSafetyLimiter(config);

        IFrameSource frameSource;
        TcpJsonFrameSource? tcpFrameSource = null;
        RuntimeTelemetryRuntime? runtimeTelemetryRuntime = null;

        var sourceType = config["SensorSource:Type"] ?? "TcpJson";

        if (sourceType.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            frameSource = new NullFrameSource();
            Console.WriteLine("[SRC] NullFrameSource aktif.");
        }
        else if (sourceType.Equals("TcpJson", StringComparison.OrdinalIgnoreCase))
        {
            string host = config["SensorSource:TcpJson:Host"] ?? "127.0.0.1";
            int port = ReadInt(config, "SensorSource:TcpJson:Port", 5055);
            int fresh = ReadInt(config, "SensorSource:TcpJson:FreshMs", 300);

            tcpFrameSource = new TcpJsonFrameSource(host, port, TimeSpan.FromMilliseconds(fresh));
            frameSource = tcpFrameSource;

            lifetime.RegisterCleanup("TCP frame source", tcpFrameSource.DisposeAsync);
            lifetime.StartCritical("TCP frame server", tcpFrameSource.StartAsync);

            Console.WriteLine($"[SRC] TcpJsonFrameSource started on {host}:{port} (fresh={fresh}ms).");

            if (IsRuntimeTelemetryEnabled(config))
            {
                runtimeTelemetryRuntime = CreateRuntimeTelemetryRuntime(
                    config,
                    tcpFrameSource.Server,
                    controlState.Current.VehicleId,
                    runtimeWorldModel,
                    activeVehicleContext
                );
                lifetime.RegisterCleanup("runtime telemetry", runtimeTelemetryRuntime.DisposeAsync);
            }
            else
            {
                Console.WriteLine("[RT-TEL] Runtime telemetry summary disabled.");
            }

        }
        else
        {
            throw new NotSupportedException($"Unknown SensorSource type: {sourceType}");
        }

        string cmdHost = config["Control:CommandServer:Host"] ?? "127.0.0.1";
        int cmdPort = ReadInt(config, "Control:CommandServer:Port", 5060);

        int tickMs = (int)Math.Round(ReadDouble(config, "Runtime:TickMs", 100));
        if (tickMs < 10)
            tickMs = 10;

        Console.WriteLine($"[CFG] Tick -> {tickMs} ms | DevMode={runtime.DevMode} SimMode={runtime.SimMode}");

        var tuner = CreateInlineTuner(
            analysisImpl,
            limiter,
            tasks,
            getTickMs: () => tickMs,
            setTickMs: v => tickMs = v
        );

        var aiGateway = CreateAiGateway(config, lifetime);

        var runtimeScenarioController = new RuntimeScenarioController(
            config,
            tasks,
            runtimeWorldModel,
            activeVehicleContext);

        await runtimeScenarioController.AutoStartFromConfigAsync(
            state,
            ct);

        var cognition = CreateRuntimeCognition(config, lifetime, controlState.Current.VehicleId);

        var geometryAuthority = CreateScenarioGeometryAuthority(
            config,
            runtimeWorldModel);

        var loopWorld = runtimeWorldModel.Capture();
        var loopTask = tasks.Snapshot();

        var cmdSrv = new CommandServer(
            cmdHost,
            cmdPort,
            tasks,
            tuner,
            ai: aiGateway,
            scenarioController: runtimeScenarioController
        );

        lifetime.StartCritical("command server", cmdSrv.StartAsync);


        bool invertRudder = ReadBool(config, "Control:InvertRudder", false);
        int heartbeatTimeoutMs = ReadInt(config, "Control:HeartbeatTimeoutMs", 1500);
        int manualCommandTimeoutMs = ReadInt(config, "Control:ManualCommandTimeoutMs", 1000);
        var manualLimits = ReadManualControlLimits(config);
        var actuationGate = new SimulationActuationGate(limiter, actuatorManager, heartbeatTimeoutMs, manualCommandTimeoutMs);

        var loopState = LoopRuntimeState.Create(tickMs);

        var analysisCache = new RuntimeAnalysisCache();
        var intentCache = new RuntimeControlIntentCache();
        AutomaticControlCandidate? automaticCandidate = null;
        long autoIntentEpoch = -1;
        long autoIntentTick = 0;
        long previousLoopStart = 0;
        double actualLoopDt = tickMs / 1000.0;

        var latestPerception = RuntimePerceptionSnapshot.Unavailable("NO_PERCEPTION");
        PerceptionEvidence? autoIntentEvidence = null;
        RuntimePlanningSnapshot? autoIntentPlan = null;
        PerceptionEvidence? automaticEvidence = null;
        DecisionStepTarget? automaticStepTarget = null;
        long autoStepSequence = 0;
        long planSequence = 0;
        bool enforceMissionObservability = ReadBool(config, "Runtime:EnforceMissionObservability", false);

        double currentDtSeconds = tickMs / 1000.0;

        var initialLimitReport = limiter.LimitAdvanced(DecisionCommand.Zero, currentDtSeconds);

        DecisionCommand lastDesiredCommand = DecisionCommand.Zero;
        DecisionCommand lastLimitedCommand = initialLimitReport.Output;
        LimitFlags lastLimitFlags = initialLimitReport.Flags;
        SafetyLimitReport lastLimitReport = initialLimitReport;

        Vec3 lastForceBody = Vec3.Zero;
        Vec3 lastTorqueBody = Vec3.Zero;
        ActuatorAllocationReport lastAllocationReport = actuatorManager.LastAllocationReport;

        string lastControlMode = "INIT";
        AdvancedDecisionReport lastDecisionReport = AdvancedDecisionReport.Empty;

        SimulationActuationResult ApplyControlGate(bool due, double dt, Action<SimulationActuationResult>? consume = null)
        {
            var result = cmdSrv.WithControlAuthority(authority =>
                runtimeScenarioController.WithAuthority(() => tasks.WithAuthority((taskRevision, hasTask) =>
                    runtimeWorldModel.WithRevision(worldRevision =>
            {
                var md = authority.ManualDrive;
                var manual = new DecisionCommand(
                    fx: md.Surge * manualLimits.MaxFxN, fy: md.Sway * manualLimits.MaxFyN,
                    fz: md.Heave * manualLimits.MaxFzN, tx: md.Roll * manualLimits.MaxTxNm,
                    ty: md.Pitch * manualLimits.MaxTyNm, tz: md.Yaw * manualLimits.MaxTzNm);
                if (invertRudder) manual = manual with { Tz = -manual.Tz };
                long nowTick = Stopwatch.GetTimestamp();
                DateTime nowUtc = DateTime.UtcNow;
                bool chainValid = false;
                if (automaticStepTarget is { } stepTarget && latestPerception.Evidence is { } currentEvidence)
                {
                    var liveVector = new StepRevisionVector(
                        AuthorityEpoch: authority.Epoch,
                        TaskRevision: taskRevision,
                        PlanRevision: Volatile.Read(ref planSequence),
                        WorldRevision: worldRevision,
                        EstimateRevision: currentEvidence.StateRevision,
                        ProfileDigest: activeVehicleContext.ProfileDigest);

                    var chainValidation = DecisionChainGuard.ValidateForActuation(
                        target: stepTarget,
                        current: liveVector,
                        evaluationUtc: nowUtc,
                        activeTaskCancelledOrMissing: !hasTask);
                    chainValid = chainValidation.IsAuthorized;
                }

                bool autoUsable = chainValid && hasTask && autoIntentTick > 0 && latestPerception.Evidence is { } latest &&
                    latest.TaskRevision == taskRevision && latest.WorldRevision == worldRevision &&
                    automaticCandidate is { } output && output.IntentTick == autoIntentTick &&
                    autoIntentPlan is { } plan && plan.CanSupport(latest, nowUtc, nowTick) &&
                    automaticEvidence is { } outputEvidence && outputEvidence.CanSupport(latest, nowUtc, nowTick) &&
                    analysisCache.Snapshot().CanSupport(latestPerception, nowUtc, nowTick);
                var gated = actuationGate.Tick(authority, controlState.Current, autoUsable ? automaticCandidate : null, manual,
                    nowTick, nowUtc, dt, due, taskRevision, worldRevision);
                consume?.Invoke(gated);
                return gated;
            }))));
            lastControlMode = result.Mode;
            lastDesiredCommand = result.Desired;
            lastLimitReport = result.LimitReport;
            lastLimitedCommand = result.LimitReport.Output;
            lastLimitFlags = result.LimitReport.Flags;
            lastForceBody = result.WrenchState.LinearForce;
            lastTorqueBody = result.WrenchState.AngularTorque;
            lastAllocationReport = result.AllocationReport;
            return result;
        }

        var runtimeScheduler = CreateRuntimeScheduler(config);

        runtimeScheduler.RegisterSync(
            RuntimeModuleKind.Analysis,
            "AdvancedAnalysis",
            RuntimeFrequencyProfile.FromHz(
                ReadSchedulerHz(config, "Runtime:Scheduler:AnalysisHz", 10.0),
                deadlineRatio: 0.80,
                maxCatchUpTicks: 0.0),
            _ =>
            {
                // Failure or a stale input must not leave the prior analysis authoritative.
                analysisCache.Invalidate();
                if (latestPerception.Frame is not { } frame || latestPerception.Evidence is not { } evidence ||
                    !evidence.IsFresh(DateTime.UtcNow, Stopwatch.GetTimestamp()))
                    return RuntimeModuleTickResult.Warn(latestPerception.Reason);

                var scheduledInsights = analysis.Analyze(frame);
                var scheduledReport = analysisImpl.LastReport;
                var advice = analysisImpl.LastOperationalContext.Advice;
                if (!PerceptionValidation.ValidAnalysis(scheduledInsights, scheduledReport, advice) ||
                    !evidence.IsFresh(DateTime.UtcNow, Stopwatch.GetTimestamp()))
                    return RuntimeModuleTickResult.Fail("INVALID_OR_EXPIRED_ANALYSIS");

                analysisCache.Update(scheduledInsights, scheduledReport, advice, evidence);

                return RuntimeModuleTickResult.Ok("ANALYSIS_UPDATED", producedOutput: true);
            });

        runtimeScheduler.RegisterSync(
            RuntimeModuleKind.TrajectoryGenerator,
            "RuntimePlanningHost",
            RuntimeFrequencyProfile.FromHz(
                ReadSchedulerHz(config, "Runtime:Scheduler:PlanningHz", 10.0),
                deadlineRatio: 0.80,
                maxCatchUpTicks: 0.0),
            _ =>
            {
                try
                {
                    if (latestPerception.Evidence is not { } input ||
                        !input.IsFresh(DateTime.UtcNow, Stopwatch.GetTimestamp()))
                    {
                        planningCache.SetError("PLANNING_INPUT_UNAVAILABLE");
                        return RuntimeModuleTickResult.Warn("PLANNING_INPUT_UNAVAILABLE");
                    }

                    var snapshot = planningHost.Tick(state, input.StateSampleUtc,
                        loopTask.HasActiveTask ? loopTask.Task : null, loopWorld) with
                    {
                        TaskRevision = loopTask.Revision,
                        Evidence = new RuntimePlanEvidence(input.StateRevision, input.StateSource,
                            input.StateSampleUtc, input.CapturedTick)
                    };

                    planningCache.Update(snapshot);
                    Interlocked.Increment(ref planSequence);

                    if (!snapshot.HasPlan)
                        return RuntimeModuleTickResult.Warn(snapshot.Summary);

                    return RuntimeModuleTickResult.Ok(
                        snapshot.Summary,
                        producedOutput: true);
                }
                catch (Exception ex)
                {
                    planningCache.SetError(ex.Message);

                    return RuntimeModuleTickResult.Fail(
                        $"PLANNING_ERROR:{ex.Message}");
                }
            });

        runtimeScheduler.RegisterSync(
            RuntimeModuleKind.Decision,
            "AdvancedDecisionIntent",
            RuntimeFrequencyProfile.FromHz(
                ReadSchedulerHz(config, "Runtime:Scheduler:DecisionHz", 10.0),
                deadlineRatio: 0.80,
                maxCatchUpTicks: 0.0),
            _ =>
            {
                var analysisSnapshot = analysisCache.Snapshot();
                autoIntentTick = 0;
                autoIntentEvidence = null;
                autoIntentPlan = null;
                var authority = cmdSrv.GetControlAuthority();
                var nowTick = Stopwatch.GetTimestamp();

                if (authority.EmergencyStop)
                {
                    var report = AdvancedDecisionReport.Empty with
                    {
                        Reason = "ESTOP_INTENT"
                    };

                    intentCache.Update(
                        new ControlIntent(
                            Kind: ControlIntentKind.EmergencyStop,
                            TargetPosition: state.Position,
                            TargetHeadingDeg: state.Orientation.YawDeg,
                            DesiredForwardSpeedMps: 0.0,
                            DesiredDepthMeters: state.Position.Z,
                            DesiredAltitudeMeters: 0.0,
                            HoldHeading: true,
                            HoldDepth: true,
                            AllowReverse: false,
                            RiskLevel: 1.0,
                            Reason: "ESTOP_INTENT"),
                        report,
                        DateTime.UtcNow);

                    lastControlMode = "ESTOP";
                    lastDecisionReport = report;

                    return RuntimeModuleTickResult.Ok("ESTOP_INTENT", producedOutput: true);
                }

                if (authority.ManualMode)
                {
                    var reason = !authority.Armed ? "DISARMED" :
                        SimulationActuationGate.Fresh(authority.HeartbeatTick, nowTick, heartbeatTimeoutMs) &&
                        SimulationActuationGate.Fresh(authority.ManualTick, nowTick, manualCommandTimeoutMs)
                            ? "MANUAL_DIRECT" : "MANUAL_HOLD";

                    var report = AdvancedDecisionReport.Empty with
                    {
                        Reason = reason
                    };

                    intentCache.Update(
                        new ControlIntent(
                            Kind: ControlIntentKind.Manual,
                            TargetPosition: state.Position,
                            TargetHeadingDeg: state.Orientation.YawDeg,
                            DesiredForwardSpeedMps: 0.0,
                            DesiredDepthMeters: state.Position.Z,
                            DesiredAltitudeMeters: 0.0,
                            HoldHeading: true,
                            HoldDepth: true,
                            AllowReverse: true,
                            RiskLevel: 0.0,
                            Reason: reason),
                        report,
                        DateTime.UtcNow);

                    lastControlMode = authority.Armed ? "MANUAL" : "DISARMED";
                    lastDecisionReport = report;

                    return RuntimeModuleTickResult.Ok(reason, producedOutput: true);
                }

                if (!authority.Armed)
                {
                    var report = AdvancedDecisionReport.Empty with
                    {
                        Reason = "DISARMED"
                    };

                    intentCache.Update(
                        ControlIntent.Idle,
                        report,
                        DateTime.UtcNow);

                    lastControlMode = "DISARMED";
                    lastDecisionReport = report;

                    return RuntimeModuleTickResult.Ok("DISARMED_INTENT", producedOutput: true);
                }

                if (!analysisSnapshot.CanSupport(latestPerception, DateTime.UtcNow, nowTick))
                {
                    var report = AdvancedDecisionReport.Empty with { Reason = "ANALYSIS_UNAVAILABLE" };
                    intentCache.Update(ControlIntent.Idle, report, DateTime.UtcNow);
                    lastDecisionReport = report;
                    return RuntimeModuleTickResult.Warn("ANALYSIS_UNAVAILABLE");
                }

                var insights = analysisSnapshot.Insights;
                if (analysisSnapshot.Evidence is not { } taskEvidence ||
                    latestPerception.Evidence is not { } currentEvidence)
                    return RuntimeModuleTickResult.Warn("TASK_EVIDENCE_UNAVAILABLE");

                var (updated, taskSnapshot) = runtimeScenarioController.WithAuthority(() =>
                {
                    if (runtimeWorldModel.Capture().Revision != loopWorld.Revision)
                        return (false, tasks.Snapshot());
                    var ok = tasks.TryUpdate(taskEvidence.TaskRevision, insights, state, out var snapshot);
                    return (ok, snapshot);
                });
                if (!updated || !taskSnapshot.HasActiveTask || taskSnapshot.Revision != taskEvidence.TaskRevision ||
                    taskSnapshot.Revision != loopTask.Revision || taskEvidence.WorldRevision != loopWorld.Revision)
                {
                    lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = "TASK_AUTHORITY_UNAVAILABLE" };
                    intentCache.Update(ControlIntent.Idle, lastDecisionReport, DateTime.UtcNow);
                    return RuntimeModuleTickResult.Warn("TASK_AUTHORITY_UNAVAILABLE");
                }

                if (decision is AdvancedDecision advancedDecision)
                {
                    if (enforceMissionObservability &&
                        activeVehicleContext.Profile is { } activeProfile &&
                        runtimeTelemetryRuntime is not null &&
                        runtimeTelemetryRuntime.Pipeline.StateStore.AcceptedUpdateCount > 0)
                    {
                        var objectiveKind = taskSnapshot.Task?.Name?.Contains("depth", StringComparison.OrdinalIgnoreCase) == true
                            ? MissionObjectiveKind.DepthHold
                            : MissionObjectiveKind.GlobalWaypoint;
                        var obsDecision = MissionObservabilityGate.Evaluate(
                            MissionObservabilityRequirement.ForObjective(objectiveKind),
                            activeProfile,
                            runtimeTelemetryRuntime.Pipeline.StateStore.Current,
                            DateTime.UtcNow);
                        if (!obsDecision.IsAuthorized)
                        {
                            lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = obsDecision.Summary };
                            intentCache.Update(ControlIntent.Idle, lastDecisionReport, DateTime.UtcNow);
                            return RuntimeModuleTickResult.Warn(obsDecision.Summary);
                        }
                    }

                    var taskForDecision = taskSnapshot.Task;
                    // Geometry and decision consume the exact same plan and world revision.
                    var planningSnapshot = planningCache.SnapshotFor(currentEvidence, DateTime.UtcNow, nowTick);
                    if (!planningSnapshot.HasPlan || !planningSnapshot.IsValid)
                    {
                        lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = "PLAN_EVIDENCE_UNAVAILABLE" };
                        intentCache.Update(ControlIntent.Idle, lastDecisionReport, DateTime.UtcNow);
                        return RuntimeModuleTickResult.Warn("PLAN_EVIDENCE_UNAVAILABLE");
                    }
                    var geometrySnapshot = UpdateScenarioGeometrySnapshot(geometryAuthority, planningSnapshot,
                        loopTask, loopWorld, state, loopState.TickIndex);

                    var planningRiskScore = ComputePlanningRiskScore(planningSnapshot);
                    var finalRiskScore = ComputeWorldAwareRiskScore(
                        planningSnapshot,
                        geometrySnapshot);

                    var hardBlocked = IsWorldAwareHardBlocked(
                        planningSnapshot,
                        geometrySnapshot,
                        finalRiskScore);

                    var softBlocked = IsWorldAwareSoftBlocked(
                        planningSnapshot,
                        geometrySnapshot,
                        finalRiskScore);

                    var geometryHardBlocked =
                        geometrySnapshot.CollisionCandidate ||
                        geometrySnapshot.HardBlocked;

                    var worldAwareAdvice = BuildWorldAwareDecisionAdvice(
                        analysisSnapshot.Advice,
                        planningSnapshot,
                        geometrySnapshot);

                    advancedDecision.UpdateAdvice(worldAwareAdvice);

                    /*
                     * Hard blocked / collision candidate plan veya geometry target olarak Decision'a verilmez.
                     *
                     * Ek kural:
                     * Scenario reach_wp gÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â¶revlerinde local-detour, gerÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â§ek waypoint hedefini ezemez.
                     * Gate/slalom bÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â¶lgesinde planner'ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚ÂÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â±n local-detour ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â¼retmesi aracÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚ÂÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â± kapÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚ÂÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â± koridorundan
                     * ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â§ÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚ÂÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â±karÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚ÂÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â±p duba dibine sÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â¼rÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â¼kleyebiliyor.
                     */
                    if (ShouldBindPlanLookAheadToDecision(
                            taskForDecision,
                            planningSnapshot,
                            geometrySnapshot,
                            finalRiskScore,
                            hardBlocked,
                            softBlocked))
                    {
                        var lookAhead = planningSnapshot.Trajectory.LookAheadPoint!;

                        var plannedTask = new TaskDefinition(
                            taskForDecision!.Name,
                            lookAhead.Position)
                        {
                            HoldOnArrive = false,
                            WaitSecondsPerPoint = taskForDecision.WaitSecondsPerPoint,
                            Loop = taskForDecision.Loop,
                            CompletionAuthority = taskForDecision.CompletionAuthority,
                            ExternalOwnerId = taskForDecision.ExternalOwnerId,
                            ExternalObjectiveId = taskForDecision.ExternalObjectiveId
                        };

                        taskForDecision = plannedTask;
                    }

                    var intent = advancedDecision.DecideIntent(
                        insights,
                        taskForDecision,
                        state,
                        currentDtSeconds);

                    if (geometryHardBlocked)
                    {
                        intent = BuildGeometryEscapeIntent(
                            state,
                            geometrySnapshot,
                            finalRiskScore,
                            planningRiskScore,
                            planningSnapshot,
                            controlModule.CapabilityProfile);
                    }
                    else if (hardBlocked)
                    {
                        intent = new ControlIntent(
                            Kind: ControlIntentKind.HoldPosition,
                            TargetPosition: state.Position,
                            TargetHeadingDeg: state.Orientation.YawDeg,
                            DesiredForwardSpeedMps: 0.0,
                            DesiredDepthMeters: state.Position.Z,
                            DesiredAltitudeMeters: 0.0,
                            HoldHeading: true,
                            HoldDepth: true,
                            AllowReverse: false,
                            RiskLevel: 1.0,
                            Reason:
                                $"PLAN_HARD_COLLISION_GUARD " +
                                $"planRisk={planningRiskScore:F2} " +
                                $"finalRisk={finalRiskScore:F2} " +
                                $"geomRisk={geometrySnapshot.RiskScore:F2} " +
                                $"geom={geometrySnapshot.Summary} " +
                                $"plan={planningSnapshot.Summary} " +
                                $"local={planningSnapshot.LocalPath.Summary} " +
                                $"traj={planningSnapshot.Trajectory.Summary}");
                    }
                    else if (ShouldBindPlanReferenceToIntent(
                                 taskForDecision,
                                 planningSnapshot,
                                 geometrySnapshot,
                                 finalRiskScore,
                                 hardBlocked,
                                 softBlocked))
                    {
                        var reference = planningSnapshot.Trajectory.ToControlReference(intent.TargetPosition);

                        var referenceRisk = Math.Max(reference.RiskScore, finalRiskScore);

                        var desiredSpeed = reference.RequiresSlowMode || softBlocked
                            ? Math.Min(intent.DesiredForwardSpeedMps, reference.DesiredSpeedMps)
                            : reference.DesiredSpeedMps;

                        if (finalRiskScore >= 0.85)
                            desiredSpeed = Math.Min(desiredSpeed, 0.12);
                        else if (finalRiskScore >= 0.70)
                            desiredSpeed = Math.Min(desiredSpeed, 0.28);
                        else if (finalRiskScore >= 0.50)
                            desiredSpeed = Math.Min(desiredSpeed, 0.45);

                        intent = intent with
                        {
                            TargetPosition = reference.TargetPosition,
                            TargetHeadingDeg = reference.TargetHeadingDeg,
                            DesiredForwardSpeedMps = desiredSpeed,
                            RiskLevel = Math.Max(intent.RiskLevel, referenceRisk),
                            Reason =
                                $"{intent.Reason}|PLAN:{planningSnapshot.Trajectory.Summary}" +
                                $"|REF:{reference.Reason}" +
                                $"|PLAN_RISK:{planningRiskScore:F2}" +
                                $"|GEOM_RISK:{geometrySnapshot.RiskScore:F2}" +
                                $"|FINAL_RISK:{finalRiskScore:F2}" +
                                $"|SOFT_BLOCK:{softBlocked}" +
                                $"|GEOM:{geometrySnapshot.Summary}"
                        };
                    }
                    else if (planningSnapshot.HasPlan &&
                             planningSnapshot.IsValid &&
                             planningSnapshot.AgeMs <= 500.0 &&
                             planningSnapshot.Trajectory.LookAheadPoint is not null)
                    {
                        /*
                         * Plan var ama referans bind edilmedi.
                         * Bu ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â¶zellikle scenario reach_wp + local-detour durumunda bilinÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â§li yapÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚ÂÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â±lÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚ÂÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â±r.
                         * Planner hedefi ezemez; sadece risk/speed bilgisini intent'e iÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚Â¦ÃƒÆ’Ã¢â‚¬Â¦Ãƒâ€šÃ‚Â¸leriz.
                         */
                        var desiredSpeed = intent.DesiredForwardSpeedMps;

                        if (finalRiskScore >= 0.85)
                            desiredSpeed = Math.Min(desiredSpeed, 0.12);
                        else if (finalRiskScore >= 0.70)
                            desiredSpeed = Math.Min(desiredSpeed, 0.28);
                        else if (finalRiskScore >= 0.50)
                            desiredSpeed = Math.Min(desiredSpeed, 0.45);

                        /*
                         * Soft risk var ama hard collision yoksa aracÃƒÆ’Ã†â€™ÃƒÂ¢Ã¢â€šÂ¬Ã‚ÂÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â± tamamen ÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â¶ldÃƒÆ’Ã†â€™Ãƒâ€ Ã¢â‚¬â„¢ÃƒÆ’Ã¢â‚¬Å¡Ãƒâ€šÃ‚Â¼rme.
                         */
                        if (!hardBlocked &&
                            finalRiskScore < 0.85 &&
                            desiredSpeed > 0.0)
                        {
                            desiredSpeed = Math.Max(desiredSpeed, 0.18);
                        }

                        intent = intent with
                        {
                            DesiredForwardSpeedMps = desiredSpeed,
                            RiskLevel = Math.Max(intent.RiskLevel, finalRiskScore),
                            Reason =
                                $"{intent.Reason}" +
                                $"|PLAN_REFERENCE_REJECTED_KEEP_TASK_TARGET" +
                                $"|PLAN:{planningSnapshot.Trajectory.Summary}" +
                                $"|LOOKAHEAD:{planningSnapshot.Trajectory.LookAheadPoint.Id}" +
                                $"|PLAN_RISK:{planningRiskScore:F2}" +
                                $"|GEOM_RISK:{geometrySnapshot.RiskScore:F2}" +
                                $"|FINAL_RISK:{finalRiskScore:F2}" +
                                $"|SOFT_BLOCK:{softBlocked}" +
                                $"|GEOM:{geometrySnapshot.Summary}"
                        };
                    }
                    else
                    {
                        intent = intent with
                        {
                            RiskLevel = Math.Max(intent.RiskLevel, finalRiskScore),
                            Reason =
                                $"{intent.Reason}" +
                                $"|NO_VALID_PLAN_RISK:{planningRiskScore:F2}" +
                                $"|GEOM_RISK:{geometrySnapshot.RiskScore:F2}" +
                                $"|FINAL_RISK:{finalRiskScore:F2}" +
                                $"|GEOM:{geometrySnapshot.Summary}"
                        };
                    }

                    var report = advancedDecision.LastDecisionReport;
                    if (!PerceptionValidation.ValidIntent(intent) ||
                        !analysisSnapshot.CanSupport(latestPerception, DateTime.UtcNow, Stopwatch.GetTimestamp()) ||
                        !planningSnapshot.CanSupport(currentEvidence, DateTime.UtcNow, Stopwatch.GetTimestamp()))
                    {
                        lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = "INVALID_OR_EXPIRED_INTENT" };
                        intentCache.Update(ControlIntent.Idle, lastDecisionReport, DateTime.UtcNow);
                        return RuntimeModuleTickResult.Fail("INVALID_OR_EXPIRED_INTENT");
                    }

                    intentCache.Update(
                        intent,
                        report,
                        DateTime.UtcNow);

                    autoIntentEpoch = authority.Epoch;
                    autoIntentTick = nowTick;
                    autoIntentEvidence = analysisSnapshot.Evidence;
                    autoIntentPlan = planningSnapshot;

                    lastControlMode = "AUTO";
                    lastDecisionReport = report;

                    return RuntimeModuleTickResult.Ok(
                        hardBlocked
                            ? "INTENT_WORLD_GEOMETRY_GUARD"
                            : "INTENT_UPDATED_WITH_WORLD_GEOMETRY",
                        producedOutput: true);
                }

                var fallbackReport = AdvancedDecisionReport.Empty with
                {
                    Reason = "DECISION_MODULE_HAS_NO_INTENT_API"
                };

                intentCache.Update(
                    ControlIntent.Idle,
                    fallbackReport,
                    DateTime.UtcNow);

                lastControlMode = "AUTO";
                lastDecisionReport = fallbackReport;

                return RuntimeModuleTickResult.Warn("DECISION_MODULE_HAS_NO_INTENT_API");
            });

        runtimeScheduler.RegisterSync(
            RuntimeModuleKind.Control,
            "PlatformControl",
            RuntimeFrequencyProfile.FromHz(
                ReadSchedulerHz(config, "Runtime:Scheduler:ControlHz", 50.0),
                deadlineRatio: 0.80,
                maxCatchUpTicks: 0.0),
            context =>
            {
                automaticCandidate = null;
                automaticEvidence = null;
                automaticStepTarget = null;
                var authority = cmdSrv.GetControlAuthority();
                if (authority.ManualMode || authority.EmergencyStop || !authority.Armed)
                    return RuntimeModuleTickResult.Ok("CONTROL_NOT_AUTHORIZED");

                var taskSnapshot = tasks.Snapshot();
                var intentSnapshot = intentCache.Snapshot();
                long nowTick = Stopwatch.GetTimestamp();
                var nowUtc = DateTime.UtcNow;
                if (!taskSnapshot.HasActiveTask || !intentSnapshot.HasValue || !PerceptionValidation.ValidIntent(intentSnapshot.Intent) ||
                    autoIntentEvidence is not { } evidence || evidence.TaskRevision != taskSnapshot.Revision || latestPerception.Evidence is not { } latest ||
                    !evidence.CanSupport(latest, nowUtc, nowTick) ||
                    autoIntentPlan is not { } plan || !plan.CanSupport(latest, nowUtc, nowTick) ||
                    autoIntentEpoch != authority.Epoch ||
                    !SimulationActuationGate.Fresh(autoIntentTick, nowTick, SimulationActuationGate.MaxControlAgeMs) ||
                    !double.IsFinite(context.DtSeconds) || context.DtSeconds <= 0 || context.DtSeconds > 0.25)
                    return RuntimeModuleTickResult.Warn("CONTROL_INTENT_UNAVAILABLE");

                controlModule.SetCapabilityProfile(controlCapability);
                var controlOutput = controlModule.Update(intentSnapshot.Intent, state, context.DtSeconds);
                automaticCandidate = new AutomaticControlCandidate(
                    controlOutput.Command, authority.Epoch, autoIntentTick, nowTick, evidence.TaskRevision, evidence.WorldRevision);
                automaticEvidence = evidence;
                var stepSeq = Interlocked.Increment(ref autoStepSequence);
                automaticStepTarget = new DecisionStepTarget(
                    TargetId: $"rt-step-{stepSeq}",
                    ProducedUnder: new StepRevisionVector(
                        AuthorityEpoch: authority.Epoch,
                        TaskRevision: evidence.TaskRevision,
                        PlanRevision: Volatile.Read(ref planSequence),
                        WorldRevision: evidence.WorldRevision,
                        EstimateRevision: latest.StateRevision,
                        ProfileDigest: activeVehicleContext.ProfileDigest),
                    ProducedUtc: nowUtc,
                    ExpiresUtc: nowUtc.AddMilliseconds(SimulationActuationGate.MaxControlAgeMs),
                    Command: controlOutput.Command,
                    IsCancelled: false);

                return RuntimeModuleTickResult.Ok("CONTROL_OUTPUT_UPDATED", producedOutput: true);
            });

        runtimeScheduler.RegisterSync(
            RuntimeModuleKind.ActuatorCommand,
            "ActuatorCommand",
            RuntimeFrequencyProfile.FromHz(
                ReadSchedulerHz(config, "Runtime:Scheduler:ActuatorCommandHz", 100.0),
                deadlineRatio: 0.80,
                maxCatchUpTicks: 0.0),
            context =>
            {
                var result = ApplyControlGate(true, Math.Max(actualLoopDt, context.DtSeconds));
                return RuntimeModuleTickResult.Ok(result.Reason, producedOutput: true);
            });

        runtimeScheduler.RegisterSync(
            RuntimeModuleKind.Heartbeat,
            "HeartbeatDiagnostics",
            RuntimeFrequencyProfile.FromHz(
                ReadSchedulerHz(config, "Runtime:Scheduler:HeartbeatHz", 1.0),
                deadlineRatio: 0.80,
                maxCatchUpTicks: 0.0),
            _ =>
            {
                EmitSchedulerSnapshot(
                    runtimeScheduler.Snapshot(),
                    runtime.LogVerbose);
                if (cognition is not null)
                    EmitCognitionDiagnostics(cognition.Snapshot());

                return RuntimeModuleTickResult.Ok("HEARTBEAT_DIAGNOSTICS");
            });

        ct.ThrowIfCancellationRequested();
        Console.WriteLine($"Hydronom runtime started. Frames on {sourceType}, Commands on {cmdHost}:{cmdPort}.");
        while (!ct.IsCancellationRequested)
        {
            long loopStartTicks = Stopwatch.GetTimestamp();
            actualLoopDt = previousLoopStart == 0 ? tickMs / 1000.0 :
                StopwatchTicksToSeconds(loopStartTicks - previousLoopStart);
            previousLoopStart = loopStartTicks;

            if (loopState.NextLoopTicks == 0)
                loopState.NextLoopTicks = loopStartTicks + loopState.PeriodTicks;

            if (loopState.TickIndex == 0)
            {
                currentDtSeconds = tickMs / 1000.0;
            }
            else
            {
                currentDtSeconds = StopwatchTicksToSeconds(loopStartTicks - (loopState.NextLoopTicks - loopState.PeriodTicks));
                currentDtSeconds = NormalizeLoopDt(currentDtSeconds, tickMs);
            }

            bool externalApplied = TryApplyExternalPose(
                frameSource,
                runtime,
                externalPoseOptions,
                ref externalPoseState,
                controlState,
                loopState.TickIndex
            );
            state = controlState.Current.State;

            // Scenario publication is atomic with respect to task/world reads.
            (loopTask, loopWorld) = runtimeScenarioController.WithAuthority(() => (tasks.Snapshot(), runtimeWorldModel.Capture()));
            latestPerception = BuildRuntimeFrame(
                frameSource, controlState.Current, loopTask, loopWorld,
                runtime.DevMode, runtime.LogVerbose, externalApplied);

            if (latestPerception.Evidence is null)
            {
                analysisCache.Invalidate();
                autoIntentTick = 0;
                autoIntentEvidence = null;
                autoIntentPlan = null;
                automaticCandidate = null;
                automaticEvidence = null;
            }

            await runtimeScheduler.TickDueAsync(ct);
            // A revoked lease or stopped model cannot keep applying the last cached wrench
            // just because the next actuator scheduler slot is not due yet.
            ApplyControlGate(false, actualLoopDt);

            var analysisSnapshot = analysisCache.Snapshot();

            bool analysisUsable = analysisSnapshot.CanSupport(latestPerception, DateTime.UtcNow, Stopwatch.GetTimestamp());
            var insights = analysisUsable ? analysisSnapshot.Insights : new Insights(true, 0, 0);
            var analysisReport = analysisUsable ? analysisSnapshot.Report : AdvancedAnalysisReport.Empty;

            var intentSnapshotForDiagnostics = intentCache.Snapshot();

            var decisionReport = intentSnapshotForDiagnostics.HasValue
                ? intentSnapshotForDiagnostics.DecisionReport
                : lastDecisionReport;

            var planningSnapshotForDiagnostics = planningCache.Snapshot();
            var planningTelemetry = RuntimePlanningTelemetrySnapshot.FromPlanningSnapshot(
                planningSnapshotForDiagnostics);

            LogTaskChangeIfNeeded(tasks, ref loopState);

            var targetTelemetry = BuildTargetTelemetrySnapshot(tasks, state);

            var diagnostics = new RuntimeDiagnosticsSnapshot(
                ControlMode: lastControlMode,
                TargetTelemetry: targetTelemetry,
                PlanningTelemetry: planningTelemetry,
                AnalysisReport: analysisReport,
                DecisionReport: decisionReport,
                LimitReport: lastLimitReport,
                AllocationReport: lastAllocationReport,
                LimitFlags: lastLimitFlags
            );

            if (ShouldEmitLoopLog(runtime, loopState.TickIndex))
            {
                EmitLoopDiagnostics(
                    runtime,
                    diagnostics,
                    state,
                    insights,
                    lastDesiredCommand,
                    lastLimitedCommand
                );
            }

            bool syntheticIntegrated = false;
            // The final model wrench and physics commit share the same authority transaction.
            ApplyControlGate(false, actualLoopDt, gated =>
            {
                var candidate = IntegrateSyntheticStateIfNeeded(
                    state, gated.WrenchState.LinearForce, gated.WrenchState.AngularTorque,
                    currentDtSeconds, physics, world, runtime, externalApplied,
                    ref loopState, out syntheticIntegrated);
                if (syntheticIntegrated)
                    controlState.CommitSynthetic(candidate, DateTime.UtcNow);
            });

            var committed = controlState.Current;
            state = committed.State;
            bool movementAvailable = externalApplied || syntheticIntegrated;

            // Judge against post-physics pose and the current scenario world, not the pre-step guard.
            runtimeScenarioController.WithAuthority(() =>
            {
                var guard = UpdateScenarioGeometrySnapshot(geometryAuthority, RuntimePlanningSnapshot.Empty,
                    tasks.Snapshot(), runtimeWorldModel.Capture(), state, loopState.TickIndex);
                TickScenarioRuntimeWithGeometryGuard(runtimeScenarioController, state, loopState.TickIndex, guard);
                if (syntheticIntegrated && cognition is not null)
                    cognition.TryOffer(committed, activeVehicleContext.HasProfile ? activeVehicleContext.ProfileId : null,
                        tasks.Revision, runtimeWorldModel.Capture().Revision, DateTime.UtcNow);
            });

            await TryPublishOpsTelemetryFramesAsync(
                tcpFrameSource,
                runtimeScenarioController,
                actuatorManager,
                committed,
                loopState.TickIndex,
                movementAvailable,
                ct
            );

            await TryTickRuntimeTelemetryPipelineAsync(
                runtimeTelemetryRuntime,
                runtime,
                syntheticIntegrated ? committed : null,
                loopState.TickIndex,
                ct
            );

            EmitVerboseModuleReports(runtime, state, diagnostics);

            if (analysisUsable && latestPerception.Frame is { } frameToUse)
                feedback.Record(new FeedbackRecord(
                timestampUtc: DateTime.UtcNow,
                frame: frameToUse,
                insights: insights,
                command: lastLimitedCommand,
                state: state,
                forceBody: lastForceBody,
                torqueBody: lastTorqueBody
            ));

            loopState.TickIndex++;

            EmitHeartbeat(
                runtime,
                loopState.TickIndex,
                tickMs,
                currentDtSeconds,
                state,
                cmdSrv,
                actuatorManager,
                diagnostics,
                ComputeFrameAgeMs(frameSource)
            );

            loopState.PeriodTicks = ComputePeriodTicks(tickMs);
            loopState.NextLoopTicks += loopState.PeriodTicks;

            long nowTicks = Stopwatch.GetTimestamp();
            if (loopState.NextLoopTicks <= nowTicks)
            {
                long lagTicks = nowTicks - loopState.NextLoopTicks;
                long missedPeriods = Math.Max(1L, lagTicks / loopState.PeriodTicks + 1L);
                loopState.NextLoopTicks += missedPeriods * loopState.PeriodTicks;

                int elapsedMsNow = (int)StopwatchTicksToMs(nowTicks - loopStartTicks);
                if (elapsedMsNow > tickMs + 5)
                    Console.WriteLine($"[WARN] Loop overrun: elapsed={elapsedMsNow}ms (tick={tickMs}ms)");
            }

            await HybridWaitUntilAsync(loopState.NextLoopTicks, ct);
        }
    }

        private static bool ShouldBindPlanLookAheadToDecision(
        TaskDefinition? task,
        RuntimePlanningSnapshot planningSnapshot,
        RuntimeScenarioGeometrySnapshot geometrySnapshot,
        double finalRiskScore,
        bool hardBlocked,
        bool softBlocked)
    {
        if (hardBlocked)
            return false;

        if (task is null)
            return false;

        if (!planningSnapshot.HasPlan ||
            !planningSnapshot.IsValid ||
            planningSnapshot.AgeMs > 500.0 ||
            planningSnapshot.Trajectory.LookAheadPoint is null)
        {
            return false;
        }

        /*
         * Kritik düzeltme:
         *
         * Scenario completion hâlâ gerçek task/wp üzerinden yapılır.
         * Fakat Decision katmanı, güvenli kontrol hedefi olarak planner lookahead/local-detour
         * noktasını kullanabilmelidir.
         *
         * Eski davranış reach_wp + local-detour durumunda planı reddediyordu.
         * Bu yüzden planner obstacle-bypass üretse bile araç WP'ye düz bakıyor,
         * yaw komutu sıfıra yakın kalıyor ve duba dibine akıyordu.
         *
         * Burada task hedefini kalıcı olarak değiştirmiyoruz; sadece Decision için
         * geçici takip hedefini planner lookahead noktasına bağlıyoruz.
         */
        return true;
    }

        private static bool ShouldBindPlanReferenceToIntent(
        TaskDefinition? task,
        RuntimePlanningSnapshot planningSnapshot,
        RuntimeScenarioGeometrySnapshot geometrySnapshot,
        double finalRiskScore,
        bool hardBlocked,
        bool softBlocked)
    {
        if (hardBlocked)
            return false;

        if (task is null)
            return false;

        if (!planningSnapshot.HasPlan ||
            !planningSnapshot.IsValid ||
            planningSnapshot.AgeMs > 500.0 ||
            planningSnapshot.Trajectory.LookAheadPoint is null)
        {
            return false;
        }

        /*
         * Kritik düzeltme:
         *
         * ControlIntent, geçerli trajectory reference'ını takip etmelidir.
         * Mission/scenario ilerleme kararı yine RuntimeScenarioController ve gerçek
         * objective/wp hedefi tarafından verilir.
         *
         * Yani local-detour görev hedefini ezmez; sadece aracı güvenli ara noktadan
         * geçirerek asıl waypoint'e ulaştırır.
         */
        return true;
    }

    private static bool IsExternalReachWaypointTask(TaskDefinition? task)
    {
        if (task is null)
            return false;

        if (!task.IsExternallyCompleted)
            return false;

        if (!string.IsNullOrWhiteSpace(task.ExternalObjectiveId) &&
            task.ExternalObjectiveId.Contains("reach_wp", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(task.Name) &&
            task.Name.Contains("reach_wp", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool IsLocalDetourLookAhead(RuntimePlanningSnapshot planningSnapshot)
    {
        var id = planningSnapshot.Trajectory.LookAheadPoint?.Id;

        if (string.IsNullOrWhiteSpace(id))
            return false;

        return id.Contains("local-detour", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("detour", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("avoid", StringComparison.OrdinalIgnoreCase);
    }
}

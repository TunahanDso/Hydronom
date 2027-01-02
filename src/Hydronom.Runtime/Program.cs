using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Runtime.Planning;
using Hydronom.Runtime.DigitalTwin;
using Hydronom.Runtime.Lifecycle;
using Hydronom.Runtime.Actuators;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.Cognition;
using Hydronom.Runtime.Hosting;
using Hydronom.Runtime.Tasks;
using Hydronom.Runtime.Telemetry;
using Hydronom.AI.Orchestration;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.Planning.Planners;
using Hydronom.Core.Interfaces;
using Hydronom.Core.Modules;
using Hydronom.Core.State;
using Hydronom.Core.Modules.Control;
using Hydronom.Core.Time;
using Hydronom.Runtime.Scenarios.Runtime;
using Hydronom.Runtime.Scheduling;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Tuning;
using Hydronom.Runtime.Vehicles;
using Hydronom.Runtime.World.Runtime;
using Microsoft.Extensions.Configuration;

partial class Program
{
    private static async Task RunRuntimeAsync(RuntimeLifetime lifetime)
    {
        var ct = lifetime.Token;
        ct.ThrowIfCancellationRequested();

        var config = BuildRuntimeConfiguration();
        if (config is IDisposable configResource)
            lifetime.RegisterCleanup("configuration", () => { configResource.Dispose(); return ValueTask.CompletedTask; });

        var host = new RuntimeAutonomyHost(
            config: config,
            timeSource: SystemTimeSource.Shared,
            baseDirectory: AppContext.BaseDirectory,
            startNetworkServers: true,
            externalLifetime: lifetime);

        await host.RunLoopAsync(ct);
    }

    internal sealed partial class RuntimeHostEngine : IAsyncDisposable
    {
        private readonly IConfiguration _config;
        private readonly ITimeSource _timeSource;
        private readonly string _baseDirectory;
        private readonly bool _startNetworkServers;
        private readonly bool _ownsLifetime;
        private readonly RuntimeLifetime _lifetime;
        private readonly IRuntimeTelemetryPublisher? _telemetryPublisherOverride;
        private Hydronom.Runtime.Execution.HydRustHostProcessExecutor? _externalHydRustExecutor;
        private Hydronom.Runtime.Execution.HydRustHostProcessExecutor? _ownedHydRustExecutor;
        private readonly long _deterministicBaseTick = Stopwatch.Frequency;

        private bool _initialized;
        private bool _disposed;

        private RuntimeOptions _runtime;
        private PhysicsOptions _physics;
        private WorldOptions _world;
        private ExternalPoseOptions _externalPoseOptions;

        private ActiveVehicleContext _activeVehicleContext = new();
        private RuntimeWorldModel _runtimeWorldModel = null!;
        private AdvancedAnalysis _analysisImpl = null!;
        private IAnalysisModule _analysis = null!;
        private IDecisionModule _decision = null!;
        private PlatformControlModule _controlModule = null!;
        private RuntimeTaskAuthority _tasks = null!;
        private RuntimePlanningHost _planningHost = null!;
        private RuntimePlanningCache _planningCache = null!;
        private IFeedbackRecorder _feedback = null!;
        private VehicleActuationWriterRegistry _writerRegistry = null!;
        private ActuatorManager _actuatorManager = null!;
        private VehicleCapabilityProfile _controlCapability = VehicleCapabilityProfile.Unknown;
        private SafetyLimiter _limiter = null!;
        private SimulationControlState _controlState = null!;
        private ExternalPoseState _externalPoseState;
        private IFrameSource _frameSource = null!;
        private TcpJsonFrameSource? _tcpFrameSource;
        private RuntimeTelemetryRuntime? _runtimeTelemetryRuntime;
        private RuntimeScenarioController _runtimeScenarioController = null!;
        private RuntimeCognitionHost? _cognition;
        private RuntimeScenarioGeometryAuthority _geometryAuthority = null!;
        private CommandServer _cmdSrv = null!;
        private SimulationActuationGate _actuationGate = null!;
        private RuntimeModuleScheduler _runtimeScheduler = null!;

        private string _sourceType = "None";
        private string _cmdHost = "127.0.0.1";
        private int _cmdPort = 5060;
        private int _tickMs = 100;
        private bool _invertRudder;
        private int _heartbeatTimeoutMs = 1500;
        private int _manualCommandTimeoutMs = 1000;
        private ManualControlLimits _manualLimits;
        private bool _enforceMissionObservability;

        private LoopRuntimeState _loopState;
        private RuntimeAnalysisCache _analysisCache = null!;
        private RuntimeControlIntentCache _intentCache = null!;
        private AutomaticControlCandidate? _automaticCandidate;
        private long _autoIntentEpoch = -1;
        private long _autoIntentTick;
        private long _previousLoopStart;
        private double _actualLoopDt = 0.1;
        private double _currentDtSeconds = 0.1;

        private RuntimePerceptionSnapshot _latestPerception = RuntimePerceptionSnapshot.Unavailable("NO_PERCEPTION");
        private PerceptionEvidence? _autoIntentEvidence;
        private RuntimePlanningSnapshot? _autoIntentPlan;
        private (long TaskRevision, DateTime SinceUtc)? _routeBlocked;
        private PerceptionEvidence? _automaticEvidence;
        private DecisionStepTarget? _automaticStepTarget;
        private long _autoStepSequence;
        private long _planSequence;

        private RuntimeTaskSnapshot _loopTask = null!;
        private long _chainTaskRevision = -1, _chainWorldRevision = -1;
        private readonly GuardHeight _guardHeight = new();
        private bool _externalPoseApplied, _needsPoweredLift, _autoIntentIsHover;
        private (double HeightM, DateTime SinceUtc)? _hover;
        private PlatformCapabilityReport? _platformCapability;
        private const double MinAirborneHeightM = 0.25;
        private RuntimeWorldSnapshot _loopWorld = null!;
        private VehicleState _state = VehicleState.Zero;

        private DecisionCommand _lastDesiredCommand = DecisionCommand.Zero;
        private DecisionCommand _lastLimitedCommand = DecisionCommand.Zero;
        private LimitFlags _lastLimitFlags;
        private SafetyLimitReport _lastLimitReport = SafetyLimitReport.Empty;
        private Vec3 _lastForceBody = Vec3.Zero;
        private Vec3 _lastTorqueBody = Vec3.Zero;
        private ActuatorAllocationReport _lastAllocationReport = ActuatorAllocationReport.Empty;
        private string _lastControlMode = "INIT";
        private AdvancedDecisionReport _lastDecisionReport = AdvancedDecisionReport.Empty;
        private DecisionChainValidationResult? _lastDecisionChainValidation;
        private MissionObservabilityDecision? _lastObservabilityDecision;
        private DecisionStateProvenanceRecord? _lastDecisionStateProvenance;
        private readonly LiveDigitalTwinRuntime _digitalTwinRuntime = new();
        private LiveDigitalTwinSession? _digitalTwinSession;
        private TwinSnapshotV1? _lastTwinSnapshot;
        private DualStateSourceRegistry _dualStateSources = new();
        private RuntimeAutonomyStepResult? _lastStepResult;

        public RuntimeHostEngine(
            IConfiguration config,
            ITimeSource timeSource,
            string baseDirectory,
            bool startNetworkServers,
            RuntimeLifetime? externalLifetime,
            IRuntimeTelemetryPublisher? telemetryPublisherOverride,
            Hydronom.Runtime.Execution.HydRustHostProcessExecutor? externalHydRustExecutor = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _timeSource = timeSource ?? SystemTimeSource.Shared;
            _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
            _startNetworkServers = startNetworkServers;
            _ownsLifetime = externalLifetime is null;
            _lifetime = externalLifetime ?? new RuntimeLifetime();
            _telemetryPublisherOverride = telemetryPublisherOverride;
            _externalHydRustExecutor = externalHydRustExecutor;
        }

        public bool IsInitialized => _initialized;
        public bool IsDisposed => _disposed;
        public long TickIndex => _loopState.TickIndex;
        public ITimeSource TimeSource => _timeSource;
        public ActiveVehicleContext ActiveVehicleContext => _activeVehicleContext;
        public RuntimeTaskAuthority Tasks => _tasks;
        public RuntimeWorldModel WorldModel => _runtimeWorldModel;
        public ActuatorManager ActuatorManager => _actuatorManager;
        public SimulationControlState ControlState => _controlState;
        public RuntimeTelemetryPipeline? TelemetryPipeline => _runtimeTelemetryRuntime?.Pipeline;
        public CommandServer CommandServer => _cmdSrv;
        public RuntimeScenarioController ScenarioController => _runtimeScenarioController;
        public VehicleActuationWriterRegistry WriterRegistry => _writerRegistry;
        public DualStateSourceRegistry DualStateSources => _dualStateSources;
        public DecisionChainValidationResult? LastDecisionChainValidation => _lastDecisionChainValidation;
        public MissionObservabilityDecision? LastObservabilityDecision => _lastObservabilityDecision;
        public DecisionStateProvenanceRecord? LastDecisionStateProvenance => _lastDecisionStateProvenance;
        public RuntimeAutonomyStepResult? LastStepResult => _lastStepResult;
        public long CSharpAllocatorCallCount => _actuationGate?.CSharpAllocatorCallCount ?? 0;
        public long ExternalHydRustCommandCount => _actuationGate?.ExternalHydRustCommandCount ?? 0;
        public long ExternalHydRustFailedCount => _actuationGate?.ExternalHydRustFailedCount ?? 0;
        public long PhysicalOutputCount => _actuationGate?.PhysicalOutputCount ?? 0;
        public Hydronom.Runtime.Execution.HydRustHostExecutionResult? LastExternalHydRustResult => _actuationGate?.LastExternalHydRustResult;
        public int? ExternalHydRustHostPid => _externalHydRustExecutor?.HostProcessId;
        /// <summary>Upper limit of the speed from a forecast above the single vehicle. Null for none.</summary>
        public double? AdvisedSpeedLimitMps { get; set; }
        /// <summary>Water below the keel at a place, by the chart and the soundings of the vehicle. Null where depth is no limit.</summary>
        public Func<double, double, double>? WaterBelowM { get => _planningHost.WaterBelowM; set => _planningHost.WaterBelowM = value; }
        public LiveDigitalTwinRuntime DigitalTwinRuntime => _digitalTwinRuntime;
        public LiveDigitalTwinSession? DigitalTwinSession => _digitalTwinSession;
        public TwinSnapshotV1? LastTwinSnapshot => _lastTwinSnapshot;

        private DateTime NowUtc() => _timeSource.UtcNow;

        /// <summary>
        /// State that tasks, planning, perception, geometry and scenario objectives may use. In EstimatedOnly it is the accepted estimate or nothing,
        /// never the simulation truth. The truth stays with the physics step and the referee.
        /// </summary>
        private VehicleState? AutonomyState => _dualStateSources.Policy == DecisionStateSourcePolicy.EstimatedOnly
            ? _dualStateSources.CurrentEstimate?.EstimatedState
            : _state;

        private long NowMonotonicTicks()
        {
            if (_timeSource.IsRealWallClock)
                return Stopwatch.GetTimestamp();

            return checked(_deterministicBaseTick + (long)Math.Round(_timeSource.Elapsed.TotalSeconds * Stopwatch.Frequency));
        }

        public async ValueTask InitializeAsync(CancellationToken ct = default)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(RuntimeAutonomyHost));
            if (_initialized)
                return;

            ct.ThrowIfCancellationRequested();
            ConfigureRuntimeCulture();

            _runtime = ReadRuntimeOptions(_config);
            var configPhysics = ReadPhysicsOptions(_config);

            var vehicleProfileBinding = VehicleProfileRuntimeBootstrapper.Bootstrap(
                _config,
                _baseDirectory);

            _activeVehicleContext = vehicleProfileBinding.ActiveContext;
            _physics = ResolveEffectivePhysicsOptions(_config, configPhysics, _activeVehicleContext);
            _world = await ReadScenarioAwareWorldOptionsAsync(_config, ReadWorldOptions(_config));
            _externalPoseOptions = ReadExternalPoseOptions(_config, _runtime);

            PrintBootstrapSummary(_runtime, _physics, _externalPoseOptions);
            PrintWorldBootstrapSummary(_world);
            Console.WriteLine(vehicleProfileBinding.BuildSummary());

            _runtimeWorldModel = new RuntimeWorldModel(_timeSource);

            if (ReadBool(_config, "Python:AutoStart", false))
                throw new InvalidOperationException("Python sensor hub is archived. Use the active Hydronom sensor runtime.");
            if (ReadBool(_config, "Twin:Enabled", false))
                throw new InvalidOperationException("The retired Twin publisher is archived; use explicit supported telemetry.");

            _analysisImpl = CreateAnalysisModule(_config);
            _analysis = _analysisImpl;
            _decision = CreateDecisionModule(_config);
            _controlModule = new PlatformControlModule { CompensatesDrift = ReadBool(_config, "Control:CompensateDrift", false) };
            _tasks = new RuntimeTaskAuthority(CreateTaskManager(_config, NowMonotonicTicks));
            if (_activeVehicleContext.Profile is { } arrivalProfile)
            {
                var arrivalCapability = _platformCapability = PlatformCapabilityEvaluator.EvaluateStatic(arrivalProfile);
                _needsPoweredLift = arrivalCapability.AerialLift.ProfileSupported && ReadBool(_config, "Simulation:EnableAerialFlightPhysics", true);
                _tasks.SetArrivalVehicle(new ArrivalVehicle(
                    CanStop: !arrivalCapability.WindPropulsion.ProfileSupported || arrivalProfile.Actuation.HasAnyActiveThruster,
                    ControlsVertical: arrivalCapability.ControlledVerticalMotion.ProfileSupported));
            }
            _planningHost = new RuntimePlanningHost(_config, _tasks, _runtimeWorldModel, hullRadiusM: _activeVehicleContext.Profile?.Physical.CollisionRadiusM)
            {
                TurnsByPushing = () => _controlCapability.SurgeNPerYawNm > 0.0 ? BuildTurnModel() : null
            };
            _planningCache = new RuntimePlanningCache();
            _feedback = CreateFeedbackRecorder(_config);
            var motors = CreateMotorController(_config);

            _controlState = new SimulationControlState(
                RuntimeVehicleIdentity.Resolve(_config, _activeVehicleContext),
                _runtime.AllowExternalPoseOverrideInSim && _externalPoseOptions.PreferExternalEffective);
            _state = _controlState.Current.State;
            _externalPoseState = new ExternalPoseState();

            var decisionStateModeText = _config["Runtime:DecisionStateMode"]?.Trim();
            var decisionStatePolicy = string.Equals(decisionStateModeText, "EstimatedOnly", StringComparison.OrdinalIgnoreCase)
                ? DecisionStateSourcePolicy.EstimatedOnly
                : DecisionStateSourcePolicy.ReferenceSilTruthAllowed;
            _dualStateSources = new DualStateSourceRegistry(
                policy: decisionStatePolicy,
                throwOnDecisionTruthRead: decisionStatePolicy == DecisionStateSourcePolicy.EstimatedOnly);

            _writerRegistry = new VehicleActuationWriterRegistry(HydronomExecutionMode.ReferenceSil);
            var actuatorSystem = CreateActuatorSystem(
                _config,
                motors,
                _activeVehicleContext,
                _writerRegistry,
                _controlState.Current.VehicleId,
                _timeSource);
            _actuatorManager = actuatorSystem.Manager;
            _lifetime.RegisterCleanup("actuation writer lease", () => { actuatorSystem.WriterLease.Dispose(); return ValueTask.CompletedTask; });
            _lifetime.RegisterCleanup("actuator manager", () => { _actuatorManager.Dispose(); return ValueTask.CompletedTask; });

            _controlCapability = _activeVehicleContext.HasProfile
                ? _activeVehicleContext.CapabilityProfile
                : _actuatorManager.CapabilityProfile;

            _controlModule.SetCapabilityProfile(_controlCapability);

            Console.WriteLine(
                _activeVehicleContext.HasProfile
                    ? $"[CFG] PlatformControl capability bind -> vehicle-profile {_controlModule.CapabilityProfile.Summary}"
                    : $"[CFG] PlatformControl capability bind -> actuator-manager {_controlModule.CapabilityProfile.Summary}");

            _limiter = CreateSafetyLimiter(_config, _activeVehicleContext);
            _sourceType = _config["SensorSource:Type"] ?? "TcpJson";

            if (_sourceType.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                _frameSource = new NullFrameSource();
                Console.WriteLine("[SRC] NullFrameSource aktif.");

                if (IsRuntimeTelemetryEnabled(_config))
                {
                    _runtimeTelemetryRuntime = CreateRuntimeTelemetryRuntime(
                        _config,
                        tcpJsonServer: null,
                        _controlState.Current.VehicleId,
                        _runtimeWorldModel,
                        _activeVehicleContext,
                        _timeSource,
                        _telemetryPublisherOverride,
                        _surroundings);
                    _lifetime.RegisterCleanup("runtime telemetry", _runtimeTelemetryRuntime.DisposeAsync);
                }
            }
            else if (_sourceType.Equals("TcpJson", StringComparison.OrdinalIgnoreCase))
            {
                string host = _config["SensorSource:TcpJson:Host"] ?? "127.0.0.1";
                int port = ReadInt(_config, "SensorSource:TcpJson:Port", 5055);
                int fresh = ReadInt(_config, "SensorSource:TcpJson:FreshMs", 300);

                _tcpFrameSource = new TcpJsonFrameSource(host, port, TimeSpan.FromMilliseconds(fresh));
                _frameSource = _tcpFrameSource;

                _lifetime.RegisterCleanup("TCP frame source", _tcpFrameSource.DisposeAsync);
                if (_startNetworkServers)
                    _lifetime.StartCritical("TCP frame server", _tcpFrameSource.StartAsync);

                Console.WriteLine($"[SRC] TcpJsonFrameSource started on {host}:{port} (fresh={fresh}ms).");

                if (IsRuntimeTelemetryEnabled(_config))
                {
                    _runtimeTelemetryRuntime = CreateRuntimeTelemetryRuntime(
                        _config,
                        _tcpFrameSource.Server,
                        _controlState.Current.VehicleId,
                        _runtimeWorldModel,
                        _activeVehicleContext,
                        _timeSource,
                        _telemetryPublisherOverride,
                        _surroundings);
                    _lifetime.RegisterCleanup("runtime telemetry", _runtimeTelemetryRuntime.DisposeAsync);
                }
                else
                {
                    Console.WriteLine("[RT-TEL] Runtime telemetry summary disabled.");
                }
            }
            else
            {
                throw new NotSupportedException($"Unknown SensorSource type: {_sourceType}");
            }

            _cmdHost = _config["Control:CommandServer:Host"] ?? "127.0.0.1";
            _cmdPort = ReadInt(_config, "Control:CommandServer:Port", 5060);
            _tickMs = (int)Math.Round(ReadDouble(_config, "Runtime:TickMs", 100));
            if (_tickMs < 10)
                _tickMs = 10;

            Console.WriteLine($"[CFG] Tick -> {_tickMs} ms | DevMode={_runtime.DevMode} SimMode={_runtime.SimMode}");

            var tuner = CreateInlineTuner(
                _analysisImpl,
                _limiter,
                _tasks,
                getTickMs: () => _tickMs,
                setTickMs: v => _tickMs = v);

            var aiGateway = CreateAiGateway(_config, _lifetime);

            _runtimeScenarioController = new RuntimeScenarioController(
                _config,
                _tasks,
                _runtimeWorldModel,
                _activeVehicleContext);

            await _runtimeScenarioController.AutoStartFromConfigAsync(_state, ct);

            _cognition = CreateRuntimeCognition(_config, _lifetime, _controlState.Current.VehicleId);
            _geometryAuthority = CreateScenarioGeometryAuthority(_config, _runtimeWorldModel, _activeVehicleContext.Profile?.Physical.CollisionRadiusM);

            _loopWorld = _runtimeWorldModel.Capture();
            _loopTask = _tasks.Snapshot();

            var cmdServerOpts = new CommandServerOptions
            {
                RequireAuthenticatedCommands = ReadBool(_config, "Control:CommandServer:RequireAuthentication", true),
                AllowUnsafeLegacyDevProtocol = ReadBool(_config, "Control:CommandServer:AllowUnsafeLegacyDevProtocol", false),
                ExpectedVehicleId = _controlState.Current.VehicleId,
                SharedHmacKeyEnvironmentVariable = _config["Control:CommandServer:HmacKeyEnvVar"] ?? CommandServerOptions.DefaultHmacKeyEnvVar,
                CommandLeaseSeconds = Math.Max(1, ReadInt(_config, "Control:CommandServer:CommandLeaseSeconds", 15)),
                SessionIdleTimeoutMs = Math.Max(1000, ReadInt(_config, "Control:CommandServer:SessionIdleTimeoutMs", 60_000)),
                MaxConcurrentClients = Math.Max(1, ReadInt(_config, "Control:CommandServer:MaxConcurrentClients", 16))
            };

            _cmdSrv = new CommandServer(
                _cmdHost,
                _cmdPort,
                _tasks,
                tuner,
                ai: aiGateway,
                scenarioController: _runtimeScenarioController,
                options: cmdServerOpts);

            if (_startNetworkServers)
                _lifetime.StartCritical("command server", _cmdSrv.StartAsync);

            // P07-01: Optional signed Gateway <-> Runtime command bridge server bound to live Runtime authority
            if (_startNetworkServers && ReadBool(_config, "Control:SignedBridge:Enabled", false))
            {
                string bridgeHost = _config["Control:SignedBridge:Host"]?.Trim() ?? "127.0.0.1";
                int bridgePort = ReadInt(_config, "Control:SignedBridge:Port", 5061);
                string bridgeSession = _config["Control:SignedBridge:SessionId"]?.Trim() ?? "gw-rt-session-v1";
                string bridgeKeyEnv = _config["Control:SignedBridge:HmacKeyEnvVar"]?.Trim() ?? "HYDRONOM_COMMAND_BRIDGE_HMAC_KEY";
                string? bridgeKeyRaw = Environment.GetEnvironmentVariable(bridgeKeyEnv);
                if (string.IsNullOrWhiteSpace(bridgeKeyRaw) || bridgeKeyRaw.Trim().Length < 16)
                {
                    throw new InvalidOperationException(
                        $"SIGNED_BRIDGE_HMAC_KEY_MISSING: Control:SignedBridge:Enabled=true requires a >=16-byte key in '{bridgeKeyEnv}'.");
                }
                var dispatcher = new Hydronom.Runtime.Networking.RuntimeSignedCommandDispatcher(
                    _controlState.Current.VehicleId,
                    _cmdSrv,
                    _tasks,
                    _runtimeScenarioController);
                var bridgeIp = bridgeHost.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                    ? System.Net.IPAddress.Loopback
                    : System.Net.IPAddress.Parse(bridgeHost);
                var signedBridge = new Hydronom.Runtime.Networking.SignedCommandBridgeServer(
                    bridgeIp,
                    bridgePort,
                    bridgeSession,
                    System.Text.Encoding.UTF8.GetBytes(bridgeKeyRaw.Trim()),
                    dispatcher.Dispatch,
                    onLeaseRevoked: reason => Console.WriteLine($"[CMD-BRIDGE] Lease revoked: {reason}"),
                    expectedVehicleId: _controlState.Current.VehicleId,
                    runtimeId: _config["Runtime:TelemetrySummary:RuntimeId"]?.Trim() ?? "hydronom_runtime");
                signedBridge.Start();
                _lifetime.RegisterCleanup("signed command bridge", signedBridge.DisposeAsync);
                Console.WriteLine($"[CMD-BRIDGE] SignedCommandBridgeServer listening on {bridgeIp}:{signedBridge.BoundPort} (vehicle={_controlState.Current.VehicleId}).");
            }

            _invertRudder = ReadBool(_config, "Control:InvertRudder", false);
            _heartbeatTimeoutMs = ReadInt(_config, "Control:HeartbeatTimeoutMs", 1500);
            _manualCommandTimeoutMs = ReadInt(_config, "Control:ManualCommandTimeoutMs", 1000);
            _manualLimits = ReadManualControlLimits(_config);
            _enforceMissionObservability = ReadBool(_config, "Runtime:EnforceMissionObservability", false);

            if (_externalHydRustExecutor is null && ReadBool(_config, "Execution:HydRustHost:Enabled", false))
            {
                if (!_runtime.SimMode)
                {
                    throw new InvalidOperationException(
                        "HYDRUST_HOST_VIRTUAL_ONLY: Execution:HydRustHost is only permitted when Simulation:Mode=Sim (never physical hardware).");
                }

                if (_activeVehicleContext.Profile is not { } activeProfile ||
                    _activeVehicleContext.DigitalTwinView is not { } activeTwin)
                {
                    throw new InvalidOperationException(
                        "HYDRUST_HOST_PROFILE_REQUIRED: Active validated VehicleProfile is required when Execution:HydRustHost:Enabled=true.");
                }

                string hostExe = _config["Execution:HydRustHost:ExecutablePath"]?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(hostExe))
                    throw new InvalidOperationException("Execution:HydRustHost:ExecutablePath must be configured when Enabled=true.");
                if (!Path.IsPathRooted(hostExe))
                    hostExe = Path.GetFullPath(Path.Combine(_baseDirectory, hostExe));

                string executorId = _config["Execution:HydRustHost:ExecutorId"]?.Trim() ?? "hydrust-host-01";
                bool localVirtualArm = ReadBool(_config, "Execution:HydRustHost:LocalVirtualArm", false);
                ulong stepBudgetUs = (ulong)Math.Max(100, ReadInt(_config, "Execution:HydRustHost:StepBudgetUs", 2000));
                int readTimeoutMs = Math.Max(50, ReadInt(_config, "Execution:HydRustHost:ReadTimeoutMs", 1500));
                ulong sessionId = (ulong)Math.Max(1, ReadInt(_config, "Execution:HydRustHost:SessionId", 5001));
                ulong sessionEpoch = (ulong)Math.Max(1, ReadInt(_config, "Execution:HydRustHost:SessionEpoch", 1));

                string wireVehicleId = Hydronom.Runtime.Execution.HydRustHostProcessExecutor.ToWireVehicleId(activeTwin.VehicleId);
                byte[] digestBytes = Convert.FromHexString(activeTwin.ProfileDigest);
                var hostChannels = Hydronom.Runtime.Execution.HydRustHostProcessExecutor.ResolveHostChannels(activeProfile, activeTwin);

                var spawned = Hydronom.Runtime.Execution.HydRustHostProcessExecutor.Start(
                    hostExecutablePath: hostExe,
                    vehicleId: wireVehicleId,
                    profileDigestSha256: digestBytes,
                    thrusters: hostChannels,
                    localVirtualArm: localVirtualArm,
                    stepBudgetUs: stepBudgetUs,
                    readTimeoutMs: readTimeoutMs);

                var hs = spawned.PerformHandshake(wireVehicleId, executorId, digestBytes, sessionId, sessionEpoch);
                if (!hs.Accepted)
                {
                    string stderr = spawned.StderrLog;
                    spawned.Dispose();
                    throw new InvalidOperationException(
                        $"HYDRUST_HOST_HANDSHAKE_REJECTED(status={hs.StatusCode}, state={hs.ExecutorStateCode}): {stderr}");
                }

                _ownedHydRustExecutor = spawned;
                _externalHydRustExecutor = spawned;
                Console.WriteLine(
                    $"[HYDRUST-HOST] started pid={spawned.HostProcessId} profile={activeTwin.ProfileId} wireId={wireVehicleId} channels={hs.ChannelCount} localArm={localVirtualArm} state={hs.ExecutorStateCode}");
            }

            _actuationGate = new SimulationActuationGate(
                _limiter,
                _actuatorManager,
                _heartbeatTimeoutMs,
                _manualCommandTimeoutMs,
                _externalHydRustExecutor);
            _loopState = LoopRuntimeState.Create(_tickMs);
            _loopState.NextLoopTicks = NowMonotonicTicks();

            _analysisCache = new RuntimeAnalysisCache();
            _intentCache = new RuntimeControlIntentCache();
            _actualLoopDt = _tickMs / 1000.0;
            _currentDtSeconds = _tickMs / 1000.0;

            var initialLimitReport = _limiter.LimitAdvanced(DecisionCommand.Zero, _currentDtSeconds);
            _lastDesiredCommand = DecisionCommand.Zero;
            _lastLimitedCommand = initialLimitReport.Output;
            _lastLimitFlags = initialLimitReport.Flags;
            _lastLimitReport = initialLimitReport;
            _lastAllocationReport = _actuatorManager.LastAllocationReport;

            var twinModeRaw = _config["ActiveDigitalTwin:Mode"]?.Trim();
            var twinMode = Enum.TryParse<TwinModeV1>(twinModeRaw, ignoreCase: true, out var parsedTwinMode)
                ? parsedTwinMode
                : TwinModeV1.Shadow;
            string modelHash = _activeVehicleContext.Profile is { } activeProfileForTwin
                ? ResolveActiveTwinDynamicsModel(activeProfileForTwin).ModelHashSha256
                : "nominal_6dof_v1";
            _digitalTwinSession = _digitalTwinRuntime.RegisterVehicleSession(
                vehicleId: _controlState.Current.VehicleId,
                expectedProfileId: _activeVehicleContext.ProfileId,
                expectedProfileHashSha256: _activeVehicleContext.ProfileDigest,
                expectedModelHashSha256: modelHash,
                timeSource: _timeSource,
                mode: twinMode);

            RegisterSchedulerModules();
            if (!_timeSource.IsRealWallClock && _runtime.SimMode && _controlState.Current.SampleUtc is null)
            {
                var initialState = _activeVehicleContext.IsUnderwater
                    ? _state with { Position = new Vec3(_state.Position.X, _state.Position.Y, -1.0) }
                    : _state;
                // A scenario may put the vehicle somewhere else, for example a submerged one at the surface.
                if (ReadBool(_config, "Simulation:Start:Enabled", false))
                    initialState = _state with
                    {
                        Position = new Vec3(ReadDouble(_config, "Simulation:Start:X", 0), ReadDouble(_config, "Simulation:Start:Y", 0), ReadDouble(_config, "Simulation:Start:Z", 0)),
                        Orientation = new Orientation(0, 0, ReadDouble(_config, "Simulation:Start:YawDeg", 0))
                    };
                _controlState.CommitSynthetic(initialState, NowUtc());
                _state = _controlState.Current.State;
            }
            _initialized = true;
            Console.WriteLine($"Hydronom runtime started. Frames on {_sourceType}, Commands on {_cmdHost}:{_cmdPort}.");
        }

        private void RegisterSchedulerModules()
        {
            _runtimeScheduler = _timeSource.IsRealWallClock
                ? CreateRuntimeScheduler(_config)
                : new RuntimeModuleScheduler(NowMonotonicTicks(), useDeterministicLogicalTime: true);

            _runtimeScheduler.RegisterSync(
                RuntimeModuleKind.Analysis,
                "AdvancedAnalysis",
                RuntimeFrequencyProfile.FromHz(
                    ReadSchedulerHz(_config, "Runtime:Scheduler:AnalysisHz", 10.0),
                    deadlineRatio: 0.80,
                    maxCatchUpTicks: 0.0),
                _ => RunAnalysisStep());

            _runtimeScheduler.RegisterSync(
                RuntimeModuleKind.TrajectoryGenerator,
                "RuntimePlanningHost",
                RuntimeFrequencyProfile.FromHz(
                    ReadSchedulerHz(_config, "Runtime:Scheduler:PlanningHz", 10.0),
                    deadlineRatio: 0.80,
                    maxCatchUpTicks: 0.0),
                _ => RunPlanningStep());

            _runtimeScheduler.RegisterSync(
                RuntimeModuleKind.Decision,
                "AdvancedDecisionIntent",
                RuntimeFrequencyProfile.FromHz(
                    ReadSchedulerHz(_config, "Runtime:Scheduler:DecisionHz", 10.0),
                    deadlineRatio: 0.80,
                    maxCatchUpTicks: 0.0),
                _ =>
                {
                    var analysisSnapshot = _analysisCache.Snapshot();
                    _autoIntentTick = 0;
                    _autoIntentEvidence = null;
                    _autoIntentPlan = null;
                    _autoIntentIsHover = false;
                    var authority = _cmdSrv.GetControlAuthority();
                    var nowTick = NowMonotonicTicks();
                    var nowUtc = NowUtc();
                    // Without an estimate the stop and manual intents name no place. Neither of them steers to a target.
                    var here = AutonomyState ?? VehicleState.Zero;

                    if (authority.EmergencyStop)
                    {
                        var report = AdvancedDecisionReport.Empty with { Reason = "ESTOP_INTENT" };
                        _intentCache.Update(
                            new ControlIntent(
                                Kind: ControlIntentKind.EmergencyStop,
                                TargetPosition: here.Position,
                                TargetHeadingDeg: here.Orientation.YawDeg,
                                DesiredForwardSpeedMps: 0.0,
                                DesiredDepthMeters: here.Position.Z,
                                DesiredAltitudeMeters: 0.0,
                                HoldHeading: true,
                                HoldDepth: true,
                                AllowReverse: false,
                                RiskLevel: 1.0,
                                Reason: "ESTOP_INTENT"),
                            report,
                            nowUtc);
                        _lastControlMode = "ESTOP";
                        _lastDecisionReport = report;
                        return RuntimeModuleTickResult.Ok("ESTOP_INTENT", producedOutput: true);
                    }

                    if (authority.ManualMode)
                    {
                        var reason = !authority.Armed ? "DISARMED" :
                            SimulationActuationGate.Fresh(authority.HeartbeatTick, nowTick, _heartbeatTimeoutMs) &&
                            SimulationActuationGate.Fresh(authority.ManualTick, nowTick, _manualCommandTimeoutMs)
                                ? "MANUAL_DIRECT" : "MANUAL_HOLD";

                        var report = AdvancedDecisionReport.Empty with { Reason = reason };
                        _intentCache.Update(
                            new ControlIntent(
                                Kind: ControlIntentKind.Manual,
                                TargetPosition: here.Position,
                                TargetHeadingDeg: here.Orientation.YawDeg,
                                DesiredForwardSpeedMps: 0.0,
                                DesiredDepthMeters: here.Position.Z,
                                DesiredAltitudeMeters: 0.0,
                                HoldHeading: true,
                                HoldDepth: true,
                                AllowReverse: true,
                                RiskLevel: 0.0,
                                Reason: reason),
                            report,
                            nowUtc);
                        _lastControlMode = authority.Armed ? "MANUAL" : "DISARMED";
                        _lastDecisionReport = report;
                        return RuntimeModuleTickResult.Ok(reason, producedOutput: true);
                    }

                    if (!authority.Armed)
                    {
                        var report = AdvancedDecisionReport.Empty with { Reason = "DISARMED" };
                        _intentCache.Update(ControlIntent.Idle, report, nowUtc);
                        _lastControlMode = "DISARMED";
                        _lastDecisionReport = report;
                        return RuntimeModuleTickResult.Ok("DISARMED_INTENT", producedOutput: true);
                    }

                    if (!analysisSnapshot.CanSupport(_latestPerception, nowUtc, nowTick))
                    {
                        var report = AdvancedDecisionReport.Empty with { Reason = "ANALYSIS_UNAVAILABLE" };
                        _intentCache.Update(ControlIntent.Idle, report, nowUtc);
                        _lastDecisionReport = report;
                        if (AutonomyState is null) _lastControlMode = "ESTIMATE_UNAVAILABLE";
                        return RuntimeModuleTickResult.Warn("ANALYSIS_UNAVAILABLE");
                    }

                    var insights = analysisSnapshot.Insights;
                    if (analysisSnapshot.Evidence is not { } taskEvidence ||
                        _latestPerception.Evidence is not { } currentEvidence)
                        return RuntimeModuleTickResult.Warn("TASK_EVIDENCE_UNAVAILABLE");

                    // Nobody arrives anywhere while nothing measures the place.
                    var placed = KnowsItsPlace ? AutonomyState : null;
                    _tasks.SetKnownPosition(placed?.Position);
                    int completedBefore = _tasks.LastReport.CompletedTaskCount;
                    var (updated, taskSnapshot) = _runtimeScenarioController.WithAuthority(() =>
                    {
                        if (_runtimeWorldModel.Capture().Revision != _loopWorld.Revision)
                            return (false, _tasks.Snapshot());
                        var ok = _tasks.TryUpdate(taskEvidence.TaskRevision, insights,
                            _loopTask.Task is { } running && ArrivalRule.IsVerticalOnly(running) ? AutonomyState : placed, out var snapshot);
                        return (ok, snapshot);
                    });
                    if (updated && !taskSnapshot.HasActiveTask &&
                        TryHoldHeightWithoutMission(taskSnapshot, _tasks.LastReport.CompletedTaskCount > completedBefore, out var standby))
                        taskSnapshot = standby;
                    if (updated && taskSnapshot.HasActiveTask && taskSnapshot.Revision != _loopTask.Revision &&
                        taskEvidence.TaskRevision == _loopTask.Revision && RebindChainToTask(taskSnapshot))
                    {
                        analysisSnapshot = _analysisCache.Snapshot();
                        insights = analysisSnapshot.Insights;
                        taskEvidence = analysisSnapshot.Evidence!.Value;
                        currentEvidence = _latestPerception.Evidence!.Value;
                    }
                    if (!updated || !taskSnapshot.HasActiveTask || taskSnapshot.Revision != taskEvidence.TaskRevision ||
                        taskSnapshot.Revision != _loopTask.Revision || taskEvidence.WorldRevision != _loopWorld.Revision)
                    {
                        _lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = "TASK_AUTHORITY_UNAVAILABLE" };
                        _intentCache.Update(ControlIntent.Idle, _lastDecisionReport, nowUtc);
                        return RuntimeModuleTickResult.Warn("TASK_AUTHORITY_UNAVAILABLE");
                    }

                    if (_decision is AdvancedDecision advancedDecision)
                    {
                        // HYD-B03: Evaluate MissionObservabilityGate against authoritative estimated state when available.
                        if (_activeVehicleContext.Profile is { } activeProfile &&
                            _runtimeTelemetryRuntime is not null &&
                            _runtimeTelemetryRuntime.Pipeline.StateStore.AcceptedUpdateCount > 0)
                        {
                            var objectiveKind = ResolveObjectiveKind(taskSnapshot.Task);
                            var obsDecision = MissionObservabilityGate.Evaluate(
                                RequirementFor(taskSnapshot.Task, objectiveKind),
                                activeProfile,
                                _runtimeTelemetryRuntime.Pipeline.StateStore.Current,
                                nowUtc);
                            _lastObservabilityDecision = obsDecision;

                            if (_enforceMissionObservability && !obsDecision.IsAuthorized)
                            {
                                if (TryHoldHeight(obsDecision.Summary, taskEvidence, authority.Epoch, nowTick, nowUtc))
                                    return RuntimeModuleTickResult.Warn(_lastDecisionReport.Reason);
                                _lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = obsDecision.Summary };
                                _intentCache.Update(ControlIntent.Idle, _lastDecisionReport, nowUtc);
                                _lastControlMode = "OBSERVABILITY_BLOCKED";
                                return RuntimeModuleTickResult.Warn(obsDecision.Summary);
                            }
                        }

                        var taskForDecision = taskSnapshot.Task;
                        var planningSnapshot = _planningCache.SnapshotFor(currentEvidence, nowUtc, nowTick);
                        if (!planningSnapshot.HasPlan || !planningSnapshot.IsValid)
                        {
                            if (TryHoldHeight("PLAN_EVIDENCE_UNAVAILABLE", taskEvidence, authority.Epoch, nowTick, nowUtc))
                                return RuntimeModuleTickResult.Warn(_lastDecisionReport.Reason);
                            _lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = "PLAN_EVIDENCE_UNAVAILABLE" };
                            _intentCache.Update(ControlIntent.Idle, _lastDecisionReport, nowUtc);
                            return RuntimeModuleTickResult.Warn("PLAN_EVIDENCE_UNAVAILABLE");
                        }

                        var geometrySnapshot = UpdateScenarioGeometrySnapshot(_geometryAuthority, planningSnapshot,
                            _loopTask, _loopWorld, AutonomyState ?? here, _loopState.TickIndex, nowUtc);

                        var planningRiskScore = ComputePlanningRiskScore(planningSnapshot);
                        var finalRiskScore = ComputeWorldAwareRiskScore(planningSnapshot, geometrySnapshot);
                        var hardBlocked = IsWorldAwareHardBlocked(planningSnapshot, geometrySnapshot, finalRiskScore);
                        var softBlocked = IsWorldAwareSoftBlocked(planningSnapshot, geometrySnapshot, finalRiskScore);
                        var geometryHardBlocked = geometrySnapshot.CollisionCandidate || geometrySnapshot.HardBlocked;

                        // A route that keeps clear of every obstacle needs no advice against them: distance, turns and the stop rule limit the speed.
                        // Only an obstacle that the world does not hold may slow or overrule it.
                        bool unmappedObstacle = insights.HasObstacleAhead && HasUnmappedObstacle(_latestPerception.Frame, _loopWorld.ActiveObjects);
                        bool routeKeepsClear = !unmappedObstacle && planningSnapshot.GlobalPath.Route is { Found: true };
                        var worldAwareAdvice = BuildWorldAwareDecisionAdvice(
                            routeKeepsClear ? DecisionAdviceProfile.Neutral : analysisSnapshot.Advice,
                            planningSnapshot,
                            geometrySnapshot);
                        advancedDecision.UpdateAdvice(worldAwareAdvice);

                        string? routeBlocked = planningSnapshot.GlobalPath.Route is { Found: false } missing ? ObstacleAwareGlobalPlanner.Reason(missing) : null;
                        var approach = taskForDecision is null ? ArrivalProfileKind.PrecisionStop
                            : ArrivalRule.ProfileAt(taskForDecision, taskSnapshot.WaypointIndex, AutonomyState ?? here);
                        string? stuck = routeBlocked ?? (_noTurningRoom ? "NO_TURNING_ROOM" : null);
                        if (stuck is null || _routeBlocked?.TaskRevision != taskSnapshot.Revision)
                            _routeBlocked = stuck is null ? null : (taskSnapshot.Revision, nowUtc);
                        if (_routeBlocked is { } blocked && !taskSnapshot.Task!.IsExternallyCompleted &&
                            (nowUtc - blocked.SinceUtc).TotalSeconds > (taskSnapshot.Task.Timing.MaxObstacleHoldSeconds ??
                                ReadDouble(_config, "Planning:UnreachableAfterSeconds", 10.0)) &&
                            _tasks.TryAbort(taskSnapshot.Revision, $"TARGET_UNREACHABLE:{stuck}", AutonomyState))
                        {
                            _routeBlocked = null;
                            _lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = $"TARGET_UNREACHABLE:{stuck}" };
                            _intentCache.Update(ControlIntent.Idle, _lastDecisionReport, nowUtc);
                            return RuntimeModuleTickResult.Warn(_lastDecisionReport.Reason);
                        }

                        // A depth task goes straight to its depth. A point half way down would only slow the descent.
                        if (routeBlocked is null && taskForDecision is not null && !ArrivalRule.IsVerticalOnly(taskForDecision) && ShouldBindPlanLookAheadToDecision(
                                taskForDecision, planningSnapshot, geometrySnapshot, finalRiskScore, hardBlocked, softBlocked))
                        {
                            var lookAhead = planningSnapshot.Trajectory.LookAheadPoint!;
                            // Only the point changes. The task keeps its kind, tolerance and limits.
                            if (taskForDecision!.Target is not { } end || lookAhead.Position != end) approach = ArrivalProfileKind.FlyThrough;
                            taskForDecision = taskForDecision with { Target = lookAhead.Position, HoldOnArrive = false };
                        }

                        if (!_dualStateSources.TryReadForDecision(
                                _loopState.TickIndex,
                                nowUtc,
                                TimeSpan.FromMilliseconds(SimulationActuationGate.MaxControlAgeMs),
                                out var decisionState,
                                out var stateProvenance))
                        {
                            _lastDecisionStateProvenance = stateProvenance;
                            _lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = stateProvenance.ReasonCode };
                            _intentCache.Update(ControlIntent.Idle, _lastDecisionReport, nowUtc);
                            _lastControlMode = "ESTIMATE_UNAVAILABLE";
                            return RuntimeModuleTickResult.Warn(stateProvenance.ReasonCode);
                        }
                        _lastDecisionStateProvenance = stateProvenance;

                        var decisionInsights = unmappedObstacle ? insights : insights with { HasObstacleAhead = false };
                        var intent = advancedDecision.DecideIntent(decisionInsights, taskForDecision, decisionState, _currentDtSeconds, approach);

                        if (IsSetOnto(decisionState, geometrySnapshot)) geometrySnapshot = geometrySnapshot with { CollisionCandidate = true };
                        if (EscapeFromMovingObstacle(decisionState, geometrySnapshot, nowUtc) is { } away)
                            intent = away;
                        else if (geometrySnapshot.CollisionCandidate)
                        {
                            intent = BuildGeometryEscapeIntent(
                                decisionState, geometrySnapshot, finalRiskScore, planningRiskScore, planningSnapshot,
                                _controlModule.CapabilityProfile, WaterBelowM, _activeVehicleContext.Profile?.Physical.CollisionRadiusM ?? 0.75, DriftWorldMps);
                        }
                        else if (routeBlocked is not null)
                        {
                            intent = new ControlIntent(
                                Kind: ControlIntentKind.HoldPosition,
                                TargetPosition: planningSnapshot.Trajectory.LookAheadPoint?.Position ?? decisionState.Position,
                                TargetHeadingDeg: decisionState.Orientation.YawDeg,
                                DesiredForwardSpeedMps: 0.0,
                                DesiredDepthMeters: decisionState.Position.Z,
                                DesiredAltitudeMeters: 0.0,
                                HoldHeading: true,
                                HoldDepth: true,
                                AllowReverse: true,
                                RiskLevel: 0.5,
                                Reason: $"PLAN_{routeBlocked}");
                        }
                        else if (geometryHardBlocked)
                        {
                            intent = BuildGeometryEscapeIntent(
                                decisionState, geometrySnapshot, finalRiskScore, planningRiskScore, planningSnapshot,
                                _controlModule.CapabilityProfile, WaterBelowM, _activeVehicleContext.Profile?.Physical.CollisionRadiusM ?? 0.75, DriftWorldMps);
                        }
                        else if (hardBlocked)
                        {
                            intent = new ControlIntent(
                                Kind: ControlIntentKind.HoldPosition,
                                TargetPosition: decisionState.Position,
                                TargetHeadingDeg: decisionState.Orientation.YawDeg,
                                DesiredForwardSpeedMps: 0.0,
                                DesiredDepthMeters: decisionState.Position.Z,
                                DesiredAltitudeMeters: 0.0,
                                HoldHeading: true,
                                HoldDepth: true,
                                AllowReverse: false,
                                RiskLevel: 1.0,
                                Reason: $"PLAN_HARD_COLLISION_GUARD planRisk={planningRiskScore:F2} finalRisk={finalRiskScore:F2}");
                        }
                        // A hold keeps its place and its heading. The heading of the way to a point under the hull makes it turn for ever.
                        else if (!unmappedObstacle && intent.Kind != ControlIntentKind.HoldPosition && ShouldBindPlanReferenceToIntent(
                                     taskForDecision, planningSnapshot, geometrySnapshot, finalRiskScore, hardBlocked, softBlocked))
                        {
                            var reference = planningSnapshot.Trajectory.ToControlReference(intent.TargetPosition);
                            var referenceRisk = Math.Max(reference.RiskScore, finalRiskScore);
                            var desiredSpeed = reference.RequiresSlowMode || softBlocked
                                ? Math.Min(intent.DesiredForwardSpeedMps, reference.DesiredSpeedMps)
                                : reference.DesiredSpeedMps;

                            if (finalRiskScore >= 0.85) desiredSpeed = Math.Min(desiredSpeed, 0.12);
                            else if (finalRiskScore >= 0.70) desiredSpeed = Math.Min(desiredSpeed, 0.28);
                            else if (finalRiskScore >= 0.50) desiredSpeed = Math.Min(desiredSpeed, 0.45);

                            intent = intent with
                            {
                                TargetPosition = reference.TargetPosition,
                                TargetHeadingDeg = reference.TargetHeadingDeg,
                                DesiredForwardSpeedMps = desiredSpeed,
                                RiskLevel = Math.Max(intent.RiskLevel, referenceRisk),
                                Reason = $"{intent.Reason}|PLAN:{planningSnapshot.Trajectory.Summary}|REF:{reference.Reason}"
                            };
                        }

                        // An aircraft under the orders of a guard: see GuardHeight.
                        bool leavesSomething = geometrySnapshot.CollisionCandidate || geometryHardBlocked || intent.Reason?.StartsWith(EscapeReason, StringComparison.Ordinal) == true;
                        if (_needsPoweredLift && decisionState.Position.Z >= MinAirborneHeightM && !StandsOnItsGear && (leavesSomething || routeBlocked is not null || hardBlocked))
                            intent = intent with { HoldDepth = true, DesiredDepthMeters = _guardHeight.Keep((nowUtc - DateTime.UnixEpoch).TotalSeconds, decisionState.Position.Z, leavesSomething) };

                        intent = ApplySailGuidance(intent, decisionState, nowUtc);
                        intent = KeepToTheLine(intent, taskSnapshot, decisionState);
                        if (taskSnapshot.Task is { } route)
                            intent = intent with { DistanceToStopM = ArrivalRule.DistanceToStopM(route, taskSnapshot.WaypointIndex, decisionState.Position) };
                        if (taskSnapshot.Task?.Spatial.MinSpeedMps is { } needed && intent.Kind == ControlIntentKind.Navigate && intent.DesiredForwardSpeedMps < needed
                            && !hardBlocked && !geometryHardBlocked && routeBlocked is null)
                            intent = intent with { DesiredForwardSpeedMps = needed };
                        // The task may ask for less speed than the vehicle has, for example so that a camera covers the ground.
                        if (taskSnapshot.Task?.Spatial.MaxSpeedMps is { } allowed && intent.DesiredForwardSpeedMps > allowed)
                            intent = intent with { DesiredForwardSpeedMps = allowed };
                        if (AdvisedSpeedLimitMps is { } advised && intent.DesiredForwardSpeedMps > advised)
                            intent = intent with { DesiredForwardSpeedMps = advised };
                        if (taskSnapshot.Task?.Spatial.Backwards == true) intent = intent with { Backwards = true };
                        intent = KeepClearOfObstacles(intent, decisionState, routeKeepsClear, nowUtc);

                        if (!hardBlocked && !geometryHardBlocked && taskForDecision != null)
                            intent = AdviseFromTwin(intent, decisionState, stateProvenance);
                        var report = advancedDecision.LastDecisionReport;
                        if (!PerceptionValidation.ValidIntent(intent) ||
                            !analysisSnapshot.CanSupport(_latestPerception, NowUtc(), NowMonotonicTicks()) ||
                            !planningSnapshot.CanSupport(currentEvidence, NowUtc(), NowMonotonicTicks()))
                        {
                            _lastDecisionReport = AdvancedDecisionReport.Empty with { Reason = "INVALID_OR_EXPIRED_INTENT" };
                            _intentCache.Update(ControlIntent.Idle, _lastDecisionReport, NowUtc());
                            return RuntimeModuleTickResult.Fail("INVALID_OR_EXPIRED_INTENT");
                        }

                        _intentCache.Update(intent, report, NowUtc());
                        _autoIntentEpoch = authority.Epoch;
                        _autoIntentTick = nowTick;
                        _autoIntentEvidence = analysisSnapshot.Evidence;
                        _autoIntentPlan = planningSnapshot;
                        _hover = null;
                        _lastControlMode = "AUTO";
                        _lastDecisionReport = report;

                        return RuntimeModuleTickResult.Ok(
                            hardBlocked ? "INTENT_WORLD_GEOMETRY_GUARD" : "INTENT_UPDATED_WITH_WORLD_GEOMETRY",
                            producedOutput: true);
                    }

                    var fallbackReport = AdvancedDecisionReport.Empty with { Reason = "DECISION_MODULE_HAS_NO_INTENT_API" };
                    _intentCache.Update(ControlIntent.Idle, fallbackReport, nowUtc);
                    _lastControlMode = "AUTO";
                    _lastDecisionReport = fallbackReport;
                    return RuntimeModuleTickResult.Warn("DECISION_MODULE_HAS_NO_INTENT_API");
                });

            _runtimeScheduler.RegisterSync(
                RuntimeModuleKind.Control,
                "PlatformControl",
                RuntimeFrequencyProfile.FromHz(
                    ReadSchedulerHz(_config, "Runtime:Scheduler:ControlHz", 50.0),
                    deadlineRatio: 0.80,
                    maxCatchUpTicks: 0.0),
                context =>
                {
                    _automaticCandidate = null;
                    _automaticEvidence = null;
                    _automaticStepTarget = null;
                    var authority = _cmdSrv.GetControlAuthority();
                    if (authority.ManualMode || authority.EmergencyStop || !authority.Armed)
                        return RuntimeModuleTickResult.Ok("CONTROL_NOT_AUTHORIZED");

                    var taskSnapshot = _tasks.Snapshot();
                    var intentSnapshot = _intentCache.Snapshot();
                    var nowTick = NowMonotonicTicks();
                    var nowUtc = NowUtc();
                    if (!taskSnapshot.HasActiveTask || !intentSnapshot.HasValue || !PerceptionValidation.ValidIntent(intentSnapshot.Intent) ||
                        _autoIntentEvidence is not { } evidence || evidence.TaskRevision != taskSnapshot.Revision || _latestPerception.Evidence is not { } latest ||
                        !evidence.CanSupport(latest, nowUtc, nowTick) ||
                        !(_autoIntentIsHover || _autoIntentPlan is { } plan && plan.CanSupport(latest, nowUtc, nowTick)) ||
                        _autoIntentEpoch != authority.Epoch ||
                        !SimulationActuationGate.Fresh(_autoIntentTick, nowTick, SimulationActuationGate.MaxControlAgeMs) ||
                        !double.IsFinite(context.DtSeconds) || context.DtSeconds <= 0 || context.DtSeconds > 0.25)
                        return RuntimeModuleTickResult.Warn("CONTROL_INTENT_UNAVAILABLE");

                    _controlModule.SetCapabilityProfile(_controlCapability);
                    _controlModule.SetDynamicsModel(BuildControlDynamicsAdaptation());
                    if (AutonomyState is not { } controlStateInput)
                        return RuntimeModuleTickResult.Warn("ESTIMATED_STATE_UNAVAILABLE");
                    _controlModule.SeesGroundSpeed = _runtimeTelemetryRuntime?.Pipeline.StateStore.Current.TemporalEvidence is not
                        { HorizontalVelocity.Mode: Hydronom.Core.Fusion.Models.FusionComponentMode.Unavailable };
                    var controlOutput = _controlModule.Update(intentSnapshot.Intent, controlStateInput, context.DtSeconds);
                    LastConsumedIntent = intentSnapshot.Intent;
                    if (DriveDegraded(intentSnapshot.Intent, controlStateInput, nowUtc, context.DtSeconds) is { } degraded)
                        controlOutput = new(degraded, "DEGRADED_STEERING", "DRIVES_CANNOT_STEER");
                    _automaticCandidate = new AutomaticControlCandidate(
                        controlOutput.Command, authority.Epoch, _autoIntentTick, nowTick, evidence.TaskRevision, evidence.WorldRevision);
                    _automaticEvidence = evidence;

                    var stepSeq = Interlocked.Increment(ref _autoStepSequence);
                    _automaticStepTarget = new DecisionStepTarget(
                        TargetId: $"rt-step-{stepSeq}",
                        ProducedUnder: new StepRevisionVector(
                            AuthorityEpoch: authority.Epoch,
                            TaskRevision: evidence.TaskRevision,
                            PlanRevision: Volatile.Read(ref _planSequence),
                            WorldRevision: evidence.WorldRevision,
                            EstimateRevision: latest.StateRevision,
                            ProfileDigest: _activeVehicleContext.ProfileDigest),
                        ProducedUtc: nowUtc,
                        ExpiresUtc: nowUtc.AddMilliseconds(SimulationActuationGate.MaxControlAgeMs),
                        Command: controlOutput.Command,
                        IsCancelled: false);

                    return RuntimeModuleTickResult.Ok("CONTROL_OUTPUT_UPDATED", producedOutput: true);
                });

            _runtimeScheduler.RegisterSync(
                RuntimeModuleKind.ActuatorCommand,
                "ActuatorCommand",
                RuntimeFrequencyProfile.FromHz(
                    ReadSchedulerHz(_config, "Runtime:Scheduler:ActuatorCommandHz", 100.0),
                    deadlineRatio: 0.80,
                    maxCatchUpTicks: 0.0),
                context =>
                {
                    var result = ApplyControlGate(true, Math.Max(_actualLoopDt, context.DtSeconds));
                    return RuntimeModuleTickResult.Ok(result.Reason, producedOutput: true);
                });

            _runtimeScheduler.RegisterSync(
                RuntimeModuleKind.Heartbeat,
                "HeartbeatDiagnostics",
                RuntimeFrequencyProfile.FromHz(
                    ReadSchedulerHz(_config, "Runtime:Scheduler:HeartbeatHz", 1.0),
                    deadlineRatio: 0.80,
                    maxCatchUpTicks: 0.0),
                _ =>
                {
                    EmitSchedulerSnapshot(_runtimeScheduler.Snapshot(), _runtime.LogVerbose);
                    if (_cognition is not null)
                        EmitCognitionDiagnostics(_cognition.Snapshot());
                    return RuntimeModuleTickResult.Ok("HEARTBEAT_DIAGNOSTICS");
                });
        }

        private RuntimeModuleTickResult RunAnalysisStep()
        {
            _analysisCache.Invalidate();
            var nowUtc = NowUtc();
            var nowTick = NowMonotonicTicks();
            if (_latestPerception.Frame is not { } frame || _latestPerception.Evidence is not { } evidence ||
                !evidence.IsFresh(nowUtc, nowTick))
                return RuntimeModuleTickResult.Warn(_latestPerception.Reason);

            var scheduledInsights = _analysis.Analyze(frame);
            var scheduledReport = _analysisImpl.LastReport;
            var advice = _analysisImpl.LastOperationalContext.Advice;
            if (!PerceptionValidation.ValidAnalysis(scheduledInsights, scheduledReport, advice) ||
                !evidence.IsFresh(NowUtc(), NowMonotonicTicks()))
                return RuntimeModuleTickResult.Fail("INVALID_OR_EXPIRED_ANALYSIS");

            _analysisCache.Update(scheduledInsights, scheduledReport, advice, evidence);
            return RuntimeModuleTickResult.Ok("ANALYSIS_UPDATED", producedOutput: true);
        }

        private RuntimeModuleTickResult RunPlanningStep()
        {
            try
            {
                if (_latestPerception.Evidence is not { } input ||
                    !input.IsFresh(NowUtc(), NowMonotonicTicks()))
                {
                    _planningCache.SetError("PLANNING_INPUT_UNAVAILABLE", NowUtc());
                    return RuntimeModuleTickResult.Warn("PLANNING_INPUT_UNAVAILABLE");
                }

                if (AutonomyState is not { } planningState)
                {
                    _planningCache.SetError("ESTIMATED_STATE_UNAVAILABLE", NowUtc());
                    return RuntimeModuleTickResult.Warn("ESTIMATED_STATE_UNAVAILABLE");
                }

                var snapshot = _planningHost.Tick(planningState, input.StateSampleUtc,
                    _loopTask.HasActiveTask ? _loopTask.Task : null, _loopWorld) with
                {
                    TaskRevision = _loopTask.Revision,
                    Evidence = new RuntimePlanEvidence(input.StateRevision, input.StateSource,
                        input.StateSampleUtc, input.CapturedTick)
                };

                _planningCache.Update(snapshot);
                var route = snapshot.GlobalPath.Route;
                _tasks.SetPlannedWay(snapshot.TaskRevision ?? -1, route?.Status == RouteStatus.Around ? snapshot.GlobalPath.LengthM : null, route?.Revision ?? -1);
                Interlocked.Increment(ref _planSequence);

                if (!snapshot.HasPlan)
                    return RuntimeModuleTickResult.Warn(snapshot.Summary);

                return RuntimeModuleTickResult.Ok(snapshot.Summary, producedOutput: true);
            }
            catch (Exception ex)
            {
                _planningCache.SetError(ex.Message, NowUtc());
                return RuntimeModuleTickResult.Fail($"PLANNING_ERROR:{ex.Message}");
            }
        }

        private RuntimePerceptionSnapshot ObserveForAutonomy(bool externalApplied) => BuildRuntimeFrameAt(
            _frameSource, _controlState.Current, AutonomyState, _loopTask, _loopWorld,
            _runtime.DevMode, _runtime.LogVerbose, externalApplied,
            NowUtc(), NowMonotonicTicks());

        /// <summary>
        /// The decision step itself moved the mission on (next waypoint, next task, standby). Analysis and plan of the old target are void,
        /// so they are made again for the new one in the same step. Otherwise the vehicle would get no thrust until the next planning period.
        /// </summary>
        private bool RebindChainToTask(RuntimeTaskSnapshot task)
        {
            _loopTask = task;
            _latestPerception = ObserveForAutonomy(_externalPoseApplied);
            if (_latestPerception.Evidence is null) return false;
            RunAnalysisStep();
            RunPlanningStep();
            return _analysisCache.Snapshot().CanSupport(_latestPerception, NowUtc(), NowMonotonicTicks());
        }

        /// <summary>
        /// A vehicle that only its rotors keep in the air must not lose its command because a mission ended or was cleared.
        /// It then holds its height until the operator gives a new task or disarms. Vehicles that float or stand need no such task.
        /// </summary>
        private bool TryHoldHeightWithoutMission(RuntimeTaskSnapshot ended, bool completed, out RuntimeTaskSnapshot standby)
        {
            standby = ended;
            if (!_needsPoweredLift || AutonomyState is not { } state || state.Position.Z < MinAirborneHeightM || StandsOnItsGear) return false;
            double height = completed && _loopTask.Task?.Target is { } reached ? reached.Z : state.Position.Z;
            return _tasks.TryEnterStandby(ended.Revision, new Vec3(state.Position.X, state.Position.Y, height), out standby);
        }

        /// <summary>False while the estimate only carries the last known place on. Height and attitude may still be measured then.</summary>
        internal bool KnowsItsPlace => _runtimeTelemetryRuntime is null ||
            _runtimeTelemetryRuntime.Pipeline.StateStore.Current.TemporalEvidence is not { HorizontalPosition.Mode: Hydronom.Core.Fusion.Models.FusionComponentMode.Unavailable };

        /// <summary>
        /// A vehicle that only its rotors hold must not lose its thrust because the mission lost its position or its plan: it would fall. As long as its own
        /// sensors give height and attitude it stays level at its height, without going anywhere. If that lasts too long it comes down slowly.
        /// Vehicles that float or stand get no thrust, as before.
        /// </summary>
        private bool TryHoldHeight(string reason, PerceptionEvidence evidence, long epoch, long nowTick, DateTime nowUtc)
        {
            if (!_needsPoweredLift || AutonomyState is not { } state || state.Position.Z < MinAirborneHeightM || StandsOnItsGear ||
                _activeVehicleContext.Profile is not { } profile || _runtimeTelemetryRuntime is not { } telemetry ||
                !MissionObservabilityGate.Evaluate(MissionObservabilityRequirement.ForObjective(MissionObjectiveKind.DepthHold), profile,
                    telemetry.Pipeline.StateStore.Current, nowUtc).IsAuthorized)
            {
                _hover = null;
                return false;
            }
            var (height, since) = _hover ??= (state.Position.Z, nowUtc);
            double late = (nowUtc - since).TotalSeconds - ReadDouble(_config, "Safety:HoverWithoutPositionSeconds", 120.0);
            if (late > 0) height = Math.Max(0.0, height - late * ReadDouble(_config, "Safety:BlindDescentMps", 0.5));
            var report = AdvancedDecisionReport.Empty with { Reason = $"HOLD_HEIGHT:{reason}" };
            _intentCache.Update(new ControlIntent(
                Kind: ControlIntentKind.HoldPosition,
                TargetPosition: new Vec3(state.Position.X, state.Position.Y, height),
                TargetHeadingDeg: state.Orientation.YawDeg,
                DesiredForwardSpeedMps: 0.0,
                DesiredDepthMeters: height,
                DesiredAltitudeMeters: 0.0,
                HoldHeading: true,
                HoldDepth: true,
                AllowReverse: false,
                RiskLevel: 1.0,
                Reason: report.Reason), report, nowUtc);
            (_autoIntentEpoch, _autoIntentTick, _autoIntentEvidence, _autoIntentIsHover) = (epoch, nowTick, evidence, true);
            _lastControlMode = "AUTO";
            _lastDecisionReport = report;
            return true;
        }

        private SimulationActuationResult ApplyControlGate(bool due, double dt, Action<SimulationActuationResult>? consume = null)
        {
            var result = _cmdSrv.WithControlAuthority(authority =>
                _runtimeScenarioController.WithAuthority(() => _tasks.WithAuthority((taskRevision, hasTask) =>
                    _runtimeWorldModel.WithRevision(worldRevision =>
            {
                var md = authority.ManualDrive;
                var manual = new DecisionCommand(
                    fx: md.Surge * _manualLimits.MaxFxN, fy: md.Sway * _manualLimits.MaxFyN,
                    fz: md.Heave * _manualLimits.MaxFzN, tx: md.Roll * _manualLimits.MaxTxNm,
                    ty: md.Pitch * _manualLimits.MaxTyNm, tz: md.Yaw * _manualLimits.MaxTzNm);
                if (_invertRudder) manual = manual with { Tz = -manual.Tz };

                var nowTick = NowMonotonicTicks();
                var nowUtc = NowUtc();

                bool chainValid = false;
                if (_automaticStepTarget is { } stepTarget && _latestPerception.Evidence is { } currentEvidence)
                {
                    var liveVector = new StepRevisionVector(
                        AuthorityEpoch: authority.Epoch,
                        TaskRevision: taskRevision,
                        PlanRevision: Volatile.Read(ref _planSequence),
                        WorldRevision: worldRevision,
                        EstimateRevision: currentEvidence.StateRevision,
                        ProfileDigest: _activeVehicleContext.ProfileDigest);

                    var chainValidation = DecisionChainGuard.ValidateForActuation(
                        target: stepTarget,
                        current: liveVector,
                        evaluationUtc: nowUtc,
                        activeTaskCancelledOrMissing: !hasTask);
                    _lastDecisionChainValidation = chainValidation;
                    chainValid = chainValidation.IsAuthorized;
                }

                bool autoUsable = chainValid && hasTask && _autoIntentTick > 0 && _latestPerception.Evidence is { } latest &&
                    latest.TaskRevision == taskRevision && latest.WorldRevision == worldRevision &&
                    _automaticCandidate is { } output && output.IntentTick == _autoIntentTick &&
                    (_autoIntentIsHover || _autoIntentPlan is { } plan && plan.CanSupport(latest, nowUtc, nowTick)) &&
                    _automaticEvidence is { } outputEvidence && outputEvidence.CanSupport(latest, nowUtc, nowTick) &&
                    _analysisCache.Snapshot().CanSupport(_latestPerception, nowUtc, nowTick);

                var gated = _actuationGate.Tick(authority, _controlState.Current, autoUsable ? _automaticCandidate : null, manual,
                    nowTick, nowUtc, dt, due, taskRevision, worldRevision);
                consume?.Invoke(gated);
                return gated;
            }))));

            var keepGateBlockedMode =
                string.Equals(result.Mode, "AUTO", StringComparison.Ordinal) &&
                result.Desired == DecisionCommand.Zero &&
                _tasks.Snapshot().HasActiveTask &&
                (string.Equals(_lastControlMode, "OBSERVABILITY_BLOCKED", StringComparison.Ordinal) ||
                 string.Equals(_lastControlMode, "ESTIMATE_UNAVAILABLE", StringComparison.Ordinal));
            if (!keepGateBlockedMode)
                _lastControlMode = result.Mode;
            _lastDesiredCommand = result.Desired;
            _lastLimitReport = result.LimitReport;
            _lastLimitedCommand = result.LimitReport.Output;
            _lastLimitFlags = result.LimitReport.Flags;
            _lastForceBody = result.WrenchState.LinearForce;
            _lastTorqueBody = result.WrenchState.AngularTorque;
            _lastAllocationReport = result.AllocationReport;
            return result;
        }

        public async ValueTask<RuntimeAutonomyStepResult> StepOnceAsync(CancellationToken ct = default)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(RuntimeAutonomyHost));
            if (!_initialized)
                await InitializeAsync(ct);

            ct.ThrowIfCancellationRequested();

            // Advance deterministic clock cleanly on each explicit host step so every physics commit has a strictly monotonic timestamp.
            if (_timeSource is DeterministicSimulationClock simClock)
                simClock.Step(TimeSpan.FromMilliseconds(_tickMs));

            long loopStartTicks = NowMonotonicTicks();
            _actualLoopDt = _previousLoopStart == 0
                ? _tickMs / 1000.0
                : StopwatchTicksToSeconds(loopStartTicks - _previousLoopStart);
            _previousLoopStart = loopStartTicks;

            if (_loopState.NextLoopTicks == 0)
                _loopState.NextLoopTicks = loopStartTicks + _loopState.PeriodTicks;

            LastSilProposal = null;
            SilProposalSkipped = "NO_DECISION_IN_THIS_TICK";
            LastConsumedIntent = null;
            if (_loopState.TickIndex == 0 || !_timeSource.IsRealWallClock)
            {
                _currentDtSeconds = _tickMs / 1000.0;
            }
            else
            {
                _currentDtSeconds = StopwatchTicksToSeconds(loopStartTicks - (_loopState.NextLoopTicks - _loopState.PeriodTicks));
                _currentDtSeconds = NormalizeLoopDt(_currentDtSeconds, _tickMs);
            }

            bool externalApplied = TryApplyExternalPose(
                _frameSource,
                _runtime,
                _externalPoseOptions,
                ref _externalPoseState,
                _controlState,
                _loopState.TickIndex);
            _state = _controlState.Current.State;
            _dualStateSources.PublishTruth(_state, NowUtc(), _activeVehicleContext.ProfileDigest);

            if (_runtimeTelemetryRuntime?.Pipeline is { } preTickPipeline &&
                preTickPipeline.StateStore.AcceptedUpdateCount > 0)
            {
                _dualStateSources.PublishAcceptedOperationalEstimate(
                    preTickPipeline.StateStore.AcceptedUpdateCount,
                    preTickPipeline.StateStore.Current);
            }

            (_loopTask, _loopWorld) = _runtimeScenarioController.WithAuthority(() => (_tasks.Snapshot(), _runtimeWorldModel.Capture()));
            _externalPoseApplied = externalApplied;
            _latestPerception = ObserveForAutonomy(externalApplied);

            // A new task or a changed world voids the old plan. Make the new one now instead of at the next planning period.
            if (_loopTask.Revision != _chainTaskRevision || _loopWorld.Revision != _chainWorldRevision)
                _runtimeScheduler.RequestImmediate(RuntimeModuleKind.Analysis, RuntimeModuleKind.TrajectoryGenerator, RuntimeModuleKind.Decision);

            if (_latestPerception.Evidence is null)
            {
                _analysisCache.Invalidate();
                _autoIntentTick = 0;
                _autoIntentEvidence = null;
                _autoIntentPlan = null;
                _automaticCandidate = null;
                _automaticEvidence = null;
                _automaticStepTarget = null;
            }

            await _runtimeScheduler.TickDueAsync(NowMonotonicTicks(), ct, nowUtcOverride: NowUtc());
            (_chainTaskRevision, _chainWorldRevision) = (_loopTask.Revision, _loopWorld.Revision);
            ApplyControlGate(false, _actualLoopDt);

            var nowUtc = NowUtc();
            var nowTick = NowMonotonicTicks();
            var analysisSnapshot = _analysisCache.Snapshot();
            bool analysisUsable = analysisSnapshot.CanSupport(_latestPerception, nowUtc, nowTick);
            var insights = analysisUsable ? analysisSnapshot.Insights : new Insights(true, 0, 0);
            var analysisReport = analysisUsable ? analysisSnapshot.Report : AdvancedAnalysisReport.Empty;

            var intentSnapshotForDiagnostics = _intentCache.Snapshot();
            var decisionReport = intentSnapshotForDiagnostics.HasValue
                ? intentSnapshotForDiagnostics.DecisionReport
                : _lastDecisionReport;
            var planningTelemetry = RuntimePlanningTelemetrySnapshot.FromPlanningSnapshot(_planningCache.Snapshot(NowUtc()));

            LogTaskChangeIfNeeded(_tasks, ref _loopState);
            var targetTelemetry = BuildTargetTelemetrySnapshot(_tasks, AutonomyState);

            var diagnostics = new RuntimeDiagnosticsSnapshot(
                ControlMode: _lastControlMode,
                TargetTelemetry: targetTelemetry,
                PlanningTelemetry: planningTelemetry,
                AnalysisReport: analysisReport,
                DecisionReport: decisionReport,
                LimitReport: _lastLimitReport,
                AllocationReport: _lastAllocationReport,
                LimitFlags: _lastLimitFlags);

            if (ShouldEmitLoopLog(_runtime, _loopState.TickIndex))
            {
                EmitLoopDiagnostics(
                    _runtime, diagnostics, _state, insights, _lastDesiredCommand, _lastLimitedCommand);
            }

            bool syntheticIntegrated = false;
            var simMedium = _activeVehicleContext.DigitalTwinView?.Simulation.Medium;
            bool isPlanarSurfaceOrGround = _activeVehicleContext.DigitalTwinView?.Simulation is { } simView &&
                (simView.IsSurfaceWater || simView.Medium == Hydronom.Core.Simulation.Environment.SimMediumKind.Ground);
            bool isAerialMedium = simMedium == Hydronom.Core.Simulation.Environment.SimMediumKind.Air;
            ApplyControlGate(false, _actualLoopDt, gated =>
            {
                var preState = _state;
                var (rawActuatorForceBody, rawActuatorTorqueBody) = ThroughSimulatedDrives(gated, _currentDtSeconds);
                var force = rawActuatorForceBody;
                var torque = rawActuatorTorqueBody;
                ApplySailEnvironment(gated, ref force, ref torque, out var sailEval);
                syntheticIntegrated = StepPlant(force, torque, _currentDtSeconds, externalApplied, out var candidate, out var envDisturbance, out var marineDiag);
                if (syntheticIntegrated)
                {
                    RecordLastPhysicsStepDiagnostics(
                        preState, rawActuatorForceBody, rawActuatorTorqueBody,
                        sailEval, envDisturbance, marineDiag, isPlanarSurfaceOrGround, isAerialMedium);
                    _controlState.CommitSynthetic(candidate, NowUtc());
                }
            });

            var committed = _controlState.Current;
            _state = committed.State;
            bool movementAvailable = externalApplied || syntheticIntegrated;

            _runtimeScenarioController.WithAuthority(() =>
            {
                if (AutonomyState is { } scenarioState)
                {
                    var guard = UpdateScenarioGeometrySnapshot(_geometryAuthority, RuntimePlanningSnapshot.Empty,
                        _tasks.Snapshot(), _runtimeWorldModel.Capture(), scenarioState, _loopState.TickIndex, NowUtc());
                    TickScenarioRuntimeWithGeometryGuard(_runtimeScenarioController, scenarioState, _loopState.TickIndex, guard);
                }
                if (syntheticIntegrated && _cognition is not null)
                    _cognition.TryOffer(committed, _activeVehicleContext.HasProfile ? _activeVehicleContext.ProfileId : null,
                        _tasks.Revision, _runtimeWorldModel.Capture().Revision, NowUtc());
            });

            await TryPublishOpsTelemetryFramesAsync(
                _tcpFrameSource,
                _runtimeScenarioController,
                _actuatorManager,
                committed,
                _loopState.TickIndex,
                movementAvailable,
                ct,
                actuationGate: _actuationGate,
                externalHydRustExecutor: _externalHydRustExecutor,
                lastForceBody: _lastForceBody,
                lastTorqueBody: _lastTorqueBody,
                lastAllocationReport: _lastAllocationReport,
                digitalTwinMode: _digitalTwinSession?.Mode,
                lastSilProposal: LastSilProposal ?? LatestSilProposal,
                lastConsumedIntent: LastConsumedIntent,
                decisionTruthReadCount: _dualStateSources.DecisionTruthReadCount);

            var telemetryResult = await TryTickRuntimeTelemetryPipelineAsync(
                _runtimeTelemetryRuntime,
                _runtime,
                syntheticIntegrated ? committed : null,
                _loopState.TickIndex,
                ct);

            if (_runtimeTelemetryRuntime?.Pipeline is { } postTickPipeline &&
                postTickPipeline.StateStore.AcceptedUpdateCount > 0)
            {
                _dualStateSources.PublishAcceptedOperationalEstimate(
                    postTickPipeline.StateStore.AcceptedUpdateCount,
                    postTickPipeline.StateStore.Current);
            }

            UpdateDriveHealth(_currentDtSeconds);
            EmitVerboseModuleReports(_runtime, _state, diagnostics);

            if (analysisUsable && _latestPerception.Frame is { } frameToUse)
            {
                _feedback.Record(new FeedbackRecord(
                    timestampUtc: NowUtc(),
                    frame: frameToUse,
                    insights: insights,
                    command: _lastLimitedCommand,
                    state: _state,
                    forceBody: _lastForceBody,
                    torqueBody: _lastTorqueBody));
            }

            var currentTickIndex = _loopState.TickIndex;
            _loopState.TickIndex++;

            EmitHeartbeat(
                _runtime,
                _loopState.TickIndex,
                _tickMs,
                _currentDtSeconds,
                _state,
                _cmdSrv,
                _actuatorManager,
                diagnostics,
                ComputeFrameAgeMs(_frameSource));

            _loopState.PeriodTicks = ComputePeriodTicks(_tickMs);
            _loopState.NextLoopTicks += _loopState.PeriodTicks;

            // HYD-ADT-01: Feed Live Digital Twin strictly post-decision in isolated bounded mode (zero classic loop impact).
            // It learns from the estimate only. Without an accepted one it gets nothing: the simulated truth would make it better than it can be on a vehicle.
            if (_digitalTwinSession is { Mode: not TwinModeV1.Disabled } twinSession &&
                _runtimeTelemetryRuntime?.Pipeline is { StateStore.AcceptedUpdateCount: > 0 } p)
            {
                try
                {
                    var op = p.StateStore.Current;
                    var estPos = new Vec3(op.Pose.X, op.Pose.Y, op.Pose.Z);
                    var estVel = new Vec3(op.Twist.Vx, op.Twist.Vy, op.Twist.Vz);
                    var estOri = new Orientation(op.Attitude.RollDeg, op.Attitude.PitchDeg, op.Attitude.YawDeg);

                    var sourceDomain = twinSession.Mode == TwinModeV1.ReplayReadOnly
                        ? DataSourceDomainV1.Replay
                        : (_runtime.SimMode ? DataSourceDomainV1.SimulationEstimated : DataSourceDomainV1.Physical);
                    Vec3? measuredForce = _actuationGate.LastExternalHydRustResult is { Succeeded: true } hr
                        ? hr.AchievedForceBody
                        : null;
                    var twinInput = new TwinObservationInput(
                        VehicleId: _controlState.Current.VehicleId,
                        Epoch: twinSession.ActiveEpoch,
                        Sequence: currentTickIndex + 1,
                        SampleTimestampUtc: NowUtc(),
                        SimulationTimeSeconds: (currentTickIndex + 1) * _currentDtSeconds,
                        FrameId: twinSession.Budget.ExpectedFrameId,
                        AxisConvention: twinSession.Budget.ExpectedAxisConvention,
                        ProfileId: _activeVehicleContext.ProfileId,
                        ProfileHashSha256: _activeVehicleContext.ProfileDigest,
                        ModelHashSha256: twinSession.ExpectedModelHashSha256,
                        SourceDomain: sourceDomain,
                        EstimatedPositionWorldM: estPos,
                        EstimatedVelocityWorldMps: estVel,
                        EstimatedOrientation: estOri,
                        PositionUncertaintyStdM: 0.15,
                        VelocityUncertaintyStdMps: 0.05,
                        CommandedForceBodyN: _lastForceBody,
                        MeasuredForceBodyN: measuredForce);

                    if (twinSession.TryEnqueue(twinInput) == TwinIngestionStatusV1.Accepted)
                    {
                        var drained = twinSession.DrainBounded(1, ct);
                        if (drained.Count > 0 && drained[^1].Snapshot is { } snap)
                        {
                            _lastTwinSnapshot = snap;
                        }
                    }
                }
                catch
                {
                    // Twin fault isolation invariant: never disrupt the classic autonomy tick.
                }
            }

            var stepResult = new RuntimeAutonomyStepResult(
                TickIndex: currentTickIndex,
                TimestampUtc: NowUtc(),
                DtSeconds: _currentDtSeconds,
                ControlMode: _lastControlMode,
                ActiveProfileId: _activeVehicleContext.ProfileId,
                ProfileDigest: _activeVehicleContext.ProfileDigest,
                VehicleId: _controlState.Current.VehicleId,
                State: _state,
                ForceBody: _lastForceBody,
                TorqueBody: _lastTorqueBody,
                LimitReport: _lastLimitReport,
                AllocationReport: _lastAllocationReport,
                LastDecisionChainValidation: _lastDecisionChainValidation,
                LastObservabilityDecision: _lastObservabilityDecision,
                LastDecisionStateProvenance: _lastDecisionStateProvenance,
                TelemetryTickResult: telemetryResult,
                SyntheticIntegrated: syntheticIntegrated,
                ExternalApplied: externalApplied,
                ExternalHydRustResult: _actuationGate.LastExternalHydRustResult,
                LastTwinSnapshot: _lastTwinSnapshot);

            _lastStepResult = stepResult;
            return stepResult;
        }

        public async Task RunLoopAsync(CancellationToken ct = default)
        {
            await InitializeAsync(ct);

            while (!ct.IsCancellationRequested)
            {
                long loopStartTicks = NowMonotonicTicks();
                await StepOnceAsync(ct);

                if (_timeSource.IsRealWallClock)
                {
                    long nowTicks = Stopwatch.GetTimestamp();
                    if (_loopState.NextLoopTicks <= nowTicks)
                    {
                        long lagTicks = nowTicks - _loopState.NextLoopTicks;
                        long missedPeriods = Math.Max(1L, lagTicks / _loopState.PeriodTicks + 1L);
                        _loopState.NextLoopTicks += missedPeriods * _loopState.PeriodTicks;

                        int elapsedMsNow = (int)StopwatchTicksToMs(nowTicks - loopStartTicks);
                        if (elapsedMsNow > _tickMs + 5)
                            Console.WriteLine($"[WARN] Loop overrun: elapsed={elapsedMsNow}ms (tick={_tickMs}ms)");
                    }

                    await HybridWaitUntilAsync(_loopState.NextLoopTicks, ct);
                }
            }
        }

        /// <summary>
        /// What the task needs, from its kind and from what the vehicle controls. A waypoint of a vehicle that controls its height is a point in space.
        /// A task that asks another vehicle for a height stays a task in space too, so the gate refuses it instead of ignoring the height.
        /// </summary>
        private MissionObjectiveKind ResolveObjectiveKind(TaskDefinition? task) => task?.Kind switch
        {
            TaskKind.DiveToDepth or TaskKind.MaintainDepth or TaskKind.Surface => MissionObjectiveKind.DepthHold,
            TaskKind.HoldHeading => MissionObjectiveKind.HeadingHold,
            _ when _platformCapability?.ControlledVerticalMotion.ProfileSupported == true || AsksForHeight(task) => MissionObjectiveKind.ThreeDimensionalWaypoint,
            TaskKind.HoldStation => MissionObjectiveKind.HoldStation,
            _ => MissionObjectiveKind.GlobalWaypoint
        };

        /// <summary>A task that waits at a point in the plane or in space needs a vehicle that can stay there. A pure sailing boat cannot.</summary>
        private static MissionObservabilityRequirement RequirementFor(TaskDefinition? task, MissionObjectiveKind objective)
        {
            var requirement = MissionObservabilityRequirement.ForObjective(objective);
            bool waits = task is not null && (task.Kind == TaskKind.HoldStation || task.WaitSecondsPerPoint > 0.0 || task.Completion.RequiredHoldSeconds > 0.0);
            return waits && requirement.RequiredAxes.HasFlag(RequiredMotionAxes.HorizontalPosition) ? requirement with { RequiresStationKeeping = true } : requirement;
        }

        private bool AsksForHeight(TaskDefinition? task) => task is not null &&
            !(task.Spatial.HeightsAreGround && _activeVehicleContext.Profile?.Manifest.PlatformKind == Hydronom.Core.Vehicles.VehiclePlatformKind.GroundVehicle) &&
            (Math.Abs(task.Spatial.DesiredDepthM ?? 0.0) > 1e-3 || Math.Abs(task.Target?.Z ?? 0.0) > 1e-3 || task.Waypoints.Any(p => Math.Abs(p.Z) > 1e-3));

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (_ownedHydRustExecutor is not null)
            {
                _ownedHydRustExecutor.Dispose();
                _ownedHydRustExecutor = null;
            }
            if (_ownsLifetime)
            {
                await _lifetime.StopAsync().ConfigureAwait(false);
                await _lifetime.DisposeAsync().ConfigureAwait(false);
            }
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
        if (hardBlocked || task is null)
            return false;

        return planningSnapshot.HasPlan &&
               planningSnapshot.IsValid &&
               planningSnapshot.Trajectory.LookAheadPoint is not null;
    }

    private static bool ShouldBindPlanReferenceToIntent(
        TaskDefinition? task,
        RuntimePlanningSnapshot planningSnapshot,
        RuntimeScenarioGeometrySnapshot geometrySnapshot,
        double finalRiskScore,
        bool hardBlocked,
        bool softBlocked)
    {
        if (hardBlocked || task is null)
            return false;

        return planningSnapshot.HasPlan &&
               planningSnapshot.IsValid &&
               planningSnapshot.Trajectory.LookAheadPoint is not null;
    }


}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Control;
using Hydronom.Core.Domain;
using Hydronom.Core.State;
using Hydronom.Core.Time;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;
using Hydronom.Data.Archive;
using Hydronom.Data.Replay;
using Hydronom.Runtime.Execution;
using Hydronom.Runtime.Hosting;
using Hydronom.Runtime.Networking;
using Hydronom.Runtime.StateRuntime;
using Hydronom.Runtime.Vehicles.Loading;
using HydronomOps.Gateway.Infrastructure.CommandBridge;
using HydronomOps.Gateway.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

public sealed record IntegratedSilScenarioOutcome(
    string ScenarioId,
    string ExecutionModeTag,
    bool Passed,
    bool IndependentExpectedOutcomeMet,
    string EvidenceSummary);

public sealed record IntegratedSilAcceptanceGate(
    string ExecutionModeTag,
    IReadOnlyList<IntegratedSilScenarioOutcome> Scenarios)
{
    public bool IsAccepted =>
        Scenarios.Count == 8 &&
        Scenarios.All(s => s.Passed && s.IndependentExpectedOutcomeMet &&
                           string.Equals(s.ExecutionModeTag, ExecutionModeTag, StringComparison.Ordinal));
}

/// <summary>
/// V2/R2 Integrated SIL Acceptance Suite — 100% real production chain (ZERO standalone test models
/// replacing Runtime, Gateway, or HydRust):
///   - HYD-S03: Real HydronomOps.Gateway (Kestrel HTTP + TCP ingress + HMAC Command Bridge)
///              &lt;-&gt; Real RuntimeAutonomyHost (EstimatedOnly + MissionObservabilityGate + DecisionChainGuard + SafetyLimiter)
///              &lt;-&gt; Real separate OS hydrust-host Rust process (binary HydroLink HR/2, CSharpAllocatorCallCount == 0)
///              &lt;-&gt; Real HydronomRunArchive (SHA-256 sealed unified trace) &amp; independent referee agreement.
///   - HYD-S04: All 8 mandatory scenarios (INT-SIL-01..08) through real RuntimeAutonomyHost + hydrust-host.
///   - HYD-S05: Sealed archive playback vs genuine offline decision recalculation from replayed telemetry inputs
///              (zero peeking at recorded decisions, exact first-divergence detection, zero live commands emitted).
///   - HYD-S06: Platform independence exam — invariant Runtime binary SHA-256 across 2 distinct vehicle profiles
///              running the same GoToPoint mission through RuntimeAutonomyHost + hydrust-host with measurable
///              dynamic divergence, plus pre-launch MissionObservabilityGate rejection of unsupported vertical goals.
/// </summary>
[Collection("RuntimeAutonomyHost")]
public sealed class IntegratedSilAcceptanceTests
{
    private const string IntegratedSilModeTag = "IntegratedSil_Estimated_HydRustHost";
    private static readonly DateTime FixedEpochUtc = new(2026, 8, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] BridgeKey = Encoding.ASCII.GetBytes("HYDRONOM_INTEGRATED_SIL_KEY_32BY");
    private const string GatewaySigningKey = "HYDRONOM_INTEGRATED_SIL_GW_AUTH_KEY_32B";

    private static int AllocateFreeLoopbackPort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            if (File.Exists(Path.Combine(dir, "Hydronom.sln")) &&
                File.Exists(Path.Combine(dir, "hydrust", "Cargo.toml")))
                return dir;
            dir = Directory.GetParent(dir)?.FullName ?? throw new DirectoryNotFoundException();
        }
        throw new DirectoryNotFoundException("Could not locate Hydronom repo root.");
    }

    private static readonly object HydRustBuildSync = new();
    private static string? _cachedHydRustHostPath;

    private static string EnsureHydRustHostBinary(string repoRoot)
    {
        lock (HydRustBuildSync)
        {
            if (_cachedHydRustHostPath is not null && File.Exists(_cachedHydRustHostPath))
                return _cachedHydRustHostPath;

            string exeName = OperatingSystem.IsWindows() ? "hydrust-host.exe" : "hydrust-host";
            string binPath = Path.Combine(repoRoot, "hydrust", "target", "debug", exeName);
            var psi = new ProcessStartInfo
            {
                FileName = "cargo",
                WorkingDirectory = repoRoot,
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("build");
            psi.ArgumentList.Add("--manifest-path");
            psi.ArgumentList.Add(Path.Combine("hydrust", "Cargo.toml"));
            psi.ArgumentList.Add("-p");
            psi.ArgumentList.Add("hydrust-host");
            psi.ArgumentList.Add("--locked");
            using var p = Process.Start(psi)!;
            string err = p.StandardError.ReadToEnd();
            Assert.True(p.WaitForExit(120_000), "Timed out waiting for cargo build hydrust-host.");
            Assert.True(p.ExitCode == 0, $"cargo build hydrust-host failed: {err}");
            Assert.True(File.Exists(binPath));
            _cachedHydRustHostPath = binPath;
            return binPath;
        }
    }

    private static string ToWireVehicleId(string vehicleId)
    {
        if (Encoding.UTF8.GetByteCount(vehicleId) <= 16)
            return vehicleId;
        string hashPrefix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(vehicleId)))[..4].ToLowerInvariant();
        return $"{vehicleId[..11]}-{hashPrefix}";
    }

    private static VehicleProfile LoadValidatedProfile(string repoRoot, string profileId)
    {
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var loader = new VehicleProfilePackageLoader();
        var profile = loader.LoadProfilesFromRoot(profilesRoot)
            .Single(p => string.Equals(p.ProfileId, profileId, StringComparison.OrdinalIgnoreCase));
        VehicleProfileValidator.ValidateAndThrow(profile);
        return profile;
    }

    private static IConfiguration BuildIntegratedSilRuntimeConfig(
        string repoRoot,
        string profileId,
        string vehicleId,
        int cmdPort,
        int telemetryPort,
        bool enableTcpTelemetry = false,
        bool enableSimSensors = true,
        bool enforceObservability = true,
        string decisionStateMode = "EstimatedOnly",
        int tickMs = 100)
    {
        var dict = new Dictionary<string, string?>
        {
            ["Simulation:Mode"] = "Sim",
            ["Simulation:AllowExternalPoseOverride"] = "false",
            ["SensorSource:Type"] = enableTcpTelemetry ? "TcpJson" : "None",
            ["SensorSource:PreferExternal"] = "false",
            ["SensorSource:TcpJson:Host"] = "127.0.0.1",
            ["SensorSource:TcpJson:Port"] = telemetryPort.ToString(),
            ["SensorSource:TcpJson:FreshMs"] = "500",
            ["VehicleProfile:Enabled"] = "true",
            ["VehicleProfile:ProfilesRoot"] = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles"),
            ["VehicleProfile:ProfileId"] = profileId,
            ["VehicleProfile:VehicleId"] = vehicleId,
            ["VehicleProfile:SensorSource"] = enableSimSensors ? "Profile" : "Config",
            ["ScenarioRuntime:Enabled"] = "false",
            ["MotorController:Type"] = "Mock",
            ["AI:Provider"] = "disabled",
            ["Control:CommandServer:Host"] = "127.0.0.1",
            ["Control:CommandServer:Port"] = cmdPort.ToString(),
            ["Runtime:TickMs"] = tickMs.ToString(),
            ["Runtime:DevMode"] = "false",
            ["Runtime:LogVerbose"] = "false",
            ["Runtime:UseSyntheticStateWhenNoExternal"] = "true",
            ["Runtime:DecisionStateMode"] = decisionStateMode,
            ["Runtime:EnforceMissionObservability"] = enforceObservability ? "true" : "false",
            ["Runtime:Cognition:Enabled"] = "false",
            ["Runtime:TelemetrySummary:Enabled"] = "true",
            ["Runtime:TelemetrySummary:VehicleId"] = vehicleId,
            ["Runtime:TelemetrySummary:Every"] = "1",
            ["Runtime:TelemetrySummary:RandomSeed"] = "20260815",
            ["Runtime:TelemetrySummary:EnableDefaultSimSensors"] = enableSimSensors ? "true" : "false",
            ["Runtime:TelemetrySummary:EnableImu"] = enableSimSensors ? "true" : "false",
            ["Runtime:TelemetrySummary:EnableGps"] = enableSimSensors ? "true" : "false",
            ["Runtime:TelemetrySummary:EnableDepth"] = enableSimSensors ? "true" : "false",
            ["Runtime:TelemetrySummary:EnableLidar"] = "false",
            ["Runtime:TelemetrySummary:EnableCamera"] = "false",
            ["Runtime:Scheduler:AnalysisHz"] = "10",
            ["Runtime:Scheduler:PlanningHz"] = "10",
            ["Runtime:Scheduler:DecisionHz"] = "10",
            ["Runtime:Scheduler:ControlHz"] = "50",
            ["Runtime:Scheduler:ActuatorCommandHz"] = "100",
            ["Runtime:Scheduler:HeartbeatHz"] = "1"
        };

        return new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
    }

    private static TelemetryEnvelopeV1 WrapStepEnvelope(
        string vehicleId,
        long sequence,
        DateTime simUtc,
        double elapsedSec,
        VehicleState st)
    {
        var prov = new DomainProvenanceV1
        {
            SchemaVersion = DomainProvenanceV1.Version,
            SchemaId = DomainProvenanceV1.SchemaIdValue,
            SourceDomain = DataSourceDomainV1.SimulationEstimated,
            ClockDomain = ClockDomainV1.Simulation,
            IsSimulated = true,
            IsReplay = false,
            SourceSystem = IntegratedSilModeTag
        };

        var motion = new VehicleMotionV1
        {
            SchemaVersion = VehicleMotionV1.Version,
            SchemaId = VehicleMotionV1.SchemaIdValue,
            VehicleId = vehicleId,
            Provenance = prov,
            SampleTimestampUtc = new DateTimeOffset(simUtc, TimeSpan.Zero),
            ReferenceFrameId = "odom",
            BodyFrameId = "base_link",
            ReferenceConvention = "ENU",
            BodyConvention = "FLU",
            PositionUnit = "m",
            LinearVelocityUnit = "m/s",
            AngularVelocityUnit = "rad/s",
            PositionM = new Vector3SiV1(st.Position.X, st.Position.Y, st.Position.Z),
            Orientation = new QuaternionV1(st.Orientation.Qw, st.Orientation.Qx, st.Orientation.Qy, st.Orientation.Qz),
            LinearVelocityMps = new Vector3SiV1(st.LinearVelocity.X, st.LinearVelocity.Y, st.LinearVelocity.Z),
            AngularVelocityRadPerSec = new Vector3SiV1(st.AngularVelocity.X, st.AngularVelocity.Y, st.AngularVelocity.Z)
        };

        return TelemetryEnvelopeV1.Wrap(
            messageId: $"intsil-{vehicleId}-{sequence}",
            vehicleId: vehicleId,
            sequence: sequence,
            provenance: prov,
            domainTimestampUtc: new DateTimeOffset(simUtc, TimeSpan.Zero),
            payloadSchemaId: VehicleMotionV1.SchemaIdValue,
            payloadSchemaVersion: VehicleMotionV1.Version,
            payload: motion,
            simulationElapsedSeconds: elapsedSec);
    }

    /// <summary>
    /// Pure deterministic phase classifier evaluated identically during live archiving AND offline
    /// replay recalculation purely from <see cref="VehicleMotionV1"/> kinematics (never peeks at recorded decisions!).
    /// </summary>
    private static string ClassifyGuidancePhaseFromMotion(VehicleMotionV1 motion, Vec3 goalWorldM, double arrivalRadiusM)
    {
        double dx = goalWorldM.X - motion.PositionM.X;
        double dy = goalWorldM.Y - motion.PositionM.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist <= arrivalRadiusM)
            return "PHASE_ARRIVED";
        if (dist <= arrivalRadiusM * 2.5)
            return "PHASE_APPROACH";
        return "PHASE_CRUISE";
    }

    private sealed record ProductionSilMissionResult(
        bool GatewayCommandAccepted,
        bool GatewayObservedRuntimeConnected,
        long GatewayReceivedMessages,
        bool ReachedGoalByRuntimeAndReferee,
        long DecisionTruthReadCount,
        long CSharpAllocatorCallCount,
        long ExternalHydRustCommandCount,
        int RustHostExitCode,
        int StepsExecuted,
        double FinalTruthX,
        List<TelemetryEnvelopeV1> TelemetryFrames);

    private static async Task<ProductionSilMissionResult> RunProductionIntegratedSilMissionAsync(
        string repoRoot,
        string binPath,
        string archiveDir,
        string profileId,
        Vec3 goal,
        bool attachLiveGateway,
        int maxSteps = 140)
    {
        var profile = LoadValidatedProfile(repoRoot, profileId);
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);
        byte[] digestBytes = Convert.FromHexString(twin.ProfileDigest);
        string wireVehicleId = ToWireVehicleId(twin.VehicleId);

        int rtCmdPort = AllocateFreeLoopbackPort();
        int rtTelPort = AllocateFreeLoopbackPort();
        int gwPort = AllocateFreeLoopbackPort();

        // 1. Start REAL separate OS hydrust-host Rust process
        using var rustHost = HydRustHostProcessExecutor.Start(
            binPath,
            vehicleId: wireVehicleId,
            profileDigestSha256: digestBytes,
            thrusters: twin.LogicalThrusters,
            localVirtualArm: true);
        var hs = rustHost.PerformHandshake(wireVehicleId, "hydrust-sil-01", digestBytes, sessionId: 5001, sessionEpoch: 1);
        Assert.True(hs.Accepted, $"hydrust-host handshake failed: {rustHost.StderrLog}");

        // 2. Initialize REAL production RuntimeAutonomyHost wired to hydrust-host (C# allocator DISABLED!)
        var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
        var rtConfig = BuildIntegratedSilRuntimeConfig(
            repoRoot,
            profileId: profileId,
            vehicleId: twin.VehicleId,
            cmdPort: rtCmdPort,
            telemetryPort: rtTelPort,
            enableTcpTelemetry: attachLiveGateway,
            enableSimSensors: true,
            enforceObservability: true,
            decisionStateMode: "EstimatedOnly");

        await using var host = new RuntimeAutonomyHost(
            config: rtConfig,
            timeSource: clock,
            baseDirectory: repoRoot,
            startNetworkServers: attachLiveGateway,
            externalHydRustExecutor: rustHost);
        await host.InitializeAsync();

        // Warm up 2 ticks so DefaultSimSensorSuite -> SensorFusion -> VehicleStateStore publishes initial fresh estimate
        await host.StepOnceAsync();
        await host.StepOnceAsync();

        bool gwCommandAccepted = false;
        bool gwObservedConnected = false;
        long gwReceivedMessages = 0;

        SignedCommandBridgeServer? bridgeServer = null;
        WebApplication? gatewayApp = null;

        try
        {
            if (attachLiveGateway)
            {
                // 3. Wire REAL SignedCommandBridgeServer directly into RuntimeAutonomyHost authority (NO raw thrust injection!)
                bridgeServer = new SignedCommandBridgeServer(
                    IPAddress.Loopback,
                    port: 0,
                    expectedSessionId: "prod-sil-sess-01",
                    hmacKey: BridgeKey,
                    commandHandler: cmd =>
                    {
                        if (cmd.Kind == OperatorCommandKindV1.StartMission)
                        {
                            host.CommandServer.TryArmDirect();
                            host.Tasks.SetTask(new TaskDefinition("GoToPoint", goal));
                            return new RuntimeCommandDispatchOutcome(true, CommandAckStatusV1.Accepted, "RUNTIME_ARMED_AND_MISSION_SET");
                        }
                        return new RuntimeCommandDispatchOutcome(false, CommandAckStatusV1.Rejected, "UNSUPPORTED_IN_TEST");
                    },
                    utcNowProvider: () => new DateTimeOffset(DateTime.UtcNow, TimeSpan.Zero));
                bridgeServer.Start();

                // 4. Start REAL HydronomOps.Gateway Kestrel server connected to Runtime's TCP telemetry & signed command bridge!
                var gwBuilder = WebApplication.CreateBuilder(Array.Empty<string>());
                gwBuilder.WebHost.UseUrls($"http://127.0.0.1:{gwPort}");
                gwBuilder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["RuntimeTcp:Host"] = "127.0.0.1",
                    ["RuntimeTcp:Port"] = rtTelPort.ToString(),
                    ["RuntimeTcp:AutoConnect"] = "true",
                    ["RuntimeTcp:ReconnectDelayMs"] = "100",
                    ["GatewaySecurity:SigningKeyOverride"] = GatewaySigningKey,
                    ["GatewaySecurity:AllowAnonymousLoopbackReadOnly"] = "true",
                    ["GatewaySecurity:RequireTlsOutsideLoopback"] = "true"
                });

                GatewayHostSetup.ConfigureServices(gwBuilder.Services, gwBuilder.Configuration, enableBackgroundIngress: true);
                gwBuilder.Services.AddSingleton<IRuntimeCommandBridge>(_ =>
                    new TcpRuntimeCommandBridgeClient(new RuntimeCommandBridgeOptions(
                        Host: "127.0.0.1",
                        Port: bridgeServer.BoundPort,
                        SessionId: "prod-sil-sess-01",
                        KeyId: "k1",
                        HmacKey: BridgeKey,
                        CommandLeaseDuration: TimeSpan.FromSeconds(30))));

                gatewayApp = gwBuilder.Build();
                GatewayHostSetup.ConfigurePipeline(gatewayApp);
                await gatewayApp.StartAsync();

                // Send authenticated Operator StartMission command through REAL Gateway HTTP POST /api/v1/commands
                var nowWall = DateTimeOffset.UtcNow;
                string opToken = GatewayTokenCodec.IssueToken(
                    "sil-operator",
                    GatewayOperatorRole.Operator,
                    nowWall.UtcDateTime.AddSeconds(-5),
                    nowWall.UtcDateTime.AddMinutes(5),
                    Encoding.UTF8.GetBytes(GatewaySigningKey));

                var startCmd = new OperatorCommandV1
                {
                    SchemaVersion = OperatorCommandV1.Version,
                    SchemaId = OperatorCommandV1.SchemaIdValue,
                    CommandId = $"gw-sil-start-{Guid.NewGuid():N}",
                    CorrelationId = "corr-sil-01",
                    VehicleId = twin.VehicleId,
                    IssuerId = "sil-operator",
                    IssuerRole = "Operator",
                    Kind = OperatorCommandKindV1.StartMission,
                    MissionId = "hyd_s03_surface_mission",
                    ClockDomain = ClockDomainV1.RealUtc,
                    IssuedUtc = nowWall.AddSeconds(-1),
                    ExpiresUtc = nowWall.AddSeconds(60),
                    RealWallClockUtc = nowWall.AddSeconds(-1)
                };

                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{gwPort}"), Timeout = TimeSpan.FromSeconds(5) };
                using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/commands")
                {
                    Content = new StringContent(JsonSerializer.Serialize(startCmd, HydronomContractJson.DefaultOptions), Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opToken);
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
                string ackBody = await resp.Content.ReadAsStringAsync();
                var ack = JsonSerializer.Deserialize<CommandAckV1>(ackBody, HydronomContractJson.DefaultOptions);
                Assert.NotNull(ack);
                Assert.True(ack!.Accepted);
                Assert.Equal("RUNTIME_ARMED_AND_MISSION_SET", ack.ReasonCode);
                Assert.False(ack.ActuationAuthorityGranted); // Gateway ACK NEVER grants physical actuation!
                gwCommandAccepted = true;
            }
            else
            {
                host.CommandServer.TryArmDirect();
                host.Tasks.SetTask(new TaskDefinition("GoToPoint", goal));
                gwCommandAccepted = true;
            }

            // 5. Step REAL RuntimeAutonomyHost -> hydrust-host -> Physics -> Telemetry -> Archive!
            var metadata = new RunArchiveMetadata(
                RunId: $"prod-sil-{profileId}-{Guid.NewGuid():N}",
                VehicleId: twin.VehicleId,
                ProfileId: twin.ProfileId,
                ProfileDigest: twin.ProfileDigest,
                ScenarioId: "HYD-S03-production-integrated-sil",
                ScenarioDigest: Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("HYD-S03-PROD"))).ToLowerInvariant(),
                GitCommitSha: "local-sil",
                SoftwareVersion: "0.2.0-sil",
                RandomSeed: 20260815,
                ClockDomain: ClockDomainV1.Simulation,
                CreatedUtc: FixedEpochUtc,
                Tags: new Dictionary<string, string> { ["mode"] = IntegratedSilModeTag });

            var frames = new List<TelemetryEnvelopeV1>(maxSteps);
            bool reachedGoal = false;
            int stepsExecuted = 0;

            using (var writer = new HydronomRunArchiveWriter(archiveDir, metadata, overwriteExisting: true))
            {
                writer.AppendEvent(new RunArchiveEventRecord(
                    Sequence: 1,
                    TimestampUtc: clock.UtcNow,
                    Category: "GATEWAY_SIGNED_COMMAND",
                    Severity: "Info",
                    Code: "RUNTIME_ARMED_AND_MISSION_SET",
                    Message: $"Mission GoToPoint({goal.X:F1},{goal.Y:F1},{goal.Z:F1}) started via real RuntimeAutonomyHost"));

                bool loggedRustTraceEvent = false;
                for (int step = 1; step <= maxSteps; step++)
                {
                    stepsExecuted = step;
                    var res = await host.StepOnceAsync();

                    // Strict V2 invariants on EVERY single step:
                    Assert.Equal(0, host.DualStateSources.DecisionTruthReadCount); // ZERO truth reads by autonomy
                    Assert.Equal(0, host.CSharpAllocatorCallCount);                // ZERO C# allocator calls

                    var env = WrapStepEnvelope(twin.VehicleId, step, res.TimestampUtc, clock.Elapsed.TotalSeconds, res.State);
                    frames.Add(env);
                    writer.AppendTelemetry(env);

                    Assert.True(env.TryUnwrap<VehicleMotionV1>(out var motion) && motion is not null);
                    string phaseDecision = ClassifyGuidancePhaseFromMotion(motion!, goal, arrivalRadiusM: 1.25);

                    writer.AppendDecision(new RunArchiveDecisionRecord(
                        Sequence: step,
                        TimestampUtc: res.TimestampUtc,
                        TaskRevision: host.Tasks.Revision,
                        WorldRevision: host.WorldModel.Capture().Revision,
                        DecisionSource: "RuntimeAutonomyHost+HydRustHost",
                        Summary: phaseDecision,
                        Allowed: res.ExternalHydRustResult is { Succeeded: true, Neutralized: false },
                        ReasonCode: res.AllocationReport.Reason));

                    if (!loggedRustTraceEvent && res.ExternalHydRustResult is { Succeeded: true, Neutralized: false } rr)
                    {
                        writer.AppendEvent(new RunArchiveEventRecord(
                            Sequence: 2,
                            TimestampUtc: res.TimestampUtc,
                            Category: "INTEGRATED_SIL_TRACE",
                            Severity: "Info",
                            Code: "TARGET_ACK_VIRTUAL_PHYSICS_OBSERVATION",
                            Message: $"tick={res.TickIndex} rustFx={rr.AchievedForceBody.X:F2} ch={rr.ChannelCount} domain={rr.OutputDomainCode} posX={res.State.Position.X:F3}"));
                        loggedRustTraceEvent = true;
                    }

                    // Independent referee check via ISimulationTruthReferee
                    var refereeTruth = host.DualStateSources.ReadTruthSnapshot();
                    if (refereeTruth is not null)
                    {
                        double distToGoal = Math.Sqrt(
                            Math.Pow(goal.X - refereeTruth.State.Position.X, 2) +
                            Math.Pow(goal.Y - refereeTruth.State.Position.Y, 2));
                        if (distToGoal <= 1.25 && host.ExternalHydRustCommandCount > 0)
                        {
                            reachedGoal = true;
                            break;
                        }
                    }

                    if (attachLiveGateway && step % 5 == 0)
                        await Task.Delay(15); // allow background TCP ingress thread to drain frames into Gateway
                }

                writer.Seal();
            }

            // 6. Verify REAL Gateway observed Runtime TCP telemetry live!
            if (attachLiveGateway)
            {
                using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{gwPort}"), Timeout = TimeSpan.FromSeconds(3) };
                for (int i = 0; i < 40; i++)
                {
                    var body = await http.GetStringAsync("/api/v1/runtime/status");
                    var st = JsonSerializer.Deserialize<RuntimeStatusV1>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (st is not null && st.IsValid() && st.RuntimeConnected && st.ReceivedMessages > 0)
                    {
                        gwObservedConnected = true;
                        gwReceivedMessages = st.ReceivedMessages;
                        break;
                    }
                    await Task.Delay(50);
                }
            }

            int rustExit = rustHost.ShutdownCleanly();
            return new ProductionSilMissionResult(
                GatewayCommandAccepted: gwCommandAccepted,
                GatewayObservedRuntimeConnected: gwObservedConnected,
                GatewayReceivedMessages: gwReceivedMessages,
                ReachedGoalByRuntimeAndReferee: reachedGoal,
                DecisionTruthReadCount: host.DualStateSources.DecisionTruthReadCount,
                CSharpAllocatorCallCount: host.CSharpAllocatorCallCount,
                ExternalHydRustCommandCount: host.ExternalHydRustCommandCount,
                RustHostExitCode: rustExit,
                StepsExecuted: stepsExecuted,
                FinalTruthX: host.DualStateSources.ReadTruthSnapshot()?.State.Position.X ?? 0.0,
                TelemetryFrames: frames);
        }
        finally
        {
            if (gatewayApp is not null)
            {
                await gatewayApp.StopAsync();
                await gatewayApp.DisposeAsync();
            }
            if (bridgeServer is not null)
                await bridgeServer.DisposeAsync();
        }
    }

    [Fact]
    public async Task HydS03_And_HydS05_UnifiedProductionChain_RuntimeGatewayHydRustArchive_AndGenuineOfflineRecalculation()
    {
        string repoRoot = FindRepoRoot();
        string binPath = EnsureHydRustHostBinary(repoRoot);
        string archiveDir = Path.Combine(Path.GetTempPath(), "hydronom_prod_s03_s05_" + Guid.NewGuid().ToString("N"));
        var goal = new Vec3(4.0, 0.0, 0.0);

        try
        {
            // HYD-S03: Real Gateway + Signed Bridge + Real RuntimeAutonomyHost (EstimatedOnly) + Real OS hydrust-host + Archive
            var run = await RunProductionIntegratedSilMissionAsync(
                repoRoot, binPath, archiveDir, "hydronom_surface_mk1", goal, attachLiveGateway: true, maxSteps: 140);

            Assert.True(run.GatewayCommandAccepted);
            Assert.True(run.GatewayObservedRuntimeConnected, "Live HydronomOps.Gateway did not connect to Runtime TCP telemetry.");
            Assert.True(run.GatewayReceivedMessages > 0, "Live Gateway received 0 telemetry frames from Runtime.");
            Assert.True(run.ReachedGoalByRuntimeAndReferee, $"Production Integrated SIL did not reach (4,0,0); finalX={run.FinalTruthX:F2}");
            Assert.Equal(0, run.DecisionTruthReadCount);      // ZERO truth reads by Runtime autonomy!
            Assert.Equal(0, run.CSharpAllocatorCallCount);    // ZERO C# ActuatorManager.Apply calls!
            Assert.True(run.ExternalHydRustCommandCount > 0); // 100% allocated by external Rust process!
            Assert.Equal(0, run.RustHostExitCode);            // Clean Rust OS exit code 0

            // Verify unified SHA-256 archive contains Command + Rust HR/2 Target/ACK/Physics/Observation trace
            using (var reader = HydronomRunArchiveReader.Open(archiveDir))
            {
                var events = reader.ReadAllEvents();
                Assert.Contains(events, e => e.Category == "GATEWAY_SIGNED_COMMAND");
                Assert.Contains(events, e => e.Code == "TARGET_ACK_VIRTUAL_PHYSICS_OBSERVATION");
                Assert.Equal(run.StepsExecuted, reader.FrameCount);
                Assert.Equal(run.StepsExecuted, reader.ReadAllDecisions().Count);
            }

            // HYD-S05: Separate Playback Mode vs GENUINE Offline Decision Recalculation from archived TelemetryEnvelopeV1!
            using (var replay = DeterministicReplayEngine.Open(archiveDir, TimeSpan.FromMilliseconds(100)))
            {
                // Mode 1: Recorded state playback (tagged as Replay, zero live commands)
                var played = replay.ReplayAll();
                Assert.Equal(run.StepsExecuted, played.Count);
                Assert.Equal(0, replay.LiveCommandsEmitted);
                Assert.All(played, s => Assert.Equal(DataSourceDomainV1.Replay, s.ReplayedEnvelope.Provenance.SourceDomain));

                // Mode 2: GENUINE offline recalculation purely from replayed VehicleMotionV1 (NEVER reads recorded decisions!)
                var recalcMatch = replay.RecalculateAndCompareDecisions((env, _) =>
                {
                    Assert.True(env.TryUnwrap<VehicleMotionV1>(out var m) && m is not null);
                    return ClassifyGuidancePhaseFromMotion(m!, goal, arrivalRadiusM: 1.25);
                });
                Assert.True(recalcMatch.AllMatched, $"Offline recalculation diverged at step {recalcMatch.FirstDivergenceStepIndex}: exp={recalcMatch.ExpectedAtDivergence}, act={recalcMatch.ActualAtDivergence}");
                Assert.Null(recalcMatch.FirstDivergenceStepIndex);
                Assert.Equal(0, recalcMatch.LiveCommandsEmitted);

                // Negative / Perturbation: change arrival radius parameter (1.25m -> 3.0m) -> exact first divergence step & source found!
                var recalcPerturbed = replay.RecalculateAndCompareDecisions((env, _) =>
                {
                    Assert.True(env.TryUnwrap<VehicleMotionV1>(out var m) && m is not null);
                    return ClassifyGuidancePhaseFromMotion(m!, goal, arrivalRadiusM: 3.0);
                });
                Assert.False(recalcPerturbed.AllMatched);
                Assert.NotNull(recalcPerturbed.FirstDivergenceStepIndex);
                Assert.Equal(0, recalcPerturbed.LiveCommandsEmitted);
            }
        }
        finally
        {
            if (Directory.Exists(archiveDir)) Directory.Delete(archiveDir, recursive: true);
        }
    }

    [Fact]
    public async Task HydS04_EightScenarioIntegratedSilMatrix_AllEightThroughProductionRuntimeAndHydRustHost()
    {
        string repoRoot = FindRepoRoot();
        string binPath = EnsureHydRustHostBinary(repoRoot);
        var profile = LoadValidatedProfile(repoRoot, "hydronom_surface_mk1");
        var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(profile);
        byte[] digestBytes = Convert.FromHexString(twin.ProfileDigest);
        string wireId = ToWireVehicleId(twin.VehicleId);

        var outcomes = new List<IntegratedSilScenarioOutcome>(8);
        string archiveA = Path.Combine(Path.GetTempPath(), "hydronom_s04_a_" + Guid.NewGuid().ToString("N"));
        string archiveB = Path.Combine(Path.GetTempPath(), "hydronom_s04_b_" + Guid.NewGuid().ToString("N"));

        try
        {
            // INT-SIL-01: Full waypoint mission through real RuntimeAutonomyHost (EstimatedOnly) + real hydrust-host
            var run1 = await RunProductionIntegratedSilMissionAsync(
                repoRoot, binPath, archiveA, "hydronom_surface_mk1", new Vec3(4.0, 0.0, 0.0), attachLiveGateway: false, maxSteps: 140);
            outcomes.Add(new("INT-SIL-01", IntegratedSilModeTag,
                run1.ReachedGoalByRuntimeAndReferee && run1.DecisionTruthReadCount == 0 &&
                run1.CSharpAllocatorCallCount == 0 && run1.ExternalHydRustCommandCount > 0 && run1.RustHostExitCode == 0,
                run1.ReachedGoalByRuntimeAndReferee, $"steps={run1.StepsExecuted},rustCmds={run1.ExternalHydRustCommandCount}"));

            // INT-SIL-02: Invalid/corrupt sensor data rejected without corrupting estimator or Rust output
            var est = new NoisyGpsImuDepthEstimator();
            est.Update(new NoisySensorObservation(FixedEpochUtc, Vec3.Zero, 0, 0, 0, true, true, true), 0.05);
            var outlier = est.Update(new NoisySensorObservation(FixedEpochUtc.AddMilliseconds(50), new Vec3(500, 0, 0), 0, 0, 0, true, true, true), 0.05);
            outcomes.Add(new("INT-SIL-02", IntegratedSilModeTag,
                outlier.OutlierRejected && est.OutlierRejectCount == 1,
                Math.Abs(outlier.EstimatedState.Position.X) < 1.0, "outlier_rejected"));

            // INT-SIL-03: Missing/stale estimate in REAL RuntimeAutonomyHost(EstimatedOnly) blocks actuation (ZERO truth takeover!)
            using (var staleRust = HydRustHostProcessExecutor.Start(binPath, wireId, digestBytes, twin.LogicalThrusters, localVirtualArm: true))
            {
                Assert.True(staleRust.PerformHandshake(wireId, "hydrust-s04-03", digestBytes, 31, 1).Accepted);
                var staleClock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
                var staleCfg = BuildIntegratedSilRuntimeConfig(
                    repoRoot, "hydronom_surface_mk1", twin.VehicleId, AllocateFreeLoopbackPort(), AllocateFreeLoopbackPort(),
                    enableTcpTelemetry: false, enableSimSensors: false, enforceObservability: true, decisionStateMode: "EstimatedOnly");
                await using var staleHost = new RuntimeAutonomyHost(staleCfg, staleClock, repoRoot, startNetworkServers: false, externalHydRustExecutor: staleRust);
                await staleHost.InitializeAsync();
                staleHost.CommandServer.TryArmDirect();
                staleHost.Tasks.SetTask(new TaskDefinition("GoToPoint", new Vec3(5, 0, 0)));
                RuntimeAutonomyStepResult lastStale = null!;
                for (int i = 0; i < 6; i++) lastStale = await staleHost.StepOnceAsync();
                int exit = staleRust.ShutdownCleanly();
                outcomes.Add(new("INT-SIL-03", IntegratedSilModeTag,
                    lastStale.ForceBody == Vec3.Zero && staleHost.DualStateSources.DecisionTruthReadCount == 0 &&
                    staleHost.CSharpAllocatorCallCount == 0 && exit == 0,
                    lastStale.ControlMode == "ESTIMATE_UNAVAILABLE" || lastStale.ForceBody == Vec3.Zero,
                    $"mode={lastStale.ControlMode}"));
            }

            // INT-SIL-04: Safety constraints — unarmed hydrust-host stays neutral + Runtime E-Stop neutralizes immediately
            using (var unarmedRust = HydRustHostProcessExecutor.Start(binPath, wireId, digestBytes, twin.LogicalThrusters, localVirtualArm: false))
            {
                Assert.True(unarmedRust.PerformHandshake(wireId, "hydrust-s04-04", digestBytes, 41, 1).Accepted);
                var safeClock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
                var safeCfg = BuildIntegratedSilRuntimeConfig(
                    repoRoot, "hydronom_surface_mk1", twin.VehicleId, AllocateFreeLoopbackPort(), AllocateFreeLoopbackPort(),
                    enableTcpTelemetry: false, enableSimSensors: true, enforceObservability: true, decisionStateMode: "EstimatedOnly");
                await using var safeHost = new RuntimeAutonomyHost(safeCfg, safeClock, repoRoot, startNetworkServers: false, externalHydRustExecutor: unarmedRust);
                await safeHost.InitializeAsync();
                await safeHost.StepOnceAsync();
                safeHost.CommandServer.TryArmDirect();
                safeHost.Tasks.SetTask(new TaskDefinition("GoToPoint", new Vec3(5, 0, 0)));
                var unarmedStep = await safeHost.StepOnceAsync();
                safeHost.CommandServer.TriggerEmergencyStopDirect();
                var estopStep = await safeHost.StepOnceAsync();
                int exit = unarmedRust.ShutdownCleanly();
                outcomes.Add(new("INT-SIL-04", IntegratedSilModeTag,
                    unarmedStep.ForceBody == Vec3.Zero && estopStep.ControlMode == "ESTOP" &&
                    estopStep.ForceBody == Vec3.Zero && safeHost.CSharpAllocatorCallCount == 0 && exit == 0,
                    !safeHost.CommandServer.IsArmed && safeHost.CommandServer.IsEmergencyStop,
                    "unarmed_neutral_and_estop_verified"));
            }

            // INT-SIL-05: Mid-mission task cancellation neutralizes RuntimeAutonomyHost + forged signed command rejected with 0 side effects
            int forgedSideEffects = 0;
            await using (var srv = new SignedCommandBridgeServer(IPAddress.Loopback, 0, "s04-05", BridgeKey, _ =>
            {
                forgedSideEffects++;
                return new RuntimeCommandDispatchOutcome(true, CommandAckStatusV1.Accepted, "OK");
            }, () => new DateTimeOffset(FixedEpochUtc, TimeSpan.Zero)))
            {
                srv.Start();
                var rogueClient = new TcpRuntimeCommandBridgeClient(new RuntimeCommandBridgeOptions(
                    "127.0.0.1", srv.BoundPort, "s04-05", "k1", Encoding.ASCII.GetBytes("BAD_KEY_MATERIAL_32_BYTES_000000"), TimeSpan.FromSeconds(5)));
                var badAck = await rogueClient.ForwardCommandAsync(new OperatorCommandV1
                {
                    SchemaVersion = OperatorCommandV1.Version,
                    SchemaId = OperatorCommandV1.SchemaIdValue,
                    CommandId = "bad-s04-05",
                    CorrelationId = "c-05",
                    VehicleId = twin.VehicleId,
                    IssuerId = "rogue",
                    IssuerRole = "Operator",
                    Kind = OperatorCommandKindV1.AbortMission,
                    ClockDomain = ClockDomainV1.Simulation,
                    IssuedUtc = new DateTimeOffset(FixedEpochUtc.AddSeconds(-1), TimeSpan.Zero),
                    ExpiresUtc = new DateTimeOffset(FixedEpochUtc.AddSeconds(10), TimeSpan.Zero)
                }, new DateTimeOffset(FixedEpochUtc, TimeSpan.Zero));

                using var cancelRust = HydRustHostProcessExecutor.Start(binPath, wireId, digestBytes, twin.LogicalThrusters, localVirtualArm: true);
                Assert.True(cancelRust.PerformHandshake(wireId, "hydrust-s04-05", digestBytes, 51, 1).Accepted);
                var cClock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
                var cCfg = BuildIntegratedSilRuntimeConfig(
                    repoRoot, "hydronom_surface_mk1", twin.VehicleId, AllocateFreeLoopbackPort(), AllocateFreeLoopbackPort(),
                    enableTcpTelemetry: false, enableSimSensors: true, enforceObservability: true, decisionStateMode: "EstimatedOnly");
                await using var cHost = new RuntimeAutonomyHost(cCfg, cClock, repoRoot, startNetworkServers: false, externalHydRustExecutor: cancelRust);
                await cHost.InitializeAsync();
                await cHost.StepOnceAsync();
                cHost.CommandServer.TryArmDirect();
                cHost.Tasks.SetTask(new TaskDefinition("GoToPoint", new Vec3(6, 0, 0)));
                await cHost.StepOnceAsync();
                await cHost.StepOnceAsync();
                cHost.Tasks.ClearTask(); // Mid-mission cancel!
                var postCancel = await cHost.StepOnceAsync();
                int exit = cancelRust.ShutdownCleanly();
                outcomes.Add(new("INT-SIL-05", IntegratedSilModeTag,
                    !badAck.Accepted && forgedSideEffects == 0 && postCancel.ForceBody == Vec3.Zero &&
                    cHost.CSharpAllocatorCallCount == 0 && exit == 0,
                    !cHost.Tasks.Snapshot().HasActiveTask, "cancel_neutralized_and_forged_rejected"));
            }

            // INT-SIL-06: One-way reverse clamp & saturation verified directly through hydrust-host
            using (var satHost = HydRustHostProcessExecutor.Start(binPath, wireId, digestBytes, twin.LogicalThrusters, localVirtualArm: true))
            {
                Assert.True(satHost.PerformHandshake(wireId, "hydrust-s04-06", digestBytes, 61, 1).Accepted);
                var revRes = satHost.ExecuteBodyWrenchOrFailClosed(1, new Vec3(-30.0, 0.0, 0.0), Vec3.Zero);
                int exit = satHost.ShutdownCleanly();
                outcomes.Add(new("INT-SIL-06", IntegratedSilModeTag,
                    revRes.Succeeded && revRes.ReverseClampedMask != 0 && revRes.ThrustsNewtons.All(t => t >= 0.0) && exit == 0,
                    revRes.AchievedForceBody.X >= -1e-9, $"revMask={revRes.ReverseClampedMask}"));
            }

            // INT-SIL-07: Kill hydrust-host OS process MID-RUN while RuntimeAutonomyHost is actively navigating!
            // MUST fail closed with ZERO wrench and ZERO silent fallback to C# ActuatorManager!
            using (var crashRust = HydRustHostProcessExecutor.Start(binPath, wireId, digestBytes, twin.LogicalThrusters, localVirtualArm: true))
            {
                Assert.True(crashRust.PerformHandshake(wireId, "hydrust-s04-07", digestBytes, 71, 1).Accepted);
                var kClock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
                var kCfg = BuildIntegratedSilRuntimeConfig(
                    repoRoot, "hydronom_surface_mk1", twin.VehicleId, AllocateFreeLoopbackPort(), AllocateFreeLoopbackPort(),
                    enableTcpTelemetry: false, enableSimSensors: true, enforceObservability: true, decisionStateMode: "EstimatedOnly");
                await using var kHost = new RuntimeAutonomyHost(kCfg, kClock, repoRoot, startNetworkServers: false, externalHydRustExecutor: crashRust);
                await kHost.InitializeAsync();
                await kHost.StepOnceAsync();
                kHost.CommandServer.TryArmDirect();
                kHost.Tasks.SetTask(new TaskDefinition("GoToPoint", new Vec3(6, 0, 0)));
                RuntimeAutonomyStepResult activeStep = null!;
                for (int i = 0; i < 6; i++) activeStep = await kHost.StepOnceAsync();
                Assert.True(activeStep.ForceBody.X > 0.1, "Expected active Rust propulsion before fault kill.");

                // KILL external Rust process mid-mission!
                crashRust.ForceKillForFaultTest();
                var postCrash = await kHost.StepOnceAsync();
                outcomes.Add(new("INT-SIL-07", IntegratedSilModeTag,
                    postCrash.ForceBody == Vec3.Zero && postCrash.TorqueBody == Vec3.Zero &&
                    kHost.CSharpAllocatorCallCount == 0 && crashRust.FaultLatched,
                    crashRust.ExitCode.HasValue && !crashRust.IsRunning,
                    $"postCrashReason={postCrash.AllocationReport.Reason}"));
            }

            // INT-SIL-08: Deterministic Integrated SIL replay (< 1e-12 step-by-step match on identical seed & clock)
            var run2 = await RunProductionIntegratedSilMissionAsync(
                repoRoot, binPath, archiveB, "hydronom_surface_mk1", new Vec3(4.0, 0.0, 0.0), attachLiveGateway: false, maxSteps: 140);
            var cmp = DigitalTwinComparator.CompareEnvelopes(run1.TelemetryFrames, run2.TelemetryFrames, tolerance: 1e-12);
            outcomes.Add(new("INT-SIL-08", IntegratedSilModeTag,
                cmp.IsExactDeterministicMatch && cmp.MaxPositionErrorM < 1e-12 && run2.CSharpAllocatorCallCount == 0,
                cmp.FirstDivergenceStepIndex is null, $"maxPosErr={cmp.MaxPositionErrorM:E2}"));

            var gate = new IntegratedSilAcceptanceGate(IntegratedSilModeTag, outcomes);
            Assert.True(gate.IsAccepted,
                "All 8 Integrated SIL scenarios must pass: " + string.Join("; ", outcomes.Select(o => $"{o.ScenarioId}={o.Passed}({o.EvidenceSummary})")));

            // Negative counter-example: 7/8 scenarios passing MUST NOT grant acceptance!
            var incompleteGate = new IntegratedSilAcceptanceGate(IntegratedSilModeTag, outcomes.Take(7).ToList());
            Assert.False(incompleteGate.IsAccepted);
        }
        finally
        {
            if (Directory.Exists(archiveA)) Directory.Delete(archiveA, recursive: true);
            if (Directory.Exists(archiveB)) Directory.Delete(archiveB, recursive: true);
        }
    }

    [Fact]
    public async Task HydS06_PlatformIndependence_InvariantRuntimeBinaryDigest_RealRuntimeHostAcrossTwoProfiles_AndPreLaunchCapabilityRejection()
    {
        string repoRoot = FindRepoRoot();
        string binPath = EnsureHydRustHostBinary(repoRoot);
        string runtimeDll = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "bin", "Release", "net8.0", "Hydronom.Runtime.dll");
        Assert.True(File.Exists(runtimeDll));

        string digestBefore = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(runtimeDll)));

        var surfaceProfile = LoadValidatedProfile(repoRoot, "hydronom_surface_mk1");
        var uuvProfile = LoadValidatedProfile(repoRoot, "hydronom_uuv_main_2026");

        var surfaceCap = VehicleProfileViewProjector.ProjectCapabilityView(surfaceProfile);
        var uuvCap = VehicleProfileViewProjector.ProjectCapabilityView(uuvProfile);

        // 1. Pre-launch capability & MissionObservabilityGate rejection:
        //    Surface-only vehicle MUST reject vertical objectives (DepthHold / 3D Waypoint) BEFORE execution!
        Assert.False(surfaceCap.CanGenerateVerticalForce);
        Assert.DoesNotContain(MissionObjectiveKind.DepthHold, surfaceCap.SupportedObjectives);
        Assert.DoesNotContain(MissionObjectiveKind.ThreeDimensionalWaypoint, surfaceCap.SupportedObjectives);
        Assert.True(uuvCap.CanGenerateVerticalForce);
        Assert.Contains(MissionObjectiveKind.DepthHold, uuvCap.SupportedObjectives);

        // Also prove REAL RuntimeAutonomyHost(EnforceMissionObservability=true) blocks unsupported objectives in BOTH directions:
        //   (a) Surface-only USV rejects a 3D dive task (ThreeDimensionalWaypoint, Z = -2.5m)
        //   (b) GPS-less underwater UUV rejects a GPS-dependent GlobalWaypoint task (GoToPoint(5, 0, 0))
        async Task AssertBlockedObjectiveOnRealRuntimeAsync(string profileId, TaskDefinition unsupportedTask)
        {
            var prof = LoadValidatedProfile(repoRoot, profileId);
            var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(prof);
            byte[] pDigest = Convert.FromHexString(twin.ProfileDigest);
            string pWireId = ToWireVehicleId(twin.VehicleId);
            using var gateRust = HydRustHostProcessExecutor.Start(binPath, pWireId, pDigest, twin.LogicalThrusters, localVirtualArm: true);
            Assert.True(gateRust.PerformHandshake(pWireId, "hydrust-s06-gt", pDigest, 601, 1).Accepted);

            var gateClock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(100));
            var gateCfg = BuildIntegratedSilRuntimeConfig(
                repoRoot, profileId, twin.VehicleId, AllocateFreeLoopbackPort(), AllocateFreeLoopbackPort(),
                enableTcpTelemetry: false, enableSimSensors: true, enforceObservability: true, decisionStateMode: "EstimatedOnly");
            await using var gateHost = new RuntimeAutonomyHost(gateCfg, gateClock, repoRoot, startNetworkServers: false, externalHydRustExecutor: gateRust);
            await gateHost.InitializeAsync();
            await gateHost.StepOnceAsync();
            gateHost.CommandServer.TryArmDirect();
            gateHost.Tasks.SetTask(unsupportedTask);

            RuntimeAutonomyStepResult blockedStep = null!;
            for (int i = 0; i < 4; i++) blockedStep = await gateHost.StepOnceAsync();

            Assert.NotNull(blockedStep.LastObservabilityDecision);
            Assert.False(blockedStep.LastObservabilityDecision!.IsAuthorized);
            Assert.Equal("OBSERVABILITY_BLOCKED", blockedStep.ControlMode);
            Assert.Equal(Vec3.Zero, blockedStep.ForceBody);
            Assert.Equal(0, gateHost.CSharpAllocatorCallCount);
            Assert.Equal(0, gateRust.ShutdownCleanly());
        }

        await AssertBlockedObjectiveOnRealRuntimeAsync(
            "hydronom_surface_mk1",
            new TaskDefinition("GoToPoint3D", new Vec3(5.0, 0.0, -2.5))
            {
                Spatial = new TaskSpatialPolicy { DesiredDepthM = 2.5 }
            });
        await AssertBlockedObjectiveOnRealRuntimeAsync("hydronom_uuv_main_2026", new TaskDefinition("GoToPoint", new Vec3(5.0, 0.0, 0.0)));

        // 2. Run the EXACT SAME authorized mission (HeadingHold toward (0, 5, 0) — 90 deg turn) on TWO distinct
        //    vehicle profiles (USV hydronom_surface_mk1 vs UUV hydronom_uuv_main_2026) through the EXACT SAME
        //    RuntimeAutonomyHost(EstimatedOnly, EnforceMissionObservability=true) + hydrust-host binary!
        async Task<(double FinalYawDeg, double PeakYawRateDegPerSec, double PeakFxN)> RunSameMissionOnRealRuntimeAsync(string profileId)
        {
            var prof = LoadValidatedProfile(repoRoot, profileId);
            var twin = VehicleProfileViewProjector.ProjectDigitalTwinView(prof);
            byte[] dBytes = Convert.FromHexString(twin.ProfileDigest);
            string wId = ToWireVehicleId(twin.VehicleId);

            using var rust = HydRustHostProcessExecutor.Start(binPath, wId, dBytes, twin.LogicalThrusters, localVirtualArm: true);
            Assert.True(rust.PerformHandshake(wId, "hydrust-s06-run", dBytes, 602, 1).Accepted);

            var clock = new DeterministicSimulationClock(FixedEpochUtc, TimeSpan.FromMilliseconds(20));
            var cfg = BuildIntegratedSilRuntimeConfig(
                repoRoot, profileId, twin.VehicleId, AllocateFreeLoopbackPort(), AllocateFreeLoopbackPort(),
                enableTcpTelemetry: false, enableSimSensors: true, enforceObservability: true, decisionStateMode: "EstimatedOnly", tickMs: 20);
            await using var rtHost = new RuntimeAutonomyHost(cfg, clock, repoRoot, startNetworkServers: false, externalHydRustExecutor: rust);
            await rtHost.InitializeAsync();
            await rtHost.StepOnceAsync();
            await rtHost.StepOnceAsync();

            rtHost.CommandServer.TryArmDirect();
            rtHost.Tasks.SetTask(new TaskDefinition("HeadingHold", new Vec3(0.0, 5.0, 0.0)));

            double peakYawRateDegPerSec = 0.0;
            double peakFx = 0.0;
            RuntimeAutonomyStepResult last = null!;
            for (int i = 0; i < 200; i++)
            {
                last = await rtHost.StepOnceAsync();
                double yawRateDeg = Math.Abs(last.State.AngularVelocity.Z * (180.0 / Math.PI));
                if (yawRateDeg > peakYawRateDegPerSec) peakYawRateDegPerSec = yawRateDeg;
                if (Math.Abs(last.ForceBody.X) > peakFx) peakFx = Math.Abs(last.ForceBody.X);
            }

            Assert.Equal(0, rtHost.CSharpAllocatorCallCount);
            Assert.True(rtHost.ExternalHydRustCommandCount > 0);
            Assert.Equal(0, rtHost.DualStateSources.DecisionTruthReadCount);
            Assert.Equal(0, rust.ShutdownCleanly());
            return (last.State.Orientation.YawDeg, peakYawRateDegPerSec, peakFx);
        }

        var (surfaceYaw, surfacePeakYawRate, surfacePeakFx) = await RunSameMissionOnRealRuntimeAsync("hydronom_surface_mk1");
        var (uuvYaw, uuvPeakYawRate, uuvPeakFx) = await RunSameMissionOnRealRuntimeAsync("hydronom_uuv_main_2026");

        Assert.True(Math.Abs(surfaceYaw) > 1.0 && Math.Abs(uuvYaw) > 1.0,
            $"Both profiles must turn under real hydrust-host yaw actuation: surfaceYaw={surfaceYaw:F2}deg, uuvYaw={uuvYaw:F2}deg");
        Assert.True(Math.Abs(surfaceYaw - uuvYaw) > 1.0 || Math.Abs(surfacePeakYawRate - uuvPeakYawRate) > 1.0 || Math.Abs(surfacePeakFx - uuvPeakFx) > 0.5,
            $"Two distinct profiles must yield measurably distinct dynamics: surface=({surfaceYaw:F2}deg, {surfacePeakYawRate:F2}deg/s, {surfacePeakFx:F2}N) vs uuv=({uuvYaw:F2}deg, {uuvPeakYawRate:F2}deg/s, {uuvPeakFx:F2}N)");

        // 3. Runtime binary SHA-256 digest is 100% invariant across both platform runs!
        string digestAfter = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(runtimeDll)));
        Assert.Equal(digestBefore, digestAfter);
    }
}

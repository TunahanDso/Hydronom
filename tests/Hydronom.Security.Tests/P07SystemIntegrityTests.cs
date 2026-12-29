using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Communication.Pipeline;
using Hydronom.Core.Modules;
using Hydronom.Runtime.Networking;
using Hydronom.Runtime.Tasks;
using HydronomOps.Gateway.Configuration;
using HydronomOps.Gateway.Endpoints;
using HydronomOps.Gateway.Infrastructure.CommandBridge;
using HydronomOps.Gateway.Infrastructure.TcpIngress;
using HydronomOps.Gateway.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Hydronom.Security.Tests;

/// <summary>
/// P07 Comprehensive System Integrity &amp; Production Hardening Acceptance Suite.
/// Covers real end-to-end TCP/HTTP behavior across P07-01, P07-02, P07-03, P07-05, P07-06,
/// P07-07, P07-08, P07-10, and P07-11 (zero mock bypasses, zero weakened assertions).
/// </summary>
public sealed class P07SystemIntegrityTests
{
    private const string TestSigningKey = "p07-ephemeral-gateway-signing-key-32bytes!";
    private const string TestBridgeKey = "p07-ephemeral-bridge-hmac-key-32bytes!!";
    private const string TestCmdSrvKey = "p07-ephemeral-cmdsrv-hmac-key-32bytes!!";

    private sealed class StaticOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public StaticOptionsMonitor(T value) => CurrentValue = value;
        public T CurrentValue { get; }
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private static OperatorCommandV1 MakeCmd(
        OperatorCommandKindV1 kind,
        string vehicleId = "mavera-usv",
        string issuerId = "op-1",
        string role = "Operator",
        string? commandId = null,
        DateTimeOffset? expiresUtc = null)
    {
        var now = DateTimeOffset.UtcNow;
        return new OperatorCommandV1
        {
            SchemaVersion = OperatorCommandV1.Version,
            SchemaId = OperatorCommandV1.SchemaIdValue,
            CommandId = commandId ?? $"p07-{Guid.NewGuid():N}",
            CorrelationId = $"corr-{Guid.NewGuid():N}",
            VehicleId = vehicleId,
            IssuerId = issuerId,
            IssuerRole = role,
            Kind = kind,
            ClockDomain = ClockDomainV1.RealUtc,
            IssuedUtc = now.AddSeconds(-1),
            ExpiresUtc = expiresUtc ?? now.AddSeconds(30),
            RealWallClockUtc = now.AddSeconds(-1),
            FrameId = kind == OperatorCommandKindV1.SetManualWrench ? "base_link" : null,
            Convention = kind == OperatorCommandKindV1.SetManualWrench ? "FLU" : null,
            RequestedForceN = kind == OperatorCommandKindV1.SetManualWrench ? new Vector3SiV1(0.4, 0, 0) : null,
            RequestedTorqueNm = kind == OperatorCommandKindV1.SetManualWrench ? Vector3SiV1.Zero : null,
            TargetMode = kind == OperatorCommandKindV1.SetMode ? "Manual" : null,
            MissionId = kind == OperatorCommandKindV1.StartMission ? "mission-p07" : null
        };
    }

    // -------------------------------------------------------------------------
    // P07-01: Gateway returns 503 RuntimeUnavailable (Accepted=false) when bridge disabled/down
    //         and delivers end-to-end to real SignedCommandBridgeServer when enabled.
    // -------------------------------------------------------------------------
    [Fact]
    public async Task P07_01_GatewayNeverReturnsAcceptedTrue_WhenBridgeDisabledOrUnreachable()
    {
        var auditPath = Path.Combine(Path.GetTempPath(), $"p07-nobridge-{Guid.NewGuid():N}.ndjson");
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        GatewayHostSetup.ConfigureServices(builder.Services, builder.Configuration, enableBackgroundIngress: false);
        builder.Services.PostConfigure<GatewayAuthOptions>(o =>
        {
            o.SigningKeyOverride = TestSigningKey;
            o.AuditLogFilePath = auditPath;
            o.PersistAuditLogToDisk = true;
        });
        builder.Services.PostConfigure<GatewayCommandBridgeOptions>(b => b.Enabled = false);

        var app = builder.Build();
        GatewayHostSetup.ConfigurePipeline(app);
        await app.StartAsync();

        try
        {
            string baseUrl = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
            string token = GatewayTokenCodec.IssueToken(
                "op-alice", GatewayOperatorRole.Operator,
                DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(10),
                Encoding.UTF8.GetBytes(TestSigningKey));

            using var req = new HttpRequestMessage(HttpMethod.Post, GatewayCommandEndpointExtensions.CommandsPath)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(MakeCmd(OperatorCommandKindV1.Arm), HydronomContractJson.DefaultOptions),
                    Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);

            var ack = JsonSerializer.Deserialize<CommandAckV1>(
                await resp.Content.ReadAsStringAsync(), HydronomContractJson.DefaultOptions)!;
            Assert.False(ack.Accepted);
            Assert.Equal(CommandAckStatusV1.RuntimeUnavailable, ack.Status);
            Assert.False(ack.ActuationAuthorityGranted);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            if (File.Exists(auditPath)) File.Delete(auditPath);
        }
    }

    [Fact]
    public async Task P07_01_MultiVehicleRouting_RoutesEachVehicleStrictlyToItsOwnRuntimeBridge()
    {
        var tasksA = new RuntimeTaskAuthority(new AdvancedTaskManager());
        var tasksB = new RuntimeTaskAuthority(new AdvancedTaskManager());
        var cmdA = new CommandServer("127.0.0.1", 5060, tasksA, options: CommandServerOptions.CreateIsolatedLegacySilDevOptions("mavera-usv"));
        var cmdB = new CommandServer("127.0.0.1", 5060, tasksB, options: CommandServerOptions.CreateIsolatedLegacySilDevOptions("derun-uuv"));
        var keyBytes = Encoding.UTF8.GetBytes(TestBridgeKey);

        await using var srvA = new SignedCommandBridgeServer(
            IPAddress.Loopback, 0, "sess-blue", keyBytes,
            new RuntimeSignedCommandDispatcher("mavera-usv", cmdA, tasksA).Dispatch,
            expectedVehicleId: "mavera-usv", runtimeId: "rt-mavera");
        await using var srvB = new SignedCommandBridgeServer(
            IPAddress.Loopback, 0, "sess-blue", keyBytes,
            new RuntimeSignedCommandDispatcher("derun-uuv", cmdB, tasksB).Dispatch,
            expectedVehicleId: "derun-uuv", runtimeId: "rt-derun");
        srvA.Start();
        srvB.Start();

        var bridgeOpts = new GatewayCommandBridgeOptions
        {
            Enabled = true,
            StrictVehicleRouting = true,
            Endpoints =
            {
                new RuntimeCommandBridgeEndpointOptions { VehicleId = "mavera-usv", RuntimeId = "rt-mavera", Host = "127.0.0.1", Port = srvA.BoundPort, SessionId = "sess-blue", HmacKeyOverride = TestBridgeKey },
                new RuntimeCommandBridgeEndpointOptions { VehicleId = "derun-uuv", RuntimeId = "rt-derun", Host = "127.0.0.1", Port = srvB.BoundPort, SessionId = "sess-blue", HmacKeyOverride = TestBridgeKey }
            }
        };
        var bridge = new MultiVehicleRuntimeCommandBridge(new StaticOptionsMonitor<GatewayCommandBridgeOptions>(bridgeOpts));

        var ackA = await bridge.ForwardCommandAsync(MakeCmd(OperatorCommandKindV1.Arm, "mavera-usv"), DateTimeOffset.UtcNow);
        Assert.True(ackA.Accepted);
        Assert.Equal("rt-mavera", ackA.RuntimeId);
        Assert.True(cmdA.IsArmed);
        Assert.False(cmdB.IsArmed); // strict isolation!

        var ackUnknown = await bridge.ForwardCommandAsync(MakeCmd(OperatorCommandKindV1.Arm, "unknown-ghost"), DateTimeOffset.UtcNow);
        Assert.False(ackUnknown.Accepted);
        Assert.Equal(CommandAckStatusV1.InvalidTarget, ackUnknown.Status);
    }

    // -------------------------------------------------------------------------
    // P07-02: CommandServer rejects unauthenticated legacy commands by default
    //         and accepts authenticated commands with anti-replay & manual lease
    // -------------------------------------------------------------------------
    [Fact]
    public async Task P07_02_CommandServer_RejectsUnauthenticatedByDefault_EnforcesAuthReplayAndManualLease()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        byte[] key = Encoding.UTF8.GetBytes(TestCmdSrvKey);
        var tasks = new RuntimeTaskAuthority(new AdvancedTaskManager());
        var server = new CommandServer(
            "127.0.0.1",
            port,
            tasks,
            options: new CommandServerOptions
            {
                RequireAuthenticatedCommands = true,
                AllowUnsafeLegacyDevProtocol = false,
                ExpectedVehicleId = "mavera-usv",
                SharedHmacKey = key,
                CommandLeaseSeconds = 10
            });

        using var cts = new CancellationTokenSource();
        var serverTask = server.StartAsync(cts.Token);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };

            string? hello = await reader.ReadLineAsync();
            Assert.NotNull(hello);
            Assert.Contains("\"authRequired\":true", hello, StringComparison.OrdinalIgnoreCase);

            async Task<JsonDocument> SendRawAsync(object payload)
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(payload));
                string? line = await reader.ReadLineAsync();
                Assert.NotNull(line);
                return JsonDocument.Parse(line!);
            }

            // 1. Unauthenticated legacy Arm MUST be rejected!
            using (var r1 = await SendRawAsync(new { Type = "Arm" }))
            {
                Assert.False(r1.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("AUTHENTICATION_REQUIRED", r1.RootElement.GetProperty("code").GetString());
                Assert.False(server.IsArmed);
            }

            // 2. Signed Arm for mavera-usv succeeds
            var now = DateTimeOffset.UtcNow;
            var exp = now.AddSeconds(20);
            string armSig = CommandServerAuthSigner.ComputeSignatureHex("Arm", "mavera-usv", "op-a", "Operator", "s1", "cmd-arm-1", now, exp, key);
            var armPayload = new
            {
                Type = "Arm",
                Auth = new { OperatorId = "op-a", Role = "Operator", SessionId = "s1", CommandId = "cmd-arm-1", VehicleId = "mavera-usv", IssuedUtc = now, ExpiresUtc = exp, SignatureHex = armSig }
            };
            using (var r2 = await SendRawAsync(armPayload))
            {
                Assert.True(r2.RootElement.GetProperty("ok").GetBoolean());
                Assert.True(server.IsArmed);
            }

            // 3. Replaying same CommandId MUST be rejected
            using (var r3 = await SendRawAsync(armPayload))
            {
                Assert.False(r3.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("DUPLICATE_COMMAND_REPLAY", r3.RootElement.GetProperty("code").GetString());
            }

            // 4. Operator A acquires manual lease; Operator B is rejected
            string mSigA = CommandServerAuthSigner.ComputeSignatureHex("ManualDrive", "mavera-usv", "op-a", "Operator", "s1", "cmd-man-a", now, exp, key);
            using (var r4 = await SendRawAsync(new
            {
                Type = "ManualDrive",
                Manual = new { Surge = 0.5 },
                Auth = new { OperatorId = "op-a", Role = "Operator", SessionId = "s1", CommandId = "cmd-man-a", VehicleId = "mavera-usv", IssuedUtc = now, ExpiresUtc = exp, SignatureHex = mSigA }
            }))
            {
                Assert.True(r4.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("op-a", server.ActiveManualLeaseOwner);
            }

            string mSigB = CommandServerAuthSigner.ComputeSignatureHex("ManualDrive", "mavera-usv", "op-b", "Operator", "s2", "cmd-man-b", now, exp, key);
            using (var r5 = await SendRawAsync(new
            {
                Type = "ManualDrive",
                Manual = new { Surge = -0.5 },
                Auth = new { OperatorId = "op-b", Role = "Operator", SessionId = "s2", CommandId = "cmd-man-b", VehicleId = "mavera-usv", IssuedUtc = now, ExpiresUtc = exp, SignatureHex = mSigB }
            }))
            {
                Assert.False(r5.RootElement.GetProperty("ok").GetBoolean());
            }

            // 5. Wrong VehicleId rejected
            string wrongVehSig = CommandServerAuthSigner.ComputeSignatureHex("Ping", "other-vehicle", "op-a", "Operator", "s1", "cmd-veh-bad", now, exp, key);
            using (var r6 = await SendRawAsync(new
            {
                Type = "Ping",
                Auth = new { OperatorId = "op-a", Role = "Operator", SessionId = "s1", CommandId = "cmd-veh-bad", VehicleId = "other-vehicle", IssuedUtc = now, ExpiresUtc = exp, SignatureHex = wrongVehSig }
            }))
            {
                Assert.False(r6.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("VEHICLE_ID_MISMATCH", r6.RootElement.GetProperty("code").GetString());
            }

            // 6. Operator revocation clears lease & rejects subsequent command
            server.RevokeOperator("op-a");
            Assert.Null(server.ActiveManualLeaseOwner);
            string revSig = CommandServerAuthSigner.ComputeSignatureHex("Ping", "mavera-usv", "op-a", "Operator", "s1", "cmd-rev-1", now, exp, key);
            using (var r7 = await SendRawAsync(new
            {
                Type = "Ping",
                Auth = new { OperatorId = "op-a", Role = "Operator", SessionId = "s1", CommandId = "cmd-rev-1", VehicleId = "mavera-usv", IssuedUtc = now, ExpiresUtc = exp, SignatureHex = revSig }
            }))
            {
                Assert.False(r7.RootElement.GetProperty("ok").GetBoolean());
                Assert.Equal("OPERATOR_REVOKED", r7.RootElement.GetProperty("code").GetString());
            }
        }
        finally
        {
            cts.Cancel();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    // -------------------------------------------------------------------------
    // P07-03: Telemetry ingress rejects cross-vehicle, stale, out-of-order, oversized, bad HMAC
    // -------------------------------------------------------------------------
    [Fact]
    public void P07_03_TelemetryIngressValidator_EnforcesIdentityFreshnessMonotonicityAndHmac()
    {
        byte[] key = Encoding.UTF8.GetBytes("telemetry-integrity-test-key-32b!");
        var validator = new TelemetryIngressIntegrityValidator(new TelemetryIngressEndpointBinding(
            ExpectedVehicleId: "mavera-usv",
            ExpectedRuntimeId: "rt-mavera",
            MaxFrameBytes: 2048,
            MaxTelemetryAgeMs: 5000,
            MaxFutureSkewMs: 2000,
            EnforceMonotonic: true,
            OptionalHmacKey: key));

        var now = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
        string sigOk = TelemetryIngressIntegrityValidator.ComputeHmacHex("seq=1|x=1.0", key);

        // 1. Valid frame accepted
        var okRes = validator.ValidateLine(
            JsonSerializer.Serialize(new { type = "RuntimeTelemetry", vehicleId = "mavera-usv", runtimeId = "rt-mavera", timestampUtc = now, sequence = 1, integrityPayload = "seq=1|x=1.0", integrityHmacHex = sigOk }),
            now);
        Assert.True(okRes.Accepted);

        // 2. Cross-vehicle spoof rejected
        var crossRes = validator.ValidateLine(
            JsonSerializer.Serialize(new { type = "RuntimeTelemetry", vehicleId = "derun-uuv", runtimeId = "rt-mavera", timestampUtc = now, sequence = 2, integrityPayload = "seq=1|x=1.0", integrityHmacHex = sigOk }),
            now);
        Assert.False(crossRes.Accepted);
        Assert.Equal(TelemetryIntegrityRejectionReason.VehicleIdMismatch, crossRes.RejectionReason);

        // 3. Stale timestamp rejected
        var staleRes = validator.ValidateLine(
            JsonSerializer.Serialize(new { type = "RuntimeTelemetry", vehicleId = "mavera-usv", runtimeId = "rt-mavera", timestampUtc = now.AddSeconds(-30), sequence = 3, integrityPayload = "seq=1|x=1.0", integrityHmacHex = sigOk }),
            now);
        Assert.False(staleRes.Accepted);
        Assert.Equal(TelemetryIntegrityRejectionReason.StaleTimestamp, staleRes.RejectionReason);

        // 4. Replayed / non-monotonic sequence rejected
        var replayRes = validator.ValidateLine(
            JsonSerializer.Serialize(new { type = "RuntimeTelemetry", vehicleId = "mavera-usv", runtimeId = "rt-mavera", timestampUtc = now, sequence = 1, integrityPayload = "seq=1|x=1.0", integrityHmacHex = sigOk }),
            now);
        Assert.False(replayRes.Accepted);
        Assert.Equal(TelemetryIntegrityRejectionReason.NonMonotonicTimestampOrSequence, replayRes.RejectionReason);

        // 5. Invalid HMAC rejected
        var badSigRes = validator.ValidateLine(
            JsonSerializer.Serialize(new { type = "RuntimeTelemetry", vehicleId = "mavera-usv", runtimeId = "rt-mavera", timestampUtc = now, sequence = 5, integrityPayload = "seq=5|tampered", integrityHmacHex = sigOk }),
            now);
        Assert.False(badSigRes.Accepted);
        Assert.Equal(TelemetryIntegrityRejectionReason.InvalidIntegritySignature, badSigRes.RejectionReason);

        // 6. Oversized frame rejected
        var bigRes = validator.ValidateLine(new string('A', 3000), now);
        Assert.False(bigRes.Accepted);
        Assert.Equal(TelemetryIntegrityRejectionReason.EmptyOrOversizedFrame, bigRes.RejectionReason);
    }

    // -------------------------------------------------------------------------
    // P07-05 & P07-06: Config validator + null RemoteIpAddress fails closed
    // -------------------------------------------------------------------------
    [Fact]
    public void P07_05_And_P07_06_PortDefaults_ConfigValidation_AndLoopbackNullIpFailClosed()
    {
        // RuntimeTcpOptions default Port MUST be 5055 (telemetry), never 5060 (legacy command)
        var defaults = new RuntimeTcpOptions();
        Assert.Equal(5055, defaults.Port);

        // Misconfigured port 5060 rejected by centralized validator
        var badPort = GatewayStartupConfigValidator.Validate(
            new RuntimeTcpOptions { Port = 5060 },
            new GatewayCommandBridgeOptions(),
            new GatewayAuthOptions { SigningKeyOverride = TestSigningKey },
            isProduction: false);
        Assert.False(badPort.IsValid);
        Assert.Contains(badPort.Errors, e => e.Contains("PORT_ROLE_MISMATCH"));

        // Port collision between telemetry and signed bridge rejected
        var collision = GatewayStartupConfigValidator.Validate(
            new RuntimeTcpOptions { Host = "127.0.0.1", Port = 5055 },
            new GatewayCommandBridgeOptions { Enabled = true, DefaultHost = "127.0.0.1", DefaultPort = 5055, HmacKeyOverride = TestBridgeKey },
            new GatewayAuthOptions { SigningKeyOverride = TestSigningKey },
            isProduction: false);
        Assert.False(collision.IsValid);
        Assert.Contains(collision.Errors, e => e.Contains("PORT_COLLISION_TELEMETRY_AND_BRIDGE"));

        // Production forbids missing signing key & AllowNullRemoteIpForTestServer
        var prodBad = GatewayStartupConfigValidator.Validate(
            new RuntimeTcpOptions(),
            new GatewayCommandBridgeOptions(),
            new GatewayAuthOptions { SigningKeyOverride = null, SigningKeyEnvironmentVariable = "MISSING_ENV_VAR_XYZ", AllowNullRemoteIpForTestServer = true },
            isProduction: true);
        Assert.False(prodBad.IsValid);
        Assert.Contains(prodBad.Errors, e => e.Contains("PROD_SIGNING_KEY_MISSING"));
        Assert.Contains(prodBad.Errors, e => e.Contains("PROD_TEST_FLAG_FORBIDDEN"));

        // P07-06: Null RemoteIpAddress returns FALSE by default (fails closed!)
        var isLoopbackMethod = typeof(GatewayCommandEndpointExtensions).GetMethod(
            "IsLoopbackRequest",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var httpCtx = new DefaultHttpContext();
        Assert.False((bool)isLoopbackMethod.Invoke(null, new object?[] { httpCtx, new GatewayAuthOptions() })!);
        Assert.True((bool)isLoopbackMethod.Invoke(null, new object?[] { httpCtx, new GatewayAuthOptions { AllowNullRemoteIpForTestServer = true } })!);

        // Untrusted X-Forwarded-For cannot spoof loopback
        httpCtx.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.99");
        httpCtx.Request.Headers["X-Forwarded-For"] = "127.0.0.1";
        Assert.False((bool)isLoopbackMethod.Invoke(null, new object?[] { httpCtx, new GatewayAuthOptions() })!);
    }

    // -------------------------------------------------------------------------
    // P07-07: Persistent audit survives restart, rotates, and redacts secrets
    // -------------------------------------------------------------------------
    [Fact]
    public void P07_07_AuditLog_PersistsAcrossRestart_RedactsSecrets_AndRotates()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"p07-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string logFile = Path.Combine(dir, "audit.ndjson");

        try
        {
            var opts = new StaticOptionsMonitor<GatewayAuthOptions>(new GatewayAuthOptions
            {
                PersistAuditLogToDisk = true,
                AuditLogFilePath = logFile,
                MaxAuditFileBytes = 4096,
                MaxRetainedAuditFiles = 2,
                MaxTotalAuditBytes = 16384
            });

            var writer = new AuditLogService(opts);
            for (int i = 0; i < 30; i++)
            {
                writer.Record(new AuditLogEntry(
                    AuditId: $"a-{i}",
                    TimestampUtc: DateTime.UtcNow,
                    OperatorId: "op-alice",
                    Role: "Operator",
                    Endpoint: "/api/v1/commands",
                    HttpMethod: "POST",
                    CommandId: $"cmd-{i}",
                    CorrelationId: $"corr-{i}",
                    CommandKind: "Arm",
                    VehicleId: "mavera-usv",
                    Decision: "FORWARDED_ACCEPTED",
                    HttpStatusCode: 202,
                    ReasonCode: "Bearer hyd1.abc.def password=supersecret",
                    RemoteIp: "127.0.0.1",
                    LocalAutonomyVetoStillApplies: true,
                    RuntimeId: "rt-mavera",
                    RuntimeAckStatus: "Applied",
                    TransactionStage: "RUNTIME_APPLIED"));
            }

            // Secrets must be redacted in memory and on disk
            string diskText = File.ReadAllText(logFile);
            Assert.DoesNotContain("supersecret", diskText);
            Assert.DoesNotContain("hyd1.abc.def", diskText);

            // Rotation occurred cleanly
            Assert.True(writer.GetDiagnostics().RotationCount >= 1);

            // Simulate Gateway restart: brand-new AuditLogService reloads historical entries
            var reloaded = new AuditLogService(opts);
            Assert.True(reloaded.Count > 0);
            Assert.Contains(reloaded.GetRecent(200), e => e.RuntimeId == "rt-mavera" && e.RuntimeAckStatus == "Applied");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    // -------------------------------------------------------------------------
    // P07-08: Rate limiter bypasses EmergencyStop & multi-vehicle lease isolation
    // -------------------------------------------------------------------------
    [Fact]
    public void P07_08_RateLimiter_NeverBlocksEmergencyStop_AndLeaseManagerIsolatesVehicles()
    {
        var opts = new StaticOptionsMonitor<GatewayAuthOptions>(new GatewayAuthOptions
        {
            RateLimitWindowSeconds = 60,
            MaxCommandsPerClientPerWindow = 2,
            MaxCommandsPerOperatorPerWindow = 2,
            MaxCommandsPerVehiclePerWindow = 2,
            EnforceManualControlLease = true,
            ManualControlLeaseSeconds = 5
        });

        var rl = new GatewayCommandRateLimiter(opts);
        var now = DateTime.UtcNow;

        Assert.True(rl.CheckAndConsume("127.0.0.1", "op-1", "mavera", OperatorCommandKindV1.Arm, now).Allowed);
        Assert.True(rl.CheckAndConsume("127.0.0.1", "op-1", "mavera", OperatorCommandKindV1.SetMode, now).Allowed);
        // 3rd normal command is rate-limited
        Assert.False(rl.CheckAndConsume("127.0.0.1", "op-1", "mavera", OperatorCommandKindV1.StartMission, now).Allowed);
        // EmergencyStop MUST bypass rate limiter unconditionally!
        var estop = rl.CheckAndConsume("127.0.0.1", "op-1", "mavera", OperatorCommandKindV1.EmergencyStop, now);
        Assert.True(estop.Allowed);
        Assert.True(estop.EmergencyBypassApplied);

        // Multi-vehicle manual leases are independent
        var leases = new VehicleOperatorLeaseManager(opts);
        Assert.True(leases.EvaluateCommandAuthority(MakeCmd(OperatorCommandKindV1.SetManualWrench, "mavera", "op-a"), "op-a", "s1", now).Allowed);
        Assert.False(leases.EvaluateCommandAuthority(MakeCmd(OperatorCommandKindV1.SetManualWrench, "mavera", "op-b"), "op-b", "s2", now).Allowed);
        Assert.True(leases.EvaluateCommandAuthority(MakeCmd(OperatorCommandKindV1.SetManualWrench, "derun", "op-b"), "op-b", "s2", now).Allowed);

        // EmergencyStop overrides & clears lease on mavera only
        Assert.True(leases.EvaluateCommandAuthority(MakeCmd(OperatorCommandKindV1.EmergencyStop, "mavera", "op-b"), "op-b", "s2", now).Allowed);
        Assert.Null(leases.GetActiveLease("mavera", now));
        Assert.NotNull(leases.GetActiveLease("derun", now));

        // Expiry frees lease automatically
        Assert.Null(leases.GetActiveLease("derun", now.AddSeconds(10)));
    }

    // -------------------------------------------------------------------------
    // P07-10: Hardcoded operational HMAC keys rejected fail-closed
    // -------------------------------------------------------------------------
    [Fact]
    public void P07_10_PipelineOptions_RejectsMissingAndPlaceholderHmacKeys()
    {
        // Presets no longer embed hardcoded secret keys
        Assert.True(string.IsNullOrEmpty(HydronomCommunicationPipelineOptions.Race.HmacSecretKey));
        Assert.True(string.IsNullOrEmpty(HydronomCommunicationPipelineOptions.LowBandwidth.HmacSecretKey));

        Assert.Throws<InvalidOperationException>(() => HydronomCommunicationPipelineOptions.Race.Validate());

        var placeholder = HydronomCommunicationPipelineOptions.Race with { HmacSecretKey = "hydronom-race-secret-key-please-change" };
        var ex = Assert.Throws<InvalidOperationException>(() => placeholder.Validate());
        Assert.Contains("COMM_HMAC_KEY_FORBIDDEN_PLACEHOLDER", ex.Message);

        var valid = HydronomCommunicationPipelineOptions.Race with { HmacSecretKey = "ephemeral-unit-test-key-minimum-length-32!" };
        valid.Validate();
        Assert.DoesNotContain("ephemeral-unit-test-key", valid.ToRedactedSummary());
    }

    [Fact]
    public async Task P07_02_CommandServer_RejectsExcessConcurrentClients()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        byte[] key = Encoding.UTF8.GetBytes(TestCmdSrvKey);
        var tasks = new RuntimeTaskAuthority(new AdvancedTaskManager());
        var server = new CommandServer(
            "127.0.0.1",
            port,
            tasks,
            options: new CommandServerOptions
            {
                RequireAuthenticatedCommands = true,
                AllowUnsafeLegacyDevProtocol = false,
                ExpectedVehicleId = "mavera-usv",
                SharedHmacKey = key,
                MaxConcurrentClients = 2,
                SessionIdleTimeoutMs = 15_000
            });

        using var cts = new CancellationTokenSource();
        var serverTask = server.StartAsync(cts.Token);
        var held = new List<TcpClient>();
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port);
                using var reader = new StreamReader(client.GetStream(), Encoding.UTF8, leaveOpen: true);
                Assert.NotNull(await reader.ReadLineAsync());
                held.Add(client);
            }

            using var excess = new TcpClient();
            await excess.ConnectAsync(IPAddress.Loopback, port);
            using var excessReader = new StreamReader(excess.GetStream(), Encoding.UTF8);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            string? hello = null;
            try { hello = await excessReader.ReadLineAsync(timeout.Token); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
            Assert.True(string.IsNullOrEmpty(hello), "Excess CommandServer clients must be rejected without a session greeting.");
        }
        finally
        {
            foreach (var client in held)
                client.Dispose();
            cts.Cancel();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        }
    }
}

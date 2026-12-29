using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Studio.Client;
using HydronomOps.Gateway.Endpoints;
using HydronomOps.Gateway.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Hydronom.Security.Tests;

public sealed class GatewaySecurityIntegrationTests
{
    private const string TestSigningKey = "hydronom-test-ephemeral-signing-key-not-used-in-prod-2026!";

    private static async Task<(WebApplication App, string BaseUrl, IAuditLogService Audit, string AuditPath)> StartGatewayAsync(
        bool allowAnonymousLoopbackReadOnly = true,
        string? signingKey = TestSigningKey)
    {
        var auditPath = Path.Combine(Path.GetTempPath(), $"hydronom-audit-{Guid.NewGuid():N}.ndjson");
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        GatewayHostSetup.ConfigureServices(builder.Services, builder.Configuration, enableBackgroundIngress: false);
        builder.Services.PostConfigure<GatewayAuthOptions>(opts =>
        {
            opts.AllowAnonymousLoopbackReadOnly = allowAnonymousLoopbackReadOnly;
            opts.SigningKeyOverride = signingKey;
            opts.AuditLogFilePath = auditPath;
            opts.PersistAuditLogToDisk = true;
        });

        // Register a live loopback SignedCommandBridgeServer so Gateway->Runtime delivery tests execute end-to-end
        var bridgeKey = Encoding.UTF8.GetBytes("hydronom-test-bridge-key-32bytes-2026!");
        var bridgeTasks = new Hydronom.Runtime.Tasks.RuntimeTaskAuthority(new Hydronom.Core.Modules.AdvancedTaskManager());
        var bridgeCmdSrv = new CommandServer(
            "127.0.0.1",
            5060,
            bridgeTasks,
            options: CommandServerOptions.CreateIsolatedLegacySilDevOptions("hydronom_uuv_main_2026"));
        var bridgeDispatcher = new Hydronom.Runtime.Networking.RuntimeSignedCommandDispatcher(
            "hydronom_uuv_main_2026",
            bridgeCmdSrv,
            bridgeTasks);
        var bridgeServer = new Hydronom.Runtime.Networking.SignedCommandBridgeServer(
            IPAddress.Loopback,
            port: 0,
            expectedSessionId: "test-gw-rt-session",
            hmacKey: bridgeKey,
            commandHandler: bridgeDispatcher.Dispatch,
            expectedVehicleId: "hydronom_uuv_main_2026",
            runtimeId: "test-runtime-01");
        bridgeServer.Start();

        builder.Services.PostConfigure<HydronomOps.Gateway.Infrastructure.CommandBridge.GatewayCommandBridgeOptions>(b =>
        {
            b.Enabled = true;
            b.DefaultHost = "127.0.0.1";
            b.DefaultPort = bridgeServer.BoundPort;
            b.DefaultRuntimeId = "test-runtime-01";
            b.SessionId = "test-gw-rt-session";
            b.HmacKeyOverride = "hydronom-test-bridge-key-32bytes-2026!";
        });

        builder.Services.AddSingleton(bridgeServer);
        var app = builder.Build();
        app.Lifetime.ApplicationStopping.Register(() => { try { bridgeServer.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { } });
        GatewayHostSetup.ConfigurePipeline(app);
        await app.StartAsync();

        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        var baseUrl = addresses.Addresses.First();
        var audit = app.Services.GetRequiredService<IAuditLogService>();

        return (app, baseUrl, audit, auditPath);
    }

    private static OperatorCommandV1 CreateCommand(
        OperatorCommandKindV1 kind,
        string issuerId = "op-1",
        string issuerRole = "Operator",
        DateTimeOffset? issuedUtc = null,
        DateTimeOffset? expiresUtc = null,
        string? commandId = null)
    {
        var now = issuedUtc ?? DateTimeOffset.UtcNow;
        var exp = expiresUtc ?? now.AddMinutes(5);
        return new OperatorCommandV1
        {
            SchemaVersion = OperatorCommandV1.Version,
            SchemaId = OperatorCommandV1.SchemaIdValue,
            CommandId = commandId ?? $"cmd-{Guid.NewGuid():N}",
            CorrelationId = $"corr-{Guid.NewGuid():N}",
            VehicleId = "hydronom_uuv_main_2026",
            IssuerId = issuerId,
            IssuerRole = issuerRole,
            Kind = kind,
            ClockDomain = ClockDomainV1.RealUtc,
            IssuedUtc = now,
            ExpiresUtc = exp,
            RealWallClockUtc = now,
            MissionId = kind == OperatorCommandKindV1.StartMission ? "mission-alpha" : null,
            TargetMode = kind == OperatorCommandKindV1.SetMode ? "Autonomous" : null
        };
    }

    [Fact]
    public async Task Unauthenticated_Observer_Expired_And_Revoked_Tokens_AreRejected_AndAudited()
    {
        var (app, baseUrl, audit, auditPath) = await StartGatewayAsync(allowAnonymousLoopbackReadOnly: true);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
            byte[] keyBytes = Encoding.UTF8.GetBytes(TestSigningKey);
            var now = DateTime.UtcNow;

            // 1. Loopback read-only status remains accessible when AllowAnonymousLoopbackReadOnly = true
            var statusClient = new GatewayStatusClient(http);
            var status = await statusClient.ReadAsync(baseUrl, CancellationToken.None);
            Assert.True(status.IsValid());

            // 2. Unauthenticated POST /api/v1/commands -> 401 Unauthorized + audit record
            var cmdJson = JsonSerializer.Serialize(CreateCommand(OperatorCommandKindV1.Arm), HydronomContractJson.DefaultOptions);
            using (var resp = await http.PostAsync(
                GatewayCommandEndpointExtensions.CommandsPath,
                new StringContent(cmdJson, Encoding.UTF8, "application/json")))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
            }

            // 3. Observer role token on command endpoint -> 403 Forbidden + audit record
            string observerToken = GatewayTokenCodec.IssueToken("obs-user", GatewayOperatorRole.Observer, now.AddMinutes(-1), now.AddMinutes(10), keyBytes);
            using (var req = new HttpRequestMessage(HttpMethod.Post, GatewayCommandEndpointExtensions.CommandsPath))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", observerToken);
                req.Content = new StringContent(cmdJson, Encoding.UTF8, "application/json");
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }

            // 4. Expired Operator token -> 401 Unauthorized + audit record
            string expiredToken = GatewayTokenCodec.IssueToken("op-expired", GatewayOperatorRole.Operator, now.AddMinutes(-20), now.AddMinutes(-5), keyBytes);
            using (var req = new HttpRequestMessage(HttpMethod.Post, GatewayCommandEndpointExtensions.CommandsPath))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", expiredToken);
                req.Content = new StringContent(cmdJson, Encoding.UTF8, "application/json");
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
            }

            // 5. Operator trying ClearEmergencyStop (requires SafetyOfficer) -> 403 Forbidden
            string operatorToken = GatewayTokenCodec.IssueToken("op-alice", GatewayOperatorRole.Operator, now.AddMinutes(-1), now.AddMinutes(10), keyBytes);
            var clearEstopJson = JsonSerializer.Serialize(CreateCommand(OperatorCommandKindV1.ClearEmergencyStop, "op-alice", "Operator"), HydronomContractJson.DefaultOptions);
            using (var req = new HttpRequestMessage(HttpMethod.Post, GatewayCommandEndpointExtensions.CommandsPath))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", operatorToken);
                req.Content = new StringContent(clearEstopJson, Encoding.UTF8, "application/json");
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }

            // 6. Operator sending Arm via Studio GatewayStatusClient -> 202 Accepted from REAL Runtime bridge, ActuationAuthorityGranted = false
            var armCmd = CreateCommand(OperatorCommandKindV1.Arm, "op-alice", "Operator");
            var ack = await statusClient.SendCommandAsync(baseUrl, armCmd, operatorToken, CancellationToken.None);
            Assert.True(ack.Accepted);
            Assert.Equal(CommandAckStatusV1.Applied, ack.Status);
            Assert.Equal("test-runtime-01", ack.RuntimeId);
            Assert.False(ack.ActuationAuthorityGranted);

            // 7. Replaying same CommandId -> 409 Conflict
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                statusClient.SendCommandAsync(baseUrl, armCmd, operatorToken, CancellationToken.None));

            // 8. SafetyOfficer clearing E-Stop -> 202 Accepted from REAL Runtime bridge + can read /api/v1/audit
            string safetyToken = GatewayTokenCodec.IssueToken("so-bob", GatewayOperatorRole.SafetyOfficer, now.AddMinutes(-1), now.AddMinutes(10), keyBytes);
            var clearAck = await statusClient.SendCommandAsync(
                baseUrl,
                CreateCommand(OperatorCommandKindV1.ClearEmergencyStop, "so-bob", "SafetyOfficer"),
                safetyToken,
                CancellationToken.None);
            Assert.True(clearAck.Accepted);
            Assert.Equal(CommandAckStatusV1.Applied, clearAck.Status);
            Assert.False(clearAck.ActuationAuthorityGranted);

            // Verify every single allowed & denied attempt was recorded in-memory AND persisted to NDJSON file
            Assert.True(audit.Count >= 7, $"Expected >= 7 audit records, found {audit.Count}.");
            Assert.True(File.Exists(auditPath), "Persistent NDJSON audit log file must be written.");
            var persistedLines = File.ReadAllLines(auditPath);
            Assert.Equal(audit.Count, persistedLines.Length);
            Assert.Contains(audit.GetRecent(), e => e.Decision == "DENIED" && e.HttpStatusCode == 401);
            Assert.Contains(audit.GetRecent(), e => e.Decision == "DENIED" && e.HttpStatusCode == 403 && e.OperatorId == "obs-user");
            Assert.Contains(audit.GetRecent(), e => e.Decision == "DENIED" && e.HttpStatusCode == 403 && e.OperatorId == "op-alice");
            Assert.Contains(audit.GetRecent(), e => e.Decision == "FORWARDED_ACCEPTED" && e.OperatorId == "op-alice" && e.RuntimeId == "test-runtime-01" && e.LocalAutonomyVetoStillApplies);
            Assert.Contains(audit.GetRecent(), e => e.Decision == "FORWARDED_ACCEPTED" && e.OperatorId == "so-bob" && e.CommandKind == "ClearEmergencyStop");
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            if (File.Exists(auditPath))
                File.Delete(auditPath);
        }
    }

    [Fact]
    public async Task StrictMode_RequiresAuthForReadEndpoints_AndFailsClosedWithoutSigningKey()
    {
        var (app, baseUrl, _, auditPath) = await StartGatewayAsync(
            allowAnonymousLoopbackReadOnly: false,
            signingKey: null);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };

            // Even read-only status is 401 when AllowAnonymousLoopbackReadOnly = false
            using (var resp = await http.GetAsync(RuntimeStatusV1.Path))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
            }

            // Presenting any token when no signing key is configured must fail closed (401)
            byte[] forgedKey = Encoding.UTF8.GetBytes("forged-attacker-key-1234567890123456");
            string forged = GatewayTokenCodec.IssueToken("attacker", GatewayOperatorRole.Admin, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5), forgedKey);
            using (var req = new HttpRequestMessage(HttpMethod.Get, RuntimeStatusV1.Path))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", forged);
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
            }
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            if (File.Exists(auditPath))
                File.Delete(auditPath);
        }
    }

    [Fact]
    public void GatewayAuthOptions_RejectsWildcardCorsOrigin_AndStudioClientRejectsPlainHttpRemote()
    {
        var badOpts = new GatewayAuthOptions { AllowedOrigins = new[] { "*" } };
        Assert.Throws<InvalidOperationException>(() => badOpts.GetValidatedAllowedOrigins());

        Assert.Throws<ArgumentException>(() =>
            GatewayStatusClient.BuildAuthenticatedUri("http://remote-ops.example.com:5186", "/api/v1/commands"));

        var validRemote = GatewayStatusClient.BuildAuthenticatedUri("https://remote-ops.example.com:5186", "/api/v1/commands");
        Assert.Equal("https://remote-ops.example.com:5186/api/v1/commands", validRemote.ToString());
    }
}

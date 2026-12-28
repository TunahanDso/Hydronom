using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using Hydronom.Core.Vehicles;
using Hydronom.Runtime.Commissioning;
using Hydronom.Runtime.Vehicles;
using Hydronom.Studio.Client.Commissioning;
using HydronomOps.Gateway.Endpoints;
using HydronomOps.Gateway.Security;
using HydronomOps.Gateway.Services.Commissioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Hydronom.Autonomy.AcceptanceTests;

public sealed class CommissioningGatewayEndpointTests
{
    private const string SigningKey = "hydronom-commissioning-ephemeral-test-key-2026-real!";

    private static async Task<(WebApplication App, string BaseUrl, IAuditLogService Audit, string AuditPath)> StartGatewayAsync()
    {
        var auditPath = Path.Combine(Path.GetTempPath(), $"hydronom-comm-audit-{Guid.NewGuid():N}.ndjson");
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        GatewayHostSetup.ConfigureServices(builder.Services, builder.Configuration, enableBackgroundIngress: false);
        builder.Services.PostConfigure<GatewayAuthOptions>(opts =>
        {
            opts.AllowAnonymousLoopbackReadOnly = true;
            opts.SigningKeyOverride = SigningKey;
            opts.AuditLogFilePath = auditPath;
        });

        var app = builder.Build();
        GatewayHostSetup.ConfigurePipeline(app);
        await app.StartAsync();

        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        return (app, addresses.Addresses.First(), app.Services.GetRequiredService<IAuditLogService>(), auditPath);
    }

    [Fact]
    public async Task HydAc19_GatewayCommissioningHttpAndWebSocket_EnforcesRbac_RevisionConflict_Audit_AndStudioParity()
    {
        var (app, baseUrl, audit, auditPath) = await StartGatewayAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
            byte[] keyBytes = Encoding.UTF8.GetBytes(SigningKey);
            var now = DateTime.UtcNow;

            string observerToken = GatewayTokenCodec.IssueToken("web-observer", GatewayOperatorRole.Observer, now.AddMinutes(-1), now.AddMinutes(10), keyBytes);
            string operatorToken = GatewayTokenCodec.IssueToken("web-operator", GatewayOperatorRole.Operator, now.AddMinutes(-1), now.AddMinutes(10), keyBytes);

            // 1. Initial GET /api/v1/commissioning/status returns canonical idle schema (zero fake devices/metrics)
            var initialJson = await http.GetStringAsync(CommissioningEndpointExtensions.StatusPath);
            var studioVm = new AutonomousCommissioningWorkspaceModel();
            Assert.True(studioVm.TryApplyGatewayStatusJson(initialJson, out string parseErr), parseErr);
            Assert.Equal(0, studioVm.SessionRevision);
            Assert.Empty(studioVm.Devices);
            Assert.Equal("nominal_6dof_v1", studioVm.ActiveModelHash);

            // 2. Unauthenticated mutation -> 401 Unauthorized
            using (var resp = await http.PostAsync(
                CommissioningEndpointExtensions.CancelPath,
                new StringContent("{\"reason\":\"unauth\"}", Encoding.UTF8, "application/json")))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
            }

            // 3. Observer (read-only) mutation -> 403 Forbidden + DENIED audit entry
            foreach (string path in new[]
            {
                CommissioningEndpointExtensions.PromotePath,
                CommissioningEndpointExtensions.RollbackPath,
                CommissioningEndpointExtensions.CancelPath
            })
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, path)
                {
                    Content = new StringContent("{\"expectedRevision\":0,\"candidateModelHash\":\"m2\"}", Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", observerToken);
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
            }

            Assert.Contains(audit.GetRecent(20), a => a.Decision == "DENIED" && string.Equals(a.CommandKind, "commissioning.promote", StringComparison.Ordinal));

            // 4. Connect a real WebSocket client to /ws and verify live commissioning.state broadcast!
            using var ws = new ClientWebSocket();
            var wsUri = new Uri(baseUrl.Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase) + "/ws");
            await ws.ConnectAsync(wsUri, CancellationToken.None);

            // 5. Operator ingests real commissioning session snapshot
            var ingestReq = new GatewayCommissioningIngestRequest(
                VehicleId: "hydronom-usv-mavera-2026",
                SessionStatus: "Shadow candidate staged from independent held-out validation",
                ActiveModelHash: "nominal_6dof_v1",
                ShadowModelHash: "learned_mavera_v2_sha256",
                ActiveExperimentId: "exp_surge_drag_step",
                Devices: new[]
                {
                    new GatewayCommissioningDeviceDto(
                        "hwserial:MAV-001|board:hydrust_mavera@revA", "hydrust_mavera", "revA",
                        "HydRustRunning", "RecognizedUnique", "/dev/ttyACM0", AutomaticWritePermitted: false)
                },
                Inventory: new[]
                {
                    new ComponentEvidenceV1(
                        1, "imu_primary", "Imu", "spi0", "0x01", "imu_link", "rad/s",
                        DateTimeOffset.UtcNow, EvidenceProvenanceKind.HardwareReported, null, null, null,
                        ComponentHealthCodeV1.Healthy, MotorPresenceEvidenceV1.NotApplicable, null)
                },
                ProfileBuilderPrompts: new[] { "Verify primary IMU lever arm in base_link metres." },
                PlannedExperiments: Array.Empty<ExperimentPlanV1>(),
                LearningTimeline: Array.Empty<ExperimentResultV1>(),
                ParameterConfidences: new[]
                {
                    new GatewayParameterConfidenceDto("mass_kg", "23.05 +/- 0.32", "kg", true, "Estimated", "surge-step")
                });

            using (var req = new HttpRequestMessage(HttpMethod.Post, CommissioningEndpointExtensions.SessionPath))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", operatorToken);
                req.Content = new StringContent(JsonSerializer.Serialize(ingestReq), Encoding.UTF8, "application/json");
                using var resp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                string body = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(body);
                Assert.False(doc.RootElement.GetProperty("actuationAuthorityGranted").GetBoolean());
            }

            // Read live WebSocket frame and confirm commissioning.state arrived over real WS!
            string? wsFrame = await ReceiveTextMessageContainingAsync(ws, "commissioning.state", TimeSpan.FromSeconds(3));
            Assert.NotNull(wsFrame);
            Assert.Contains("learned_mavera_v2_sha256", wsFrame, StringComparison.Ordinal);

            // Sync Studio workspace directly from Gateway HTTP GET /status -> exact parity!
            string updatedStatus = await http.GetStringAsync(CommissioningEndpointExtensions.StatusPath);
            Assert.True(studioVm.TryApplyGatewayStatusJson(updatedStatus, out parseErr), parseErr);
            Assert.Equal(1, studioVm.SessionRevision);
            Assert.Single(studioVm.Devices);
            Assert.Single(studioVm.Inventory);
            Assert.Equal("learned_mavera_v2_sha256", studioVm.ShadowModelHash);

            // 6. Stale concurrent client revision -> 409 Conflict!
            using (var staleReq = new HttpRequestMessage(HttpMethod.Post, CommissioningEndpointExtensions.PromotePath))
            {
                staleReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", operatorToken);
                staleReq.Content = new StringContent(
                    JsonSerializer.Serialize(new GatewayPromoteModelRequest(0, "learned_mavera_v2_sha256", null, null)),
                    Encoding.UTF8, "application/json");
                using var resp = await http.SendAsync(staleReq);
                Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);
            }

            // 7. Current revision promote with real validated metrics -> 200 OK
            using (var promReq = new HttpRequestMessage(HttpMethod.Post, CommissioningEndpointExtensions.PromotePath))
            {
                promReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", operatorToken);
                promReq.Content = new StringContent(
                    JsonSerializer.Serialize(new GatewayPromoteModelRequest(
                        1, "learned_mavera_v2_sha256",
                        new[] { "mavera-holdout-seed1337" },
                        new Dictionary<string, double> { ["heldOutPosRmseM"] = 0.0237 })),
                    Encoding.UTF8, "application/json");
                using var resp = await http.SendAsync(promReq);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            }

            // 8. Atomic rollback -> 200 OK restores nominal_6dof_v1
            using (var rbReq = new HttpRequestMessage(HttpMethod.Post, CommissioningEndpointExtensions.RollbackPath))
            {
                rbReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", operatorToken);
                rbReq.Content = new StringContent(
                    JsonSerializer.Serialize(new GatewayRollbackModelRequest(2, "OPERATOR_VERIFICATION_ROLLBACK")),
                    Encoding.UTF8, "application/json");
                using var resp = await http.SendAsync(rbReq);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                string body = await resp.Content.ReadAsStringAsync();
                Assert.Contains("\"activeModelHash\":\"nominal_6dof_v1\"", body, StringComparison.OrdinalIgnoreCase);
            }

            // 9. Cancel active experiment -> 200 OK clears activeExperimentId
            using (var cancelReq = new HttpRequestMessage(HttpMethod.Post, CommissioningEndpointExtensions.CancelPath))
            {
                cancelReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", operatorToken);
                cancelReq.Content = new StringContent("{\"reason\":\"TEST_CANCEL\"}", Encoding.UTF8, "application/json");
                using var resp = await http.SendAsync(cancelReq);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                string body = await resp.Content.ReadAsStringAsync();
                Assert.Contains("CANCELLED:exp_surge_drag_step", body, StringComparison.Ordinal);
            }

            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            try { if (File.Exists(auditPath)) File.Delete(auditPath); } catch { }
        }
    }

    [Fact]
    public void HydAc14_ClosedLoopOrchestrator_UncertaintyShrinksFromRealFisherExcitation_NotFixedDecay()
    {
        string repoRoot = FindRepoRoot();
        string profilesRoot = Path.Combine(repoRoot, "src", "Hydronom.Runtime", "Vehicles", "Profiles");
        var mavera = new VehicleProfileJsonLoader()
            .LoadProfilesFromRoot(profilesRoot, failOnInvalid: true)
            .Single(p => p.Identity.ProfileId == "hydronom_usv_mavera_2026");

        var orch = new ClosedLoopLearningOrchestrator();
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

        var weakAuth = new ExperimentAuthorityController();
        var weak = orch.RunLoop(
            "weak-fisher", mavera, weakAuth,
            (exp, corr) => new ExecutedSilExperimentObservation(
                corr, exp.ExperimentId, true, 10, 0, 0, 0,
                MeasuredDisplacementM: 0.08, MeasuredYawDeltaDeg: 0.08,
                AppliedMeanForceN: 0.1, AppliedMeanTorqueNm: 0.02,
                ActualDurationSeconds: 1.0, ActualEnergyWh: 0.002),
            maxTotalDurationSeconds: 10.0, maxTotalEnergyWh: 1.0, startUtc: now, maxIterations: 1);

        var strongAuth = new ExperimentAuthorityController();
        var strong = orch.RunLoop(
            "strong-fisher", mavera, strongAuth,
            (exp, corr) => new ExecutedSilExperimentObservation(
                corr, exp.ExperimentId, true, 40, 0, 0, 0,
                MeasuredDisplacementM: 2.5, MeasuredYawDeltaDeg: 25.0,
                AppliedMeanForceN: 12.0, AppliedMeanTorqueNm: 1.5,
                ActualDurationSeconds: 2.5, ActualEnergyWh: 0.05),
            maxTotalDurationSeconds: 10.0, maxTotalEnergyWh: 1.0, startUtc: now, maxIterations: 1);

        Assert.Single(weak.Iterations);
        Assert.Single(strong.Iterations);
        // Stronger verified physical excitation MUST yield strictly lower Fisher posterior uncertainty than weak excitation!
        Assert.True(strong.FinalUncertainty < weak.FinalUncertainty * 0.5,
            $"Expected Fisher uncertainty to depend on real excitation (strong={strong.FinalUncertainty:F4}, weak={weak.FinalUncertainty:F4}).");
        Assert.True(weak.FinalUncertainty > 0.85,
            $"Weak excitation should leave high uncertainty (>0.85), got {weak.FinalUncertainty:F4}.");
    }

    private static async Task<string?> ReceiveTextMessageContainingAsync(ClientWebSocket ws, string needle, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var buf = new byte[16 * 1024];
        while (!cts.IsCancellationRequested)
        {
            var sb = new StringBuilder();
            WebSocketReceiveResult res;
            do
            {
                res = await ws.ReceiveAsync(buf, cts.Token);
                if (res.MessageType == WebSocketMessageType.Close) return null;
                sb.Append(Encoding.UTF8.GetString(buf, 0, res.Count));
            } while (!res.EndOfMessage);

            string msg = sb.ToString();
            if (msg.Contains(needle, StringComparison.Ordinal))
                return msg;
        }
        return null;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Hydronom.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Hydronom.sln not found.");
    }
}

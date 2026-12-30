using System;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using HydronomOps.Gateway.Infrastructure.Time;
using HydronomOps.Gateway.Security;
using HydronomOps.Gateway.Services.Commissioning;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace HydronomOps.Gateway.Endpoints;

/// <summary>
/// HYD-AC-19: Versioned HTTP endpoints for Autonomous Commissioning shared by Web Ops, Studio Ops, and CLI.
/// - GET /api/v1/commissioning/status: returns real canonical snapshot + resolved caller RBAC role.
/// - POST /api/v1/commissioning/session|promote|rollback|cancel: strict TLS/Auth/Operator+ RBAC + audit log + WS broadcast.
/// - NEVER grants direct physical actuation authority (actuationAuthorityGranted = false).
/// </summary>
public static class CommissioningEndpointExtensions
{
    public const string BasePath = "/api/v1/commissioning";
    public const string StatusPath = "/api/v1/commissioning/status";
    public const string SessionPath = "/api/v1/commissioning/session";
    public const string PromotePath = "/api/v1/commissioning/promote";
    public const string RollbackPath = "/api/v1/commissioning/rollback";
    public const string CancelPath = "/api/v1/commissioning/cancel";

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public static IEndpointRouteBuilder MapCommissioningEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(StatusPath, (
            HttpContext ctx,
            GatewayCommissioningService service) =>
        {
            string role = OperatorRolePolicy.TryGetPrincipalRole(ctx.User, out var r)
                ? r.ToString()
                : "Observer";
            return Results.Json(service.GetSnapshot(role), JsonOpts);
        });

        endpoints.MapPost(SessionPath, async (
            HttpContext ctx,
            GatewayCommissioningService service,
            IOptionsMonitor<GatewayAuthOptions> authOptions,
            IAuditLogService auditLog,
            ISystemClock clock) =>
        {
            var gate = AuthorizeMutation(ctx, authOptions.CurrentValue, auditLog, clock, "commissioning.session", out var role);
            if (gate is not null) return gate;

            GatewayCommissioningIngestRequest? req;
            try
            {
                req = await JsonSerializer.DeserializeAsync<GatewayCommissioningIngestRequest>(ctx.Request.Body, JsonOpts, ctx.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "INVALID_COMMISSIONING_SESSION_JSON" });
            }
            if (req is null) return Results.BadRequest(new { error = "EMPTY_COMMISSIONING_SESSION_PAYLOAD" });

            var outcome = await service.IngestSessionAsync(req, role.ToString(), ctx.RequestAborted);
            RecordAudit(auditLog, clock.UtcNow, ctx, "commissioning.session", "ALLOWED", outcome.StatusCode, outcome.Reason);
            return Results.Json(new
            {
                succeeded = outcome.Succeeded,
                reason = outcome.Reason,
                actuationAuthorityGranted = false,
                snapshot = outcome.Snapshot
            }, JsonOpts, statusCode: outcome.StatusCode);
        });

        endpoints.MapPost(PromotePath, async (
            HttpContext ctx,
            GatewayCommissioningService service,
            IOptionsMonitor<GatewayAuthOptions> authOptions,
            IAuditLogService auditLog,
            ISystemClock clock) =>
        {
            var gate = AuthorizeMutation(ctx, authOptions.CurrentValue, auditLog, clock, "commissioning.promote", out var role);
            if (gate is not null) return gate;

            GatewayPromoteModelRequest? req;
            try
            {
                req = await JsonSerializer.DeserializeAsync<GatewayPromoteModelRequest>(ctx.Request.Body, JsonOpts, ctx.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "INVALID_PROMOTE_JSON" });
            }
            if (req is null) return Results.BadRequest(new { error = "EMPTY_PROMOTE_PAYLOAD" });

            var outcome = await service.PromoteShadowModelAsync(req, role.ToString(), ctx.RequestAborted);
            RecordAudit(auditLog, clock.UtcNow, ctx, "commissioning.promote", outcome.Succeeded ? "ALLOWED" : "DENIED", outcome.StatusCode, outcome.Reason);
            return Results.Json(new
            {
                succeeded = outcome.Succeeded,
                reason = outcome.Reason,
                actuationAuthorityGranted = false,
                snapshot = outcome.Snapshot
            }, JsonOpts, statusCode: outcome.StatusCode);
        });

        endpoints.MapPost(RollbackPath, async (
            HttpContext ctx,
            GatewayCommissioningService service,
            IOptionsMonitor<GatewayAuthOptions> authOptions,
            IAuditLogService auditLog,
            ISystemClock clock) =>
        {
            var gate = AuthorizeMutation(ctx, authOptions.CurrentValue, auditLog, clock, "commissioning.rollback", out var role);
            if (gate is not null) return gate;

            GatewayRollbackModelRequest? req;
            try
            {
                req = await JsonSerializer.DeserializeAsync<GatewayRollbackModelRequest>(ctx.Request.Body, JsonOpts, ctx.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "INVALID_ROLLBACK_JSON" });
            }
            if (req is null) return Results.BadRequest(new { error = "EMPTY_ROLLBACK_PAYLOAD" });

            var outcome = await service.RollbackModelAsync(req, role.ToString(), ctx.RequestAborted);
            RecordAudit(auditLog, clock.UtcNow, ctx, "commissioning.rollback", outcome.Succeeded ? "ALLOWED" : "DENIED", outcome.StatusCode, outcome.Reason);
            return Results.Json(new
            {
                succeeded = outcome.Succeeded,
                reason = outcome.Reason,
                actuationAuthorityGranted = false,
                snapshot = outcome.Snapshot
            }, JsonOpts, statusCode: outcome.StatusCode);
        });

        endpoints.MapPost(CancelPath, async (
            HttpContext ctx,
            GatewayCommissioningService service,
            IOptionsMonitor<GatewayAuthOptions> authOptions,
            IAuditLogService auditLog,
            ISystemClock clock) =>
        {
            var gate = AuthorizeMutation(ctx, authOptions.CurrentValue, auditLog, clock, "commissioning.cancel", out var role);
            if (gate is not null) return gate;

            GatewayCancelExperimentRequest req;
            try
            {
                req = await JsonSerializer.DeserializeAsync<GatewayCancelExperimentRequest>(ctx.Request.Body, JsonOpts, ctx.RequestAborted)
                      ?? new GatewayCancelExperimentRequest("OPERATOR_CANCEL");
            }
            catch (JsonException)
            {
                req = new GatewayCancelExperimentRequest("OPERATOR_CANCEL");
            }

            var outcome = await service.CancelActiveExperimentAsync(req, role.ToString(), ctx.RequestAborted);
            RecordAudit(auditLog, clock.UtcNow, ctx, "commissioning.cancel", outcome.Succeeded ? "ALLOWED" : "DENIED", outcome.StatusCode, outcome.Reason);
            return Results.Json(new
            {
                succeeded = outcome.Succeeded,
                reason = outcome.Reason,
                actuationAuthorityGranted = false,
                snapshot = outcome.Snapshot
            }, JsonOpts, statusCode: outcome.StatusCode);
        });

        return endpoints;
    }

    private static IResult? AuthorizeMutation(
        HttpContext ctx,
        GatewayAuthOptions authOptions,
        IAuditLogService auditLog,
        ISystemClock clock,
        string actionName,
        out GatewayOperatorRole callerRole)
    {
        callerRole = GatewayOperatorRole.Observer;
        var nowUtc = clock.UtcNow;

        if (authOptions.RequireTlsOutsideLoopback &&
            !GatewayCommandEndpointExtensions.IsLoopbackRequest(ctx, authOptions) &&
            !ctx.Request.IsHttps)
        {
            RecordAudit(auditLog, nowUtc, ctx, actionName, "DENIED", StatusCodes.Status403Forbidden, "TLS_REQUIRED_OUTSIDE_LOOPBACK");
            return Results.Json(new { error = "TLS_REQUIRED_OUTSIDE_LOOPBACK" }, statusCode: StatusCodes.Status403Forbidden);
        }

        if (ctx.User?.Identity?.IsAuthenticated != true ||
            !OperatorRolePolicy.TryGetPrincipalRole(ctx.User, out callerRole))
        {
            var failureReason = ctx.Items.TryGetValue(TokenAuthenticationHandler.AuthFailureReasonItemKey, out var r) && r is string s
                ? s
                : "AUTHENTICATION_REQUIRED";
            RecordAudit(auditLog, nowUtc, ctx, actionName, "DENIED", StatusCodes.Status401Unauthorized, failureReason);
            return Results.Json(new { error = failureReason }, statusCode: StatusCodes.Status401Unauthorized);
        }

        if (callerRole < GatewayOperatorRole.Operator)
        {
            string reason = $"INSUFFICIENT_ROLE:{callerRole}<{GatewayOperatorRole.Operator}";
            RecordAudit(auditLog, nowUtc, ctx, actionName, "DENIED", StatusCodes.Status403Forbidden, reason);
            return Results.Json(new { error = reason }, statusCode: StatusCodes.Status403Forbidden);
        }

        return null;
    }

    private static void RecordAudit(
        IAuditLogService auditLog,
        DateTime nowUtc,
        HttpContext ctx,
        string actionName,
        string decision,
        int statusCode,
        string reason)
    {
        var user = ctx.User;
        var subject = user?.FindFirstValue(ClaimTypes.NameIdentifier)
                      ?? user?.Identity?.Name
                      ?? "anonymous";
        var role = user?.FindFirstValue(ClaimTypes.Role) ?? "None";
        var remoteIp = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        auditLog.Record(new AuditLogEntry(
            AuditId: $"comm-{Guid.NewGuid():N}",
            TimestampUtc: nowUtc,
            OperatorId: subject,
            Role: role,
            Endpoint: ctx.Request.Path.Value ?? BasePath,
            HttpMethod: ctx.Request.Method,
            CommandId: null,
            CorrelationId: null,
            CommandKind: actionName,
            VehicleId: "hydronom-main",
            Decision: decision,
            HttpStatusCode: statusCode,
            ReasonCode: reason,
            RemoteIp: remoteIp,
            LocalAutonomyVetoStillApplies: true));
    }
}

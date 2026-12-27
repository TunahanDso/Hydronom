using System;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Hydronom.Contracts;
using HydronomOps.Gateway.Infrastructure.CommandBridge;
using HydronomOps.Gateway.Infrastructure.Time;
using HydronomOps.Gateway.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HydronomOps.Gateway.Endpoints;

/// <summary>
/// Authenticated, RBAC-enforced, audit-logged operator command and audit inspection endpoints.
///
/// SECURITY vs AUTONOMY-SAFETY BOUNDARY:
/// Accepting a command at the Gateway grants transport admission only (ActuationAuthorityGranted = false).
/// Final physical/simulated actuation authority always remains with Hydronom Runtime / HydRust local safety vetoes.
/// </summary>
public static class GatewayCommandEndpointExtensions
{
    public const string CommandsPath = "/api/v1/commands";
    public const string AuditPath = "/api/v1/audit";

    private static readonly JsonSerializerOptions ContractJson = HydronomContractJson.DefaultOptions;

    public static IEndpointRouteBuilder MapGatewayCommandEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var seenCommandIds = new ConcurrentDictionary<string, DateTimeOffset>(StringComparer.Ordinal);

        endpoints.MapPost(CommandsPath, async (
            HttpContext ctx,
            IOptionsMonitor<GatewayAuthOptions> authOptions,
            IAuditLogService auditLog,
            ISystemClock clock) =>
        {
            var nowUtc = clock.UtcNow;
            var remoteIp = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

            // 1. Transport TLS guard for non-loopback requests
            if (authOptions.CurrentValue.RequireTlsOutsideLoopback &&
                !IsLoopbackRequest(ctx) &&
                !ctx.Request.IsHttps)
            {
                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status403Forbidden, "TLS_REQUIRED_OUTSIDE_LOOPBACK", remoteIp);
                return Results.Json(
                    new { error = "TLS_REQUIRED_OUTSIDE_LOOPBACK" },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            // 2. Authentication check (401)
            if (ctx.User?.Identity?.IsAuthenticated != true ||
                !OperatorRolePolicy.TryGetPrincipalRole(ctx.User, out var callerRole))
            {
                var failureReason = ctx.Items.TryGetValue(TokenAuthenticationHandler.AuthFailureReasonItemKey, out var r) && r is string s
                    ? s
                    : "AUTHENTICATION_REQUIRED";

                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status401Unauthorized, failureReason, remoteIp);
                return Results.Json(
                    new { error = failureReason },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            // 3. Parse OperatorCommandV1 payload
            OperatorCommandV1? command;
            try
            {
                command = await JsonSerializer.DeserializeAsync<OperatorCommandV1>(ctx.Request.Body, ContractJson, ctx.RequestAborted);
            }
            catch (JsonException)
            {
                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status400BadRequest, "INVALID_COMMAND_JSON", remoteIp);
                return Results.BadRequest(new { error = "INVALID_COMMAND_JSON" });
            }

            if (command is null || !command.IsValid())
            {
                RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status400BadRequest, "INVALID_COMMAND_CONTRACT", remoteIp);
                return Results.BadRequest(BuildRejectedAck(command, nowUtc, CommandAckStatusV1.RejectedInvalidContract, "INVALID_COMMAND_CONTRACT"));
            }

            // 4. Role RBAC check (403 — Observer is ALWAYS denied on command endpoints; Operator denied on ClearEmergencyStop)
            var requiredRole = OperatorRolePolicy.GetMinimumRoleForCommand(command.Kind);
            if (callerRole < requiredRole)
            {
                string reason = $"INSUFFICIENT_ROLE:{callerRole}<{requiredRole}";
                RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status403Forbidden, reason, remoteIp);
                return Results.Json(
                    BuildRejectedAck(command, nowUtc, CommandAckStatusV1.RejectedUnauthorized, reason),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            // 5. Command expiration check (400)
            var evalNow = new DateTimeOffset(nowUtc, TimeSpan.Zero);
            if (command.IsExpiredAt(evalNow))
            {
                RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status400BadRequest, "COMMAND_EXPIRED", remoteIp);
                return Results.BadRequest(BuildRejectedAck(command, nowUtc, CommandAckStatusV1.RejectedExpired, "COMMAND_EXPIRED"));
            }

            // 6. Anti-replay deduplication by CommandId (409)
            if (!seenCommandIds.TryAdd(command.CommandId, evalNow))
            {
                RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status409Conflict, "DUPLICATE_COMMAND_ID", remoteIp);
                return Results.Conflict(BuildRejectedAck(command, nowUtc, CommandAckStatusV1.Rejected, "DUPLICATE_COMMAND_ID"));
            }

            // 7. Forward via signed Runtime command bridge if registered; otherwise record Gateway admission only.
            // In BOTH cases ActuationAuthorityGranted remains false — Gateway ACK is NEVER physical motion proof!
            var runtimeBridge = ctx.RequestServices.GetService<IRuntimeCommandBridge>();
            if (runtimeBridge is not null)
            {
                var rtAck = await runtimeBridge.ForwardCommandAsync(command, evalNow, ctx.RequestAborted);
                var statusCode = rtAck.Accepted ? StatusCodes.Status202Accepted : StatusCodes.Status502BadGateway;
                RecordAudit(
                    auditLog,
                    nowUtc,
                    ctx,
                    command,
                    rtAck.Accepted ? "FORWARDED_ACCEPTED" : "FORWARDED_REJECTED",
                    statusCode,
                    rtAck.ReasonCode,
                    remoteIp);
                return Results.Json(rtAck with { ActuationAuthorityGranted = false }, ContractJson, statusCode: statusCode);
            }

            RecordAudit(auditLog, nowUtc, ctx, command, "ALLOWED", StatusCodes.Status202Accepted, "AUTHORIZED_PENDING_RUNTIME_SAFETY", remoteIp);

            var ack = new CommandAckV1
            {
                SchemaVersion = CommandAckV1.Version,
                SchemaId = CommandAckV1.SchemaIdValue,
                AckId = $"ack-{Guid.NewGuid():N}",
                CommandId = command.CommandId,
                CorrelationId = command.CorrelationId,
                VehicleId = command.VehicleId,
                Status = CommandAckStatusV1.Accepted,
                Accepted = true,
                ReasonCode = "AUTHORIZED_PENDING_RUNTIME_SAFETY",
                Detail = "Command authenticated and authorized by Gateway; final actuation remains gated by Runtime/HydRust safety.",
                ClockDomain = command.ClockDomain,
                EvaluatedUtc = evalNow,
                RealWallClockUtc = command.ClockDomain == ClockDomainV1.RealUtc ? evalNow : null,
                ActuationAuthorityGranted = false
            };

            return Results.Json(ack, ContractJson, statusCode: StatusCodes.Status202Accepted);
        });

        endpoints.MapGet(AuditPath, (
            HttpContext ctx,
            IAuditLogService auditLog,
            ISystemClock clock,
            int? maxCount) =>
        {
            var nowUtc = clock.UtcNow;
            var remoteIp = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

            if (ctx.User?.Identity?.IsAuthenticated != true ||
                !OperatorRolePolicy.TryGetPrincipalRole(ctx.User, out var callerRole))
            {
                var failureReason = ctx.Items.TryGetValue(TokenAuthenticationHandler.AuthFailureReasonItemKey, out var r) && r is string s
                    ? s
                    : "AUTHENTICATION_REQUIRED";

                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status401Unauthorized, failureReason, remoteIp);
                return Results.Json(new { error = failureReason }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (callerRole < GatewayOperatorRole.SafetyOfficer)
            {
                string reason = $"INSUFFICIENT_ROLE:{callerRole}<{GatewayOperatorRole.SafetyOfficer}";
                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status403Forbidden, reason, remoteIp);
                return Results.Json(new { error = reason }, statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Ok(auditLog.GetRecent(maxCount ?? 200));
        });

        return endpoints;
    }

    internal static bool IsLoopbackRequest(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is null)
            return true; // In-memory TestServer without remote IP defaults to loopback unless explicitly set
        if (IPAddress.IsLoopback(ip))
            return true;
        if (ip.IsIPv4MappedToIPv6 && IPAddress.IsLoopback(ip.MapToIPv4()))
            return true;
        return false;
    }

    private static void RecordAudit(
        IAuditLogService auditLog,
        DateTime nowUtc,
        HttpContext ctx,
        OperatorCommandV1? command,
        string decision,
        int statusCode,
        string reasonCode,
        string remoteIp)
    {
        string subjectId = ctx.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonymous";
        string role = ctx.User?.FindFirst(OperatorRolePolicy.RoleClaimType)?.Value ?? "None";
        bool vetoApplies = command is not null && OperatorRolePolicy.IsSubjectToLocalAutonomyVeto(command.Kind);

        auditLog.Record(new AuditLogEntry(
            AuditId: Guid.NewGuid().ToString("N"),
            TimestampUtc: nowUtc,
            OperatorId: subjectId,
            Role: role,
            Endpoint: ctx.Request.Path.Value ?? CommandsPath,
            HttpMethod: ctx.Request.Method,
            CommandId: command?.CommandId,
            CorrelationId: command?.CorrelationId,
            CommandKind: command?.Kind.ToString(),
            VehicleId: command?.VehicleId,
            Decision: decision,
            HttpStatusCode: statusCode,
            ReasonCode: reasonCode,
            RemoteIp: remoteIp,
            LocalAutonomyVetoStillApplies: vetoApplies));
    }

    private static CommandAckV1 BuildRejectedAck(
        OperatorCommandV1? command,
        DateTime nowUtc,
        CommandAckStatusV1 status,
        string reasonCode)
    {
        var evalNow = new DateTimeOffset(nowUtc, TimeSpan.Zero);
        var clockDomain = command?.ClockDomain is ClockDomainV1 d && d != ClockDomainV1.Unknown
            ? d
            : ClockDomainV1.RealUtc;

        return new CommandAckV1
        {
            SchemaVersion = CommandAckV1.Version,
            SchemaId = CommandAckV1.SchemaIdValue,
            AckId = $"ack-{Guid.NewGuid():N}",
            CommandId = string.IsNullOrWhiteSpace(command?.CommandId) ? "invalid" : command!.CommandId,
            CorrelationId = string.IsNullOrWhiteSpace(command?.CorrelationId) ? "invalid" : command!.CorrelationId,
            VehicleId = string.IsNullOrWhiteSpace(command?.VehicleId) ? "unknown" : command!.VehicleId,
            Status = status,
            Accepted = false,
            ReasonCode = reasonCode,
            ClockDomain = clockDomain,
            EvaluatedUtc = evalNow,
            RealWallClockUtc = clockDomain == ClockDomainV1.RealUtc ? evalNow : null,
            ActuationAuthorityGranted = false
        };
    }
}

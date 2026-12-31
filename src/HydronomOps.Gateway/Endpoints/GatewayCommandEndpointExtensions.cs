using System;
using System.Collections.Concurrent;
using System.Linq;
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
/// Authenticated, RBAC-enforced, rate-limited, lease-checked, audit-logged operator command,
/// manual-control lease, and audit inspection endpoints (P07-01 / P07-06 / P07-07 / P07-08).
///
/// SECURITY vs AUTONOMY-SAFETY BOUNDARY:
/// - Gateway NEVER reports Accepted=true when no Runtime command bridge is registered/available (fails closed 503).
/// - EmergencyStop unconditionally bypasses rate limiting and overrides active manual leases.
/// - ActuationAuthorityGranted is ALWAYS false at Gateway — final actuation remains with Runtime / HydRust.
/// </summary>
public static class GatewayCommandEndpointExtensions
{
    public const string CommandsPath = "/api/v1/commands";
    public const string AuditPath = "/api/v1/audit";
    public const string LeasesPath = "/api/v1/leases";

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
            var opts = authOptions.CurrentValue;
            var nowUtc = clock.UtcNow;
            var remoteIp = ResolveClientIpString(ctx, opts);

            // 1. Transport TLS guard for non-loopback requests (P07-06: null IP fails closed unless explicit test opt-in)
            if (opts.RequireTlsOutsideLoopback &&
                !IsLoopbackRequest(ctx, opts) &&
                !ctx.Request.IsHttps)
            {
                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status403Forbidden,
                    "TLS_REQUIRED_OUTSIDE_LOOPBACK", remoteIp, stage: "GATEWAY_TRANSPORT");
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

                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status401Unauthorized,
                    failureReason, remoteIp, stage: "GATEWAY_AUTH");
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
                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status400BadRequest,
                    "INVALID_COMMAND_JSON", remoteIp, stage: "GATEWAY_PARSE");
                return Results.BadRequest(new { error = "INVALID_COMMAND_JSON" });
            }

            if (command is null || !command.IsValid())
            {
                RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status400BadRequest,
                    "INVALID_COMMAND_CONTRACT", remoteIp, stage: "GATEWAY_CONTRACT");
                return Results.BadRequest(BuildRejectedAck(command, nowUtc, CommandAckStatusV1.RejectedInvalidContract, "INVALID_COMMAND_CONTRACT", "GATEWAY_CONTRACT"));
            }

            // 4. Role RBAC check (403 — Observer is ALWAYS denied on command endpoints; Operator denied on ClearEmergencyStop)
            var requiredRole = OperatorRolePolicy.GetMinimumRoleForCommand(command.Kind);
            if (callerRole < requiredRole)
            {
                string reason = $"INSUFFICIENT_ROLE:{callerRole}<{requiredRole}";
                RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status403Forbidden,
                    reason, remoteIp, stage: "GATEWAY_RBAC");
                return Results.Json(
                    BuildRejectedAck(command, nowUtc, CommandAckStatusV1.RejectedUnauthorized, reason, "GATEWAY_RBAC"),
                    ContractJson,
                    statusCode: StatusCodes.Status403Forbidden);
            }

            // 5. Command expiration check (400)
            var evalNow = new DateTimeOffset(nowUtc, TimeSpan.Zero);
            if (command.IsExpiredAt(evalNow))
            {
                RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status400BadRequest,
                    "COMMAND_EXPIRED", remoteIp, stage: "GATEWAY_EXPIRY");
                return Results.BadRequest(BuildRejectedAck(command, nowUtc, CommandAckStatusV1.RejectedExpired, "COMMAND_EXPIRED", "GATEWAY_EXPIRY"));
            }

            // 6. Rate limiting (P07-08: EmergencyStop ALWAYS bypasses rate limiter and queue!)
            string operatorId = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonymous";
            string sessionId = ctx.User.FindFirst(OperatorRolePolicy.TokenIdClaimType)?.Value ?? operatorId;
            var rateLimiter = ctx.RequestServices.GetService<IGatewayCommandRateLimiter>();
            if (rateLimiter is not null)
            {
                var rl = rateLimiter.CheckAndConsume(remoteIp, operatorId, command.VehicleId, command.Kind, nowUtc);
                if (!rl.Allowed)
                {
                    if (rl.RetryAfterSeconds.HasValue)
                        ctx.Response.Headers["Retry-After"] = rl.RetryAfterSeconds.Value.ToString();
                    RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status429TooManyRequests,
                        rl.ReasonCode, remoteIp, stage: "GATEWAY_RATE_LIMIT");
                    return Results.Json(
                        BuildRejectedAck(command, nowUtc, CommandAckStatusV1.Rejected, rl.ReasonCode, "GATEWAY_RATE_LIMIT"),
                        ContractJson,
                        statusCode: StatusCodes.Status429TooManyRequests);
                }
            }

            // 7. Anti-replay deduplication by CommandId (409 — explicit Duplicate status)
            if (!seenCommandIds.TryAdd(command.CommandId, evalNow))
            {
                RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status409Conflict,
                    "DUPLICATE_COMMAND_ID", remoteIp, stage: "GATEWAY_DEDUP");
                return Results.Conflict(BuildRejectedAck(command, nowUtc, CommandAckStatusV1.Duplicate, "DUPLICATE_COMMAND_ID", "GATEWAY_DEDUP"));
            }

            // 8. Per-vehicle manual-control operator lease enforcement (P07-08)
            var leaseManager = ctx.RequestServices.GetService<IVehicleOperatorLeaseManager>();
            if (leaseManager is not null)
            {
                var leaseOutcome = leaseManager.EvaluateCommandAuthority(command, operatorId, sessionId, nowUtc);
                if (!leaseOutcome.Allowed)
                {
                    RecordAudit(auditLog, nowUtc, ctx, command, "DENIED", StatusCodes.Status409Conflict,
                        leaseOutcome.ReasonCode, remoteIp, stage: "GATEWAY_LEASE");
                    return Results.Conflict(BuildRejectedAck(command, nowUtc, CommandAckStatusV1.RejectedUnauthorized, leaseOutcome.ReasonCode, "GATEWAY_LEASE"));
                }
            }

            // 9. P07-01 FAIL-CLOSED DELIVERY: Forward via real IRuntimeCommandBridge.
            // NEVER return Accepted=true when no Runtime bridge is registered or reachable!
            var runtimeBridge = ctx.RequestServices.GetService<IRuntimeCommandBridge>();
            if (runtimeBridge is null)
            {
                var noBridgeAck = BuildRejectedAck(
                    command,
                    nowUtc,
                    CommandAckStatusV1.RuntimeUnavailable,
                    "RUNTIME_BRIDGE_UNAVAILABLE",
                    "GATEWAY_NO_RUNTIME_BRIDGE",
                    detail: "No Runtime command bridge is registered in Gateway; command was NOT delivered and zero actuation authority was granted.");

                RecordAudit(
                    auditLog,
                    nowUtc,
                    ctx,
                    command,
                    "RUNTIME_UNAVAILABLE",
                    StatusCodes.Status503ServiceUnavailable,
                    noBridgeAck.ReasonCode,
                    remoteIp,
                    runtimeId: null,
                    runtimeAckStatus: noBridgeAck.Status.ToString(),
                    stage: noBridgeAck.TransactionStage);

                return Results.Json(noBridgeAck, ContractJson, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var rtAck = (await runtimeBridge.ForwardCommandAsync(command, evalNow, ctx.RequestAborted)) with
            {
                ActuationAuthorityGranted = false
            };

            int httpStatus = MapAckToHttpStatus(rtAck);
            string auditDecision = rtAck.Accepted
                ? "FORWARDED_ACCEPTED"
                : (rtAck.Status == CommandAckStatusV1.RuntimeUnavailable ? "RUNTIME_UNAVAILABLE" : "FORWARDED_REJECTED");

            RecordAudit(
                auditLog,
                nowUtc,
                ctx,
                command,
                auditDecision,
                httpStatus,
                rtAck.ReasonCode,
                remoteIp,
                runtimeId: rtAck.RuntimeId,
                runtimeAckStatus: rtAck.Status.ToString(),
                stage: rtAck.TransactionStage ?? (rtAck.Accepted ? "RUNTIME_ACKNOWLEDGED" : "RUNTIME_REJECTED"));

            return Results.Json(rtAck, ContractJson, statusCode: httpStatus);
        });

        endpoints.MapGet(AuditPath, (
            HttpContext ctx,
            IOptionsMonitor<GatewayAuthOptions> authOptions,
            IAuditLogService auditLog,
            ISystemClock clock,
            int? maxCount) =>
        {
            var opts = authOptions.CurrentValue;
            var nowUtc = clock.UtcNow;
            var remoteIp = ResolveClientIpString(ctx, opts);

            if (ctx.User?.Identity?.IsAuthenticated != true ||
                !OperatorRolePolicy.TryGetPrincipalRole(ctx.User, out var callerRole))
            {
                var failureReason = ctx.Items.TryGetValue(TokenAuthenticationHandler.AuthFailureReasonItemKey, out var r) && r is string s
                    ? s
                    : "AUTHENTICATION_REQUIRED";

                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status401Unauthorized, failureReason, remoteIp, stage: "GATEWAY_AUTH");
                return Results.Json(new { error = failureReason }, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (callerRole < GatewayOperatorRole.SafetyOfficer)
            {
                string reason = $"INSUFFICIENT_ROLE:{callerRole}<{GatewayOperatorRole.SafetyOfficer}";
                RecordAudit(auditLog, nowUtc, ctx, null, "DENIED", StatusCodes.Status403Forbidden, reason, remoteIp, stage: "GATEWAY_RBAC");
                return Results.Json(new { error = reason }, statusCode: StatusCodes.Status403Forbidden);
            }

            return Results.Ok(auditLog.GetRecent(maxCount ?? 200));
        });

        // P07-08: Per-vehicle manual-control lease inspection, acquisition/renewal, and release
        endpoints.MapGet(LeasesPath, (
            HttpContext ctx,
            IVehicleOperatorLeaseManager leaseManager,
            ISystemClock clock) =>
        {
            if (ctx.User?.Identity?.IsAuthenticated != true ||
                !OperatorRolePolicy.TryGetPrincipalRole(ctx.User, out _))
            {
                return Results.Json(new { error = "AUTHENTICATION_REQUIRED" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            return Results.Ok(leaseManager.GetAllActiveLeases(clock.UtcNow));
        });

        endpoints.MapPost(LeasesPath + "/{vehicleId}/acquire", (
            string vehicleId,
            HttpContext ctx,
            IVehicleOperatorLeaseManager leaseManager,
            IAuditLogService auditLog,
            IOptionsMonitor<GatewayAuthOptions> authOptions,
            ISystemClock clock) =>
        {
            var opts = authOptions.CurrentValue;
            var nowUtc = clock.UtcNow;
            var remoteIp = ResolveClientIpString(ctx, opts);

            if (ctx.User?.Identity?.IsAuthenticated != true ||
                !OperatorRolePolicy.TryGetPrincipalRole(ctx.User, out var role))
            {
                return Results.Json(new { error = "AUTHENTICATION_REQUIRED" }, statusCode: StatusCodes.Status401Unauthorized);
            }
            if (role < GatewayOperatorRole.Operator)
            {
                return Results.Json(new { error = $"INSUFFICIENT_ROLE:{role}<{GatewayOperatorRole.Operator}" }, statusCode: StatusCodes.Status403Forbidden);
            }

            string opId = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "unknown";
            string sessId = ctx.User.FindFirst(OperatorRolePolicy.TokenIdClaimType)?.Value ?? opId;
            var res = leaseManager.AcquireOrRenew(vehicleId, opId, sessId, nowUtc);
            int code = res.Allowed ? StatusCodes.Status200OK : StatusCodes.Status409Conflict;
            RecordAudit(auditLog, nowUtc, ctx, null, res.Allowed ? "LEASE_GRANTED" : "LEASE_DENIED",
                code, res.ReasonCode, remoteIp, stage: "GATEWAY_LEASE");
            return Results.Json(res, statusCode: code);
        });

        endpoints.MapPost(LeasesPath + "/{vehicleId}/release", (
            string vehicleId,
            HttpContext ctx,
            IVehicleOperatorLeaseManager leaseManager,
            IAuditLogService auditLog,
            IOptionsMonitor<GatewayAuthOptions> authOptions,
            ISystemClock clock) =>
        {
            var opts = authOptions.CurrentValue;
            var nowUtc = clock.UtcNow;
            var remoteIp = ResolveClientIpString(ctx, opts);

            if (ctx.User?.Identity?.IsAuthenticated != true ||
                !OperatorRolePolicy.TryGetPrincipalRole(ctx.User, out var role))
            {
                return Results.Json(new { error = "AUTHENTICATION_REQUIRED" }, statusCode: StatusCodes.Status401Unauthorized);
            }
            if (role < GatewayOperatorRole.Operator)
            {
                return Results.Json(new { error = $"INSUFFICIENT_ROLE:{role}<{GatewayOperatorRole.Operator}" }, statusCode: StatusCodes.Status403Forbidden);
            }

            string opId = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "unknown";
            bool forceOverride = role >= GatewayOperatorRole.SafetyOfficer;
            var res = leaseManager.Release(vehicleId, opId, forceSafetyOverride: forceOverride);
            int code = res.Allowed ? StatusCodes.Status200OK : StatusCodes.Status403Forbidden;
            RecordAudit(auditLog, nowUtc, ctx, null, res.Allowed ? "LEASE_RELEASED" : "LEASE_RELEASE_DENIED",
                code, res.ReasonCode, remoteIp, stage: "GATEWAY_LEASE");
            return Results.Json(res, statusCode: code);
        });

        return endpoints;
    }

    internal static int MapAckToHttpStatus(CommandAckV1 ack) => ack.Status switch
    {
        CommandAckStatusV1.Accepted or
        CommandAckStatusV1.Completed or
        CommandAckStatusV1.GatewayAccepted or
        CommandAckStatusV1.RuntimeReceived or
        CommandAckStatusV1.Queued or
        CommandAckStatusV1.Applied => StatusCodes.Status202Accepted,

        CommandAckStatusV1.RuntimeUnavailable => StatusCodes.Status503ServiceUnavailable,
        CommandAckStatusV1.TimedOut => StatusCodes.Status504GatewayTimeout,
        CommandAckStatusV1.InvalidTarget => StatusCodes.Status404NotFound,
        CommandAckStatusV1.Duplicate => StatusCodes.Status409Conflict,
        CommandAckStatusV1.RejectedUnauthorized => StatusCodes.Status403Forbidden,
        CommandAckStatusV1.RejectedExpired or CommandAckStatusV1.RejectedInvalidContract => StatusCodes.Status400BadRequest,
        CommandAckStatusV1.RejectedSafetyConstraint or CommandAckStatusV1.RejectedRevisionMismatch => StatusCodes.Status422UnprocessableEntity,
        CommandAckStatusV1.Cancelled => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status502BadGateway
    };

    /// <summary>
    /// P07-06: Strict loopback boundary check.
    /// - RemoteIpAddress == null returns FALSE by default (fails closed!). Only returns true when
    ///   options.AllowNullRemoteIpForTestServer == true is explicitly opted in for in-memory TestServer.
    /// - Supports IPv4 (127.0.0.1), IPv6 (::1), IPv4-mapped IPv6 (::ffff:127.0.0.1).
    /// - If direct peer is listed in TrustedProxyAddresses, evaluates the client IP from X-Forwarded-For;
    ///   untrusted X-Forwarded-For headers are ignored to prevent spoofing.
    /// </summary>
    internal static bool IsLoopbackRequest(HttpContext ctx, GatewayAuthOptions? options = null)
    {
        var directIp = ctx.Connection.RemoteIpAddress;
        if (directIp is null)
            return options?.AllowNullRemoteIpForTestServer == true;

        var effectiveIp = ResolveEffectiveClientIp(ctx, directIp, options);
        return IsLoopbackAddress(effectiveIp);
    }

    internal static string ResolveClientIpString(HttpContext ctx, GatewayAuthOptions? options = null)
    {
        var directIp = ctx.Connection.RemoteIpAddress;
        if (directIp is null)
            return "unknown";
        return ResolveEffectiveClientIp(ctx, directIp, options).ToString();
    }

    private static IPAddress ResolveEffectiveClientIp(HttpContext ctx, IPAddress directIp, GatewayAuthOptions? options)
    {
        if (options?.TrustedProxyAddresses is { Length: > 0 } trusted &&
            IsTrustedProxy(directIp, trusted) &&
            ctx.Request.Headers.TryGetValue("X-Forwarded-For", out var xffValues))
        {
            string? first = xffValues.ToString().Split(',').FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(first) && IPAddress.TryParse(first, out var forwardedIp))
                return forwardedIp;
        }

        return directIp;
    }

    private static bool IsTrustedProxy(IPAddress directIp, string[] trustedAddresses)
    {
        var normalizedDirect = directIp.IsIPv4MappedToIPv6 ? directIp.MapToIPv4() : directIp;
        foreach (var raw in trustedAddresses)
        {
            if (IPAddress.TryParse(raw?.Trim(), out var trustedIp))
            {
                var normalizedTrusted = trustedIp.IsIPv4MappedToIPv6 ? trustedIp.MapToIPv4() : trustedIp;
                if (normalizedDirect.Equals(normalizedTrusted))
                    return true;
            }
        }
        return false;
    }

    private static bool IsLoopbackAddress(IPAddress ip)
    {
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
        string remoteIp,
        string? runtimeId = null,
        string? runtimeAckStatus = null,
        string? stage = null)
    {
        string subjectId = ctx.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonymous";
        string role = ctx.User?.FindFirst(OperatorRolePolicy.RoleClaimType)?.Value ?? "None";
        bool vetoApplies = command is not null && OperatorRolePolicy.IsSubjectToLocalAutonomyVeto(command.Kind);

        auditLog.Record(new AuditLogEntry(
            AuditId: Guid.NewGuid().ToString("N"),
            TimestampUtc: nowUtc,
            OperatorId: subjectId,
            Role: role,
            Endpoint: ctx.Request.Path.Value ?? string.Empty,
            HttpMethod: ctx.Request.Method,
            CommandId: command?.CommandId,
            CorrelationId: command?.CorrelationId,
            CommandKind: command?.Kind.ToString(),
            VehicleId: command?.VehicleId,
            Decision: decision,
            HttpStatusCode: statusCode,
            ReasonCode: reasonCode,
            RemoteIp: remoteIp,
            LocalAutonomyVetoStillApplies: vetoApplies,
            RuntimeId: runtimeId,
            RuntimeAckStatus: runtimeAckStatus,
            TransactionStage: stage));
    }

    private static CommandAckV1 BuildRejectedAck(
        OperatorCommandV1? command,
        DateTime nowUtc,
        CommandAckStatusV1 status,
        string reasonCode,
        string stage,
        string? detail = null)
    {
        var evalNow = new DateTimeOffset(nowUtc, TimeSpan.Zero);
        var clockDomain = command?.ClockDomain ?? ClockDomainV1.RealUtc;
        return new CommandAckV1
        {
            SchemaVersion = CommandAckV1.Version,
            SchemaId = CommandAckV1.SchemaIdValue,
            AckId = $"ack-{Guid.NewGuid():N}",
            CommandId = command?.CommandId ?? "invalid",
            CorrelationId = command?.CorrelationId ?? "invalid",
            VehicleId = command?.VehicleId ?? "unknown",
            Status = status,
            Accepted = false,
            ReasonCode = reasonCode,
            Detail = detail ?? "Command rejected by Gateway security or bridge authority.",
            ClockDomain = clockDomain,
            EvaluatedUtc = evalNow,
            RealWallClockUtc = clockDomain == ClockDomainV1.RealUtc ? evalNow : null,
            ActuationAuthorityGranted = false,
            TransactionStage = stage
        };
    }
}

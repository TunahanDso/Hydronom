using System;
using System.Collections.Generic;
using HydronomOps.Gateway.Infrastructure.CommandBridge;
using HydronomOps.Gateway.Security;

namespace HydronomOps.Gateway.Configuration;

public sealed record GatewayConfigValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

/// <summary>
/// P07-05 / P07-06 / P07-10: Centralized Gateway startup configuration validator.
/// Detects port collisions (telemetry 5055 vs legacy command 5060 vs signed bridge 5061 vs HTTP 5186),
/// duplicate VehicleIds, non-loopback plaintext bindings, invalid CORS origins, and unsafe development
/// flags active in Production.
/// </summary>
public static class GatewayStartupConfigValidator
{
    public static GatewayConfigValidationResult Validate(
        RuntimeTcpOptions runtimeTcp,
        GatewayCommandBridgeOptions commandBridge,
        GatewayAuthOptions authOptions,
        bool isProduction,
        int? gatewayHttpPort = null)
    {
        ArgumentNullException.ThrowIfNull(runtimeTcp);
        ArgumentNullException.ThrowIfNull(commandBridge);
        ArgumentNullException.ThrowIfNull(authOptions);

        var errors = new List<string>();
        var warnings = new List<string>();

        // 1. Validate RuntimeTcp telemetry options & multi-endpoint topology
        try
        {
            runtimeTcp.ValidateTransportSecurity();
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }

        if (runtimeTcp.MaxFrameBytes < 1024 || runtimeTcp.MaxFrameBytes > 16 * 1024 * 1024)
            errors.Add($"INVALID_MAX_FRAME_BYTES: RuntimeTcp:MaxFrameBytes={runtimeTcp.MaxFrameBytes} must be in [1024, 16777216].");

        if (runtimeTcp.MaxTelemetryAgeMs < 100 || runtimeTcp.MaxTelemetryAgeMs > 300_000)
            errors.Add($"INVALID_MAX_TELEMETRY_AGE: RuntimeTcp:MaxTelemetryAgeMs={runtimeTcp.MaxTelemetryAgeMs} must be in [100, 300000].");

        // Warn/fail if telemetry port accidentally points at legacy command port 5060 when multi-endpoint not used
        if (runtimeTcp.Endpoints.Count == 0 && runtimeTcp.Port == RuntimeTcpOptions.DefaultLegacyCommandPort)
        {
            errors.Add(
                $"PORT_ROLE_MISMATCH: RuntimeTcp:Port is configured as {RuntimeTcpOptions.DefaultLegacyCommandPort} (legacy command port) instead of telemetry port {RuntimeTcpOptions.DefaultTelemetryPort}.");
        }

        var telemetryEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var telemetryVehicles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (runtimeTcp.Endpoints.Count > 0)
        {
            for (int i = 0; i < runtimeTcp.Endpoints.Count; i++)
            {
                var ep = runtimeTcp.Endpoints[i];
                if (string.IsNullOrWhiteSpace(ep.VehicleId))
                    errors.Add($"MISSING_VEHICLE_ID: RuntimeTcp:Endpoints[{i}].VehicleId is required.");
                else if (!telemetryVehicles.Add(ep.VehicleId.Trim()))
                    errors.Add($"DUPLICATE_TELEMETRY_VEHICLE_ID: Duplicate VehicleId '{ep.VehicleId}' in RuntimeTcp:Endpoints.");

                string epKey = $"{ep.Host.Trim()}:{ep.Port}";
                if (!telemetryEndpoints.Add(epKey))
                    errors.Add($"DUPLICATE_TELEMETRY_ENDPOINT: Duplicate telemetry Host:Port '{epKey}' in RuntimeTcp:Endpoints.");
            }
        }
        else
        {
            telemetryEndpoints.Add($"{runtimeTcp.Host.Trim()}:{runtimeTcp.Port}");
        }

        // 2. Validate RuntimeCommandBridge options & port separation from telemetry & HTTP
        var bridgeVehicles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bridgeEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (commandBridge.Enabled || commandBridge.Endpoints.Count > 0)
        {
            if (commandBridge.Endpoints.Count > 0)
            {
                for (int i = 0; i < commandBridge.Endpoints.Count; i++)
                {
                    var ep = commandBridge.Endpoints[i];
                    if (string.IsNullOrWhiteSpace(ep.VehicleId))
                        errors.Add($"MISSING_BRIDGE_VEHICLE_ID: RuntimeCommandBridge:Endpoints[{i}].VehicleId is required.");
                    else if (!bridgeVehicles.Add(ep.VehicleId.Trim()))
                        errors.Add($"DUPLICATE_BRIDGE_VEHICLE_ID: Duplicate VehicleId '{ep.VehicleId}' in RuntimeCommandBridge:Endpoints.");

                    if (ep.Port is < 1 or > 65535)
                        errors.Add($"INVALID_BRIDGE_PORT: RuntimeCommandBridge:Endpoints[{i}].Port '{ep.Port}' out of range.");

                    string epKey = $"{ep.Host.Trim()}:{ep.Port}";
                    if (!bridgeEndpoints.Add(epKey))
                        errors.Add($"DUPLICATE_BRIDGE_ENDPOINT: Duplicate command bridge Host:Port '{epKey}'.");

                    if (telemetryEndpoints.Contains(epKey))
                        errors.Add($"PORT_COLLISION_TELEMETRY_AND_BRIDGE: '{epKey}' is assigned to both telemetry ingress and signed command bridge.");

                    if (ep.RequireTlsOutsideLoopback && !RuntimeTcpOptions.IsLoopbackHost(ep.Host))
                        errors.Add($"BRIDGE_EXTERNAL_PLAINTEXT_FORBIDDEN: RuntimeCommandBridge:Endpoints[{i}] host '{ep.Host}' is non-loopback.");

                    var key = GatewayCommandBridgeOptions.ResolveHmacKeyBytes(
                        ep.HmacKeyOverride ?? commandBridge.HmacKeyOverride,
                        ep.HmacKeyEnvironmentVariable ?? commandBridge.HmacKeyEnvironmentVariable);
                    if (key is null)
                        errors.Add($"BRIDGE_HMAC_KEY_MISSING: No >=16-byte HMAC key configured for RuntimeCommandBridge:Endpoints[{i}] ({ep.VehicleId}).");
                }
            }
            else if (commandBridge.Enabled)
            {
                if (commandBridge.DefaultPort is < 1 or > 65535)
                    errors.Add($"INVALID_BRIDGE_PORT: RuntimeCommandBridge:DefaultPort '{commandBridge.DefaultPort}' out of range.");

                string epKey = $"{commandBridge.DefaultHost.Trim()}:{commandBridge.DefaultPort}";
                if (telemetryEndpoints.Contains(epKey))
                    errors.Add($"PORT_COLLISION_TELEMETRY_AND_BRIDGE: '{epKey}' is assigned to both telemetry ingress and signed command bridge.");

                if (!RuntimeTcpOptions.IsLoopbackHost(commandBridge.DefaultHost))
                    errors.Add($"BRIDGE_EXTERNAL_PLAINTEXT_FORBIDDEN: RuntimeCommandBridge:DefaultHost '{commandBridge.DefaultHost}' is non-loopback.");

                var key = GatewayCommandBridgeOptions.ResolveHmacKeyBytes(
                    commandBridge.HmacKeyOverride,
                    commandBridge.HmacKeyEnvironmentVariable);
                if (key is null)
                    errors.Add("BRIDGE_HMAC_KEY_MISSING: RuntimeCommandBridge is enabled but no >=16-byte HMAC key is configured.");
            }
        }

        if (gatewayHttpPort.HasValue)
        {
            if (gatewayHttpPort.Value is < 1 or > 65535)
                errors.Add($"INVALID_GATEWAY_HTTP_PORT: Gateway HTTP port '{gatewayHttpPort.Value}' out of range.");
            if (telemetryEndpoints.Contains($"127.0.0.1:{gatewayHttpPort.Value}") ||
                telemetryEndpoints.Contains($"localhost:{gatewayHttpPort.Value}"))
                errors.Add($"PORT_COLLISION_HTTP_AND_TELEMETRY: Gateway HTTP port {gatewayHttpPort.Value} collides with RuntimeTcp telemetry port.");
            if (bridgeEndpoints.Contains($"127.0.0.1:{gatewayHttpPort.Value}") ||
                bridgeEndpoints.Contains($"localhost:{gatewayHttpPort.Value}"))
                errors.Add($"PORT_COLLISION_HTTP_AND_BRIDGE: Gateway HTTP port {gatewayHttpPort.Value} collides with RuntimeCommandBridge port.");
        }

        // 3. Validate GatewayAuthOptions & Production vs Development hardening
        try
        {
            _ = authOptions.GetValidatedAllowedOrigins();
        }
        catch (Exception ex)
        {
            errors.Add(ex.Message);
        }

        if (isProduction)
        {
            if (authOptions.ResolveSigningKeyBytes() is null)
                errors.Add($"PROD_SIGNING_KEY_MISSING: Production requires a >=16-byte signing key in '{authOptions.SigningKeyEnvironmentVariable}'.");

            if (authOptions.AllowNullRemoteIpForTestServer)
                errors.Add("PROD_TEST_FLAG_FORBIDDEN: GatewaySecurity:AllowNullRemoteIpForTestServer=true is forbidden in Production.");

            if (!authOptions.RequireTlsOutsideLoopback)
                errors.Add("PROD_TLS_POLICY_WEAKENED: GatewaySecurity:RequireTlsOutsideLoopback=false is forbidden in Production.");

            if (!authOptions.PersistAuditLogToDisk || string.IsNullOrWhiteSpace(authOptions.AuditLogFilePath))
                errors.Add("PROD_AUDIT_PERSISTENCE_REQUIRED: Persistent NDJSON audit logging must be enabled in Production.");

            if (authOptions.AllowAnonymousLoopbackReadOnly)
                warnings.Add("GatewaySecurity:AllowAnonymousLoopbackReadOnly is true; consider disabling in hardened Production deployments.");
        }

        return new GatewayConfigValidationResult(errors.Count == 0, errors, warnings);
    }

    public static void ValidateAndThrow(
        RuntimeTcpOptions runtimeTcp,
        GatewayCommandBridgeOptions commandBridge,
        GatewayAuthOptions authOptions,
        bool isProduction,
        int? gatewayHttpPort = null)
    {
        var result = Validate(runtimeTcp, commandBridge, authOptions, isProduction, gatewayHttpPort);
        if (!result.IsValid)
        {
            throw new InvalidOperationException(
                $"GATEWAY_STARTUP_CONFIG_INVALID: {string.Join(" ; ", result.Errors)}");
        }
    }
}

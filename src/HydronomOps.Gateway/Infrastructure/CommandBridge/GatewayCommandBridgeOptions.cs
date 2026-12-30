using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;
using HydronomOps.Gateway.Configuration;
using Microsoft.Extensions.Options;

namespace HydronomOps.Gateway.Infrastructure.CommandBridge;

/// <summary>
/// Per-vehicle signed command bridge endpoint definition (P07-01 / Blue Horizon multi-Runtime).
/// </summary>
public sealed class RuntimeCommandBridgeEndpointOptions
{
    public string VehicleId { get; set; } = string.Empty;
    public string RuntimeId { get; set; } = string.Empty;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = RuntimeTcpOptions.DefaultSignedCommandBridgePort;
    public string SessionId { get; set; } = "gw-rt-session-v1";
    public string KeyId { get; set; } = "k1";
    public string HmacKeyEnvironmentVariable { get; set; } = GatewayCommandBridgeOptions.DefaultHmacKeyEnvVar;
    public string? HmacKeyOverride { get; set; }
    public int CommandLeaseSeconds { get; set; } = 15;
    public int TimeoutMs { get; set; } = 3000;
    public bool RequireTlsOutsideLoopback { get; set; } = true;
}

/// <summary>
/// Gateway configuration section ("RuntimeCommandBridge") for signed Gateway -> Runtime command delivery.
/// Supports both single-Runtime default routing and multi-Runtime per-VehicleId endpoint routing.
/// </summary>
public sealed class GatewayCommandBridgeOptions
{
    public const string SectionName = "RuntimeCommandBridge";
    public const string DefaultHmacKeyEnvVar = "HYDRONOM_COMMAND_BRIDGE_HMAC_KEY";

    public bool Enabled { get; set; } = false;
    public string DefaultHost { get; set; } = "127.0.0.1";
    public int DefaultPort { get; set; } = RuntimeTcpOptions.DefaultSignedCommandBridgePort;
    public string DefaultRuntimeId { get; set; } = "hydronom_runtime";
    public string SessionId { get; set; } = "gw-rt-session-v1";
    public string KeyId { get; set; } = "k1";
    public string HmacKeyEnvironmentVariable { get; set; } = DefaultHmacKeyEnvVar;
    public string? HmacKeyOverride { get; set; }
    public int CommandLeaseSeconds { get; set; } = 15;
    public int TimeoutMs { get; set; } = 3000;
    public bool StrictVehicleRouting { get; set; } = false;
    public List<RuntimeCommandBridgeEndpointOptions> Endpoints { get; set; } = new();

    public static byte[]? ResolveHmacKeyBytes(string? overrideKey, string? envVar)
    {
        string? raw = !string.IsNullOrWhiteSpace(overrideKey)
            ? overrideKey
            : (!string.IsNullOrWhiteSpace(envVar) ? Environment.GetEnvironmentVariable(envVar) : null);

        if (string.IsNullOrWhiteSpace(raw) || raw.Trim().Length < 16)
            return null;

        return Encoding.UTF8.GetBytes(raw.Trim());
    }
}

/// <summary>
/// P07-01: Production multi-vehicle signed Runtime command bridge.
/// Routes OperatorCommandV1 strictly to the target VehicleId's SignedCommandBridgeServer over TCP,
/// enforces HMAC-SHA256 signing and bounded timeouts, returns explicit machine-readable ACK lifecycle
/// states (RuntimeUnavailable, TimedOut, InvalidTarget, Rejected*, RuntimeReceived, Accepted, Applied),
/// and guarantees ActuationAuthorityGranted is ALWAYS false at Gateway.
/// </summary>
public sealed class MultiVehicleRuntimeCommandBridge : IRuntimeCommandBridge
{
    private readonly IOptionsMonitor<GatewayCommandBridgeOptions> _options;

    public MultiVehicleRuntimeCommandBridge(IOptionsMonitor<GatewayCommandBridgeOptions> options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<CommandAckV1> ForwardCommandAsync(
        OperatorCommandV1 command,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var cfg = _options.CurrentValue;

        if (!cfg.Enabled && (cfg.Endpoints is null || cfg.Endpoints.Count == 0))
        {
            return BuildFailureAck(
                command,
                nowUtc,
                CommandAckStatusV1.RuntimeUnavailable,
                "RUNTIME_BRIDGE_NOT_ENABLED",
                "Runtime command bridge is not enabled in Gateway configuration; zero actuation granted.",
                runtimeId: null,
                stage: "GATEWAY_BRIDGE_DISABLED");
        }

        var route = ResolveRoute(cfg, command.VehicleId);
        if (route is null)
        {
            return BuildFailureAck(
                command,
                nowUtc,
                CommandAckStatusV1.InvalidTarget,
                "INVALID_TARGET_VEHICLE",
                $"No Runtime command bridge endpoint is registered for VehicleId '{command.VehicleId}'.",
                runtimeId: null,
                stage: "GATEWAY_ROUTE_REJECTED");
        }

        if (route.RequireTlsOutsideLoopback && !RuntimeTcpOptions.IsLoopbackHost(route.Host))
        {
            return BuildFailureAck(
                command,
                nowUtc,
                CommandAckStatusV1.RejectedUnauthorized,
                "RUNTIME_BRIDGE_NON_LOOPBACK_PLAINTEXT_FORBIDDEN",
                $"Signed command bridge endpoint '{route.Host}:{route.Port}' is non-loopback without TLS.",
                runtimeId: route.RuntimeId,
                stage: "GATEWAY_TRANSPORT_REJECTED");
        }

        byte[]? hmacKey = GatewayCommandBridgeOptions.ResolveHmacKeyBytes(
            route.HmacKeyOverride ?? cfg.HmacKeyOverride,
            route.HmacKeyEnvironmentVariable ?? cfg.HmacKeyEnvironmentVariable);

        if (hmacKey is null)
        {
            return BuildFailureAck(
                command,
                nowUtc,
                CommandAckStatusV1.RuntimeUnavailable,
                "RUNTIME_BRIDGE_HMAC_KEY_UNCONFIGURED",
                "Signed Runtime command bridge HMAC key is not configured; failing closed.",
                runtimeId: route.RuntimeId,
                stage: "GATEWAY_KEY_UNCONFIGURED");
        }

        var leaseDuration = TimeSpan.FromSeconds(Math.Max(1, route.CommandLeaseSeconds));
        var envelope = SignedRuntimeCommandSigner.Sign(
            command,
            route.SessionId,
            route.KeyId,
            nowUtc.Add(leaseDuration),
            hmacKey);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(100, route.TimeoutMs));

        try
        {
            using var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(route.Host, route.Port, timeoutCts.Token).ConfigureAwait(false);
            using var stream = client.GetStream();
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);

            string wireLine = JsonSerializer.Serialize(envelope, HydronomContractJson.DefaultOptions);
            await writer.WriteLineAsync(wireLine.AsMemory(), timeoutCts.Token).ConfigureAwait(false);

            string? reply = await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(reply))
            {
                return BuildFailureAck(
                    command,
                    nowUtc,
                    CommandAckStatusV1.RuntimeUnavailable,
                    "RUNTIME_BRIDGE_EOF",
                    "Runtime command bridge closed connection before sending CommandAckV1.",
                    runtimeId: route.RuntimeId,
                    stage: "RUNTIME_BRIDGE_EOF");
            }

            var ack = JsonSerializer.Deserialize<CommandAckV1>(reply, HydronomContractJson.DefaultOptions);
            if (ack is null || !ack.IsValid())
            {
                return BuildFailureAck(
                    command,
                    nowUtc,
                    CommandAckStatusV1.RejectedInvalidContract,
                    "RUNTIME_BRIDGE_INVALID_ACK",
                    "Runtime returned malformed or invalid CommandAckV1 payload.",
                    runtimeId: route.RuntimeId,
                    stage: "RUNTIME_ACK_INVALID");
            }

            return ack with
            {
                ActuationAuthorityGranted = false,
                RuntimeId = string.IsNullOrWhiteSpace(ack.RuntimeId) ? route.RuntimeId : ack.RuntimeId,
                TransactionStage = string.IsNullOrWhiteSpace(ack.TransactionStage)
                    ? (ack.Accepted ? "RUNTIME_ACKNOWLEDGED" : "RUNTIME_REJECTED")
                    : ack.TransactionStage
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return BuildFailureAck(
                command,
                nowUtc,
                CommandAckStatusV1.TimedOut,
                "RUNTIME_BRIDGE_TIMEOUT",
                $"Runtime command bridge at {route.Host}:{route.Port} did not respond within {route.TimeoutMs} ms.",
                runtimeId: route.RuntimeId,
                stage: "RUNTIME_BRIDGE_TIMEOUT");
        }
        catch (OperationCanceledException)
        {
            return BuildFailureAck(
                command,
                nowUtc,
                CommandAckStatusV1.Cancelled,
                "COMMAND_CANCELLED",
                "Command delivery was cancelled by caller.",
                runtimeId: route.RuntimeId,
                stage: "GATEWAY_CANCELLED");
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            return BuildFailureAck(
                command,
                nowUtc,
                CommandAckStatusV1.RuntimeUnavailable,
                $"RUNTIME_BRIDGE_UNAVAILABLE:{ex.GetType().Name}",
                $"Could not deliver command to Runtime at {route.Host}:{route.Port}: {ex.Message}",
                runtimeId: route.RuntimeId,
                stage: "RUNTIME_UNREACHABLE");
        }
    }

    private static RuntimeCommandBridgeEndpointOptions? ResolveRoute(
        GatewayCommandBridgeOptions cfg,
        string vehicleId)
    {
        if (cfg.Endpoints is { Count: > 0 })
        {
            foreach (var ep in cfg.Endpoints)
            {
                if (string.Equals(ep.VehicleId?.Trim(), vehicleId.Trim(), StringComparison.OrdinalIgnoreCase))
                    return ep;
            }

            if (cfg.StrictVehicleRouting)
                return null;
        }

        if (!cfg.Enabled)
            return null;

        return new RuntimeCommandBridgeEndpointOptions
        {
            VehicleId = vehicleId,
            RuntimeId = cfg.DefaultRuntimeId,
            Host = cfg.DefaultHost,
            Port = cfg.DefaultPort,
            SessionId = cfg.SessionId,
            KeyId = cfg.KeyId,
            HmacKeyEnvironmentVariable = cfg.HmacKeyEnvironmentVariable,
            HmacKeyOverride = cfg.HmacKeyOverride,
            CommandLeaseSeconds = cfg.CommandLeaseSeconds,
            TimeoutMs = cfg.TimeoutMs,
            RequireTlsOutsideLoopback = true
        };
    }

    private static CommandAckV1 BuildFailureAck(
        OperatorCommandV1 command,
        DateTimeOffset nowUtc,
        CommandAckStatusV1 status,
        string reasonCode,
        string detail,
        string? runtimeId,
        string stage) => new()
    {
        SchemaVersion = CommandAckV1.Version,
        SchemaId = CommandAckV1.SchemaIdValue,
        AckId = $"gw-err-{Guid.NewGuid():N}",
        CommandId = command.CommandId,
        CorrelationId = command.CorrelationId,
        VehicleId = command.VehicleId,
        Status = status,
        Accepted = false,
        ReasonCode = reasonCode,
        Detail = detail,
        ClockDomain = command.ClockDomain,
        EvaluatedUtc = nowUtc,
        RealWallClockUtc = command.ClockDomain == ClockDomainV1.RealUtc ? nowUtc : null,
        ActuationAuthorityGranted = false,
        RuntimeId = runtimeId,
        TransactionStage = stage
    };
}

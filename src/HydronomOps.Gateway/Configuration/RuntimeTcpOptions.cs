using System;
using System.Collections.Generic;
using System.Net;

namespace HydronomOps.Gateway.Configuration;

/// <summary>
/// Per-vehicle Runtime TCP telemetry endpoint definition for multi-Runtime fleet operations (P07-03 / P07-05).
/// Enables Claude's Operation Blue Horizon (e.g. 3 simultaneous independent Runtimes) without assuming port 5055.
/// </summary>
public sealed class RuntimeTcpEndpointOptions
{
    public string VehicleId { get; set; } = string.Empty;
    public string RuntimeId { get; set; } = string.Empty;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5055;
    public bool UseTls { get; set; } = false;
    public string? TlsTargetHost { get; set; }
    public bool RequireTlsOutsideLoopback { get; set; } = true;
    public int MaxTelemetryAgeMs { get; set; } = 5000;
    public int MaxFrameBytes { get; set; } = 1024 * 1024;
    public bool RequireVehicleIdMatch { get; set; } = true;
    public bool RequireRuntimeIdMatch { get; set; } = false;
    public string? HmacKeyEnvironmentVariable { get; set; }
    public string? HmacKeyOverride { get; set; }
}

/// <summary>
/// Runtime TCP telemetry ingress configuration (P07-03 / P07-05).
/// Default Port is 5055 (Runtime telemetry broadcast port), NOT 5060 (legacy command port).
/// </summary>
public sealed class RuntimeTcpOptions
{
    public const string SectionName = "RuntimeTcp";
    public const int DefaultTelemetryPort = 5055;
    public const int DefaultLegacyCommandPort = 5060;
    public const int DefaultSignedCommandBridgePort = 5061;
    public const int DefaultGatewayHttpPort = 5186;
    public const int DefaultWebOpsDevPort = 5173;

    /// <summary>
    /// Runtime TCP telemetry host/IP (loopback by default).
    /// </summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>
    /// Runtime TCP telemetry port (default 5055 — matches SensorSource:TcpJson:Port and appsettings.json).
    /// </summary>
    public int Port { get; set; } = DefaultTelemetryPort;

    /// <summary>
    /// Optional expected VehicleId bound to the primary single-Runtime TCP telemetry connection.
    /// </summary>
    public string? ExpectedVehicleId { get; set; }

    /// <summary>
    /// Optional expected RuntimeId bound to the primary single-Runtime TCP telemetry connection.
    /// </summary>
    public string? ExpectedRuntimeId { get; set; }

    /// <summary>
    /// Multi-Runtime telemetry endpoints (one independent TCP ingress per Runtime/VehicleId).
    /// When populated, Gateway ingests each vehicle independently with strict cross-vehicle state isolation.
    /// </summary>
    public List<RuntimeTcpEndpointOptions> Endpoints { get; set; } = new();

    /// <summary>
    /// Auto-connect on Gateway startup.
    /// </summary>
    public bool AutoConnect { get; set; } = true;

    /// <summary>
    /// Delay between reconnect attempts (ms).
    /// </summary>
    public int ReconnectDelayMs { get; set; } = 3000;

    /// <summary>
    /// Socket connect timeout (ms).
    /// </summary>
    public int ConnectTimeoutMs { get; set; } = 5000;

    /// <summary>
    /// Socket read timeout (ms).
    /// </summary>
    public int ReadTimeoutMs { get; set; } = 1000;

    /// <summary>
    /// Socket write timeout (ms).
    /// </summary>
    public int WriteTimeoutMs { get; set; } = 1000;

    /// <summary>
    /// NDJSON read buffer size (bytes).
    /// </summary>
    public int BufferSize { get; set; } = 8192;

    /// <summary>
    /// Maximum single NDJSON frame size in bytes (bounded memory protection).
    /// </summary>
    public int MaxFrameBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Maximum accepted telemetry sample age in milliseconds before stale rejection (P07-03).
    /// </summary>
    public int MaxTelemetryAgeMs { get; set; } = 10_000;

    /// <summary>
    /// Rejects non-monotonic or out-of-order telemetry timestamps/sequences per vehicle.
    /// </summary>
    public bool EnforceMonotonicSequenceAndTimestamp { get; set; } = true;

    /// <summary>
    /// Backward-compatible alias for BufferSize.
    /// </summary>
    public int ReceiveBufferSize => BufferSize;

    /// <summary>
    /// Enables TLS (SslStream) over the Runtime TCP telemetry link.
    /// </summary>
    public bool UseTls { get; set; } = false;

    /// <summary>
    /// Target server name used for TLS certificate validation when UseTls=true.
    /// </summary>
    public string? TlsTargetHost { get; set; }

    /// <summary>
    /// Rejects plaintext TCP connections when targeting non-loopback hosts.
    /// </summary>
    public bool RequireTlsOutsideLoopback { get; set; } = true;

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;
        string trimmed = host.Trim();
        if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        return IPAddress.TryParse(trimmed, out var ip) && IPAddress.IsLoopback(ip);
    }

    public void ValidateTransportSecurity()
    {
        ValidateEndpointSecurity(Host, Port, UseTls, RequireTlsOutsideLoopback, "RuntimeTcp");

        if (Endpoints is not null)
        {
            for (int i = 0; i < Endpoints.Count; i++)
            {
                var ep = Endpoints[i];
                ValidateEndpointSecurity(
                    ep.Host,
                    ep.Port,
                    ep.UseTls,
                    ep.RequireTlsOutsideLoopback,
                    $"RuntimeTcp:Endpoints[{i}]({ep.VehicleId})");
            }
        }
    }

    private static void ValidateEndpointSecurity(
        string host,
        int port,
        bool useTls,
        bool requireTlsOutsideLoopback,
        string label)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new InvalidOperationException($"INVALID_TCP_HOST: {label} Host cannot be empty.");
        if (port is < 1 or > 65535)
            throw new InvalidOperationException($"INVALID_TCP_PORT: {label} Port '{port}' must be in [1, 65535].");

        if (requireTlsOutsideLoopback && !IsLoopbackHost(host) && !useTls)
        {
            throw new InvalidOperationException(
                $"TLS_REQUIRED_OUTSIDE_LOOPBACK: {label} host '{host}' requires UseTls=true when RequireTlsOutsideLoopback is enabled.");
        }
    }
}

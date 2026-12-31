using System;
using System.Collections.Generic;
using System.Text;

namespace HydronomOps.Gateway.Security;

/// <summary>
/// Configuration for HydronomOps.Gateway authentication, RBAC, transport boundary, CORS,
/// rate limiting, operator lease, key rotation, and persistent audit logging (P07-06/07/08/10).
///
/// SECURITY INVARIANT:
/// Signing keys must NEVER be hardcoded in source or committed configuration files.
/// Keys are resolved exclusively from environment variables or external secret providers
/// (or explicit in-memory programmatic injection in automated tests).
/// </summary>
public sealed class GatewayAuthOptions
{
    public const string SectionName = "GatewaySecurity";
    public const string DefaultSigningKeyEnvVar = "HYDRONOM_GATEWAY_SIGNING_KEY";
    public const string DefaultSecondarySigningKeyEnvVar = "HYDRONOM_GATEWAY_SIGNING_KEY_PREVIOUS";
    public const string DefaultAuditLogRelativePath = "logs/gateway-audit.ndjson";

    /// <summary>
    /// Explicit local-development opt-in: permits anonymous read-only access to status/telemetry
    /// endpoints ONLY from verified loopback addresses (127.0.0.1 / ::1).
    /// Command/mutation endpoints and non-loopback traffic ALWAYS require authentication regardless of this flag.
    /// </summary>
    public bool AllowAnonymousLoopbackReadOnly { get; set; } = true;

    /// <summary>
    /// Enforces TLS (HTTPS) for every request arriving from a non-loopback address.
    /// </summary>
    public bool RequireTlsOutsideLoopback { get; set; } = true;

    /// <summary>
    /// P07-06: Null RemoteIpAddress is NEVER treated as loopback by default.
    /// Set to true ONLY in isolated in-memory TestServer unit tests where Kestrel is not bound.
    /// </summary>
    public bool AllowNullRemoteIpForTestServer { get; set; } = false;

    /// <summary>
    /// P07-06: Explicit list of trusted reverse proxy IP addresses allowed to supply X-Forwarded-For.
    /// Empty by default (X-Forwarded-For is ignored unless direct peer is listed here).
    /// </summary>
    public string[] TrustedProxyAddresses { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Environment variable name holding the active HMAC-SHA256 signing key (>= 32 bytes recommended).
    /// </summary>
    public string SigningKeyEnvironmentVariable { get; set; } = DefaultSigningKeyEnvVar;

    /// <summary>
    /// Optional environment variable holding the previous signing key during zero-downtime key rotation.
    /// </summary>
    public string? SecondarySigningKeyEnvironmentVariable { get; set; } = DefaultSecondarySigningKeyEnvVar;

    /// <summary>
    /// Optional in-memory override for programmatic secret injection (e.g., OS keychain or test host).
    /// Never populate this from committed appsettings.json.
    /// </summary>
    public string? SigningKeyOverride { get; set; }

    /// <summary>
    /// Optional in-memory override for previous signing key during key rotation tests.
    /// </summary>
    public string? SecondarySigningKeyOverride { get; set; }

    /// <summary>
    /// Allowed browser CORS origins (explicit list; wildcard '*' is rejected).
    /// </summary>
    public string[] AllowedOrigins { get; set; } =
    {
        "http://localhost:5173",
        "http://127.0.0.1:5173"
    };

    /// <summary>
    /// P07-07: Persistent NDJSON audit logging is enabled by default in operational mode.
    /// </summary>
    public bool PersistAuditLogToDisk { get; set; } = true;

    /// <summary>
    /// P07-07: File path for persistent append-only NDJSON audit log records (default: logs/gateway-audit.ndjson).
    /// </summary>
    public string? AuditLogFilePath { get; set; } = DefaultAuditLogRelativePath;

    /// <summary>
    /// P07-07: Maximum bytes per active audit log file before rotating to a timestamped archive file.
    /// </summary>
    public long MaxAuditFileBytes { get; set; } = 5 * 1024 * 1024; // 5 MB

    /// <summary>
    /// P07-07: Maximum rotated audit files retained alongside the active audit file.
    /// </summary>
    public int MaxRetainedAuditFiles { get; set; } = 5;

    /// <summary>
    /// P07-07: Hard total disk cap across active + rotated audit log files.
    /// </summary>
    public long MaxTotalAuditBytes { get; set; } = 25 * 1024 * 1024; // 25 MB

    /// <summary>
    /// P07-07: When true, audit disk write failure throws instead of only recording visible error diagnostics.
    /// </summary>
    public bool FailOnAuditWriteError { get; set; } = false;

    /// <summary>
    /// P07-08: Sliding window duration (seconds) for command rate limiting.
    /// EmergencyStop is ALWAYS exempt from rate limiting.
    /// </summary>
    public int RateLimitWindowSeconds { get; set; } = 10;

    /// <summary>
    /// P07-08: Maximum non-emergency commands per remote client IP per sliding window.
    /// </summary>
    public int MaxCommandsPerClientPerWindow { get; set; } = 30;

    /// <summary>
    /// P07-08: Maximum non-emergency commands per operator identity per sliding window.
    /// </summary>
    public int MaxCommandsPerOperatorPerWindow { get; set; } = 30;

    /// <summary>
    /// P07-08: Maximum non-emergency commands per target vehicle per sliding window.
    /// </summary>
    public int MaxCommandsPerVehiclePerWindow { get; set; } = 60;

    /// <summary>
    /// P07-08: Enforce single active manual-control operator lease per vehicle.
    /// </summary>
    public bool EnforceManualControlLease { get; set; } = true;

    /// <summary>
    /// P07-08: Default manual-control operator lease lifetime in seconds.
    /// </summary>
    public int ManualControlLeaseSeconds { get; set; } = 15;

    /// <summary>
    /// Allowed clock skew in seconds for token iat/exp checks.
    /// </summary>
    public int ClockSkewSeconds { get; set; } = 5;

    /// <summary>
    /// Expected token issuer claim.
    /// </summary>
    public string ExpectedIssuer { get; set; } = "hydronom";

    /// <summary>
    /// Explicit list of revoked token IDs (jti).
    /// </summary>
    public HashSet<string> RevokedTokenIds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Explicit list of revoked operator subject IDs (P07-08).
    /// </summary>
    public HashSet<string> RevokedOperatorIds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Resolves the active HMAC signing key bytes from programmatic override or environment variable.
    /// Returns null if no key is configured (causing authentication to fail closed).
    /// </summary>
    public byte[]? ResolveSigningKeyBytes() =>
        ResolveKeyBytes(SigningKeyOverride, SigningKeyEnvironmentVariable);

    /// <summary>
    /// Resolves the optional previous HMAC signing key bytes for key rotation verification.
    /// </summary>
    public byte[]? ResolveSecondarySigningKeyBytes() =>
        ResolveKeyBytes(SecondarySigningKeyOverride, SecondarySigningKeyEnvironmentVariable);

    private static byte[]? ResolveKeyBytes(string? overrideVal, string? envVar)
    {
        var raw = !string.IsNullOrWhiteSpace(overrideVal)
            ? overrideVal
            : (!string.IsNullOrWhiteSpace(envVar)
                ? Environment.GetEnvironmentVariable(envVar)
                : null);

        if (string.IsNullOrWhiteSpace(raw) || raw.Trim().Length < 16)
            return null;

        return Encoding.UTF8.GetBytes(raw.Trim());
    }

    public string[] GetValidatedAllowedOrigins()
    {
        if (AllowedOrigins is null || AllowedOrigins.Length == 0)
            return Array.Empty<string>();

        var valid = new List<string>(AllowedOrigins.Length);
        foreach (var origin in AllowedOrigins)
        {
            if (string.IsNullOrWhiteSpace(origin))
                continue;
            var trimmed = origin.Trim();
            if (trimmed == "*")
                throw new InvalidOperationException("Wildcard '*' CORS origin is forbidden in HydronomOps.Gateway security policy.");
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException($"Invalid CORS origin '{trimmed}'.");
            valid.Add(trimmed);
        }

        return valid.ToArray();
    }
}

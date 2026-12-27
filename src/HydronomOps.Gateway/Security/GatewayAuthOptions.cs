using System;
using System.Collections.Generic;
using System.Text;

namespace HydronomOps.Gateway.Security;

/// <summary>
/// Configuration for HydronomOps.Gateway authentication, RBAC, transport boundary, CORS, and audit logging.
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

    /// <summary>
    /// Explicit local-development opt-in: permits anonymous read-only access to status/telemetry
    /// endpoints ONLY from loopback addresses (127.0.0.1 / ::1).
    /// Command/mutation endpoints and non-loopback traffic ALWAYS require authentication regardless of this flag.
    /// </summary>
    public bool AllowAnonymousLoopbackReadOnly { get; set; } = true;

    /// <summary>
    /// Enforces TLS (HTTPS) for every request arriving from a non-loopback address.
    /// </summary>
    public bool RequireTlsOutsideLoopback { get; set; } = true;

    /// <summary>
    /// Environment variable name holding the HMAC-SHA256 signing key (>= 32 bytes recommended).
    /// </summary>
    public string SigningKeyEnvironmentVariable { get; set; } = DefaultSigningKeyEnvVar;

    /// <summary>
    /// Optional in-memory override for programmatic secret injection (e.g., OS keychain or test host).
    /// Never populate this from committed appsettings.json.
    /// </summary>
    public string? SigningKeyOverride { get; set; }

    /// <summary>
    /// Allowed browser CORS origins (explicit list; wildcard '*' is rejected).
    /// </summary>
    public string[] AllowedOrigins { get; set; } =
    {
        "http://localhost:5173",
        "http://127.0.0.1:5173"
    };

    /// <summary>
    /// Optional file path for persistent append-only NDJSON audit log records.
    /// </summary>
    public string? AuditLogFilePath { get; set; }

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
    /// Resolves the active HMAC signing key bytes from programmatic override or environment variable.
    /// Returns null if no key is configured (causing authentication to fail closed).
    /// </summary>
    public byte[]? ResolveSigningKeyBytes()
    {
        var raw = !string.IsNullOrWhiteSpace(SigningKeyOverride)
            ? SigningKeyOverride
            : (!string.IsNullOrWhiteSpace(SigningKeyEnvironmentVariable)
                ? Environment.GetEnvironmentVariable(SigningKeyEnvironmentVariable)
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

using System;
using System.Collections.Generic;
using Hydronom.Core.Communication.Security;
using Hydronom.Core.Communication.Telemetry;

namespace Hydronom.Core.Communication.Pipeline;

/// <summary>
/// Communication pipeline configuration (P07-10 hardened).
///
/// SECURITY INVARIANT:
/// Operational presets (<see cref="Race"/>, <see cref="LowBandwidth"/>, and default instances with
/// <see cref="EnableSecurity"/> = true) NEVER embed hardcoded HMAC keys in source code.
/// Keys MUST be supplied via environment variable (<see cref="HmacSecretKeyEnvironmentVariable"/>)
/// or explicit runtime/keychain secret injection (<see cref="HmacSecretKey"/>).
/// </summary>
public sealed record HydronomCommunicationPipelineOptions
{
    public const string DefaultHmacKeyEnvironmentVariable = "HYDRONOM_COMM_HMAC_KEY";
    public const int MinimumHmacKeyLength = 16;

    private static readonly HashSet<string> ForbiddenPlaceholderKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "hydronom-development-secret-key",
        "hydronom-race-secret-key-please-change",
        "hydronom-low-bandwidth-secret-key",
        "changeme",
        "change-me",
        "default-secret",
        "secret",
        "password",
        "test-secret-key"
    };

    public string SourceId { get; init; } = "hydronom-runtime";

    public string TargetId { get; init; } = "hydronom-ground";

    public string SessionId { get; init; } = "";

    /// <summary>
    /// Active key identifier for key rotation auditing (never contains secret material).
    /// </summary>
    public string KeyId { get; init; } = "k1";

    /// <summary>
    /// Programmatic secret override (e.g., from OS keychain or isolated test fixture).
    /// Empty by default; never hardcode operational keys in source or committed config.
    /// </summary>
    public string HmacSecretKey { get; init; } = "";

    /// <summary>
    /// Optional previous HMAC key for zero-downtime key rotation verification.
    /// </summary>
    public string? PreviousHmacSecretKey { get; init; }

    /// <summary>
    /// Environment variable name from which the operational HMAC key is resolved when
    /// <see cref="HmacSecretKey"/> is not programmatically supplied.
    /// </summary>
    public string HmacSecretKeyEnvironmentVariable { get; init; } = DefaultHmacKeyEnvironmentVariable;

    public HydronomSecurityProfile SecurityProfile { get; init; } = HydronomSecurityProfile.Race;

    public CompactTelemetryDeltaOptions DeltaOptions { get; init; } =
        CompactTelemetryDeltaOptions.Default;

    public bool EnableDeltaTelemetry { get; init; } = true;

    public bool EnableSecurity { get; init; } = true;

    public bool RequireTelemetryChange { get; init; } = false;

    /// <summary>
    /// Resolves the active HMAC key from explicit <see cref="HmacSecretKey"/> or
    /// <see cref="HmacSecretKeyEnvironmentVariable"/>. Returns empty string if unconfigured.
    /// </summary>
    public string ResolveEffectiveHmacSecretKey()
    {
        if (!string.IsNullOrWhiteSpace(HmacSecretKey))
            return HmacSecretKey.Trim();

        if (!string.IsNullOrWhiteSpace(HmacSecretKeyEnvironmentVariable))
        {
            var envVal = Environment.GetEnvironmentVariable(HmacSecretKeyEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(envVal))
                return envVal.Trim();
        }

        return string.Empty;
    }

    /// <summary>
    /// Fails closed when <see cref="EnableSecurity"/> is true and no strong non-placeholder HMAC key is configured.
    /// </summary>
    public void Validate()
    {
        if (!EnableSecurity)
        {
            if (SecurityProfile != HydronomSecurityProfile.Development)
            {
                throw new InvalidOperationException(
                    $"COMM_SECURITY_MISCONFIGURED: EnableSecurity=false is only permitted with SecurityProfile=Development (got {SecurityProfile}).");
            }
            return;
        }

        string effectiveKey = ResolveEffectiveHmacSecretKey();
        if (string.IsNullOrWhiteSpace(effectiveKey))
        {
            throw new InvalidOperationException(
                $"COMM_HMAC_KEY_MISSING: Communication security is enabled (profile={SecurityProfile}) but no HMAC key was provided via HmacSecretKey or environment variable '{HmacSecretKeyEnvironmentVariable}'.");
        }

        if (effectiveKey.Length < MinimumHmacKeyLength)
        {
            throw new InvalidOperationException(
                $"COMM_HMAC_KEY_WEAK: Communication HMAC key must be at least {MinimumHmacKeyLength} characters.");
        }

        if (ForbiddenPlaceholderKeys.Contains(effectiveKey))
        {
            throw new InvalidOperationException(
                "COMM_HMAC_KEY_FORBIDDEN_PLACEHOLDER: Operational communication HMAC key matches a known hardcoded placeholder and is rejected.");
        }
    }

    /// <summary>
    /// Produces a safe diagnostic summary with secret material redacted.
    /// </summary>
    public string ToRedactedSummary()
    {
        bool hasKey = !string.IsNullOrWhiteSpace(ResolveEffectiveHmacSecretKey());
        return $"Source={SourceId}, Target={TargetId}, Session={SessionId}, Profile={SecurityProfile}, " +
               $"EnableSecurity={EnableSecurity}, KeyId={KeyId}, KeyConfigured={hasKey}, Key=[REDACTED]";
    }

    public static HydronomCommunicationPipelineOptions Development { get; } = new()
    {
        SourceId = "hydronom-runtime-dev",
        TargetId = "hydronom-ground-dev",
        SessionId = "dev-session",
        HmacSecretKey = "",
        SecurityProfile = HydronomSecurityProfile.Development,
        DeltaOptions = CompactTelemetryDeltaOptions.Default,
        EnableDeltaTelemetry = true,
        EnableSecurity = false,
        RequireTelemetryChange = false
    };

    public static HydronomCommunicationPipelineOptions Race { get; } = new()
    {
        SourceId = "hydronom-runtime",
        TargetId = "hydronom-ground",
        SessionId = "race-session",
        HmacSecretKey = "",
        SecurityProfile = HydronomSecurityProfile.Race,
        DeltaOptions = CompactTelemetryDeltaOptions.Default,
        EnableDeltaTelemetry = true,
        EnableSecurity = true,
        RequireTelemetryChange = false
    };

    public static HydronomCommunicationPipelineOptions LowBandwidth { get; } = new()
    {
        SourceId = "hydronom-runtime",
        TargetId = "hydronom-ground",
        SessionId = "low-bandwidth-session",
        HmacSecretKey = "",
        SecurityProfile = HydronomSecurityProfile.Race,
        DeltaOptions = CompactTelemetryDeltaOptions.LowBandwidth,
        EnableDeltaTelemetry = true,
        EnableSecurity = true,
        RequireTelemetryChange = true
    };
}

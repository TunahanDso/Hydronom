using System;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using HydronomOps.Gateway.Infrastructure.Time;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HydronomOps.Gateway.Security;

public sealed record GatewayTokenPayload(
    [property: JsonPropertyName("jti")] string TokenId,
    [property: JsonPropertyName("sub")] string SubjectId,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("iss")] string Issuer,
    [property: JsonPropertyName("iat")] long IssuedAtUnixSeconds,
    [property: JsonPropertyName("exp")] long ExpiresAtUnixSeconds);

public sealed record TokenValidationOutcome(
    bool Valid,
    string ReasonCode,
    GatewayTokenPayload? Payload = null,
    GatewayOperatorRole? ParsedRole = null);

/// <summary>
/// Compact, zero-dependency, constant-time HMAC-SHA256 bearer token codec:
///   hyd1.&lt;base64url(payloadJson)&gt;.&lt;base64url(hmacSha256)&gt;
/// </summary>
public static class GatewayTokenCodec
{
    public const string TokenPrefix = "hyd1";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string IssueToken(
        string subjectId,
        GatewayOperatorRole role,
        DateTime issuedUtc,
        DateTime expiresUtc,
        byte[] signingKey,
        string? tokenId = null,
        string issuer = "hydronom")
    {
        if (string.IsNullOrWhiteSpace(subjectId))
            throw new ArgumentException("SubjectId is required.", nameof(subjectId));
        if (signingKey is null || signingKey.Length < 16)
            throw new ArgumentException("Signing key must be at least 16 bytes.", nameof(signingKey));
        if (issuedUtc.Kind != DateTimeKind.Utc || expiresUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("Token timestamps must be UTC.");
        if (expiresUtc <= issuedUtc)
            throw new ArgumentException("ExpiresUtc must be after IssuedUtc.");

        var payload = new GatewayTokenPayload(
            TokenId: string.IsNullOrWhiteSpace(tokenId) ? Guid.NewGuid().ToString("N") : tokenId.Trim(),
            SubjectId: subjectId.Trim(),
            Role: role.ToString(),
            Issuer: string.IsNullOrWhiteSpace(issuer) ? "hydronom" : issuer.Trim(),
            IssuedAtUnixSeconds: new DateTimeOffset(issuedUtc).ToUnixTimeSeconds(),
            ExpiresAtUnixSeconds: new DateTimeOffset(expiresUtc).ToUnixTimeSeconds());

        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        string payloadPart = Base64UrlEncode(payloadBytes);
        string signingInput = $"{TokenPrefix}.{payloadPart}";

        byte[] sigBytes = HMACSHA256.HashData(signingKey, Encoding.ASCII.GetBytes(signingInput));
        string sigPart = Base64UrlEncode(sigBytes);

        return $"{signingInput}.{sigPart}";
    }

    public static TokenValidationOutcome ValidateToken(
        string token,
        GatewayAuthOptions options,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(token))
            return new TokenValidationOutcome(false, "TOKEN_MISSING");

        byte[]? signingKey = options.ResolveSigningKeyBytes();
        if (signingKey is null)
            return new TokenValidationOutcome(false, "SIGNING_KEY_UNCONFIGURED");

        string[] parts = token.Trim().Split('.');
        if (parts.Length != 3 || !string.Equals(parts[0], TokenPrefix, StringComparison.Ordinal))
            return new TokenValidationOutcome(false, "TOKEN_FORMAT_INVALID");

        byte[] providedSig;
        byte[] payloadBytes;
        try
        {
            payloadBytes = Base64UrlDecode(parts[1]);
            providedSig = Base64UrlDecode(parts[2]);
        }
        catch (FormatException)
        {
            return new TokenValidationOutcome(false, "TOKEN_ENCODING_INVALID");
        }

        string signingInput = $"{parts[0]}.{parts[1]}";
        byte[] expectedPrimary = HMACSHA256.HashData(signingKey, Encoding.ASCII.GetBytes(signingInput));
        bool sigOk = providedSig.Length == expectedPrimary.Length &&
                     CryptographicOperations.FixedTimeEquals(providedSig, expectedPrimary);

        if (!sigOk)
        {
            byte[]? secondaryKey = options.ResolveSecondarySigningKeyBytes();
            if (secondaryKey is not null)
            {
                byte[] expectedSecondary = HMACSHA256.HashData(secondaryKey, Encoding.ASCII.GetBytes(signingInput));
                sigOk = providedSig.Length == expectedSecondary.Length &&
                        CryptographicOperations.FixedTimeEquals(providedSig, expectedSecondary);
            }
        }

        if (!sigOk)
        {
            return new TokenValidationOutcome(false, "TOKEN_SIGNATURE_INVALID");
        }

        GatewayTokenPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<GatewayTokenPayload>(payloadBytes, JsonOptions);
        }
        catch (JsonException)
        {
            return new TokenValidationOutcome(false, "TOKEN_PAYLOAD_INVALID");
        }

        if (payload is null ||
            string.IsNullOrWhiteSpace(payload.TokenId) ||
            string.IsNullOrWhiteSpace(payload.SubjectId) ||
            string.IsNullOrWhiteSpace(payload.Issuer))
        {
            return new TokenValidationOutcome(false, "TOKEN_CLAIMS_INCOMPLETE");
        }

        if (!string.Equals(payload.Issuer, options.ExpectedIssuer, StringComparison.Ordinal))
            return new TokenValidationOutcome(false, "TOKEN_ISSUER_MISMATCH");

        if (!OperatorRolePolicy.TryParseRole(payload.Role, out var parsedRole))
            return new TokenValidationOutcome(false, "TOKEN_ROLE_INVALID");

        if (options.RevokedTokenIds.Contains(payload.TokenId))
            return new TokenValidationOutcome(false, "TOKEN_REVOKED", payload, parsedRole);

        if (options.RevokedOperatorIds.Contains(payload.SubjectId))
            return new TokenValidationOutcome(false, "OPERATOR_REVOKED", payload, parsedRole);

        long nowUnix = new DateTimeOffset(utcNow).ToUnixTimeSeconds();
        long skew = Math.Max(0, options.ClockSkewSeconds);

        if (payload.ExpiresAtUnixSeconds <= nowUnix - skew)
            return new TokenValidationOutcome(false, "TOKEN_EXPIRED", payload, parsedRole);

        if (payload.IssuedAtUnixSeconds > nowUnix + skew)
            return new TokenValidationOutcome(false, "TOKEN_NOT_YET_VALID", payload, parsedRole);

        return new TokenValidationOutcome(true, "TOKEN_VALID", payload, parsedRole);
    }

    private static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string input)
    {
        string padded = input.Replace('-', '+').Replace('_', '/');
        int mod = padded.Length % 4;
        if (mod == 2) padded += "==";
        else if (mod == 3) padded += "=";
        else if (mod != 0) throw new FormatException("Invalid base64url length.");
        return Convert.FromBase64String(padded);
    }
}

/// <summary>
/// ASP.NET Core authentication handler validating Hydronom HMAC-SHA256 bearer tokens.
/// Stores exact failure reason on HttpContext.Items for audit logging.
/// </summary>
public sealed class TokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string AuthFailureReasonItemKey = "Hydronom.AuthFailureReason";

    private readonly IOptionsMonitor<GatewayAuthOptions> _authOptions;
    private readonly HydronomOps.Gateway.Infrastructure.Time.ISystemClock _clock;

    public TokenAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IOptionsMonitor<GatewayAuthOptions> authOptions,
        HydronomOps.Gateway.Infrastructure.Time.ISystemClock clock)
        : base(options, logger, encoder)
    {
        _authOptions = authOptions;
        _clock = clock;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Authorization", out var headerValues))
        {
            Context.Items[AuthFailureReasonItemKey] = "AUTHORIZATION_HEADER_MISSING";
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        string rawHeader = headerValues.ToString().Trim();
        const string bearerPrefix = "Bearer ";
        if (!rawHeader.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            Context.Items[AuthFailureReasonItemKey] = "AUTHORIZATION_SCHEME_INVALID";
            return Task.FromResult(AuthenticateResult.Fail("AUTHORIZATION_SCHEME_INVALID"));
        }

        string token = rawHeader[bearerPrefix.Length..].Trim();
        var outcome = GatewayTokenCodec.ValidateToken(token, _authOptions.CurrentValue, _clock.UtcNow);
        if (!outcome.Valid || outcome.Payload is null || !outcome.ParsedRole.HasValue)
        {
            Context.Items[AuthFailureReasonItemKey] = outcome.ReasonCode;
            return Task.FromResult(AuthenticateResult.Fail(outcome.ReasonCode));
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, outcome.Payload.SubjectId),
            new Claim(ClaimTypes.Name, outcome.Payload.SubjectId),
            new Claim(ClaimTypes.Role, outcome.ParsedRole.Value.ToString()),
            new Claim(OperatorRolePolicy.RoleClaimType, outcome.ParsedRole.Value.ToString()),
            new Claim(OperatorRolePolicy.TokenIdClaimType, outcome.Payload.TokenId)
        };

        var identity = new ClaimsIdentity(claims, OperatorRolePolicy.SchemeName);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, OperatorRolePolicy.SchemeName);

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

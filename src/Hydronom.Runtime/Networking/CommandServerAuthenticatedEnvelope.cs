using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// Builds authenticated CommandServer envelopes for SIL harnesses and process tests.
/// Production Runtime continues to fail closed when authentication is required.
/// </summary>
public static class CommandServerAuthenticatedEnvelope
{
    public const string DefaultOperatorId = "sil-harness";
    public const string DefaultRole = "Operator";
    public const string DefaultSessionId = "sil-harness-session";

    public static string CreateEphemeralTestKey()
    {
        Span<byte> bytes = stackalloc byte[24];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes);
    }

    public static byte[] ResolveKeyBytes(string? keyMaterial)
    {
        if (string.IsNullOrWhiteSpace(keyMaterial) || keyMaterial.Trim().Length < 16)
            throw new InvalidOperationException("CommandServer HMAC key material must be at least 16 characters.");
        return Encoding.UTF8.GetBytes(keyMaterial.Trim());
    }

    public static byte[] ResolveKeyFromEnvironment(string envVar = CommandServerOptions.DefaultHmacKeyEnvVar)
    {
        return ResolveKeyBytes(Environment.GetEnvironmentVariable(envVar));
    }

    public static string SignJson(
        string jsonLine,
        string vehicleId,
        ReadOnlySpan<byte> hmacKey,
        string operatorId = DefaultOperatorId,
        string role = DefaultRole,
        string sessionId = DefaultSessionId,
        string? commandId = null,
        DateTimeOffset? issuedUtc = null,
        TimeSpan? lifetime = null)
    {
        if (string.IsNullOrWhiteSpace(jsonLine))
            throw new ArgumentException("Command JSON is required.", nameof(jsonLine));
        if (string.IsNullOrWhiteSpace(vehicleId))
            throw new ArgumentException("VehicleId is required.", nameof(vehicleId));

        JsonNode node = JsonNode.Parse(jsonLine) ?? throw new JsonException("Command JSON parsed to null.");
        if (node is not JsonObject obj)
            throw new JsonException("Command JSON must be an object.");

        string? type = obj["type"]?.GetValue<string>() ?? obj["Type"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(type))
            throw new JsonException("Command JSON requires a type field.");

        DateTimeOffset issued = issuedUtc ?? DateTimeOffset.UtcNow;
        DateTimeOffset expires = issued.Add(lifetime ?? TimeSpan.FromSeconds(20));
        string id = string.IsNullOrWhiteSpace(commandId) ? $"cmd-{Guid.NewGuid():N}" : commandId.Trim();
        string signature = CommandServerAuthSigner.ComputeSignatureHex(
            type.Trim(),
            vehicleId.Trim(),
            operatorId,
            role,
            sessionId,
            id,
            issued,
            expires,
            hmacKey);

        obj["auth"] = new JsonObject
        {
            ["operatorId"] = operatorId,
            ["role"] = role,
            ["sessionId"] = sessionId,
            ["commandId"] = id,
            ["vehicleId"] = vehicleId.Trim(),
            ["issuedUtc"] = issued,
            ["expiresUtc"] = expires,
            ["signatureHex"] = signature
        };

        return obj.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }
}

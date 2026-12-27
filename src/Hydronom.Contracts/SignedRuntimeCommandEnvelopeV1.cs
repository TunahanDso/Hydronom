using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Hydronom.Contracts;

/// <summary>
/// HYD-F07-03: Signed, versioned Gateway -> Runtime command envelope.
/// Carries an <see cref="OperatorCommandV1"/> plus session, lease deadline, and HMAC-SHA256 signature.
/// Admission at Gateway or transport verification at Runtime NEVER equates to physical motion proof.
/// </summary>
public sealed record SignedRuntimeCommandEnvelopeV1
{
    public const int Version = 1;
    public const string SchemaIdValue = "hydronom.signed_runtime_command.v1";

    public required int SchemaVersion { get; init; }
    public required string SchemaId { get; init; }
    public required string SessionId { get; init; }
    public required string KeyId { get; init; }
    public required DateTimeOffset LeaseExpiresAtUtc { get; init; }
    public required OperatorCommandV1 Command { get; init; }
    public required string SignatureHex { get; init; }

    public bool HasValidStructure() =>
        SchemaVersion == Version &&
        string.Equals(SchemaId, SchemaIdValue, StringComparison.Ordinal) &&
        ContractValidation.IsNonEmptyId(SessionId) &&
        ContractValidation.IsNonEmptyId(KeyId) &&
        LeaseExpiresAtUtc != default &&
        Command is not null &&
        Command.IsValid() &&
        !string.IsNullOrWhiteSpace(SignatureHex) &&
        SignatureHex.Length == 64;
}

public static class SignedRuntimeCommandSigner
{
    private const string DomainPrefix = "HYDRONOM-GW-RT-CMD-V1\0";

    public static SignedRuntimeCommandEnvelopeV1 Sign(
        OperatorCommandV1 command,
        string sessionId,
        string keyId,
        DateTimeOffset leaseExpiresAtUtc,
        ReadOnlySpan<byte> hmacKey)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (hmacKey.Length < 16)
            throw new ArgumentException("HMAC signing key must be at least 16 bytes.", nameof(hmacKey));

        string canonical = BuildCanonicalPayload(
            SignedRuntimeCommandEnvelopeV1.Version,
            SignedRuntimeCommandEnvelopeV1.SchemaIdValue,
            sessionId,
            keyId,
            leaseExpiresAtUtc,
            command);

        using var hmac = new HMACSHA256(hmacKey.ToArray());
        byte[] mac = hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical));

        return new SignedRuntimeCommandEnvelopeV1
        {
            SchemaVersion = SignedRuntimeCommandEnvelopeV1.Version,
            SchemaId = SignedRuntimeCommandEnvelopeV1.SchemaIdValue,
            SessionId = sessionId,
            KeyId = keyId,
            LeaseExpiresAtUtc = leaseExpiresAtUtc,
            Command = command,
            SignatureHex = Convert.ToHexString(mac).ToLowerInvariant()
        };
    }

    public static bool Verify(SignedRuntimeCommandEnvelopeV1 envelope, ReadOnlySpan<byte> hmacKey)
    {
        if (envelope is null || !envelope.HasValidStructure() || hmacKey.Length < 16)
            return false;

        byte[] provided;
        try
        {
            provided = Convert.FromHexString(envelope.SignatureHex);
        }
        catch (FormatException)
        {
            return false;
        }

        if (provided.Length != 32)
            return false;

        string canonical = BuildCanonicalPayload(
            envelope.SchemaVersion,
            envelope.SchemaId,
            envelope.SessionId,
            envelope.KeyId,
            envelope.LeaseExpiresAtUtc,
            envelope.Command);

        using var hmac = new HMACSHA256(hmacKey.ToArray());
        byte[] expected = hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical));
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    private static string BuildCanonicalPayload(
        int schemaVersion,
        string schemaId,
        string sessionId,
        string keyId,
        DateTimeOffset leaseExpiresAtUtc,
        OperatorCommandV1 cmd)
    {
        string cmdJson = System.Text.Json.JsonSerializer.Serialize(cmd, HydronomContractJson.DefaultOptions);
        return string.Concat(
            DomainPrefix,
            schemaVersion.ToString(CultureInfo.InvariantCulture), "|",
            schemaId, "|",
            sessionId, "|",
            keyId, "|",
            leaseExpiresAtUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), "|",
            cmdJson);
    }
}

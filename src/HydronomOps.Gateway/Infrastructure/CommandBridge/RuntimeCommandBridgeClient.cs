using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;

namespace HydronomOps.Gateway.Infrastructure.CommandBridge;

public interface IRuntimeCommandBridge
{
    Task<CommandAckV1> ForwardCommandAsync(
        OperatorCommandV1 command,
        DateTimeOffset nowUtc,
        CancellationToken ct = default);
}

public sealed record RuntimeCommandBridgeOptions(
    string Host,
    int Port,
    string SessionId,
    string KeyId,
    byte[] HmacKey,
    TimeSpan CommandLeaseDuration);

/// <summary>
/// HYD-F07-03: Gateway-side signed TCP command bridge client.
/// Signs <see cref="OperatorCommandV1"/> into <see cref="SignedRuntimeCommandEnvelopeV1"/>, sends it to
/// Hydronom Runtime, and returns Runtime's <see cref="CommandAckV1"/> with ActuationAuthorityGranted=false.
/// </summary>
public sealed class TcpRuntimeCommandBridgeClient : IRuntimeCommandBridge
{
    private readonly RuntimeCommandBridgeOptions _options;

    public TcpRuntimeCommandBridgeClient(RuntimeCommandBridgeOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public async Task<CommandAckV1> ForwardCommandAsync(
        OperatorCommandV1 command,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        var leaseExpires = nowUtc.Add(_options.CommandLeaseDuration);
        var envelope = SignedRuntimeCommandSigner.Sign(
            command,
            _options.SessionId,
            _options.KeyId,
            leaseExpires,
            _options.HmacKey);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(_options.Host, _options.Port, ct);
            using var stream = client.GetStream();
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);

            string wireLine = JsonSerializer.Serialize(envelope, HydronomContractJson.DefaultOptions);
            await writer.WriteLineAsync(wireLine.AsMemory(), ct);

            string? reply = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(reply))
                return BuildTransportFailureAck(command, nowUtc, "RUNTIME_BRIDGE_EOF");

            var ack = JsonSerializer.Deserialize<CommandAckV1>(reply, HydronomContractJson.DefaultOptions);
            if (ack is null || !ack.IsValid())
                return BuildTransportFailureAck(command, nowUtc, "RUNTIME_BRIDGE_INVALID_ACK");

            // Gateway NEVER upgrades ActuationAuthorityGranted to true!
            return ack with { ActuationAuthorityGranted = false };
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException)
        {
            return BuildTransportFailureAck(command, nowUtc, $"RUNTIME_BRIDGE_UNAVAILABLE:{ex.GetType().Name}");
        }
    }

    private static CommandAckV1 BuildTransportFailureAck(
        OperatorCommandV1 command,
        DateTimeOffset nowUtc,
        string reason) => new()
    {
        SchemaVersion = CommandAckV1.Version,
        SchemaId = CommandAckV1.SchemaIdValue,
        AckId = $"gw-err-{Guid.NewGuid():N}",
        CommandId = command.CommandId,
        CorrelationId = command.CorrelationId,
        VehicleId = command.VehicleId,
        Status = CommandAckStatusV1.Rejected,
        Accepted = false,
        ReasonCode = reason,
        Detail = "Signed Runtime command bridge could not deliver command; zero actuation granted.",
        ClockDomain = command.ClockDomain,
        EvaluatedUtc = nowUtc,
        RealWallClockUtc = command.ClockDomain == ClockDomainV1.RealUtc ? nowUtc : null,
        ActuationAuthorityGranted = false
    };
}

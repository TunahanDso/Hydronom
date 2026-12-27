using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Contracts;

namespace Hydronom.Runtime.Networking;

public sealed record RuntimeCommandDispatchOutcome(
    bool Accepted,
    CommandAckStatusV1 Status,
    string ReasonCode,
    string? Detail = null);

/// <summary>
/// HYD-F07-03: Runtime-side TCP bridge server that authenticates signed Gateway command envelopes
/// (<see cref="SignedRuntimeCommandEnvelopeV1"/>), rejects invalid/forged/expired/replayed requests
/// with zero side effects, enforces lease revocation on disconnect, and emits honest <see cref="CommandAckV1"/>
/// responses (ActuationAuthorityGranted is ALWAYS false — Gateway ACK is never physical motion proof).
/// </summary>
public sealed class SignedCommandBridgeServer : IAsyncDisposable
{
    private readonly string _expectedSessionId;
    private readonly byte[] _hmacKey;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly Func<OperatorCommandV1, RuntimeCommandDispatchOutcome> _commandHandler;
    private readonly Action<string>? _onLeaseRevoked;
    private readonly TcpListener _listener;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenCommandIds = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();

    private Task? _acceptLoop;
    private long _acceptedCount;
    private long _rejectedCount;
    private long _leaseRevocationCount;
    private bool _disposed;

    public int BoundPort { get; }
    public long AcceptedCount => Interlocked.Read(ref _acceptedCount);
    public long RejectedCount => Interlocked.Read(ref _rejectedCount);
    public long LeaseRevocationCount => Interlocked.Read(ref _leaseRevocationCount);

    public SignedCommandBridgeServer(
        IPAddress bindAddress,
        int port,
        string expectedSessionId,
        ReadOnlySpan<byte> hmacKey,
        Func<OperatorCommandV1, RuntimeCommandDispatchOutcome> commandHandler,
        Func<DateTimeOffset>? utcNowProvider = null,
        Action<string>? onLeaseRevoked = null)
    {
        if (string.IsNullOrWhiteSpace(expectedSessionId))
            throw new ArgumentException("SessionId is required.", nameof(expectedSessionId));
        if (hmacKey.Length < 16)
            throw new ArgumentException("HMAC key must be at least 16 bytes.", nameof(hmacKey));

        _expectedSessionId = expectedSessionId;
        _hmacKey = hmacKey.ToArray();
        _commandHandler = commandHandler ?? throw new ArgumentNullException(nameof(commandHandler));
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _onLeaseRevoked = onLeaseRevoked;

        _listener = new TcpListener(bindAddress, port);
        _listener.Start();
        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public void Start()
    {
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public CommandAckV1 ProcessEnvelopeLine(string line)
    {
        var nowUtc = _utcNowProvider();
        SignedRuntimeCommandEnvelopeV1? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<SignedRuntimeCommandEnvelopeV1>(line, HydronomContractJson.DefaultOptions);
        }
        catch (JsonException)
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(null, nowUtc, CommandAckStatusV1.RejectedInvalidContract, "MALFORMED_ENVELOPE_JSON");
        }

        if (envelope is null || !envelope.HasValidStructure())
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(envelope?.Command, nowUtc, CommandAckStatusV1.RejectedInvalidContract, "INVALID_ENVELOPE_SCHEMA");
        }

        if (!string.Equals(envelope.SessionId, _expectedSessionId, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(envelope.Command, nowUtc, CommandAckStatusV1.RejectedUnauthorized, "SESSION_MISMATCH");
        }

        if (!SignedRuntimeCommandSigner.Verify(envelope, _hmacKey))
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(envelope.Command, nowUtc, CommandAckStatusV1.RejectedUnauthorized, "INVALID_SIGNATURE");
        }

        if (nowUtc > envelope.LeaseExpiresAtUtc || envelope.Command.IsExpiredAt(nowUtc))
        {
            Interlocked.Increment(ref _rejectedCount);
            RevokeLease("LEASE_OR_COMMAND_EXPIRED");
            return BuildAck(envelope.Command, nowUtc, CommandAckStatusV1.RejectedExpired, "COMMAND_OR_LEASE_EXPIRED");
        }

        if (!_seenCommandIds.TryAdd(envelope.Command.CommandId, nowUtc))
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(envelope.Command, nowUtc, CommandAckStatusV1.Rejected, "DUPLICATE_COMMAND_REPLAY");
        }

        var outcome = _commandHandler(envelope.Command);
        if (outcome.Accepted)
            Interlocked.Increment(ref _acceptedCount);
        else
            Interlocked.Increment(ref _rejectedCount);

        return BuildAck(envelope.Command, nowUtc, outcome.Status, outcome.ReasonCode, outcome.Detail);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        bool hadActiveSession = false;
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                while (!ct.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(ct);
                    if (line is null)
                        break;

                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    hadActiveSession = true;
                    var ack = ProcessEnvelopeLine(line);
                    string ackJson = JsonSerializer.Serialize(ack, HydronomContractJson.DefaultOptions);
                    await writer.WriteLineAsync(ackJson);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            finally
            {
                if (hadActiveSession)
                    RevokeLease("GATEWAY_BRIDGE_DISCONNECTED");
            }
        }
    }

    private void RevokeLease(string reason)
    {
        Interlocked.Increment(ref _leaseRevocationCount);
        _onLeaseRevoked?.Invoke(reason);
    }

    private static CommandAckV1 BuildAck(
        OperatorCommandV1? command,
        DateTimeOffset nowUtc,
        CommandAckStatusV1 status,
        string reasonCode,
        string? detail = null) => new()
    {
        SchemaVersion = CommandAckV1.Version,
        SchemaId = CommandAckV1.SchemaIdValue,
        AckId = $"rt-ack-{Guid.NewGuid():N}",
        CommandId = command?.CommandId ?? "unknown",
        CorrelationId = command?.CorrelationId ?? "unknown",
        VehicleId = command?.VehicleId ?? "unknown",
        Status = status,
        Accepted = status == CommandAckStatusV1.Accepted,
        ReasonCode = reasonCode,
        Detail = detail ?? "Runtime bridge evaluated command; physical motion requires local safety and executor verification.",
        ClockDomain = command?.ClockDomain ?? ClockDomainV1.RealUtc,
        EvaluatedUtc = nowUtc,
        RealWallClockUtc = (command?.ClockDomain ?? ClockDomainV1.RealUtc) == ClockDomainV1.RealUtc ? nowUtc : null,
        ActuationAuthorityGranted = false
    };

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop; } catch { }
        }
        _cts.Dispose();
    }
}

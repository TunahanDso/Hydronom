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
    string? Detail = null,
    long? AppliedTaskRevision = null,
    long? AppliedWorldRevision = null,
    string? TransactionStage = null);

/// <summary>
/// HYD-F07-03 / P07-01 / P07-11: Runtime-side TCP bridge server that authenticates signed Gateway command
/// envelopes (<see cref="SignedRuntimeCommandEnvelopeV1"/>), validates target VehicleId, rejects invalid/forged/
/// expired/replayed requests with zero side effects, enforces lease revocation on disconnect, bounds frame and
/// dedup memory, records structured error counters, and emits honest <see cref="CommandAckV1"/> responses
/// (ActuationAuthorityGranted is ALWAYS false — Gateway ACK is never physical motion proof).
/// </summary>
public sealed class SignedCommandBridgeServer : IAsyncDisposable
{
    public const int MaxEnvelopeBytes = 64 * 1024;
    private const int MaxSeenCommandIds = 50_000;

    private readonly string _expectedSessionId;
    private readonly string? _expectedVehicleId;
    private readonly string _runtimeId;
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
    private long _transportErrorCount;
    private long _lastErrorLogUtcTicks;
    private bool _disposed;

    public int BoundPort { get; }
    public string RuntimeId => _runtimeId;
    public long AcceptedCount => Interlocked.Read(ref _acceptedCount);
    public long RejectedCount => Interlocked.Read(ref _rejectedCount);
    public long LeaseRevocationCount => Interlocked.Read(ref _leaseRevocationCount);
    public long TransportErrorCount => Interlocked.Read(ref _transportErrorCount);

    public SignedCommandBridgeServer(
        IPAddress bindAddress,
        int port,
        string expectedSessionId,
        ReadOnlySpan<byte> hmacKey,
        Func<OperatorCommandV1, RuntimeCommandDispatchOutcome> commandHandler,
        Func<DateTimeOffset>? utcNowProvider = null,
        Action<string>? onLeaseRevoked = null,
        string? expectedVehicleId = null,
        string? runtimeId = null,
        bool allowExternalBind = false)
    {
        if (!allowExternalBind && !IPAddress.IsLoopback(bindAddress))
            throw new ArgumentException($"SignedCommandBridgeServer bindAddress '{bindAddress}' must be loopback unless allowExternalBind=true.", nameof(bindAddress));
        if (string.IsNullOrWhiteSpace(expectedSessionId))
            throw new ArgumentException("SessionId is required.", nameof(expectedSessionId));
        if (hmacKey.Length < 16)
            throw new ArgumentException("HMAC key must be at least 16 bytes.", nameof(hmacKey));

        _expectedSessionId = expectedSessionId;
        _expectedVehicleId = string.IsNullOrWhiteSpace(expectedVehicleId) ? null : expectedVehicleId.Trim();
        _runtimeId = string.IsNullOrWhiteSpace(runtimeId) ? "hydronom_runtime" : runtimeId.Trim();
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
            return BuildAck(null, nowUtc, CommandAckStatusV1.RejectedInvalidContract, "MALFORMED_ENVELOPE_JSON", stage: "RUNTIME_PARSE");
        }

        if (envelope is null || !envelope.HasValidStructure())
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(envelope?.Command, nowUtc, CommandAckStatusV1.RejectedInvalidContract, "INVALID_ENVELOPE_SCHEMA", stage: "RUNTIME_SCHEMA");
        }

        if (!string.Equals(envelope.SessionId, _expectedSessionId, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(envelope.Command, nowUtc, CommandAckStatusV1.RejectedUnauthorized, "SESSION_MISMATCH", stage: "RUNTIME_AUTH");
        }

        if (!SignedRuntimeCommandSigner.Verify(envelope, _hmacKey))
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(envelope.Command, nowUtc, CommandAckStatusV1.RejectedUnauthorized, "INVALID_SIGNATURE", stage: "RUNTIME_AUTH");
        }

        if (_expectedVehicleId is not null &&
            !string.Equals(envelope.Command.VehicleId.Trim(), _expectedVehicleId, StringComparison.OrdinalIgnoreCase))
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(
                envelope.Command,
                nowUtc,
                CommandAckStatusV1.InvalidTarget,
                "INVALID_TARGET_VEHICLE",
                detail: $"Runtime '{_runtimeId}' serves vehicle '{_expectedVehicleId}', not '{envelope.Command.VehicleId}'.",
                stage: "RUNTIME_TARGET");
        }

        if (nowUtc > envelope.LeaseExpiresAtUtc || envelope.Command.IsExpiredAt(nowUtc))
        {
            Interlocked.Increment(ref _rejectedCount);
            RevokeLease("LEASE_OR_COMMAND_EXPIRED");
            return BuildAck(envelope.Command, nowUtc, CommandAckStatusV1.RejectedExpired, "COMMAND_OR_LEASE_EXPIRED", stage: "RUNTIME_EXPIRY");
        }

        PruneSeenCommandsIfNeeded(nowUtc);
        if (!_seenCommandIds.TryAdd(envelope.Command.CommandId, envelope.Command.ExpiresUtc))
        {
            Interlocked.Increment(ref _rejectedCount);
            return BuildAck(envelope.Command, nowUtc, CommandAckStatusV1.Duplicate, "DUPLICATE_COMMAND_REPLAY", stage: "RUNTIME_DEDUP");
        }

        var outcome = _commandHandler(envelope.Command);
        if (outcome.Accepted)
            Interlocked.Increment(ref _acceptedCount);
        else
            Interlocked.Increment(ref _rejectedCount);

        return BuildAck(
            envelope.Command,
            nowUtc,
            outcome.Status,
            outcome.ReasonCode,
            outcome.Detail,
            outcome.AppliedTaskRevision,
            outcome.AppliedWorldRevision,
            outcome.TransactionStage ?? (outcome.Accepted ? "RUNTIME_APPLIED" : "RUNTIME_REJECTED"));
    }

    private void PruneSeenCommandsIfNeeded(DateTimeOffset nowUtc)
    {
        if (_seenCommandIds.Count < MaxSeenCommandIds)
            return;

        foreach (var kv in _seenCommandIds)
        {
            if (kv.Value <= nowUtc)
                _seenCommandIds.TryRemove(kv.Key, out _);
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    Interlocked.Increment(ref _transportErrorCount);
                    LogRateLimitedError("BRIDGE_ACCEPT_SOCKET", ex.Message);
                }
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
                var reader = new BoundedNdjsonReader(stream, MaxEnvelopeBytes);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                while (!ct.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is null)
                        break;

                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    hadActiveSession = true;
                    var ack = ProcessEnvelopeLine(line);
                    string ackJson = JsonSerializer.Serialize(ack, HydronomContractJson.DefaultOptions);
                    await writer.WriteLineAsync(ackJson).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (InvalidDataException ex)
            {
                Interlocked.Increment(ref _rejectedCount);
                Interlocked.Increment(ref _transportErrorCount);
                LogRateLimitedError("BRIDGE_FRAME_TOO_LARGE", ex.Message);
            }
            catch (IOException ex)
            {
                Interlocked.Increment(ref _transportErrorCount);
                LogRateLimitedError("BRIDGE_CLIENT_IO", ex.Message);
            }
            catch (SocketException ex)
            {
                Interlocked.Increment(ref _transportErrorCount);
                LogRateLimitedError("BRIDGE_CLIENT_SOCKET", ex.Message);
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

    private void LogRateLimitedError(string category, string message)
    {
        long nowTicks = DateTime.UtcNow.Ticks;
        long prevTicks = Interlocked.Read(ref _lastErrorLogUtcTicks);
        if (nowTicks - prevTicks >= TimeSpan.FromSeconds(1).Ticks &&
            Interlocked.CompareExchange(ref _lastErrorLogUtcTicks, nowTicks, prevTicks) == prevTicks)
        {
            Console.Error.WriteLine($"[CMD-BRIDGE-ERR] runtime={_runtimeId} category={category} count={TransportErrorCount} msg={message}");
        }
    }

    private CommandAckV1 BuildAck(
        OperatorCommandV1? command,
        DateTimeOffset nowUtc,
        CommandAckStatusV1 status,
        string reasonCode,
        string? detail = null,
        long? appliedTaskRev = null,
        long? appliedWorldRev = null,
        string? stage = null)
    {
        bool accepted = status is
            CommandAckStatusV1.Accepted or
            CommandAckStatusV1.Completed or
            CommandAckStatusV1.GatewayAccepted or
            CommandAckStatusV1.RuntimeReceived or
            CommandAckStatusV1.Queued or
            CommandAckStatusV1.Applied;

        return new CommandAckV1
        {
            SchemaVersion = CommandAckV1.Version,
            SchemaId = CommandAckV1.SchemaIdValue,
            AckId = $"rt-ack-{Guid.NewGuid():N}",
            CommandId = command?.CommandId ?? "unknown",
            CorrelationId = command?.CorrelationId ?? "unknown",
            VehicleId = command?.VehicleId ?? "unknown",
            Status = status,
            Accepted = accepted,
            ReasonCode = reasonCode,
            Detail = detail ?? "Runtime bridge evaluated command; physical motion requires local safety and executor verification.",
            ClockDomain = command?.ClockDomain ?? ClockDomainV1.RealUtc,
            EvaluatedUtc = nowUtc,
            RealWallClockUtc = (command?.ClockDomain ?? ClockDomainV1.RealUtc) == ClockDomainV1.RealUtc ? nowUtc : null,
            AppliedTaskRevision = appliedTaskRev,
            AppliedWorldRevision = appliedWorldRev,
            ActuationAuthorityGranted = false,
            RuntimeId = _runtimeId,
            TransactionStage = stage
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _listener.Stop(); }
        catch (SocketException ex)
        {
            Interlocked.Increment(ref _transportErrorCount);
            LogRateLimitedError("BRIDGE_STOP_SOCKET", ex.Message);
        }
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _transportErrorCount);
                LogRateLimitedError("BRIDGE_ACCEPT_EXIT", ex.Message);
            }
        }
        _cts.Dispose();
    }
}

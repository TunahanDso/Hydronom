using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.Core.Domain;
using Hydronom.Core.Domain.AI;
using Hydronom.Core.Interfaces;
using Hydronom.Runtime.AI;
using Hydronom.Runtime.Control;
using Hydronom.Runtime.Lifecycle;
using Hydronom.Runtime.Networking;
using Hydronom.Runtime.Scenarios.Runtime;
using Hydronom.Runtime.Tasks;
using Hydronom.Runtime.Tuning;

/// <summary>
/// P07-02 / P07-11 security &amp; resource configuration for <see cref="CommandServer"/>.
/// By default, unauthenticated legacy commands are REJECTED (fail closed).
/// Legacy plaintext protocol is permitted ONLY when <see cref="AllowUnsafeLegacyDevProtocol"/>
/// is explicitly enabled in an isolated SIL development environment.
/// </summary>
public sealed record CommandServerOptions
{
    public const string DefaultHmacKeyEnvVar = "HYDRONOM_COMMAND_SERVER_HMAC_KEY";

    public bool RequireAuthenticatedCommands { get; init; } = true;
    public bool AllowUnsafeLegacyDevProtocol { get; init; } = false;
    public string? ExpectedVehicleId { get; init; }
    public byte[]? SharedHmacKey { get; init; }
    public string SharedHmacKeyEnvironmentVariable { get; init; } = DefaultHmacKeyEnvVar;
    public int MaxFrameBytes { get; init; } = 64 * 1024;
    public int CommandLeaseSeconds { get; init; } = 15;
    public int SessionIdleTimeoutMs { get; init; } = 60_000;
    public int MaxSeenCommandIds { get; init; } = 50_000;
    public int MaxClockSkewSeconds { get; init; } = 5;
    public int MaxConcurrentClients { get; init; } = 16;
    public IReadOnlySet<string>? RevokedOperatorIds { get; init; }

    public byte[]? ResolveHmacKey()
    {
        if (SharedHmacKey is { Length: >= 16 })
            return SharedHmacKey;

        if (!string.IsNullOrWhiteSpace(SharedHmacKeyEnvironmentVariable))
        {
            var raw = Environment.GetEnvironmentVariable(SharedHmacKeyEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(raw) && raw.Trim().Length >= 16)
                return Encoding.UTF8.GetBytes(raw.Trim());
        }

        return null;
    }

    public static CommandServerOptions CreateIsolatedLegacySilDevOptions(string? expectedVehicleId = null) => new()
    {
        RequireAuthenticatedCommands = false,
        AllowUnsafeLegacyDevProtocol = true,
        ExpectedVehicleId = expectedVehicleId
    };
}

/// <summary>
/// P07-02: Canonical HMAC-SHA256 signer/verifier for authenticated CommandServer requests.
/// </summary>
public static class CommandServerAuthSigner
{
    private const string DomainPrefix = "HYDRONOM-CMD-SRV-V1\0";

    public static string ComputeSignatureHex(
        string commandType,
        string vehicleId,
        string operatorId,
        string role,
        string sessionId,
        string commandId,
        DateTimeOffset issuedUtc,
        DateTimeOffset expiresUtc,
        ReadOnlySpan<byte> hmacKey)
    {
        if (hmacKey.Length < 16)
            throw new ArgumentException("HMAC key must be at least 16 bytes.", nameof(hmacKey));

        string canonical = BuildCanonical(commandType, vehicleId, operatorId, role, sessionId, commandId, issuedUtc, expiresUtc);
        byte[] mac = HMACSHA256.HashData(hmacKey, Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static bool Verify(
        string commandType,
        string vehicleId,
        string operatorId,
        string role,
        string sessionId,
        string commandId,
        DateTimeOffset issuedUtc,
        DateTimeOffset expiresUtc,
        string? signatureHex,
        ReadOnlySpan<byte> hmacKey)
    {
        if (hmacKey.Length < 16 || string.IsNullOrWhiteSpace(signatureHex) || signatureHex.Length != 64)
            return false;

        byte[] provided;
        try { provided = Convert.FromHexString(signatureHex); }
        catch (FormatException) { return false; }

        if (provided.Length != 32)
            return false;

        string canonical = BuildCanonical(commandType, vehicleId, operatorId, role, sessionId, commandId, issuedUtc, expiresUtc);
        byte[] expected = HMACSHA256.HashData(hmacKey, Encoding.UTF8.GetBytes(canonical));
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    private static string BuildCanonical(
        string commandType,
        string vehicleId,
        string operatorId,
        string role,
        string sessionId,
        string commandId,
        DateTimeOffset issuedUtc,
        DateTimeOffset expiresUtc) =>
        string.Concat(
            DomainPrefix,
            commandType.Trim().ToUpperInvariant(), "|",
            vehicleId.Trim(), "|",
            operatorId.Trim(), "|",
            role.Trim(), "|",
            sessionId.Trim(), "|",
            commandId.Trim(), "|",
            issuedUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), "|",
            expiresUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
}

public class CommandServer
{
    private readonly IPAddress _listenAddress;
    private readonly int _port;
    private readonly ITaskManager _taskManager;
    private readonly ITuningSink? _tuning;
    private readonly AiGateway? _ai;
    private readonly RuntimeScenarioController? _scenarioController;
    private readonly CommandServerOptions _options;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    private readonly ConcurrentDictionary<int, TcpClient> _clients = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenCommandIds = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _revokedOperators = new(StringComparer.Ordinal);
    private int _clientIdSeq = 0;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        WriteIndented = false
    };

    private readonly object _controlLock = new();
    private long _controlEpoch;
    private long _heartbeatTick;
    private long _manualTick;

    private volatile bool _armed;
    private volatile bool _emergencyStop;
    private volatile bool _manualMode;

    private string? _manualLeaseOwnerOperatorId;
    private string? _manualLeaseSessionId;
    private int? _manualLeaseClientId;
    private DateTimeOffset _manualLeaseExpiresUtc = DateTimeOffset.MinValue;

    private long _lastHeartbeatUtcTicks;
    private long _lastCommandUtcTicks;
    private long _lastManualCommandUtcTicks;

    // P07-11: Explicit diagnostic/error counters (replaces silent catch swallowing)
    private long _transportErrorCount;
    private long _invalidPayloadCount;
    private long _unauthorizedCommandCount;
    private long _replayRejectedCount;
    private long _leaseConflictCount;
    private long _lastErrorLogUtcTicks;

    private ManualDriveState _manualDrive = ManualDriveState.Zero;

    public bool IsArmed => _armed;
    public bool IsEmergencyStop => _emergencyStop;
    public bool IsManualMode => _manualMode;
    public bool RequiresAuthentication => _options.RequireAuthenticatedCommands && !_options.AllowUnsafeLegacyDevProtocol;

    public DateTime LastHeartbeatUtc => TicksToUtc(_lastHeartbeatUtcTicks);
    public DateTime LastCommandUtc => TicksToUtc(_lastCommandUtcTicks);
    public DateTime LastManualCommandUtc => TicksToUtc(_lastManualCommandUtcTicks);

    public long TransportErrorCount => Interlocked.Read(ref _transportErrorCount);
    public long InvalidPayloadCount => Interlocked.Read(ref _invalidPayloadCount);
    public long UnauthorizedCommandCount => Interlocked.Read(ref _unauthorizedCommandCount);
    public long ReplayRejectedCount => Interlocked.Read(ref _replayRejectedCount);
    public long LeaseConflictCount => Interlocked.Read(ref _leaseConflictCount);
    public string? ActiveManualLeaseOwner { get { lock (_controlLock) return _manualLeaseOwnerOperatorId; } }

    public ManualDriveState CurrentManualDrive => GetControlAuthority().ManualDrive;

    public ControlAuthoritySnapshot GetControlAuthority()
    {
        lock (_controlLock) return SnapshotControlAuthority();
    }

    // The final host-model commit and mode/arm changes share one short synchronous lock.
    public T WithControlAuthority<T>(Func<ControlAuthoritySnapshot, T> action)
    {
        lock (_controlLock) return action(SnapshotControlAuthority());
    }

    private ControlAuthoritySnapshot SnapshotControlAuthority() =>
        new(_controlEpoch, _armed, _emergencyStop, _manualMode, _heartbeatTick, _manualTick, _manualDrive);

    private void ChangeControlAuthority(Action change)
    {
        lock (_controlLock)
        {
            _controlEpoch = checked(_controlEpoch + 1);
            change();
        }
    }

    private bool TryMissionCommand(Action change)
    {
        lock (_controlLock)
        {
            if (_emergencyStop) return false;
            _controlEpoch = checked(_controlEpoch + 1);
            _manualMode = false;
            ResetManual();
            change();
            return true;
        }
    }

    /// <summary>HoldMission, ResumeMission or ReturnHome, with the reason when it is refused.</summary>
    public (bool Ok, string Reason) ControlMissionDirect(string command)
    {
        if (_taskManager is not RuntimeTaskAuthority tasks) return (false, "MISSION_CONTROL_UNAVAILABLE");
        (bool Ok, string Reason) result = (false, "EmergencyStop active");
        TryMissionCommand(() =>
        {
            if (command.Equals("HoldMission", StringComparison.OrdinalIgnoreCase))
                result = (tasks.TryHoldMission(out var reason), reason);
            else if (command.Equals("ResumeMission", StringComparison.OrdinalIgnoreCase))
                result = tasks.TryResumeMission() ? (true, "MISSION_RESUMED") : (false, "NO_HELD_MISSION");
            else if (command.Equals("ReturnHome", StringComparison.OrdinalIgnoreCase))
            {
                if (!tasks.CanReturnHome) { result = (false, "HOME_OR_POSITION_UNKNOWN"); return; }
                _scenarioController?.StopScenario("ReturnHome overrides scenario");
                result = tasks.TryReturnHome() ? (true, "RETURNING_HOME") : (false, "HOME_OR_POSITION_UNKNOWN");
            }
            else result = (false, "UNKNOWN_MISSION_COMMAND");
        });
        return result;
    }

    private void ResetManual()
    {
        _manualDrive = ManualDriveState.Zero;
        _manualTick = 0;
        Interlocked.Exchange(ref _lastManualCommandUtcTicks, 0);
    }

    private void ClearManualLease_NoLock()
    {
        _manualLeaseOwnerOperatorId = null;
        _manualLeaseSessionId = null;
        _manualLeaseClientId = null;
        _manualLeaseExpiresUtc = DateTimeOffset.MinValue;
    }

    public void RevokeOperator(string operatorId)
    {
        if (string.IsNullOrWhiteSpace(operatorId))
            return;

        string id = operatorId.Trim();
        _revokedOperators[id] = 1;

        lock (_controlLock)
        {
            if (string.Equals(_manualLeaseOwnerOperatorId, id, StringComparison.Ordinal))
            {
                _controlEpoch = checked(_controlEpoch + 1);
                _manualMode = false;
                ResetManual();
                ClearManualLease_NoLock();
            }
        }
    }

    private bool TryArm()
    {
        lock (_controlLock)
        {
            if (_emergencyStop) return false;
            if (!_armed)
            {
                _armed = true;
                _controlEpoch = checked(_controlEpoch + 1);
                ResetManual();
            }
            return true;
        }
    }

    public bool TryArmDirect() => TryArm();

    public void DisarmDirect() => ChangeControlAuthority(() =>
    {
        _armed = false;
        _manualMode = false;
        ResetManual();
        ClearManualLease_NoLock();
    });

    public void TriggerEmergencyStopDirect() => ChangeControlAuthority(() =>
    {
        _emergencyStop = true;
        _armed = false;
        _manualMode = false;
        ResetManual();
        ClearManualLease_NoLock();
        try { _scenarioController?.StopScenario("Emergency stop (direct)"); }
        finally { _taskManager.ClearTask(); }
    });

    public void ClearEmergencyStopDirect() => ChangeControlAuthority(() =>
    {
        _emergencyStop = false;
        ResetManual();
    });

    public string? TrySetManualModeDirect(bool enabled)
    {
        lock (_controlLock)
        {
            if (_emergencyStop && enabled) return "EmergencyStop active";
            _controlEpoch = checked(_controlEpoch + 1);
            _manualMode = enabled;
            ResetManual();
            if (!enabled) ClearManualLease_NoLock();
            return null;
        }
    }

    public string? TrySetManualDriveDirect(ManualDriveState drive) =>
        TrySetManualDrive(drive, operatorId: null, sessionId: null, clientId: null, nowUtc: _utcNowProvider());

    private string? TrySetManualDrive(
        ManualDriveState drive,
        string? operatorId,
        string? sessionId,
        int? clientId,
        DateTimeOffset nowUtc)
    {
        lock (_controlLock)
        {
            if (_emergencyStop) return "EmergencyStop active";
            if (!_armed) return "System not armed";

            if (!string.IsNullOrWhiteSpace(operatorId))
            {
                if (_manualLeaseOwnerOperatorId is not null &&
                    nowUtc < _manualLeaseExpiresUtc &&
                    !string.Equals(_manualLeaseOwnerOperatorId, operatorId, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _leaseConflictCount);
                    return $"Manual control lease held by operator '{_manualLeaseOwnerOperatorId}'";
                }

                _manualLeaseOwnerOperatorId = operatorId;
                _manualLeaseSessionId = sessionId ?? operatorId;
                _manualLeaseClientId = clientId;
                _manualLeaseExpiresUtc = nowUtc.AddSeconds(Math.Max(1, _options.CommandLeaseSeconds));
            }

            if (!_manualMode)
            {
                _manualMode = true;
                _controlEpoch = checked(_controlEpoch + 1);
            }
            _manualDrive = drive;
            TouchManualCommand();
            return null;
        }
    }

    public CommandServer(
        string host,
        int port,
        ITaskManager taskManager,
        ITuningSink? tuning = null,
        AiGateway? ai = null,
        RuntimeScenarioController? scenarioController = null,
        CommandServerOptions? options = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("Host boş olamaz.", nameof(host));

        if (port <= 0 || port > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "Port 1-65535 aralığında olmalıdır.");

        _listenAddress = ParseLoopbackAddress(host);
        _port = port;
        _taskManager = taskManager ?? throw new ArgumentNullException(nameof(taskManager));
        _tuning = tuning;
        _ai = ai;
        _scenarioController = scenarioController;
        _options = options ?? new CommandServerOptions();
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);

        if (_options.RevokedOperatorIds is not null)
        {
            foreach (var op in _options.RevokedOperatorIds)
            {
                if (!string.IsNullOrWhiteSpace(op))
                    _revokedOperators[op.Trim()] = 1;
            }
        }

        var now = _utcNowProvider().UtcDateTime.Ticks;
        _lastCommandUtcTicks = now;
    }

    public async Task StartAsync(CancellationToken ct)
    {
        await using var sessions = new TcpClientSessions("CMD", ct);
        var ip = _listenAddress;
        var listener = new TcpListener(ip, _port);
        listener.Start();
        Console.WriteLine($"[CMD] Listening on {ip}:{_port} (authRequired={RequiresAuthentication}) ...");

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.NoDelay = true;

                int maxClients = Math.Max(1, _options.MaxConcurrentClients);
                if (_clients.Count >= maxClients)
                {
                    Interlocked.Increment(ref _transportErrorCount);
                    LogRateLimitedError("CLIENT_LIMIT", $"Rejected CommandServer client; active={_clients.Count} max={maxClients}.");
                    try { client.Close(); } catch { /* ignore */ }
                    continue;
                }

                var id = Interlocked.Increment(ref _clientIdSeq);
                _clients[id] = client;

                Console.WriteLine($"[CMD] Client#{id} connected. ActiveClients={_clients.Count}");
                sessions.Start(client, async (connection, token) =>
                {
                    try { await HandleClientAsync(id, connection, token).ConfigureAwait(false); }
                    finally { _clients.TryRemove(id, out _); }
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (ct.IsCancellationRequested)
        {
        }
        catch (SocketException ex)
        {
            Interlocked.Increment(ref _transportErrorCount);
            LogRateLimitedError("ACCEPT_SOCKET_ERROR", ex.Message);
        }
        finally
        {
            try { listener.Stop(); }
            catch (SocketException ex)
            {
                Interlocked.Increment(ref _transportErrorCount);
                LogRateLimitedError("LISTENER_STOP_ERROR", ex.Message);
            }
            Console.WriteLine("[CMD] Listener stopped.");
        }
    }

    private async Task HandleClientAsync(int clientId, TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var stream = client.GetStream())
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true })
        {
            var reader = new BoundedNdjsonReader(stream, Math.Max(1024, _options.MaxFrameBytes));
            try
            {
                var hello = new HelloDto
                {
                    hello = "Hydronom CommandServer",
                    version = 9,
                    authRequired = RequiresAuthentication,
                    features = new[]
                    {
                        "6DoF",
                        "AI",
                        "ArmDisarm",
                        "EmergencyStop",
                        "Heartbeat",
                        "ManualDrive",
                        "Status",
                        "RuntimeScenario",
                        "ScenarioId",
                        "ScenarioPath",
                        "AuthenticatedCommands",
                        "ManualLease"
                    }
                };

                await SafeWriteAsync(writer, JsonSerializer.Serialize(hello, JsonOpts) + "\n").ConfigureAwait(false);

                while (!ct.IsCancellationRequested)
                {
                    if (!client.Connected)
                        break;

                    string? line;
                    using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    if (_options.SessionIdleTimeoutMs > 0)
                        idleCts.CancelAfter(_options.SessionIdleTimeoutMs);

                    try
                    {
                        line = await reader.ReadLineAsync(idleCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        ReleaseClientManualLease(clientId, "SESSION_IDLE_TIMEOUT");
                        await SendAckAsync(writer, ok: false, msg: "Session idle timeout", code: "SESSION_IDLE_TIMEOUT").ConfigureAwait(false);
                        break;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (InvalidDataException ex)
                    {
                        Interlocked.Increment(ref _invalidPayloadCount);
                        LogRateLimitedError("FRAME_LIMIT_EXCEEDED", ex.Message);
                        await SendAckAsync(writer, ok: false, msg: "Frame exceeds maximum allowed bytes", code: "FRAME_TOO_LARGE").ConfigureAwait(false);
                        break;
                    }
                    catch (IOException ex)
                    {
                        Interlocked.Increment(ref _transportErrorCount);
                        LogRateLimitedError("CLIENT_READ_IO", ex.Message);
                        break;
                    }

                    if (line is null)
                        break;

                    line = line.Trim();

                    if (line.Length == 0)
                        continue;

                    CommandDto? cmd;

                    try
                    {
                        cmd = JsonSerializer.Deserialize<CommandDto>(line, JsonOpts);
                    }
                    catch (JsonException jex)
                    {
                        Interlocked.Increment(ref _invalidPayloadCount);
                        LogRateLimitedError("INVALID_JSON", jex.Message);
                        await SendAckAsync(writer, ok: false, msg: "Invalid JSON", code: "INVALID_JSON").ConfigureAwait(false);
                        continue;
                    }

                    if (cmd is null)
                    {
                        Interlocked.Increment(ref _invalidPayloadCount);
                        await SendAckAsync(writer, ok: false, msg: "Invalid command payload", code: "INVALID_PAYLOAD").ConfigureAwait(false);
                        continue;
                    }

                    var type = (cmd.Type ?? string.Empty).Trim();
                    var nowUtc = _utcNowProvider();
                    string? authenticatedOperatorId = null;
                    string? authenticatedSessionId = null;

                    // P07-02: Enforce command authentication, vehicle binding, expiry, anti-replay, and revocation
                    if (RequiresAuthentication)
                    {
                        var authError = ValidateCommandAuth(type, cmd.Auth, nowUtc, out authenticatedOperatorId, out authenticatedSessionId);
                        if (authError is not null)
                        {
                            Interlocked.Increment(ref _unauthorizedCommandCount);
                            await SendAckAsync(writer, ok: false, msg: authError.Value.Message, code: authError.Value.Code).ConfigureAwait(false);
                            continue;
                        }
                    }

                    TouchCommand();

                    try
                    {
                        if (type.Equals("Ping", StringComparison.OrdinalIgnoreCase))
                        {
                            await SendAckAsync(writer, ok: true, msg: "Pong").ConfigureAwait(false);
                        }
                        else if (type.Equals("Heartbeat", StringComparison.OrdinalIgnoreCase))
                        {
                            TouchHeartbeat();
                            if (authenticatedOperatorId is not null)
                                TryRenewManualLeaseIfOwner(authenticatedOperatorId, clientId, nowUtc);
                            await SendAckAsync(writer, ok: true, msg: "Heartbeat accepted").ConfigureAwait(false);
                        }
                        else if (type.Equals("ReleaseManualLease", StringComparison.OrdinalIgnoreCase))
                        {
                            lock (_controlLock)
                            {
                                if (_manualLeaseOwnerOperatorId is null ||
                                    authenticatedOperatorId is null ||
                                    string.Equals(_manualLeaseOwnerOperatorId, authenticatedOperatorId, StringComparison.Ordinal))
                                {
                                    _manualMode = false;
                                    ResetManual();
                                    ClearManualLease_NoLock();
                                }
                                else
                                {
                                    Interlocked.Increment(ref _leaseConflictCount);
                                    goto LeaseDenied;
                                }
                            }
                            await SendAckAsync(writer, ok: true, msg: "Manual lease released").ConfigureAwait(false);
                            continue;
                        LeaseDenied:
                            await SendAckAsync(writer, ok: false, msg: "Not manual lease owner", code: "MANUAL_LEASE_CONFLICT").ConfigureAwait(false);
                        }
                        else if (type.Equals("Arm", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!TryArm())
                            {
                                await SendAckAsync(writer, ok: false, msg: "Clear EmergencyStop before arming", code: "EMERGENCY_STOP_ACTIVE").ConfigureAwait(false);
                                continue;
                            }
                            Console.WriteLine("[CMD] System armed.");
                            await SendAckAsync(writer, ok: true, msg: "Armed").ConfigureAwait(false);
                        }
                        else if (type.Equals("Disarm", StringComparison.OrdinalIgnoreCase))
                        {
                            ChangeControlAuthority(() =>
                            {
                                _armed = false;
                                _manualMode = false;
                                ResetManual();
                                ClearManualLease_NoLock();
                            });
                            Console.WriteLine("[CMD] System disarmed.");
                            await SendAckAsync(writer, ok: true, msg: "Disarmed").ConfigureAwait(false);
                        }
                        else if (type.Equals("EmergencyStop", StringComparison.OrdinalIgnoreCase)
                              || type.Equals("EStop", StringComparison.OrdinalIgnoreCase))
                        {
                            ChangeControlAuthority(() =>
                            {
                                _emergencyStop = true;
                                _armed = false;
                                _manualMode = false;
                                ResetManual();
                                ClearManualLease_NoLock();
                                try { _scenarioController?.StopScenario($"Emergency stop by client#{clientId}"); }
                                finally { _taskManager.ClearTask(); }
                            });

                            Console.WriteLine("[CMD] Emergency stop activated. Task cleared.");
                            await SendAckAsync(writer, ok: true, msg: "EmergencyStop active").ConfigureAwait(false);
                        }
                        else if (type.Equals("ClearEmergencyStop", StringComparison.OrdinalIgnoreCase)
                              || type.Equals("ResetEStop", StringComparison.OrdinalIgnoreCase))
                        {
                            if (RequiresAuthentication &&
                                !IsSafetyOfficerOrHigher(cmd.Auth?.Role))
                            {
                                Interlocked.Increment(ref _unauthorizedCommandCount);
                                await SendAckAsync(writer, ok: false, msg: "SafetyOfficer role required for ClearEmergencyStop", code: "INSUFFICIENT_ROLE").ConfigureAwait(false);
                                continue;
                            }
                            ChangeControlAuthority(() => _emergencyStop = false);
                            Console.WriteLine("[CMD] Emergency stop cleared.");
                            await SendAckAsync(writer, ok: true, msg: "EmergencyStop cleared").ConfigureAwait(false);
                        }
                        else if (type.Equals("SetManualMode", StringComparison.OrdinalIgnoreCase))
                        {
                            bool enabled = cmd.Enabled ?? false;
                            if (enabled && authenticatedOperatorId is not null)
                            {
                                lock (_controlLock)
                                {
                                    if (_manualLeaseOwnerOperatorId is not null &&
                                        nowUtc < _manualLeaseExpiresUtc &&
                                        !string.Equals(_manualLeaseOwnerOperatorId, authenticatedOperatorId, StringComparison.Ordinal))
                                    {
                                        Interlocked.Increment(ref _leaseConflictCount);
                                        goto SetManualDenied;
                                    }
                                    _manualLeaseOwnerOperatorId = authenticatedOperatorId;
                                    _manualLeaseSessionId = authenticatedSessionId ?? authenticatedOperatorId;
                                    _manualLeaseClientId = clientId;
                                    _manualLeaseExpiresUtc = nowUtc.AddSeconds(Math.Max(1, _options.CommandLeaseSeconds));
                                }
                            }
                            ChangeControlAuthority(() =>
                            {
                                _manualMode = enabled;
                                ResetManual();
                                if (!enabled) ClearManualLease_NoLock();
                            });

                            Console.WriteLine($"[CMD] Manual mode -> {enabled}");
                            await SendAckAsync(writer, ok: true, msg: $"ManualMode={(enabled ? "On" : "Off")}").ConfigureAwait(false);
                            continue;
                        SetManualDenied:
                            await SendAckAsync(writer, ok: false, msg: "Manual lease held by another operator", code: "MANUAL_LEASE_CONFLICT").ConfigureAwait(false);
                        }
                        else if (type.Equals("ManualDrive", StringComparison.OrdinalIgnoreCase))
                        {
                            var md = cmd.Manual ?? new ManualDriveDto();
                            var drive = new ManualDriveState(
                                Surge: ClampNormalized(md.Surge ?? 0.0),
                                Sway: ClampNormalized(md.Sway ?? 0.0),
                                Heave: ClampNormalized(md.Heave ?? 0.0),
                                Roll: ClampNormalized(md.Roll ?? 0.0),
                                Pitch: ClampNormalized(md.Pitch ?? 0.0),
                                Yaw: ClampNormalized(md.Yaw ?? 0.0));
                            var rejected = TrySetManualDrive(drive, authenticatedOperatorId, authenticatedSessionId, clientId, nowUtc);
                            if (rejected is not null)
                            {
                                await SendAckAsync(writer, ok: false, msg: rejected, code: "MANUAL_DRIVE_REJECTED").ConfigureAwait(false);
                                continue;
                            }

                            await SendAckAsync(writer, ok: true, msg: "ManualDrive accepted").ConfigureAwait(false);
                        }
                        else if (type.Equals("ManualStop", StringComparison.OrdinalIgnoreCase))
                        {
                            ChangeControlAuthority(ResetManual);
                            Console.WriteLine("[CMD] ManualDrive zeroed.");
                            await SendAckAsync(writer, ok: true, msg: "ManualDrive zeroed").ConfigureAwait(false);
                        }
                        else if (type.Equals("GoToPoint", StringComparison.OrdinalIgnoreCase))
                        {
                            if (cmd.Target is not { X: double x, Y: double y } target ||
                                !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(target.Z))
                            {
                                await SendAckAsync(writer, ok: false, msg: "Finite target X/Y/Z required", code: "INVALID_TARGET").ConfigureAwait(false);
                                continue;
                            }

                            var target3d = new Vec3(x, y, target.Z);
                            if (!TryMissionCommand(() =>
                            {
                                _scenarioController?.StopScenario($"GoToPoint overrides scenario by client#{clientId}");
                                _taskManager.SetTask(new TaskDefinition("GoToPoint", target3d));
                            }))
                            {
                                await SendAckAsync(writer, ok: false, msg: "EmergencyStop active", code: "EMERGENCY_STOP_ACTIVE").ConfigureAwait(false);
                                continue;
                            }

                            await SendAckAsync(
                                writer,
                                ok: true,
                                msg: $"Task=GoToPoint X={target3d.X:F1} Y={target3d.Y:F1} Z={target3d.Z:F1}"
                            ).ConfigureAwait(false);
                        }
                        else if (type.Equals("HeadingHold", StringComparison.OrdinalIgnoreCase))
                        {
                            if (cmd.Target is not { X: double x, Y: double y } target ||
                                !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(target.Z))
                            {
                                await SendAckAsync(writer, ok: false, msg: "Finite target X/Y/Z required", code: "INVALID_TARGET").ConfigureAwait(false);
                                continue;
                            }

                            var target3d = new Vec3(x, y, target.Z);
                            if (!TryMissionCommand(() =>
                            {
                                _scenarioController?.StopScenario($"HeadingHold overrides scenario by client#{clientId}");
                                _taskManager.SetTask(new TaskDefinition("HeadingHold", target3d) { Kind = TaskKind.HoldHeading });
                            }))
                            {
                                await SendAckAsync(writer, ok: false, msg: "EmergencyStop active", code: "EMERGENCY_STOP_ACTIVE").ConfigureAwait(false);
                                continue;
                            }

                            await SendAckAsync(
                                writer,
                                ok: true,
                                msg: $"Task=HeadingHold X={target3d.X:F1} Y={target3d.Y:F1} Z={target3d.Z:F1}"
                            ).ConfigureAwait(false);
                        }
                        else if (type.Equals("HoldMission", StringComparison.OrdinalIgnoreCase)
                              || type.Equals("ResumeMission", StringComparison.OrdinalIgnoreCase)
                              || type.Equals("ReturnHome", StringComparison.OrdinalIgnoreCase))
                        {
                            var (ok, reason) = ControlMissionDirect(type);
                            Console.WriteLine($"[CMD] {type} -> {reason}");
                            await SendAckAsync(writer, ok, reason).ConfigureAwait(false);
                        }
                        else if (type.Equals("StartScenario", StringComparison.OrdinalIgnoreCase)
                              || type.Equals("RunScenario", StringComparison.OrdinalIgnoreCase))
                        {
                            if (_scenarioController is null)
                            {
                                await SendAckAsync(writer, ok: false, msg: "Scenario controller not available").ConfigureAwait(false);
                                continue;
                            }

                            var scenarioPath = ResolveScenarioPathFromCommand(cmd);
                            Task<RuntimeScenarioSnapshot>? operation = null;
                            if (!TryMissionCommand(() => operation = _scenarioController.StartScenarioAsync(
                                scenarioPath, requestedBy: authenticatedOperatorId ?? $"client#{clientId}", cancellationToken: ct)))
                            {
                                await SendAckAsync(writer, ok: false, msg: "EmergencyStop active", code: "EMERGENCY_STOP_ACTIVE").ConfigureAwait(false);
                                continue;
                            }
                            var snapshot = await operation!.ConfigureAwait(false);

                            var lineOut = JsonSerializer.Serialize(new ScenarioStatusResultDto
                            {
                                ok = snapshot.StartAccepted == true && snapshot.IsRunning,
                                type = "ScenarioStatus",
                                scenario = snapshot
                            }, JsonOpts);

                            await SafeWriteAsync(writer, lineOut + "\n").ConfigureAwait(false);
                            await SendAckAsync(
                                writer,
                                ok: snapshot.StartAccepted == true && snapshot.IsRunning,
                                msg: snapshot.Message ?? $"Scenario state={snapshot.State}"
                            ).ConfigureAwait(false);
                        }
                        else if (type.Equals("StopScenario", StringComparison.OrdinalIgnoreCase)
                              || type.Equals("AbortScenario", StringComparison.OrdinalIgnoreCase))
                        {
                            if (_scenarioController is null)
                            {
                                await SendAckAsync(writer, ok: false, msg: "Scenario controller not available").ConfigureAwait(false);
                                continue;
                            }

                            RuntimeScenarioSnapshot snapshot = null!;
                            ChangeControlAuthority(() => snapshot = _scenarioController.StopScenario($"Stopped by {authenticatedOperatorId ?? $"client#{clientId}"}"));

                            var lineOut = JsonSerializer.Serialize(new ScenarioStatusResultDto
                            {
                                ok = true,
                                type = "ScenarioStatus",
                                scenario = snapshot
                            }, JsonOpts);

                            await SafeWriteAsync(writer, lineOut + "\n").ConfigureAwait(false);
                            await SendAckAsync(writer, ok: true, msg: snapshot.Message ?? "Scenario stopped").ConfigureAwait(false);
                        }
                        else if (type.Equals("GetScenarioStatus", StringComparison.OrdinalIgnoreCase)
                              || type.Equals("ScenarioStatus", StringComparison.OrdinalIgnoreCase))
                        {
                            if (_scenarioController is null)
                            {
                                await SendAckAsync(writer, ok: false, msg: "Scenario controller not available").ConfigureAwait(false);
                                continue;
                            }

                            var snapshot = _scenarioController.GetSnapshot();
                            var lineOut = JsonSerializer.Serialize(new ScenarioStatusResultDto
                            {
                                ok = true,
                                type = "ScenarioStatus",
                                scenario = snapshot
                            }, JsonOpts);

                            await SafeWriteAsync(writer, lineOut + "\n").ConfigureAwait(false);
                        }
                        else if (type.Equals("Stop", StringComparison.OrdinalIgnoreCase))
                        {
                            ChangeControlAuthority(() =>
                            {
                                ResetManual();
                                ClearManualLease_NoLock();
                                try { _scenarioController?.StopScenario($"STOP by {authenticatedOperatorId ?? $"client#{clientId}"}"); }
                                finally { _taskManager.ClearTask(); }
                            });
                            Console.WriteLine("[CMD] Task cleared (STOP).");
                            await SendAckAsync(writer, ok: true, msg: "Stopped").ConfigureAwait(false);
                        }
                        else if (type.Equals("AiSuggest", StringComparison.OrdinalIgnoreCase))
                        {
                            if (_ai is null)
                            {
                                await SendAckAsync(writer, ok: false, msg: "AI not enabled on server").ConfigureAwait(false);
                            }
                            else
                            {
                                ct.ThrowIfCancellationRequested();

                                var goal = (cmd.Goal ?? string.Empty).Trim();
                                if (string.IsNullOrWhiteSpace(goal))
                                    goal = "No goal provided";

                                var context = BuildAiContext(goal);
                                var plan = await _ai.SuggestPlanAsync(goal, context, ct).ConfigureAwait(false);

                                var payload = new AiPlanDto
                                {
                                    ok = true,
                                    type = "AiSuggestResult",
                                    planId = plan.Id,
                                    goal = plan.Goal,
                                    createdUtc = plan.CreatedUtc,
                                    steps = plan.Steps.Select(s => new AiPlanStepDto
                                    {
                                        index = s.Index,
                                        title = s.Title,
                                        description = s.Description,
                                        expectedTools = s.ExpectedTools?.ToArray() ?? Array.Empty<string>()
                                    }).ToArray()
                                };

                                LogAiPlan(plan);

                                var outLine = JsonSerializer.Serialize(payload, JsonOpts);
                                await SafeWriteAsync(writer, outLine + "\n").ConfigureAwait(false);

                                await SendAckAsync(
                                    writer,
                                    ok: true,
                                    msg: $"AiSuggestResult sent planId={payload.planId} steps={payload.steps.Length}"
                                ).ConfigureAwait(false);
                            }
                        }
                        else if (type.Equals("SetLimiter", StringComparison.OrdinalIgnoreCase))
                        {
                            if (_tuning is null)
                            {
                                await SendAckAsync(writer, false, "Tuning not enabled on server").ConfigureAwait(false);
                            }
                            else
                            {
                                double? thr = cmd.Limiter?.ThrottleRatePerSec;
                                double? rud = cmd.Limiter?.RudderRatePerSec;
                                _tuning.SetLimiter(thr, rud);
                                await SendAckAsync(writer, true, msg: $"Limiter set thr={(thr?.ToString() ?? "-")} rud={(rud?.ToString() ?? "-")}").ConfigureAwait(false);
                            }
                        }
                        else if (type.Equals("SetAnalysis", StringComparison.OrdinalIgnoreCase))
                        {
                            if (_tuning is null)
                            {
                                await SendAckAsync(writer, false, "Tuning not enabled on server").ConfigureAwait(false);
                            }
                            else
                            {
                                double? ahead = cmd.Analysis?.AheadDistanceM;
                                double? fov = cmd.Analysis?.HalfFovDeg;
                                _tuning.SetAnalysis(ahead, fov);
                                await SendAckAsync(writer, true, msg: $"Analysis set ahead={(ahead?.ToString() ?? "-")} fov={(fov?.ToString() ?? "-")}").ConfigureAwait(false);
                            }
                        }
                        else if (type.Equals("SetTick", StringComparison.OrdinalIgnoreCase))
                        {
                            if (_tuning is null)
                            {
                                await SendAckAsync(writer, false, "Tuning not enabled on server").ConfigureAwait(false);
                            }
                            else
                            {
                                _tuning.SetTick(cmd.TickMs);
                                await SendAckAsync(writer, ok: true, msg: $"Tick set {(cmd.TickMs?.ToString() ?? "-")} ms").ConfigureAwait(false);
                            }
                        }
                        else if (type.Equals("GetStatus", StringComparison.OrdinalIgnoreCase)
                              || type.Equals("Status", StringComparison.OrdinalIgnoreCase))
                        {
                            var status = BuildStatusPayload();
                            var lineOut = JsonSerializer.Serialize(status, JsonOpts);
                            await SafeWriteAsync(writer, lineOut + "\n").ConfigureAwait(false);
                        }
                        else
                        {
                            await SendAckAsync(writer, ok: false, msg: $"Unknown Type '{type}'", code: "UNKNOWN_COMMAND_TYPE").ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref _transportErrorCount);
                        LogRateLimitedError($"HANDLE_ERROR:{type}", ex.Message);
                        await SendAckAsync(writer, ok: false, msg: "Handle error: " + ex.Message, code: "COMMAND_HANDLE_ERROR").ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (IOException ex)
            {
                Interlocked.Increment(ref _transportErrorCount);
                LogRateLimitedError("CLIENT_SESSION_IO", ex.Message);
            }
            catch (SocketException ex)
            {
                Interlocked.Increment(ref _transportErrorCount);
                LogRateLimitedError("CLIENT_SESSION_SOCKET", ex.Message);
            }
            finally
            {
                ReleaseClientManualLease(clientId, "CLIENT_DISCONNECTED");
                _clients.TryRemove(clientId, out _);
                Console.WriteLine($"[CMD] Client#{clientId} disconnected. ActiveClients={_clients.Count}");
            }
        }
    }

    private (string Code, string Message)? ValidateCommandAuth(
        string commandType,
        CommandAuthDto? auth,
        DateTimeOffset nowUtc,
        out string? operatorId,
        out string? sessionId)
    {
        operatorId = null;
        sessionId = null;

        byte[]? hmacKey = _options.ResolveHmacKey();
        if (hmacKey is null)
            return ("COMMAND_AUTH_KEY_UNCONFIGURED", "CommandServer HMAC key is not configured; failing closed.");

        if (auth is null ||
            string.IsNullOrWhiteSpace(auth.OperatorId) ||
            string.IsNullOrWhiteSpace(auth.Role) ||
            string.IsNullOrWhiteSpace(auth.SessionId) ||
            string.IsNullOrWhiteSpace(auth.CommandId) ||
            string.IsNullOrWhiteSpace(auth.VehicleId) ||
            !auth.IssuedUtc.HasValue ||
            !auth.ExpiresUtc.HasValue)
        {
            return ("AUTHENTICATION_REQUIRED", "Authenticated command authority metadata is required; legacy unauthenticated protocol is disabled.");
        }

        string op = auth.OperatorId.Trim();
        if (_revokedOperators.ContainsKey(op))
            return ("OPERATOR_REVOKED", $"Operator '{op}' has been revoked.");

        if (!IsOperatorOrHigher(auth.Role) && !IsReadOnlyCommand(commandType))
            return ("INSUFFICIENT_ROLE", $"Role '{auth.Role}' is not authorized for command '{commandType}'.");

        if (!string.IsNullOrWhiteSpace(_options.ExpectedVehicleId) &&
            !string.Equals(_options.ExpectedVehicleId.Trim(), auth.VehicleId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return ("VEHICLE_ID_MISMATCH", $"Command target VehicleId '{auth.VehicleId}' does not match bound VehicleId '{_options.ExpectedVehicleId}'.");
        }

        var skew = TimeSpan.FromSeconds(Math.Max(0, _options.MaxClockSkewSeconds));
        if (auth.ExpiresUtc.Value <= auth.IssuedUtc.Value ||
            nowUtc > auth.ExpiresUtc.Value + skew ||
            nowUtc < auth.IssuedUtc.Value - skew)
        {
            return ("COMMAND_EXPIRED", "Command timestamp is expired or outside permitted clock skew.");
        }

        if (!CommandServerAuthSigner.Verify(
            commandType,
            auth.VehicleId,
            op,
            auth.Role,
            auth.SessionId,
            auth.CommandId,
            auth.IssuedUtc.Value,
            auth.ExpiresUtc.Value,
            auth.SignatureHex,
            hmacKey))
        {
            return ("INVALID_SIGNATURE", "Command HMAC-SHA256 signature verification failed.");
        }

        PruneSeenCommandsIfNeeded(nowUtc);
        if (!_seenCommandIds.TryAdd(auth.CommandId.Trim(), auth.ExpiresUtc.Value))
        {
            Interlocked.Increment(ref _replayRejectedCount);
            return ("DUPLICATE_COMMAND_REPLAY", $"Duplicate CommandId '{auth.CommandId}' rejected.");
        }

        operatorId = op;
        sessionId = auth.SessionId.Trim();
        return null;
    }

    private void PruneSeenCommandsIfNeeded(DateTimeOffset nowUtc)
    {
        if (_seenCommandIds.Count < Math.Max(100, _options.MaxSeenCommandIds))
            return;

        foreach (var kv in _seenCommandIds)
        {
            if (kv.Value <= nowUtc)
                _seenCommandIds.TryRemove(kv.Key, out _);
        }
    }

    private void TryRenewManualLeaseIfOwner(string operatorId, int clientId, DateTimeOffset nowUtc)
    {
        lock (_controlLock)
        {
            if (_manualLeaseOwnerOperatorId is not null &&
                string.Equals(_manualLeaseOwnerOperatorId, operatorId, StringComparison.Ordinal) &&
                (_manualLeaseClientId is null || _manualLeaseClientId == clientId))
            {
                _manualLeaseExpiresUtc = nowUtc.AddSeconds(Math.Max(1, _options.CommandLeaseSeconds));
            }
        }
    }

    private void ReleaseClientManualLease(int clientId, string reason)
    {
        lock (_controlLock)
        {
            if (_manualLeaseClientId == clientId)
            {
                _controlEpoch = checked(_controlEpoch + 1);
                _manualMode = false;
                ResetManual();
                ClearManualLease_NoLock();
                Console.WriteLine($"[CMD] Manual lease revoked for client#{clientId}: {reason}");
            }
        }
    }

    private static bool IsReadOnlyCommand(string type) =>
        type.Equals("Ping", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("GetStatus", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("Status", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("GetScenarioStatus", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("ScenarioStatus", StringComparison.OrdinalIgnoreCase);

    private static bool IsOperatorOrHigher(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return false;
        var r = role.Trim();
        return r.Equals("Operator", StringComparison.OrdinalIgnoreCase) ||
               r.Equals("SafetyOfficer", StringComparison.OrdinalIgnoreCase) ||
               r.Equals("Admin", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafetyOfficerOrHigher(string? role)
    {
        if (string.IsNullOrWhiteSpace(role)) return false;
        var r = role.Trim();
        return r.Equals("SafetyOfficer", StringComparison.OrdinalIgnoreCase) ||
               r.Equals("Admin", StringComparison.OrdinalIgnoreCase);
    }

    private void LogRateLimitedError(string category, string message)
    {
        long nowTicks = DateTime.UtcNow.Ticks;
        long prevTicks = Interlocked.Read(ref _lastErrorLogUtcTicks);
        if (nowTicks - prevTicks >= TimeSpan.FromSeconds(1).Ticks &&
            Interlocked.CompareExchange(ref _lastErrorLogUtcTicks, nowTicks, prevTicks) == prevTicks)
        {
            Console.Error.WriteLine($"[CMD-ERR] category={category} errors={TransportErrorCount} msg={message}");
        }
    }

    private StatusDto BuildStatusPayload()
    {
        return new StatusDto
        {
            ok = true,
            type = "Status",
            armed = _armed,
            emergencyStop = _emergencyStop,
            manualMode = _manualMode,
            currentTask = DescribeCurrentTask(),
            lastHeartbeatUtc = LastHeartbeatUtc,
            lastCommandUtc = LastCommandUtc,
            lastManualCommandUtc = LastManualCommandUtc,
            activeClientCount = _clients.Count,
            aiEnabled = _ai is not null,
            manual = new ManualDriveDto
            {
                Surge = _manualDrive.Surge,
                Sway = _manualDrive.Sway,
                Heave = _manualDrive.Heave,
                Roll = _manualDrive.Roll,
                Pitch = _manualDrive.Pitch,
                Yaw = _manualDrive.Yaw
            },
            scenario = _scenarioController?.GetSnapshot()
        };
    }

    private IReadOnlyList<AiMessage> BuildAiContext(string goal)
    {
        var ctx = new List<AiMessage>
        {
            AiMessage.System("Hydronom runtime command context attached."),
            AiMessage.User($"Current runtime state: armed={_armed}, manualMode={_manualMode}, emergencyStop={_emergencyStop}."),
            AiMessage.User($"Current task: {DescribeCurrentTask()}"),
            AiMessage.User($"Manual drive: surge={_manualDrive.Surge:F2}, sway={_manualDrive.Sway:F2}, heave={_manualDrive.Heave:F2}, roll={_manualDrive.Roll:F2}, pitch={_manualDrive.Pitch:F2}, yaw={_manualDrive.Yaw:F2}."),
            AiMessage.User($"Client requested goal: {goal}")
        };

        return ctx;
    }

    private void LogAiPlan(MissionPlan plan)
    {
        Console.WriteLine("[AI] --------------------------------------------------");
        Console.WriteLine($"[AI] PlanId : {plan.Id}");
        Console.WriteLine($"[AI] Goal   : {plan.Goal}");
        Console.WriteLine($"[AI] Created: {plan.CreatedUtc:O}");
        Console.WriteLine($"[AI] Steps  : {plan.Steps.Count}");
        Console.WriteLine("[AI] --------------------------------------------------");
    }

    private string DescribeCurrentTask()
    {
        var task = _taskManager.CurrentTask;
        if (task is null)
            return "none";

        var name = TryReadStringProperty(task, "Name", "Title", "TaskName", "Label")
                   ?? task.GetType().Name;

        var target = TryReadTargetString(task);

        if (!string.IsNullOrWhiteSpace(target))
            return $"{name} {target}";

        return name;
    }

    private string? TryReadStringProperty(object obj, params string[] propertyNames)
    {
        foreach (var propertyName in propertyNames)
        {
            try
            {
                var prop = obj.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
                if (prop is null)
                    continue;

                var value = prop.GetValue(obj);
                var text = value?.ToString()?.Trim();

                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
            catch (Exception ex)
            {
                LogRateLimitedError("REFLECTION_READ", ex.Message);
            }
        }

        return null;
    }

    private string? TryReadTargetString(object obj)
    {
        try
        {
            var prop = obj.GetType().GetProperty("Target", BindingFlags.Instance | BindingFlags.Public);
            if (prop is null)
                return null;

            var value = prop.GetValue(obj);
            if (value is null)
                return null;

            if (value is Vec3 v3)
                return $"({v3.X:F1},{v3.Y:F1},{v3.Z:F1})";

            return value.ToString();
        }
        catch (Exception ex)
        {
            LogRateLimitedError("REFLECTION_TARGET", ex.Message);
            return null;
        }
    }

    private void TouchHeartbeat()
    {
        lock (_controlLock)
        {
            _heartbeatTick = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref _lastHeartbeatUtcTicks, _utcNowProvider().UtcDateTime.Ticks);
        }
    }

    private void TouchCommand()
    {
        Interlocked.Exchange(ref _lastCommandUtcTicks, _utcNowProvider().UtcDateTime.Ticks);
    }

    private void TouchManualCommand()
    {
        _manualTick = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _lastManualCommandUtcTicks, _utcNowProvider().UtcDateTime.Ticks);
    }

    private static DateTime TicksToUtc(long ticks)
    {
        if (ticks <= 0)
            return DateTime.MinValue;

        return new DateTime(ticks, DateTimeKind.Utc);
    }

    private async Task SendAckAsync(StreamWriter writer, bool ok, string msg, string? code = null)
    {
        var ack = JsonSerializer.Serialize(new AckDto { ok = ok, msg = msg, code = code }, JsonOpts);
        await SafeWriteAsync(writer, ack + "\n").ConfigureAwait(false);
    }

    private async Task SafeWriteAsync(StreamWriter writer, string text)
    {
        try
        {
            await writer.WriteAsync(text).ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            Interlocked.Increment(ref _transportErrorCount);
            LogRateLimitedError("CLIENT_WRITE_IO", ex.Message);
        }
    }

    private static double ClampNormalized(double value)
    {
        if (!double.IsFinite(value))
            return 0.0;
        if (value < -1.0)
            return -1.0;
        if (value > 1.0)
            return 1.0;
        return value;
    }

    private static string? ResolveScenarioPathFromCommand(CommandDto cmd)
    {
        var explicitPath = cmd.Scenario?.Path ?? cmd.ScenarioPath;

        if (!string.IsNullOrWhiteSpace(explicitPath))
            return explicitPath.Trim();

        var scenarioId =
            cmd.Scenario?.Id ??
            cmd.ScenarioId ??
            cmd.Scenario?.Name ??
            cmd.ScenarioName;

        if (string.IsNullOrWhiteSpace(scenarioId))
            return null;

        return ResolveScenarioSamplePath(scenarioId.Trim());
    }

    private static string ResolveScenarioSamplePath(string scenarioIdOrFileName)
    {
        var fileName = NormalizeScenarioFileName(scenarioIdOrFileName);

        var outputPath = Path.GetFullPath(
            Path.Combine(
                AppContext.BaseDirectory,
                "Scenarios",
                "Samples",
                fileName));

        if (File.Exists(outputPath))
            return outputPath;

        return Path.GetFullPath(
            Path.Combine(
                AppContext.BaseDirectory,
                "..",
                "..",
                "..",
                "..",
                "..",
                "src",
                "Hydronom.Runtime",
                "Scenarios",
                "Samples",
                fileName));
    }

    private static string NormalizeScenarioFileName(string scenarioIdOrFileName)
    {
        var value = scenarioIdOrFileName.Trim();

        if (value.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return value;

        var normalized = value
            .Replace("-", "_", StringComparison.OrdinalIgnoreCase)
            .Replace(" ", "_", StringComparison.OrdinalIgnoreCase)
            .ToLowerInvariant();

        if (normalized is "parkur2" or "parkur_2" or "teknofest_parkur2" or "teknofest_parkur_2")
            return "teknofest_2026_parkur_2_obstacle_point_tracking.json";

        if (normalized.Contains("parkur_2", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("obstacle_point_tracking", StringComparison.OrdinalIgnoreCase))
            return "teknofest_2026_parkur_2_obstacle_point_tracking.json";

        if (normalized is "parkur1" or "parkur_1" or "teknofest_parkur1" or "teknofest_parkur_1")
            return "teknofest_2026_parkur_1_point_tracking.json";

        if (normalized.Contains("parkur_1", StringComparison.OrdinalIgnoreCase))
            return "teknofest_2026_parkur_1_point_tracking.json";

        return $"{value}.json";
    }

    private static IPAddress ParseLoopbackAddress(string host)
    {
        if (host.Trim().Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return IPAddress.Loopback;
        if (IPAddress.TryParse(host.Trim(), out var ip) && IPAddress.IsLoopback(ip))
            return ip;
        throw new ArgumentException("CommandServer listener is restricted to loopback.", nameof(host));
    }

    private sealed class CommandDto
    {
        public string? Type { get; set; }
        public CommandAuthDto? Auth { get; set; }
        public bool? Enabled { get; set; }
        public TargetDto? Target { get; set; }
        public ManualDriveDto? Manual { get; set; }
        public LimiterDto? Limiter { get; set; }
        public AnalysisDto? Analysis { get; set; }
        public int? TickMs { get; set; }
        public string? Goal { get; set; }
        public string? ScenarioPath { get; set; }
        public string? ScenarioId { get; set; }
        public string? ScenarioName { get; set; }
        public ScenarioCommandDto? Scenario { get; set; }
    }

    public sealed class CommandAuthDto
    {
        public string? OperatorId { get; set; }
        public string? Role { get; set; }
        public string? SessionId { get; set; }
        public string? CommandId { get; set; }
        public string? VehicleId { get; set; }
        public DateTimeOffset? IssuedUtc { get; set; }
        public DateTimeOffset? ExpiresUtc { get; set; }
        public string? SignatureHex { get; set; }
    }

    private sealed class ScenarioCommandDto
    {
        public string? Path { get; set; }
        public string? Id { get; set; }
        public string? Name { get; set; }
    }

    private sealed class ScenarioStatusResultDto
    {
        public bool ok { get; set; }
        public string type { get; set; } = "ScenarioStatus";
        public RuntimeScenarioSnapshot? scenario { get; set; }
    }

    private sealed class TargetDto
    {
        public double? X { get; set; }
        public double? Y { get; set; }
        public double Z { get; set; } = 0.0;
    }

    public sealed class ManualDriveDto
    {
        public double? Surge { get; set; }
        public double? Sway { get; set; }
        public double? Heave { get; set; }
        public double? Roll { get; set; }
        public double? Pitch { get; set; }
        public double? Yaw { get; set; }
    }

    public readonly record struct ManualDriveState(
        double Surge,
        double Sway,
        double Heave,
        double Roll,
        double Pitch,
        double Yaw)
    {
        public static ManualDriveState Zero => new(0, 0, 0, 0, 0, 0);
    }

    private sealed class LimiterDto
    {
        public double? ThrottleRatePerSec { get; set; }
        public double? RudderRatePerSec { get; set; }
    }

    private sealed class AnalysisDto
    {
        public double? AheadDistanceM { get; set; }
        public double? HalfFovDeg { get; set; }
    }

    private sealed class AckDto
    {
        public bool ok { get; set; }
        public string msg { get; set; } = "";
        public string? code { get; set; }
    }

    private sealed class HelloDto
    {
        public string hello { get; set; } = "";
        public int version { get; set; }
        public bool authRequired { get; set; }
        public string[] features { get; set; } = Array.Empty<string>();
    }

    private sealed class StatusDto
    {
        public bool ok { get; set; }
        public string type { get; set; } = "Status";
        public bool armed { get; set; }
        public bool emergencyStop { get; set; }
        public bool manualMode { get; set; }
        public string? currentTask { get; set; }
        public DateTime lastHeartbeatUtc { get; set; }
        public DateTime lastCommandUtc { get; set; }
        public DateTime lastManualCommandUtc { get; set; }
        public int activeClientCount { get; set; }
        public bool aiEnabled { get; set; }
        public ManualDriveDto? manual { get; set; }
        public RuntimeScenarioSnapshot? scenario { get; set; }
    }

    private sealed class AiPlanDto
    {
        public bool ok { get; set; }
        public string type { get; set; } = "AiSuggestResult";
        public bool advisoryOnly { get; set; } = true;
        public bool requiresHumanApproval { get; set; } = true;
        public bool physicalFeasibilityValidated { get; set; } = false;
        public string planId { get; set; } = "";
        public string goal { get; set; } = "";
        public DateTime createdUtc { get; set; }
        public AiPlanStepDto[] steps { get; set; } = Array.Empty<AiPlanStepDto>();
    }

    private sealed class AiPlanStepDto
    {
        public int index { get; set; }
        public string title { get; set; } = "";
        public string description { get; set; } = "";
        public string[] expectedTools { get; set; } = Array.Empty<string>();
    }
}

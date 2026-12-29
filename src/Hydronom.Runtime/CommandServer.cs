using Hydronom.Core.Domain;
using Hydronom.Core.Interfaces;
using Hydronom.Runtime.Tuning;
using Hydronom.Runtime.Lifecycle;
using Hydronom.Runtime.AI;
using Hydronom.Runtime.Tasks;
using Hydronom.Runtime.Scenarios.Runtime;
using Hydronom.Core.Domain.AI;

using System;
using System.IO;
using System.Diagnostics;
using Hydronom.Runtime.Control;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

public class CommandServer
{
    private readonly IPAddress _listenAddress;
    private readonly int _port;
    private readonly ITaskManager _taskManager;
    private readonly ITuningSink? _tuning;
    private readonly AiGateway? _ai;
    private readonly RuntimeScenarioController? _scenarioController;

    private readonly ConcurrentDictionary<int, TcpClient> _clients = new();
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

    private long _lastHeartbeatUtcTicks;
    private long _lastCommandUtcTicks;
    private long _lastManualCommandUtcTicks;

    private ManualDriveState _manualDrive = ManualDriveState.Zero;

    public bool IsArmed => _armed;
    public bool IsEmergencyStop => _emergencyStop;
    public bool IsManualMode => _manualMode;

    public DateTime LastHeartbeatUtc => TicksToUtc(_lastHeartbeatUtcTicks);
    public DateTime LastCommandUtc => TicksToUtc(_lastCommandUtcTicks);
    public DateTime LastManualCommandUtc => TicksToUtc(_lastManualCommandUtcTicks);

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

    private void ResetManual()
    {
        _manualDrive = ManualDriveState.Zero;
        _manualTick = 0;
        Interlocked.Exchange(ref _lastManualCommandUtcTicks, 0);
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
        ResetManual();
    });

    public void TriggerEmergencyStopDirect() => ChangeControlAuthority(() =>
    {
        _emergencyStop = true;
        _armed = false;
        _manualMode = false;
        ResetManual();
        try { _scenarioController?.StopScenario("Emergency stop (direct)"); }
        finally { _taskManager.ClearTask(); }
    });

    public void ClearEmergencyStopDirect() => ChangeControlAuthority(() =>
    {
        _emergencyStop = false;
        ResetManual();
    });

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

    private string? TrySetManualDrive(ManualDriveState drive)
    {
        lock (_controlLock)
        {
            if (_emergencyStop) return "EmergencyStop active";
            if (!_armed) return "System not armed";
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
        RuntimeScenarioController? scenarioController = null)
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

        var now = DateTime.UtcNow.Ticks;
        _lastCommandUtcTicks = now;
    }

    public async Task StartAsync(CancellationToken ct)
    {
        await using var sessions = new TcpClientSessions("CMD", ct);
        var ip = _listenAddress;
        var listener = new TcpListener(ip, _port);
        listener.Start();
        Console.WriteLine($"[CMD] Listening on {ip}:{_port} ...");

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.NoDelay = true;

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
        finally
        {
            listener.Stop();
            Console.WriteLine("[CMD] Listener stopped.");

        }
    }

    private async Task HandleClientAsync(int clientId, TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var stream = client.GetStream())
        using (var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true })
        {
            try
            {
                var hello = new HelloDto
                {
                    hello = "Hydronom CommandServer",
                    version = 8,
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
                        "ScenarioPath"
                    }
                };

                await SafeWriteAsync(writer, JsonSerializer.Serialize(hello, JsonOpts) + "\n").ConfigureAwait(false);

                while (!ct.IsCancellationRequested)
                {
                    if (!client.Connected)
                        break;

                    string? line;

                    try
                    {
                        line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        break;
                    }

                    if (line is null)
                        break;

                    line = line.Trim();

                    if (line.Length == 0)
                        continue;

                    Console.WriteLine($"[CMD] Client#{clientId} → {line}");

                    CommandDto? cmd;

                    try
                    {
                        cmd = JsonSerializer.Deserialize<CommandDto>(line, JsonOpts);
                    }
                    catch (JsonException jex)
                    {
                        Console.WriteLine($"[CMD] JSON deserialize error: {jex.Message}");
                        await SendAckAsync(writer, ok: false, msg: "Invalid JSON").ConfigureAwait(false);
                        continue;
                    }

                    if (cmd is null)
                    {
                        await SendAckAsync(writer, ok: false, msg: "Invalid command payload").ConfigureAwait(false);
                        continue;
                    }

                    TouchCommand();

                    var type = (cmd.Type ?? string.Empty).Trim();

                    try
                    {
                        if (type.Equals("Ping", StringComparison.OrdinalIgnoreCase))
                        {
                            await SendAckAsync(writer, ok: true, msg: "Pong").ConfigureAwait(false);
                        }
                        else if (type.Equals("Heartbeat", StringComparison.OrdinalIgnoreCase))
                        {
                            TouchHeartbeat();
                            await SendAckAsync(writer, ok: true, msg: "Heartbeat accepted").ConfigureAwait(false);
                        }
                        else if (type.Equals("Arm", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!TryArm())
                            {
                                await SendAckAsync(writer, ok: false, msg: "Clear EmergencyStop before arming").ConfigureAwait(false);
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
                                try { _scenarioController?.StopScenario($"Emergency stop by client#{clientId}"); }
                                finally { _taskManager.ClearTask(); }
                            });

                            Console.WriteLine("[CMD] Emergency stop activated. Task cleared.");
                            await SendAckAsync(writer, ok: true, msg: "EmergencyStop active").ConfigureAwait(false);
                        }
                        else if (type.Equals("ClearEmergencyStop", StringComparison.OrdinalIgnoreCase)
                              || type.Equals("ResetEStop", StringComparison.OrdinalIgnoreCase))
                        {
                            ChangeControlAuthority(() => _emergencyStop = false);
                            Console.WriteLine("[CMD] Emergency stop cleared.");
                            await SendAckAsync(writer, ok: true, msg: "EmergencyStop cleared").ConfigureAwait(false);
                        }
                        else if (type.Equals("SetManualMode", StringComparison.OrdinalIgnoreCase))
                        {
                            bool enabled = cmd.Enabled ?? false;
                            ChangeControlAuthority(() =>
                            {
                                _manualMode = enabled;
                                ResetManual();
                            });

                            Console.WriteLine($"[CMD] Manual mode → {enabled}");
                            await SendAckAsync(writer, ok: true, msg: $"ManualMode={(enabled ? "On" : "Off")}").ConfigureAwait(false);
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
                            var rejected = TrySetManualDrive(drive);
                            if (rejected is not null)
                            {
                                await SendAckAsync(writer, ok: false, msg: rejected).ConfigureAwait(false);
                                continue;
                            }

                            Console.WriteLine(
                                $"[CMD] ManualDrive set → " +
                                $"surge={_manualDrive.Surge:F2}, sway={_manualDrive.Sway:F2}, heave={_manualDrive.Heave:F2}, " +
                                $"roll={_manualDrive.Roll:F2}, pitch={_manualDrive.Pitch:F2}, yaw={_manualDrive.Yaw:F2}"
                            );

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
                                await SendAckAsync(writer, ok: false, msg: "Finite target X/Y/Z required").ConfigureAwait(false);
                                continue;
                            }

                            var target3d = new Vec3(x, y, target.Z);
                            if (!TryMissionCommand(() =>
                            {
                                _scenarioController?.StopScenario($"GoToPoint overrides scenario by client#{clientId}");
                                _taskManager.SetTask(new TaskDefinition("GoToPoint", target3d));
                            }))
                            {
                                await SendAckAsync(writer, ok: false, msg: "EmergencyStop active").ConfigureAwait(false);
                                continue;
                            }

                            Console.WriteLine($"[CMD] Task set → GoToPoint {target3d.X:F1},{target3d.Y:F1},{target3d.Z:F1}");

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
                                await SendAckAsync(writer, ok: false, msg: "Finite target X/Y/Z required").ConfigureAwait(false);
                                continue;
                            }

                            var target3d = new Vec3(x, y, target.Z);
                            if (!TryMissionCommand(() =>
                            {
                                _scenarioController?.StopScenario($"HeadingHold overrides scenario by client#{clientId}");
                                _taskManager.SetTask(new TaskDefinition("HeadingHold", target3d) { Kind = TaskKind.HoldHeading });
                            }))
                            {
                                await SendAckAsync(writer, ok: false, msg: "EmergencyStop active").ConfigureAwait(false);
                                continue;
                            }

                            Console.WriteLine($"[CMD] Task set → HeadingHold {target3d.X:F1},{target3d.Y:F1},{target3d.Z:F1}");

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
                            Console.WriteLine($"[CMD] {type} → {reason}");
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

                            Console.WriteLine(
                                string.IsNullOrWhiteSpace(scenarioPath)
                                    ? "[CMD] StartScenario requested. Scenario source=config/default."
                                    : $"[CMD] StartScenario requested. scenarioPath={scenarioPath}"
                            );

                            Task<RuntimeScenarioSnapshot>? operation = null;
                            if (!TryMissionCommand(() => operation = _scenarioController.StartScenarioAsync(
                                scenarioPath, requestedBy: $"client#{clientId}", cancellationToken: ct)))
                            {
                                await SendAckAsync(writer, ok: false, msg: "EmergencyStop active").ConfigureAwait(false);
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
                            ChangeControlAuthority(() => snapshot = _scenarioController.StopScenario($"Stopped by client#{clientId}"));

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
                                try { _scenarioController?.StopScenario($"STOP by client#{clientId}"); }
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
                                await writer.WriteLineAsync(outLine).ConfigureAwait(false);
                                await writer.FlushAsync().ConfigureAwait(false);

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

                                await SendAckAsync(
                                    writer,
                                    true,
                                    msg: $"Limiter set thr={(thr?.ToString() ?? "-")} rud={(rud?.ToString() ?? "-")}"
                                ).ConfigureAwait(false);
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

                                await SendAckAsync(
                                    writer,
                                    true,
                                    msg: $"Analysis set ahead={(ahead?.ToString() ?? "-")} fov={(fov?.ToString() ?? "-")}"
                                ).ConfigureAwait(false);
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
                            await SendAckAsync(writer, ok: false, msg: $"Unknown Type '{type}'").ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[CMD] Handle error for Type={type}: {ex.Message}");
                        await SendAckAsync(writer, ok: false, msg: "Handle error: " + ex.Message).ConfigureAwait(false);
                    }
                }
            }
            catch (IOException)
            {
            }
            finally
            {
                _clients.TryRemove(clientId, out _);
                Console.WriteLine($"[CMD] Client#{clientId} disconnected. ActiveClients={_clients.Count}");
            }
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

        for (int i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            var expectedTools = step.ExpectedTools is not null && step.ExpectedTools.Count > 0
                ? string.Join(", ", step.ExpectedTools)
                : "<none>";

            Console.WriteLine($"[AI][STEP {i}] Index : {step.Index}");
            Console.WriteLine($"[AI][STEP {i}] Title : {step.Title}");
            Console.WriteLine($"[AI][STEP {i}] Desc  : {step.Description}");
            Console.WriteLine($"[AI][STEP {i}] Tools : {expectedTools}");
        }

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

    private static string? TryReadStringProperty(object obj, params string[] propertyNames)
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
            catch
            {
            }
        }

        return null;
    }

    private static string? TryReadTargetString(object obj)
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
        catch
        {
            return null;
        }
    }

    private void TouchHeartbeat()
    {
        lock (_controlLock)
        {
            _heartbeatTick = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref _lastHeartbeatUtcTicks, DateTime.UtcNow.Ticks);
        }
    }

    private void TouchCommand()
    {
        Interlocked.Exchange(ref _lastCommandUtcTicks, DateTime.UtcNow.Ticks);
    }

    private void TouchManualCommand()
    {
        _manualTick = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _lastManualCommandUtcTicks, DateTime.UtcNow.Ticks);
    }

    private static DateTime TicksToUtc(long ticks)
    {
        if (ticks <= 0)
            return DateTime.MinValue;

        return new DateTime(ticks, DateTimeKind.Utc);
    }

    private static async Task SendAckAsync(StreamWriter writer, bool ok, string msg)
    {
        var ack = JsonSerializer.Serialize(new AckDto { ok = ok, msg = msg }, JsonOpts);
        await SafeWriteAsync(writer, ack + "\n").ConfigureAwait(false);
    }

    private static async Task SafeWriteAsync(StreamWriter writer, string text)
    {
        try
        {
            await writer.WriteAsync(text).ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static double ClampNormalized(double value)
    {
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
        throw new ArgumentException("Legacy unauthenticated command listener is restricted to loopback.", nameof(host));
    }

    private sealed class CommandDto
    {
        public string? Type { get; set; }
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
    }

    private sealed class HelloDto
    {
        public string hello { get; set; } = "";
        public int version { get; set; }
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
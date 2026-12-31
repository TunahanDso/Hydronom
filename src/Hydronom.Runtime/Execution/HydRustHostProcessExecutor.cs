using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Hydronom.Contracts;
using Hydronom.Core.Domain;
using Hydronom.Core.Vehicles;
using Hydronom.Core.Vehicles.Views;

namespace Hydronom.Runtime.Execution;

public enum ExecutionAuthorityMode
{
    InternalCSharpReferenceSil = 0,
    ExternalHydRustHostProcess = 1
}

public sealed record HydRustHostExecutionResult(
    bool Succeeded,
    bool FaultLatched,
    bool FallbackToCSharpAttempted,
    bool Neutralized,
    byte ExecutorStateCode,
    byte OutputDomainCode,
    byte ChannelCount,
    byte SaturatedMask,
    byte ReverseClampedMask,
    byte UnreachableAxesMask,
    Vec3 AchievedForceBody,
    Vec3 AchievedTorqueBody,
    double[] ThrustsNewtons,
    ulong StepElapsedNanoseconds,
    string DiagnosticReason,
    int? HostExitCode);

/// <summary>
/// HYD-H08: Manages a separate <c>hydrust-host</c> OS process over real binary HydroLink HR/2 stdio framing.
/// When active (<see cref="ExecutionAuthorityMode.ExternalHydRustHostProcess"/>), ONLY the external Rust
/// process's HydroLink-serialized allocation may enter virtual physics. If the Rust process exits or crashes,
/// this bridge FAILS CLOSED (zero wrench + FaultLatched) and NEVER silently falls back to C# allocation.
/// </summary>
public sealed class HydRustHostProcessExecutor : IDisposable
{
    public const int HostAckPayloadLength = 136;

    private readonly Process _process;
    private readonly Stream _stdin;
    private readonly Stream _stdout;
    private readonly HydroLinkBoundedStreamFramerV2 _framer = new();
    private readonly List<HydroLinkDecodedFrameV2> _rxFrames = new();
    private readonly byte[] _txBuf = new byte[HydroLinkHandshakeV2.MaxFrameBytes];
    private readonly BlockingCollection<byte[]> _received = new();
    private readonly StringBuilder _stderrLog;
    private readonly object _stderrLock;
    private readonly int _readTimeoutMs;

    private uint _txSeq;
    private byte? _healthyMask;
    private ulong _sessionId;
    private ulong _sessionEpoch;
    private bool _faultLatched;
    private string _lastFaultReason = "NONE";
    private bool _disposed;

    public int HostProcessId => _process.Id;
    public bool IsRunning => !_process.HasExited;
    public bool FaultLatched => _faultLatched;
    public string LastFaultReason => _lastFaultReason;
    public int? ExitCode => _process.HasExited ? _process.ExitCode : null;
    public long CompletedFrames => _framer.CompletedFrames;
    public long BadCrcRejections => _framer.BadCrcRejections;
    public string StderrLog { get { lock (_stderrLock) return _stderrLog.ToString(); } }

    private HydRustHostProcessExecutor(Process process, StringBuilder stderrLog, object stderrLock, int readTimeoutMs)
    {
        _process = process;
        _stdin = process.StandardInput.BaseStream;
        _stdout = process.StandardOutput.BaseStream;
        _stderrLog = stderrLog;
        _stderrLock = stderrLock;
        _readTimeoutMs = readTimeoutMs;
        // The pipes of a child process have no asynchronous reads: ReadAsync would wait for a free thread of the pool, and a busy
        // pool would look like a dead host. A thread of its own keeps the timeout a statement about the host.
        new Thread(ReadHost) { IsBackground = true, Name = "hydrust-host-reader" }.Start();
    }

    private void ReadHost()
    {
        var chunk = new byte[512];
        try
        {
            int read;
            while ((read = _stdout.Read(chunk, 0, chunk.Length)) > 0)
                _received.Add(chunk.AsSpan(0, read).ToArray());
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            // The host is gone or this side closed the pipe. The next command fails closed.
        }
        finally
        {
            try { _received.CompleteAdding(); }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>
    /// Maps an arbitrary vehicle ID to a deterministic 1..=16 ASCII wire ID compatible with
    /// HydroLink HR/2 <c>fixed_id_from_bytes</c>.
    /// </summary>
    public static string ToWireVehicleId(string vehicleId)
    {
        string raw = string.IsNullOrWhiteSpace(vehicleId) ? "hydronom-veh" : vehicleId.Trim();
        var sb = new StringBuilder(16);
        foreach (char c in raw)
        {
            if (c >= 0x20 && c <= 0x7E)
                sb.Append(c);
            if (sb.Length == 16)
                break;
        }
        return sb.Length > 0 ? sb.ToString() : "hydronom-veh";
    }

    /// <summary>
    /// Resolves the virtual actuator channel list to bind into <c>hydrust-host</c> for any vehicle family.
    /// Enforces strict fail-closed actuator profile integrity (P07-09):
    /// - Motorized actuators (Thruster, Propeller, Wheel, IndustrialMotor, LinearActuator, Pump, RoboticJoint)
    ///   MUST declare finite geometry and positive MaxForwardThrustN (and positive MaxReverseThrustN when CanReverse=true).
    ///   Missing or zero thrust capacities NEVER fall back to silent 0.0 N channels.
    /// - Explicit 0.0 N virtual control-surface channels are permitted ONLY for thrusterless wind/control-surface
    ///   profiles (e.g., Yelkin sailboat) whose enabled actuators are exclusively non-propulsive control surfaces
    ///   (Rudder, Servo, Steering, Valve).
    /// </summary>
    public static IReadOnlyList<DigitalTwinThrusterSpec> ResolveHostChannels(
        VehicleProfile profile,
        VehicleDigitalTwinView twin)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(twin);

        if (!profile.Actuation.Enabled)
        {
            throw new InvalidOperationException(
                $"ACTUATION_DISABLED: Profile '{profile.ProfileId}' has actuation disabled and cannot bind channels for hydrust-host.");
        }

        var enabledActuators = profile.Actuation.Thrusters
            .Where(t => t is not null && t.IsEnabled)
            .ToArray();

        if (enabledActuators.Length == 0)
        {
            throw new InvalidOperationException(
                $"ACTUATOR_PROFILE_INTEGRITY_ERROR: Profile '{profile.ProfileId}' defines zero enabled actuators for hydrust-host.");
        }

        var integrityErrors = new List<string>();
        bool anyMotorized = false;

        foreach (var act in enabledActuators)
        {
            string actId = string.IsNullOrWhiteSpace(act.Id) ? "<unnamed>" : act.Id.Trim();
            if (string.IsNullOrWhiteSpace(act.Id))
                integrityErrors.Add("Actuator missing required field 'Id'.");

            if (!double.IsFinite(act.PositionM.X) || !double.IsFinite(act.PositionM.Y) || !double.IsFinite(act.PositionM.Z))
                integrityErrors.Add($"Thrusters[{actId}].PositionM must be finite.");

            double dirMag = Math.Sqrt(
                act.Direction.X * act.Direction.X +
                act.Direction.Y * act.Direction.Y +
                act.Direction.Z * act.Direction.Z);
            if (!double.IsFinite(dirMag) || dirMag <= 1e-6)
                integrityErrors.Add($"Thrusters[{actId}].Direction must be finite and non-zero.");

            if (IsNonPropulsiveControlSurfaceKind(act.Kind))
            {
                if (!double.IsFinite(act.MaxForwardThrustN) || act.MaxForwardThrustN < 0.0)
                    integrityErrors.Add($"Thrusters[{actId}].MaxForwardThrustN must be finite and >= 0 for control surface '{act.Kind}'.");
                if (!double.IsFinite(act.MaxReverseThrustN) || act.MaxReverseThrustN < 0.0)
                    integrityErrors.Add($"Thrusters[{actId}].MaxReverseThrustN must be finite and >= 0 for control surface '{act.Kind}'.");
                continue;
            }

            anyMotorized = true;
            if (!double.IsFinite(act.MaxForwardThrustN) || act.MaxForwardThrustN <= 0.0)
                integrityErrors.Add($"Thrusters[{actId}].MaxForwardThrustN is missing or non-positive ({act.MaxForwardThrustN} N) for motorized actuator kind '{act.Kind}'.");

            if (!double.IsFinite(act.MaxReverseThrustN) || act.MaxReverseThrustN < 0.0)
                integrityErrors.Add($"Thrusters[{actId}].MaxReverseThrustN must be finite and >= 0 (got {act.MaxReverseThrustN} N).");
            else if (act.CanReverse && act.MaxReverseThrustN <= 0.0)
                integrityErrors.Add($"Thrusters[{actId}].MaxReverseThrustN must be > 0 N when CanReverse=true.");
        }

        if (integrityErrors.Count > 0)
        {
            throw new InvalidOperationException(
                $"ACTUATOR_PROFILE_INTEGRITY_ERROR: Profile '{profile.ProfileId}' failed actuator capacity validation for hydrust-host: {string.Join(" ; ", integrityErrors)}");
        }

        if (anyMotorized)
        {
            if (twin.LogicalThrusters.Count == 0)
            {
                throw new InvalidOperationException(
                    $"ACTUATOR_PROFILE_INTEGRITY_ERROR: Motorized profile '{profile.ProfileId}' projected zero LogicalThrusters in VehicleDigitalTwinView; silent 0.0 N fallback is forbidden.");
            }

            if (twin.LogicalThrusters.Count > 8)
            {
                throw new InvalidOperationException(
                    $"ACTUATOR_PROFILE_INTEGRITY_ERROR: Profile '{profile.ProfileId}' defines {twin.LogicalThrusters.Count} motorized thrusters, exceeding hydrust-host wire channel capacity (8).");
            }

            foreach (var lt in twin.LogicalThrusters)
            {
                if (!double.IsFinite(lt.MaxForwardThrustN) || lt.MaxForwardThrustN <= 0.0)
                {
                    throw new InvalidOperationException(
                        $"ACTUATOR_PROFILE_INTEGRITY_ERROR: DigitalTwin logical thruster '{lt.LogicalId}' in profile '{profile.ProfileId}' has non-positive MaxForwardThrustN ({lt.MaxForwardThrustN} N).");
                }
                if (!double.IsFinite(lt.MaxReverseThrustN) || lt.MaxReverseThrustN < 0.0 || (lt.CanReverse && lt.MaxReverseThrustN <= 0.0))
                {
                    throw new InvalidOperationException(
                        $"ACTUATOR_PROFILE_INTEGRITY_ERROR: DigitalTwin logical thruster '{lt.LogicalId}' in profile '{profile.ProfileId}' has invalid MaxReverseThrustN ({lt.MaxReverseThrustN} N, CanReverse={lt.CanReverse}).");
                }
            }

            return twin.LogicalThrusters;
        }

        // Non-motorized control-surface-only profile (e.g., Yelkin thrusterless sailboat)
        if (!profile.Actuation.HasSailAuthority && !profile.Actuation.HasRudderAuthority)
        {
            throw new InvalidOperationException(
                $"ACTUATOR_PROFILE_INTEGRITY_ERROR: Profile '{profile.ProfileId}' has no motorized thrusters and declares neither sail nor rudder control-surface authority.");
        }

        if (enabledActuators.Length > 8)
        {
            throw new InvalidOperationException(
                $"ACTUATOR_PROFILE_INTEGRITY_ERROR: Control-surface profile '{profile.ProfileId}' defines {enabledActuators.Length} enabled channels, exceeding hydrust-host limit (8).");
        }

        return enabledActuators
            .Select(t => new DigitalTwinThrusterSpec(
                LogicalId: t.Id.Trim(),
                Name: t.Name.Trim(),
                PositionM: t.PositionM,
                Direction: t.Direction,
                MaxForwardThrustN: 0.0,
                MaxReverseThrustN: 0.0,
                CanReverse: false))
            .ToArray();
    }

    private static bool IsNonPropulsiveControlSurfaceKind(Hydronom.Core.Vehicles.Actuation.VehicleActuatorKind kind) =>
        kind is Hydronom.Core.Vehicles.Actuation.VehicleActuatorKind.Rudder
            or Hydronom.Core.Vehicles.Actuation.VehicleActuatorKind.Servo
            or Hydronom.Core.Vehicles.Actuation.VehicleActuatorKind.Steering
            or Hydronom.Core.Vehicles.Actuation.VehicleActuatorKind.Valve;

    public static HydRustHostProcessExecutor Start(
        string hostExecutablePath,
        string vehicleId,
        byte[] profileDigestSha256,
        IReadOnlyList<DigitalTwinThrusterSpec> thrusters,
        bool localVirtualArm,
        ulong stepBudgetUs = 2_000,
        int readTimeoutMs = 3_000)
    {
        if (string.IsNullOrWhiteSpace(hostExecutablePath) || !File.Exists(hostExecutablePath))
            throw new FileNotFoundException("hydrust-host binary not found.", hostExecutablePath);
        if (profileDigestSha256 is null || profileDigestSha256.Length != 32)
            throw new ArgumentException("Profile digest must be 32 bytes.", nameof(profileDigestSha256));
        if (thrusters is null || thrusters.Count == 0 || thrusters.Count > 8)
            throw new ArgumentOutOfRangeException(nameof(thrusters), "Thruster count must be 1..8.");
        if (readTimeoutMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(readTimeoutMs), "Read timeout must be positive.");

        string thrusterArg = string.Join(";", thrusters.Select(t =>
            string.Format(
                CultureInfo.InvariantCulture,
                "{0:R},{1:R},{2:R},{3:R},{4:R},{5:R},{6:R},{7:R},{8}",
                t.PositionM.X, t.PositionM.Y, t.PositionM.Z,
                t.Direction.X, t.Direction.Y, t.Direction.Z,
                t.MaxForwardThrustN, t.MaxReverseThrustN, t.CanReverse ? "1" : "0") +
            // Optional field, so that a vehicle without reaction torque starts older hosts as before.
            (t.ReactionTorquePerNewtonM == 0.0 ? "" : "," + t.ReactionTorquePerNewtonM.ToString("R", CultureInfo.InvariantCulture))));

        var psi = new ProcessStartInfo
        {
            FileName = hostExecutablePath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("--vehicle-id");
        psi.ArgumentList.Add(vehicleId);
        psi.ArgumentList.Add("--profile-digest");
        psi.ArgumentList.Add(Convert.ToHexString(profileDigestSha256).ToLowerInvariant());
        psi.ArgumentList.Add("--thrusters");
        psi.ArgumentList.Add(thrusterArg);
        psi.ArgumentList.Add("--step-budget-us");
        psi.ArgumentList.Add(stepBudgetUs.ToString(CultureInfo.InvariantCulture));
        if (localVirtualArm)
            psi.ArgumentList.Add("--local-arm");

        var process = new Process { StartInfo = psi };
        var stderrBuf = new StringBuilder();
        var stderrLock = new object();
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (stderrLock)
                    stderrBuf.AppendLine(e.Data);
            }
        };

        if (!process.Start())
            throw new InvalidOperationException("Failed to start hydrust-host process.");

        process.BeginErrorReadLine();
        return new HydRustHostProcessExecutor(process, stderrBuf, stderrLock, readTimeoutMs);
    }

    public (bool Accepted, byte StatusCode, byte ExecutorStateCode, byte ChannelCount) PerformHandshake(
        string vehicleId,
        string executorId,
        byte[] profileDigestSha256,
        ulong sessionId,
        ulong sessionEpoch)
    {
        if (_faultLatched || _process.HasExited)
        {
            LatchFault("HOST_EXITED_BEFORE_HANDSHAKE");
            return (false, 255, 5, 0);
        }

        _sessionId = sessionId;
        _sessionEpoch = sessionEpoch;

        var hello = new HydroLinkSessionHelloV2(
            VehicleId: vehicleId,
            ExecutorId: executorId,
            ProfileDigestSha256: profileDigestSha256,
            SessionId: sessionId,
            SessionEpoch: sessionEpoch,
            SupportedModes: HydroLinkModeMask.IntegratedSil,
            SupportedFrames: HydroLinkFrameMask.Map | HydroLinkFrameMask.Odom | HydroLinkFrameMask.BaseLink,
            SupportedFeatures: HydroLinkFeatureMask.MotionTargetsV2 | HydroLinkFeatureMask.ProfileDigestBinding,
            RequiredFeatures: HydroLinkFeatureMask.MotionTargetsV2 | HydroLinkFeatureMask.ProfileDigestBinding,
            BoundaryVersion: 2,
            Flags: 0);

        byte[] payload = new byte[HydroLinkSessionHelloV2.WirePayloadLength];
        int pLen = hello.EncodePayload(payload);

        var ack = SendAndReceive(HydroLinkV2Kind.SessionHello, payload.AsSpan(0, pLen), HydroLinkV2Kind.SessionAck);
        if (ack is null || ack.Payload.Length < 4)
        {
            if (!_faultLatched)
                LatchFault("HANDSHAKE_NO_ACK");
            return (false, 255, 5, 0);
        }

        byte status = ack.Payload[0];
        byte execState = ack.Payload[1];
        byte channels = ack.Payload[2];
        return (status == 0, status, execState, channels);
    }

    /// <summary>
    /// Sends a 6-DOF body wrench target over binary HR/2 to the external Rust process.
    /// NEVER falls back to C# allocation on failure — always fails closed with zero thrust and FaultLatched=true.
    /// </summary>
    public HydRustHostExecutionResult ExecuteBodyWrenchOrFailClosed(
        ulong commandId,
        Vec3 desiredForceBody,
        Vec3 desiredTorqueBody,
        uint leaseMs = 500,
        Action? forbiddenFallbackProbe = null)
    {
        // Note: forbiddenFallbackProbe is deliberately NEVER invoked; its presence proves caller cannot
        // accidentally inject a silent C# fallback into this fail-closed path.
        _ = forbiddenFallbackProbe;

        if (_faultLatched || _process.HasExited)
        {
            LatchFault(_process.HasExited ? $"HYDRUST_HOST_EXITED(code={_process.ExitCode})" : _lastFaultReason);
            return FailClosedResult(_lastFaultReason);
        }

        var mt = new HydroLinkMotionTargetV2(
            CommandId: commandId,
            ReplacesCommandId: commandId > 1 ? commandId - 1 : 0,
            SessionId: _sessionId,
            SessionEpoch: _sessionEpoch,
            Semantic: MotionTargetSemantic.BodyWrench,
            ReferenceFrame: HydroLinkFrameMask.BaseLink,
            AxesMask: MotionAxisMask.Surge | MotionAxisMask.Sway | MotionAxisMask.Heave
                | MotionAxisMask.Roll | MotionAxisMask.Pitch | MotionAxisMask.Yaw,
            LeaseMs: leaseMs,
            Surge: desiredForceBody.X,
            Sway: desiredForceBody.Y,
            Heave: desiredForceBody.Z,
            Roll: desiredTorqueBody.X,
            Pitch: desiredTorqueBody.Y,
            Yaw: desiredTorqueBody.Z);

        return SendMotionTargetOrFailClosed(mt);
    }

    /// <summary>
    /// Encodes and transmits an arbitrary <see cref="HydroLinkMotionTargetV2"/> frame over real binary HR/2
    /// stdio framing to <c>hydrust-host</c> and parses the returned <c>MotionTargetAck</c> (fail-closed on any
    /// transport error, timeout, crash, or invalid payload).
    /// </summary>
    public HydRustHostExecutionResult SendMotionTargetOrFailClosed(HydroLinkMotionTargetV2 mt)
    {
        if (_faultLatched || _process.HasExited)
        {
            LatchFault(_process.HasExited ? $"HYDRUST_HOST_EXITED(code={_process.ExitCode})" : _lastFaultReason);
            return FailClosedResult(_lastFaultReason);
        }

        byte[] payload = new byte[HydroLinkMotionTargetV2.WirePayloadLength];
        int pLen;
        try
        {
            pLen = mt.EncodePayload(payload);
        }
        catch (Exception ex)
        {
            return new HydRustHostExecutionResult(
                Succeeded: false,
                FaultLatched: false,
                FallbackToCSharpAttempted: false,
                Neutralized: true,
                ExecutorStateCode: 3,
                OutputDomainCode: 1,
                ChannelCount: 0,
                SaturatedMask: 0,
                ReverseClampedMask: 0,
                UnreachableAxesMask: 0,
                AchievedForceBody: Vec3.Zero,
                AchievedTorqueBody: Vec3.Zero,
                ThrustsNewtons: Array.Empty<double>(),
                StepElapsedNanoseconds: 0,
                DiagnosticReason: $"HYDROLINK_INVALID_MOTION_TARGET:{ex.Message}",
                HostExitCode: null);
        }

        var ack = SendAndReceive(HydroLinkV2Kind.MotionTarget, payload.AsSpan(0, pLen), HydroLinkV2Kind.MotionTargetAck);
        if (ack is null || ack.Payload.Length != HostAckPayloadLength)
        {
            if (!_faultLatched)
            {
                LatchFault(_process.HasExited
                    ? $"HYDRUST_HOST_CRASHED_OR_EXITED(code={_process.ExitCode})"
                    : "HYDRUST_HOST_INVALID_OR_EOF_ACK");
            }
            return FailClosedResult(_lastFaultReason);
        }

        ReadOnlySpan<byte> p = ack.Payload;
        byte execState = p[8];
        bool neutralized = p[9] != 0;
        byte chCount = p[10];
        byte domainCode = p[11];
        byte satMask = p[12];
        byte revMask = p[13];
        byte unreachMask = p[14];

        // A host that goes on using a channel reported as failed would show thrust that the vehicle does not have.
        if (_healthyMask is { } expected && !neutralized && p[15] != expected)
        {
            LatchFault("HYDRUST_HOST_IGNORES_ACTUATOR_HEALTH");
            return FailClosedResult(_lastFaultReason);
        }

        double fx = BinaryPrimitives.ReadDoubleLittleEndian(p.Slice(16, 8));
        double fy = BinaryPrimitives.ReadDoubleLittleEndian(p.Slice(24, 8));
        double fz = BinaryPrimitives.ReadDoubleLittleEndian(p.Slice(32, 8));
        double tx = BinaryPrimitives.ReadDoubleLittleEndian(p.Slice(40, 8));
        double ty = BinaryPrimitives.ReadDoubleLittleEndian(p.Slice(48, 8));
        double tz = BinaryPrimitives.ReadDoubleLittleEndian(p.Slice(56, 8));

        double[] thrusts = new double[chCount];
        for (int i = 0; i < chCount; i++)
            thrusts[i] = BinaryPrimitives.ReadDoubleLittleEndian(p.Slice(64 + i * 8, 8));

        ulong elapsedNs = BinaryPrimitives.ReadUInt64LittleEndian(p.Slice(128, 8));

        return new HydRustHostExecutionResult(
            Succeeded: true,
            FaultLatched: false,
            FallbackToCSharpAttempted: false,
            Neutralized: neutralized,
            ExecutorStateCode: execState,
            OutputDomainCode: domainCode,
            ChannelCount: chCount,
            SaturatedMask: satMask,
            ReverseClampedMask: revMask,
            UnreachableAxesMask: unreachMask,
            AchievedForceBody: new Vec3(fx, fy, fz),
            AchievedTorqueBody: new Vec3(tx, ty, tz),
            ThrustsNewtons: thrusts,
            StepElapsedNanoseconds: elapsedNs,
            DiagnosticReason: neutralized ? "RUST_HOST_NEUTRALIZED" : "RUST_HOST_APPLIED",
            HostExitCode: null);
    }

    /// <summary>
    /// Passes the feedback of the virtual drives to the host, which owns the allocation. Called when a channel fails or works again.
    /// The host answers with the mask it uses in the next acknowledgement.
    /// </summary>
    public void ReportActuatorHealth(IReadOnlyList<bool> healthy, IReadOnlyList<double>? shares = null)
    {
        ArgumentNullException.ThrowIfNull(healthy);
        if (healthy.Count is 0 or > 8)
            throw new ArgumentOutOfRangeException(nameof(healthy), "Channel count must be 1..8.");
        if (_faultLatched || _process.HasExited)
            return; // The next motion target fails closed.
        if (shares is not null && (shares.Count != healthy.Count || shares.Any(s => !(s is >= 0 and <= 1))))
            throw new ArgumentOutOfRangeException(nameof(shares), "One share of 0..1 for each channel.");
        byte mask = 0;
        for (int i = 0; i < healthy.Count; i++)
            if (healthy[i]) mask |= (byte)(1 << i);
        try
        {
            _txSeq++;
            int length = HydroLinkHandshakeV2.EncodeFrame(HydroLinkV2Kind.ActuatorHealth, _txSeq, [(byte)healthy.Count, mask, .. (shares ?? []).Select(s => (byte)Math.Round(s * 255))], _txBuf);
            _stdin.Write(_txBuf, 0, length);
            _stdin.Flush();
            _healthyMask = mask;
        }
        catch (IOException)
        {
            LatchFault("HYDRUST_HOST_WRITE_FAILED");
        }
    }

    /// <summary>
    /// Force-kills the external Rust process (for fault-injection / crash-recovery acceptance testing).
    /// </summary>
    public void ForceKillForFaultTest()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(3_000);
        }
    }

    public int ShutdownCleanly(int timeoutMs = 3_000)
    {
        try
        {
            _stdin.Close();
        }
        catch
        {
            // Ignore already-closed pipe
        }

        if (!_process.WaitForExit(timeoutMs))
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(1_000);
        }
        return _process.ExitCode;
    }

    private HydroLinkDecodedFrameV2? SendAndReceive(
        HydroLinkV2Kind sendKind,
        ReadOnlySpan<byte> payload,
        HydroLinkV2Kind expectedReplyKind)
    {
        try
        {
            _txSeq++;
            int wireLen = HydroLinkHandshakeV2.EncodeFrame(sendKind, _txSeq, payload, _txBuf);
            _stdin.Write(_txBuf, 0, wireLen);
            _stdin.Flush();

            var deadline = Stopwatch.StartNew();
            while (true)
            {
                if (_rxFrames.Count > 0)
                {
                    var f = _rxFrames[0];
                    _rxFrames.RemoveAt(0);
                    if (f.Kind == expectedReplyKind)
                        return f;
                }

                int remainingMs = _readTimeoutMs - (int)deadline.ElapsedMilliseconds;
                if (remainingMs <= 0)
                {
                    LatchFault("HYDRUST_HOST_READ_TIMEOUT");
                    ForceKillForFaultTest();
                    return null;
                }

                if (!_received.TryTake(out var chunk, remainingMs))
                {
                    if (_received.IsCompleted)
                        return null; // End of the stream.
                    LatchFault("HYDRUST_HOST_READ_TIMEOUT");
                    ForceKillForFaultTest();
                    return null;
                }

                _framer.Feed(chunk, _rxFrames);
            }
        }
        catch
        {
            return null;
        }
    }

    private void LatchFault(string reason)
    {
        _faultLatched = true;
        _lastFaultReason = reason;
    }

    private HydRustHostExecutionResult FailClosedResult(string reason) => new(
        Succeeded: false,
        FaultLatched: true,
        FallbackToCSharpAttempted: false,
        Neutralized: true,
        ExecutorStateCode: 5, // FaultLatched
        OutputDomainCode: 1,  // VirtualSimulation
        ChannelCount: 0,
        SaturatedMask: 0,
        ReverseClampedMask: 0,
        UnreachableAxesMask: 0,
        AchievedForceBody: Vec3.Zero,
        AchievedTorqueBody: Vec3.Zero,
        ThrustsNewtons: Array.Empty<double>(),
        StepElapsedNanoseconds: 0,
        DiagnosticReason: reason,
        HostExitCode: ExitCode);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!_process.HasExited)
                ShutdownCleanly(1_000);
        }
        catch
        {
            // Ignore teardown errors
        }
        try { _received.Dispose(); } catch { /* ignore */ }
        _process.Dispose();
    }
}
